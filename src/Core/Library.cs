using System.Security.Cryptography;
using System.Text;

namespace MACloudSync.Core;

public class FileRecord
{
    public long Size { get; set; }
    public DateTime Mtime { get; set; }
    public string Hash { get; set; } = "";
    public string CloudPath { get; set; } = "";
}

public record CloudFile(string Path, long Size, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Category => Ma3Layout.CategoryOf(Path);
}

public record CloudVersion(string FullPath, string When, long Size);

public class LibraryOfflineException(string message) : IOException(message);

/// <summary>
/// One cloud location (a OneDrive folder or a NAS folder).
/// Replaced versions move to _History and deleted files to _Deleted, so nothing is lost by syncing.
/// </summary>
public class Library(Destination dest)
{
    const string Meta = ".macloud", History = "_History", Deleted = "_Deleted";
    readonly string cachePath = Path.Combine(Settings.DataDir, "state", dest.Id, "cloudhashes.json");
    Dictionary<string, FileRecord>? hashes;

    public Destination Dest => dest;
    string Marker => Path.Combine(dest.Path, Meta, "library.json");

    /// <summary>The marker file tells "everything was deleted" apart from "the drive is not there".</summary>
    public bool Online => File.Exists(Marker);

    public static void Initialize(string path)
    {
        Directory.CreateDirectory(path);
        var marker = Path.Combine(path, Meta, "library.json");
        if (!File.Exists(marker)) Json.Write(marker, new Dictionary<string, string> { ["format"] = "1" });
    }

    // ---- pairing code, shared so the plugin can switch between crew laptops and a hub -------------

    string CodeFile => Path.Combine(dest.Path, Meta, "pairing.json");
    public string? PairingCode => Json.Read<Dictionary<string, string>>(CodeFile)?.GetValueOrDefault("code");
    public void SavePairingCode(string code) => Json.Write(CodeFile, new Dictionary<string, string> { ["code"] = code });

    public string Full(string cloudPath) => Ma3Layout.Under(dest.Path, cloudPath);
    public bool Exists(string cloudPath) => File.Exists(Full(cloudPath));

    public List<CloudFile> List()
    {
        if (!Online) throw new LibraryOfflineException($"{dest.Name} is not available");
        var list = new List<CloudFile>();
        foreach (var top in new[] { "MA3", Ma3Layout.Other })
        {
            var dir = new DirectoryInfo(Path.Combine(dest.Path, top));
            if (!dir.Exists) continue;
            foreach (var f in dir.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                if (!f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith('.'))
                    list.Add(new(Ma3Layout.Rel(dest.Path, f.FullName), f.Length, f.LastWriteTimeUtc));
        }
        return list;
    }

    // ---- content hashes -------------------------------------------------------------------------

    Dictionary<string, FileRecord> Hashes => hashes ??=
        new(Json.Read<Dictionary<string, FileRecord>>(cachePath) ?? [], StringComparer.OrdinalIgnoreCase);

    public string HashOf(string cloudPath)
    {
        var fi = new FileInfo(Full(cloudPath));
        if (Hashes.TryGetValue(cloudPath, out var r) && r.Size == fi.Length && r.Mtime == fi.LastWriteTimeUtc) return r.Hash;
        var h = HashFile(fi.FullName);
        Remember(cloudPath, h);
        return h;
    }

    void Remember(string cloudPath, string hash)
    {
        var fi = new FileInfo(Full(cloudPath));
        Hashes[cloudPath] = new() { Size = fi.Length, Mtime = fi.LastWriteTimeUtc, Hash = hash };
    }

    public void SaveCache() { if (hashes != null) Json.Write(cachePath, hashes); }

    // Never lock out grandMA3: it must be able to save over a file while we are reading it.
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 17, FileOptions.SequentialScan);

