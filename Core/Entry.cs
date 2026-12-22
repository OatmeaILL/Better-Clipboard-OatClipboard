using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace OatClipboard.Core;

public enum EntryKind
{
    Text,
    RichText,

    /// <summary>剪贴板里的位图，缓存成 PNG，不带源文件路径。</summary>
    Image,

    /// <summary>从资源管理器复制的图片文件（一张或多张），带源文件路径，归入图片分类。</summary>
    Images,

    /// <summary>从资源管理器复制的非图片文件或文件夹，带源文件路径，归入文件分类。</summary>
    Files
}

/// <summary>系统图标请求：路径加已知的目录标记（null 表示还不确定，转换器按需查磁盘）。</summary>
public sealed record FileIconRequest(string Path, bool? IsDirectory);

/// <summary>
/// 一条剪切板历史。除置顶状态外，删除标记、备注、预览、排序时间与文件列表也会在使用过程中更新；
/// 文件类条目只保存路径引用，绝不复制、移动或删除用户文件本身。
/// </summary>
public sealed class ClipboardEntry : INotifyPropertyChanged
{
    private bool _isPinned;
    private bool _isDeleted;
    private int _missingFiles;
    private int _filesTotal;
    private int _directoryCount;
    private string? _previewPathCache;
    private bool _previewPathResolved;
    private string? _titleCache;
    private bool _titleResolved;
    private string? _note;
    private string? _subtitleCache;
    private bool _subtitleResolved;
    private string? _tooltipCache;
    private bool _tooltipResolved;
    private string? _filesTooltipCache;
    private bool _filesTooltipResolved;
    private string? _searchSnippet;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public EntryKind Kind { get; set; }

