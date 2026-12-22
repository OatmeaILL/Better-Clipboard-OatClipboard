using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace OatClipboard.Core;

/// <summary>
/// 历史条目的唯一数据源。设计上的几条硬性约定：
/// - 默认不按时间清理，只有超出容量上限时才淘汰最旧的未置顶条目，置顶条目永不淘汰；
/// - 用户可开启"保留天数"和"回收站保留天数"，超期条目移入/彻底移出回收站；
/// - 删除只是移入回收站（打标记），缓存保留，可逐条恢复，连续 Ctrl+Z 会一条条撤回；
/// - 只有"彻底删除"或清空回收站才真正删除本程序生成的缓存文件；
/// - 索引用 gzip 压缩，写临时文件再替换，避免中途崩溃损坏历史；
/// - 序列化与写盘放在后台线程，不卡界面。
/// </summary>
public sealed class HistoryStore
{
    private static readonly Regex IdPattern = new(@"^[0-9a-f]{32}$", RegexOptions.Compiled);

    /// <summary>回收站最多保留的条数，超出后彻底删除最旧的。</summary>
    private const int TrashLimit = 200;

    /// <summary>导入包解压后的索引 JSON 上限，防止高压缩比 zip 解出上百 MB 导致内存耗尽。</summary>
    private const long MaxImportIndexBytes = 256L * 1024 * 1024;

    /// <summary>一次导入累计写出的缓存字节上限，防止压缩包炸弹把磁盘写满。</summary>
    private const long MaxImportExtractBytes = 1024L * 1024 * 1024;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>常规合并写盘延迟与失败后的重试间隔（失败退避，避免磁盘异常时高频重试）。</summary>
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan SaveRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>超过这个长度的 RTF 不再保留副本（约 512K 字符）。</summary>
    private const int LargeRtfThreshold = 512 * 1024;

    private readonly ObservableCollection<ClipboardEntry> _entries = new();

    /// <summary>哈希索引，键是“类型族:哈希”。类型族隔离文本 / 图片 / 文件，避免不同类别同哈希误合并。</summary>
    private readonly Dictionary<string, ClipboardEntry> _byHash = new(StringComparer.Ordinal);

    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _retentionTimer;
    private readonly object _writeLock = new();

    private bool _dirty;

    /// <summary>上一次自动备份索引的时间（UTC），只在写盘锁内访问。</summary>
    private DateTime _lastBackupUtc = DateTime.MinValue;

    /// <summary>
    /// 只有真正 Load 过历史才允许写盘。没有这条保护，任何只构造了 HistoryStore
    /// 却没有载入数据的进程（例如测试工具）都会把空的/临时的快照覆盖到正式索引上。
    /// </summary>
    private bool _loaded;

    private int _generation;
    private int _writtenGeneration;

    /// <summary>上一次写盘是否还没结束。用来避免连续复制时并发序列化多份全量索引。</summary>
    private volatile bool _writing;

    public HistoryStore(AppSettings settings)
    {
        Settings = settings;
        Entries = new ReadOnlyObservableCollection<ClipboardEntry>(_entries);
        _entries.CollectionChanged += (_, args) => EntriesChanged?.Invoke(this, args);

        _saveTimer = new DispatcherTimer { Interval = SaveDelay };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveInBackground();
        };

