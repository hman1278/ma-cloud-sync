using System.Runtime.Versioning;
using MACloudSync.Core;
using Microsoft.Win32;

namespace MACloudSync.App;

/// <summary>The few things that depend on Windows itself.</summary>
static class Windows
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "MACloudSync";

    public static Settings FirstRun(Settings s)
    {
        if (File.Exists(Path.Combine(Settings.DataDir, "settings.json"))) return s;
        if (Ma3Layout.FindRoot(Ma3Layout.DefaultWindowsRoot) is { } root)
            s.Sources.Add(new() { Name = Environment.MachineName, Path = root });
        s.Save();
        return s;
    }

    /// <summary>OneDrive folders of the accounts signed in on this PC.</summary>
    public static List<string> OneDriveFolders()
    {
        var found = new[] { "OneDriveCommercial", "OneDriveConsumer", "OneDrive" }.Select(Environment.GetEnvironmentVariable).ToList();
        if (OperatingSystem.IsWindows()) found.AddRange(FromRegistry());
        return found.OfType<string>().Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    [SupportedOSPlatform("windows")]
    static List<string?> FromRegistry()
    {
        using var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
        var res = new List<string?>();
        foreach (var n in accounts?.GetSubKeyNames() ?? [])
        {
            using var k = accounts!.OpenSubKey(n);
            res.Add(k?.GetValue("UserFolder") as string);
        }
        return res;
    }

    /// <summary>After starting a new version from another folder, Windows should start that one from now on.</summary>
    public static void RefreshAutoStart()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        if (k?.GetValue(RunName) != null && !StartsWithWindows) StartsWithWindows = true;
    }

    /// <summary>After an in-app update, makes the list of installed apps in Windows show the right version.</summary>
    public static void RefreshInstalledVersion()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\MACloudSync", true);
        if (k?.GetValue("InstallLocation") is string dir && Path.Combine(dir, "MACloudSync.exe").Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            k.SetValue("DisplayVersion", Updater.Current.ToString());
    }

    public static bool StartsWithWindows
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunName) is string v && v.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            if (!OperatingSystem.IsWindows()) return;
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" --minimized{Updater.KeepFlags}");
            else k.DeleteValue(RunName, false);
        }
    }
}
