using System.Collections.Generic;

namespace OatClipboard.Core;

/// <summary>
/// 界面文案的中英文对照表。所有用户可见的字符串都从这里取，
/// 切换语言时由各窗口重新应用一遍；代码里动态拼出来的文本用 <see cref="F"/>。
/// </summary>
public static class L10n
{
    public const string Zh = "zh";
    public const string En = "en";

    private static string _language = Zh;

    public static string Language => _language;

    public static bool IsEnglish => _language == En;

    /// <summary>语言变化后触发，窗口据此刷新自己的文案。</summary>
    public static event Action? LanguageChanged;

    public static void SetLanguage(string? language)
    {
        var next = string.Equals(language, En, StringComparison.OrdinalIgnoreCase) ? En : Zh;
        if (next == _language)
        {
            return;
        }

        _language = next;
        LanguageChanged?.Invoke();
    }

    public static string T(string key)
    {
        var table = _language == En ? EnText : ZhText;
        return table.TryGetValue(key, out var value) ? value : key;
    }

    public static string F(string key, params object?[] args) => string.Format(T(key), args);

    /// <summary>
    /// 按数量选单数/复数文案再格式化。中文两个键同值，英文 1 走单数。
    /// 只用于真的会露出 "1 items" 的短语，不给每个带数字的句子都套一层。
    /// </summary>
    public static string NF(int count, string singularKey, string pluralKey, params object?[] args) =>
        string.Format(count == 1 ? T(singularKey) : T(pluralKey), args);