        // 程序可能连续运行几天，保留天数不能只在启动时检查。
        _retentionTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _retentionTimer.Tick += (_, _) =>
        {
            ExpireOldEntries(Settings.RetentionDays);
            ExpireTrash(Settings.TrashRetentionDays);
        };
        _retentionTimer.Start();
    }

    public ReadOnlyObservableCollection<ClipboardEntry> Entries { get; }

    public AppSettings Settings { get; }

    /// <summary>未删除的条目数。</summary>
    public int ActiveCount => _entries.Count(entry => !entry.IsDeleted);

    /// <summary>回收站条目数。</summary>
    public int DeletedCount => _entries.Count(entry => entry.IsDeleted);

    /// <summary>条目集合变化通知，供界面刷新统计信息。</summary>
    public event NotifyCollectionChangedEventHandler? EntriesChanged;

    /// <summary>
    /// 条目自身状态变化（删除、恢复、重新排序）时触发。
    /// 这些操作不改变集合本身，视图需要主动重新过滤。
    /// </summary>
    public event Action? EntryStateChanged;

    /// <summary>从条目里移除部分文件后请求重建缩略图（由 CaptureService 订阅）。</summary>
    public event Action<ClipboardEntry>? PreviewRefreshRequested;

    public void Load()
    {
        _loaded = true;

        var useCompressed = false;
        var migratePlainIndex = false;

        try
        {
            AppPaths.EnsureDirectories();

            // 上次写入中断留下的临时索引直接丢弃，正式索引不受影响。
            foreach (var temp in new[] { AppPaths.IndexPath + ".tmp", AppPaths.CompressedIndexPath + ".tmp" })
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }

            useCompressed = File.Exists(AppPaths.CompressedIndexPath);
            migratePlainIndex = !useCompressed && File.Exists(AppPaths.IndexPath);
        }
        catch (Exception ex)
        {
            Log.Error("准备数据目录失败", ex);
            return;
        }

        if (!useCompressed && !migratePlainIndex)
        {
            Log.Info("未找到历史索引，从空历史开始");
            return;
        }

        List<ClipboardEntry>? list;
        try
        {
            // 直接从压缩流反序列化，不再先把整份索引读成字符串（大历史时省掉一份几十 MB 的临时内存）。
            if (useCompressed)
            {
                using var file = File.OpenRead(AppPaths.CompressedIndexPath);
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                list = JsonSerializer.Deserialize<List<ClipboardEntry>>(gzip, JsonOptions.Value);
            }
            else
            {
                using var stream = File.OpenRead(AppPaths.IndexPath);
                list = JsonSerializer.Deserialize<List<ClipboardEntry>>(stream, JsonOptions.Value);
            }
        }
        catch (Exception ex)
        {
            // 索引读不出来时先留一份备份，否则下一次保存会把原文件覆盖掉。
            Log.Error("历史索引损坏", ex);
            BackupCorruptIndex();
            return;
        }

        if (list is null)
        {
            return;
        }

        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var skipped = 0;
            _byHash.Clear();
            foreach (var entry in list)
            {
                if (!IsValid(entry) || !seen.Add(entry.Id))
                {
                    skipped++;
                    continue;
                }

                AddEntry(entry);
            }

            if (skipped > 0)
            {
                Log.Warn($"载入时跳过 {skipped} 条无效历史（缓存文件缺失或数据不完整），本次不清理无主缓存");
            }

            ReclassifyImageFiles();
            StripRedundantRtf();
            SortAll();
            Log.Info($"已加载 {_entries.Count} 条历史");

            // 有被跳过的条目时不清理无主缓存：那些条目引用的原图/缩略图可能只是因为
            // 移动盘未就绪等原因暂时探测不到，不能被当成无人引用直接删掉。
            // 下次载入未跳过任何条目时再正常清理。
            if (skipped == 0)
            {
                CleanupOrphans();
            }

            // 旧版明文索引迁移成压缩格式：下一次保存会自动写成 index.json.gz。
            if (migratePlainIndex)
            {
                Log.Info("检测到明文索引，正在迁移为 gzip 压缩格式");
                MarkDirty();
            }
        }
        catch (Exception ex)
        {
            Log.Error("加载历史条目失败", ex);
        }
    }

    /// <summary>
    /// 旧版本把图片文件也记成文件类，载入时按扩展名重新归类到图片类。
    /// 只改分类标记，不动路径，也不碰任何源文件。
    /// </summary>
    private void ReclassifyImageFiles()
    {
        var changed = 0;
        foreach (var entry in _entries)
        {
            if (entry.Kind == EntryKind.Files &&
                entry.HasFiles &&
                entry.Files!.All(FilePreview.CanPreview))
            {
                entry.Kind = EntryKind.Images;
                changed++;
            }
        }

        if (changed > 0)
        {
            Log.Info($"已把 {changed} 条图片文件记录重新归类到图片");
            MarkDirty();
        }
    }

    /// <summary>是否存在索引损坏时留下的 .bad 备份（两种索引文件都检查）。</summary>
    private static bool HasCorruptIndexBackup() =>
        File.Exists(AppPaths.CompressedIndexPath + ".bad") || File.Exists(AppPaths.IndexPath + ".bad");

    private static void BackupCorruptIndex()
    {
        try
        {
            var active = File.Exists(AppPaths.CompressedIndexPath)
                ? AppPaths.CompressedIndexPath
                : AppPaths.IndexPath;

            if (!File.Exists(active))
            {
                return;
            }

            File.Move(active, active + ".bad", true);
            Log.Info($"损坏的索引已备份为 {Path.GetFileName(active)}.bad");
        }
        catch (Exception ex)
        {
            Log.Error("备份损坏索引失败", ex);
        }
    }

    /// <summary>哈希按条目类型族隔离：文本/富文本、图片、文件各查各的，避免跨类同哈希误命中。</summary>
    private static int HashFamily(EntryKind kind) => kind switch
    {
        EntryKind.Text or EntryKind.RichText => 0,
        EntryKind.Image => 1,
        _ => 2
    };

    private static string HashKey(EntryKind kind, string hash) => $"{(char)('0' + HashFamily(kind))}:{hash}";

    private void IndexEntry(ClipboardEntry entry)
    {
        var key = HashKey(entry.Kind, entry.Hash);
        if (!_byHash.ContainsKey(key))
        {
            _byHash[key] = entry;
        }
    }

    private void AddEntry(ClipboardEntry entry)
    {
        _entries.Add(entry);
        IndexEntry(entry);
    }

    private void InsertEntry(int index, ClipboardEntry entry)
    {
        _entries.Insert(index, entry);
        IndexEntry(entry);
    }

    private bool RemoveEntry(ClipboardEntry entry)
    {
        if (!_entries.Remove(entry))
        {
            return false;
        }

        var key = HashKey(entry.Kind, entry.Hash);
        if (_byHash.TryGetValue(key, out var indexed) && ReferenceEquals(indexed, entry))
        {
            _byHash.Remove(key);
        }

        return true;
    }

    public ClipboardEntry? FindByHash(string hash, EntryKind kind) =>
        string.IsNullOrEmpty(hash)
            ? null
            : _byHash.TryGetValue(HashKey(kind, hash), out var entry)
                ? entry
                : null;

    public ClipboardEntry AddOrBump(ClipboardEntry entry)
    {
        var existing = FindByHash(entry.Hash, entry.Kind);
        if (existing is not null)
        {
            // 用条目自带的捕获时间：图片在后台编码完成后才入库，不能被完成时间影响排序。
            Bump(existing, entry.CreatedUtc);
            return existing;
        }

        InsertEntry(FindInsertIndex(entry), entry);
        MarkDirty();
        Evict();
        return entry;
    }

    /// <summary>条目内容被异步补充（例如生成文件预览）后，触发一次落盘。</summary>
    public void RequestSave() => MarkDirty();

    /// <summary>
    /// 把已有条目重新排到最前面，不产生重复记录。
    /// 重新捕获同一内容意味着用户再次复制，放在回收站里的条目要一并复活。
    /// </summary>
    public void Bump(ClipboardEntry entry) => Bump(entry, DateTime.UtcNow);

    /// <summary>
    /// 按给定时间重新排到最前。图片异步入库时要传捕获时刻，
    /// 否则旧的截图会按编码完成的先后排到新复制的内容前面。
    /// </summary>
    public void Bump(ClipboardEntry entry, DateTime createdUtc)
    {
        if (entry.IsDeleted)
        {
            entry.IsDeleted = false;
            entry.DeletedUtc = null;
        }

        if (!RemoveEntry(entry))
        {
            return;
        }

        entry.CreatedUtc = createdUtc;
        InsertEntry(FindInsertIndex(entry), entry);
        MarkDirty();
        EntryStateChanged?.Invoke();
    }

    public void TogglePin(ClipboardEntry entry)
    {
        entry.IsPinned = !entry.IsPinned;
        RemoveEntry(entry);
        InsertEntry(FindInsertIndex(entry), entry);
        MarkDirty();
        Log.Info(entry.IsPinned ? $"已置顶：{entry.LogTag}" : $"已取消置顶：{entry.LogTag}");
    }

    /// <summary>批量设置置顶状态，返回实际变更的条数。</summary>
    public int SetPinned(IReadOnlyCollection<ClipboardEntry> entries, bool pinned)
    {
        var changed = 0;
        var seen = new HashSet<ClipboardEntry>();
        foreach (var entry in entries)
        {
            if (!seen.Add(entry) || entry.IsPinned == pinned)
            {
                continue;
            }

            entry.IsPinned = pinned;
            RemoveEntry(entry);
            InsertEntry(FindInsertIndex(entry), entry);
            changed++;
        }

        if (changed > 0)
        {
            MarkDirty();
            Log.Info(pinned ? $"已批量置顶 {changed} 条" : $"已批量取消置顶 {changed} 条");
        }

        return changed;
    }

    /// <summary>批量移入回收站，只触发一次状态事件与一次淘汰检查。</summary>
    public int RemoveMany(IReadOnlyCollection<ClipboardEntry> entries)
    {
        if (!_loaded)
        {
            return 0;
        }

        var victims = new List<ClipboardEntry>();
        var seen = new HashSet<ClipboardEntry>();
        foreach (var entry in entries)
        {
            if (entry.IsDeleted || !seen.Add(entry))
            {
                continue;
            }

            victims.Add(entry);
        }

        if (victims.Count == 0)
        {
            return 0;
        }

        var now = DateTime.UtcNow;
        foreach (var victim in victims)
        {
            victim.DeletedUtc = now;
            victim.IsDeleted = true;
        }

        MarkDirty();
        Log.Info($"已批量移入回收站 {victims.Count} 条");
        EntryStateChanged?.Invoke();
        Evict();
        return victims.Count;
    }

    /// <summary>彻底删除回收站中的多条记录（含缓存）。只处理已删除条目。</summary>
    public int PurgeMany(IReadOnlyCollection<ClipboardEntry> entries)
    {
        var removed = 0;
        var seen = new HashSet<ClipboardEntry>();
        foreach (var entry in entries)
        {
            if (!entry.IsDeleted || !seen.Add(entry))
            {
                continue;
            }

            if (!RemoveEntry(entry))
            {
                continue;
            }

            DeleteEntryBlobs(entry);
            removed++;
        }

        if (removed > 0)
        {
            MarkDirty();
            Log.Info($"已批量彻底删除 {removed} 条");
        }

        return removed;
    }

    /// <summary>设置或清除条目备注；备注作为显示标题参与搜索。</summary>
    public bool SetNote(ClipboardEntry entry, string? note)
    {
        if (!_loaded)
        {
            return false;
        }

        var normalized = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (string.Equals(entry.Note, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        entry.Note = normalized;
        MarkDirty();
        EntryStateChanged?.Invoke();
        Log.Info(normalized is null ? $"已清除备注：{entry.LogTag}" : $"已设置备注：{entry.LogTag}");
        return true;
    }

    /// <summary>删除一条记录：移入回收站，缓存保留，可以恢复。</summary>
    public void Remove(ClipboardEntry entry)
    {
        if (entry.IsDeleted)
        {
            return;
        }

        MarkDeleted(entry);
        Log.Info($"已移入回收站：{entry.LogTag}");
        Evict();
    }

    /// <summary>
    /// 从一条记录里移除选中的文件，返回剩余数量。
    /// 只改记录，不碰源文件；全部移除后整条记录移入回收站。
    /// </summary>
    public int RemoveFiles(ClipboardEntry entry, IReadOnlyCollection<string> paths)
    {
        if (!_loaded || !entry.HasFiles || paths.Count == 0)
        {
            return entry.ItemCount;
        }

        var oldHash = entry.Hash;
        var left = entry.RemoveFiles(paths);

        // 内容变了，去重指纹必须跟着变：否则下次复制原来的文件集合会命中这条被裁剪的记录，
        // 新复制的文件不会出现，裁剪后的记录反而被"复活"（文件全移除时还会复活成空记录）。
        RefreshFileHash(entry, oldHash, left);

        if (left == 0)
        {
            // 文件已全部移除，预览缩略图也不再对应任何内容：清掉引用与本程序缓存。
            if (entry.Preview is { } oldPreview)
            {
                SafeFile.DeleteOwned(AppPaths.ThumbsDir, oldPreview);
            }

            entry.SetPreview(null);
            MarkDeleted(entry);
            Log.Info($"记录中的文件已全部移除，整条移入回收站：{entry.LogTag}");
        }
        else
        {
            // 缩略图可能来自被移除的那个文件，清掉失效预览，避免卡片继续显示已移除的内容；
            // 再请 CaptureService 从剩余的第一张图片重新生成，不然卡片会一直退回系统图标。
            entry.SetPreview(null);
            PreviewRefreshRequested?.Invoke(entry);
            MarkDirty();
            EntryStateChanged?.Invoke();
            Log.Info($"已从记录中移除 {paths.Count} 项，剩余 {left} 项");
        }

        return left;
    }

    /// <summary>
    /// 文件列表变化后重算去重指纹并同步哈希索引。
    /// 已无文件时把哈希清空：空指纹不参与查找，避免同样的路径再次复制时复活一条空记录。
    /// </summary>
    private void RefreshFileHash(ClipboardEntry entry, string oldHash, int remaining)
    {
        var newHash = remaining > 0 && entry.HasFiles
            ? ClipboardCapture.HashFiles(entry.Files!)
            : string.Empty;

        if (string.Equals(oldHash, newHash, StringComparison.Ordinal))
        {
            return;
        }

        var oldKey = HashKey(entry.Kind, oldHash);
        if (_byHash.TryGetValue(oldKey, out var indexed) && ReferenceEquals(indexed, entry))
        {
            _byHash.Remove(oldKey);
        }

        entry.Hash = newHash;
        if (!string.IsNullOrEmpty(newHash))
        {
            IndexEntry(entry);
        }
    }

    /// <summary>从回收站恢复一条记录。</summary>
    public void Restore(ClipboardEntry entry)
    {
        if (!entry.IsDeleted)
        {
            return;
        }

        entry.IsDeleted = false;
        entry.DeletedUtc = null;
        entry.CreatedUtc = DateTime.UtcNow;
        RemoveEntry(entry);
        InsertEntry(FindInsertIndex(entry), entry);
        MarkDirty();
        Log.Info($"已恢复：{entry.LogTag}");
        EntryStateChanged?.Invoke();
    }

    /// <summary>批量恢复回收站条目，返回恢复的条数。</summary>
    public int RestoreMany(IReadOnlyCollection<ClipboardEntry> entries)
    {
        var restored = 0;
        var seen = new HashSet<ClipboardEntry>();
        foreach (var entry in entries)
        {
            if (!entry.IsDeleted || !seen.Add(entry))
            {
                continue;
            }

            Restore(entry);
            restored++;
        }

        return restored;
    }

    /// <summary>彻底删除一条记录（连缓存一起删）。只在回收站里对已删除条目调用。</summary>
    public void Purge(ClipboardEntry entry)
    {
        if (!RemoveEntry(entry))
        {
            return;
        }

        DeleteEntryBlobs(entry);
        MarkDirty();
        Log.Info($"已彻底删除：{entry.LogTag}");
    }

    /// <summary>清空回收站，返回彻底删除的条数。</summary>
    public int PurgeAllDeleted()
    {
        var victims = _entries.Where(entry => entry.IsDeleted).ToList();
        foreach (var victim in victims)
        {
            RemoveEntry(victim);
            DeleteEntryBlobs(victim);
        }

        if (victims.Count > 0)
        {
            MarkDirty();
        }

        Log.Info($"已清空回收站，共 {victims.Count} 条");
        return victims.Count;
    }

    /// <summary>连续撤销：每次恢复回收站里最近删除的一条。</summary>
    public bool UndoLastDelete()
    {
        var entry = _entries
            .Where(item => item.IsDeleted)
            .OrderByDescending(item => item.DeletedUtc)
            .FirstOrDefault();

        if (entry is null)
        {
            return false;
        }

        Restore(entry);
        return true;
    }

    /// <summary>清空所有未置顶条目（移入回收站），返回条数。置顶条目保留。</summary>
    public int ClearUnpinned()
    {
        var victims = _entries
            .Where(entry => !entry.IsDeleted && !entry.IsPinned)
            .ToList();

        foreach (var victim in victims)
        {
            MarkDeleted(victim);
        }

        if (victims.Count > 0)
        {
            Evict();
        }

        Log.Info($"已清空 {victims.Count} 条未置顶历史（移入回收站）");
        return victims.Count;
    }

    private void MarkDeleted(ClipboardEntry entry)
    {
        entry.DeletedUtc = DateTime.UtcNow;
        entry.IsDeleted = true;
        MarkDirty();
        EntryStateChanged?.Invoke();
    }

    private static void DeleteEntryBlobs(ClipboardEntry entry)
    {
        if (entry.Blob is { } blob)
        {
            SafeFile.DeleteOwned(AppPaths.BlobsDir, blob);
            SafeFile.DeleteOwned(AppPaths.ThumbsDir, blob);
        }

        if (entry.Preview is { } preview)
        {
            SafeFile.DeleteOwned(AppPaths.ThumbsDir, preview);
        }
    }

    /// <summary>退出前同步落盘，保证最后一次改动不丢。</summary>
    public void FlushSync()
    {
        _saveTimer.Stop();
        if (!_dirty || !_loaded)
        {
            return;
        }

        _dirty = false;
        if (!WriteIndex(_entries.ToArray(), ++_generation))
        {
            _dirty = true;
        }
    }

    /// <summary>
    /// 只丢弃体积过大的 RTF 副本（HTML 保留，基本格式不丢）。
    /// 小体积 RTF 保留：Word 粘贴时内嵌图片等细节比 HTML 更可靠。
    /// </summary>
    private void StripRedundantRtf()
    {
        var changed = 0;
        foreach (var entry in _entries)
        {
            if (entry.Rtf is { Length: > LargeRtfThreshold } && !string.IsNullOrEmpty(entry.Html))
            {
                entry.Rtf = null;
                changed++;
            }
        }

        if (changed > 0)
        {
            Log.Info($"已释放 {changed} 条超大 RTF 副本（保留 HTML）");
            MarkDirty();
        }
    }

    /// <summary>
    /// 把超过保留天数的未置顶条目移入回收站，返回条数。
    /// days 为 0 表示不按时间清理；置顶条目永不自动清理。
    /// 开启"每次只清最早一天"时，只处理超期条目里最早那一个自然日。
    /// </summary>
    public int ExpireOldEntries(int days)
    {
        if (days <= 0)
        {
            return 0;
        }

        var cutoff = DateTime.UtcNow.AddDays(-days);
        var victims = _entries
            .Where(entry => !entry.IsDeleted && !entry.IsPinned && entry.CreatedUtc < cutoff)
            .ToList();

        if (victims.Count == 0)
        {
            return 0;
        }

        if (Settings.RetentionOldestDayOnly)
        {
            var oldest = victims.Min(entry => entry.CreatedUtc.ToLocalTime().Date);
            victims = victims
                .Where(entry => entry.CreatedUtc.ToLocalTime().Date == oldest)
                .ToList();
        }

        foreach (var victim in victims)
        {
            MarkDeleted(victim);
        }

        Evict();
        Log.Info($"超过保留天数 {days} 天，已移入回收站 {victims.Count} 条");
        return victims.Count;
    }

    /// <summary>
    /// 彻底删除回收站里超过指定天数的条目，返回条数。
    /// days 为 0 表示不按时间清理回收站；仍然受回收站 200 条的容量上限约束。
    /// 开启"每次只清最早一天"时，只处理超期记录里最早那一个自然日。
    /// </summary>
    public int ExpireTrash(int days)
    {
        if (days <= 0)
        {
            return 0;
        }

        var cutoff = DateTime.UtcNow.AddDays(-days);
        var victims = _entries
            .Where(entry => entry.IsDeleted && entry.DeletedUtc is { } deleted && deleted < cutoff)
            .ToList();

        if (victims.Count == 0)
        {
            return 0;
        }

        if (Settings.RetentionOldestDayOnly)
        {
            var oldest = victims.Min(entry => entry.DeletedUtc!.Value.ToLocalTime().Date);
            victims = victims
                .Where(entry => entry.DeletedUtc!.Value.ToLocalTime().Date == oldest)
                .ToList();
        }

        foreach (var victim in victims)
        {
            RemoveEntry(victim);
            DeleteEntryBlobs(victim);
        }

        MarkDirty();
        Log.Info($"回收站中超过 {days} 天的 {victims.Count} 条已彻底删除");
        return victims.Count;
    }

    /// <summary>按当前设置立即执行一次容量/缓存上限检查（设置里改缓存上限后调用）。</summary>
    public void EnforceLimits()
    {
        if (!_loaded)
        {
            return;
        }

        Evict();
    }

    private static bool IsValid(ClipboardEntry? entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.Id) || !IdPattern.IsMatch(entry.Id))
        {
            return false;
        }

        switch (entry.Kind)
        {
            case EntryKind.Image:
                return SafeFile.TryResolveOwned(AppPaths.BlobsDir, entry.Blob, out var blob) && File.Exists(blob);
            case EntryKind.Images:
            case EntryKind.Files:
                return entry.Files is { Count: > 0 } && entry.Files.All(path => !string.IsNullOrWhiteSpace(path));
            default:
                return !string.IsNullOrEmpty(entry.Text);
        }
    }

    private void SortAll()
    {
        var ordered = _entries
            .OrderByDescending(entry => entry.IsPinned)
            .ThenByDescending(entry => entry.CreatedUtc)
            .ToList();

        _entries.Clear();
        _byHash.Clear();
        foreach (var entry in ordered)
        {
            _entries.Add(entry);
            IndexEntry(entry);
        }
    }

    /// <summary>排序规则：置顶在前，组内按最近复制时间倒序。</summary>
    private int FindInsertIndex(ClipboardEntry entry)
    {
        for (var index = 0; index < _entries.Count; index++)
        {
            var current = _entries[index];
            if (current.IsPinned != entry.IsPinned)
            {
                if (entry.IsPinned)
                {
                    return index;
                }

                continue;
            }

            if (current.CreatedUtc <= entry.CreatedUtc)
            {
                return index;
            }
        }

        return _entries.Count;
    }

    private void Evict()
    {
        // 先把三类候选各排一次序，循环里只按顺序消费：
        // 原来每淘汰一条都重新 Where+OrderBy 全表，清空大量历史时是 O(k·n log n)。
        var active = ActiveCount;
        var deleted = DeletedCount;
        var blobBytes = TotalBlobBytes();
        var changed = false;

        // 1. 活跃条目超限：最旧的未置顶条目移入回收站，置顶条目永不淘汰。
        // 必须先做这一步再做回收站超限清理，否则刚移入回收站的条目会绕过 200 条上限。
        var unpinnedByTime = _entries
            .Where(entry => !entry.IsDeleted && !entry.IsPinned)
            .OrderBy(entry => entry.CreatedUtc)
            .ToList();
        var movedToTrash = 0;
        var now = DateTime.UtcNow;
        for (var index = 0; index < unpinnedByTime.Count && active > Settings.MaxEntries; index++)
        {
            var victim = unpinnedByTime[index];
            victim.DeletedUtc = now;
            victim.IsDeleted = true;
            active--;
            deleted++;
            movedToTrash++;
            changed = true;
        }

        if (movedToTrash > 0)
        {
            // 合并日志与状态通知：原来每条淘汰都同步写一行日志（磁盘 IO 次数随淘汰量线性增长）。
            Log.Info($"超出容量上限，已移入回收站 {movedToTrash} 条");
            EntryStateChanged?.Invoke();
        }

        // 2. 回收站超限：彻底删除最旧的（含刚移入的），缓存一并释放。
        var deletedByTime = _entries
            .Where(entry => entry.IsDeleted)
            .OrderBy(entry => entry.DeletedUtc)
            .ToList();
        var purgedFromTrash = 0;
        for (var index = 0; index < deletedByTime.Count && deleted > TrashLimit; index++)
        {
            var victim = deletedByTime[index];
            if (!RemoveEntry(victim))
            {
                continue;
            }

            DeleteEntryBlobs(victim);
            deleted--;
            purgedFromTrash++;
            changed = true;
            if (victim.Kind == EntryKind.Image && victim.Blob is not null)
            {
                blobBytes -= victim.Bytes;
            }
        }

        if (purgedFromTrash > 0)
        {
            Log.Info($"回收站超过上限，已彻底删除 {purgedFromTrash} 条");
        }

        // 3. 缓存超限：先清回收站的图片，再清最旧的未置顶（活跃）图片。
        // 只有自带缓存文件的位图条目才占空间，图片文件条目只存路径，不参与清理。
        var deletedImages = _entries
            .Where(entry => entry.IsDeleted && entry.Kind == EntryKind.Image && entry.Blob is not null)
            .OrderBy(entry => entry.DeletedUtc)
            .ToList();
        var activeImages = _entries
            .Where(entry => !entry.IsDeleted && !entry.IsPinned && entry.Kind == EntryKind.Image && entry.Blob is not null)
            .OrderBy(entry => entry.CreatedUtc)
            .ToList();
        var deletedCursor = 0;
        var activeCursor = 0;
        var removedImages = 0;
        while (blobBytes > Settings.MaxBlobBytes)
        {
            ClipboardEntry? victim;
            var fromDeleted = false;

            if (deletedCursor < deletedImages.Count)
            {
                victim = deletedImages[deletedCursor++];
                fromDeleted = true;
            }
            else if (activeCursor < activeImages.Count)
            {
                victim = activeImages[activeCursor++];
            }
            else
            {
                break;
            }

            if (!RemoveEntry(victim))
            {
                break;
            }

            DeleteEntryBlobs(victim);
            removedImages++;
            changed = true;
            if (fromDeleted)
            {
                deleted--;
            }
            else
            {
                active--;
            }

            blobBytes -= victim.Bytes;
        }

        if (removedImages > 0)
        {
            Log.Info($"图片缓存超出上限，已彻底删除 {removedImages} 条");
        }

        if (changed)
        {
            MarkDirty();
        }
    }

    /// <summary>在界面线程拍一份条目快照，供后台导出等操作安全遍历。</summary>
    public ClipboardEntry[] SnapshotEntries() => _entries.ToArray();

    /// <summary>缓存占用只统计自带缓存文件的位图条目，回收站里的同样算。</summary>
    private long TotalBlobBytes() =>
        _entries.Where(entry => entry.Kind == EntryKind.Image && entry.Blob is not null).Sum(entry => entry.Bytes);

    /// <summary>清理没有任何条目引用的缓存文件，只在缓存目录内、且文件名合规时才删。</summary>
    private void CleanupOrphans()
    {
        try
        {
            // 索引损坏时原索引被改名成 .bad：那份备份里的条目仍然引用着这些缓存文件，
            // 当前索引里看不到它们不代表无主。剪贴板图片没有第二份，删掉就再也恢复不了。
            if (HasCorruptIndexBackup())
            {
                Log.Warn("检测到损坏索引备份，已跳过无主缓存清理");
                return;
            }

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _entries)
            {
                if (entry.Blob is not null)
                {
                    referenced.Add(entry.Blob);
                }

                if (entry.Preview is not null)
                {
                    referenced.Add(entry.Preview);
                }
            }

            var removed = 0;
            foreach (var directory in new[] { AppPaths.BlobsDir, AppPaths.ThumbsDir })
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    var name = Path.GetFileName(file);
                    if (referenced.Contains(name))
                    {
                        continue;
                    }

                    if (SafeFile.DeleteOwned(directory, name))
                    {
                        removed++;
                    }
                }
            }

            if (removed > 0)
            {
                Log.Info($"已清理 {removed} 个无主缓存文件");
            }
        }
        catch (Exception ex)
        {
            Log.Error("清理无主缓存失败", ex);
        }
    }

    private void MarkDirty()
    {
        if (!_loaded)
        {
            return;
        }

        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Interval = SaveDelay;
        _saveTimer.Start();
    }

    private void SaveInBackground()
    {
        if (!_dirty || !_loaded)
        {
            return;
        }

        if (_writing)
        {
            // 上一次写盘还没结束。全量序列化很贵，连续复制时不要并发跑好几份，
            // 把定时器重新排上，等它写完再落最新快照。
            _saveTimer.Start();
            return;
        }

        _dirty = false;
        _writing = true;
        var snapshot = _entries.ToArray();
        var generation = ++_generation;

        Task.Run(() =>
        {
            var ok = false;
            try
            {
                ok = WriteIndex(snapshot, generation);
            }
            finally
            {
                _writing = false;
            }

            if (!ok)
            {
                // 写盘失败（磁盘临时被占用、空间不足等）时恢复脏标记并延迟重试，
                // 否则这批修改会一直留在内存里，直到下一次有改动才再次尝试落盘。
                ScheduleSaveRetry();
            }
        });
    }

    /// <summary>写盘失败后回到界面线程恢复脏标记，以 5 秒退避重试。</summary>
    private void ScheduleSaveRetry()
    {
        try
        {
            _saveTimer.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_loaded || _dirty)
                {
                    // 退出中，或已经有新的改动在等常规 400ms 写盘。
                    return;
                }

                _dirty = true;
                _saveTimer.Stop();
                _saveTimer.Interval = SaveRetryDelay;
                _saveTimer.Start();
            }));
        }
        catch
        {
            // 程序正在退出或调度器已关闭，忽略。
        }
    }

    private bool WriteIndex(ClipboardEntry[] snapshot, int generation)
    {
        lock (_writeLock)
        {
            try
            {
                if (generation < _writtenGeneration)
                {
                    // 已有更新的快照写出，丢弃这次旧快照。
                    return true;
                }

                AppPaths.EnsureDirectories();
                var temp = AppPaths.CompressedIndexPath + ".tmp";

                // 直接由 Utf8JsonWriter 写入 gzip：不再先生成整份 UTF-16 JSON 字符串
                // （大文本历史时那份字符串就是几十上百 MB 的 LOH 分配）。
                // Fastest 比 Optimal 省一大截 CPU，连续复制时不会把后台 CPU 顶满。
                using (var file = File.Create(temp))
                using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
                using (var writer = new Utf8JsonWriter(gzip))
                {
                    JsonSerializer.Serialize(writer, snapshot, JsonOptions.Value);
                }

                File.Move(temp, AppPaths.CompressedIndexPath, true);

                // 压缩索引写成功后，旧的明文索引就没有存在意义了。
                if (File.Exists(AppPaths.IndexPath))
                {
                    File.Delete(AppPaths.IndexPath);
                }

                _writtenGeneration = generation;
                BackupIndexIfDue();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("写入历史索引失败", ex);
                return false;
            }
        }
    }

    /// <summary>每天最多备份一次索引，保留最近 5 份；在写盘锁内、后台线程执行。</summary>
    private void BackupIndexIfDue()
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now - _lastBackupUtc < TimeSpan.FromHours(24))
            {
                return;
            }

            if (!File.Exists(AppPaths.CompressedIndexPath))
            {
                return;
            }

            _lastBackupUtc = now;
            Directory.CreateDirectory(AppPaths.BackupDir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var target = Path.Combine(AppPaths.BackupDir, $"index-{stamp}.json.gz");
            File.Copy(AppPaths.CompressedIndexPath, target, true);

            var files = Directory.GetFiles(AppPaths.BackupDir, "index-*.json.gz")
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
            for (var index = 0; index < files.Count - 5; index++)
            {
                File.Delete(files[index]);
            }

            Log.Info($"已自动备份历史索引：{Path.GetFileName(target)}");
        }
        catch (Exception ex)
        {
            Log.Warn("自动备份历史索引失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 导出历史为 zip（索引 + 被引用的图片原图与缩略图）。只读取缓存目录内本程序生成的文件。
    /// 调用前应先 FlushSync，确保压缩索引是最新的。
    /// </summary>
    public bool ExportArchive(string zipPath, IReadOnlyList<ClipboardEntry>? snapshot = null)
    {
        try
        {
            // 在后台线程调用时不要枚举 ObservableCollection：由调用方传入界面线程拍好的快照。
            var entries = snapshot ?? _entries.ToArray();
            var blobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var thumbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry.Blob is not null)
                {
                    blobs.Add(entry.Blob);
                    thumbs.Add(entry.Blob);
                }

                if (entry.Preview is not null)
                {
                    thumbs.Add(entry.Preview);
                }
            }

            if (!File.Exists(AppPaths.CompressedIndexPath))
            {
                // 先确认索引存在再创建目标文件：空历史导出失败时不留一个空 zip。
                return false;
            }

            var created = false;
            try
            {
                using (var file = File.Create(zipPath))
                {
                    created = true;
                    using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
                    {
                        // 索引用调用方传入的快照序列化，而不是读磁盘上的索引文件：
                        // 磁盘索引可能在 FlushSync 之后又被定时写盘更新，那样 zip 里的索引
                        // 会引用没被打进包的新图片，导入时这些条目会因缓存缺失被跳过。
                        AddIndexToArchive(archive, entries);

                        foreach (var name in blobs)
                        {
                            if (SafeFile.TryResolveOwned(AppPaths.BlobsDir, name, out var path) && File.Exists(path))
                            {
                                AddFileToArchive(archive, path, "blobs/" + name);
                            }
                        }

                        foreach (var name in thumbs)
                        {
                            if (SafeFile.TryResolveOwned(AppPaths.ThumbsDir, name, out var path) && File.Exists(path))
                            {
                                AddFileToArchive(archive, path, "thumbs/" + name);
                            }
                        }
                    }
                }
            }
            catch
            {
                // 写入中途失败时清掉半成品（只删本次创建的目标文件）。
                if (created)
                {
                    try
                    {
                        File.Delete(zipPath);
                    }
                    catch
                    {
                        // 清理失败不影响错误返回。
                    }
                }

                throw;
            }

            Log.Info($"已导出历史：{entries.Count} 条");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("导出历史失败", ex);
            return false;
        }
    }

    private static void AddFileToArchive(ZipArchive archive, string sourcePath, string entryName)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
        using var output = entry.Open();
        using var input = File.OpenRead(sourcePath);
        input.CopyTo(output);
    }

    private static void AddIndexToArchive(ZipArchive archive, IReadOnlyList<ClipboardEntry> entries)
    {
        var array = entries as ClipboardEntry[] ?? entries.ToArray();
        var entry = archive.CreateEntry("index.json.gz", CompressionLevel.Fastest);
        using var output = entry.Open();
        using var gzip = new GZipStream(output, CompressionLevel.Fastest);
        using var writer = new Utf8JsonWriter(gzip);
        JsonSerializer.Serialize(writer, array, JsonOptions.Value);
    }

    /// <summary>
    /// 解析导入包并把缓存文件解到本程序缓存目录（只接受合规的 32 位十六进制文件名，不覆盖已有文件）。
    /// 可在后台线程调用；返回的条目列表要交给 <see cref="MergeImported"/> 在 UI 线程合并。
    /// </summary>
    public List<ClipboardEntry>? ReadArchive(string zipPath)
    {
        try
        {
            using var file = File.OpenRead(zipPath);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            var entriesByName = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in archive.Entries)
            {
                entriesByName[item.FullName.Replace('\\', '/')] = item;
            }

            if (!entriesByName.TryGetValue("index.json.gz", out var indexEntry))
            {
                return null;
            }

            List<ClipboardEntry>? list;
            using (var stream = indexEntry.Open())
            using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[81920];
                long total = 0;
                int read;
                while ((read = gzip.Read(chunk, 0, chunk.Length)) > 0)
                {
                    total += read;
                    if (total > MaxImportIndexBytes)
                    {
                        Log.Warn("导入包索引解压后超过上限，已拒绝");
                        return null;
                    }

                    buffer.Write(chunk, 0, read);
                }

                buffer.Position = 0;
                list = JsonSerializer.Deserialize<List<ClipboardEntry>>(buffer, JsonOptions.Value);
            }

            if (list is null)
            {
                return null;
            }

            AppPaths.EnsureDirectories();
            long extractedBytes = 0;
            foreach (var entry in list)
            {
                // 先做不进磁盘的预筛：无效条目不解包它的缓存，避免往缓存目录留下孤儿文件。
                if (!IsImportCandidate(entry))
                {
                    continue;
                }

                if (entry.Blob is not null)
                {
                    ExtractOwned(entriesByName, "blobs/" + entry.Blob, AppPaths.BlobsDir, entry.Blob, ref extractedBytes);
                    ExtractOwned(entriesByName, "thumbs/" + entry.Blob, AppPaths.ThumbsDir, entry.Blob, ref extractedBytes);
                }

                if (entry.Preview is not null)
                {
                    ExtractOwned(entriesByName, "thumbs/" + entry.Preview, AppPaths.ThumbsDir, entry.Preview, ref extractedBytes);
                }
            }

            return list;
        }
        catch (Exception ex)
        {
            Log.Error("读取导入包失败", ex);
            return null;
        }
    }

    /// <summary>导入预筛：只检查条目本身字段是否完整，不要求缓存文件已存在（解包前）。</summary>
    private static bool IsImportCandidate(ClipboardEntry? entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.Id) || !IdPattern.IsMatch(entry.Id))
        {
            return false;
        }

        switch (entry.Kind)
        {
            case EntryKind.Image:
                return SafeFile.TryResolveOwned(AppPaths.BlobsDir, entry.Blob, out _);
            case EntryKind.Images:
            case EntryKind.Files:
                return entry.Files is { Count: > 0 } &&
                       entry.Files.All(path => !string.IsNullOrWhiteSpace(path));
            default:
                return !string.IsNullOrEmpty(entry.Text);
        }
    }

    private static void ExtractOwned(
        Dictionary<string, ZipArchiveEntry> entries,
        string entryName,
        string targetDirectory,
        string ownedName,
        ref long extractedBytes)
    {
        if (!entries.TryGetValue(entryName, out var entry) ||
            !SafeFile.TryResolveOwned(targetDirectory, ownedName, out var target) ||
            File.Exists(target) ||
            entry.Length > 256L * 1024 * 1024 ||
            extractedBytes >= MaxImportExtractBytes)
        {
            return;
        }

        try
        {
            using var input = entry.Open();
            var header = new byte[PngSignature.Length];
            var headerRead = 0;
            while (headerRead < header.Length)
            {
                var count = input.Read(header, headerRead, header.Length - headerRead);
                if (count <= 0)
                {
                    break;
                }

                headerRead += count;
            }

            // 缓存目录只应出现本程序生成的 PNG，不信任导入包里的任意内容。
            if (headerRead < header.Length || !header.AsSpan().SequenceEqual(PngSignature))
            {
                Log.Warn("导入包缓存文件不是合法 PNG，已跳过");
                return;
            }

            using var output = File.Create(target);
            output.Write(header, 0, headerRead);
            var written = (long)headerRead;
            var chunk = new byte[81920];
            int read;
            while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
            {
                written += read;
                if (extractedBytes + written > MaxImportExtractBytes)
                {
                    throw new InvalidOperationException("导入包解压总量超过上限");
                }

                output.Write(chunk, 0, read);
            }

            extractedBytes += written;
        }
        catch (Exception ex)
        {
            Log.Warn($"解包缓存文件失败：{ex.GetType().Name}");
            SafeFile.DeleteOwned(targetDirectory, ownedName);
        }
    }

    /// <summary>把导入包里的条目合并进当前历史（按 Id 与同类型哈希去重），返回实际新增条数。</summary>
    public int MergeImported(IReadOnlyList<ClipboardEntry> imported, out int skipped)
    {
        skipped = 0;
        if (!_loaded)
        {
            return 0;
        }

        var knownIds = new HashSet<string>(_entries.Select(entry => entry.Id), StringComparer.Ordinal);
        var added = 0;
        foreach (var entry in imported)
        {
            if (entry is null || !IsValid(entry) ||
                !knownIds.Add(entry.Id) ||
                FindByHash(entry.Hash, entry.Kind) is not null)
            {
                skipped++;
                continue;
            }

            AddEntry(entry);
            added++;
        }

        if (added > 0)
        {
            SortAll();
            MarkDirty();
            Log.Info($"已导入历史 {added} 条（跳过 {skipped} 条）");
        }

        return added;
    }
}
