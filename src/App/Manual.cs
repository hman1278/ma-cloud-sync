namespace MACloudSync.App;

static class Manual
{
    public static readonly (string Title, string Text)[] Sections =
    [
        ("How it fits together", """
            Your laptop folder and USB sticks  →  this app  →  OneDrive, a NAS, or both.

            A grandMA3 console or onPC  →  the MA3 plugin  →  this app (or a NAS hub)  →  OneDrive or NAS.

            The plugin cannot sign in to OneDrive itself, because grandMA3 plugins have no secure internet connection. It needs something in between on the same network: a laptop running this app, or a NAS hub.
            """),
        ("Setting up OneDrive, a NAS and your crew", """
            1.  Sign in to the OneDrive app on Windows.
            2.  Settings > OneDrive > Choose folder.
            3.  For a second copy, Settings > NAS and type the path, for example \\nas\shows.

            Crew: one person shares the MA Cloud Sync folder from OneDrive with edit rights. Everyone else opens the share on onedrive.com, chooses Add shortcut to My files, and picks that folder under Settings > OneDrive.

            "Up to date" means everything has reached the OneDrive folder on this laptop. The OneDrive icon next to the clock shows whether it has gone online yet.
            """),
        ("Laptops and USB sticks", """
            grandMA3 onPC is found by itself. Other folders can be added under Laptop & USB.

            Plug in a stick and press Always sync this stick. From then on it syncs every time it is plugged in. Only its grandMA3 folder is read. Each laptop has its own list of sticks.

            Add a folder asks what is in it. Choose Sort it for me for grandMA3 folders or a mix. Choose MVR, Showfiles or another kind, and everything in that folder goes there in the cloud. Choose New cloud folder to make your own, such as Plots or Riders. In the plugin, files from your own folders are saved in gma3_library/cloud_downloads.

            MVR files go to their own MVR folder, wherever they are found.

            Deleting a file on a laptop or stick never deletes it from the cloud.
            """),
        ("Installing the plugin", """
            onPC on this laptop: MA3 plugin > Install plugin on this laptop.

            A console: switch on Consoles can connect, choose this laptop's address, plug in a USB stick and press Put plugin on a USB stick. Then put the stick in the console.

            In grandMA3: open the Plugins pool, edit an empty plugin, tap Import, choose Internal or the stick, and pick MACloudSync. Tap the plugin to open it.

            The plugin shows its own version and the version of the app at the top of its menu. It does not work with an app older than it needs: it says so, and you update that laptop's app first. When the app has a newer plugin, the plugin tells you to install it again.
            """),
        ("Connecting a console to a laptop", """
            1.  Put the console and laptop on the same network, by cable or through the same switch or router. Their IP addresses must match in the same way, for example 192.168.0.10 and 192.168.0.20 with subnet mask 255.255.255.0.
            2.  On the laptop: MA3 plugin > switch on Consoles can connect. If Windows Firewall asks, allow it for private and public networks.
            3.  On the console: plugin > Connection > Find automatically, and pick the laptop.
            """),
        ("Changing to another laptop or a new IP address", """
            You do not need to install the plugin again. In the plugin, choose Connection:

            •  Find automatically lists every laptop and hub on the network. Pick one.
            •  Type an address is for when that finds nothing. The address, code and port are shown in this app under MA3 plugin.
            •  Switch to goes back to one you used before.

            If a laptop got a new IP address, use Find automatically again.

            Laptops that share the same cloud folder share one pairing code, so switching between them asks for nothing. For a laptop with a different code, the plugin asks for it.
            """),
        ("Using the plugin", """
            Save + upload show: saves the current show and sends it.

            Sync everything: saves the show, exports its macros, plugins, users, user profiles and fixture types, and sends everything new or changed on the station. Exported items get the show name in front, for example "Festival - Blackout.xml".

            Get from cloud: lists of showfiles, macros, plugins, fixture profiles, MVR files, users, your own folders and everything else. Pick one file or get the whole list.

            Send to cloud: the same lists for files on the station. Macros and other pool items only appear once they are exported. The last line does that for you.

            Connection: change laptop, or check what this station supports.

            A downloaded show is opened from Menu > Backup > Load. Macros, plugins and fixture profiles are imported from their own pool or menu.
            """),
        ("Saving with no laptop", """
            No connection right now: save as usual in the plugin. The show is saved on the console and goes on a waiting list. Next time the plugin opens with a connection, it offers to send it.

            USB stick: save the show to a stick in grandMA3. It syncs when the stick is next plugged into a laptop that knows it.

            NAS hub: a small program for a NAS with Docker that does the laptop's job day and night. The console saves straight to it, and the NAS can pass everything on to OneDrive. It comes as a separate download with its own instructions. Away from home, the console needs a VPN to your network to reach it.
            """),
        ("Using the app on several computers", """
            Everyone picks the same shared folder under Settings. The computers do not talk to each other: each one looks at what is already in that folder before it uploads.

            The same file on ten laptops is stored once. An edited file replaces the cloud copy, and the old one is kept as an older version. A second copy only appears when two people changed the same file separately.

            To work on someone else's latest show, copy it from Cloud library first. Then your edits update that show instead of making a second copy.
            """),
        ("Older versions, conflicts and deleted files", """
            When a file changes, the previous one is kept: Cloud library > Older versions.

            If two people change the same show separately, both are kept. The second gets a name and date behind it.

            Delete from cloud removes a file for the whole crew but keeps it in the _Deleted folder. Copies on laptops and sticks stay and are not uploaded again unless they are edited. Settings > Upload missing files again brings them back.
            """),
        ("Installing and removing the app", """
            Open MACloudSync-Setup. You choose the folder, and whether you want a desktop icon. The app is always added to the Start menu, so you can search for MA Cloud Sync.

            Setup closes a running copy and keeps your settings. If you used the app without setup before, you can delete that old .exe afterwards.

            To remove it: Windows Settings > Apps > Installed apps > MA Cloud Sync > Uninstall. Your files, the cloud folder and your settings stay.
            """),
        ("Updating this app", """
            The app looks for new versions on GitHub by itself and downloads them. It installs them when its window is closed or minimized, nothing is syncing and no plugin has used it for 10 minutes, and then starts again in the tray. To do it right away, press Restart now on the Status page.

            To decide yourself, untick this under Settings > Version. Then nothing is installed until you press Update, or Check for updates. If a version is not offered for download, the app only tells you that it exists, and you need the update file from whoever gave you the app.

            From a file: Settings > Version > Update from file, and pick the update file (.macsupdate). The app restarts by itself and keeps all your settings. An update file only opens in the app, so it is no use to anybody who does not have it.
            """),
        ("When something does not work", """
            Nothing answered on this network: check that both are on the same network, that Consoles can connect is on, and that Windows Firewall allows MACloudSync. Try Type an address.

            The app is too old for this plugin: update the app on the laptop the plugin connects to.

            Wrong pairing code: compare it with the code under MA3 plugin.

            Too many wrong codes: wait a minute and try again.

            A macro is missing: it exists only inside the show. Use Sync everything, which exports it.

            The window is blank: start the app with MACloudSync.exe --software-rendering.

            Logs are in %LOCALAPPDATA%\MACloudSync.
            """),
    ];
}
