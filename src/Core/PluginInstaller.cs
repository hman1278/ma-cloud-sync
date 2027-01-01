using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MACloudSync.Core;

public static class PluginInstaller
{
    public const string BaseName = "MACloudSync";

    static string Resource(string name)
    {
        using var r = new StreamReader(typeof(PluginInstaller).Assembly.GetManifestResourceStream(name)!);
        return r.ReadToEnd();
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
