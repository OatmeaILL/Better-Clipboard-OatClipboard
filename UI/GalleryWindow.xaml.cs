using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 展开文件：把一条记录里的多个文件摊成网格。
/// 单击粘贴单个，Ctrl+单击多选，空白处拖动框选；右键可粘贴 / 另存为 / 从记录中移除。
/// 全程只读源文件，任何操作都不会删除用户的文件。
/// </summary>
public partial class GalleryWindow : Window
{
    private const double SlideInOffset = 36;
    private const int TileImageSide = 160;
    private const double TileWidth = 104;
    private const double TileHeight = 124;
    private const string MoreTileTag = "";

    /// <summary>同时最多解码 3 张，避免一批几十张把磁盘打满。</summary>
    private static readonly SemaphoreSlim DecodeGate = new(3, 3);

    private readonly ClipboardEntry _entry;
    private readonly HistoryStore _store;
    private readonly int _batchSize;

    /// <summary>打开面板前所在的窗口，粘贴时把焦点还给它。</summary>
    private readonly IntPtr _targetWindow;

    /// <summary>打开图片预览的入口，由主面板提供，保证子窗口计数与去重统一。</summary>
    private readonly Func<string, string, Window, Window?> _openImagePreview;

    /// <summary>缩略图窗口自己打开的图片预览数量，大于 0 时失焦不自动关闭。</summary>
    private int _openPreviewCount;

