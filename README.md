# OatClipboard

**中文** | [English](README.en.md)

Windows 剪贴板管理器，用来替代系统自带的 Win+V。C# / WPF，.NET 10，零第三方依赖。

<p align="center">
  <img src="design/demo/main-zh.png" width="372" alt="主面板">
</p>

## 为什么做这个

Win+V 有时会莫名其妙地丢内容。OatClipboard 把每次复制都写进本地的 gzip 索引和 PNG 缓存，不联网。

## 功能

- 支持文本、富文本（RTF / HTML）、剪贴板图片、图片文件、文件和文件夹
- 置顶、搜索、按类型筛选，回收站可恢复
- 点条目写回剪贴板，并自动粘贴回原来的窗口
- 可接管 Win+V：禁用资源管理器自带的快捷键，改为打开 OatClipboard
- 浅色、深色、跟随系统
- 中英文界面，在设置里随时切换
- 所有数据都在程序旁边的 `data\`

### 展开文件

一条记录里可能有多个文件。展开后单击粘贴单个，`Ctrl` + 单击多选，空白处拖动框选，右键可以粘贴、另存为或从记录中移除。移除只改历史记录，不会动源文件。

<p align="center">
  <img src="design/demo/gallery-zh.png" width="430" alt="展开文件">
</p>

### 设置

语言、主题、快捷键、开机启动、Win+V 接管、每批加载数量、历史清理，都在一个窗口里。

<p align="center">
  <img src="design/demo/settings-zh.png" width="430" alt="设置">
</p>

## 安装

两个包**功能完全一样**，区别只在于带不带 .NET 运行时：

| 下载 | 体积 | 要装 .NET 吗 |
|---|---|---|
| `OatClipboard-0.3.0-win-x64.zip` | 152 KB | 要，一次性 |
| `OatClipboard-0.3.0-win-x64-portable.exe` | 67 MB | 不要，双击就跑 |

程序本体 450 KB。67 MB 那个包里 99% 是 .NET 运行时和 WPF 框架。

### 用轻量包的话，先装运行时

需要 **.NET 10 Desktop Runtime**。任选一种：

**1. winget（最快）**

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
```

**2. 官网下载**

[.NET 10 下载页](https://dotnet.microsoft.com/download/dotnet/10.0) → 选 **Windows x64** 的 **Desktop Runtime**（不是 SDK，也不用装 ASP.NET Core）。

**3. 验证装好了**

```powershell
dotnet --list-runtimes
```

能看到 `Microsoft.WindowsDesktop.App 10.x` 就对了。

> Windows 自带的是 .NET Framework 4.8，和 .NET 10 不是一回事——4.8 没法直接跑这个程序。

### 解压到哪

放哪都行，但**必须有写权限**：历史记录存在 exe 旁边的 `data\`。`C:\Program Files` 写不进去，程序启动时会提示。

## 环境要求

- Windows 10 或 11（x64 / ARM64）
- .NET 10 Desktop Runtime（只有轻量包需要）

## 构建

```powershell
dotnet build -c Release
```

产物：`bin\Release\net10.0-windows\OatClipboard.exe`

### 给别的电脑用

| 方式 | 体积 | 目标机要装 .NET |
|---|---|---|
| 框架依赖 | **152 KB** | 要 |
| 自包含单文件 | 67 MB | 不要 |

程序本身只有 450 KB（exe 159K + dll 198K），零 NuGet 依赖。自包含版里 99% 是 .NET 运行时和 WPF 框架，不是程序变胖了——而且 WPF 不支持 `PublishTrimmed`（会破坏 XAML 反射），减不掉。

```powershell
# 框架依赖：就四个文件，最小
dotnet publish -c Release -r win-x64 --self-contained false

# 自包含单文件：一个 exe，双击即用
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
```

ARM 设备把 `win-x64` 换成 `win-arm64`。

## 运行

```powershell
.\bin\Release\net10.0-windows\OatClipboard.exe --show
```

带 `--show` 启动时直接打开面板；不带就直接进托盘。

## 数据

| 路径 | 内容 |
|---|---|
| `data\index.json.gz` | 历史索引（gzip） |
| `data\settings.json` | 设置 |
| `data\blobs\` | 剪贴板图片原图 PNG |
| `data\thumbs\` | 缩略图 |
| `data\log.txt` | 日志，超过 2 MB 轮转 |

## 说明

- 文件和文件夹只存路径。OatClipboard 不读取、不移动、不删除你的文件。
- 从剪贴板复制的图片缓存成 PNG，删掉缓存无法恢复。
- 接管 Win+V 会重启一次资源管理器。
