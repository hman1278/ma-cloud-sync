using System.Collections.Concurrent;

namespace MACloudSync.Core;

/// <summary>Watches folders and USB sticks and runs the engine. All syncing happens one source at a time.</summary>
public sealed class SyncService : IDisposable
{
    readonly IVolumes volumes;
    readonly SyncEngine engine;
    readonly Lock gate = new();
    readonly ConcurrentDictionary<string, DateTime> due = new();
    readonly Dictionary<string, FileSystemWatcher> watchers = [];
    readonly CancellationTokenSource stop = new();
    readonly HashSet<string> resend = [];
    Task? loop;

    public Settings Settings { get; }
    public TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan FullPass { get; init; } = TimeSpan.FromMinutes(2);
    public IReadOnlyList<Volume> Volumes { get; private set; } = [];
    public string? Working { get; private set; }
    public ConcurrentDictionary<string, bool> DestinationOnline { get; } = new();
    public ConcurrentDictionary<string, DateTime> LastSynced { get; } = new();
    public ConcurrentQueue<Activity> Recent { get; } = new();

    /// <summary>Raised from background threads whenever something the UI shows may have changed.</summary>
    public event Action? Changed;

    static string ConsoleDir => Path.Combine(Settings.DataDir, "consoles");

    public SyncService(Settings settings, IVolumes volumes, TimeSpan? settle = null)
    {
        Settings = settings;
        this.volumes = volumes;
        engine = new(Add);
        if (settle != null) engine.SettleTime = settle.Value;
    }

    void Add(Activity a)
    {
        Recent.Enqueue(a);
        while (Recent.Count > 200) Recent.TryDequeue(out _);
        try
        {
            Directory.CreateDirectory(Settings.DataDir);
            var log = Path.Combine(Settings.DataDir, "activity.log");
            if (File.Exists(log) && new FileInfo(log).Length > 2_000_000) File.Move(log, log + ".old", true);
            File.AppendAllText(log, $"{a.Time:yyyy-MM-dd HH:mm:ss} {a.Outcome}: {a.Text}{Environment.NewLine}");
        }
        catch (IOException) { }
        Changed?.Invoke();
    }

    public void Note(string text, bool failed = false) => Add(new(DateTime.Now, failed ? Outcome.Failed : Outcome.Info, text));

    public void Start() => loop = Task.Run(Loop);

