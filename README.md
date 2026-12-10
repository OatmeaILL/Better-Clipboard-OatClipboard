# OatClipboard

**English** | [中文](README.zh-CN.md)

A small clipboard manager for Windows. It replaces the built-in Win+V history with something that doesn't randomly lose entries. Written in C# / WPF on .NET 10, with no third-party dependencies.

## Why

Win+V sometimes drops items for no obvious reason. OatClipboard keeps every copy in a gzip-compressed index plus PNG caches, and nothing leaves the machine.

## Features

- Stores text, rich text (RTF/HTML), clipboard images, image files, and files/folders
- Pin, search, filter by type, and a trash you can restore from
- Click an entry to write it back and paste it into the window you came from
- Optional takeover of Win+V — disables Explorer's own shortcut and restarts Explorer once
- Light, dark, or follow-system theme
- Chinese and English interface
- Everything lives in `data\` next to the executable

## Requirements

- Windows 10 or 11 (x64 or ARM64)
- .NET 10 Desktop Runtime

Keep the program in a folder you can write to. It stores history next to the executable, so `C:\Program Files` won't work.

### Running on another PC

The build above needs .NET 10 Desktop Runtime installed. To make a standalone build that runs without it:

```powershell
dotnet publish -c Release -r win-x64 --self-contained
```

Use `-r win-arm64` on ARM devices.

## Build

```powershell
dotnet build -c Release
```

Output: `bin\Release\net10.0-windows\OatClipboard.exe`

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
