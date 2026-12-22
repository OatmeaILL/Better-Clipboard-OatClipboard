using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using OatClipboard.UI;

namespace OatClipboard.Core;

/// <summary>
/// 把一次剪切板变化变成一条历史。文本与文件同步入库；
/// 图片的编码、落盘、缩略图全部放到后台线程，界面只负责最终插入。
/// </summary>
internal sealed class CaptureService
{
    /// <summary>同时最多解码 3 张缩略图，避免启动时把磁盘和 CPU 打满。</summary>
    private static readonly SemaphoreSlim PreviewGate = new(3, 3);

    private readonly HistoryStore _store;

    /// <summary>补读间隔：截图工具先占住剪贴板再挂位图，第一次读取常常落空。</summary>
    private static readonly int[] RetryDelaysMs = { 120, 300 };

    /// <summary>PNG 字节哈希 → 像素哈希的缓存：同一份 PNG 再复制时跳过整图解码。</summary>
    private static readonly ConcurrentDictionary<string, string> PngHashCache = new(StringComparer.Ordinal);

    private const int PngHashCacheLimit = 64;

    /// <summary>超过这个像素数不再整图解码算像素哈希（Bgra32 下约 96 MB 上限），退回字节哈希。</summary>
    private const long MaxPixelHashPixels = 24_000_000;

    /// <summary>每次剪切板事件递增；重试时比对，避免过期回填覆盖后面的复制。</summary>
    private int _captureGeneration;

    /// <summary>暂停状态代次：暂停时递增，作废已经在后台编码、尚未入库的图片。</summary>
    private int _pauseGeneration;

    private HashSet<string> _excludedProcesses = new(StringComparer.OrdinalIgnoreCase);

    private bool _paused;

