using System.Diagnostics;
using System.Reflection;
using MACloudSync.Core;

namespace MACloudSync.App;

/// <summary>Replaces the running .exe with a newer one. Settings live elsewhere, so they are kept.</summary>
static class Updater
{
    public static Version Current { get; } = Short(Assembly.GetExecutingAssembly().GetName().Version!);
    static string Running => Path.Combine(Settings.DataDir, "running.txt");

    /// <summary>Options that must survive a restart.</summary>
    public static string KeepFlags => Environment.GetCommandLineArgs().Contains("--software-rendering") ? " --software-rendering" : "";

    static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    static byte[]? Key()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("update.key");
        if (s == null) return null;
        var key = new byte[s.Length];
        s.ReadExactly(key);
        return key;
    }

    /// <summary>Opens an update file. Returns a checked local copy of the new app and its version.</summary>
    public static (string Exe, Version Version) Prepare(string file)
    {
        var copy = Path.Combine(Directory.CreateTempSubdirectory("macloudsync").FullName, "MACloudSync.exe");
        UpdateFile.Extract(file, copy, Key());
        var info = FileVersionInfo.GetVersionInfo(copy);
        if (info.ProductName != "MA Cloud Sync" || !Version.TryParse(info.FileVersion, out var v)) throw new IOException("That file is not MA Cloud Sync.");
        return (copy, Short(v));
    }

    /// <summary>An update that was downloaded in the background.</summary>
    public static string Waiting => Path.Combine(Settings.DataDir, "update" + UpdateFile.Extension);

    /// <param name="hidden">Start the new version in the tray, without its window.</param>
    public static void Install(string newExe, bool hidden = false)
    {
        var me = Environment.ProcessPath!;
        var old = me + ".old";
        File.Copy(newExe, me + ".new", true);
        if (File.Exists(old)) File.Delete(old);
        File.Move(me, old); // Windows lets a running .exe be renamed, but not overwritten
        try { File.Move(me + ".new", me); }
        catch { File.Move(old, me); throw; }
        Process.Start(new ProcessStartInfo(me, "--take-over" + (hidden ? " --minimized" : "") + KeepFlags) { UseShellExecute = true });
    }

    public static void Started()
    {
        try
        {
            Directory.CreateDirectory(Settings.DataDir);
            File.WriteAllText(Running, Current.ToString());
            File.Delete(Environment.ProcessPath + ".old");
            if (File.Exists(Environment.ProcessPath + ".new")) File.Delete(Environment.ProcessPath + ".new");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still closing; removed next time
    }

    /// <summary>True when the copy that is already running is older than this one. Version 1.0 left no note.</summary>
    public static bool RunningIsOlder => !File.Exists(Running) || !Version.TryParse(File.ReadAllText(Running), out var v) || v < Current;

    public static void CloseOthers(Mutex mutex, EventWaitHandle quit)
    {
        quit.Set();
        if (Wait(mutex, 6000)) { quit.Reset(); return; }
        // Version 1.0 does not listen for that. Files are always written via a temporary copy, so ending it is safe.
        foreach (var p in Process.GetProcesses().Where(p => p.ProcessName.StartsWith("MACloudSync", StringComparison.OrdinalIgnoreCase) && p.Id != Environment.ProcessId))
            try { p.Kill(); p.WaitForExit(3000); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        quit.Reset();
        Wait(mutex, 3000);
    }

    static bool Wait(Mutex m, int ms) { try { return m.WaitOne(ms); } catch (AbandonedMutexException) { return true; } }
}
