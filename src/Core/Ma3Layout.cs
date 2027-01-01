using System.Text.RegularExpressions;

namespace MACloudSync.Core;

/// <param name="RelPath">Path relative to the source folder, with forward slashes.</param>
public record SourceFile(string FullPath, string RelPath, string CloudPath);

/// <summary>Knows where grandMA3 keeps things, on a Windows PC, a USB stick and a console.</summary>
public static partial class Ma3Layout
{
    public const string Shows = "Showfiles", Backups = "Show Backups", Other = "Other";

    /// <summary>Folder in gma3_library for cloud files that have no home in grandMA3. Never synced back.</summary>
    const string Downloads = "cloud_downloads";

    // Folder inside gma3_library -> category in the cloud. Anything else in gma3_library goes to "Library".
    static readonly (string Folder, string Category)[] LibraryMap =
    [
        ("datapools/macros", "Macros"),
        ("datapools/plugins", "Plugins"),
        ("users", "Users"),
        ("userprofiles", "User Profiles"),
        ("fixturetypes", "Fixture Profiles"),
        ("fixturetyperesources", "Fixture Resources"),
        ("", "Library"),
    ];

    public static readonly string[] Categories =
        [Shows, Backups, .. LibraryMap.Select(m => m.Category), Other];

    [GeneratedRegex(@"^gma3_(\d+(?:\.\d+)+)$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionDir();

    public static string DefaultWindowsRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MALightingTechnology");

    /// <summary>Finds the grandMA3 main folder at or directly below a path, or null.</summary>
    public static string? FindRoot(string path)
    {
        foreach (var c in new[] { path, Path.Combine(path, "grandMA3"), Path.Combine(path, "MALightingTechnology") })
            if (Directory.Exists(Path.Combine(c, "gma3_library")) ||
                Directory.Exists(Path.Combine(c, "shared", "shows")) || VersionDirs(c).Any())
                return c;
        return null;
    }

    static IEnumerable<string> VersionDirs(string root)
    {
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateDirectories(root)
            .Select(d => (d, m: VersionDir().Match(Path.GetFileName(d))))
            .Where(x => x.m.Success)
            .OrderByDescending(x => Version.TryParse(x.m.Groups[1].Value, out var v) ? v : new Version(0, 0))
            .Select(x => x.d);
    }

    /// <summary>onPC keeps shows in a folder per software version; sticks and consoles do not.</summary>
    static string SharedDir(string root) => Path.Combine(VersionDirs(root).FirstOrDefault() ?? root, "shared");

    public static IEnumerable<SourceFile> Scan(string sourcePath, string sourceName, bool ma3Only)
    {
        var root = FindRoot(sourcePath);
        if (root == null)
        {
            if (ma3Only) yield break;
            foreach (var f in Files(sourcePath))
            {
                var rel = Rel(sourcePath, f);
                yield return new(f, rel, IsShow(f) ? $"MA3/{Shows}/{rel}" : $"{Other}/{SafeName(sourceName)}/{rel}");
            }
            yield break;
        }

        foreach (var shared in VersionDirs(root).Append(root).Select(d => Path.Combine(d, "shared")))
            foreach (var (dir, cat) in new[] { ("shows", Shows), ("backups", Backups) })
            {
                var d = Path.Combine(shared, dir);
                foreach (var f in Files(d)) yield return new(f, Rel(sourcePath, f), $"MA3/{cat}/{Rel(d, f)}");
            }

        var lib = Path.Combine(root, "gma3_library");
        foreach (var f in Files(lib))
        {
            var rel = Rel(lib, f);
            // Our own plugin holds this PC's pairing code, so it never goes to the shared library.
            if (Path.GetFileName(f).StartsWith(PluginInstaller.BaseName, StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.StartsWith(Downloads + "/", StringComparison.OrdinalIgnoreCase)) continue;
            var (folder, cat) = LibraryMap.First(m => m.Folder == "" || rel.StartsWith(m.Folder + "/", StringComparison.OrdinalIgnoreCase));
            var rest = folder == "" ? rel : rel[(folder.Length + 1)..];
            yield return new(f, Rel(sourcePath, f), $"MA3/{cat}/{rest}");
        }
    }

    /// <summary>Path inside a grandMA3 main folder where a cloud file belongs, e.g. "gma3_library/users/x.xml".</summary>
    public static string? InstallPath(string cloudPath)
    {
        var p = cloudPath.Split('/', 3);
        if (p[0] == Other && p.Length > 1) return $"gma3_library/{Downloads}/{string.Join('/', p[1..])}";
        if (p.Length < 3 || p[0] != "MA3") return null;
        if (p[1] == Shows) return "shared/shows/" + p[2];
        if (p[1] == Backups) return "shared/backups/" + p[2];
        var m = LibraryMap.FirstOrDefault(x => x.Category == p[1]);
        if (m.Category == null) return null;
        return m.Folder == "" ? $"gma3_library/{p[2]}" : $"gma3_library/{m.Folder}/{p[2]}";
    }

    /// <summary>Full path where a cloud file should be placed on a PC or USB stick.</summary>
    public static string TargetFor(string sourcePath, string cloudPath, bool isUsb)
    {
        var install = InstallPath(cloudPath);
        var root = FindRoot(sourcePath) ?? (isUsb ? Path.Combine(sourcePath, "grandMA3") : null);
        if (root == null || install == null) return Under(sourcePath, cloudPath.Split('/', 3)[^1]);
        return install.StartsWith("shared/") ? Under(SharedDir(root), install["shared/".Length..]) : Under(root, install);
    }

    public static string CategoryOf(string cloudPath)
    {
        var p = cloudPath.Split('/');
        return p[0] == "MA3" && p.Length > 2 ? p[1] : Other;
    }

    /// <summary>Combines a folder and an untrusted relative path, refusing anything that would escape the folder.</summary>
    public static string Under(string root, string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/');
        if (parts.Any(p => p is "" or "." or ".." || p.EndsWith(' ') || p.EndsWith('.') || p.IndexOfAny(BadChars) >= 0 || Reserved().IsMatch(p)))
            throw new ArgumentException($"Not a valid file path: {rel}");
        return Path.Combine([root, .. parts]);
    }

    static readonly char[] BadChars = [.. "<>:\"|?*", .. Enumerable.Range(0, 32).Select(i => (char)i)];

    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    public static string SafeName(string s)
    {
        var n = new string(s.Select(c => BadChars.Contains(c) || c is '/' or '\\' ? '_' : c).ToArray()).Trim(' ', '.');
        return n == "" || Reserved().IsMatch(n) ? "_" + n : n;
    }

    static bool IsShow(string f) => f.EndsWith(".show", StringComparison.OrdinalIgnoreCase);
    public static string Rel(string root, string f) => Path.GetRelativePath(root, f).Replace('\\', '/');

    static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };

    static IEnumerable<string> Files(string dir) => !Directory.Exists(dir) ? [] :
        Directory.EnumerateFiles(dir, "*", Walk).Where(f =>
        {
            var n = Path.GetFileName(f);
            return !n.StartsWith('.') && !n.StartsWith("~") && !n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
        });
}