    /// <summary>暂停记录：暂停期间不捕获新内容，并使正在等待的补读作废。</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            if (value)
            {
                // 递增代次让已经排队的 120/300ms 补读失效，也作废还在后台编码的图片。
                _captureGeneration++;
                _pauseGeneration++;
            }
        }
    }

    public CaptureService(HistoryStore store)
    {
        _store = store;

        // 从记录里移除部分文件后，由这里按剩余文件重新生成缩略图。
        _store.PreviewRefreshRequested += TryGenerateFilePreview;
    }

    /// <summary>设置“排除的应用”进程名集合（不含路径，大小写不敏感，.exe 可省略）。</summary>
    public void SetExcludedProcesses(IEnumerable<string> names)
    {
        _excludedProcesses = new HashSet<string>(
            names.Select(NormalizeProcessName).Where(name => name.Length > 0),
            StringComparer.OrdinalIgnoreCase);
    }

    public static string NormalizeProcessName(string? name) => AppSettings.NormalizeProcessName(name);

    /// <summary>必须在 UI 线程调用。</summary>
    public void HandleClipboardUpdate()
    {
        var generation = ++_captureGeneration;

        if (Paused)
        {
            return;
        }

        if (_excludedProcesses.Count > 0)
        {
            var owner = ClipboardCapture.GetOwnerProcessName();
            if (owner is not null && _excludedProcesses.Contains(owner))
            {
                Log.Info("跳过本次复制：来源应用在排除名单中");
                return;
            }
        }

        Capture(generation, attempt: 0);
    }

    private void Capture(int generation, int attempt)
    {
        var data = ClipboardCapture.TryGetDataObject();
        if (data is null)
        {
            ScheduleRetry(generation, attempt);
            return;
        }

        if (!ClipboardCapture.TryRead(data, out var draft, out var reason, out var retryable))
        {
            // 只有图片格式却没读到内容，多半是来源还没把位图挂上去，隔一会儿再看。
            // 补读成功时不再写"跳过"，日志里只留真正放弃的那一次。
            if (retryable && attempt < RetryDelaysMs.Length)
            {
                ScheduleRetry(generation, attempt);
                return;
            }

            if (!string.IsNullOrEmpty(reason))
            {
                Log.Info("跳过本次复制：" + reason);
            }

            return;
        }

        // 期间如果用户又复制了新内容，_captureGeneration 已经变化，
        // 补读不会走到这里；所以这里读到的就是当前剪贴板内容，任何类型都应入库。
        Store(draft);
    }

    private void ScheduleRetry(int generation, int attempt)
    {
        if (attempt >= RetryDelaysMs.Length)
        {
            return;
        }
        var delay = RetryDelaysMs[attempt];
        var nextAttempt = attempt + 1;

        _ = Task.Delay(delay).ContinueWith(_ =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted || generation != _captureGeneration)
            {
                return;
            }

            try
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (generation == _captureGeneration)
                    {
                        Capture(generation, nextAttempt);
                    }
                }));
            }
            catch (Exception ex)
            {
                Log.Error("安排剪切板补读失败", ex);
            }
        }, TaskScheduler.Default);
    }

    private void Store(CaptureDraft draft)
    {
        if (draft.Kind != EntryKind.Image)
        {
            var stored = _store.AddOrBump(draft.ToEntry());
            if (stored.HasFiles && stored.Preview is null)
            {
                TryGenerateFilePreview(stored);
            }

            return;
        }

        var pngBytes = draft.PngBytes;
        var bitmap = draft.Bitmap;
        var capturedUtc = draft.CapturedUtc;
        var pauseGeneration = _pauseGeneration;

        Task.Run(() =>
        {
            if (pngBytes is not null)
            {
                // PNG 分支原样保存字节（保留透明通道），哈希按像素算，
                // 这样同一张图无论以 PNG 还是位图进来都落到同一个哈希。
                var byteHash = ClipboardCapture.HashBytes(pngBytes);
                if (PngHashCache.TryGetValue(byteHash, out var cachedHash))
                {
                    return (Bytes: pngBytes, Hash: cachedHash);
                }

                // 超大图不整图解码：64 MP 的 Bgra32 副本就是 256 MB，
                // 只为算哈希再解一遍不值得，退回字节哈希。
                if (ImageBlobs.TryReadPngSize(pngBytes, out var pngWidth, out var pngHeight) &&
                    (long)pngWidth * pngHeight > MaxPixelHashPixels)
                {
                    return (Bytes: pngBytes, Hash: byteHash);
                }

                var decoded = ClipboardCapture.DecodePng(pngBytes);
                var pixelHash = decoded is null ? byteHash : ClipboardCapture.HashPixels(decoded);

                if (decoded is not null)
                {
                    if (PngHashCache.Count >= PngHashCacheLimit)
                    {
                        PngHashCache.Clear();
                    }

                    PngHashCache[byteHash] = pixelHash;
                }

                return (Bytes: pngBytes, Hash: pixelHash);
            }

            var bytes = ClipboardCapture.EncodePng(bitmap!);
            return (Bytes: bytes, Hash: ClipboardCapture.HashPixels(bitmap!));
        }).ContinueWith(task =>
        {
            if (task.IsFaulted)
            {
                Log.Error("处理图片失败", task.Exception?.GetBaseException());
                return;
            }

            var (bytes, hash) = task.Result;
            OnUiThread(() =>
            {
                // 编码期间用户点了“暂停记录”：这张已经开始的图片不再入库。
                if (pauseGeneration != _pauseGeneration)
                {
                    Log.Info("暂停记录期间已开始的图片编码完成，结果已丢弃");
                    return;
                }

                StoreImage(bytes, hash, capturedUtc);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// 给带路径的历史补生成预览。缩略图文件名已记录但文件丢失时也要重建，
    /// 否则缓存被外部清理后卡片会一直显示系统图标。
    /// </summary>
    public void BackfillFilePreviews()
    {
        // 先收集待补清单，再由一个批处理任务按并发闸推进，
        // 避免历史里图片文件很多时瞬间创建上百个挂起任务。
        var pending = new List<(ClipboardEntry Entry, string Source)>();
        foreach (var entry in _store.Entries.ToList())
        {
            if (!entry.HasFiles)
            {
                continue;
            }

            if (entry.Preview is null ||
                !File.Exists(Path.Combine(AppPaths.ThumbsDir, entry.Preview)))
            {
                var source = FindPreviewSource(entry);
                if (source is not null)
                {
                    pending.Add((entry, source));
                }
            }
        }

        if (pending.Count == 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Parallel.ForEachAsync(
                    pending,
                    new ParallelOptions { MaxDegreeOfParallelism = 3 },
                    async (item, _) =>
                    {
                        var id = item.Entry.Id;
                        var ok = false;
                        await PreviewGate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            ok = FilePreview.TryCreate(item.Source, id);
                        }
                        finally
                        {
                            PreviewGate.Release();
                        }

                        if (ok)
                        {
                            OnUiThread(() =>
                            {
                                // 生成期间文件列表可能已被裁剪：来源文件不在了就不把旧结果写回条目。
                                if (!HasSource(item.Entry, item.Source))
                                {
                                    return;
                                }

                                // 缩略图是按条目 id 同名重写的，先让界面缓存失效，
                                // 否则卡片会继续显示旧图，直到程序重启。
                                ThumbnailConverter.Invalidate(Path.Combine(AppPaths.ThumbsDir, id + ".png"));
                                item.Entry.SetPreview(id + ".png");
                            });
                        }
                    }).ConfigureAwait(false);

                OnUiThread(() => _store.RequestSave());
            }
            catch (Exception ex)
            {
                Log.Error("生成文件预览异常", ex);
            }
        });
    }

    /// <summary>文件本身是图片时生成缩略图，失败则界面继续显示系统图标。</summary>
    private void TryGenerateFilePreview(ClipboardEntry entry)
    {
        var source = FindPreviewSource(entry);
        if (source is null)
        {
            return;
        }

        var id = entry.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                var ok = false;
                await PreviewGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    ok = FilePreview.TryCreate(source, id);
                }
                finally
                {
                    PreviewGate.Release();
                }

                if (!ok)
                {
                    return;
                }

                OnUiThread(() =>
                {
                    // 解码期间文件列表可能已被裁剪：来源文件不在了就不把旧结果写回条目。
                    if (!HasSource(entry, source))
                    {
                        return;
                    }

                    // 同名重写缩略图前先失效界面缓存，避免卡片继续显示被移除的那张图。
                    ThumbnailConverter.Invalidate(Path.Combine(AppPaths.ThumbsDir, id + ".png"));
                    entry.SetPreview(id + ".png");
                    _store.RequestSave();
                });
            }
            catch (Exception ex)
            {
                Log.Error("生成文件预览异常", ex);
            }
        });
    }

    private static bool HasSource(ClipboardEntry entry, string source) =>
        entry.HasFiles && entry.Files is { } files &&
        files.Any(path => string.Equals(path, source, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 混合选择时第一个文件未必是图片：最多看前 20 个，取第一个能出缩略图的。
    /// </summary>
    private static string? FindPreviewSource(ClipboardEntry entry)
    {
        if (entry.Files is not { Count: > 0 } files)
        {
            return null;
        }

        var limit = Math.Min(files.Count, 20);
        for (var index = 0; index < limit; index++)
        {
            if (FilePreview.CanPreview(files[index]))
            {
                return files[index];
            }
        }

        return null;
    }

    private void StoreImage(byte[] bytes, string hash, DateTime capturedUtc)
    {
        // 先查重，避免为重复图片白白写一份缓存。
        var existing = _store.FindByHash(hash, EntryKind.Image);
        if (existing is not null)
        {
            _store.Bump(existing, capturedUtc);
            return;
        }

        var id = Guid.NewGuid().ToString("N");
        Task.Run(() =>
        {
            var ok = ImageBlobs.TryWrite(id, bytes, out var width, out var height);
            return (Ok: ok, Width: width, Height: height);
        }).ContinueWith(task =>
        {
            if (task.IsFaulted)
            {
                Log.Error("写入图片缓存失败", task.Exception?.GetBaseException());
                return;
            }

            var result = task.Result;
            if (!result.Ok)
            {
                return;
            }

            OnUiThread(() =>
            {
                var entry = new ClipboardEntry
                {
                    Id = id,
                    Kind = EntryKind.Image,
                    Hash = hash,
                    Blob = id + ".png",
                    Width = result.Width,
                    Height = result.Height,
                    Bytes = bytes.LongLength,
                    // 用剪贴板事件发生时的时刻，而不是后台编码完成的时刻：
                    // 连续快速复制图片/文本时顺序才不会颠倒。
                    CreatedUtc = capturedUtc
                };

                var stored = _store.AddOrBump(entry);
                if (!ReferenceEquals(stored, entry))
                {
                    // 并发捕获同一张图片时，后写入的缓存没有任何条目引用，立刻清掉。
                    SafeFile.DeleteOwned(AppPaths.BlobsDir, id + ".png");
                    SafeFile.DeleteOwned(AppPaths.ThumbsDir, id + ".png");
                }
            });
        }, TaskScheduler.Default);
    }

    private static void OnUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        try
        {
            dispatcher.BeginInvoke(action);
        }
        catch (Exception ex)
        {
            Log.Error("回到界面线程失败", ex);
        }
    }
}
