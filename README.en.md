# OatClipboard

[中文](README.md) | **English**

A clipboard manager for Windows that replaces the built-in Win+V. C# / WPF on .NET 10.

<p align="center">
  <img src="design/demo/main-en.png" width="372" alt="Main panel">
</p>

## Why

Win+V sometimes drops entries for no obvious reason. OatClipboard writes every copy into a local gzip index and PNG cache.

## Features

- Text, rich text (RTF / HTML), clipboard images, image files, files and folders
- Pin, search, filter by type, and a trash you can restore from
- Click an entry to write it back and paste it into the window you came from
- Or drag an entry straight into another application
- Take over Win+V: disable Explorer's own shortcut and open OatClipboard instead
- Light, dark, or follow-system theme
- Chinese and English interface, switchable in settings
- Everything lives in `data\` next to the executable

### Expand files

One entry can hold several files. Open it to paste a single item, use `Ctrl` + click to select several, or drag a box over them. Right-click to paste, save a copy, or remove items from the record. Removing only touches the history entry, not the source files.

<p align="center">
  <img src="design/demo/gallery-en.png" width="430" alt="Expand files">
</p>

### Settings

Language, theme, shortcut, run at login, Win+V takeover, batch size, and history cleanup, all in one window.

<p align="center">
  <img src="design/demo/settings-en.png" width="430" alt="Settings">
</p>

## Install

| Download | Size | Needs .NET 10 |
|---|---|---|
| `OatClipboard-0.3.0-win-x64.zip` | 152 KB | Yes |
| `OatClipboard-0.3.0-win-x64-portable.exe` | 67 MB | No |

Both packages do the same thing; the 67 MB one bundles the runtime.

Extract anywhere writable. History lives in `data\` beside the exe, so `C:\Program Files` will fail and the app says so on startup.

### Installing the runtime

The small package needs .NET 10 Desktop Runtime.

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
```

Or get it from the [.NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0) page — Windows x64, Desktop Runtime.

Run `dotnet --list-runtimes` afterwards and look for `Microsoft.WindowsDesktop.App 10.x`.

Windows ships with .NET Framework 4.8, a separate product line that can't run this app.

## Build

```powershell
dotnet build -c Release
```

Output: `bin\Release\net10.0-windows\OatClipboard.exe`

### Publishing

```powershell
# Framework-dependent, 152 KB
dotnet publish -c Release -r win-x64 --self-contained false

# Self-contained single file, 67 MB
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
```

Use `-r win-arm64` on ARM devices.

The app itself is 450 KB (159K exe + 198K dll) with no NuGet packages. The extra weight is the .NET runtime and WPF framework, and WPF doesn't support `PublishTrimmed`.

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
