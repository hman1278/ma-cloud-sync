using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MACloudSync.Core;
using Xunit;
using Activity = MACloudSync.Core.Activity;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

public sealed class SyncTests : IDisposable
{
    readonly string tmp = Directory.CreateTempSubdirectory("macs").FullName;
    readonly List<Activity> log = [];
    readonly SyncEngine engine;
    readonly Destination cloud;
    static readonly HashSet<string> None = [];

    public SyncTests()
    {
        Settings.DataDir = P("data-anna");
        engine = new(log.Add) { SettleTime = TimeSpan.Zero };
        cloud = Dest("cloud");
    }

    public void Dispose() => Directory.Delete(tmp, true);

    string P(string rel) => Path.Combine(tmp, rel);
    Destination Dest(string n) { Library.Initialize(P(n)); return new() { Id = n, Name = n, Path = P(n) }; }
    Library Lib => new(cloud);
    string Write(string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(P(rel))!);
        File.WriteAllText(P(rel), text);
        return P(rel);
    }
    string Read(string rel) => File.ReadAllText(P(rel));
    Source Pc(string name) => new() { Id = name, Name = name, Path = P(name) };
    Source Usb(string name) => new() { Id = "x" + Guid.NewGuid(), Name = name, Kind = SourceKind.Usb, VolumeId = name };
    SyncResult Sync(Source s, string dir, bool resend = false) => engine.Sync(s, P(dir), Lib, None, resend);
    string[] Cloud() => Lib.List().Select(f => f.Path).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Sorts_pc_and_usb_layouts_into_categories()
    {
        Write("pc/gma3_2.3.1/shared/shows/A.show", "a");
        Write("pc/gma3_2.3.1/shared/resource/system.xml", "do not touch");
        Write("pc/gma3_library/datapools/macros/m.xml", "m");
        Write("pc/gma3_library/datapools/plugins/sub/p.lua", "p");
        Write("pc/gma3_library/datapools/plugins/MACloudSync.lua", "has a code in it");
        Write("pc/gma3_library/fixturetypes/spot.xml", "f");
        Write("pc/gma3_library/users/u.xml", "u");
        Write("pc/gma3_library/patch/stages/s.xml", "s");
        Write("stick/grandMA3/shared/shows/B.show", "b");
        Write("stick/holiday photos/x.jpg", "private");
        Sync(Pc("pc"), "pc");
        Sync(Usb("stick"), "stick");
        Assert.Equal(["MA3/Fixture Profiles/spot.xml", "MA3/Macros/m.xml",
            "MA3/Plugins/sub/p.lua", "MA3/Showfiles/A.show", "MA3/Showfiles/B.show", "MA3/Stages/s.xml", "MA3/Users/u.xml"], Cloud());
    }

    [Fact]
    public void Mvr_and_own_folders_have_their_own_place()
    {
        Write("pc/gma3_library/mvr/Hall.mvr", "1");
        Write("pc/gma3_library/patch/Tent.MVR", "2");
        Write("mix/rig/Club.mvr", "3");
        Write("mix/notes.txt", "n");
        Write("mix/plots/stage.pdf", "p");
        Write("mix/plots/MACloudSync.lua", "has a code in it");
        var plots = new Source { Id = "plots", Name = "plots", Path = P("mix/plots"), Category = "Plots" };
        Sync(Pc("pc"), "pc");
        engine.Sync(Pc("mix"), P("mix"), Lib, None, exclude: [P("mix/plots")]);
        Sync(plots, "mix/plots");
        Assert.Equal(["MA3/MVR/Hall.mvr", "MA3/MVR/patch/Tent.MVR", "MA3/MVR/rig/Club.mvr", "MA3/Plots/stage.pdf", "Other/mix/notes.txt"], Cloud());
        Assert.Equal(["Plots"], Lib.OwnFolders());
        Assert.Equal("gma3_library/mvr/rig/Club.mvr", Ma3Layout.InstallPath("MA3/MVR/rig/Club.mvr"));
        Assert.Equal("gma3_library/cloud_downloads/Plots/stage.pdf", Ma3Layout.InstallPath("MA3/Plots/stage.pdf"));

        // Copying it back to a folder with a kind puts it straight in there, and is not uploaded again.
        File.Delete(P("mix/plots/stage.pdf"));
        engine.Download(Lib, "MA3/Plots/stage.pdf", null, P("mix/plots"), plots);
        Assert.Equal("p", Read("mix/plots/stage.pdf"));
        Assert.Equal(0, Sync(plots, "mix/plots").Sent);
    }

    [Fact]
    public void Mvr_from_older_versions_moves_to_the_new_folder_once()
    {
        foreach (var pc in new[] { "a", "b" })
        {
            Write(pc + "/gma3_library/mvr/Hall.mvr", "1");
            Sync(Pc(pc), pc);
        }
        // Put everything back the way 1.5.1 left it.
        Directory.CreateDirectory(P("cloud/MA3/Library/mvr"));
        File.Move(P("cloud/MA3/MVR/Hall.mvr"), P("cloud/MA3/Library/mvr/Hall.mvr"));
        foreach (var f in Directory.GetFiles(P("data-anna/state"), "*.json", SearchOption.AllDirectories))
            File.WriteAllText(f, File.ReadAllText(f).Replace("MA3/MVR/", "MA3/Library/mvr/"));
        Sync(Pc("a"), "a");
        Assert.Equal(["MA3/MVR/Hall.mvr"], Cloud());
        Write("b/gma3_library/mvr/Hall.mvr", "changed");
        Sync(Pc("b"), "b");
        Sync(Pc("a"), "a");
        Assert.Equal(["MA3/MVR/Hall.mvr"], Cloud());
        Assert.Equal("changed", Read("cloud/MA3/MVR/Hall.mvr"));
        Assert.Single(Lib.Versions("MA3/MVR/Hall.mvr"));
    }

    [Theory]
    [InlineData("Plots", "Plots")] [InlineData(" plots ", "plots")] [InlineData("RIDERS", "Riders")] [InlineData("mvr", "MVR")]
    [InlineData("Other", null)] [InlineData("library", null)] [InlineData("a/b", null)] [InlineData("..", null)] [InlineData("_App", null)] [InlineData("con", null)] [InlineData("", null)]
    public void Own_folder_names(string typed, string? expected) => Assert.Equal(expected, Ma3Layout.FolderName(typed, ["Riders"]));

    [Fact]
    public async Task Service_does_not_upload_a_folder_with_a_kind_twice()
    {
        Write("mix/a.txt", "a"); Write("mix/plots/stage.pdf", "p");
        var s = new Settings { OneDrive = cloud, SkippedCategories = ["MVR"] };
        s.Sources.Add(Pc("mix"));
        s.Sources.Add(new() { Id = "p", Name = "plots", Path = P("mix/plots"), Category = "Plots" });
        using var svc = Service(s);
        foreach (var x in s.Sources) await Until(() => svc.SyncNow(x).All(r => r.Ok));
        Assert.Equal(["MA3/Plots/stage.pdf", "Other/mix/a.txt"], Cloud());
    }

    static string Repo
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(root!.FullName, "README.md"))) root = root.Parent;
            return root.FullName;
        }
    }

    [Fact]
    public void App_core_hub_and_plugin_have_matching_versions()
    {
        string V(string f, string pattern) => System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(Repo, f)), pattern).Groups[1].Value;
        var app = V("src/App/App.csproj", "<Version>(.+?)<");
        Assert.Equal(app, V("src/Core/Core.csproj", "<Version>(.+?)<"));
        Assert.Equal(app, V("src/Hub/Hub.csproj", "<Version>(.+?)<"));
        Assert.Equal(app, PluginInstaller.Version);
        Assert.Equal(PluginInstaller.Version + ".0", V("plugin/ma3/MACloudSync.xml", "MA Cloud Sync\" Version=\"(.+?)\""));
    }

    [Theory] [InlineData("404 Error", "Not found", "older than 1.6")] [InlineData("200 OK", "ANNA\t1.6.9\t1.6.0", "App: 1.6.9")]
    [InlineData("200 OK", "ANNA\t99.7.2\t99.7.2", "App: 99.7.2")] [InlineData("200 OK", "ANNA\t{series}0.0\t1.0.0", "App: {series}0.0")]
    public async Task Plugin_refuses_an_app_from_another_series(string status, string body, string expected)
    {
        // 1.70.0 must not pass for 1.7.
        var series = PluginInstaller.Version[..PluginInstaller.Version.LastIndexOf('.')];
        (body, expected) = (body.Replace("{series}", series), expected.Replace("{series}", series));
        Directory.CreateDirectory(P("desk/shared/shows"));
        using var old = new TcpListener(IPAddress.Loopback, 0);
        old.Start();
        var asked = new List<string>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var c = await old.AcceptTcpClientAsync();
                var buf = new byte[4096];
                var n = await c.GetStream().ReadAsync(buf);
                lock (asked) asked.Add(System.Text.Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0]);
                await c.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\n\r\n{body}"));
            }
        });
        var o = await Plugin(new() { Port = ((IPEndPoint)old.LocalEndpoint).Port }, "desk", "Console", "show");
        Assert.Contains("do not work together", o);
        Assert.Contains(expected, o);
        Assert.DoesNotContain("SaveShow", o);
        lock (asked) Assert.All(asked, a => Assert.StartsWith("GET /hello", a));
    }

    [Fact]
    public async Task App_refuses_plugins_from_another_series()
    {
        var v = Version.Parse(PluginInstaller.Version);
        Assert.True(PluginInstaller.Fits($"{v.Major}.{v.Minor}.99"));
        foreach (var no in new[] { "", "x", "1.6.0", $"{v.Major}.{v.Minor + 1}.0", $"{v.Major + 1}.{v.Minor}.{v.Build}" }) Assert.False(PluginInstaller.Fits(no));

        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        using var http = new HttpClient { BaseAddress = new($"http://127.0.0.1:{s.Port}") };
        http.DefaultRequestHeaders.Add("X-Code", s.PairingCode);
        async Task<(int, string)> Get(string path, string? plugin)
        {
            var r = new HttpRequestMessage(HttpMethod.Get, path);
            if (plugin != null) r.Headers.Add("X-Plugin", plugin);
            using var a = await http.SendAsync(r);
            return ((int)a.StatusCode, await a.Content.ReadAsStringAsync());
        }
        foreach (var path in new[] { "/ping", "/hello", "/list" }) // what plugins 1.1.0 and 1.6.0 ask
        {
            var (code, text) = await Get(path, null);
            Assert.Equal(426, code);
            Assert.Contains("Install the plugin from the app again", text);
        }
        Assert.Equal(426, (await Get("/list", "1.6.0")).Item1);
        Assert.Equal(200, (await Get("/hello", "1.6.0")).Item1); // so that the plugin can explain it
        Assert.Equal(200, (await Get("/list", $"{v.Major}.{v.Minor}.99")).Item1);
    }

    [Fact]
    public async Task Plugin_gets_and_sends_mvr_and_own_folders()
    {
        Write("plots/stage.pdf", "p"); Write("pc/gma3_library/mvr/Hall.mvr", "1");
        Sync(new() { Id = "plots", Name = "plots", Path = P("plots"), Category = "Plots" }, "plots");
        Sync(Pc("pc"), "pc");
        Directory.CreateDirectory(P("desk/shared/shows"));
        Write("desk/gma3_library/mvr/Desk.mvr", "2");
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        var o = await Plugin(s, "desk", "Console", null, "Get from cloud", "MVR files", "Hall.mvr", "Plots", "stage.pdf");
        Assert.Contains($"Plugin {PluginInstaller.Version}   App ", o);
        Assert.Contains("MVR files  (1) | Plots  (1)", o);
        Assert.Equal("1", Read("desk/gma3_library/mvr/Hall.mvr"));
        Assert.Equal("p", Read("desk/gma3_library/cloud_downloads/Plots/stage.pdf"));
        await Plugin(s, "desk", "Console", null, "Send to cloud", "MVR files", "Desk.mvr");
        Assert.Equal(["MA3/MVR/Desk.mvr", "MA3/MVR/Hall.mvr", "MA3/Plots/stage.pdf"], Cloud());
    }

    [Fact]
    public void Deleting_locally_never_deletes_from_cloud()
    {
        var f = Write("pc/shared/shows/A.show", "a");
        Write("pc/shared/shows/B.show", "b");
        Sync(Pc("pc"), "pc");
        File.Delete(f);
        Sync(Pc("pc"), "pc");
        Directory.Delete(P("pc/shared/shows"), true);
        Sync(Pc("pc"), "pc");
        Assert.Equal(["MA3/Showfiles/A.show", "MA3/Showfiles/B.show"], Cloud());
    }

    [Fact]
    public void Changed_file_updates_cloud_and_keeps_old_version()
    {
        Write("pc/shared/shows/A.show", "v1"); Sync(Pc("pc"), "pc");
        Write("pc/shared/shows/A.show", "version2"); Sync(Pc("pc"), "pc");
        Assert.Equal("version2", Read("cloud/MA3/Showfiles/A.show"));
        Assert.Equal("v1", File.ReadAllText(Assert.Single(Lib.Versions("MA3/Showfiles/A.show")).FullPath));
        Assert.Equal(0, Sync(Pc("pc"), "pc").Sent);
    }

    [Fact]
    public void Deleted_in_app_stays_deleted_until_edited_or_resent()
    {
        Write("pc/shared/shows/A.show", "v1"); Sync(Pc("pc"), "pc");
        Write("pc/shared/shows/A.show", "v2.."); Sync(Pc("pc"), "pc");
        Lib.Delete("MA3/Showfiles/A.show");
        Sync(Pc("pc"), "pc");
        // A crew member's stick with the latest, and one with the older version, do not bring it back either.
        Write("s1/grandMA3/shared/shows/A.show", "v2.."); Sync(Usb("s1"), "s1");
        Write("s2/grandMA3/shared/shows/A.show", "v1"); Sync(Usb("s2"), "s2");
        Assert.Empty(Cloud());
        Assert.NotEmpty(Directory.GetFiles(P("cloud/_Deleted"), "A.show", SearchOption.AllDirectories));
        Sync(Pc("pc"), "pc", resend: true);
        Assert.Single(Cloud());
        Lib.Delete("MA3/Showfiles/A.show");
        Write("pc/shared/shows/A.show", "v3 new work"); Sync(Pc("pc"), "pc");
        Assert.Equal("v3 new work", Read("cloud/MA3/Showfiles/A.show"));
    }

    [Fact]
    public void Same_name_different_content_keeps_both()
    {
        Write("anna/shared/shows/A.show", "anna"); Sync(Pc("anna"), "anna");
        Write("ben/shared/shows/A.show", "ben's"); Sync(Pc("ben"), "ben");
        Assert.Equal(2, Cloud().Length);
        Assert.Equal("anna", Read("cloud/MA3/Showfiles/A.show"));
        Assert.Contains(log, a => a.Outcome == Outcome.Conflict);
        // Ben's next edit follows his own copy.
        Write("ben/shared/shows/A.show", "ben's second"); Sync(Pc("ben"), "ben");
        Assert.Equal(2, Cloud().Length);
        Assert.Equal("anna", Read("cloud/MA3/Showfiles/A.show"));
    }

    [Fact]
    public void Stick_with_outdated_show_does_not_replace_newer_one()
    {
        Write("pc/shared/shows/A.show", "v1"); Sync(Pc("pc"), "pc");
        Write("pc/shared/shows/A.show", "v2 newer"); Sync(Pc("pc"), "pc");
        Write("s/grandMA3/shared/shows/A.show", "v1"); Sync(Usb("s"), "s");
        Assert.Single(Cloud());
        Assert.Equal("v2 newer", Read("cloud/MA3/Showfiles/A.show"));
    }

    [Fact]
    public void Stick_moving_between_crew_laptops_is_not_a_conflict()
    {
        Write("s/grandMA3/shared/shows/A.show", "v1"); Sync(Usb("s"), "s");
        Settings.DataDir = P("data-ben");
        Write("s/grandMA3/shared/shows/A.show", "v2 on ben"); Sync(Usb("s"), "s");
        Settings.DataDir = P("data-anna");
        Write("s/grandMA3/shared/shows/A.show", "v3 back on anna"); Sync(Usb("s"), "s");
        Assert.Single(Cloud());
        Assert.Equal("v3 back on anna", Read("cloud/MA3/Showfiles/A.show"));
    }

    [Fact]
    public void Downloaded_show_edited_elsewhere_updates_the_original()
    {
        Write("anna/shared/shows/A.show", "v1"); Sync(Pc("anna"), "anna");
        Directory.CreateDirectory(P("ben/gma3_2.1.0/shared/shows"));
        Directory.CreateDirectory(P("ben/gma3_2.10.0/shared/shows"));
        var got = engine.Download(Lib, "MA3/Showfiles/A.show", null, P("ben"), Pc("ben"));
        Assert.Equal(P("ben/gma3_2.10.0/shared/shows/A.show"), got);
        File.WriteAllText(got, "ben edit"); Sync(Pc("ben"), "ben");
        Assert.Single(Cloud());
        Assert.Equal("ben edit", Read("cloud/MA3/Showfiles/A.show"));
    }

    [Fact]
    public void Download_never_destroys_a_different_local_file()
    {
        Write("anna/shared/shows/A.show", "cloud"); Sync(Pc("anna"), "anna");
        Write("ben/shared/shows/A.show", "ben's unsynced work");
        engine.Download(Lib, "MA3/Showfiles/A.show", null, P("ben"), Pc("ben"));
        Assert.Equal("cloud", Read("ben/shared/shows/A.show"));
        Assert.Contains(Directory.GetFiles(P("ben/shared/shows")), f => File.ReadAllText(f) == "ben's unsynced work");
    }

    [Fact]
    public void Disconnected_library_is_not_mistaken_for_an_empty_one()
    {
        Write("pc/shared/shows/A.show", "v1"); Sync(Pc("pc"), "pc");
        Directory.Move(P("cloud"), P("cloud-away"));
        Assert.Throws<LibraryOfflineException>(() => Sync(Pc("pc"), "pc"));
        Assert.False(Directory.Exists(P("cloud")));
    }

    [Fact]
    public void Works_while_ma3_holds_the_show_open_for_writing()
    {
        var f = Write("pc/shared/shows/A.show", "v1");
        using var held = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.Equal(1, Sync(Pc("pc"), "pc").Sent);
    }

    [Fact]
    public void File_still_being_written_waits()
    {
        engine.SettleTime = TimeSpan.FromSeconds(30);
        Write("pc/shared/shows/A.show", "half");
        var r = Sync(Pc("pc"), "pc");
        Assert.Equal((0, 1), (r.Sent, r.Busy));
        Assert.Empty(Cloud());
    }

    [Theory]
    [InlineData("shared/shows/../../x")] [InlineData("shared/shows/..\\x")] [InlineData("C:/x")]
    [InlineData("shared//x")] [InlineData("a/con.txt")] [InlineData("a/x:stream")] [InlineData("/etc/passwd")]
    public void Refuses_paths_that_escape(string p) => Assert.Throws<ArgumentException>(() => Ma3Layout.Under(tmp, p));

    // ---- service, both destinations, USB, plugin --------------------------------------------------

    static async Task Until(Func<bool> ok)
    {
        for (var i = 0; i < 100 && !ok(); i++) await Task.Delay(100);
        Assert.True(ok());
    }

    SyncService Service(Settings s) => new(s, new FolderVolumes(P("usb")), TimeSpan.FromMilliseconds(200))
        { Quiet = TimeSpan.FromMilliseconds(300) };

    [Fact]
    public async Task Service_watches_folder_reacts_to_usb_and_catches_up_nas()
    {
        var nas = Dest("nas");
        Write("pc/shared/shows/A.show", "v1");
        var s = new Settings { OneDrive = cloud, Nas = nas };
        s.Sources.Add(Pc("pc"));
        s.Sources.Add(new() { Name = "Red stick", Kind = SourceKind.Usb, VolumeId = "RED" });
        using var svc = Service(s);
        svc.Start();
        await Until(() => File.Exists(P("cloud/MA3/Showfiles/A.show")) && File.Exists(P("nas/MA3/Showfiles/A.show")));

        Directory.Move(P("nas"), P("nas-off"));
        Write("pc/shared/shows/A.show", "v2 while nas is off");
        await Until(() => Read("cloud/MA3/Showfiles/A.show").StartsWith("v2"));
        Directory.Move(P("nas-off"), P("nas"));
        svc.SyncAll();
        await Until(() => Read("nas/MA3/Showfiles/A.show").StartsWith("v2"));

        Write("usb/BLUE/grandMA3/shared/shows/Unknown.show", "not registered");
        Write("prep/RED/grandMA3/shared/shows/Tour.show", "tour");
        Directory.Move(P("prep/RED"), P("usb/RED"));
        await Until(() => File.Exists(P("nas/MA3/Showfiles/Tour.show")));
        Assert.True(File.Exists(P("cloud/MA3/Showfiles/Tour.show")));
        Assert.False(File.Exists(P("cloud/MA3/Showfiles/Unknown.show")));
    }

    (ConsoleServer, Settings) Server(SyncService svc)
    {
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); svc.Settings.Port = ((IPEndPoint)l.LocalEndpoint).Port; }
        var srv = new ConsoleServer(svc);
        srv.Restart();
        Assert.Null(srv.Error);
        return (srv, svc.Settings);
    }

    async Task<string> Plugin(Settings s, string station, string type, string? show, params string[] answers)
    {
        var dir = PluginInstaller.Install(P(station), false, "127.0.0.1", s.Port, s.PairingCode);
        var psi = new ProcessStartInfo("lua5.4") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { Path.Combine(AppContext.BaseDirectory, "fake_ma3.lua"), Path.Combine(dir, "MACloudSync.lua"), P(station), type }.Concat(answers))
            psi.ArgumentList.Add(a);
        if (show != null) psi.Environment["SHOW_CONTENT"] = show;
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var o = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        Assert.True(p.ExitCode == 0, o + await err);
        return o;
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task Console_plugin_uploads_updates_and_downloads(bool withLfs)
    {
        Environment.SetEnvironmentVariable("NO_LFS", withLfs ? null : "1");
        Directory.CreateDirectory(P("desk/shared/shows"));
        Directory.CreateDirectory(P("desk2/shared/shows"));
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;

        var big = new string('x', 90_000);
        var o = await Plugin(s, "desk", "Console", big, "Save + upload show");
        Assert.Contains("cloud: saved", o);
        Assert.Equal(big, Read("cloud/MA3/Showfiles/Festival.show"));

        await Plugin(s, "desk", "Console", "second save", "Save + upload show");
        Assert.Single(Cloud());
        Assert.Equal("second save", Read("cloud/MA3/Showfiles/Festival.show"));
        Assert.Single(Lib.Versions("MA3/Showfiles/Festival.show"));
        Assert.Empty(Directory.GetFiles(P("data-anna/consoles"), "*", SearchOption.AllDirectories));

        Write("desk/gma3_library/datapools/macros/go & stop.xml", "<macro/>");
        Assert.Contains("1 file(s) sent", await Plugin(s, "desk", "Console", null, "Send to cloud", "Macros", "go & stop"));
        Assert.Equal("<macro/>", Read("cloud/MA3/Macros/go & stop.xml"));

        Write("desk2/shared/shows/Festival.show", "older local show");
        o = await Plugin(s, "desk2", "Console", null, "Get from cloud", "Showfiles", "Festival", "Continue");
        Assert.Contains("now on this station", o);
        Assert.Equal("second save", Read("desk2/shared/shows/Festival.show"));
        Assert.Equal(2, Directory.GetFiles(P("desk2/shared/shows")).Length);
    }

    [Fact]
    public async Task Plugin_lists_and_downloads_every_kind_of_file()
    {
        foreach (var (f, t) in new[] { ("shared/shows/A.show", "a"), ("gma3_library/datapools/macros/m1.xml", "1"), ("gma3_library/datapools/macros/m2.xml", "2"),
            ("gma3_library/fixturetypes/Spot.xml", "s"), ("gma3_library/fixturetyperesources/gobos/star.png", "g"), ("gma3_library/patch/stages/hall.xml", "h") })
            Write("pc/" + f, t);
        Sync(Pc("pc"), "pc");
        Write("docs/rider.pdf", "rider"); Sync(Pc("docs"), "docs");
        Directory.CreateDirectory(P("desk/shared/shows"));
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        var o = await Plugin(s, "desk", "Console", null, "Get from cloud", "Macros", "Get all 2", "Fixture Resources", "gobos/star.png",
            "Everything else", "Stages", "hall.xml", "Everything else", "Files from other", "docs/rider.pdf", "Fixture Profiles", "< Back");
        Assert.Contains("Showfiles  (1) | Macros  (2) | Fixture Profiles  (1) | Fixture Resources  (1) | Everything else  (2)", o);
        Assert.Contains("< Back | Stages  (1) | Files from other folders  (1)", o);
        Assert.Equal("2", Read("desk/gma3_library/datapools/macros/m2.xml"));
        Assert.Equal("g", Read("desk/gma3_library/fixturetyperesources/gobos/star.png"));
        Assert.Equal("h", Read("desk/gma3_library/patch/stages/hall.xml"));
        Assert.Equal("rider", Read("desk/gma3_library/cloud_downloads/docs/rider.pdf"));
        // Nothing that was only downloaded may come back as something new.
        var before = Cloud();
        Sync(Pc("desk"), "desk");
        Assert.Equal(before, Cloud());
        o = await Plugin(s, "desk", "Console", null, "Send to cloud");
        Assert.DoesNotContain("other folders", o);
        Assert.Contains("Everything else  (1)", o);
        Assert.Contains("Macros  (2)", o);
    }

    [Fact]
    public async Task Plugin_without_popup_list_uses_numbered_pages()
    {
        for (var i = 10; i < 20; i++) Write($"pc/gma3_library/datapools/macros/m{i}.xml", "m" + i);
        Sync(Pc("pc"), "pc");
        Directory.CreateDirectory(P("desk/shared/shows"));
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        Environment.SetEnvironmentVariable("NO_POPUP", "1");
        try { await Plugin(s, "desk", "Console", null, "Get from cloud", "1", "More", "12"); }
        finally { Environment.SetEnvironmentVariable("NO_POPUP", null); }
        Assert.Single(Directory.GetFiles(P("desk/gma3_library/datapools/macros")));
    }

    [Fact]
    public async Task Show_saved_without_connection_is_sent_later()
    {
        Directory.CreateDirectory(P("desk/shared/shows"));
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        srv.Dispose();
        var o = await Plugin(s, "desk", "Console", "made offline", "Save + upload show");
        Assert.Contains("waiting list", o);
        Assert.Empty(Cloud());
        srv.Restart();
        using var _ = srv;
        o = await Plugin(s, "desk", "Console", null, "Send now");
        Assert.Contains("1 waiting file(s) sent", o);
        Assert.Equal("made offline", Read("cloud/MA3/Showfiles/Festival.show"));
        Assert.DoesNotContain("waiting", await Plugin(s, "desk", "Console", null));
    }

    [Fact]
    public async Task Plugin_finds_laptops_switches_and_asks_for_a_new_code()
    {
        Directory.CreateDirectory(P("desk/shared/shows"));
        using var svc = Service(new() { OneDrive = cloud });
        svc.Settings.StationName = "ANNA";
        var (srv, s) = Server(svc);
        using var _ = srv;
        var o = await Plugin(s, "desk", "onPC", null, "Connection", "Find automatically", "ANNA");
        Assert.Contains("Connected to ANNA at 127.0.0.1", o);

        using var svc2 = Service(new() { OneDrive = cloud });
        svc2.Settings.StationName = "BEN";
        var (srv2, s2) = Server(svc2);
        using var _2 = srv2;
        o = await Plugin(s, "desk", "onPC", null, "Connection", "Type an address", "Address=127.0.0.1", $"Port={s2.Port}", "Connect",
            "Code=" + s2.PairingCode.ToLowerInvariant(), "Connect");
        Assert.Contains("Connected to BEN", o);
        o = await Plugin(s, "desk", "onPC", null, "Connection", "Switch to:  ANNA");
        Assert.Contains("In use:  BEN", o);
        Assert.Contains("Connected to ANNA", await Plugin(s, "desk", "onPC", null));
    }

    [Fact]
    public async Task Sending_a_kind_that_is_not_synced_still_uploads_it()
    {
        Write("pc/gma3_library/users/crew.xml", "u");
        Directory.CreateDirectory(P("pc/shared/shows"));
        var set = new Settings { OneDrive = cloud, SkippedCategories = ["Users"] };
        set.Sources.Add(Pc("pc"));
        using var svc = Service(set);
        var (srv, s) = Server(svc);
        using var _ = srv;
        await Plugin(s, "pc", "onPC", null, "Send to cloud", "Users", "crew.xml");
        Assert.Equal(["MA3/Users/crew.xml"], Cloud());
    }

    [Fact]
    public async Task Sync_everything_exports_pools_and_sends_only_changes()
    {
        Directory.CreateDirectory(P("desk/shared/shows"));
        Write("desk/gma3_library/datapools/macros/Blackout.xml", "exported by hand");
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        var o = await Plugin(s, "desk", "Console", "show", "Sync everything");
        Assert.Contains("7 item(s) exported from this show. | Not exported: Broken", o);
        Assert.Equal(["MA3/Fixture Profiles/Festival - My Spot.xml", "MA3/Macros/Blackout.xml", "MA3/Macros/Festival - Blackout 3.xml",
            "MA3/Macros/Festival - Blackout.xml", "MA3/Macros/Festival - Go_Stop.xml", "MA3/Plugins/Festival - Picker.xml",
            "MA3/Showfiles/Festival.show", "MA3/User Profiles/Festival - Default.xml", "MA3/Users/Festival - Admin.xml"], Cloud());
        Assert.Equal("exported by hand", Read("cloud/MA3/Macros/Blackout.xml"));
        o = await Plugin(s, "desk", "Console", null, "Sync everything");
        Assert.Matches(@"[1-9]\d* already in the cloud", o);
        Assert.Equal(9, Cloud().Length);
        Assert.False(Directory.Exists(P("cloud/_History")));
    }

    [Fact]
    public async Task Sync_everything_includes_optional_kinds_only_when_ticked()
    {
        Directory.CreateDirectory(P("desk/shared/shows"));
        Write("desk/gma3_library/datapools/sequences/by hand.xml", "h");
        Write("desk/gma3_library/media/images/logo.png", "l");
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        await Plugin(s, "desk", "Console", "show", "Sync everything");
        Assert.DoesNotContain(Cloud(), f => f.Contains("Sequences") || f.Contains("Images") || f.Contains("Presets"));

        svc.Settings.AlsoSync = ["Sequences", "Presets"];
        await Plugin(s, "desk", "Console", "show", "Sync everything");
        Assert.Equal(["MA3/Presets/Festival - Color - Red.xml", "MA3/Presets/Festival - Dimmer - Full.xml", "MA3/Sequences/Festival - Main.xml", "MA3/Sequences/by hand.xml"],
            Cloud().Where(f => f.Contains("Sequences") || f.Contains("Images") || f.Contains("Presets")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Plugin_main_folders_can_be_chosen()
    {
        foreach (var f in new[] { "mvr/Hall.mvr", "datapools/sequences/s.xml", "datapools/macros/m.xml" }) Write("pc/gma3_library/" + f, f);
        Sync(Pc("pc"), "pc");
        Write("plots/p.pdf", "p");
        Sync(new() { Id = "plots", Name = "plots", Path = P("plots"), Category = "Plots" }, "plots");
        Directory.CreateDirectory(P("desk/shared/shows"));
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        Assert.Contains("Files in the cloud: Macros  (1) | MVR files  (1) | Plots  (1) | Everything else  (1)", await Plugin(s, "desk", "Console", null, "Get from cloud"));
        await Plugin(s, "desk", "Console", null, "Main folders", "[x]  MVR", "[x]  Plots", "[   ]  Sequences", "< Done");
        var o = await Plugin(s, "desk", "Console", null, "Get from cloud", "Everything else", "MVR files", "Hall.mvr");
        Assert.Contains("Files in the cloud: Macros  (1) | Sequences  (1) | Everything else  (2)", o);
        Assert.Equal("mvr/Hall.mvr", Read("desk/gma3_library/mvr/Hall.mvr"));
        await Plugin(s, "desk", "Console", null, "Main folders", "Back to the standard", "< Done");
        Assert.Contains("MVR files  (1) | Plots  (1) | Everything else  (1)", await Plugin(s, "desk", "Console", null, "Get from cloud"));
    }

    [Fact]
    public void Plugin_sorts_files_like_the_app()
    {
        var lua = File.ReadAllText(Path.Combine(Repo, "plugin/ma3/MACloudSync.lua"));
        var rows = System.Text.RegularExpressions.Regex.Matches(lua, @"^  \{ ""(.+?)"", ""(.*?)""(.*) \},$", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.Contains("also = true")));
        Assert.Equal(Ma3Layout.Kinds.Select(k => (k.Category, k.Folder, k.Group != "")), rows);
        foreach (var k in Ma3Layout.Kinds)
            Assert.Equal($"gma3_library/{(k.Folder == "" ? "" : k.Folder + "/")}a.xml", Ma3Layout.InstallPath($"MA3/{k.Category}/a.xml"));
    }

    [Fact]
    public void Optional_kinds_are_off_and_move_out_of_the_old_folder_when_ticked()
    {
        var set = new Settings();
        Assert.Contains("Sequences", set.Skipped);
        Assert.DoesNotContain("Macros", set.Skipped);
        set.AlsoSync = ["Sequences", "Views"];
        Assert.DoesNotContain("Sequences", set.Skipped);

        // The way 1.7.2 stored them.
        Write("pc/gma3_library/datapools/sequences/s.xml", "1");
        Write("pc/gma3_library/userprofiles/views/v.xml", "2");
        Sync(Pc("pc"), "pc");
        foreach (var (now, old) in new[] { ("Sequences/s.xml", "Library/datapools/sequences/s.xml"), ("Views/v.xml", "User Profiles/views/v.xml") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(P("cloud/MA3/" + old))!);
            File.Move(P("cloud/MA3/" + now), P("cloud/MA3/" + old));
            foreach (var f in Directory.GetFiles(P("data-anna/state"), "*.json", SearchOption.AllDirectories))
                File.WriteAllText(f, File.ReadAllText(f).Replace("MA3/" + now, "MA3/" + old));
        }
        Write("pc/gma3_library/datapools/sequences/s.xml", "changed");
        engine.Sync(Pc("pc"), P("pc"), Lib, new Settings().Skipped);
        Assert.Equal(["MA3/Library/datapools/sequences/s.xml", "MA3/User Profiles/views/v.xml"], Cloud());
        Assert.Equal("1", Read("cloud/MA3/Library/datapools/sequences/s.xml"));
        engine.Sync(Pc("pc"), P("pc"), Lib, set.Skipped);
        Assert.Equal(["MA3/Sequences/s.xml", "MA3/Views/v.xml"], Cloud());
        Assert.Equal("changed", Read("cloud/MA3/Sequences/s.xml"));
    }

    [Fact]
    public void Browses_folders_and_downloads_them_as_they_are()
    {
        foreach (var f in new[] { "MA3/Macros/a.xml", "MA3/Macros/Tour/b.xml", "MA3/Macros/Tour/Old/b.xml", "MA3/Library/x.xml", "Other/docs/rider.pdf" }) Write("cloud/" + f, f);
        var all = Lib.List();
        var (folders, files) = CloudFolders.In(all, "");
        Assert.Equal([("Files from other folders", 1), ("Macros", 3), ("Other library items", 1)], folders.Select(f => (f.Name, f.Count)));
        Assert.Empty(files);
        (folders, files) = CloudFolders.In(all, "MA3/Macros");
        Assert.Equal("MA3/Macros/Tour", Assert.Single(folders).Path);
        Assert.Equal("a.xml", Assert.Single(files).Name);
        Assert.Equal(["MA3/Macros", "", "", "Other"], new[] { "MA3/Macros/Tour", "MA3/Macros", "Other", "Other/docs" }.Select(CloudFolders.Parent));

        foreach (var (f, name) in CloudFolders.ToSave(all, ["MA3/Macros/Tour"], [.. files, .. all.Where(f => f.Name == "b.xml")]))
            engine.Download(Lib, f.Path, null, P("out"), null, name);
        Assert.Equal(["Tour/Old/b.xml", "Tour/b.xml", "a.xml"], Directory.GetFiles(P("out"), "*", SearchOption.AllDirectories).Select(f => Ma3Layout.Rel(P("out"), f)).Order(StringComparer.Ordinal));
        // The same name from two folders: neither replaces the other.
        Assert.Equal(["Macros/Tour/Old/b.xml", "b.xml"], CloudFolders.ToSave(all, [], all.Where(f => f.Name == "b.xml").OrderBy(f => f.Path.Length)).Select(x => x.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Sync_everything_offline_keeps_the_show_waiting()
    {
        Directory.CreateDirectory(P("desk/shared/shows"));
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        srv.Dispose();
        Assert.Contains("not sent", await Plugin(s, "desk", "Console", "show", "Sync everything"));
        srv.Restart();
        using var _ = srv;
        Assert.Contains("8 waiting file(s) sent", await Plugin(s, "desk", "Console", null, "Send now"));
        Assert.Equal(8, Cloud().Length);
    }

    [Fact]
    public void Many_laptops_with_the_same_files_make_no_duplicates()
    {
        foreach (var n in new[] { "a", "b", "c", "d", "e" })
        {
            Settings.DataDir = P("data-" + n); // every laptop has its own memory
            Write(n + "/shared/shows/A.show", n is "a" or "b" ? "one version" : "another one");
            Sync(Pc(n), n);
            Sync(Pc(n), n);
        }
        Assert.Equal(2, Cloud().Length); // two real versions, not five files
    }

    sealed class FakeGitHub(string json, string exe, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(
            r.RequestUri!.AbsoluteUri == "https://api.github.com/repos/me/app/releases/latest" ? new HttpResponseMessage(code) { Content = new StringContent(json) }
            : r.RequestUri.AbsoluteUri == "https://x/exe" ? new(HttpStatusCode.OK) { Content = new StringContent(exe) } : new(HttpStatusCode.NotFound));
    }

    static string Release(string tag, string content) => $$"""
        {"tag_name":"{{tag}}","assets":[{"name":"MACloudSync.exe","digest":"sha256:00","browser_download_url":"https://x/wrong"},
        {"name":"MACloudSync-1.3.0.macsupdate","digest":"sha256:{{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)))}}","browser_download_url":"https://x/exe"}]}
        """;

    [Fact]
    public async Task Online_update_is_found_downloaded_and_checked()
    {
        var good = new OnlineUpdates(new(new FakeGitHub(Release("v1.3.0", "new app"), "new app")));
        var v = (await good.Latest("me/app"))!;
        Assert.Equal(new Version(1, 3, 0), v.Version);
        var last = 0;
        Assert.Equal("new app", File.ReadAllText(await good.Download(v, p => last = p)));
        Assert.Equal(100, last);

        var tampered = new OnlineUpdates(new(new FakeGitHub(Release("v1.3.0", "new app"), "evil app")));
        Assert.Contains("not installed", (await Assert.ThrowsAsync<IOException>(async () => await tampered.Download((await tampered.Latest("me/app"))!, _ => { }))).Message);
        Assert.Null(await new OnlineUpdates(new(new FakeGitHub("{\"tag_name\":\"v2.0.0\",\"assets\":[]}", ""))).Latest("me/app"));
        await Assert.ThrowsAsync<IOException>(() => new OnlineUpdates(new(new FakeGitHub("", "", HttpStatusCode.NotFound))).Latest("me/app"));
        await Assert.ThrowsAsync<IOException>(() => new OnlineUpdates(new(new FakeGitHub("<html>", ""))).Latest("me/app"));
    }

    sealed class Files(Dictionary<string, string> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(
            files.TryGetValue(r.RequestUri!.AbsoluteUri, out var text) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) } : new(HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Update_comes_from_the_files_of_the_project()
    {
        const string raw = "https://raw.githubusercontent.com/me/app/HEAD/update/";
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("new app"u8));
        var files = new Dictionary<string, string> { [raw + "latest.txt"] = $"1.9.0 {hash}\n", [raw + "MACloudSync-1.9.0.macsupdate"] = "new app",
            ["https://api.github.com/repos/me/app/releases/latest"] = Release("v1.3.0", "old") };
        var online = new OnlineUpdates(new(new Files(files)));
        var v = (await online.Latest("me/app"))!;
        Assert.Equal(new Version(1, 9, 0), v.Version);
        Assert.Equal("new app", File.ReadAllText(await online.Download(v, _ => { })));
        files[raw + "MACloudSync-1.9.0.macsupdate"] = "evil app";
        await Assert.ThrowsAsync<IOException>(() => online.Download(v, _ => { }));
        files[raw + "latest.txt"] = "1.9.0 ../../x";
        await Assert.ThrowsAsync<IOException>(() => online.Latest("me/app"));
    }

    [Fact]
    public void The_offered_update_matches_the_version_and_the_file()
    {
        var latest = File.ReadAllText(Path.Combine(Repo, "update/latest.txt")).Trim().Split(' ');
        Assert.Equal(PluginInstaller.Version, latest[0]);
        Assert.Equal(Library.HashFile(Path.Combine(Repo, $"update/MACloudSync-{latest[0]}.macsupdate")), latest[1]);
    }

    [Fact]
    public void Update_file_only_opens_with_the_right_key()
    {
        byte[] key = [.. Enumerable.Range(0, 32).Select(i => (byte)i)], other = new byte[32];
        var text = "MZ This program is the app " + new string('x', 5000);
        string exe = Write("new.exe", text), update = P("u.macsupdate"), output = P("out.exe");
        UpdateFile.Write(exe, update, key);
        Assert.DoesNotContain("This program", File.ReadAllText(update));
        UpdateFile.Extract(update, output, key);
        Assert.Equal(text, File.ReadAllText(output));

        File.Delete(output);
        Assert.Throws<IOException>(() => UpdateFile.Extract(update, output, other));
        Assert.Throws<IOException>(() => UpdateFile.Extract(update, output, null));
        Assert.Throws<IOException>(() => UpdateFile.Extract(exe, output, key)); // a plain .exe is not an update file
        var bytes = File.ReadAllBytes(update);
        bytes[^1] ^= 1;
        File.WriteAllBytes(update, bytes);
        Assert.Throws<IOException>(() => UpdateFile.Extract(update, output, key));
        Assert.False(File.Exists(output));
    }

    sealed class CodeOnly(string? csproj) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(
            csproj != null && r.RequestUri!.AbsoluteUri == "https://raw.githubusercontent.com/me/app/HEAD/src/App/App.csproj"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(csproj) } : new(HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Without_a_release_the_version_in_the_code_is_reported()
    {
        var v = await new OnlineUpdates(new(new CodeOnly("<Project><Version>1.4.0</Version></Project>"))).Latest("me/app");
        Assert.Equal(new OnlineVersion(new(1, 4, 0), null, ""), v);
        await Assert.ThrowsAsync<IOException>(() => new OnlineUpdates(new(new CodeOnly("<Project/>"))).Latest("me/app"));
        await Assert.ThrowsAsync<IOException>(() => new OnlineUpdates(new(new CodeOnly(null))).Latest("me/app"));
    }

    [Theory]
    [InlineData("me/app", "me/app")] [InlineData(" https://github.com/me/my.app.git ", "me/my.app")] [InlineData("https://github.com/me/app/", "me/app")]
    [InlineData("nonsense", null)] [InlineData("https://evil.com/me/app", null)] [InlineData("me/app/../../x", null)]
    public void Reads_github_project(string text, string? expected) => Assert.Equal(expected, OnlineUpdates.ParseProject(text));

    [Fact]
    public void Crew_laptops_share_one_pairing_code()
    {
        var nas = Dest("nas");
        var anna = new Settings { OneDrive = cloud };
        var ben = new Settings { OneDrive = cloud, Nas = nas };
        var hub = new Settings { Nas = nas };
        foreach (var x in new[] { anna, ben, hub }) Service(x).SharePairingCode();
        Assert.Equal(anna.PairingCode, ben.PairingCode);
        Assert.Equal(anna.PairingCode, hub.PairingCode);
        Service(ben).SharePairingCode("NEWCODE22");
        Service(anna).SharePairingCode();
        Assert.Equal("NEWCODE22", anna.PairingCode);
    }

    [Fact]
    public async Task OnPc_plugin_syncs_the_watched_folder_in_place()
    {
        Directory.CreateDirectory(P("pc/shared/shows"));
        var set = new Settings { OneDrive = cloud };
        set.Sources.Add(Pc("pc"));
        using var svc = Service(set);
        var (srv, s) = Server(svc);
        using var _ = srv;
        Assert.Contains("cloud: saved", await Plugin(s, "pc", "onPC", "show!", "Save + upload show"));
        Assert.Equal("show!", Read("cloud/MA3/Showfiles/Festival.show"));
        Assert.False(Directory.Exists(P("data-anna/consoles")));
    }

    [Fact]
    public async Task Server_rejects_wrong_code_and_bad_paths()
    {
        using var svc = Service(new() { OneDrive = cloud });
        var (srv, s) = Server(svc);
        using var _ = srv;
        using var http = new HttpClient { BaseAddress = new($"http://127.0.0.1:{s.Port}") };
        async Task<HttpStatusCode> Send(HttpMethod m, string url, string code)
        {
            var r = new HttpRequestMessage(m, url) { Content = new StringContent("x") };
            r.Headers.Add("X-Code", code);
            r.Headers.Add("X-Plugin", PluginInstaller.Version);
            return (await http.SendAsync(r)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Send(HttpMethod.Get, "/ping", s.PairingCode));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(HttpMethod.Put, "/file?path=shared%2Fshows%2F..%2F..%2Fx", s.PairingCode));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(HttpMethod.Get, "/file?path=.macloud%2Flibrary.json", s.PairingCode));
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Forbidden, await Send(HttpMethod.Get, "/ping", "nope"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Send(HttpMethod.Get, "/ping", s.PairingCode));
    }
}