    /// <summary>路径 → 卡片，框选和批量操作都靠它定位。</summary>
    private readonly Dictionary<string, Border> _tiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前选中的文件路径。</summary>
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);

    private int _shown;
    private Border? _moreTile;
    private bool _closed;

    /// <summary>已经在关闭流程中，避免再次 Close 抛"窗口关闭期间无法..."。</summary>
    private bool _closing;

    /// <summary>弹右键菜单或另存对话框期间窗口会失焦，这时不要顺手关掉自己。</summary>
    private bool _suppressAutoHide;

    /// <summary>拖动超过这个距离才算拖放，否则仍然按单击处理。</summary>
    private const double DragThreshold = 4;

    private Point _tileDragOrigin;

    /// <summary>拖放刚结束时系统会补发一次鼠标抬起，这段时间内不要再触发粘贴。</summary>
    private DateTime _suppressClickUntil;

    private DateTime _shownAt = DateTime.MaxValue;

    // 框选状态
    private bool _banding;
    private Point _bandStart;

    public GalleryWindow(ClipboardEntry entry, int batchSize, HistoryStore store, IntPtr targetWindow,
        Func<string, string, Window, Window?> openImagePreview)
    {
        InitializeComponent();

        _entry = entry;
        _store = store;
        _targetWindow = targetWindow;
        _openImagePreview = openImagePreview;
        _batchSize = Math.Clamp(batchSize, 1, 200);

        ApplyLanguage();
        TitleText.Text = entry.Title;

        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _closed = true;
            L10n.LanguageChanged -= OnLanguageChanged;
        };
        UpdatePinVisual();
        LoadNextBatch();

        L10n.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>
    /// 切语言后重建卡片：文件名旁的"（已不存在）"和状态栏都要按新语言显示。
    /// 重建到切换前已加载的数量，不把用户往回退；选中集合保留并恢复边框。
    /// </summary>
    private void OnLanguageChanged()
    {
        if (_closed)
        {
            return;
        }

        var loaded = _shown;
        ApplyLanguage();
        TitleText.Text = _entry.Title;

        Host.Children.Clear();
        _tiles.Clear();
        _moreTile = null;
        _shown = 0;

        var target = Math.Max(loaded, _batchSize);
        do
        {
            LoadNextBatch();
        }
        while (_shown < target && _entry.Files is { Count: > 0 } files && _shown < files.Count);

        RefreshSelectionVisuals();
    }

    /// <summary>按当前语言设置标题栏与两个按钮的提示。</summary>
    private void ApplyLanguage()
    {
        Title = L10n.T("app.title") + " · " + _entry.Title;
        PinButton.ToolTip = L10n.T("text.pin");
        CloseButton.ToolTip = L10n.T("text.close");
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _shownAt = DateTime.UtcNow;

        if (PerformanceMode.Enabled || !AnimationHelper.AnimationsEnabled)
        {
            RootShift.X = 0;
            Root.Opacity = 1;
            return;
        }

        RootShift.X = SlideInOffset;
        Root.Opacity = 0;

        var slide = new DoubleAnimation(SlideInOffset, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        slide.Smooth();
        slide.Completed += (_, _) =>
        {
            RootShift.BeginAnimation(TranslateTransform.XProperty, null);
            RootShift.X = 0;
        };

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        fade.Smooth();
        fade.Completed += (_, _) =>
        {
            Root.BeginAnimation(OpacityProperty, null);
            Root.Opacity = 1;
        };

        RootShift.BeginAnimation(TranslateTransform.XProperty, slide);
        Root.BeginAnimation(OpacityProperty, fade);
    }

    private void LoadNextBatch()
    {
        if (_entry.Files is not { Count: > 0 } files)
        {
            StatusText.Text = L10n.T("gallery.noFiles");
            return;
        }

        if (_moreTile is not null)
        {
            Host.Children.Remove(_moreTile);
            _moreTile = null;
        }

        var end = Math.Min(files.Count, _shown + _batchSize);
        for (var index = _shown; index < end; index++)
        {
            Host.Children.Add(CreateTile(files[index]));
        }

        _shown = end;

        if (_shown < files.Count)
        {
            _moreTile = CreateMoreTile(files.Count - _shown);
            Host.Children.Add(_moreTile);
        }

        UpdateStatus();
    }

    private Border CreateTile(string path)
    {
        var card = new Border
        {
            Width = TileWidth,
            Height = TileHeight,
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(8),
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            ToolTip = path,
            Tag = path,
            Cursor = Cursors.Hand
        };
        card.SetResourceReference(Border.BackgroundProperty, "ThumbBgBrush");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(92) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var image = new Image
        {
            Stretch = Stretch.UniformToFill,
            Margin = new Thickness(6, 6, 6, 0)
        };
        Grid.SetRow(image, 0);
        grid.Children.Add(image);

        var exists = File.Exists(path) || Directory.Exists(path);
        var name = new TextBlock
        {
            Text = exists ? Path.GetFileName(path) : Path.GetFileName(path) + L10n.T("gallery.missing"),
            FontSize = 10,
            Margin = new Thickness(6, 2, 6, 4),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, exists ? "TextSecondaryBrush" : "DangerBrush");
        Grid.SetRow(name, 1);
        grid.Children.Add(name);

        card.Child = grid;

        // 拖放起点从这里开始记，移动超过阈值才算拖，否则仍按单击处理。
        card.PreviewMouseLeftButtonDown += (_, e) => _tileDragOrigin = e.GetPosition(card);
        card.MouseMove += (_, e) => TryStartTileDrag(card, path, e);

        // Ctrl+单击：只切换选中，不粘贴。
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                return;
            }

            ToggleSelect(path);
            e.Handled = true;
        };

        // 普通单击：粘贴这一个文件。
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled ||
                Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ||
                _banding ||
                DateTime.UtcNow < _suppressClickUntil)
            {
                return;
            }

            SelectOnly(path);
            PasteSelected();
            e.Handled = true;
        };

        // 右键：点在未选中的卡片上时，先把选中切到它，再弹菜单。
        card.MouseRightButtonUp += (_, e) =>
        {
            if (!_selected.Contains(path))
            {
                SelectOnly(path);
            }

            ShowCardMenu(card);
            e.Handled = true;
        };

        _tiles[path] = card;
        LoadTileImage(image, path);
        return card;
    }

    /// <summary>
    /// 把文件拖到别的程序，效果等同资源管理器里拖文件。
    /// 拖的卡片在选中集合里时带上全部选中项，否则只拖这一张。
    /// </summary>
    private void TryStartTileDrag(Border card, string path, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _banding)
        {
            return;
        }

        var offset = e.GetPosition(card) - _tileDragOrigin;
        if (Math.Abs(offset.X) < DragThreshold && Math.Abs(offset.Y) < DragThreshold)
        {
            return;
        }

        var paths = _selected.Contains(path) ? SelectedPaths() : new List<string> { path };
        var data = ClipboardWriter.CreateDragData(paths);
        if (data is null)
        {
            return;
        }

        // 拖放期间鼠标在别的窗口上，窗口失焦不能被当成"点外面"关掉。
        _suppressAutoHide = true;
        try
        {
            DragDrop.DoDragDrop(card, data, DragDropEffects.Copy);
        }
        catch (Exception ex)
        {
            Log.Error("拖放失败", ex);
        }
        finally
        {
            _suppressClickUntil = DateTime.UtcNow.AddMilliseconds(300);
            _suppressAutoHide = false;
        }
    }

    private Border CreateMoreTile(int remaining)
    {
        var card = new Border
        {
            Width = TileWidth,
            Height = TileHeight,
            Margin = new Thickness(0, 0, 8, 8),
            CornerRadius = new CornerRadius(8),
            Cursor = Cursors.Hand,
            Tag = MoreTileTag,
            ToolTip = L10n.F("gallery.moreTip", remaining)
        };
        card.SetResourceReference(Border.BackgroundProperty, "ThumbBgBrush");

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var dots = new TextBlock
        {
            Text = "…",
            FontSize = 22,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        dots.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        stack.Children.Add(dots);

        var remainingText = new TextBlock
        {
            Text = L10n.F("gallery.remaining", remaining),
            FontSize = 10,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        remainingText.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        stack.Children.Add(remainingText);

        card.Child = stack;
        card.MouseLeftButtonUp += (_, _) => LoadNextBatch();
        return card;
    }

    /// <summary>
    /// 后台解码缩略图。解码完成后必须显式切回窗口所属的调度器，
    /// 不能依赖 await 捕获的同步上下文——上下文缺失时继续在线程池上跑，
    /// 任何 UI 操作都会抛"调用线程无法访问此对象"。
    /// </summary>
    private async void LoadTileImage(Image target, string path)
    {
        var isDirectory = Directory.Exists(path);
        if (isDirectory || !FilePreview.CanPreview(path))
        {
            ShowIcon(target, path, isDirectory);
            return;
        }

        var dispatcher = Dispatcher;
        BitmapSource? source = null;
        try
        {
            await DecodeGate.WaitAsync();
            try
            {
                source = await Task.Run(() => FilePreview.TryDecode(path, TileImageSide, out var bitmap)
                    ? bitmap
                    : null);
            }
            finally
            {
                DecodeGate.Release();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"预览解码失败：{ex.Message}");
        }

        _ = dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closed)
            {
                return;
            }

            if (source is not null)
            {
                target.Source = source;
            }
            else
            {
                ShowIcon(target, path, false);
            }
        }));
    }

    private void ShowIcon(Image target, string path, bool isDirectory)
    {
        // 预览里图标会铺到接近缩略图的尺寸，用 256px 大图标，别再拿 16px 小图标去放大。
        target.Source = FileIconConverter.GetLargeIcon(path, isDirectory);
        target.Stretch = Stretch.Uniform;
        target.Margin = new Thickness(22, 18, 22, 6);
    }

    // ---------- 选择 ----------

    private void ToggleSelect(string path)
    {
        if (!_selected.Remove(path))
        {
            _selected.Add(path);
        }

        RefreshSelectionVisuals();
    }

    private void SelectOnly(string path)
    {
        _selected.Clear();
        _selected.Add(path);
        RefreshSelectionVisuals();
    }

    private void ClearSelection()
    {
        if (_selected.Count == 0)
        {
            return;
        }

        _selected.Clear();
        RefreshSelectionVisuals();
    }

    private void RefreshSelectionVisuals()
    {
        foreach (var (path, card) in _tiles)
        {
            if (_selected.Contains(path))
            {
                card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            }
            else
            {
                card.BorderBrush = Brushes.Transparent;
            }
        }

        UpdateStatus();
    }

    /// <summary>按记录里的原始顺序返回选中项，粘贴和另存的顺序才稳定。</summary>
    private List<string> SelectedPaths()
    {
        if (_entry.Files is not { Count: > 0 } files)
        {
            return new List<string>();
        }

        var result = new List<string>(_selected.Count);
        foreach (var path in files)
        {
            if (_selected.Contains(path))
            {
                result.Add(path);
            }
        }

        return result;
    }

    private void UpdateStatus()
    {
        if (_selected.Count > 0)
        {
            StatusText.Text = L10n.F("gallery.selected", _selected.Count);
            return;
        }

        StatusText.Text = L10n.F("gallery.status", _shown, _entry.Files?.Count ?? 0);
    }

    // ---------- 框选 ----------

    /// <summary>点到卡片上就不插手，交给卡片自己的单击/多选逻辑。</summary>
    private static bool HitsTile(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Border { Tag: string })
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void Host_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (HitsTile(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _banding = true;
        _bandStart = e.GetPosition(HostRoot);

        Canvas.SetLeft(Band, _bandStart.X);
        Canvas.SetTop(Band, _bandStart.Y);
        Band.Width = 0;
        Band.Height = 0;
        Band.Visibility = Visibility.Visible;

        // 不按 Ctrl 时，空白处起手就清掉旧选中。
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ClearSelection();
        }

        Scroller.CaptureMouse();
        e.Handled = true;
    }

    private void Host_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_banding)
        {
            return;
        }

        var current = e.GetPosition(HostRoot);
        Canvas.SetLeft(Band, Math.Min(_bandStart.X, current.X));
        Canvas.SetTop(Band, Math.Min(_bandStart.Y, current.Y));
        Band.Width = Math.Abs(current.X - _bandStart.X);
        Band.Height = Math.Abs(current.Y - _bandStart.Y);
    }

    private void Host_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_banding)
        {
            return;
        }

        _banding = false;
        Scroller.ReleaseMouseCapture();
        Band.Visibility = Visibility.Collapsed;

        var rect = new Rect(Canvas.GetLeft(Band), Canvas.GetTop(Band), Band.Width, Band.Height);

        // 太小的拖动当作误触，不算框选。
        if (rect.Width >= 4 || rect.Height >= 4)
        {
            SelectInBand(rect);
        }

        e.Handled = true;
    }

    private void SelectInBand(Rect rect)
    {
        foreach (var (path, card) in _tiles)
        {
            Rect bounds;
            try
            {
                bounds = card.TransformToAncestor(HostRoot)
                    .TransformBounds(new Rect(card.RenderSize));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (rect.IntersectsWith(bounds))
            {
                _selected.Add(path);
            }
        }

        RefreshSelectionVisuals();
    }

    // ---------- 操作 ----------

    private void ShowCardMenu(Border card)
    {
        var path = (string)card.Tag;

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ContextMenuStyle"),
            PlacementTarget = card,
            Placement = PlacementMode.Bottom
        };

        // 图片多时，缩略图就是逐张预览的入口；非图片或文件已不存在时不显示。
        if (FilePreview.CanPreview(path) && File.Exists(path))
        {
            menu.Items.Add(CreateMenuItem(L10n.T("menu.previewImage"), () => PreviewImage(path)));
        }

        menu.Items.Add(CreateMenuItem(L10n.T("menu.paste"), PasteSelected));
        menu.Items.Add(CreateMenuItem(L10n.T("menu.open"), () => OpenPath(path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem(L10n.T("menu.saveAs"), SaveSelected));
        menu.Items.Add(CreateMenuItem(L10n.T("menu.removeFromRecord"), RemoveSelected));

        // 菜单是独立弹出层，打开期间窗口可能失焦，不能因此把自己关掉。
        _suppressAutoHide = true;
        menu.Closed += (_, _) => _suppressAutoHide = false;
        menu.IsOpen = true;
    }

    /// <summary>
    /// 在缩略图窗口之上再开一层图片预览。预览窗以本窗口为 Owner，
    /// 关闭本窗口时一起关闭；打开期间本窗口失焦也不自动退场。
    /// </summary>
    private void PreviewImage(string path)
    {
        // 先记一笔再开窗：图片窗口一激活就会让本窗口失焦，
        // 等 Show 返回后再加计数已经来不及，窗口会在那一刻被自动关掉。
        _openPreviewCount++;

        Window? window;
        try
        {
            window = _openImagePreview(path, Path.GetFileName(path), this);
        }
        catch
        {
            _openPreviewCount = Math.Max(0, _openPreviewCount - 1);
            throw;
        }

        if (window is null)
        {
            _openPreviewCount = Math.Max(0, _openPreviewCount - 1);
            return;
        }

        window.Closed += (_, _) =>
        {
            var autoClosed = window is ImageWindow { ClosedByDeactivation: true };
            _openPreviewCount = Math.Max(0, _openPreviewCount - 1);

            // 预览是被"点外面"带走的，本窗口此时也已经失焦，没有第二次 Deactivated 可等。
            // 用户主动关预览（关闭按钮/Esc）时不会走到这里，缩略图窗口继续留着方便挑下一张。
            if (autoClosed && _openPreviewCount == 0 && !IsActive &&
                !_suppressAutoHide && !Topmost && !_closed && !_closing)
            {
                RequestClose();
            }
        };
    }

    private static MenuItem CreateMenuItem(string header, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = (Style)Application.Current.FindResource("MenuItemStyle")
        };

        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>把选中的文件写回剪贴板，并切回原窗口粘贴一次。</summary>
    private void PasteSelected()
    {
        var paths = SelectedPaths();
        if (paths.Count == 0)
        {
            return;
        }

        // 文件类写回只认路径，临时构造一条记录即可，不落到历史里。
        var temp = new ClipboardEntry
        {
            Kind = EntryKind.Files,
            Files = paths
        };

        if (!ClipboardWriter.Put(temp, out var message))
        {
            StatusText.Text = message;
            return;
        }

        var target = _targetWindow;
        // 日志只记脱敏标识，不写文件名 / 路径。
        var logTag = _entry.LogTag;

        // 先收窗口再粘贴，和主面板单击一致：焦点越早交还，Ctrl+V 越容易落到目标窗口。
        Close();

        if (InputSender.IsUsableTarget(target))
        {
            Task.Run(() => InputSender.PasteInto(target, logTag));
        }
    }

    private void OpenPath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            StatusText.Text = L10n.T("gallery.missing");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Log.Info("已用系统默认方式打开");
        }
        catch (Exception ex)
        {
            Log.Error("打开文件失败", ex);
        }
    }

    private async void SaveSelected()
    {
        var paths = SelectedPaths();
        if (paths.Count == 0)
        {
            return;
        }

        // 文件夹对话框是模态的，会抢焦点；期间不能触发失焦自动关闭。
        _suppressAutoHide = true;
        bool picked;
        var folder = string.Empty;
        try
        {
            picked = SafeFile.TryPickFolder(this, out folder);
        }
        finally
        {
            _suppressAutoHide = false;
        }

        if (!picked)
        {
            return;
        }

        StatusText.Text = L10n.F("gallery.saving", paths.Count);
        var (copied, failed) = await Task.Run(() => SafeFile.CopyFiles(folder, paths));

        if (_closed)
        {
            return;
        }

        StatusText.Text = failed > 0
            ? L10n.F("gallery.savedPartial", copied, failed)
            : L10n.F("gallery.saved", copied);
    }

    /// <summary>把选中的文件从记录里移除。只改记录，绝不删源文件。</summary>
    private void RemoveSelected()
    {
        var paths = SelectedPaths();
        if (paths.Count == 0)
        {
            return;
        }

        var left = _store.RemoveFiles(_entry, paths);
        _selected.Clear();

        if (left == 0)
        {
            // 记录里已经没有文件，整条已进回收站，窗口没必要继续开着。
            Close();
            return;
        }

        ReloadTiles();
        StatusText.Text = L10n.F("gallery.removed", paths.Count);
    }

    private void ReloadTiles()
    {
        Host.Children.Clear();
        _tiles.Clear();
        _selected.Clear();
        _moreTile = null;
        _shown = 0;
        LoadNextBatch();
    }

    // ---------- 窗口 ----------

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinVisual();
    }

    private void UpdatePinVisual()
    {
        if (Topmost)
        {
            PinIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
            PinIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        }
        else
        {
            PinIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextSecondaryBrush");
            PinIcon.Fill = null;
        }
    }

    /// <summary>非置顶时，点击窗口外（窗口失活）自动退场；有选中时先保留窗口。</summary>
    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (Topmost || _closing || _closed || _suppressAutoHide || _openPreviewCount > 0)
        {
            return;
        }

        // 显示瞬间可能因主面板让位而短暂失活，200ms 内不关，避免"一闪就没"和 Close 重入。
        if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 200)
        {
            return;
        }

        RequestClose();
    }

    private void RequestClose()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (IsVisible)
            {
                Close();
            }
        }));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                // 有选中时 Esc 先清选中，再按一次才关窗口。
                if (_selected.Count > 0)
                {
                    ClearSelection();
                }
                else
                {
                    RequestClose();
                }

                e.Handled = true;
                break;

            case Key.Delete:
                if (_selected.Count > 0)
                {
                    RemoveSelected();
                    e.Handled = true;
                }

                break;
        }
    }
}
