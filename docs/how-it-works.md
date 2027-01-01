# How it works

```
laptop folder, USB sticks ──► Windows app ──► OneDrive folder and/or NAS folder
console or onPC ──► plugin ──► Windows app or NAS hub ──► same folders
```

The app does not sign in to OneDrive. It copies files into the folder that the OneDrive app on Windows keeps in sync.

## The cloud folder

| Folder | Contents |
| --- | --- |
| `MA3/Showfiles`, `MA3/Macros`, … | Current files, sorted by kind |
| `MA3/Sequences`, `MA3/Presets`, … | Optional kinds. Stored under `MA3/Library` and `MA3/User Profiles` before 1.8.0 |
| `MA3/MVR` | MVR files, wherever they were found |
| `MA3/` + your own name | Folders added in the app under Laptop & USB |
| `Other` | Files from folders that are not grandMA3 folders |
| `_History` | Earlier versions of changed files |
| `_Deleted` | Files deleted in the app |
| `.macloud` | Bookkeeping, including the shared pairing code |

## Rules

- Nothing is ever deleted from the cloud because it disappeared from a laptop or stick.
- Files are compared by content, so the same file on many laptops is stored once.
- A file is only replaced by a laptop or stick that had the current version. Otherwise both are kept.
- Every copy goes through a temporary file and is checked, so a pulled stick leaves no half-written show.

## The code

| Folder | Contents |
| --- | --- |
| `src/Core` | Sync engine and the server the plugin talks to |
| `src/App` | Windows app |
| `src/Hub`, `hub` | Version for a NAS, and its Docker setup |
| `plugin/ma3` | grandMA3 plugin |
| `update` | Locked update files that installed apps download. They cannot be opened or run without the app |
| `tests` | Automated tests, including the plugin against a stand-in for grandMA3 |
