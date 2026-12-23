# OatClipboard

**中文** | [English](README.en.md)

**Win+V 的本地替代品：复制过的文字、截图和文件，在本机留一份可查、可搜、可恢复的备份。**

[下载最新版](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/latest) · [全部版本](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases) · [问题反馈](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/issues)

<p align="center">
  <img src="design/demo/main-zh.png" width="372" alt="主面板">
</p>

## 为什么做这个

Win+V 有时会丢内容，重启后历史也没了。OatClipboard 把每次复制写进本机的 gzip 索引和 PNG 缓存，方便找回。

- **纯本地**：代码中没有网络请求；历史只写入程序目录旁的 `data\`，不上传、无遥测。
- **日志不记正文**：运行日志只记录条目类型等标记，不写剪贴板正文和你的文件路径。
- **不动原文件**：文件和文件夹只保存路径，不复制、移动或删除原文件；程序只清理自己生成的图片缓存。

适合想要**纯本地、中文界面、截图和历史可靠保存**的人；需要跨平台、云同步或 macOS / Linux 支持的话，这个工具不合适。

## 功能

- 文本、富文本（RTF / HTML）、剪贴板图片、图片文件、文件和文件夹
- 置顶、搜索（命中高亮，可只搜标题与文件名）、按类型筛选，回收站可恢复
- 记录按日期分组，点标题可折叠；日期标题右键可一键全部折叠 / 只展开今天 / 展开最近 7 天 / 全部展开；右上角月历能跳到有记录的日期
- 点条目写回剪贴板，并自动粘贴回原来的窗口
- 也可以把条目直接拖进别的程序
- 多选批量操作：`Ctrl` / `Shift` 多选后右键批量置顶、取消置顶、移入回收站，回收站里批量恢复或彻底删除
- 给条目起备注（备注作为显示标题并参与搜索）
- 暂停记录（托盘菜单勾选）、按来源进程排除（设置 → 常规）
- 导入 / 导出历史 zip 包（设置 → 存储），索引每天自动备份并保留最近 5 份
- 文本预览窗口可复制全文或另存为 `.txt`
- 接管 Win+V（会重启一次资源管理器）
- 浅色、深色、跟随系统
- 中英文界面，在设置里随时切换
- 长文本独立窗口预览，`Ctrl` + 滚轮调字号；可一键复制全文或另存为 `.txt`
- 低性能模式：关闭滚动与过渡动画、动画锁 60 帧，滚动时暂停加载缩略图

### 按日期分组，月历直达

记录按天分组，旧日期折叠成一行，点标题才展开；右上角的日历可以直接跳到有记录的那天。

<p align="center">
  <img src="design/demo/calendar-zh.png" width="372" alt="月历跳转">
</p>

### 回收站

删掉的记录先进回收站，右键可以恢复或彻底删除；清空历史也走这条路。

<p align="center">
  <img src="design/demo/trash-zh.png" width="372" alt="回收站">
</p>

### 展开文件

一条记录里可能有多个文件。展开后单击粘贴单个，`Ctrl` + 单击多选，空白处拖动框选，右键可以粘贴、另存为，或者把它们从这条记录里去掉。

<p align="center">
  <img src="design/demo/gallery-zh.png" width="470" alt="展开文件">
</p>

### 长文本预览

长文本在独立窗口里看，`Ctrl` + 滚轮调字号；超过 20 万字符会分批渲染，先显示一批，点“继续加载”再追加。

<p align="center">
  <img src="design/demo/text-zh.png" width="430" alt="文本预览">
</p>

### 设置

语言、主题、快捷键、开机启动、Win+V 接管、历史清理都按用途分在左侧四组里。

<p align="center">
  <img src="design/demo/settings-zh.png" width="560" alt="设置">
</p>

<p align="center">
  <img src="design/demo/settings-behavior-zh.png" width="400" alt="使用方式">
  <img src="design/demo/settings-cleanup-zh.png" width="400" alt="清理">
</p>

## 安装

| 下载 | 体积 | 需要 .NET 10 |
|---|---|---|
| [OatClipboard-0.5.1-win-x64.zip](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/download/v0.5.1/OatClipboard-0.5.1-win-x64.zip) | 208 KB | 是 |
| [OatClipboard-0.5.1-win-x64-portable.exe](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/download/v0.5.1/OatClipboard-0.5.1-win-x64-portable.exe) | 66 MB | 否 |

两个包功能相同，66 MB 那个包把运行库一起打包了。以后新版本从[最新版本页面](https://github.com/OatmeaILL/Better-Clipboard-OatClipboard/releases/latest)下载。

解压到有写权限的目录。历史存在 exe 旁边的 `data\`，放 `C:\Program Files` 会在启动时提示。

发布包未做代码签名，Windows SmartScreen 可能提示“未知发布者”。请只从本项目的 GitHub Releases 下载；介意的话也可以按下面「构建」一节从源码自行编译。

### 先装运行库

用 208 KB 那个包的话，电脑上要有 .NET 10 运行库：

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
```

也可以去 [.NET 10 下载页](https://dotnet.microsoft.com/download/dotnet/10.0) 选 Windows x64 的 Desktop Runtime。

### 兼容性说明

- 支持 **Windows 10（1607 / 1809 / 21H2 LTSC 或 Enterprise）** 与 **Windows 11**，需要 64 位系统。普通 Windows 10 家庭版 / 专业版 22H2 通常也可运行，但该系统版本已不在微软支持期内。
- 当前发布包为 `win-x64`，不能用于 32 位 Windows 10；ARM64 设备请用 `win-arm64` 重新发布，32 位系统需要单独发布 `win-x86`。
- 自包含单文件首次运行会把原生依赖解压到 `%TEMP%`；企业受控环境如果禁止从临时目录执行程序，请改用框架依赖包并安装 .NET 10 Desktop Runtime，或把 `DOTNET_BUNDLE_EXTRACT_BASE_DIR` 指向可写且允许执行的目录。
- Windows 10 默认可能没有 WebP 图像扩展：缺失时 WebP 预览会回退到文件图标或显示解码失败提示，不影响其它图片格式。
- 已声明 `PerMonitorV2` DPI 感知，混合缩放比例的多显示器环境下按每屏 DPI 渲染。

## 构建

```powershell
dotnet build -c Release
```

产物：`bin\Release\net10.0-windows\OatClipboard.exe`。双击运行会进托盘，加 `--show` 启动时直接打开面板。

### 发布

```powershell
# 框架依赖，约 200 KB
dotnet publish -c Release -r win-x64 --self-contained false

# 自包含单文件，约 66 MB
dotnet publish -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true
```

ARM 设备把 `win-x64` 换成 `win-arm64`。

程序本身约 480 KB，没有 NuGet 依赖。

## 数据

| 路径 | 内容 |
|---|---|
| `data\index.json.gz` | 历史索引（gzip） |
| `data\settings.json` | 设置 |
| `data\blobs\` | 剪贴板图片原图 PNG，删掉无法恢复 |
| `data\thumbs\` | 缩略图 |
| `data\backups\` | 索引每日自动备份，保留最近 5 份 |
| `data\drag\` | 拖放图片时导出的临时 PNG，一天后自动清理 |
| `data\log.txt` | 日志，超过 2 MB 轮转 |

文件和文件夹记录的是路径，不复制内容。OatClipboard 不会动你的文件。
