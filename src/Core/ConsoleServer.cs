using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MACloudSync.Core;

/// <summary>
/// Tiny HTTP server for the grandMA3 plugin. MA3's Lua has plain sockets but no HTTPS, so it cannot talk to
/// OneDrive itself; it talks to this app instead. Listens on this PC only unless network access is switched on.
/// </summary>
public sealed class ConsoleServer(SyncService sync) : IDisposable
{
    static readonly Version AppVersion = typeof(ConsoleServer).Assembly.GetName().Version!;
    const long MaxUpload = 4L << 30;
    TcpListener? listener;
    UdpClient? finder;
    readonly SemaphoreSlim slots = new(16);
    readonly ConcurrentDictionary<IPAddress, (int Count, DateTime Until)> badCodes = new();

    public string? Error { get; private set; }

    public void Restart()
    {
        listener?.Dispose();
        finder?.Dispose();
        Error = null;
        var l = new TcpListener(sync.Settings.AllowNetwork ? IPAddress.Any : IPAddress.Loopback, sync.Settings.Port);
        try { l.Start(); }
        catch (SocketException e) { Error = $"Port {sync.Settings.Port} is in use ({e.Message})"; listener = null; return; }
        listener = l;
        _ = Accept(l);
        try
        {
            finder = new UdpClient(new IPEndPoint(sync.Settings.AllowNetwork ? IPAddress.Any : IPAddress.Loopback, sync.Settings.Port));
            _ = AnswerFinders(finder);
        }
        catch (SocketException) { } // only "Find automatically" is lost; typing the address still works
    }

    /// <summary>Answers the plugin's "who is there?" broadcast, so nobody has to type an IP address.</summary>
    async Task AnswerFinders(UdpClient u)
    {
        while (true)
        {
            try
            {
                var q = await u.ReceiveAsync();
                if (Encoding.ASCII.GetString(q.Buffer) != "MACLOUDSYNC?") continue;
                await u.SendAsync(Encoding.UTF8.GetBytes($"MACLOUDSYNC\t{sync.Settings.StationName}\t{sync.Settings.Port}"), q.RemoteEndPoint);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (u.Client == null) return; } // e.g. the asker has already gone
        }
    }

