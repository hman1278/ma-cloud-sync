namespace MACloudSync.Core;

public enum Outcome { Uploaded, Updated, Conflict, Failed, Downloaded, Info }

public record Activity(DateTime Time, Outcome Outcome, string Text);

public class SyncResult
{
    public int Checked, Sent, Failed;
    /// <summary>Files that were still being written; they need another look shortly.</summary>
    public int Busy;
}

/// <summary>
/// Copies new and changed files from a source to a library. It is one-way on purpose: nothing here ever
/// deletes from the library, so removing a file from a stick or laptop leaves the cloud copy alone.
/// </summary>
public class SyncEngine(Action<Activity> log)
{
    public TimeSpan SettleTime { get; set; } = TimeSpan.FromSeconds(3);
    readonly Dictionary<string, string> lastError = [];

    void Log(Outcome o, string text) => log(new(DateTime.Now, o, text));

    /// <param name="resend">Also upload files that were deleted from the library.</param>
    public SyncResult Sync(Source source, string sourcePath, Library lib, IReadOnlySet<string> skipCategories,
        bool resend = false, CancellationToken ct = default, IReadOnlyCollection<string>? exclude = null)
    {
        var res = new SyncResult();
        if (!lib.Online) throw new LibraryOfflineException($"{lib.Dest.Name} is not available");
        var records = lib.LoadRecords(source);
        var dirty = false;
        try
        {
            foreach (var f in Ma3Layout.Scan(sourcePath, source, exclude))
            {
                ct.ThrowIfCancellationRequested();
                if (skipCategories.Contains(Ma3Layout.CategoryOf(f.CloudPath))) continue;
                res.Checked++;
                var errorKey = $"{lib.Dest.Id}|{source.Id}|{f.RelPath}";
                try
                {
                    dirty |= SyncFile(f, source, lib, records, resend, res);
                    lastError.Remove(errorKey);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    if (!lib.Online) throw new LibraryOfflineException($"{lib.Dest.Name} was disconnected");
                    res.Failed++;
                    // Report a stuck file once, not on every pass.
                    if (lastError.GetValueOrDefault(errorKey) != e.Message) Log(Outcome.Failed, $"{f.RelPath}: {e.Message}");
                    lastError[errorKey] = e.Message;
                }
            }
        }
        finally
        {
            if (dirty && lib.Online) lib.SaveRecords(source, records);
            lib.SaveCache();
        }
        return res;
    }

    bool SyncFile(SourceFile f, Source source, Library lib, Dictionary<string, FileRecord> records, bool resend, SyncResult res)
    {
        var fi = new FileInfo(f.FullPath);
        var known = records.GetValueOrDefault(f.RelPath);
        // Some kinds were stored with the other library items before they got a folder of their own.
        var moved = false;
        if (known != null && Ma3Layout.UsedToBe(Ma3Layout.CategoryOf(f.CloudPath), Ma3Layout.CategoryOf(known.CloudPath)))
        {
            var (old, now) = (lib.Exists(known.CloudPath), lib.Exists(f.CloudPath));
            if (old && !now) lib.Move(known.CloudPath, f.CloudPath);
            if (moved = old != now) known.CloudPath = f.CloudPath;
        }
        var missing = resend && !lib.Exists(known?.CloudPath ?? f.CloudPath);
        if (known != null && known.Size == fi.Length && known.Mtime == fi.LastWriteTimeUtc && !missing) return moved;

        var age = DateTime.UtcNow - fi.LastWriteTimeUtc;
        if (age > TimeSpan.Zero && age < SettleTime) { res.Busy++; return moved; }

        var (size, mtime) = (fi.Length, fi.LastWriteTimeUtc);
        var hash = Library.HashFile(f.FullPath);
        fi.Refresh();
        if (!fi.Exists || fi.Length != size || fi.LastWriteTimeUtc != mtime) { res.Busy++; return moved; }

        void Done(string cloudPath) => records[f.RelPath] = new() { Size = size, Mtime = mtime, Hash = hash, CloudPath = cloudPath };

        var target = known?.CloudPath ?? f.CloudPath;
        if (!missing)
        {
            // Same content as last time (only the date changed), or somebody deleted it from the cloud on purpose.
            if (known?.Hash == hash || lib.WasDeleted(target, hash)) { Done(target); return true; }
        }

        if (!lib.Exists(target))
        {
            lib.Store(f.FullPath, target, hash);
            Done(target);
            res.Sent++;
            Log(Outcome.Uploaded, $"{target} → {lib.Dest.Name}");
            return true;
        }

        var cloudHash = lib.HashOf(target);
        if (cloudHash == hash) { Done(target); return true; }

        if (known != null && cloudHash == known.Hash)
        {
            lib.Store(f.FullPath, target, hash);
            Done(target);
            res.Sent++;
            Log(Outcome.Updated, $"{target} → {lib.Dest.Name} (previous version kept)");
            return true;
        }

        // An outdated copy of something the cloud already has a newer version of.
        if (lib.InHistory(target, hash)) { Done(target); return true; }

        // Another laptop may already have sent this very version as a second copy.
        if (lib.FindCopy(f.CloudPath, hash, size) is { } same) { Done(same); return true; }

        // Two different files with one name: keep both rather than guess which one matters.
        var copy = ConflictName(lib, f.CloudPath, source.Name);
        lib.Store(f.FullPath, copy, hash);
        Done(copy);
        res.Sent++;
        Log(Outcome.Conflict, $"{f.CloudPath} was changed in two places. Saved as {Path.GetFileName(copy)} → {lib.Dest.Name}");
        return true;
    }

    static string ConflictName(Library lib, string cloudPath, string who)
    {
        var ext = Path.GetExtension(cloudPath);
        var stem = $"{cloudPath[..^ext.Length]} ({Ma3Layout.SafeName(who)} {DateTime.Now:yyyy-MM-dd HH.mm})";
        var name = stem + ext;
        for (var i = 2; lib.Exists(name); i++) name = $"{stem} {i}{ext}";
        return name;
    }

    /// <summary>Copies a library file, or one of its old versions, to a PC folder or USB stick.</summary>
    /// <param name="name">Name or relative path in the target folder, when it is not a synced one.</param>
    public string Download(Library lib, string cloudPath, CloudVersion? version, string targetPath, Source? source, string? name = null)
    {
        if (!lib.Online) throw new LibraryOfflineException($"{lib.Dest.Name} is not available");
        var from = version?.FullPath ?? lib.Full(cloudPath);
        var target = source == null
            ? Ma3Layout.Under(targetPath, name ?? Path.GetFileName(cloudPath))
            : Ma3Layout.TargetFor(targetPath, cloudPath, source);
        var hash = Library.HashFile(from);
        if (File.Exists(target) && Library.HashFile(target) != hash)
        {
            var ext = Path.GetExtension(target);
            var keep = $"{target[..^ext.Length]} (before download {DateTime.Now:yyyy-MM-dd HH.mm.ss}){ext}";
            File.Move(target, keep);
        }
        Library.CopyVerified(from, target, hash);
        if (source != null)
        {
            // Remember what this copy is based on, so later edits update the cloud file instead of conflicting.
            var records = lib.LoadRecords(source);
            var fi = new FileInfo(target);
            records[Ma3Layout.Rel(targetPath, target)] = new()
                { Size = fi.Length, Mtime = fi.LastWriteTimeUtc, Hash = version == null ? hash : lib.HashOf(cloudPath), CloudPath = cloudPath };
            lib.SaveRecords(source, records);
        }
        Log(Outcome.Downloaded, $"{cloudPath} → {target}");
        return target;
    }
}
