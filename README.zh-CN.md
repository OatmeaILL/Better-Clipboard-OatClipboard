# OatClipboard

[English](README.md) | **中文**

Windows 上的一个小剪贴板管理器，用来替代系统自带的 Win+V 历史。它不会莫名其妙丢条目。用 C# / WPF 写在 .NET 10 上，没有任何第三方依赖。

## 为什么做这个

Win+V 有时会毫无理由地丢内容。OatClipboard 把每次复制都存进一个 gzip 压缩的索引和 PNG 缓存里，数据只在你自己电脑上。

## 功能

- 支持文本、富文本（RTF/HTML）、剪贴板图片、图片文件以及文件和文件夹
- 置顶、搜索、按类型筛选，回收站可随时恢复
- 点击条目写回剪贴板，并自动粘贴回原来的窗口
- 可选择接管 Win+V——禁用资源管理器自带快捷键并重启一次资源管理器
- 浅色、深色、跟随系统
- 中英文界面
- 所有数据都在程序旁边的 `data\` 里

## 环境要求

- Windows 10 或 11（x64 或 ARM64）
- .NET 10 Desktop Runtime

程序要放在有写权限的目录里。历史记录存在 exe 旁边，所以 `C:\Program Files` 不行。

### 在其他电脑上运行

上面的构建需要目标电脑装了 .NET 10 Desktop Runtime。想做成不依赖运行时的独立版本：

```powershell
dotnet publish -c Release -r win-x64 --self-contained
```

ARM 设备用 `-r win-arm64`。

## 构建

```powershell
dotnet build -c Release
```

产物：`bin\Release\net10.0-windows\OatClipboard.exe`

## 运行

```powershell
.\bin\Release\net10.0-windows\OatClipboard.exe --show
```

带上 `--show` 会在启动时打开面板；不带就直接进托盘。

## 数据

| 路径 | 内容 |
|---|---|
| `data\index.json.gz` | 历史索引（gzip） |
| `data\settings.json` | 设置 |
| `data\blobs\` | 剪贴板图片原图 PNG |
| `data\thumbs\` | 缩略图 |
| `data\log.txt` | 日志，超过 2 MB 轮转 |

## 说明

- 文件和文件夹只存路径。OatClipboard 不会读取、移动或删除你的文件。
- 从剪贴板复制的图片会缓存成 PNG，删掉缓存无法恢复。
- 接管 Win+V 会重启一次资源管理器。
