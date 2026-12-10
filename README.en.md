# OatClipboard

[中文](README.md) | **English**

A clipboard manager for Windows, built to replace the built-in Win+V. C# / WPF on .NET 10, no third-party dependencies.

<p align="center">
  <img src="design/demo/main-en.png" width="372" alt="Main panel">
</p>

## Why

Win+V sometimes drops entries for no obvious reason. OatClipboard writes every copy into a local gzip index and PNG cache. Nothing leaves the machine.

## What's different

- **The index can't be corrupted**: it's written to a temp file and swapped in whole. A crash or power loss costs you the last few seconds of changes, never a broken index. A failed load is backed up as `.bad` instead of starting empty.
- **Fully offline**: no account, no network calls, no telemetry. There isn't a single HTTP client in the code.
- **No third-party dependencies**: 27 source files, roughly 8,500 lines, zero NuGet packages. You get an exe and a dll; a self-contained publish doesn't even need .NET installed.
- **Files are paths only**: copying two hundred files doesn't stuff two hundred copies into the cache, and your files are never read, moved, or deleted. Emptying the trash only clears this app's records and thumbnails.
- **Migrating is copying a folder**: history, settings, and caches all live in `data\` next to the executable.
- **Win+V takeover is reversible**: switch it off in settings and Explorer's shortcut returns. No leftover threads or registry junk.
- **Language and theme apply instantly**: no restart; the panel, settings, and tray all follow. Preview windows that are already open need to be reopened.

## Features

- Text, rich text (RTF / HTML), clipboard images, image files, files and folders
- Pin, search, filter by type, and a trash you can restore from
- Click an entry to write it back and paste it into the window you came from
- Optional takeover of Win+V — disables Explorer's own shortcut and opens OatClipboard instead
- Light, dark, or follow-system theme
- Chinese and English interface, switchable in settings
- Everything lives in `data\` next to the executable

### Expand files

One entry can hold several files. Open it to paste a single item, use `Ctrl` + click to select several, or drag a box over them. Right-click to paste, save a copy, or remove items from the record. Removing only touches the history entry, never the source files.

<p align="center">
  <img src="design/demo/gallery-en.png" width="430" alt="Expand files">
</p>

### Settings

Language, theme, shortcut, run at login, Win+V takeover, batch size, and history cleanup — all in one window.

<p align="center">
  <img src="design/demo/settings-en.png" width="430" alt="Settings">
</p>

## Requirements

- Windows 10 or 11 (x64 / ARM64)
- .NET 10 Desktop Runtime

Keep the program in a folder you can write to. History sits next to the executable, so `C:\Program Files` won't work.

## Build

```powershell
dotnet build -c Release
```

Output: `bin\Release\net10.0-windows\OatClipboard.exe`

### Running on another PC

The build above needs .NET 10 Desktop Runtime on the target machine. For a standalone build:

```powershell
dotnet publish -c Release -r win-x64 --self-contained
```

Use `-r win-arm64` on ARM devices.

## Run

```powershell
.\bin\Release\net10.0-windows\OatClipboard.exe --show
```

`--show` opens the panel on launch. Without it, the app starts in the tray.

## Data

| Path | Contents |
|---|---|
| `data\index.json.gz` | history index (gzip) |
| `data\settings.json` | settings |
| `data\blobs\` | clipboard image PNGs |
| `data\thumbs\` | thumbnails |
| `data\log.txt` | log, rotates at 2 MB |

## Notes

- Files and folders are stored as paths only. OatClipboard never reads, moves, or deletes your files.
- Images copied from the clipboard are cached as PNG. Deleting the cache can't be undone.
- Taking over Win+V restarts Explorer once.
