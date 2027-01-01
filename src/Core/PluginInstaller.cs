using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace MACloudSync.Core;

public static partial class PluginInstaller
{
    public const string BaseName = "MACloudSync";

    static string Resource(string name)
    {
        using var r = new StreamReader(typeof(PluginInstaller).Assembly.GetManifestResourceStream(name)!);
        return r.ReadToEnd();
    }

    [GeneratedRegex(@"^local VERSION = ""(\d+\.\d+\.\d+)""", RegexOptions.Multiline)]
    private static partial Regex VersionLine();

    /// <summary>Version of the plugin that comes with this app.</summary>
    public static string Version { get; } = VersionLine().Match(Resource(BaseName + ".lua")).Groups[1].Value;

    /// <summary>Whether a plugin works with this app: the first two numbers must be the same.</summary>
    public static bool Fits(string plugin) => System.Version.TryParse(plugin, out var p) && System.Version.Parse(Version) is var v && (p.Major, p.Minor) == (v.Major, v.Minor);

    /// <summary>Version of the plugin in a grandMA3 folder, or null when it is not there.</summary>
    public static string? InstalledVersion(string root)
    {
        var f = Path.Combine(root, "gma3_library", "datapools", "plugins", BaseName + ".lua");
        return File.Exists(f) && VersionLine().Match(File.ReadAllText(f)) is { Success: true } m ? m.Groups[1].Value : null;
    }

    /// <summary>Writes the plugin with this PC's address and code filled in. Returns the folder it went to.</summary>
    public static string Install(string sourcePath, bool isUsb, string host, int port, string code)
    {
        var root = Ma3Layout.FindRoot(sourcePath) ?? (isUsb ? Path.Combine(sourcePath, "grandMA3") : sourcePath);
        var dir = Path.Combine(root, "gma3_library", "datapools", "plugins");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, BaseName + ".lua"), Resource(BaseName + ".lua")
            .Replace("@HOST@", host).Replace("@PORT@", port.ToString()).Replace("@CODE@", code));
        File.WriteAllText(Path.Combine(dir, BaseName + ".xml"), Resource(BaseName + ".xml"));
        return dir;
    }

    /// <summary>IPv4 addresses of this PC, wired first. Empty when they cannot be determined.</summary>
    public static List<string> LocalAddresses()
    {
        IEnumerable<IPAddress> all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .OrderByDescending(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).ToList();
        }
        catch (NetworkInformationException)
        {
            try { all = Dns.GetHostAddresses(Dns.GetHostName()); }
            catch (SocketException) { return []; }
        }
        return all.Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            .Select(a => a.ToString()).Where(a => !a.StartsWith("169.254.")).Distinct().ToList();
    }
}
