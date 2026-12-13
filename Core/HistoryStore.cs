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

    /// <summary>超过这个长度的 RTF 不再保留副本（约 512K 字符）。</summary>
    private const int LargeRtfThreshold = 512 * 1024;

    private readonly ObservableCollection<ClipboardEntry> _entries = new();
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _retentionTimer;
    private readonly object _writeLock = new();

    private bool _dirty;

    /// <summary>
    /// 只有真正 Load 过历史才允许写盘。没有这条保护，任何只构造了 HistoryStore
    /// 却没有载入数据的进程（例如测试工具）都会把空的/临时的快照覆盖到正式索引上。
    /// </summary>
    private bool _loaded;

    private int _generation;
    private int _writtenGeneration;

    /// <summary>上一次写盘是否还没结束。用来避免连续复制时并发序列化多份全量索引。</summary>
    private bool _writing;

    public HistoryStore(AppSettings settings)
    {
        Settings = settings;
        Entries = new ReadOnlyObservableCollection<ClipboardEntry>(_entries);
        _entries.CollectionChanged += (_, args) => EntriesChanged?.Invoke(this, args);

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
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
            var json = useCompressed
                ? ReadCompressedIndex()
                : File.ReadAllText(AppPaths.IndexPath);
            list = JsonSerializer.Deserialize<List<ClipboardEntry>>(json, JsonOptions.Value);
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
            foreach (var entry in list)
            {
                if (!IsValid(entry) || !seen.Add(entry.Id))
                {
                    skipped++;
                    continue;
                }

                _entries.Add(entry);
            }

            if (skipped > 0)
            {
                Log.Warn($"载入时跳过 {skipped} 条无效历史（缓存文件缺失或数据不完整）");
            }

            ReclassifyImageFiles();
            StripRedundantRtf();
            SortAll();
            Log.Info($"已加载 {_entries.Count} 条历史");
            CleanupOrphans();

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

    private static string ReadCompressedIndex()
    {
        using var file = File.OpenRead(AppPaths.CompressedIndexPath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public ClipboardEntry? FindByHash(string hash) =>
        string.IsNullOrEmpty(hash) ? null : _entries.FirstOrDefault(entry => entry.Hash == hash);

    public ClipboardEntry AddOrBump(ClipboardEntry entry)
    {
        var existing = FindByHash(entry.Hash);
        if (existing is not null)
        {
            Bump(existing);
            return existing;
        }

        _entries.Insert(FindInsertIndex(entry), entry);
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
    public void Bump(ClipboardEntry entry)
    {
        if (entry.IsDeleted)
        {
            entry.IsDeleted = false;
            entry.DeletedUtc = null;
        }

        if (!_entries.Remove(entry))
        {
            return;
        }

        entry.CreatedUtc = DateTime.UtcNow;
        _entries.Insert(FindInsertIndex(entry), entry);
        MarkDirty();
        EntryStateChanged?.Invoke();
    }

    public void TogglePin(ClipboardEntry entry)
    {
        entry.IsPinned = !entry.IsPinned;
        _entries.Remove(entry);
        _entries.Insert(FindInsertIndex(entry), entry);
        MarkDirty();
        Log.Info(entry.IsPinned ? $"已置顶：{entry.LogTag}" : $"已取消置顶：{entry.LogTag}");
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

        var left = entry.RemoveFiles(paths);
        if (left == 0)
        {
            MarkDeleted(entry);
            Log.Info($"记录中的文件已全部移除，整条移入回收站：{entry.LogTag}");
        }
        else
        {
            MarkDirty();
            EntryStateChanged?.Invoke();
            Log.Info($"已从记录中移除 {paths.Count} 项，剩余 {left} 项");
        }

        return left;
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
        _entries.Remove(entry);
        _entries.Insert(FindInsertIndex(entry), entry);
        MarkDirty();
        Log.Info($"已恢复：{entry.LogTag}");
        EntryStateChanged?.Invoke();
    }

    /// <summary>彻底删除一条记录（连缓存一起删）。只在回收站里对已删除条目调用。</summary>
    public void Purge(ClipboardEntry entry)
    {
        if (!_entries.Remove(entry))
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
            _entries.Remove(victim);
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
        WriteIndex(_entries.ToArray(), ++_generation);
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

        foreach (var victim in victims)
        {
            _entries.Remove(victim);
            DeleteEntryBlobs(victim);
        }

        MarkDirty();
        Log.Info($"回收站中超过 {days} 天的 {victims.Count} 条已彻底删除");
        return victims.Count;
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
        foreach (var entry in ordered)
        {
            _entries.Add(entry);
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
        // 三个上限都在循环条件里判断。先各算一次并随淘汰同步递减：
        // 否则每删一条就把全表重扫一遍，历史接近上限时是 O(n²)。
        var active = ActiveCount;
        var deleted = DeletedCount;
        var blobBytes = TotalBlobBytes();

        // 1. 回收站超限：彻底删除最旧的，缓存一并释放。
        while (deleted > TrashLimit)
        {
            var victim = _entries
                .Where(entry => entry.IsDeleted)
                .OrderBy(entry => entry.DeletedUtc)
                .FirstOrDefault();

            if (victim is null)
            {
                break;
            }

            Purge(victim);
            deleted--;
            if (victim.Kind == EntryKind.Image && victim.Blob is not null)
            {
                blobBytes -= victim.Bytes;
            }
        }

        // 2. 活跃条目超限：最旧的未置顶条目移入回收站，置顶条目永不淘汰。
        while (active > Settings.MaxEntries)
        {
            var victim = _entries
                .Where(entry => !entry.IsDeleted && !entry.IsPinned)
                .OrderBy(entry => entry.CreatedUtc)
                .FirstOrDefault();

            if (victim is null)
            {
                // 全部置顶时宁可超出上限，也不丢用户明确保留的内容。
                break;
            }

            MarkDeleted(victim);
            active--;
            deleted++;
            Log.Info($"超出容量上限，已移入回收站：{victim.LogTag}");
        }

        // 3. 缓存超限：先清回收站的图片，再清最旧的未置顶图片。
        // 只有自带缓存文件的位图条目才占空间，图片文件条目只存路径，不参与清理。
        while (blobBytes > Settings.MaxBlobBytes)
        {
            var victim = _entries
                .Where(entry => entry.IsDeleted && entry.Kind == EntryKind.Image && entry.Blob is not null)
                .OrderBy(entry => entry.DeletedUtc)
                .FirstOrDefault()
                ?? _entries
                    .Where(entry => !entry.IsPinned && entry.Kind == EntryKind.Image && entry.Blob is not null)
                    .OrderBy(entry => entry.CreatedUtc)
                    .FirstOrDefault();

            if (victim is null)
            {
                break;
            }

            Purge(victim);
            if (victim.IsDeleted)
            {
                deleted--;
            }
            else
            {
                active--;
            }

            blobBytes -= victim.Bytes;
            Log.Info($"图片缓存超出上限，已彻底删除：{victim.LogTag}");
        }
    }

    /// <summary>缓存占用只统计自带缓存文件的位图条目，回收站里的同样算。</summary>
    private long TotalBlobBytes() =>
        _entries.Where(entry => entry.Kind == EntryKind.Image && entry.Blob is not null).Sum(entry => entry.Bytes);

    /// <summary>清理没有任何条目引用的缓存文件，只在缓存目录内、且文件名合规时才删。</summary>
    private void CleanupOrphans()
    {
        try
        {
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
            try
            {
                WriteIndex(snapshot, generation);
            }
            finally
            {
                _writing = false;
            }
        });
    }

    private void WriteIndex(ClipboardEntry[] snapshot, int generation)
    {
        lock (_writeLock)
        {
            try
            {
                if (generation < _writtenGeneration)
                {
                    // 已有更新的快照写出，丢弃这次旧快照。
                    return;
                }

                AppPaths.EnsureDirectories();
                var json = JsonSerializer.Serialize(snapshot, JsonOptions.Value);
                var temp = AppPaths.CompressedIndexPath + ".tmp";

                // 索引是本地文件，体积不敏感；Fastest 比 Optimal 省一大截 CPU，
                // 连续复制时不会因为压缩把界面线程的后台 CPU 顶满。
                using (var file = File.Create(temp))
                using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
                using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
                {
                    writer.Write(json);
                }

                File.Move(temp, AppPaths.CompressedIndexPath, true);

                // 压缩索引写成功后，旧的明文索引就没有存在意义了。
                if (File.Exists(AppPaths.IndexPath))
                {
                    File.Delete(AppPaths.IndexPath);
                }

                _writtenGeneration = generation;
            }
            catch (Exception ex)
            {
                Log.Error("写入历史索引失败", ex);
            }
        }
    }
}
