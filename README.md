# MA Cloud Sync

Windows app and grandMA3 plugin that keep showfiles, macros, plugins, users and fixture profiles in OneDrive, on a NAS, or both.

**Documentation:** [Manual](docs/manual.md) · [The plugin](docs/plugin.md) · [NAS hub](hub/README.txt) · [How it works](docs/how-it-works.md) · [Privacy](docs/privacy.md)

> Early version. It has automated tests, but has not been tested widely on real consoles. Keep your own backups.

## First start

1. Run `MACloudSync-Setup.exe`. It is not offered for download here; build it as described below. `MACloudSync.exe` is the same app without an installer. Windows SmartScreen may warn because the file is not signed: More info > Run anyway.
2. Settings > OneDrive > Choose folder. OneDrive for Windows must be signed in; it does the actual uploading.
3. Optional: Settings > NAS, for example `\\nas\shows`.
4. Laptop & USB: grandMA3 onPC is found by itself. Plug in a stick and press "Always sync this stick".
5. MA3 plugin: install it for onPC, or put it on a stick for a console.

Everything else is explained in the app under Manual. Update through Settings > Version.

If the window stays blank, start it with `MACloudSync.exe --software-rendering`.

Closing the window keeps the app syncing in the tray. Quit from the tray icon.

**Crew:** one person shares the `MA Cloud Sync` folder with edit rights. The others choose "Add shortcut to My files" on onedrive.com and pick that folder in the app.

## Rules

- Files only travel from laptops and sticks to the cloud. Deleting one locally never deletes it from the cloud.
- A changed file replaces the cloud copy; the old one is kept in `_History`.
- If two people change the same show separately, both are kept, the second under a new name.
- Deleting in the app moves a file to `_Deleted`. It is not uploaded again unless it is edited.
- Only the grandMA3 folders on a stick are read.
- To bring files back, use Files > Download, Files > Copy to laptop or USB, or the plugin. Nothing is downloaded on its own.

Not affiliated with or endorsed by MA Lighting. grandMA3 is their trademark.

## Building

Needs the .NET 10 SDK.

    dotnet test tests                                     # plugin tests need lua5.4 with luasocket
    dotnet publish src/App -c Release -r win-x64 -o dist -p:UpdateKey=/private/update.key  # makes dist/MACloudSync.exe
    dotnet run --project tools/Pack dist/MACloudSync.exe /private/update.key update/MACloudSync-1.8.1.macsupdate  # makes the update file that installed apps download, and update/latest.txt
    makensis -DVERSION=1.8.1 -DAPP="$PWD/dist/MACloudSync.exe" -DOUT="$PWD/dist/MACloudSync-Setup.exe" installer/setup.nsi  # needs NSIS

`update.key` is 32 random bytes. Keep it out of the project: apps only open update files made with the key they were built with.

`src/Hub` is the NAS version for consoles without a laptop (see `hub/`). `src/Core` is the sync engine and the server the plugin talks to, `src/App` the window, `plugin/ma3` the plugin.
Settings, `activity.log` and `crash.log` are in `%LOCALAPPDATA%\MACloudSync`.