    /// <summary>最近一次复制到剪切板的时间（UTC），也是排序依据。</summary>
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value)
            {
                return;
            }

            _isPinned = value;
            OnPropertyChanged();
        }
    }

    /// <summary>是否已移入回收站。回收站条目仍保存在索引里，可随时恢复。</summary>
    public bool IsDeleted
    {
        get => _isDeleted;
        set
        {
            if (_isDeleted == value)
            {
                return;
            }

            _isDeleted = value;
            OnPropertyChanged();
        }
    }

    /// <summary>移入回收站的时间，回收站按它倒序排列。</summary>
    public DateTime? DeletedUtc { get; set; }

    /// <summary>内容指纹，用于去重。</summary>
    public string Hash { get; set; } = string.Empty;

    public string? Text { get; set; }

    public string? Rtf { get; set; }

    public string? Html { get; set; }

    /// <summary>图片缓存文件名（位于 data/blobs 下），仅图片条目有值。</summary>
    public string? Blob { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>图片条目为缓存文件字节数，文本条目为 UTF-8 字节数。</summary>
    public long Bytes { get; set; }

    public List<string>? Files { get; set; }

    /// <summary>用户起的备注 / 别名。非空时作为卡片显示标题并参与搜索，不改动原始内容。</summary>
    public string? Note
    {
        get => _note;
        set
        {
            if (string.Equals(_note, value, StringComparison.Ordinal))
            {
                return;
            }

            _note = value;
            _titleResolved = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Title));
        }
    }

    /// <summary>
    /// 大图只保留原文件引用、没有复制像素副本。
    /// 界面据此显示"仅引用"标识，并在悬停提示里说明失效风险。
    /// </summary>
    public bool IsReferenceOnly { get; set; }

    /// <summary>
    /// 文件类条目的预览缩略图文件名（位于 data/thumbs 下）。
    /// 取第一个能出缩略图的文件生成，为 null 时界面回退显示系统图标。
    /// </summary>
    public string? Preview { get; set; }

    /// <summary>是否带源文件路径。图片文件条目与文件条目共用同一套路径逻辑。</summary>
    [JsonIgnore]
    public bool HasFiles => Files is { Count: > 0 };

    /// <summary>带路径的条目数量，位图条目没有路径所以是 0。</summary>
    [JsonIgnore]
    public int ItemCount => Files?.Count ?? 0;

    /// <summary>卡片元信息行里的"仅引用"短标记，带分隔符；不是这类条目时为空串。</summary>
    [JsonIgnore]
    public string ReferenceLabel => IsReferenceOnly ? " · " + L10n.T("card.referenceShort") : string.Empty;

    /// <summary>一次复制了多项时，卡片角标要显示数量。</summary>
    [JsonIgnore]
    public bool HasMultiple => ItemCount > 1;

    [JsonIgnore]
    public string CountBadge => ItemCount switch
    {
        <= 1 => string.Empty,
        > 99 => "99+",
        _ => ItemCount.ToString()
    };

    /// <summary>
    /// 日志里指代本条目的脱敏标识：只含类型、Id 前 8 位和规模，不含正文与路径。
    /// 日志是明文落盘、本机任何进程都能读，正文内容一律不写进去。
    /// </summary>
    [JsonIgnore]
    public string LogTag
    {
        get
        {
            var id = Id.Length >= 8 ? Id[..8] : Id;
            return HasFiles ? $"{Kind} #{id} x{ItemCount}" : $"{Kind} #{id}";
        }
    }

    /// <summary>
    /// 相对时间由转换器按 CreatedUtc 实时求值，条目本身没变。
    /// 列表不重建时用它让可见卡片把"x 分钟前"重新算一遍。
    /// </summary>
    public void RefreshRelativeTime() => OnPropertyChanged(nameof(CreatedUtc));

    /// <summary>是否属于图片分类（剪贴板位图与图片文件都算）。</summary>
    [JsonIgnore]
    public bool IsImageLike => Kind is EntryKind.Image or EntryKind.Images;

    /// <summary>后台检查后才知道是不是全是文件夹，分类仍然留在文件页签。</summary>
    [JsonIgnore]
    private bool AllDirectories => _filesTotal > 0 && _directoryCount == _filesTotal;

    [JsonIgnore]
    private bool AllFiles => _filesTotal > 0 && _directoryCount == 0;

    [JsonIgnore]
    public string Title
    {
        get
        {
            if (_titleResolved)
            {
                return _titleCache!;
            }

            _titleCache = BuildTitle();
            _titleResolved = true;
            return _titleCache;
        }
    }

    private string BuildTitle()
    {
        if (!string.IsNullOrWhiteSpace(Note))
        {
            return Note;
        }

        switch (Kind)
        {
            case EntryKind.Image:
                return Width > 0 && Height > 0
                    ? L10n.F("title.imageDim", Width, Height)
                    : L10n.T("title.image");
            case EntryKind.Images:
            case EntryKind.Files:
                if (!HasFiles)
                {
                    return Kind == EntryKind.Images ? L10n.T("title.image") : L10n.T("title.files");
                }

                var name = Path.GetFileName(Files![0]);
                if (string.IsNullOrEmpty(name))
                {
                    name = Files[0];
                }

                if (Files.Count == 1)
                {
                    return name;
                }

                return Kind == EntryKind.Images
                    ? L10n.F("title.imagesMore", name, Files.Count)
                    : L10n.F("title.filesMore", name, Files.Count);
            default:
                return FirstLine(Text) ?? L10n.T("title.text");
        }
    }

    [JsonIgnore]
    public string Subtitle
    {
        get
        {
            if (_subtitleResolved)
            {
                return _subtitleCache!;
            }

            _subtitleCache = BuildSubtitle();
            _subtitleResolved = true;
            return _subtitleCache;
        }
    }

    private string BuildSubtitle()
    {
        switch (Kind)
        {
            case EntryKind.Image:
                return L10n.T("subtitle.png");
            case EntryKind.Images:
            case EntryKind.Files:
                if (!HasFiles)
                {
                    return string.Empty;
                }

                var directory = Path.GetDirectoryName(Files![0]) ?? string.Empty;
                return Files.Count > 1 ? L10n.F("subtitle.filesMore", directory, Files.Count) : directory;
            default:
                return Flatten(Text);
        }
    }

    /// <summary>
    /// 搜索命中在正文深处时由界面写入一小段上下文，卡片副标题改显示它，
    /// 让用户看得出这条为什么被搜到。非搜索状态一律为 null。
    /// </summary>
    [JsonIgnore]
    public string? SearchSnippet
    {
        get => _searchSnippet;
        set
        {
            if (string.Equals(_searchSnippet, value, StringComparison.Ordinal))
            {
                return;
            }

            _searchSnippet = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplaySubtitle));
        }
    }

    /// <summary>卡片副标题：搜索时优先显示命中上下文，否则就是普通摘要。</summary>
    [JsonIgnore]
    public string DisplaySubtitle => _searchSnippet ?? Subtitle;

    [JsonIgnore]
    public string KindText => Kind switch
    {
        EntryKind.RichText => L10n.T("kind.rich"),
        EntryKind.Image or EntryKind.Images => L10n.T("kind.image"),
        EntryKind.Files => _filesTotal <= 0
            ? L10n.T("kind.files")
            : AllDirectories
                ? L10n.T("kind.folder")
                : AllFiles
                    ? L10n.T("kind.files")
                    : L10n.T("kind.filesAndFolders"),
        _ => L10n.T("kind.text")
    };

    [JsonIgnore]
    public string SizeText => Kind switch
    {
        EntryKind.Image => FormatBytes(Bytes),
        EntryKind.Images => ItemCount == 1 ? L10n.T("size.oneImage") : L10n.F("size.images", ItemCount),
        EntryKind.Files => AllDirectories
            ? L10n.F("size.folders", ItemCount)
            : AllFiles
                ? L10n.NF(ItemCount, "size.files.one", "size.files", ItemCount)
                : L10n.NF(ItemCount, "size.items.one", "size.items", ItemCount),
        _ => L10n.F("size.chars", Text?.Length ?? 0)
    };

    [JsonIgnore]
    public string? BlobFullPath => Blob is null ? null : Path.Combine(AppPaths.BlobsDir, Blob);

    [JsonIgnore]
    public string? FirstFilePath => Files is { Count: > 0 } ? Files[0] : null;

    /// <summary>卡片左侧要显示的预览图路径；没有可用的预览时为 null。</summary>
    [JsonIgnore]
    public string? PreviewPath
    {
        get
        {
            // 列表滚动时这个属性会被反复读取，缓存结果避免每次都查文件系统。
            if (_previewPathResolved)
            {
                return _previewPathCache;
            }

            // 位图条目用原图缓存名，带路径的条目用单独的 Preview 名，两者都在 thumbs 目录。
            var name = Blob ?? Preview;
            string? result = null;
            if (name is not null)
            {
                var full = Path.Combine(AppPaths.ThumbsDir, name);
                if (File.Exists(full))
                {
                    result = full;
                }
            }

            _previewPathCache = result;
            _previewPathResolved = true;
            return result;
        }
    }

    /// <summary>没有预览图时，带路径的条目回退显示的系统图标请求。</summary>
    [JsonIgnore]
    public object? IconRequest
    {
        get
        {
            if (PreviewPath is not null || !HasFiles)
            {
                return null;
            }

            // 单项条目后台检查完就能确定是不是文件夹，多项混选时不猜，交给转换器按需查磁盘。
            bool? isDirectory = ItemCount == 1 && _filesTotal == 1 ? _directoryCount == 1 : null;
            return new FileIconRequest(Files![0], isDirectory);
        }
    }

    /// <summary>预览生成完成后更新条目并通知界面。</summary>
    public void SetPreview(string? preview)
    {
        // 即使文件名没变也要让路径缓存失效：缩略图可能被外部删掉后重新生成。
        Preview = preview;
        _previewPathCache = null;
        _previewPathResolved = false;
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(PreviewPath));
        OnPropertyChanged(nameof(IconRequest));
    }

    /// <summary>
    /// 从这条记录的文件列表里移除若干项，返回剩余数量。
    /// 只改记录本身，绝不触碰源文件；文件统计退化成未知，由后台检查重新补齐。
    /// </summary>
    public int RemoveFiles(IEnumerable<string> paths)
    {
        if (Files is not { Count: > 0 } files)
        {
            return 0;
        }

        // 生成新列表而不是原地 RemoveAll：后台文件状态扫描可能正持有旧的 Files 引用，
        // 整体替换引用不会让它的枚举抛“集合已修改”。
        var remove = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var remaining = new List<string>(files.Count);
        foreach (var path in files)
        {
            if (!remove.Contains(path))
            {
                remaining.Add(path);
            }
        }

        if (remaining.Count == files.Count)
        {
            return files.Count;
        }

        Files = remaining;

        // 文件集合变了，所有派生展示字段都要重算。
        _filesTotal = remaining.Count;
        _directoryCount = 0;
        _missingFiles = 0;
        _titleResolved = false;
        _subtitleResolved = false;
        _tooltipResolved = false;
        _filesTooltipResolved = false;
        _previewPathCache = null;
        _previewPathResolved = false;

        OnPropertyChanged(nameof(Files));
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(HasMultiple));
        OnPropertyChanged(nameof(CountBadge));
        OnPropertyChanged(nameof(ReferenceLabel));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(DisplaySubtitle));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(FileStateText));
        OnPropertyChanged(nameof(TooltipText));
        OnPropertyChanged(nameof(HasTooltip));
        OnPropertyChanged(nameof(PreviewPath));
        OnPropertyChanged(nameof(IconRequest));

        return remaining.Count;
    }

    /// <summary>
    /// 后台线程调用：逐个检查源路径，返回（缺失数，总数，文件夹数）。
    /// 只读文件系统，不修改任何状态。
    /// </summary>
    public (int Missing, int Total, int Directories) InspectFiles()
    {
        // 先抓一份当前引用：界面线程移除文件时会整体替换 Files，后台用旧引用扫描不会抛异常。
        var files = Files;
        if (files is not { Count: > 0 })
        {
            return (0, 0, 0);
        }

        var missing = 0;
        var directories = 0;
        foreach (var path in files)
        {
            if (Directory.Exists(path))
            {
                directories++;
            }
            else if (!File.Exists(path))
            {
                missing++;
            }
        }

        return (missing, files.Count, directories);
    }

    /// <summary>界面线程调用：应用后台检查的结果，只有变化时才通知界面。</summary>
    public void ApplyFileState(int missing, int total, int directories)
    {
        if (!HasFiles)
        {
            return;
        }

        if (total != ItemCount)
        {
            // 后台扫描期间用户从记录里移除了文件，旧扫描结果的 total 已过期，丢弃。
            return;
        }

        if (_missingFiles == missing && _filesTotal == total && _directoryCount == directories)
        {
            return;
        }

        _missingFiles = missing;
        _filesTotal = total;
        _directoryCount = directories;
        OnPropertyChanged(nameof(FileStateText));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(IconRequest));
    }

    /// <summary>
    /// 语言切换后清掉缓存的展示文本，并通知界面重新读取。
    /// notify=false 时不发属性通知，供批量失效后只对真正显示的条目发一次通知。
    /// </summary>
    public void InvalidateLocalizedText(bool notify = true)
    {
        _titleResolved = false;
        _subtitleResolved = false;
        _tooltipResolved = false;
        _filesTooltipResolved = false;
        if (!notify)
        {
            return;
        }

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(FileStateText));
        OnPropertyChanged(nameof(TooltipText));
        OnPropertyChanged(nameof(HasTooltip));
        OnPropertyChanged(nameof(DisplaySubtitle));
        OnPropertyChanged(nameof(ReferenceLabel));
    }

    [JsonIgnore]
    public string FileStateText
    {
        get
        {
            if (!HasFiles || _filesTotal <= 0 || _missingFiles <= 0)
            {
                return string.Empty;
            }

            return _missingFiles >= _filesTotal
                ? L10n.T("fileState.missingAll")
                : L10n.F("fileState.missingSome", _missingFiles);
        }
    }

    /// <summary>悬停提示最多列出 20 项，避免复制上万文件时把提示框撑爆。</summary>
    private const int TooltipFileLimit = 20;
    private const int TooltipPathLength = 200;

    [JsonIgnore]
    public string? FilesTooltip
    {
        get
        {
            if (_filesTooltipResolved)
            {
                return _filesTooltipCache;
            }

            _filesTooltipCache = BuildFilesTooltip();
            _filesTooltipResolved = true;
            return _filesTooltipCache;
        }
    }

    private string? BuildFilesTooltip()
    {
        if (Files is not { Count: > 0 })
        {
            return null;
        }

        var shown = Math.Min(Files.Count, TooltipFileLimit);
        var builder = new System.Text.StringBuilder();
        for (var index = 0; index < shown; index++)
        {
            var line = Files[index];
            if (line.Length > TooltipPathLength)
            {
                line = line[..TooltipPathLength] + "…";
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(line);
        }

        if (Files.Count > shown)
        {
            builder.Append('\n');
            builder.Append(L10n.F("tooltip.more", Files.Count - shown));
        }

        // 大图没有复制副本：说清楚为什么、以及什么时候会失效。
        if (IsReferenceOnly)
        {
            builder.Append('\n');
            builder.Append(L10n.T("tooltip.referenceOnly"));
        }

        return builder.ToString();
    }

    /// <summary>鼠标悬停时的文本预览：最多 10 行，单行最多 120 字符。</summary>
    [JsonIgnore]
    public string? TextTooltip
    {
        get
        {
            if (_tooltipResolved)
            {
                return _tooltipCache;
            }

            _tooltipCache = Kind is EntryKind.Text or EntryKind.RichText && !string.IsNullOrEmpty(Text)
                ? TruncateLines(Text, 10, 120)
                : null;
            _tooltipResolved = true;
            return _tooltipCache;
        }
    }

    /// <summary>卡片统一的悬停提示：带路径的条目列路径，文本条目给内容预览。</summary>
    [JsonIgnore]
    public string? TooltipText => HasFiles
        ? FilesTooltip
        : Kind is EntryKind.Text or EntryKind.RichText
            ? TextTooltip
            : null;

    /// <summary>
    /// 有提示内容才启用 ToolTip，避免在图片等条目上弹出空白提示框。
    /// 这里只按类型和内容有无判断，不去求值 <see cref="TooltipText"/>：
    /// 那会把整段提示（最多 20 条路径 / 10 行文本）提前生成并缓存，卡片一实化就占内存。
    /// </summary>
    [JsonIgnore]
    public bool HasTooltip => Kind switch
    {
        EntryKind.Image => false,
        _ => HasFiles || (Kind is EntryKind.Text or EntryKind.RichText && !string.IsNullOrWhiteSpace(Text))
    };

    /// <summary>
    /// 文本摘要最多只看前 2 万字符。剪贴板里可能是几百 KB 的长文，
    /// 每张卡片都整篇拆分会让列表切换明显变慢。
    /// </summary>
    private const int TextScanLimit = 20000;

    /// <summary>截取前若干行用于提示，避免超长内容把 ToolTip 撑爆。</summary>
    private static string TruncateLines(string text, int maxLines, int maxLineLength)
    {
        var truncated = text.Length > TextScanLimit;
        var sample = truncated ? text[..TextScanLimit] : text;
        var lines = SplitLines(sample);
        var builder = new System.Text.StringBuilder();

        for (var index = 0; index < lines.Length && index < maxLines; index++)
        {
            var line = lines[index];
            if (line.Length > maxLineLength)
            {
                line = line[..maxLineLength] + "…";
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(line);
        }

        if (truncated || lines.Length > maxLines)
        {
            builder.Append("\n…");
        }

        return builder.ToString();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }

    /// <summary>取第一行非空内容，逐字符扫描并在 2 万字符处停止，不做整篇拆分。</summary>
    private static string? FirstLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var limit = Math.Min(text.Length, TextScanLimit);
        var index = 0;
        while (index < limit)
        {
            var end = index;
            while (end < limit && text[end] != '\n' && text[end] != '\r')
            {
                end++;
            }

            if (end > index)
            {
                var line = text[index..end].Trim();
                if (line.Length > 0)
                {
                    return line.Length > 100 ? line[..100] + "…" : line;
                }
            }

            if (end < text.Length && text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n')
            {
                end++;
            }

            index = end + 1;
        }

        return null;
    }

    private static string Flatten(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sample = text.Length > TextScanLimit ? text[..TextScanLimit] : text;
        var rest = SplitLines(sample)
            .Skip(1)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.Trim());

        var joined = string.Join(" · ", rest);
        return joined.Length > 160 ? joined[..160] + "…" : joined;
    }

    private static string[] SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
