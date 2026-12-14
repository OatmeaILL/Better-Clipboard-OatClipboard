using System.IO;
using System.Windows;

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

    /// <summary>每次剪切板事件递增；重试时比对，避免过期回填覆盖后面的复制。</summary>
    private int _captureGeneration;

    public CaptureService(HistoryStore store) => _store = store;

    /// <summary>必须在 UI 线程调用。</summary>
    public void HandleClipboardUpdate()
    {
        var generation = ++_captureGeneration;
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

        // 补读只用来补图片；期间用户可能又复制了别的内容，
        // 那些内容会触发自己的事件，这里不重复入库。
        if (attempt > 0 && draft.Kind != EntryKind.Image)
        {
            return;
        }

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

        Task.Run(() =>
        {
            if (pngBytes is not null)
            {
                // PNG 分支原样保存字节（保留透明通道），哈希按像素算，
                // 这样同一张图无论以 PNG 还是位图进来都落到同一个哈希。
                var decoded = ClipboardCapture.DecodePng(pngBytes);
                var pixelHash = decoded is null
                    ? ClipboardCapture.HashBytes(pngBytes)
                    : ClipboardCapture.HashPixels(decoded);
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
            OnUiThread(() => StoreImage(bytes, hash));
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// 给带路径的历史补生成预览。缩略图文件名已记录但文件丢失时也要重建，
    /// 否则缓存被外部清理后卡片会一直显示系统图标。
    /// </summary>
    public void BackfillFilePreviews()
    {
        foreach (var entry in _store.Entries.ToList())
        {
            if (!entry.HasFiles)
            {
                continue;
            }

            if (entry.Preview is null ||
                !File.Exists(Path.Combine(AppPaths.ThumbsDir, entry.Preview)))
            {
                TryGenerateFilePreview(entry);
            }
        }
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

    private void StoreImage(byte[] bytes, string hash)
    {
        // 先查重，避免为重复图片白白写一份缓存。
        var existing = _store.FindByHash(hash);
        if (existing is not null)
        {
            _store.Bump(existing);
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
                    CreatedUtc = DateTime.UtcNow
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
