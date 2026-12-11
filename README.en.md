# OatClipboard

[中文](README.md) | **English**

A clipboard manager for Windows, built to replace the built-in Win+V. C# / WPF on .NET 10, no third-party dependencies.

<p align="center">
  <img src="design/demo/main-en.png" width="372" alt="Main panel">
</p>

## Why

Win+V sometimes drops entries for no obvious reason. OatClipboard writes every copy into a local gzip index and PNG cache.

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

## Install

Both packages are **functionally identical**. The only difference is whether the .NET runtime is bundled:

| Download | Size | .NET needed? |
|---|---|---|
| `OatClipboard-0.3.0-win-x64.zip` | 152 KB | Yes, one time |
| `OatClipboard-0.3.0-win-x64-portable.exe` | 67 MB | No, double-click and go |

The app itself is 450 KB; 99% of the 67 MB build is the .NET runtime and WPF framework.

### If you take the small package, install the runtime first

You need **.NET 10 Desktop Runtime**. Pick one:

**1. winget (fastest)**

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
```

**2. Download from Microsoft**

[.NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0) → choose **Windows x64** → **Desktop Runtime** (not the SDK, and you don't need ASP.NET Core).

**3. Verify**

```powershell
dotnet --list-runtimes
```

You should see `Microsoft.WindowsDesktop.App 10.x`.

> Windows ships with .NET Framework 4.8, which is a different product and cannot run this app.

### Where to extract

Anywhere **writable**: history lives in `data\` beside the exe. `C:\Program Files` won't work, and the app will tell you on startup.

## Requirements

- Windows 10 or 11 (x64 / ARM64)
- .NET 10 Desktop Runtime (small package only)

## Build

```powershell
dotnet build -c Release
```

Output: `bin\Release\net10.0-windows\OatClipboard.exe`

### Running on another PC

| Option | Size | .NET needed on target |
|---|---|---|
| Framework-dependent | **152 KB** | Yes |
| Self-contained single file | 67 MB | No |

The app itself is 450 KB (159K exe + 198K dll) with zero NuGet packages. 99% of the self-contained build is the .NET runtime and WPF framework — the app didn't get fat. WPF doesn't support `PublishTrimmed` (it breaks XAML reflection), so that weight can't be trimmed away.

```powershell
# Framework-dependent: four files, smallest
dotnet publish -c Release -r win-x64 --self-contained false

# Self-contained single file: one exe, double-click to run
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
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
