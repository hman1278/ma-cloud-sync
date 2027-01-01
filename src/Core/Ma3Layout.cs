using System.Text.RegularExpressions;

namespace MACloudSync.Core;

/// <param name="RelPath">Path relative to the source folder, with forward slashes.</param>
public record SourceFile(string FullPath, string RelPath, string CloudPath);

/// <summary>Knows where grandMA3 keeps things, on a Windows PC, a USB stick and a console.</summary>
public static partial class Ma3Layout
{
    public const string Shows = "Showfiles", Backups = "Show Backups", Other = "Other", Mvr = "MVR", Rest = "Library";

    /// <summary>Folder in gma3_library for cloud files that have no home in grandMA3. Never synced back.</summary>
    const string Downloads = "cloud_downloads";

    /// <param name="Group">Heading in the settings. Empty for the kinds that are on from the start; the others are off until somebody ticks them.</param>
    public record Kind(string Category, string Folder, string Group = "");

    /// <summary>Folders inside gma3_library and their place in the cloud. The first match counts, so a folder inside another one comes first.
    /// The plugin has the same list.</summary>
    public static readonly Kind[] Kinds =
    [
        new("Macros", "datapools/macros"),
        new("Plugins", "datapools/plugins"),
        new("Fixture Profiles", "fixturetypes"),
        new("Fixture Resources", "fixturetyperesources"),
        new("MVR", "mvr"),
        new("Users", "users"),
        new("Sequences", "datapools/sequences", "Pools"),
        new("Groups", "datapools/groups", "Pools"),
        new("Presets", "datapools/presets", "Pools"),
        new("Pages", "datapools/executorpages", "Pools"),
        new("Executor Configurations", "datapools/executorconfigurations", "Pools"),
        new("Layouts", "datapools/layouts", "Pools"),
        new("Timecodes", "datapools/timecodes", "Pools"),
        new("Timers", "datapools/timers", "Pools"),
        new("MAtricks", "datapools/matricks", "Pools"),
        new("Filters", "datapools/filters", "Pools"),
        new("Worlds", "datapools/worlds", "Pools"),
        new("Quickeys", "datapools/quickeys", "Pools"),
        new("Shapes", "datapools/shapes", "Pools"),
        new("Generators", "datapools/generators", "Pools"),
        new("Bitmaps", "datapools/bitmaps", "Pools"),
        new("Data Pools", "datapools", "Pools"),
        new("Appearances", "appearances", "Looks and media"),
        new("Scribbles", "scribbles", "Looks and media"),
        new("Images", "media/images", "Looks and media"),
        new("Symbols", "media/symbols", "Looks and media"),
        new("Videos", "media/videos", "Looks and media"),
        new("Sounds", "media/sounds", "Looks and media"),
        new("Color Themes", "colorthemes", "Looks and media"),
        new("Views", "userprofiles/views", "Parts of a user profile"),
        new("View Buttons", "userprofiles/viewbuttons", "Parts of a user profile"),
        new("Screen Configurations", "userprofiles/screenconfigurations", "Parts of a user profile"),
        new("Cameras", "userprofiles/cameras", "Parts of a user profile"),
        new("Encoder Bars", "userprofiles/encoderbar", "Parts of a user profile"),
        new("Gels", "userprofiles/gels", "Parts of a user profile"),
        new("Keyboard Shortcuts", "userprofiles/keyboardshortcuts", "Parts of a user profile"),
        new("Render Qualities", "userprofiles/renderqualities", "Parts of a user profile"),
        new("Stages", "patch/stages", "Patch, inputs and outputs"),
        new("DMX Curves", "patch/dmxcurves", "Patch, inputs and outputs"),
        new("Patch", "patch", "Patch, inputs and outputs"),
        new("DC Remotes", "inout/dcremotes", "Patch, inputs and outputs"),
        new("MIDI Remotes", "inout/midiremotes", "Patch, inputs and outputs"),
        new("DMX Remotes", "inout/dmxremotes", "Patch, inputs and outputs"),
        new("OSC", "inout/osc", "Patch, inputs and outputs"),
        new("Art-Net", "inout/artnet", "Patch, inputs and outputs"),
        new("sACN", "inout/sacn", "Patch, inputs and outputs"),
        new("Output Configurations", "inout/outputconfigurations", "Patch, inputs and outputs"),
        new("Device Configurations", "inout/deviceconfigurations", "Patch, inputs and outputs"),
        new("Agendas", "agendas", "Show and network"),
        new("Template Shows", "templateshows", "Show and network"),
        new("Network Keys", "netkeys", "Show and network"),
        new("Certificates", "certificates", "Show and network"),
        new("User Profiles", "userprofiles"),
        new(Rest, ""),
    ];