    private static readonly Dictionary<string, string> ZhText = new()
    {
        // 通用与窗口标题
        ["app.title"] = "OatClipboard",
        ["window.settings"] = "设置",
        ["a11y.history"] = "剪贴板历史",
        ["window.text"] = "OatClipboard 文本预览",
        ["window.gallery"] = "OatClipboard 文件预览",
        ["window.image"] = "OatClipboard 图片预览",

        // 主面板顶栏
        ["search.placeholder"] = "搜索历史…",
        ["tip.search"] = "搜索 (Ctrl+F)",
        ["tip.clearSearch"] = "清除搜索",
        ["tip.settings"] = "设置",
        ["tip.clearAll"] = "清空未置顶的历史",
        ["tip.close"] = "关闭 (Esc)",

        // 分类页签
        ["tab.all"] = "全部",
        ["tab.text"] = "文本",
        ["tab.image"] = "图片",
        ["tab.files"] = "文件",
        ["tab.pinned"] = "已置顶",
        ["tab.trash"] = "回收站",

        // 卡片
        ["card.pin"] = "置顶 / 取消置顶",
        ["card.more"] = "更多操作",
        ["card.referenceShort"] = "仅引用",
        ["empty.history"] = "还没有历史记录，复制点什么试试",
        ["empty.trash"] = "回收站是空的",
        ["empty.noMatch"] = "没有匹配的记录",
        ["count.trash"] = "回收站 {0} 项",
        ["count.all"] = "{0} 项",
        ["count.all.one"] = "{0} 项",
        ["count.filtered"] = "{0} / {1} 项",
        ["status.blobCache"] = "图片缓存 {0}",

        // 日期分组与日历
        ["day.today"] = "今天",
        ["day.yesterday"] = "昨天",
        ["day.date"] = "{0}月{1}日",
        ["day.dateYear"] = "{0}年{1}月{2}日",
        ["day.count"] = "{0} 项",
        ["day.count.one"] = "{0} 项",
        ["tip.calendar"] = "按日期跳转",
        ["calendar.month"] = "{0}年{1}月",
        ["calendar.weekdays"] = "一 二 三 四 五 六 日",
        ["calendar.prevMonth"] = "上个月",
        ["calendar.nextMonth"] = "下个月",

        // 清空确认
        ["confirm.clearTitle"] = "清空未置顶的历史？",
        ["confirm.clearBody"] = "置顶的条目会保留。被清空的记录会移入回收站，可以随时恢复。",
        ["confirm.clearOk"] = "清空",
        ["confirm.trashTitle"] = "清空回收站？",
        ["confirm.trashBody"] = "回收站里的记录会被彻底删除，包括本程序缓存的图片，无法恢复。不会影响你电脑上的任何原始文件。",
        ["confirm.trashOk"] = "彻底删除",
        ["confirm.cancel"] = "取消",

        // 状态提示
        ["toast.deleted"] = "已移入回收站 · Ctrl+Z 可撤销",
        ["toast.undone"] = "已从回收站撤销一条",
        ["toast.nothingUndo"] = "回收站里没有可撤销的记录",
        ["toast.saved"] = "已保存",
        ["toast.noFilesToSave"] = "没有可保存的文件（文件夹或已不存在的项不会复制）",
        ["toast.saving"] = "正在保存 {0} 项…",
        ["toast.saving.one"] = "正在保存 {0} 项…",
        ["toast.savedCount"] = "已保存 {0} 项",
        ["toast.failedCount"] = "，{0} 项失败",
        ["toast.skippedCount"] = "，跳过 {0} 项",
        ["toast.saveFailed"] = "另存失败：",
        ["toast.sourceMissing"] = "源文件已不存在",
        ["toast.fileGone"] = "文件已不存在",
        ["toast.openFailed"] = "打开失败：",
        ["toast.restored"] = "已恢复到历史记录",
        ["toast.purged"] = "已彻底删除",
        ["toast.trashEmpty"] = "回收站已经是空的",
        ["toast.purgedCount"] = "已彻底删除 {0} 条",
        ["toast.noUnpinned"] = "没有可清空的未置顶条目",
        ["toast.clearedCount"] = "已移入回收站 {0} 条 · Ctrl+Z 可撤销",

        // 右键菜单
        ["menu.copy"] = "复制",
        ["menu.copyPlain"] = "复制为纯文本",
        ["menu.expand"] = "展开文本…",
        ["menu.previewImage"] = "预览图片",
        ["menu.open"] = "打开",
        ["menu.openFirst"] = "打开第一个",
        ["menu.gallery"] = "展开文件…",
        ["menu.pin"] = "置顶",
        ["menu.unpin"] = "取消置顶",
        ["menu.saveAs"] = "另存为…",
        ["menu.reveal"] = "在资源管理器中显示",
        ["menu.trash"] = "移入回收站",
        ["menu.restore"] = "恢复",
        ["menu.purge"] = "彻底删除",

        // 设置窗口
        ["set.title"] = "设置",
        ["set.nav.general"] = "常规",
        ["set.nav.shortcuts"] = "快捷键",
        ["set.nav.display"] = "显示",
        ["set.nav.storage"] = "存储",
        ["set.language"] = "语言",
        ["set.languageHint"] = "界面语言，立即生效。",
        ["set.langZh"] = "中文",
        ["set.langEn"] = "English",
        ["set.theme"] = "主题",
        ["set.themeHint"] = "跟随系统，或强制使用浅色、深色。",
        ["set.themeSystem"] = "跟随系统",
        ["set.themeLight"] = "浅色",
        ["set.themeDark"] = "深色",
        ["set.hotkey"] = "打开面板的快捷键",
        ["set.hotkeyHint"] = "被其他程序占用时会自动换用下一个组合。",
        ["set.startup"] = "开机启动",
        ["set.startupHint"] = "登录 Windows 后自动在后台运行。",
        ["set.winv"] = "接管 Win + V",
        ["set.winvHint"] = "让系统自带的剪贴板快捷键让位，改为打开 OatClipboard。切换时需要重启一次资源管理器。",
        ["set.batch"] = "缩略图每批加载数量",
        ["set.batchHint"] = "展开文件窗口先加载这么多个，点省略号（或滚到底）继续加载。",
        ["set.autoCollapse"] = "自动折叠旧日期",
        ["set.autoCollapseHint"] = "只展开今天的条目，更早的日期折叠成一行，点一下才加载。关闭后恢复成一条到底的列表。",
        ["set.lowPerf"] = "低性能模式",
        ["set.lowPerfHint"] = "关闭平滑滚动与进出场动画、动画锁 60 帧，滚动时暂停加载缩略图，降低 CPU 与 GPU 占用。",
        ["set.cleanup"] = "历史记录保留",
        ["set.cleanupHint"] = "超过保留天数的未置顶条目会自动移入回收站；回收站里超过保留天数的条目会被彻底删除。置顶条目不受影响。",
        ["set.retention"] = "保留天数",
        ["set.days"] = "天",
        ["set.retentionHint"] = "0 表示不按时间清理",
        ["set.trashRetention"] = "回收站保留天数",
        ["set.trashRetentionTip"] = "0 表示不按时间清理回收站",
        ["set.trashRetentionHint"] = "0 表示不自动彻底删除",
        ["set.clearOnStartup"] = "启动时清空历史",
        ["set.clearOnStartupHint"] = "每次启动把未置顶的条目移入回收站，仍可在回收站恢复。",

        // 文本窗口与预览
        ["text.pin"] = "置顶此窗口",
        ["text.close"] = "关闭 (Esc)",
        ["text.wrapHint"] = "文本较长，已关闭自动换行以保证打开速度；复制、框选不受影响。",
        ["text.loadMore"] = "继续加载（已显示 {0} / {1} 字符）",
        ["gallery.noFiles"] = "这条记录没有源文件",
        ["gallery.missing"] = "（已不存在）",
        ["gallery.moreTip"] = "继续加载下一批（还有 {0} 项）",
        ["gallery.remaining"] = "还有 {0} 项",
        ["gallery.status"] = "已显示 {0} / {1} 项 · 单击粘贴，右键更多",
        ["gallery.selected"] = "已选 {0} 项",
        ["gallery.pasteMany"] = "{0} 个文件",
        ["gallery.pasteMany.one"] = "{0} 个文件",
        ["gallery.saving"] = "正在保存 {0} 项…",
        ["gallery.saved"] = "已保存 {0} 项",
        ["gallery.savedPartial"] = "已保存 {0} 项，{1} 项失败",
        ["image.hint"] = "Ctrl + 滚轮缩放 · 拖动平移 · 双击还原",
        ["image.status"] = "{0} × {1} · {2}%",
        ["image.loadFailed"] = "无法加载这张图片",
        ["image.loading"] = "正在加载…",
        ["gallery.removed"] = "已从记录中移除 {0} 项",
        ["menu.paste"] = "粘贴",
        ["menu.removeFromRecord"] = "从记录中移除",
        ["drag.empty"] = "没有可拖出的内容（源文件已不存在）",

        // 条目展示字段
        ["kind.text"] = "文本",
        ["kind.rich"] = "富文本",
        ["kind.image"] = "图片",
        ["kind.files"] = "文件",
        ["kind.folder"] = "文件夹",
        ["kind.filesAndFolders"] = "文件与文件夹",
        ["title.image"] = "图片",
        ["title.imageDim"] = "图片 {0} × {1}",
        ["title.files"] = "文件",
        ["title.text"] = "文本",
        ["title.imagesMore"] = "{0} 等 {1} 张图片",
        ["title.filesMore"] = "{0} 等 {1} 项",
        ["subtitle.png"] = "PNG 图片",
        ["subtitle.filesMore"] = "{0} 等 {1} 项",
        ["size.oneImage"] = "1 张图片",
        ["size.images"] = "{0} 张图片",
        ["size.folders"] = "{0} 个文件夹",
        ["size.files"] = "{0} 个文件",
        ["size.files.one"] = "{0} 个文件",
        ["size.items"] = "{0} 项",
        ["size.items.one"] = "{0} 项",
        ["size.chars"] = "{0} 字符",
        ["fileState.missingAll"] = "源文件已不存在",
        ["fileState.missingSome"] = "{0} 项已不存在",
        ["tooltip.more"] = "…还有 {0} 项",
        ["tooltip.referenceOnly"] = "这张图超过 16 MB，只记录了原文件位置，没有复制副本；原文件被移动或清理后，这条会失效。",

        // 相对时间
        ["time.justNow"] = "刚刚",
        ["time.minutesAgo"] = "{0} 分钟前",
        ["time.hoursAgo"] = "{0} 小时前",
        ["time.yesterday"] = "昨天 {0}",
        ["time.daysAgo"] = "{0} 天前",

        // 剪贴板写回
        ["clip.textLost"] = "文本内容已丢失",
        ["clip.copiedPlain"] = "已复制纯文本",
        ["clip.copied"] = "已复制",
        ["clip.imageLost"] = "图片缓存已丢失",
        ["clip.copiedImage"] = "已复制图片",
        ["clip.filesLost"] = "源文件已不存在，未写入剪切板",
        ["clip.copiedFiles"] = "已复制 {0} 项",
        ["clip.copiedFiles.one"] = "已复制 {0} 项",
        ["clip.copiedFilesPartial"] = "已复制 {0} 项，{1} 项已不存在",
        ["clip.unsupported"] = "不支持的条目类型",
        ["clip.writeFailed"] = "写入剪切板失败：",

        // 文件对话框
        ["dialog.saveAs"] = "另存为",
        ["dialog.pngFilter"] = "PNG 图片 (*.png)|*.png",
        ["dialog.pickFolder"] = "选择保存到的文件夹",

        // 托盘与启动流程
        ["tray.open"] = "打开面板",
        ["tray.settings"] = "设置…",
        ["tray.clear"] = "清空未置顶的历史…",
        ["tray.exit"] = "退出",
        ["tray.tooltip"] = "OatClipboard · 左键打开面板，右键菜单",
        ["app.errorTitle"] = "OatClipboard 遇到问题",
        ["app.errorBody"] = "面板发生异常，已记录到 data\\log.txt。",
        ["app.startupFailed"] = "无法修改开机启动设置。",
        ["app.winvNotTakenTitle"] = "Win + V 尚未接管",
        ["app.winvNotTakenBody"] = "需要先在托盘菜单开启「接管 Win + V」，它会禁用系统同名快捷键并重启资源管理器。",
        ["app.winvConfirmTitle"] = "接管 Win + V",
        ["app.winvConfirmBody"] = "接管 Win + V 需要做两件事：\n\n1. 写注册表，禁用资源管理器自带的 Win + V（可随时在托盘菜单恢复）；\n2. 重启资源管理器让设置生效。桌面与任务栏会闪一下，已打开的文件夹窗口会关闭。\n\n不会影响任何文件，也不会影响正在运行的其他程序。是否继续？",
        ["app.winvRegFailed"] = "写入注册表失败，无法接管 Win + V。已保持系统原行为。",
        ["app.winvTakenTitle"] = "已接管 Win + V",
        ["app.winvTakenBody"] = "现在按 Win + V 会打开 OatClipboard。",
        ["app.winvStillFailed"] = "仍然无法接管 Win + V，可能被其他程序（安全软件、输入法等）占用。已恢复系统原样。",
        ["app.winvStoppedTitle"] = "Win + V",
        ["app.winvStoppedBody"] = "已停止接管，系统剪贴板恢复。",
        ["app.restoreTitle"] = "停止接管 Win + V",
        ["app.restoreBody"] = "恢复系统 Win + V 需要重启一次资源管理器（桌面会闪一下，文件夹窗口会关闭）。是否现在恢复？\n\n选择“否”也可以：本程序不再拦截，但要等下次重启电脑后系统 Win + V 才会完全恢复。",
        ["app.restoredBody"] = "已恢复系统剪贴板快捷键。",
        ["app.storageTitle"] = "历史无法保存",
        ["app.storageBody"] = "无法写入 {0}，请把程序放到有写权限的目录。",
        ["app.hotkeyBusyTitle"] = "快捷键被占用",
        ["app.hotkeyBusyBody"] = "已自动改用 {0}",
        ["app.hotkeyNoneTitle"] = "快捷键不可用",
        ["app.hotkeyNoneBody"] = "所有候选快捷键都被其他程序占用，可从托盘菜单查看。",
        ["app.exitTitle"] = "退出 OatClipboard",
        ["app.exitBody"] = "退出后 OatClipboard 不再运行，Win + V 将没有响应（系统自带剪贴板快捷键处于让位状态）。\n\n如果只是暂时不用，建议保持后台运行。确定要退出吗？"
    };