    public static string HashFile(string path)
    {
        using var s = OpenShared(path);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    /// <summary>Copies through a temporary file so a pulled stick or lost network never leaves half a show behind.</summary>
    public static void CopyVerified(string from, string to, string expectedHash)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var tmp = $"{to}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using (var i = OpenShared(from))
                using (var o = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buf = new byte[1 << 17];
                    int n;
                    while ((n = i.Read(buf)) > 0) { sha.AppendData(buf, 0, n); o.Write(buf, 0, n); }
                    o.Flush(true);
                }
                if (Convert.ToHexStringLower(sha.GetHashAndReset()) != expectedHash)
                    throw new IOException("The file changed while it was being copied");
            }
            File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(from));
            File.Move(tmp, to, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    /// <summary>An existing "Name (laptop date)" copy with exactly this content, if there is one.</summary>
    public string? FindCopy(string cloudPath, string hash, long size)
    {
        var full = Full(cloudPath);
        var ext = Path.GetExtension(full);
        var start = Path.GetFileNameWithoutExtension(full) + " (";
        return new DirectoryInfo(Path.GetDirectoryName(full)!).EnumerateFiles()
            .Where(f => f.Length == size && f.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase) && f.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            .Select(f => Ma3Layout.Rel(dest.Path, f.FullName)).FirstOrDefault(p => HashOf(p) == hash);
    }

    // ---- writing --------------------------------------------------------------------------------

    public void Store(string localFile, string cloudPath, string hash)
    {
        if (Exists(cloudPath)) Archive(cloudPath);
        CopyVerified(localFile, Full(cloudPath), hash);
        Remember(cloudPath, hash);
    }

    string HistoryDir(string cloudPath) => Ma3Layout.Under(Path.Combine(dest.Path, History), cloudPath);

    void Archive(string cloudPath)
    {
        var hash = HashOf(cloudPath);
        if (InHistory(cloudPath, hash)) return;
        var dir = HistoryDir(cloudPath);
        Directory.CreateDirectory(dir);
        // The hash in the name lets us recognise an old version without downloading it.
        var name = $"{DateTime.Now:yyyy-MM-dd HH.mm.ss.fff} {hash[..16]}{Path.GetExtension(cloudPath)}";
        File.Copy(Full(cloudPath), Path.Combine(dir, name), true);
    }

    public bool InHistory(string cloudPath, string hash) =>
        Directory.Exists(HistoryDir(cloudPath)) && Directory.EnumerateFiles(HistoryDir(cloudPath), $"*{hash[..16]}*").Any();

    public List<CloudVersion> Versions(string cloudPath) =>
        !Directory.Exists(HistoryDir(cloudPath)) ? [] :
        new DirectoryInfo(HistoryDir(cloudPath)).GetFiles().OrderByDescending(f => f.Name)
            .Select(f => new CloudVersion(f.FullName, f.LastWriteTime.ToString("d MMM yyyy HH:mm"), f.Length)).ToList();

    /// <summary>Gives a file and its versions another place in the library.</summary>
    public void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(to))!);
        File.Move(Full(from), Full(to));
        var (oldHist, newHist) = (HistoryDir(from), HistoryDir(to));
        if (Directory.Exists(oldHist) && !Directory.Exists(newHist))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(newHist)!);
            Directory.Move(oldHist, newHist);
        }
        if (Hashes.Remove(from, out var h)) Hashes[to] = h;
    }

    /// <summary>Cloud folders that somebody made up, next to the ones for grandMA3.</summary>
    public List<string> OwnFolders()
    {
        var d = Path.Combine(dest.Path, "MA3");
        return !Directory.Exists(d) ? [] : Directory.EnumerateDirectories(d).Select(x => Path.GetFileName(x)!)
            .Where(n => !Ma3Layout.Categories.Contains(n, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Moves a file and its versions to _Deleted and remembers it, so no laptop or stick brings it back.</summary>
    public void Delete(string cloudPath)
    {
        if (!Online) throw new LibraryOfflineException($"{dest.Name} is not available");
        if (!Exists(cloudPath)) return;
        MarkDeleted(cloudPath, HashOf(cloudPath)[..16]);
        var bin = Path.Combine(dest.Path, Deleted, DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss.fff"));
        var to = Ma3Layout.Under(bin, cloudPath);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var hist = HistoryDir(cloudPath);
        if (Directory.Exists(hist))
        {
            foreach (var f in Directory.EnumerateFiles(hist)) MarkDeleted(cloudPath, Path.GetFileName(f).Split(' ')[^1].Split('.')[0]);
            Directory.Move(hist, to + " (old versions)");
        }
        File.Move(Full(cloudPath), to);
        Hashes.Remove(cloudPath);
        SaveCache();
    }

    public void EmptyDeleted()
    {
        var d = Path.Combine(dest.Path, Deleted);
        if (Online && Directory.Exists(d)) Directory.Delete(d, true);
    }

    string DeletedMark(string cloudPath, string shortHash) => Path.Combine(dest.Path, Meta, "deleted",
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(cloudPath.ToLowerInvariant() + "|" + shortHash)))[..32]);

    void MarkDeleted(string cloudPath, string shortHash)
    {
        var m = DeletedMark(cloudPath, shortHash);
        Directory.CreateDirectory(Path.GetDirectoryName(m)!);
        File.WriteAllText(m, cloudPath);
    }

    public bool WasDeleted(string cloudPath, string hash) => File.Exists(DeletedMark(cloudPath, hash[..16]));

    // ---- what each source already sent ----------------------------------------------------------

    // Sticks and consoles move between crew laptops, so their record travels with the library.
    string RecordsPath(Source s) => s.Kind == SourceKind.Folder
        ? Path.Combine(Settings.DataDir, "state", dest.Id, s.Id + ".json")
        : Path.Combine(dest.Path, Meta, "sources", SharedId(s) + ".json");

    static string SharedId(Source s) => Ma3Layout.SafeName(s.Kind == SourceKind.Usb ? "usb-" + s.VolumeId : "console-" + s.Name);

    public Dictionary<string, FileRecord> LoadRecords(Source s) =>
        new(Json.Read<Dictionary<string, FileRecord>>(RecordsPath(s)) ?? [], StringComparer.OrdinalIgnoreCase);

    public void SaveRecords(Source s, Dictionary<string, FileRecord> r) => Json.Write(RecordsPath(s), r);
}
