using System.Runtime.InteropServices;
using MACloudSync.Core;

// MA Cloud Sync without a screen, for a NAS or any always-on computer, so consoles need no laptop.
static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

var library = Env("MACLOUD_LIBRARY", "/library");
Settings.DataDir = Env("MACLOUD_DATA", "/data");
if (!Directory.Exists(library))
{
    Console.Error.WriteLine($"The library folder {library} does not exist. Check the volumes in compose.yaml.");
    return 1;
}
Library.Initialize(library);

var settings = Settings.Load();
settings.Nas = new() { Id = "hub", Name = "NAS", Path = library };
settings.AllowNetwork = true;
settings.Port = int.Parse(Env("MACLOUD_PORT", "8650"));
settings.StationName = Env("MACLOUD_NAME", "NAS hub");
settings.Save();

using var sync = new SyncService(settings, new FolderVolumes(null));
sync.SharePairingCode();
using var server = new ConsoleServer(sync);
server.Restart();
if (server.Error != null) { Console.Error.WriteLine(server.Error); return 1; }

Console.WriteLine($"MA Cloud Sync hub \"{settings.StationName}\" is running.");
Console.WriteLine($"Address: {string.Join(" or ", PluginInstaller.LocalAddresses())}   Port: {settings.Port}   Pairing code: {settings.PairingCode}");
var printed = new HashSet<Activity>();
sync.Changed += () => { foreach (var a in sync.Recent) lock (printed) if (printed.Add(a)) Console.WriteLine($"{a.Time:HH:mm:ss} {a.Outcome}: {a.Text}"); };
sync.Start();

using var stop = new ManualResetEventSlim();
using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Set(); });
using var intr = PosixSignalRegistration.Create(PosixSignal.SIGINT, c => { c.Cancel = true; stop.Set(); });
stop.Wait();
return 0;
