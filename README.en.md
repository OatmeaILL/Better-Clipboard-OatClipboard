# OatClipboard

[中文](README.md) | **English**

A clipboard manager for Windows, built to replace the built-in Win+V. C# / WPF on .NET 10, no third-party dependencies.

<p align="center">
  <img src="design/demo/main-en.png" width="372" alt="Main panel">
</p>

## Why

Win+V sometimes drops entries for no obvious reason. OatClipboard writes every copy into a local gzip index and PNG cache.

## What's different

Saves go to a `.tmp` file and then replace the index in one move, so a power cut costs you the last few seconds at most, never a half-written file. If loading fails, the broken index is renamed to `.bad` and kept instead of starting from empty.

The app never goes online, and there is no HTTP client in the code. 27 source files, about 8,500 lines, and no NuGet packages at all. It builds to an exe and a dll; a self-contained publish doesn't even need .NET installed.

Files and folders are stored as paths, so nothing goes into the cache except thumbnails. Emptying the trash and "Remove from record" delete this app's records, never your files.

History, settings, and caches all live in `data\` next to the executable. Copying the folder to another PC is all it takes; there's no export step. Taking over Win+V is one registry value; switch it off in settings and it's gone.

Language and theme apply without a restart.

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
