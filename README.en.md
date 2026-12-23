# OatClipboard

[中文](README.md) | **English**

**A local replacement for Win+V: keep a searchable, restorable copy of the text, screenshots and files you copy on your PC.**

[Download the latest release](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/latest) · [All releases](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases) · [Report an issue](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/issues)

<p align="center">
  <img src="design/demo/main-en.png" width="372" alt="Main panel">
</p>

## Why

Win+V sometimes drops entries, and its history does not survive a restart. OatClipboard writes each copy into a local gzip index and PNG cache so you can find it again.

- **Local only**: the code makes no network requests. History stays in `data\` next to the exe; nothing is uploaded and there is no telemetry.
- **No clipboard contents in logs**: logs record entry-kind tags, not clipboard text or your file paths.
- **Original files are left alone**: file and folder entries only store paths. Nothing is copied, moved or deleted, and cleanup only removes cache files the app itself created.

Best fit if you want **local storage, a Chinese/English UI and reliable screenshot history**. Not a fit if you need cross-platform sync or macOS / Linux support.

## Features

- Text, rich text (RTF / HTML), clipboard images, image files, files and folders
- Pin, search (with match highlighting and a titles-only mode), filter by type, and a trash you can restore from
- Entries are grouped by day and collapse from the header; right-click a day header to collapse all / expand today only / expand the last 7 days / expand all; the calendar jumps to any date that has entries
- Click an entry to write it back and paste it into the window you came from
- Or drag an entry straight into another application
- Multi-select with `Ctrl` / `Shift`, then right-click to pin, unpin, or trash in bulk; restore or delete in bulk from the trash
- Add a note to any entry (shown as its title and searchable)
- Pause capture (tray menu) and exclude apps by process name (Settings → General)
- Export / import history as a zip archive (Settings → Storage); the index is also backed up daily, keeping the last 5 copies
- Copy the full text or save it as `.txt` from the text preview window
- Take over Win+V (restarts Explorer once)
- Light, dark, or follow-system theme
- Chinese and English interface, switchable in settings
- Long text opens in its own window; `Ctrl` + wheel changes the font size
- Low performance mode: no scroll or transition animation, animations capped at 60 fps, thumbnails deferred while scrolling

### Grouped by day, calendar jump

Entries are grouped by day, older days collapse to one line and expand when you click the header; the calendar in the top-right jumps straight to any day that has records.

<p align="center">
  <img src="design/demo/calendar-en.png" width="372" alt="Calendar jump">
</p>

### Trash

Deleted entries go to the trash first; right-click to restore or delete for good. Clearing history works the same way.

<p align="center">
  <img src="design/demo/trash-en.png" width="372" alt="Trash">
</p>

### Expand files

One entry can hold several files. Open it to paste a single item, use `Ctrl` + click to select several, or drag a box over them. Right-click to paste, save a copy, or remove items from the record.

<p align="center">
  <img src="design/demo/gallery-en.png" width="470" alt="Expand files">
</p>

### Long text preview

Long text opens in its own window; `Ctrl` + wheel changes the font size. Text over 200k characters renders in batches — load the next batch when you need it.

<p align="center">
  <img src="design/demo/text-en.png" width="430" alt="Text preview">
</p>

### Settings

Language, theme, shortcut, run at login, Win+V takeover, and cleanup are grouped into four sections on the left.

<p align="center">
  <img src="design/demo/settings-en.png" width="560" alt="Settings">
</p>

<p align="center">
  <img src="design/demo/settings-behavior-en.png" width="400" alt="Behavior">
  <img src="design/demo/settings-cleanup-en.png" width="400" alt="Cleanup">
</p>

## Install

| Download | Size | Needs .NET 10 |
|---|---|---|
| [OatClipboard-0.5.1-win-x64.zip](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/download/v0.5.1/OatClipboard-0.5.1-win-x64.zip) | 208 KB | Yes |
| [OatClipboard-0.5.1-win-x64-portable.exe](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/download/v0.5.1/OatClipboard-0.5.1-win-x64-portable.exe) | 66 MB | No |

Both packages do the same thing; the 66 MB one bundles the runtime. For future versions, use the [latest release page](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/latest).

Extract anywhere writable. History lives in `data\` beside the exe, so `C:\Program Files` will fail and the app says so on startup.

The executables are not code-signed, so Windows SmartScreen may show an "unknown publisher" prompt. Download only from this project's GitHub Releases, or build from source as described below.

### Installing the runtime

The 208 KB package needs the .NET 10 runtime on the machine:

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
```

Or get it from the [.NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0) page — Windows x64, Desktop Runtime.

### Compatibility notes

- Supports **Windows 10 (1607 / 1809 / 21H2 LTSC or Enterprise)** and **Windows 11**, 64-bit only. Consumer Windows 10 Home / Pro 22H2 generally works too, but that OS version is past Microsoft's support window.
- The published packages target `win-x64` and will not run on 32-bit Windows 10; publish `win-arm64` for ARM64 devices, or `win-x86` for 32-bit systems.
- The self-contained single file extracts native dependencies to `%TEMP%` on first run. In managed environments that block execution from temp, use the framework-dependent package with the .NET 10 Desktop Runtime, or point `DOTNET_BUNDLE_EXTRACT_BASE_DIR` to a writable, executable directory.
- Windows 10 may lack the WebP image extension by default. When it is missing, WebP previews fall back to a file icon or show a decode failure message; other image formats are unaffected.
- `PerMonitorV2` DPI awareness is declared, so multi-monitor setups with mixed scaling render at each monitor's DPI.

## Build

```powershell
dotnet build -c Release
```

Output: `bin\Release\net10.0-windows\OatClipboard.exe`. It starts in the tray; `--show` opens the panel on launch.

### Publishing

```powershell
# Framework-dependent, about 200 KB
dotnet publish -c Release -r win-x64 --self-contained false

# Self-contained single file, about 66 MB
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
```

Use `-r win-arm64` on ARM devices.

The app itself is about 480 KB with no NuGet packages.

## Data

| Path | Contents |
|---|---|
| `data\index.json.gz` | history index (gzip) |
| `data\settings.json` | settings |
| `data\blobs\` | clipboard image PNGs, gone for good if deleted |
| `data\thumbs\` | thumbnails |
| `data\backups\` | daily index backups, last 5 kept |
| `data\drag\` | temporary PNGs exported for drag-and-drop, cleaned after a day |
| `data\log.txt` | log, rotates at 2 MB |

Files and folders are recorded as paths, not copied. OatClipboard never touches them.
