using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace MACloudSync.Core;

public record Volume(string Id, string Label, string Root);

public interface IVolumes { List<Volume> List(); }

[SupportedOSPlatform("windows")]
public partial class WindowsVolumes : IVolumes
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformationW(string root, StringBuilder? name, int nameLen, out uint serial,
        out uint maxLen, out uint flags, StringBuilder? fs, int fsLen);

    public List<Volume> List()
    {
        var res = new List<Volume>();
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                // USB SSDs report themselves as fixed disks, so those count once they hold a grandMA3 folder.
                var usable = d.DriveType == DriveType.Removable ||
                    d.DriveType == DriveType.Fixed && !d.Name.Equals(system, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(Path.Combine(d.Name, "grandMA3"));
                if (!usable || !d.IsReady) continue;
                if (!GetVolumeInformationW(d.Name, null, 0, out var serial, out _, out _, null, 0)) continue;
                res.Add(new(serial.ToString("X8"), d.VolumeLabel == "" ? "USB drive" : d.VolumeLabel, d.Name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // pulled out while we looked
        }
        return res;
    }
}

/// <summary>Treats each subfolder of a folder as a stick. Used for development and tests off Windows.</summary>
public class FolderVolumes(string? dir) : IVolumes
{
    public List<Volume> List() => !Directory.Exists(dir) ? [] :
        Directory.GetDirectories(dir).Select(d => new Volume(Path.GetFileName(d), Path.GetFileName(d), d)).ToList();
}