    async Task Loop()
    {
        var nextFull = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                PollVolumes();
                RefreshWatchers();
                if (DateTime.UtcNow >= nextFull)
                {
                    SharePairingCode();
                    // Watchers can miss events (and do on network drives), so everything is checked regularly too.
                    foreach (var s in AllSources()) RequestSync(s.Id, TimeSpan.Zero);
                    nextFull = DateTime.UtcNow + FullPass;
                }
                foreach (var (id, when) in due.ToArray())
                    if (when <= DateTime.UtcNow && due.TryRemove(new(id, when)) && AllSources().FirstOrDefault(s => s.Id == id) is { } s)
                        SyncNow(s);
            }
            catch (Exception e) when (e is not OperationCanceledException) { Note(e.Message, true); }
            try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>
    /// The whole crew uses one pairing code, kept in the library. The first destination decides; the rest get a copy.
    /// </summary>
    public void SharePairingCode(string? change = null)
    {
        var first = true;
        foreach (var lib in Settings.Destinations.Select(d => new Library(d)).ToList())
        {
            if (lib.Online)
            {
                try
                {
                    var theirs = lib.PairingCode;
                    if (first && change == null && theirs is { Length: >= 8 } && theirs != Settings.PairingCode)
                    {
                        Settings.PairingCode = theirs;
                        Settings.Save();
                        Note("Now using the crew's pairing code. If you installed the MA3 plugin before, install it again.");
                    }
                    if (theirs != (change ?? Settings.PairingCode)) lib.SavePairingCode(change ?? Settings.PairingCode);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // tried again on the next pass
            }
            first = false;
        }
        if (change == null) return;
        Settings.PairingCode = change;
        Settings.Save();
        Changed?.Invoke();
    }

    List<Source> AllSources()
    {
        lock (Settings)
        {
            var list = Settings.Sources.ToList();
            if (Directory.Exists(ConsoleDir)) list.AddRange(Directory.GetDirectories(ConsoleDir).Select(d => ConsoleSource(Path.GetFileName(d))));
            return list;
        }
    }

    void PollVolumes()
    {
        var now = volumes.List();
        var old = Volumes;
        if (now.SequenceEqual(old)) return;
        Volumes = now;
        foreach (var v in now.Where(v => old.All(o => o.Id != v.Id)))
            if (AllSources().FirstOrDefault(s => s.VolumeId == v.Id && s.Kind == SourceKind.Usb) is { } s)
            {
                Note($"{s.Name} plugged in");
                RequestSync(s.Id, TimeSpan.Zero);
            }
        Changed?.Invoke();
    }

    /// <summary>Where a source is right now, or null when the stick or folder is not there.</summary>
    public string? Locate(Source s)
    {
        var p = s.Kind == SourceKind.Usb ? Volumes.FirstOrDefault(v => v.Id == s.VolumeId)?.Root : s.Path;
        return p != null && Directory.Exists(p) ? p : null;
    }

    void RefreshWatchers()
    {
        // Sticks are not watched, because an open watcher blocks "Safely remove". They get frequent checks instead.
        foreach (var s in AllSources().Where(s => s.Kind == SourceKind.Usb && Locate(s) != null))
            if (LastSynced.GetValueOrDefault(s.Id) < DateTime.Now.AddSeconds(-15)) RequestSync(s.Id, TimeSpan.Zero);

        List<Source> want;
        lock (Settings) want = Settings.Sources.Where(s => s.Kind == SourceKind.Folder && Directory.Exists(s.Path)).ToList();
        foreach (var gone in watchers.Keys.Except(want.Select(s => s.Id)).ToList()) { watchers[gone].Dispose(); watchers.Remove(gone); }
        foreach (var s in want.Where(s => !watchers.ContainsKey(s.Id)))
        {
            var w = new FileSystemWatcher(s.Path) { IncludeSubdirectories = true, InternalBufferSize = 65536 };
            void Touch(object _, FileSystemEventArgs __) => RequestSync(s.Id, Quiet);
            w.Changed += Touch; w.Created += Touch; w.Renamed += Touch;
            w.Error += (_, _) => RequestSync(s.Id, Quiet);
            w.EnableRaisingEvents = true;
            watchers[s.Id] = w;
        }
    }

    public void RequestSync(string sourceId, TimeSpan delay) => due[sourceId] = DateTime.UtcNow + delay;

    public void SyncAll(bool resendDeleted = false)
    {
        foreach (var s in AllSources())
        {
            if (resendDeleted) lock (resend) resend.Add(s.Id);
            RequestSync(s.Id, TimeSpan.Zero);
        }
    }

    /// <summary>Syncs one source to every destination. Returns a line per destination.</summary>
    public List<(string Destination, bool Ok, string Message)> SyncNow(Source s)
    {
        var report = new List<(string, bool, string)>();
        lock (gate)
        {
            if (Locate(s) is not { } path) return report;
            bool again;
            lock (resend) again = resend.Remove(s.Id);
            Working = s.Name;
            Changed?.Invoke();
            var started = DateTime.UtcNow;
            var destinations = Settings.Destinations.ToList();
            foreach (var d in destinations)
            {
                try
                {
                    var r = engine.Sync(s, path, new Library(d), Skips(s), again, stop.Token, Nested(s, path));
                    SetOnline(d, true);
                    if (r.Busy > 0) RequestSync(s.Id, Quiet);
                    report.Add((d.Name, r.Failed == 0 && r.Busy == 0, r.Failed > 0 ? $"{r.Failed} file(s) failed" : r.Busy > 0 ? "still being written" : "saved"));
                }
                catch (LibraryOfflineException e) { SetOnline(d, false); report.Add((d.Name, false, e.Message)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Usually a stick pulled out mid-copy. Unfinished files are picked up next time.
                    Note($"{s.Name}: {e.Message}", true);
                    report.Add((d.Name, false, e.Message));
                }
            }
            if (s.Kind == SourceKind.Console && report.Count > 0 && report.All(r => r.Item2)) ClearDelivered(path, started);
            LastSynced[s.Id] = DateTime.Now;
            Working = null;
        }
        Changed?.Invoke();
        return report;
    }

    // Somebody chose these, by sending them from the plugin or by giving the folder a kind, so "What to sync" does not apply.
    static readonly HashSet<string> NoSkips = [];
    HashSet<string> Skips(Source s) => s.Kind == SourceKind.Console || s.Category != "" ? NoSkips : Settings.Skipped;

    /// <summary>Folders inside this source that have a kind of their own, so nothing is uploaded twice.</summary>
    List<string> Nested(Source s, string path)
    {
        lock (Settings) return Settings.Sources.Where(o => o.Id != s.Id && o.Path != "" && (o.Category != "" || s.Category != "") && Ma3Layout.Inside(o.Path, path)).Select(o => o.Path).ToList();
    }

    void SetOnline(Destination d, bool online)
    {
        var known = DestinationOnline.TryGetValue(d.Id, out var before);
        DestinationOnline[d.Id] = online;
        if (known && before != online || !known && !online)
            Note(online ? $"{d.Name} is back. Catching up." : $"{d.Name} is not available. Changes will be sent when it is back.", !online);
    }

    // ---- consoles -------------------------------------------------------------------------------

    static Source ConsoleSource(string name) => new()
        { Id = "console-" + name, Name = name, Kind = SourceKind.Console, Path = Path.Combine(ConsoleDir, name) };

    // Files wait here only until every destination has them; a leftover could later overwrite newer work.
    static void ClearDelivered(string path, DateTime started)
    {
        foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            if (File.GetLastWriteTimeUtc(f) < started) File.Delete(f);
    }

    public List<(string Destination, bool Ok, string Message)> ReceiveFromConsole(string console, string installPath, string tempFile)
    {
        var s = ConsoleSource(Ma3Layout.SafeName(console));
        lock (gate)
        {
            var target = Ma3Layout.Under(s.Path, installPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // Complete already, so backdate it past the "still being written" check.
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow - engine.SettleTime - TimeSpan.FromSeconds(1));
            File.Move(tempFile, target, true);
            return SyncNow(s);
        }
    }

    /// <summary>Remembers which version a console loaded, so saving it back updates that file.</summary>
    public void ConsoleDownloaded(string console, string cloudPath, Library lib)
    {
        var s = ConsoleSource(Ma3Layout.SafeName(console));
        if (Ma3Layout.InstallPath(cloudPath) is not { } rel) return;
        lock (gate)
        {
            var records = lib.LoadRecords(s);
            records[rel] = new() { Hash = lib.HashOf(cloudPath), CloudPath = cloudPath };
            lib.SaveRecords(s, records);
        }
    }

    /// <summary>For grandMA3 onPC on this PC: syncs the folder a file lives in. Null when that folder is not being synced.</summary>
    public List<(string Destination, bool Ok, string Message)>? SyncLocalFile(string file)
    {
        var full = Path.GetFullPath(file);
        var s = AllSources().Where(s => s.Kind != SourceKind.Console && Locate(s) is { } p && Ma3Layout.Inside(full, p))
            .MaxBy(s => Locate(s)!.Length); // the innermost folder decides
        if (s == null) return null;
        // Not part of what gets synced: let the plugin send it instead of claiming it was saved.
        var entry = Ma3Layout.Scan(Locate(s)!, s).FirstOrDefault(f => Path.GetFullPath(f.FullPath).Equals(full, StringComparison.OrdinalIgnoreCase));
        if (entry == null || Skips(s).Contains(Ma3Layout.CategoryOf(entry.CloudPath))) return null;
        // MA3 has only just written the file, so give it time to count as finished.
        for (var i = 0; ; i++)
        {
            var r = SyncNow(s);
            if (i >= 8 || r.All(x => x.Message != "still being written")) return r;
            Thread.Sleep(1000);
        }
    }

    // ---- library actions ------------------------------------------------------------------------

    /// <summary>First destination that is reachable: OneDrive if possible, otherwise the NAS.</summary>
    public Library? FirstOnline() => Settings.Destinations.Select(d => new Library(d)).FirstOrDefault(l => l.Online);

    public string Download(Library lib, string cloudPath, CloudVersion? version, string path, Source? source, string? name = null)
    { lock (gate) return engine.Download(lib, cloudPath, version, path, source, name); }

    public void Delete(Library lib, string cloudPath)
    {
        lock (gate) lib.Delete(cloudPath);
        Note($"Deleted {cloudPath} from {lib.Dest.Name}");
    }

    public void Dispose()
    {
        stop.Cancel();
        try { loop?.Wait(3000); } catch (AggregateException) { }
        foreach (var w in watchers.Values) w.Dispose();
    }
}
