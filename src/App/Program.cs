using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using MACloudSync.Core;

namespace MACloudSync.App;

static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // One copy only: starting it again just brings up the window of the running one.
        using var mutex = new Mutex(true, @"Local\MACloudSync", out var first);
        if (OperatingSystem.IsWindows())
        {
            App.ShowSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MACloudSync.Show");
            App.QuitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MACloudSync.Quit");
            if (!first)
            {
                if (!args.Contains("--take-over") && !Updater.RunningIsOlder) { App.ShowSignal.Set(); return; }
                Updater.CloseOthers(mutex, App.QuitSignal);
            }
            Updater.Started();
            Windows.RefreshAutoStart();
            Windows.RefreshInstalledVersion();
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Directory.CreateDirectory(Settings.DataDir);
            File.AppendAllText(Path.Combine(Settings.DataDir, "crash.log"), $"{DateTime.Now:u} {e.ExceptionObject}{Environment.NewLine}");
        };
        var win = new Win32PlatformOptions();
        if (args.Contains("--software-rendering")) // for PCs whose graphics driver leaves the window blank
        {
            win.RenderingMode = [Win32RenderingMode.Software];
            win.CompositionMode = [Win32CompositionMode.RedirectionSurface];
        }
        AppBuilder.Configure<App>().UsePlatformDetect().With(win).WithInterFont().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}

public class App : Application
{
    public static EventWaitHandle? ShowSignal, QuitSignal;
    MainWindow? window;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = Windows.FirstRun(Settings.Load());
            IVolumes volumes = OperatingSystem.IsWindows() ? new WindowsVolumes() : new FolderVolumes(Environment.GetEnvironmentVariable("MACLOUD_USB_DIR"));
            var sync = new SyncService(settings, volumes);
            var server = new ConsoleServer(sync);
            server.Restart();
            sync.Start();

            window = new MainWindow(sync, server);
            var icon = new WindowIcon(AssetLoader.Open(new Uri("avares://MACloudSync/icon.ico")));
            window.Icon = icon;

            var open = new NativeMenuItem("Open");
            open.Click += (_, _) => Show();
            var now = new NativeMenuItem("Sync now");
            now.Click += (_, _) => sync.SyncAll();
            var quit = new NativeMenuItem("Quit");
            void Quit() { window.Quitting = true; server.Dispose(); sync.Dispose(); desktop.Shutdown(); }
            quit.Click += (_, _) => Quit();
            window.QuitApp = Quit;
            var tray = new TrayIcon { Icon = icon, ToolTipText = "MA Cloud Sync", Menu = new NativeMenu { open, now, new NativeMenuItemSeparator(), quit } };
            tray.Clicked += (_, _) => Show();
            TrayIcon.SetIcons(this, [tray]);

            if (ShowSignal != null)
                new Thread(() => { while (ShowSignal.WaitOne()) Dispatcher.UIThread.Post(Show); }) { IsBackground = true }.Start();

            if (QuitSignal != null)
                new Thread(() => { QuitSignal.WaitOne(); Dispatcher.UIThread.Post(Quit); }) { IsBackground = true }.Start();

            if (desktop.Args?.Contains("--minimized") != true) window.Show();
        }
        base.OnFrameworkInitializationCompleted();
    }

    void Show() { window!.Show(); window.WindowState = WindowState.Normal; window.Activate(); }
}
