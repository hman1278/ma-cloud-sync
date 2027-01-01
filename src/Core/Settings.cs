using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MACloudSync.Core;

public enum SourceKind { Folder, Usb, Console }

public class Source
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public SourceKind Kind { get; set; }
    /// <summary>Folder path. Empty for USB sticks, whose drive letter can change.</summary>
    public string Path { get; set; } = "";
    /// <summary>Volume serial number that identifies a USB stick.</summary>
    public string VolumeId { get; set; } = "";
    /// <summary>Cloud folder that everything in this folder goes to, e.g. "MVR". Empty: sorted by where and what the files are.</summary>
    public string Category { get; set; } = "";
}

public class Destination
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

public class Settings
{
    public List<Source> Sources { get; set; } = [];
    public Destination? OneDrive { get; set; }
    public Destination? Nas { get; set; }
    public HashSet<string> SkippedCategories { get; set; } = [Ma3Layout.Backups];
    /// <summary>Kinds from Ma3Layout.Optional that somebody switched on.</summary>
    public HashSet<string> AlsoSync { get; set; } = [];
    [JsonIgnore] public HashSet<string> Skipped => [.. SkippedCategories, .. Ma3Layout.Optional.Except(AlsoSync)];
    /// <summary>Where files were last downloaded to.</summary>
    public string DownloadFolder { get; set; } = "";
    /// <summary>Name the plugin shows for this computer.</summary>
    [JsonIgnore] public string StationName { get; set; } = Environment.MachineName;
    /// <summary>Public GitHub project ("owner/name") that new versions come from. Empty switches online updates off.</summary>
    public string UpdateSource { get; set; } = "hman1278/ma-cloud-sync";
    public bool AllowNetwork { get; set; }
    public int Port { get; set; } = 8650;
    public string PairingCode { get; set; } = RandomNumberGenerator.GetString("ABCDEFGHJKMNPQRSTUVWXYZ23456789", 8);

    [JsonIgnore] public IEnumerable<Destination> Destinations => new[] { OneDrive, Nas }.OfType<Destination>();

    public static string DataDir { get; set; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MACloudSync");

    static string File => System.IO.Path.Combine(DataDir, "settings.json");

    public static Settings Load() => Json.Read<Settings>(File) ?? new();
    public void Save() => Json.Write(File, this);
}

public static class Json
{
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Opt); }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection rather than silently overwriting it.
            try { File.Copy(path, path + ".broken", true); } catch (IOException) { }
            return null;
        }
    }

    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Opt));
        File.Move(tmp, path, true);
    }
}
