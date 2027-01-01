MA CLOUD SYNC HUB

Runs on a NAS that supports Docker (for example Synology Container Manager or QNAP Container Station),
so a grandMA3 console can save and load without a laptop.

1. Copy this folder to the NAS, for example to /volume1/docker/macloudsync.
2. Edit compose.yaml: change /volume1/shows to the folder the Windows app uses as its NAS folder.
   Keep ":/library" behind it.
3. In Container Manager choose Project > Create, pick this folder, and start it.
4. Open the container's log. It shows the address and pairing code.
5. On the console: plugin > Connection > Find automatically.

If you also use the Windows app with the same NAS folder, the pairing code is the same everywhere.

OneDrive: let the NAS copy the folder there, for example with Synology Cloud Sync (choose "Upload local
changes only" and switch off deleting at the destination if you want OneDrive to keep everything).

Only use the hub on a network you trust. To reach it from a venue over the internet, use a VPN to your
network. Never open its port on your router.