    async Task Accept(TcpListener l)
    {
        while (true)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { return; }
            if (!slots.Wait(0)) { c.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { using (c) await Handle(c); }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { }
                finally { slots.Release(); }
            });
        }
    }

    record Request(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers);

    async Task Handle(TcpClient client)
    {
        client.SendTimeout = 30000;
        using var stream = client.GetStream();
        var ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
        using var headerTimeout = new CancellationTokenSource(10000);
        if (await ReadRequest(stream, headerTimeout.Token) is not { } req) return;

        if (badCodes.TryGetValue(ip, out var bad) && bad.Count >= 5 && bad.Until > DateTime.UtcNow)
        { await Reply(stream, 429, "Too many wrong codes. Wait a minute."); return; }
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(req.Headers.GetValueOrDefault("x-code", "")),
                Encoding.UTF8.GetBytes(sync.Settings.PairingCode)))
        {
            badCodes.AddOrUpdate(ip, (1, DateTime.UtcNow.AddMinutes(1)),
                (_, b) => (b.Until < DateTime.UtcNow ? 1 : b.Count + 1, DateTime.UtcNow.AddMinutes(1)));
            await Reply(stream, 403, "Wrong pairing code"); return;
        }
        badCodes.TryRemove(ip, out _);

        try { await Route(req, stream, IPAddress.IsLoopback(ip)); }
        catch (ArgumentException e) { await Reply(stream, 400, e.Message); }
        catch (Exception e) when (e is LibraryOfflineException or UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)
        { await Reply(stream, 503, e.Message); }
    }

    async Task Route(Request req, NetworkStream stream, bool local)
    {
        var console = req.Headers.GetValueOrDefault("x-console", "console");
        var path = req.Query.GetValueOrDefault("path", "");
        // Plugin and app must be the same 1.7.x. Plugins before 1.7.2 did not send their version.
        var plugin = req.Headers.GetValueOrDefault("x-plugin", "");
        if (!PluginInstaller.Fits(plugin) && (plugin == "" || req.Path != "/hello"))
        {
            await Reply(stream, 426, $"This plugin{(plugin == "" ? "" : " " + plugin)} does not work with app {AppVersion.ToString(3)}. Install the plugin from the app again.");
            return;
        }
        switch (req.Method, req.Path)
        {
            case ("GET", "/ping"):
                await Reply(stream, 200, sync.Settings.StationName);
                break;

            case ("GET", "/hello"): // the plugin compares the versions and explains what to do
                await Reply(stream, 200, $"{sync.Settings.StationName}\t{AppVersion.ToString(3)}\t{PluginInstaller.Version}");
                break;

            case ("POST", "/local") when local:
                var r = sync.SyncLocalFile(path);
                if (r == null) await Reply(stream, 404, "That folder is not being synced");
                else await ReplyReport(stream, r);
                break;

            case ("PUT", "/file"):
                if (!(path.StartsWith("shared/shows/") || path.StartsWith("shared/backups/") || path.StartsWith("gma3_library/")))
                    throw new ArgumentException("Unexpected path");
                Ma3Layout.Under(Path.GetTempPath(), path); // validates before we accept the body
                if (!long.TryParse(req.Headers.GetValueOrDefault("content-length"), out var length) || length < 0 || length > MaxUpload)
                    throw new ArgumentException("Bad length");
                var dir = Path.Combine(Settings.DataDir, "incoming");
                Directory.CreateDirectory(dir);
                var tmp = Path.Combine(dir, Guid.NewGuid().ToString("N"));
                try
                {
                    await using (var f = File.Create(tmp)) await CopyExactly(stream, f, length);
                    var report = sync.ReceiveFromConsole(console, path, tmp);
                    if (report.Any(x => x.Ok)) Remember(console, path, req.Headers.GetValueOrDefault("x-stamp", ""));
                    await ReplyReport(stream, report);
                }
                finally { File.Delete(tmp); }
                break;

            case ("GET", "/sent"):
                lock (sentLock) path = string.Join("\n", Sent(console).Select(x => $"{x.Key}\t{x.Value}"));
                await Reply(stream, 200, path);
                break;

            case ("GET", "/also"): // optional kinds to include in "Sync everything"
                await Reply(stream, 200, string.Join("\n", sync.Settings.AlsoSync));
                break;

            case ("GET", "/list"):
            {
                var lib = sync.FirstOnline() ?? throw new LibraryOfflineException("No cloud folder is available");
                var category = req.Query.GetValueOrDefault("category", "");
                var files = lib.List().Where(f => Ma3Layout.InstallPath(f.Path) != null && (category == "" || f.Category == category)).OrderByDescending(f => f.Modified);
                await Reply(stream, 200, string.Join("\n", files.Select(f =>
                    $"{f.Path}\t{Ma3Layout.InstallPath(f.Path)}\t{f.Size}\t{f.Modified.ToLocalTime():yyyy-MM-dd HH:mm}")));
                break;
            }
            case ("GET", "/file"):
            {
                var lib = sync.FirstOnline() ?? throw new LibraryOfflineException("No cloud folder is available");
                if (!path.StartsWith("MA3/") && !path.StartsWith("Other/")) throw new ArgumentException("Unexpected path");
                await using (var f = Library.OpenShared(lib.Full(path)))
                {
                    await Head(stream, 200, f.Length);
                    await CopyExactly(f, stream, f.Length);
                }
                sync.ConsoleDownloaded(console, path, lib);
                break;
            }
            default:
                await Reply(stream, 404, "Not found");
                break;
        }
    }

    // Size and date of what each console already sent, so "Sync everything" only sends what changed.
    readonly Lock sentLock = new();
    static string SentFile(string console) => Path.Combine(Settings.DataDir, "sent", Ma3Layout.SafeName(console) + ".json");
    static Dictionary<string, string> Sent(string console) => Json.Read<Dictionary<string, string>>(SentFile(console)) ?? [];

    void Remember(string console, string path, string stamp)
    {
        lock (sentLock)
        {
            var sent = Sent(console);
            if (stamp == "") sent.Remove(path); else sent[path] = stamp;
            Json.Write(SentFile(console), sent);
        }
    }

    static Task ReplyReport(NetworkStream s, List<(string Destination, bool Ok, string Message)> r) =>
        r.Count == 0 ? Reply(s, 503, "No cloud folder is set up in MA Cloud Sync yet")
        : Reply(s, r.Any(x => x.Ok) ? 200 : 503, string.Join("\n", r.Select(x => $"{x.Destination}: {x.Message}")));

    static async Task CopyExactly(Stream from, Stream to, long length)
    {
        var buf = new byte[1 << 16];
        while (length > 0)
        {
            using var idle = new CancellationTokenSource(30000);
            var n = await from.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, length)), idle.Token);
            if (n == 0) throw new IOException("Connection closed early");
            await to.WriteAsync(buf.AsMemory(0, n), idle.Token);
            length -= n;
        }
    }

    static async Task<Request?> ReadRequest(Stream s, CancellationToken ct)
    {
        // One byte at a time so none of the body is swallowed; headers are tiny.
        var head = new List<byte>(512);
        var b = new byte[1];
        while (head.Count < 8192)
        {
            if (await s.ReadAsync(b, ct) == 0) return null;
            head.Add(b[0]);
            if (head.Count >= 4 && head[^1] == '\n' && head[^2] == '\r' && head[^3] == '\n') break;
        }
        var lines = Encoding.UTF8.GetString([.. head]).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3) return null;
        var url = first[1].Split('?', 2);
        var query = new Dictionary<string, string>();
        if (url.Length == 2)
            foreach (var kv in url[1].Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2))
                query[kv[0]] = Uri.UnescapeDataString(kv[1]);
        var headers = new Dictionary<string, string>();
        foreach (var h in lines.Skip(1).Select(l => l.Split(':', 2)).Where(h => h.Length == 2))
            headers[h[0].Trim().ToLowerInvariant()] = h[1].Trim();
        return new(first[0], url[0], query, headers);
    }

    static Task Head(Stream s, int status, long length) => s.WriteAsync(Encoding.ASCII.GetBytes(
        $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n")).AsTask();

    static async Task Reply(Stream s, int status, string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        await Head(s, status, body.Length);
        await s.WriteAsync(body);
    }

    public void Dispose() { listener?.Dispose(); finder?.Dispose(); }
}
