# OatClipboard

**中文** | [English](README.en.md)

Windows 剪贴板管理器，用来替代系统自带的 Win+V。C# / WPF，.NET 10，零第三方依赖。

<p align="center">
  <img src="design/demo/main-zh.png" width="372" alt="主面板">
</p>

## 为什么做这个

Win+V 有时会毫无理由地丢内容。OatClipboard 把每次复制都写进本地的 gzip 索引和 PNG 缓存，数据不出这台机器。

## 优势

- **索引不会写坏**：先写临时文件再整体替换，中途断电或崩溃最多丢最后几秒的改动，不会留下一个损坏的索引。载入失败时还会备份成 `.bad`，不从空白开始。
- **完全离线**：没有账号、没有网络请求、没有遥测。代码里连一个 HTTP 客户端都没有。
- **零第三方依赖**：27 个源文件、约 8500 行，没有任何 NuGet 包。编译产物就是 exe + dll；自包含发布后连 .NET 都不用装。
- **文件只记路径**：复制两百个文件不会往缓存里塞两百份副本，也不读取、不移动、不删除你的文件。清空回收站只清本程序的记录和缩略图。
- **拷贝文件夹就是迁移**：历史、设置、缓存全在 exe 旁边的 `data\`，换电脑直接整个拷走。
- **接管 Win+V 可回退**：设置里关掉就恢复系统行为，无线程残留、无注册表垃圾。
- **语言和主题即时生效**：切换后不用重启，主面板、设置、托盘一起变（已经展开的预览窗要重新打开）。

## 功能

- 文本、富文本（RTF / HTML）、剪贴板图片、图片文件、文件和文件夹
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

## 环境要求

- Windows 10 或 11（x64 / ARM64）
- .NET 10 Desktop Runtime

程序要放在有写权限的目录。历史存在 exe 旁边，`C:\Program Files` 写不进去。

## 构建

```powershell
dotnet build -c Release
```

产物：`bin\Release\net10.0-windows\OatClipboard.exe`

### 给别的电脑用

上面的构建依赖目标机器装 .NET 10 Desktop Runtime。要做成独立版本：

```powershell
dotnet publish -c Release -r win-x64 --self-contained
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
