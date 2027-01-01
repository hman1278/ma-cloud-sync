using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MACloudSync.Core;

namespace MACloudSync.App;

public partial class MainWindow : Window
{
    const string FolderName = "MA Cloud Sync";
    static readonly IBrush Good = Brush.Parse("#6FD08C"), Bad = Brush.Parse("#FF8A80"), Warn = Brush.Parse("#FFC400"), Dim = Brush.Parse("#A3ACB8");

    readonly SyncService sync;
    readonly ConsoleServer server;
    Settings Cfg => sync.Settings;
    List<CloudFile> files = [];
    bool filling;
    int refreshQueued;
    int loadNumber;
    string folder = ""; // shown on the Files page

    public bool Quitting { get; set; }
    public Action QuitApp { get; set; } = () => { };
    readonly OnlineUpdates online = new(OnlineUpdates.NewClient());

    public MainWindow() : this(new(new(), new FolderVolumes(null)), null!) { } // for the XAML designer

    public MainWindow(SyncService sync, ConsoleServer server)
    {
        this.sync = sync;
        this.server = server;
        InitializeComponent();

        SyncButton.Click += (_, _) => sync.SyncAll();
        UpButton.Click += (_, _) => OpenFolder(CloudFolders.Parent(folder));
        Files.DoubleTapped += async (_, _) => await Guard(OpenSelected);
        Files.KeyDown += async (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; await Guard(OpenSelected); } };
        DownloadButton.Click += async (_, _) => await Guard(() => Download());
        LibraryPick.SelectionChanged += (_, _) => { if (!filling) { folder = ""; LoadFiles(); } };
        Search.TextChanged += (_, _) => FilterFiles();
        RefreshButton.Click += (_, _) => LoadFiles();
        Files.SelectionChanged += (_, _) => SelectionChanged();
        GetButton.Click += async (_, _) => await Guard(() => CopyTo(null));
        VersionsButton.Click += async (_, _) => await Guard(ShowVersions);
        DeleteButton.Click += async (_, _) => await Guard(DeleteSelected);
        AddFolderButton.Click += async (_, _) => await Guard(AddFolder);
        InstallPc.Click += async (_, _) => await Guard(InstallOnPc);
        InstallUsb.Click += async (_, _) => await Guard(InstallOnUsb);
        NetworkToggle.IsChecked = Cfg.AllowNetwork;
        NetworkToggle.IsCheckedChanged += (_, _) =>
        {
            Cfg.AllowNetwork = NetworkToggle.IsChecked == true;
            Cfg.Save();
            server.Restart();
            FillPlugin();
        };
        AutoStart.IsChecked = Windows.StartsWithWindows;
        AutoStart.IsCheckedChanged += (_, _) => Windows.StartsWithWindows = AutoStart.IsChecked == true;
        ResendButton.Click += async (_, _) =>
        {
            if (await Ask("Upload missing files again?", "Every file on this laptop and its USB sticks that is no longer in the cloud will be uploaded again, including files you deleted from the cloud on purpose.", "Upload"))
                sync.SyncAll(true);
        };
        EmptyButton.Click += async (_, _) => await Guard(async () =>
        {
            if (!await Ask("Permanently remove deleted files?", "Files you deleted from the cloud are kept in its _Deleted folder. This removes them for good, for the whole crew.", "Remove for good")) return;
            var libs = Cfg.Destinations.Select(d => new Library(d)).ToList();
            await Task.Run(() => libs.ForEach(l => l.EmptyDeleted()));
            sync.Note("Permanently removed deleted files");
        });
        HelpButton.Click += (_, _) => ShowManual("Connecting a console to a laptop");
        ChangeCode.Click += async (_, _) => await Guard(NewCode);
        CornerVersion.Text = VersionText.Text = $"Version {Updater.Current}";
        UpdateButton.IsEnabled = OperatingSystem.IsWindows();
        OnlineButton.IsEnabled = OperatingSystem.IsWindows();
        OnlineButton.Click += async (_, _) => await Guard(CheckNow);
        ProjectButton.Click += async (_, _) => await Guard(ChangeProject);
        FillProject();
        UpdateButton.Click += async (_, _) => await Guard(UpdateFromFile);
        foreach (var (title, text) in Manual.Sections)
            ManualList.Children.Add(new Expander
            {
                Header = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold }, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new(4) }, Tag = title
            });
        Opened += (_, _) => CheckForUpdate(); // only when somebody opens the window; it tells, and never installs
        Tabs.SelectionChanged += (_, e) => { if (e.Source == Tabs) FillTab(); };
        sync.Changed += () => { if (Interlocked.Exchange(ref refreshQueued, 1) == 0) DispatcherTimer.RunOnce(() => { refreshQueued = 0; FillStatus(); FillSources(); CodeText.Text = Cfg.PairingCode; }, TimeSpan.FromMilliseconds(200)); };

        FillCategories();
        FillDestinationSettings();
        FillLibraryPick();
        FillStatus();
        FillSources();
        FillPlugin();
        SelectionChanged();
        Closing += (_, e) => { if (!Quitting && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)) { e.Cancel = true; Hide(); } }; // keeps syncing in the tray
        if (!Cfg.Destinations.Any()) Tabs.SelectedIndex = 4;
    }

    void FillTab()
    {
        switch (Tabs.SelectedIndex) { case 1: LoadFiles(); break; case 3: FillPlugin(); break; }
    }

    // ---- status ---------------------------------------------------------------------------------

    void FillStatus()
    {
        var offline = Cfg.Destinations.Where(d => sync.DestinationOnline.TryGetValue(d.Id, out var on) && !on).ToList();
        Headline.Text = !Cfg.Destinations.Any() ? "Choose where to store your files"
            : sync.Working is { } w ? $"Checking {w}…"
            : Cfg.Sources.Count == 0 ? "Add a laptop folder or USB stick to start"
            : offline.Count > 0 ? $"{string.Join(" and ", offline.Select(d => d.Name))} not available" : "Up to date";
        SyncButton.IsEnabled = Cfg.Destinations.Any();
        Destinations.Children.Clear();
        foreach (var d in Cfg.Destinations)
        {
            var known = sync.DestinationOnline.TryGetValue(d.Id, out var on);
            Destinations.Children.Add(Card(d.Name, d.Path, !known ? "Checking" : on ? "Available" : "Not available", !known ? Dim : on ? Good : Bad));
        }
        if (!Cfg.Destinations.Any())
        {
            var b = new Button { Content = "Open settings" };
            b.Click += (_, _) => Tabs.SelectedIndex = 4;
            Destinations.Children.Add(b);
        }
        var recent = sync.Recent.Reverse().ToList();
        NoActivity.IsVisible = recent.Count == 0;
        ActivityList.ItemsSource = recent.Select(a =>
        {
            var g = new Grid { ColumnDefinitions = new("60,100,*") };
            g.Children.Add(new TextBlock { Text = a.Time.ToString("HH:mm"), Foreground = Dim });
            g.Children.Add(At(1, new TextBlock
            {
                Text = a.Outcome switch { Outcome.Failed => "Problem", Outcome.Conflict => "Kept both", Outcome.Info => "Info", var o => o.ToString() },
                Foreground = a.Outcome switch { Outcome.Failed => Bad, Outcome.Conflict => Warn, Outcome.Info => Dim, _ => Good }
            }));
            g.Children.Add(At(2, new TextBlock { Text = a.Text, TextWrapping = TextWrapping.Wrap }));
            return g;
        }).ToList();
    }

    static T At<T>(int column, T c) where T : Control { Grid.SetColumn(c, column); return c; }

    static Border Card(string title, string detail, string? state, IBrush? stateBrush, params Control[] buttons)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (state != null) right.Children.Add(new TextBlock { Text = state, Foreground = stateBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) });
        right.Children.AddRange(buttons);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = detail, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis });
        var g = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        g.Children.Add(text);
        g.Children.Add(At(1, right));
        return new() { Classes = { "card" }, Child = g };
    }

    static Button Btn(string text, Func<Task> act, MainWindow w)
    {
        var b = new Button { Content = text };
        b.Click += async (_, _) => await w.Guard(act);
        return b;
    }

    // ---- library --------------------------------------------------------------------------------

    void FillLibraryPick()
    {
        filling = true;
        var names = Cfg.Destinations.Select(d => d.Name).ToList();
        LibraryPick.ItemsSource = names;
        LibraryPick.SelectedIndex = names.Count > 0 ? 0 : -1;
        LibraryPick.IsVisible = names.Count > 1;
        filling = false;
    }

    Library? CurrentLibrary => Cfg.Destinations.ElementAtOrDefault(Math.Max(0, LibraryPick.SelectedIndex)) is { } d ? new Library(d) : null;
    IEnumerable<object> Picked => Files.SelectedItems!.OfType<ListBoxItem>().Select(i => i.Tag!);
    List<(CloudFile File, string Name)> ToSave => CloudFolders.ToSave(files, Picked.OfType<CloudFolder>().Select(f => f.Path), Picked.OfType<CloudFile>());
    /// <summary>The selected files, including everything in selected folders.</summary>
    List<CloudFile> Selected => ToSave.Select(x => x.File).ToList();

    async void LoadFiles()
    {
        var mine = ++loadNumber;
        files = [];
        FilterFiles();
        if (CurrentLibrary is not { } lib) { LibraryMessage.Text = "Choose a OneDrive or NAS folder in Settings first."; return; }
        LibraryMessage.Text = "Loading…";
        try
        {
            var list = await Task.Run(() => lib.List().OrderByDescending(f => f.Modified).ToList());
            if (mine != loadNumber) return;
            files = list;
            while (folder != "" && !CloudFolders.Below(files, folder).Any()) folder = CloudFolders.Parent(folder); // emptied by somebody
            FilterFiles();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (mine == loadNumber) LibraryMessage.Text = e.Message; }
    }

    static string Shown(string folder) => folder == "" ? "All folders"
        : string.Join("  ›  ", (folder.StartsWith("MA3/") ? folder[4..] : folder).Split('/').Select((p, i) => i == 0 ? Ma3Layout.Label(p) : p));

    void OpenFolder(string path)
    {
        folder = path;
        if (string.IsNullOrEmpty(Search.Text)) FilterFiles(); else Search.Text = ""; // which filters again
    }

    async Task OpenSelected()
    {
        if (Picked.Count() != 1) return;
        if (Picked.First() is CloudFolder f) OpenFolder(f.Path); else await Download();
    }

    void FilterFiles()
    {
        var q = Search.Text?.Trim() ?? "";
        // A search also looks inside the folders below this one.
        var (folders, show) = q == "" ? CloudFolders.In(files, folder)
            : ([], CloudFolders.Below(files, folder).Where(f => f.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList());
        Control Row(string icon, string name, string where, string size, DateTime time, bool bold)
        {
            var g = new Grid { ColumnDefinitions = new("24,*,170,90,140"), ColumnSpacing = 12, Background = Brushes.Transparent };
            g.Children.Add(new PathIcon { Data = Geometry.Parse(icon), Width = 16, Height = 16, Foreground = bold ? Warn : Dim });
            g.Children.Add(At(1, new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal }));
            g.Children.Add(At(2, new TextBlock { Text = where, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis }));
            g.Children.Add(At(3, new TextBlock { Text = size, Foreground = Dim, TextAlignment = TextAlignment.Right }));
            g.Children.Add(At(4, new TextBlock { Text = time.ToLocalTime().ToString("d MMM yyyy HH:mm"), Foreground = Dim, TextAlignment = TextAlignment.Right }));
            return g;
        }
        Files.ItemsSource = folders.Select(f => new ListBoxItem { Tag = f, Content = Row("M1,3 H6 L8,5 H15 V13 H1 Z", f.Name, f.Count == 1 ? "1 file" : $"{f.Count} files", SizeText(f.Size), f.Modified, true) })
            .Concat(show.Select(f => new ListBoxItem { Tag = f, Content = Row("M3,1 H10 L13,4 V15 H3 Z", f.Name, q == "" ? "" : Shown(CloudFolders.Parent(f.Path)), SizeText(f.Size), f.Modified, false) })).ToList();
        FolderText.Text = Shown(folder);
        UpButton.IsVisible = folder != "";
        Search.Watermark = folder == "" ? "Search all folders" : "Search this folder";
        LibraryMessage.Text = folders.Count + show.Count > 0 ? "" : files.Count > 0 ? "Nothing matches." : "No files in the cloud yet.";
        SelectionChanged();
    }

    static string SizeText(long b) => b < 1024 ? $"{b} B" : b < 1 << 20 ? $"{b / 1024.0:0} KB" : b < 1 << 30 ? $"{b / 1048576.0:0.0} MB" : $"{b / 1073741824.0:0.0} GB";

    void SelectionChanged()
    {
        var n = Selected.Count;
        DownloadButton.IsEnabled = GetButton.IsEnabled = DeleteButton.IsEnabled = n > 0;
        VersionsButton.IsEnabled = Picked.Count() == 1 && Picked.First() is CloudFile;
        SelectionText.Text = n == 0 ? "" : n == 1 ? "1 file selected" : $"{n} files selected";
    }

    /// <summary>Asks for a folder and saves the selection there, or one old version of a file.</summary>
    async Task Download(CloudVersion? version = null)
    {
        if (CurrentLibrary is not { } lib || ToSave is not { Count: > 0 } pick) return;
        var start = Directory.Exists(Cfg.DownloadFolder) ? Cfg.DownloadFolder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var what = pick.Count == 1 ? pick[0].File.Name : $"{pick.Count} files";
        if (await PickFolder($"Where should {what} go?", start) is not { } path) return;
        if (Cfg.Destinations.Any(d => Inside(path, d.Path)))
        { await Tell("Pick another folder", "That is inside the cloud folder itself."); return; }
        Cfg.DownloadFolder = path;
        Cfg.Save();
        var saved = await Copy(pick, (f, name) => sync.Download(lib, f.Path, version, path, null, name));
        if (await Run("Downloaded", $"{what} → {path}", null, false, "Close", "Open folder", () => true))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", saved.Count == 1 ? $"/select,\"{saved[0]}\"" : $"\"{path}\""));
    }

    /// <summary>Copies one by one and shows how far it is.</summary>
    async Task<List<string>> Copy(List<(CloudFile File, string Name)> pick, Func<CloudFile, string, string> copy)
    {
        var saved = new List<string>();
        DownloadButton.IsEnabled = GetButton.IsEnabled = DeleteButton.IsEnabled = false;
        try
        {
            foreach (var (f, name) in pick)
            {
                SelectionText.Text = pick.Count == 1 ? "Copying…" : $"Copying {saved.Count + 1} of {pick.Count}…";
                saved.Add(await Task.Run(() => copy(f, name)));
            }
        }
        catch (Exception e) when (pick.Count > 1 && e is IOException or UnauthorizedAccessException or ArgumentException)
        { throw new IOException($"{saved.Count} of {pick.Count} files were copied, then it stopped at {pick[saved.Count].File.Name}.\n\n{e.Message}"); }
        finally { SelectionChanged(); }
        return saved;
    }

    /// <summary>Puts files where grandMA3 looks for them.</summary>
    async Task CopyTo(CloudVersion? version)
    {
        if (CurrentLibrary is not { } lib || ToSave is not { Count: > 0 } pick) return;
        var places = Cfg.Sources.Where(s => sync.Locate(s) != null).ToList();
        if (places.Count == 0) { await Tell("No laptop folder or USB stick", "Add one under Laptop & USB first, or use Download to save the files anywhere."); return; }
        var choice = await Choose(pick.Count == 1 ? $"Copy {pick[0].File.Name} to" : $"Copy {pick.Count} files to",
            "Files go straight to the right place for grandMA3. A different file with the same name is renamed and kept.", places.Select(s => s.Name).ToList());
        if (choice < 0 || sync.Locate(places[choice]) is not { } path) return;
        await Copy(pick, (f, _) => sync.Download(lib, f.Path, version, path, places[choice]));
        await Tell("Done", pick.Count == 1 ? $"{pick[0].File.Name} was copied." : $"{pick.Count} files were copied.");
    }

    async Task ShowVersions()
    {
        if (CurrentLibrary is not { } lib || Selected.FirstOrDefault() is not { } f) return;
        var versions = await Task.Run(() => lib.Versions(f.Path));
        if (versions.Count == 0) { await Tell("No older versions", $"{f.Name} has not been changed since it was first uploaded."); return; }
        var i = await Choose($"Older versions of {f.Name}", "Pick one to download it. The current cloud version stays as it is.",
            versions.Select(v => $"{v.When}   ·   {SizeText(v.Size)}").ToList());
        if (i >= 0) await Download(versions[i]);
    }

    async Task DeleteSelected()
    {
        var pick = Selected;
        var names = string.Join("\n", pick.Take(8).Select(f => f.Name)) + (pick.Count > 8 ? $"\nand {pick.Count - 8} more" : "");
        var libs = Cfg.Destinations.Select(d => new Library(d)).ToList();
        if (!await Ask(pick.Count == 1 ? "Delete this file from the cloud?" : $"Delete {pick.Count} files from the cloud?",
                $"{names}\n\nThis removes it from {string.Join(" and ", libs.Select(l => l.Dest.Name))} for the whole crew. Copies on laptops and USB sticks stay. " +
                "Deleted files can still be recovered from the _Deleted folder.", "Delete")) return;
        var offline = await Task.Run(() =>
        {
            var off = libs.Where(l => !l.Online).ToList();
            foreach (var l in libs.Except(off)) foreach (var f in pick) sync.Delete(l, f.Path);
            return off;
        });
        LoadFiles();
        if (offline.Count > 0) await Tell("Not deleted everywhere", $"{offline[0].Dest.Name} is not available, so its copy is still there. Delete it again when it is back.");
    }

    // ---- laptop and USB -------------------------------------------------------------------------

    void FillSources()
    {
        SourceList.Children.Clear();
        foreach (var s in Cfg.Sources.ToList())
        {
            var here = sync.Locate(s);
            var noMa = here != null && s.Kind == SourceKind.Usb && Ma3Layout.FindRoot(here) == null;
            var last = sync.LastSynced.TryGetValue(s.Id, out var t) ? $"  ·  checked {t:HH:mm}" : "";
            var remove = Btn("Stop syncing", async () =>
            {
                if (!await Ask($"Stop syncing {s.Name}?", "Files already in the cloud stay there, and nothing on the device is touched.", "Stop syncing")) return;
                lock (Cfg) Cfg.Sources.Remove(s);
                Cfg.Save();
                FillSources();
            }, this);
            SourceList.Children.Add(Card(s.Name, noMa ? "No grandMA3 folder on this stick yet" : (s.Kind == SourceKind.Usb ? "USB stick" + (here != null ? $" ({here})" : "") : s.Path) + (s.Category != "" ? $"  →  {s.Category}" : "") + last,
                here != null ? "Connected" : s.Kind == SourceKind.Usb ? "Not plugged in" : "Folder not found", here != null ? Good : s.Kind == SourceKind.Usb ? Dim : Bad, remove));
        }
        if (Cfg.Sources.Count == 0) SourceList.Children.Add(new TextBlock { Classes = { "dim" }, Text = "Nothing is being synced yet." });

        var fresh = sync.Volumes.Where(v => Cfg.Sources.All(s => s.VolumeId != v.Id)).ToList();
        NewUsbBox.IsVisible = fresh.Count > 0;
        NewUsbList.Children.Clear();
        foreach (var v in fresh)
            NewUsbList.Children.Add(Card(v.Label, v.Root, null, null, Btn("Always sync this stick", () =>
            {
                lock (Cfg) Cfg.Sources.Add(new() { Name = v.Label, Kind = SourceKind.Usb, VolumeId = v.Id });
                Cfg.Save();
                sync.SyncAll();
                FillSources();
                return Task.CompletedTask;
            }, this)));
    }

    static bool Inside(string a, string b)
    {
        static string N(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)) + Path.DirectorySeparatorChar;
        return N(a).StartsWith(N(b), StringComparison.OrdinalIgnoreCase);
    }

    const string NewFolder = "New cloud folder…";

    async Task AddFolder()
    {
        var own = await Task.Run(() => sync.FirstOnline()?.OwnFolders() ?? []);
        own = own.Union(Cfg.Sources.Select(s => s.Category).Where(c => c != "" && !Ma3Layout.Categories.Contains(c))).ToList();
        string[] kinds = ["", NewFolder, .. own, Ma3Layout.Mvr, .. Ma3Layout.Categories.Where(c => c is not (Ma3Layout.Mvr or Ma3Layout.Backups or Ma3Layout.Rest or Ma3Layout.Other))];
        var pick = await Choose("What is in the folder?", "Everything in it goes to that folder in the cloud. Choose the first one for grandMA3 folders or a mix.",
            kinds.Select(k => k == "" ? "Sort it for me" : k).ToList());
        if (pick < 0) return;
        var category = kinds[pick];
        if (category == NewFolder)
        {
            var typed = await Input("Name of the new cloud folder", "For example Plots, Riders or Media. Your crew sees it too.", "Name");
            if (typed == null) return;
            if (Ma3Layout.FolderName(typed, own) is not { } name2) { await Tell("That name cannot be used", "Use a short name without \\ / : * ? \" < > | that is not one of the app's own folders."); return; }
            category = name2;
        }
        if (await PickFolder(category == "" ? "Folder to sync" : $"Folder for {category}", category == "" ? Ma3Layout.DefaultWindowsRoot : null) is not { } path) return;
        if (Cfg.Destinations.Any(d => Inside(path, d.Path) || Inside(d.Path, path)))
        { await Tell("Pick another folder", "This folder overlaps with the cloud folder, so it would sync into itself."); return; }
        var root = category == "" ? Ma3Layout.FindRoot(path) : null;
        if (root == null && (Path.GetPathRoot(path) == path || path == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
        { await Tell("Pick a smaller folder", "That would upload everything on the drive. Choose the folder that holds the files you want to sync."); return; }
        path = root ?? path;
        if (Cfg.Sources.Any(s => s.Path == path)) { await Tell("Already syncing", $"{path}\n\nTo change what it is for, stop syncing it first and add it again."); return; }
        var name = path.Equals(Ma3Layout.DefaultWindowsRoot, StringComparison.OrdinalIgnoreCase) ? Environment.MachineName : Path.GetFileName(path);
        lock (Cfg) Cfg.Sources.Add(new() { Name = name, Path = path, Category = category });
        Cfg.Save();
        sync.SyncAll();
        FillSources();
    }

    // ---- plugin ---------------------------------------------------------------------------------

    void FillPlugin()
    {
        ConsoleBox.IsVisible = Cfg.AllowNetwork;
        var ips = PluginInstaller.LocalAddresses();
        var before = AddressPick.SelectedItem as string;
        AddressPick.ItemsSource = ips;
        AddressPick.SelectedItem = before != null && ips.Contains(before) ? before : ips.FirstOrDefault();
        CodeText.Text = Cfg.PairingCode;
        PortText.Text = Cfg.Port.ToString();
        PluginVersion.Text = $"Plugin version {PluginInstaller.Version}. Plugin and app only work together when the first two numbers are the same.";
        if (PcRoot() is { } pc && PluginInstaller.InstalledVersion(pc) is var there && there != PluginInstaller.Version)
            InstallPcText.Text = there == null ? "" : PluginInstaller.Fits(there)
                ? $"Version {there} is installed and works. {PluginInstaller.Version} is available."
                : $"Version {there} does not work with this app. Install it again.";
        else if (InstallPcText.Text is null or "") InstallPcText.Text = PcRoot() == null ? "" : $"Version {PluginInstaller.Version} is installed.";
        ServerError.Text = server?.Error is { } e ? $"The plugin cannot connect. {e}" : "";
    }

    string? PcRoot() => Cfg.Sources.Where(s => s.Kind == SourceKind.Folder && Directory.Exists(s.Path)).Select(s => Ma3Layout.FindRoot(s.Path)).FirstOrDefault(r => r != null)
        ?? Ma3Layout.FindRoot(Ma3Layout.DefaultWindowsRoot);

    async Task InstallOnPc()
    {
        var pc = PcRoot();
        if (pc == null) { await Tell("grandMA3 onPC was not found", $"Expected it in {Ma3Layout.DefaultWindowsRoot}. If it is somewhere else, add that folder under Laptop & USB first."); return; }
        PluginInstaller.Install(pc, false, "127.0.0.1", Cfg.Port, Cfg.PairingCode);
        InstallPcText.Text = $"Version {PluginInstaller.Version} installed. Now import it in grandMA3.";
    }

    async Task InstallOnUsb()
    {
        var sticks = sync.Volumes.ToList();
        if (sticks.Count == 0) { await Tell("No USB stick found", "Plug one in and try again."); return; }
        if (AddressPick.SelectedItem is not string ip) { await Tell("No network", "Connect this laptop to the console's network first."); return; }
        var i = sticks.Count == 1 ? 0 : await Choose("Which stick?", "", sticks.Select(v => $"{v.Label} ({v.Root})").ToList());
        if (i < 0) return;
        PluginInstaller.Install(sticks[i].Root, true, ip, Cfg.Port, Cfg.PairingCode);
        InstallUsbText.Text = $"Version {PluginInstaller.Version} is on {sticks[i].Label}. Import it on the console.";
    }

    async Task NewCode()
    {
        var typed = await Input("New pairing code", "At least 8 letters or digits. Leave it empty for a random one. It changes for every laptop and hub that shares this cloud folder, and each console asks for it once.", "Random");
        if (typed == null) return;
        var code = typed.Trim().ToUpperInvariant();
        if (code == "") code = new Settings().PairingCode;
        if (code.Length < 8 || !code.All(char.IsAsciiLetterOrDigit)) { await Tell("That code cannot be used", "Use at least 8 letters or digits."); return; }
        await Task.Run(() => sync.SharePairingCode(code));
        FillPlugin();
    }

    void ShowManual(string title)
    {
        Tabs.SelectedIndex = 5;
        foreach (var e in ManualList.Children.OfType<Expander>()) { e.IsExpanded = (string?)e.Tag == title; if (e.IsExpanded) Dispatcher.UIThread.Post(() => e.BringIntoView(), DispatcherPriority.Background); }
    }

    // ---- updates --------------------------------------------------------------------------------

    async void CheckForUpdate()
    {
        if (!OperatingSystem.IsWindows()) return;
        OnlineVersion? web = null;
        if (Cfg.UpdateSource != "")
            try { web = await online.Latest(Cfg.UpdateSource); }
            catch (IOException) { } // no internet at the venue is normal; "Check for updates" shows the reason
        UpdateBox.Children.Clear();
        if (web is { Url: null } && web.Version > Updater.Current)
            UpdateBox.Children.Add(Card($"Version {web.Version} exists", "Ask whoever gave you this app for the update file", null, null, Btn("I have the file…", UpdateFromFile, this)));
        else if (web is { Url: not null } && web.Version > Updater.Current)
            UpdateBox.Children.Add(Card($"Version {web.Version} is available", $"From github.com/{Cfg.UpdateSource}", null, null, Btn("Update…", () => UpdateOnline(web), this)));
    }

    void FillProject()
    {
        ProjectText.Text = Cfg.UpdateSource == "" ? "Online updates: off" : $"Online updates from github.com/{Cfg.UpdateSource}";
        ProjectButton.Content = Cfg.UpdateSource == "" ? "Set up…" : "Change…";
    }

    async Task ChangeProject()
    {
        var typed = await Input("Where do new versions come from?", "The GitHub project that publishes MA Cloud Sync, as owner/name or its link. It must be public. Leave it empty to switch online updates off.", "owner/name");
        if (typed == null) return;
        var project = typed.Trim() == "" ? "" : OnlineUpdates.ParseProject(typed);
        if (project == null) { await Tell("That is not a GitHub project", "It should look like owner/name."); return; }
        Cfg.UpdateSource = project;
        Cfg.Save();
        FillProject();
        if (project != "") await CheckNow();
    }

    async Task CheckNow()
    {
        if (Cfg.UpdateSource == "") { await ChangeProject(); return; }
        OnlineButton.IsEnabled = false;
        OnlineButton.Content = "Checking…";
        OnlineVersion? v;
        try { v = await online.Latest(Cfg.UpdateSource); }
        finally { OnlineButton.Content = "Check for updates"; OnlineButton.IsEnabled = true; }
        if (v == null || v.Version <= Updater.Current) await Tell("You have the newest version", $"Version {Updater.Current}");
        else if (v.Url != null) await UpdateOnline(v);
        else if (await Ask($"Version {v.Version} exists", $"You have version {Updater.Current}. It is not offered for download, so ask whoever gave you this app for the update file.", "I have the file…")) await UpdateFromFile();
    }

    async Task UpdateOnline(OnlineVersion v)
    {
        if (!await Ask($"Update to version {v.Version}?", $"You have version {Updater.Current}. The app downloads it from github.com/{Cfg.UpdateSource}, restarts and keeps your settings.", "Update")) return;
        var before = Headline.Text;
        var file = await online.Download(v, p => Dispatcher.UIThread.Post(() => OnlineButton.Content = Headline.Text = $"Downloading {p}%"));
        OnlineButton.Content = "Check for updates";
        Headline.Text = before;
        var (exe, _) = await Task.Run(() => Updater.Prepare(file));
        await Task.Run(() => Updater.Install(exe));
        QuitApp();
    }

    async Task UpdateFromFile()
    {
        var r = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = "Choose the update file", FileTypeFilter = [new FilePickerFileType("MA Cloud Sync update") { Patterns = ["*" + UpdateFile.Extension] }] });
        if (r.FirstOrDefault()?.TryGetLocalPath() is { } file) await UpdateFrom(file);
    }

    async Task UpdateFrom(string file)
    {
        var (exe, v) = await Task.Run(() => Updater.Prepare(file));
        var question = v > Updater.Current ? $"Update to version {v}?" : v == Updater.Current ? $"Install version {v} again?" : $"Go back to version {v}?";
        if (!await Ask(question, $"You have version {Updater.Current}. The app restarts and keeps your settings. Only install versions from someone you trust.", "Install")) return;
        await Task.Run(() => Updater.Install(exe));
        QuitApp();
    }

    // ---- settings -------------------------------------------------------------------------------

    void FillDestinationSettings()
    {
        DestinationSettings.Children.Clear();
        void Row(string name, Destination? d, string hint, Func<Task> choose, Action clear)
        {
            var buttons = new List<Control> { Btn(d == null ? "Choose folder…" : "Change…", choose, this) };
            if (d != null) buttons.Add(Btn("Turn off", async () =>
            {
                if (!await Ask($"Stop using {name}?", "Files already stored there stay there.", "Turn off")) return;
                clear();
                DestinationsChanged();
            }, this));
            DestinationSettings.Children.Add(Card(name, d?.Path ?? hint, null, null, [.. buttons]));
        }
        Row("OneDrive", Cfg.OneDrive, "Not set up", ChooseOneDrive, () => Cfg.OneDrive = null);
        Row("NAS", Cfg.Nas, @"Optional second copy, for example \\nas\shows", ChooseNas, () => Cfg.Nas = null);
    }

    async Task ChooseOneDrive()
    {
        var found = Windows.OneDriveFolders();
        var i = found.Count == 0 ? 0 : await Choose("OneDrive folder",
            "The first options make a new MA Cloud Sync folder. If a crew member shared theirs with you, choose that folder instead.",
            [.. found.Select(f => Path.Combine(f, FolderName)), "Choose another folder…"]);
        if (i < 0) return;
        var path = i < found.Count ? Path.Combine(found[i], FolderName) : await PickFolder("Folder inside OneDrive");
        if (path == null) return;
        if (!found.Any(f => Inside(path, f)) &&
            !await Ask("Is this folder in OneDrive?", $"{path} does not look like part of a OneDrive folder on this PC. Files there only reach the cloud if OneDrive syncs that folder.", "Use it anyway")) return;
        await SetDestination(path, "OneDrive", d => Cfg.OneDrive = d);
    }

    async Task ChooseNas()
    {
        var path = await Input("NAS folder", @"Type the network path, or leave it empty to browse. Open it once in File Explorer first if it needs a password.", @"\\nas\shows");
        if (path == null) return;
        if (path.Trim() == "") path = await PickFolder("NAS folder");
        if (path != null) await SetDestination(path.Trim(), "NAS", d => Cfg.Nas = d);
    }

    async Task SetDestination(string path, string name, Action<Destination> set)
    {
        if (!Path.IsPathFullyQualified(path)) { await Tell("That is not a full path", path); return; }
        if (Cfg.Sources.Any(s => s.Path != "" && (Inside(path, s.Path) || Inside(s.Path, path))) || Cfg.Destinations.Any(d => d.Name != name && (Inside(path, d.Path) || Inside(d.Path, path))))
        { await Tell("Pick another folder", "This folder overlaps with one that is already in use here."); return; }
        await Task.Run(() => Library.Initialize(path));
        set(new() { Name = name, Path = path });
        DestinationsChanged();
    }

    void DestinationsChanged()
    {
        Cfg.Save();
        FillDestinationSettings();
        FillLibraryPick();
        FillStatus();
        sync.SyncAll();
    }

    void FillCategories()
    {
        CheckBox Box(string c, bool on, Action<bool> set)
        {
            var box = new CheckBox { Content = Ma3Layout.Label(c), IsChecked = on, Width = 210 };
            box.IsCheckedChanged += (_, _) => { set(box.IsChecked == true); Cfg.Save(); sync.SyncAll(); };
            return box;
        }
        // The sets are replaced, not edited, because the sync thread may be reading them.
        foreach (var c in Ma3Layout.Standard)
            CategoryChecks.Children.Add(Box(c, !Cfg.SkippedCategories.Contains(c), on => Cfg.SkippedCategories = on ? [.. Cfg.SkippedCategories.Where(x => x != c)] : [.. Cfg.SkippedCategories, c]));
        MoreChecks.Children.Add(new TextBlock { Classes = { "dim" }, Text = "These only become files when they are exported. Sync everything in the plugin exports most of the ones you tick. Color themes, media and a few others you export in grandMA3 yourself." });
        foreach (var group in Ma3Layout.Kinds.Where(k => k.Group != "").GroupBy(k => k.Group))
        {
            var row = new WrapPanel();
            foreach (var k in group)
                row.Children.Add(Box(k.Category, Cfg.AlsoSync.Contains(k.Category), on => Cfg.AlsoSync = on ? [.. Cfg.AlsoSync, k.Category] : [.. Cfg.AlsoSync.Where(x => x != k.Category)]));
            MoreChecks.Children.Add(new TextBlock { Text = group.Key, FontWeight = FontWeight.SemiBold, Margin = new(0, 6, 0, 0) });
            MoreChecks.Children.Add(row);
        }
    }

    // ---- dialogs --------------------------------------------------------------------------------

    async Task Guard(Func<Task> act)
    {
        try { await act(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { await Tell("That did not work", e.Message); }
    }

    async Task<string?> PickFolder(string title, string? start = null)
    {
        var from = start != null && Directory.Exists(start) ? await StorageProvider.TryGetFolderFromPathAsync(start) : null;
        var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, SuggestedStartLocation = from });
        return r.FirstOrDefault()?.TryGetLocalPath();
    }

    Window Dialog(string title, string text, Control? middle, out StackPanel buttons)
    {
        buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0) };
        var p = new StackPanel { Margin = new(24), Spacing = 12, Children = { new TextBlock { Text = title, Classes = { "h2" }, TextWrapping = TextWrapping.Wrap } } };
        if (text != "") p.Children.Add(new TextBlock { Text = text, Classes = { "dim" } });
        if (middle != null) p.Children.Add(middle);
        p.Children.Add(buttons);
        return new Window { Title = Title, Icon = Icon, Content = p, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
    }

    async Task<T> Run<T>(string title, string text, Control? middle, T cancel, string? cancelText, string ok, Func<T> value)
    {
        var w = Dialog(title, text, middle, out var buttons);
        if (cancelText != null) { var c = new Button { Content = cancelText, IsCancel = true }; c.Click += (_, _) => w.Close(cancel); buttons.Children.Add(c); }
        var b = new Button { Content = ok, IsDefault = true, IsCancel = cancelText == null, Classes = { "accent" } };
        b.Click += (_, _) => w.Close(value());
        buttons.Children.Add(b);
        w.Opened += (_, _) => middle?.Focus();
        var r = await w.ShowDialog<object?>(this);
        return r is T t ? t : cancel;
    }

    Task Tell(string title, string text) => Run(title, text, null, false, null, "OK", () => true);
    Task<bool> Ask(string title, string text, string yes) => Run(title, text, null, false, "Cancel", yes, () => true);

    Task<int> Choose(string title, string text, List<string> options)
    {
        var list = new ListBox { ItemsSource = options, SelectedIndex = 0, MaxHeight = 400 };
        return Run(title, text, list, -1, "Cancel", "Continue", () => list.SelectedIndex);
    }

    Task<string?> Input(string title, string text, string watermark)
    {
        var box = new TextBox { Watermark = watermark };
        return Run<string?>(title, text, box, null, "Cancel", "Continue", () => box.Text ?? "");
    }
}
