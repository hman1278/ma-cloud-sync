# The grandMA3 plugin

The plugin lives in `plugin/ma3`. It runs on grandMA3 onPC and is built to run on consoles.

## Install it from the app, not from this project

The files here contain the placeholders `@HOST@`, `@PORT@` and `@CODE@`. The app fills them in when you press **Install plugin on this laptop** or **Put plugin on a USB stick**.

> **Do not share an installed copy of the plugin.** It contains your laptop's address and your pairing code. To give the plugin to somebody else, send them the app or a link to this project.

The app never uploads its own plugin to your cloud folder, and **Sync everything** leaves it out.

## Menu

| Button | What it does |
| --- | --- |
| Save + upload show | Saves the current show and sends it |
| Sync everything | Saves the show, exports its macros, plugins, users, user profiles and fixture types, and sends what is new or changed. Includes the extra kinds ticked in the app (on a hub: `AlsoSync` in `settings.json`) |
| Get from cloud | Lists everything in the cloud. Get one file or a whole list |
| Send to cloud | Lists the files on this station. Send one or a whole list |
| Main folders | Choose which folders the lists show first. The rest is under Everything else |
| Connection | Find or switch laptops, type an address, or see what this station supports |

If there is no connection, the show is saved on the station and put on a waiting list. The plugin offers to send it the next time it is connected.

## Versions

The top of the menu shows the version of the plugin and of the app it is connected to. They always get the same version number, and only work together when the first two numbers match: plugin 1.8.0 works with any 1.8.x app or hub. Both sides check this.

## What it sends

The plugin only talks to the laptop or hub you connect it to. It sends the files you choose, the station's network name and the pairing code. The connection is not encrypted, so use it on a network you trust.