    private static readonly Dictionary<string, string> EnText = new()
    {
        // General and window titles
        ["app.title"] = "OatClipboard",
        ["window.settings"] = "Settings",
        ["a11y.history"] = "Clipboard history",
        ["window.text"] = "OatClipboard · Text preview",
        ["window.gallery"] = "OatClipboard · Files",
        ["window.image"] = "OatClipboard · Image preview",

        // Main panel top bar
        ["search.placeholder"] = "Search history…",
        ["tip.search"] = "Search (Ctrl+F)",
        ["tip.clearSearch"] = "Clear search",
        ["tip.settings"] = "Settings",
        ["tip.clearAll"] = "Clear unpinned history",
        ["tip.close"] = "Close (Esc)",

        // Tabs
        ["tab.all"] = "All",
        ["tab.text"] = "Text",
        ["tab.image"] = "Images",
        ["tab.files"] = "Files",
        ["tab.pinned"] = "Pinned",
        ["tab.trash"] = "Trash",

        // Cards
        ["card.pin"] = "Pin / unpin",
        ["card.more"] = "More actions",
        ["card.referenceShort"] = "Reference",
        ["empty.history"] = "No history yet — copy something to get started",
        ["empty.trash"] = "Trash is empty",
        ["empty.noMatch"] = "No matching entries",
        ["count.trash"] = "Trash · {0}",
        ["count.all"] = "{0} items",
        ["count.all.one"] = "1 item",
        ["count.filtered"] = "{0} / {1}",
        ["status.blobCache"] = "Image cache {0}",

        // Day groups and calendar
        ["day.today"] = "Today",
        ["day.yesterday"] = "Yesterday",
        ["day.date"] = "{0}/{1}",
        ["day.dateYear"] = "{0}/{1}/{2}",
        ["day.count"] = "{0} items",
        ["day.count.one"] = "1 item",
        ["tip.calendar"] = "Jump to date",
        ["calendar.month"] = "{0}/{1}",
        ["calendar.weekdays"] = "Mo Tu We Th Fr Sa Su",
        ["calendar.prevMonth"] = "Previous month",
        ["calendar.nextMonth"] = "Next month",

        // Clear confirmation
        ["confirm.clearTitle"] = "Clear unpinned history?",
        ["confirm.clearBody"] = "Pinned entries are kept. Cleared items move to Trash and can be restored anytime.",
        ["confirm.clearOk"] = "Clear",
        ["confirm.trashTitle"] = "Empty Trash?",
        ["confirm.trashBody"] = "Entries in Trash will be permanently deleted, including cached images. No files on your disk are touched.",
        ["confirm.trashOk"] = "Delete permanently",
        ["confirm.cancel"] = "Cancel",

        // Status messages
        ["toast.deleted"] = "Moved to Trash · Ctrl+Z to undo",
        ["toast.undone"] = "Restored one entry",
        ["toast.nothingUndo"] = "Nothing to undo",
        ["toast.saved"] = "Saved",
        ["toast.noFilesToSave"] = "Nothing to save (folders and missing items are skipped)",
        ["toast.saving"] = "Saving {0} items…",
        ["toast.saving.one"] = "Saving 1 item…",
        ["toast.savedCount"] = "Saved {0}",
        ["toast.failedCount"] = ", {0} failed",
        ["toast.skippedCount"] = ", {0} skipped",
        ["toast.saveFailed"] = "Save failed: ",
        ["toast.sourceMissing"] = "Source files are gone",
        ["toast.fileGone"] = "File no longer exists",
        ["toast.openFailed"] = "Open failed: ",
        ["toast.restored"] = "Restored to history",
        ["toast.purged"] = "Permanently deleted",
        ["toast.trashEmpty"] = "Trash is already empty",
        ["toast.purgedCount"] = "Permanently deleted {0}",
        ["toast.noUnpinned"] = "No unpinned entries to clear",
        ["toast.clearedCount"] = "Moved {0} to Trash · Ctrl+Z to undo",

        // Context menu
        ["menu.copy"] = "Copy",
        ["menu.copyPlain"] = "Copy as plain text",
        ["menu.expand"] = "Expand text…",
        ["menu.previewImage"] = "Preview image",
        ["menu.open"] = "Open",
        ["menu.openFirst"] = "Open first",
        ["menu.gallery"] = "Expand files…",
        ["menu.pin"] = "Pin",
        ["menu.unpin"] = "Unpin",
        ["menu.saveAs"] = "Save as…",
        ["menu.reveal"] = "Show in Explorer",
        ["menu.trash"] = "Move to Trash",
        ["menu.restore"] = "Restore",
        ["menu.purge"] = "Delete permanently",

        // Settings window
        ["set.title"] = "Settings",
        ["set.nav.general"] = "General",
        ["set.nav.shortcuts"] = "Shortcuts",
        ["set.nav.display"] = "Display",
        ["set.nav.storage"] = "Storage",
        ["set.language"] = "Language",
        ["set.languageHint"] = "Interface language. Applies immediately.",
        ["set.langZh"] = "中文",
        ["set.langEn"] = "English",
        ["set.theme"] = "Theme",
        ["set.themeHint"] = "Follow the system, or force light or dark.",
        ["set.themeSystem"] = "System",
        ["set.themeLight"] = "Light",
        ["set.themeDark"] = "Dark",
        ["set.hotkey"] = "Open panel shortcut",
        ["set.hotkeyHint"] = "Falls back to the next combination if another app already uses it.",
        ["set.startup"] = "Start with Windows",
        ["set.startupHint"] = "Run in the background after you sign in.",
        ["set.winv"] = "Take over Win + V",
        ["set.winvHint"] = "Free the built-in shortcut so Win + V opens OatClipboard instead. Toggling restarts Explorer once.",
        ["set.batch"] = "Thumbnails per batch",
        ["set.batchHint"] = "The files window loads this many first; click the ellipsis (or scroll to the end) for more.",
        ["set.autoCollapse"] = "Auto-collapse older days",
        ["set.autoCollapseHint"] = "Only today's entries are expanded. Older days collapse into one row and load when clicked. Turn off to get one flat list.",
        ["set.lowPerf"] = "Low performance mode",
        ["set.lowPerfHint"] = "Turns off smooth scrolling, caps animations at 60 fps, and pauses thumbnail loading while scrolling, to lower CPU and GPU use.",
        ["set.cleanup"] = "History retention",
        ["set.cleanupHint"] = "Unpinned entries older than the limit move to Trash; Trash entries older than the limit are deleted for good. Pinned entries are never touched.",
        ["set.retention"] = "Keep for",
        ["set.days"] = "days",
        ["set.retentionHint"] = "0 = never clean by age",
        ["set.trashRetention"] = "Keep in Trash for",
        ["set.trashRetentionTip"] = "0 = never clean Trash by age",
        ["set.trashRetentionHint"] = "0 = never auto-delete",
        ["set.clearOnStartup"] = "Clear history on startup",
        ["set.clearOnStartupHint"] = "On every launch, move unpinned entries to Trash. They stay restorable.",

        // Text window and preview
        ["text.pin"] = "Pin this window",
        ["text.close"] = "Close (Esc)",
        ["text.wrapHint"] = "Long text — word wrap is off to keep it fast. Selecting and copying still work.",
        ["text.loadMore"] = "Load more ({0} / {1} chars shown)",
        ["gallery.noFiles"] = "This entry has no source files",
        ["gallery.missing"] = " (missing)",
        ["gallery.moreTip"] = "Load the next batch ({0} left)",
        ["gallery.remaining"] = "{0} more",
        ["gallery.status"] = "Showing {0} / {1} · click to paste, right-click for more",
        ["gallery.selected"] = "{0} selected",
        ["gallery.pasteMany"] = "{0} files",
        ["gallery.pasteMany.one"] = "1 file",
        ["gallery.saving"] = "Saving {0}…",
        ["gallery.saved"] = "Saved {0}",
        ["gallery.savedPartial"] = "Saved {0}, {1} failed",
        ["image.hint"] = "Ctrl + wheel to zoom · drag to pan · double-click to reset",
        ["image.status"] = "{0} × {1} · {2}%",
        ["image.loadFailed"] = "Couldn't load this image",
        ["image.loading"] = "Loading…",
        ["gallery.removed"] = "Removed {0} from this record",
        ["menu.paste"] = "Paste",
        ["menu.removeFromRecord"] = "Remove from record",
        ["drag.empty"] = "Nothing to drag (the source files are gone)",

        // Entry display fields
        ["kind.text"] = "Text",
        ["kind.rich"] = "Rich text",
        ["kind.image"] = "Image",
        ["kind.files"] = "Files",
        ["kind.folder"] = "Folder",
        ["kind.filesAndFolders"] = "Files & folders",
        ["title.image"] = "Image",
        ["title.imageDim"] = "Image {0} × {1}",
        ["title.files"] = "Files",
        ["title.text"] = "Text",
        ["title.imagesMore"] = "{0} and {1} images",
        ["title.filesMore"] = "{0} and {1} items",
        ["subtitle.png"] = "PNG image",
        ["subtitle.filesMore"] = "{0} and {1} items",
        ["size.oneImage"] = "1 image",
        ["size.images"] = "{0} images",
        ["size.folders"] = "{0} folders",
        ["size.files"] = "{0} files",
        ["size.files.one"] = "1 file",
        ["size.items"] = "{0} items",
        ["size.items.one"] = "1 item",
        ["size.chars"] = "{0} chars",
        ["fileState.missingAll"] = "Source files missing",
        ["fileState.missingSome"] = "{0} missing",
        ["tooltip.more"] = "…and {0} more",
        ["tooltip.referenceOnly"] = "This image is over 16 MB, so only the original file is referenced — no copy is stored. The entry stops working if the file is moved or deleted.",

        // Relative time
        ["time.justNow"] = "just now",
        ["time.minutesAgo"] = "{0} min ago",
        ["time.hoursAgo"] = "{0} h ago",
        ["time.yesterday"] = "yesterday {0}",
        ["time.daysAgo"] = "{0} d ago",

        // Clipboard write-back
        ["clip.textLost"] = "Text content is gone",
        ["clip.copiedPlain"] = "Copied as plain text",
        ["clip.copied"] = "Copied",
        ["clip.imageLost"] = "Image cache is gone",
        ["clip.copiedImage"] = "Image copied",
        ["clip.filesLost"] = "Source files are gone; nothing was copied",
        ["clip.copiedFiles"] = "Copied {0} items",
        ["clip.copiedFiles.one"] = "Copied 1 item",
        ["clip.copiedFilesPartial"] = "Copied {0}, {1} missing",
        ["clip.unsupported"] = "Unsupported entry type",
        ["clip.writeFailed"] = "Failed to write the clipboard: ",

        // File dialogs
        ["dialog.saveAs"] = "Save as",
        ["dialog.pngFilter"] = "PNG image (*.png)|*.png",
        ["dialog.pickFolder"] = "Choose a folder to save into",

        // Tray and startup
        ["tray.open"] = "Open panel",
        ["tray.settings"] = "Settings…",
        ["tray.clear"] = "Clear unpinned history…",
        ["tray.exit"] = "Exit",
        ["tray.tooltip"] = "OatClipboard · Click to open, right-click for menu",
        ["app.errorTitle"] = "OatClipboard hit a problem",
        ["app.errorBody"] = "The panel crashed; details are in data\\log.txt.",
        ["app.startupFailed"] = "Couldn't change the startup setting.",
        ["app.winvNotTakenTitle"] = "Win + V not taken over yet",
        ["app.winvNotTakenBody"] = "Enable “Take over Win + V” from the tray menu first. It disables the system shortcut and restarts Explorer.",
        ["app.winvConfirmTitle"] = "Take over Win + V",
        ["app.winvConfirmBody"] = "Taking over Win + V does two things:\n\n1. Writes a registry flag to disable Explorer's own Win + V (reversible from the tray menu);\n2. Restarts Explorer so the change takes effect. The desktop and taskbar flash once and open folder windows close.\n\nNo files or running programs are affected. Continue?",
        ["app.winvRegFailed"] = "Failed to write the registry; Win + V was left unchanged.",
        ["app.winvTakenTitle"] = "Win + V taken over",
        ["app.winvTakenBody"] = "Pressing Win + V now opens OatClipboard.",
        ["app.winvStillFailed"] = "Still can't take over Win + V. Another program (security software, an IME, etc.) may hold it. The system has been restored.",
        ["app.winvStoppedTitle"] = "Win + V",
        ["app.winvStoppedBody"] = "Stopped taking over; the system clipboard is back.",
        ["app.restoreTitle"] = "Stop taking over Win + V",
        ["app.restoreBody"] = "Restoring the system Win + V needs one Explorer restart (the desktop flashes and folder windows close). Restore now?\n\nChoosing “No” is also fine: OatClipboard simply stops intercepting, and the system shortcut fully returns after the next reboot.",
        ["app.restoredBody"] = "System clipboard shortcut restored.",
        ["app.storageTitle"] = "History can't be saved",
        ["app.storageBody"] = "Can't write to {0}. Put the program in a folder you can write to.",
        ["app.hotkeyBusyTitle"] = "Shortcut in use",
        ["app.hotkeyBusyBody"] = "Switched to {0}",
        ["app.hotkeyNoneTitle"] = "Shortcut unavailable",
        ["app.hotkeyNoneBody"] = "Every candidate shortcut is taken by other apps. Check the tray menu.",
        ["app.exitTitle"] = "Exit OatClipboard",
        ["app.exitBody"] = "After exiting, OatClipboard is no longer running and Win + V will do nothing (the system shortcut is still disabled).\n\nIf you only want a break, keep it running in the background. Exit anyway?"
    };
}