    /// <summary>Kinds that are only synced when somebody asks for them.</summary>
    public static readonly string[] Optional = [.. Kinds.Where(k => k.Group != "").Select(k => k.Category)];

    public static readonly string[] Standard = [Shows, Backups, .. Kinds.Where(k => k.Group == "").Select(k => k.Category), Other];

    public static readonly string[] Categories = [.. Standard, .. Optional];

    /// <summary>Whether files of the first kind were stored as the second one before they got a folder of their own.</summary>
    public static bool UsedToBe(string now, string before) =>
        now == Mvr ? before is Rest or Other : before is Rest or "User Profiles" && Optional.Contains(now);

    /// <summary>Name to show for a cloud folder.</summary>
    public static string Label(string category) => category switch { Rest => "Other library items", Other => "Files from other folders", _ => category };

    /// <summary>The cloud folder for a name somebody typed, or null when it cannot be used. Names grandMA3 uses keep their spelling.</summary>
    public static string? FolderName(string typed, IEnumerable<string> existing)
    {
        typed = typed.Trim();
        if (typed.Length is 0 or > 40 || typed[0] is '_' or '.' || SafeName(typed) != typed) return null;
        var name = Categories.Concat(existing).FirstOrDefault(c => c.Equals(typed, StringComparison.OrdinalIgnoreCase)) ?? typed;
        return name is Other or Rest or Backups ? null : name;
    }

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

    // An installed copy of our own plugin holds this PC's pairing code, so it never goes to the shared library.
    static bool IsOurPlugin(string f) => Path.GetFileName(f).StartsWith(PluginInstaller.BaseName, StringComparison.OrdinalIgnoreCase)
        && Path.GetExtension(f).ToLowerInvariant() is ".lua" or ".xml";

    /// <param name="exclude">Folders inside this one that are synced separately.</param>
    public static IEnumerable<SourceFile> Scan(string sourcePath, Source source, IReadOnlyCollection<string>? exclude = null) =>
        ScanAll(sourcePath, source).Where(f => !IsOurPlugin(f.FullPath) && (exclude == null || !exclude.Any(e => Inside(f.FullPath, e))));

    public static bool Inside(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static IEnumerable<SourceFile> ScanAll(string sourcePath, Source source)
    {
        if (source.Category != "")
        {
            foreach (var f in Files(sourcePath)) yield return new(f, Rel(sourcePath, f), $"MA3/{source.Category}/{Rel(sourcePath, f)}");
            yield break;
        }
        var root = FindRoot(sourcePath);
        if (root == null)
        {
            if (source.Kind != SourceKind.Folder) yield break;
            foreach (var f in Files(sourcePath))
            {
                var rel = Rel(sourcePath, f);
                yield return new(f, rel, IsShow(f) ? $"MA3/{Shows}/{rel}" : IsMvr(f) ? $"MA3/{Mvr}/{rel}" : $"{Other}/{SafeName(source.Name)}/{rel}");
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
            if (rel.StartsWith(Downloads + "/", StringComparison.OrdinalIgnoreCase)) continue;
            var (cat, folder, _) = Kinds.First(m => m.Folder == "" || rel.StartsWith(m.Folder + "/", StringComparison.OrdinalIgnoreCase));
            if (folder is "" or "patch" && IsMvr(f)) (cat, folder) = (Mvr, "");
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
        var m = Kinds.FirstOrDefault(x => x.Category == p[1]);
        if (m == null) return $"gma3_library/{Downloads}/{p[1]}/{p[2]}"; // a folder somebody made up
        return m.Folder == "" ? $"gma3_library/{p[2]}" : $"gma3_library/{m.Folder}/{p[2]}";
    }

    /// <summary>Full path where a cloud file should be placed on a PC or USB stick.</summary>
    public static string TargetFor(string sourcePath, string cloudPath, Source source)
    {
        if (source.Category != "") return Under(sourcePath, cloudPath.Split('/', 3)[^1]);
        var install = InstallPath(cloudPath);
        var root = FindRoot(sourcePath) ?? (source.Kind == SourceKind.Usb ? Path.Combine(sourcePath, "grandMA3") : null);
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
    static bool IsMvr(string f) => f.EndsWith(".mvr", StringComparison.OrdinalIgnoreCase);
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
