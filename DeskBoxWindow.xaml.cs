using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskWorkbench.Models;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class DeskBoxWindow : Window
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT_WIN32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT_WIN32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT_WIN32 lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT_WIN32 lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;
    private static readonly IntPtr HWND_TOPMOST_WIN32 = new(-1);

    private const double RolledUpHeight = 38.0;
    private const double TopEdgeStripHeight = 20.0;
    private const double RightEdgeStripWidth = 12.0;
    private const double SnapThreshold = 14.0;
    private const double ExpandAnimMs = 155.0;
    private const double CollapseAnimMs = 135.0;
    private static readonly long InputThrottleTicks = (long)(Stopwatch.Frequency * 0.0055);

    private readonly MainWindow _host;
    private readonly DesktopWindowHelper _windowHelper;
    private readonly DispatcherTimer _leaveTimer;
    private readonly DispatcherTimer _folderDebounceTimer;
    private FileSystemWatcher? _folderWatcher;

    private List<FileEntry> _itemsCache = new();
    private CancellationTokenSource? _diskSearchCts;
    private int _diskSearchSeq;
    private List<FileEntry> _lastLocalSearchHits = new();
    private List<FileEntry> _lastOtherDrawerHits = new();
    private List<FileEntry> _lastDiskSearchHits = new();
    private string _lastDiskEngine = "None";
    private bool _promoIsLaunchMode;
    private bool _promoIsOpenWinSettingsMode;
    private string? _promoEverythingExe;
    private bool _isEdgeHidden;
    private bool _blurCurrentlyEnabled = true;
    private bool _isPeeking;
    private bool _isDraggingHeader;
    private System.Windows.Point _headerDragMouseStart;
    private double _headerDragWinLeftStart;
    private double _headerDragWinTopStart;
    private List<Rect>? _dragSiblingRects;
    private long _lastDragSwpTick;
    private double _pendingDragLeft;
    private double _pendingDragTop;
    private bool _hasPendingDragPos;

    private bool _isResizing;
    private long _lastResizeSwpTick;
    private double _pendingResizeL;
    private double _pendingResizeW;
    private double _pendingResizeH;
    private bool _hasPendingResize;

    private Rect _cachedWorkArea;
    private bool _hasCachedWorkArea;
    private double _cachedDpiX = 1.0;
    private double _cachedDpiY = 1.0;

    private System.Windows.Point _fileDragStartPoint;
    private bool _canStartFileDrag;
    private bool _isDraggingFilesOut;
    private bool _isModalDialogOpen;
    private bool _deferSingleSelectOnMouseUp;
    private FileEntry? _deferredClickItem;
    private bool _isApplyingBounds;
    private bool _isAnimatingBounds;
    private bool _isSlidingEdge;
    private bool _animExpanding;
    private int _animVersion;
    private int _edgeHotzoneHits;

    public DeskBoxConfig BoxConfig { get; }
    public IReadOnlyList<FileEntry> GetCachedItems() => _itemsCache;

    public DeskBoxWindow(MainWindow host, DeskBoxConfig config)
    {
        InitializeComponent();
        _host = host;
        BoxConfig = config;
        _windowHelper = new DesktopWindowHelper(this, registerHotkey: false);

        _leaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(config.AutoHideDelayMs, 0, 10000)) };
        _leaveTimer.Tick += (_, _) =>
        {
            _leaveTimer.Stop();
            TryAutoCollapseOnLeave();
        };

        _folderDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _folderDebounceTimer.Tick += (_, _) =>
        {
            _folderDebounceTimer.Stop();
            RefreshCustomFolderData();
        };

        if (config.AutoRollUpOnLeave && config.EdgeDockMode == "None")
        {
            config.IsRolledUp = true;
        }

        Title = config.Title;
        BoxTitleText.Text = config.Title;
        DaoTagText.Text = config.DaoTitlePrefix;
        BottomEdgeHintBar.ToolTip = $"{config.Title}（悬停或点击展开）";
        LeftEdgeHintBar.ToolTip = $"{config.Title}（悬停或点击展开）";
        ApplyAccentDot();
        BuildSubFilterChips();
        ApplyViewMode(save: false);
        BuildFileContextMenu();
        BuildHeaderContextMenu();
        SetupCustomFolderWatcher();
        ApplyVisualBoundsFromConfig();
        UpdateHeaderBadges();
        Deactivated += Window_Deactivated;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        BackdropHelper.ApplyWin11Acrylic(this, _host.IsDarkTheme);
        _blurCurrentlyEnabled = true;
    }

    private void SetBlurState(bool enabled)
    {
        if (_blurCurrentlyEnabled == enabled || !IsLoaded) return;
        _blurCurrentlyEnabled = enabled;
        BackdropHelper.SetBlurEnabled(this, enabled);
    }

    public bool NeedsCursorProbe =>
        (BoxConfig.EdgeDockMode is "Top" or "Right") ||
        (BoxConfig.AutoRollUpOnLeave && !BoxConfig.IsRolledUp && !_isPeeking);

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshMonitorMetrics();
        _windowHelper.Attach();
        ApplyLockState(_host.IsLayoutLocked);
        if (BoxConfig.Kind == "Folder")
        {
            RefreshCustomFolderData();
        }
    }

    public void RefreshBackdrop()
    {
        if (IsLoaded)
        {
            BackdropHelper.ApplyWin11Acrylic(this, _host.IsDarkTheme);
            _blurCurrentlyEnabled = !_isEdgeHidden;
            if (_isEdgeHidden)
            {
                BackdropHelper.SetBlurEnabled(this, false);
            }
        }
        foreach (var fe in _itemsCache) fe.RefreshThemeBindings();
    }

    public void Reanchor()
    {
        if (!_isPeeking && !_windowHelper.IsPeeking)
        {
            _windowHelper.SetDesktopLayerMode();
        }
    }

    public void ApplyLockState(bool locked)
    {
        LockGlyphText.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        UpdateResizeGrips();
    }

    private void UpdateResizeGrips()
    {
        bool canResize = !_host.IsLayoutLocked && !BoxConfig.IsRolledUp && !_isEdgeHidden && !_isAnimatingBounds;
        ResizeGripsLayer.Visibility = canResize ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResizeThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (_host.IsLayoutLocked || BoxConfig.IsRolledUp || _isEdgeHidden) return;
        StopBoundsAnimation();
        RefreshMonitorMetrics();
        _isResizing = true;
        _hasPendingResize = false;
        _lastResizeSwpTick = 0;
        _pendingResizeL = Left;
        _pendingResizeW = Width;
        _pendingResizeH = Height;
    }

    private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_host.IsLayoutLocked || BoxConfig.IsRolledUp || _isEdgeHidden) return;
        if (sender is not Thumb thumb || thumb.Tag is not string dir) return;

        var wa = GetWorkAreaDips();
        const double minW = 260.0;
        const double minH = 240.0;
        double maxW = Math.Max(360, wa.Width - 20);
        double maxH = Math.Max(300, wa.Height - 16);

        double curL = _isResizing ? _pendingResizeL : Left;
        double curW = _isResizing ? _pendingResizeW : Width;
        double curH = _isResizing ? _pendingResizeH : Height;

        double nextL = curL, nextW = curW, nextH = curH;
        if (dir.Contains('R'))
        {
            nextW = Math.Clamp(curW + e.HorizontalChange, minW, Math.Min(maxW, wa.Right - curL));
        }
        if (dir.Contains('L'))
        {
            double right = curL + curW;
            nextW = Math.Clamp(curW - e.HorizontalChange, minW, Math.Min(maxW, right - wa.Left));
            nextL = right - nextW;
        }
        if (dir.Contains('B'))
        {
            nextH = Math.Clamp(curH + e.VerticalChange, minH, Math.Min(maxH, wa.Bottom - Top));
        }

        _pendingResizeL = nextL;
        _pendingResizeW = nextW;
        _pendingResizeH = nextH;
        _hasPendingResize = true;

        long now = Stopwatch.GetTimestamp();
        if (now - _lastResizeSwpTick < InputThrottleTicks) return;
        _lastResizeSwpTick = now;

        _isApplyingBounds = true;
        try
        {
            ApplyBoundsAtomic(nextL, Top, nextW, nextH);
            _hasPendingResize = false;
        }
        finally
        {
            _isApplyingBounds = false;
        }
    }

    private void ApplyBoundsAtomic(double leftDip, double topDip, double widthDip, double heightDip, bool moveOnly = false)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            double sx = _cachedDpiX > 0.1 ? _cachedDpiX : 1.0;
            double sy = _cachedDpiY > 0.1 ? _cachedDpiY : 1.0;
            int px = (int)Math.Round(leftDip * sx);
            int py = (int)Math.Round(topDip * sy);
            int pw = Math.Max(10, (int)Math.Round(widthDip * sx));
            int ph = Math.Max(10, (int)Math.Round(heightDip * sy));
            uint flags = SWP_NOZORDER | SWP_NOACTIVATE | (moveOnly ? SWP_NOSIZE : 0u);
            SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, flags);
            return;
        }

        Left = leftDip;
        Top = topDip;
        if (!moveOnly)
        {
            Width = widthDip;
            Height = heightDip;
        }
    }

    private bool TryGetCurrentWindowRectDips(out Rect rect)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var wr))
        {
            double sx = _cachedDpiX > 0.1 ? _cachedDpiX : 1.0;
            double sy = _cachedDpiY > 0.1 ? _cachedDpiY : 1.0;
            rect = new Rect(
                wr.Left / sx,
                wr.Top / sy,
                Math.Max(10.0, (wr.Right - wr.Left) / sx),
                Math.Max(10.0, (wr.Bottom - wr.Top) / sy));
            return true;
        }
        rect = new Rect(Left, Top, Width, Height);
        return false;
    }

    private static bool CanSlideFromTop(Rect wa) => wa.Top <= SystemParameters.VirtualScreenTop + 2.0;

    private static bool CanSlideFromRight(Rect wa) =>
        wa.Right >= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 2.0;

    private void FreezeBodyLayoutForAnimation(double expandedHeightDip)
    {
        BoxContentRoot.ClipToBounds = true;
        BodyPanel.Height = Math.Max(200.0, expandedHeightDip - 36.0);
    }

    private void UnfreezeBodyLayout()
    {
        BodyPanel.Height = double.NaN;
        BoxContentRoot.ClipToBounds = false;
    }

    private void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isResizing = false;
        if (BoxConfig.IsRolledUp || _isEdgeHidden) return;
        if (_hasPendingResize)
        {
            _isApplyingBounds = true;
            try
            {
                ApplyBoundsAtomic(_pendingResizeL, Top, _pendingResizeW, _pendingResizeH);
            }
            finally
            {
                _isApplyingBounds = false;
            }
            _hasPendingResize = false;
        }
        BoxConfig.Left = Left;
        BoxConfig.Width = Width;
        if (Height >= 220) BoxConfig.Height = Height;
        _host.SaveConfigDebounced();
        if (!_isPeeking && !_windowHelper.IsPeeking) _windowHelper.EnsureDesktopBottom();
    }

    private void StopBoundsAnimation()
    {
        Interlocked.Increment(ref _animVersion);
        if (_isAnimatingBounds)
        {
            _isAnimatingBounds = false;
            _isSlidingEdge = false;
            _isApplyingBounds = false;
            UnfreezeBodyLayout();
        }
    }

    private void StartDwmBoundsAnimation(
        double fromLeft, double fromTop, double fromWidth, double fromHeight,
        double toLeft, double toTop, double toWidth, double toHeight,
        double durationMs, bool moveOnly, bool expanding, bool isSlidingEdge,
        Action? onCompleted = null, double? freezeBodyExpandedHeight = null, bool deferStartUntilRendered = false)
    {
        StopBoundsAnimation();

        var hwnd = new WindowInteropHelper(this).Handle;
        if (!IsLoaded || !IsVisible || durationMs <= 0 || hwnd == IntPtr.Zero)
        {
            _isApplyingBounds = true;
            try
            {
                Left = toLeft;
                Top = toTop;
                if (!moveOnly)
                {
                    Width = toWidth;
                    Height = toHeight;
                }
            }
            finally
            {
                _isApplyingBounds = false;
            }
            onCompleted?.Invoke();
            return;
        }

        int myVersion = Interlocked.Increment(ref _animVersion);
        double sx = _cachedDpiX > 0.1 ? _cachedDpiX : 1.0;
        double sy = _cachedDpiY > 0.1 ? _cachedDpiY : 1.0;

        int fX = (int)Math.Round(fromLeft * sx);
        int fY = (int)Math.Round(fromTop * sy);
        int fW = Math.Max(10, (int)Math.Round(fromWidth * sx));
        int fH = Math.Max(10, (int)Math.Round(fromHeight * sy));

        int tX = (int)Math.Round(toLeft * sx);
        int tY = (int)Math.Round(toTop * sy);
        int tW = Math.Max(10, (int)Math.Round(toWidth * sx));
        int tH = Math.Max(10, (int)Math.Round(toHeight * sy));

        _isAnimatingBounds = true;
        _isApplyingBounds = true;
        _isSlidingEdge = isSlidingEdge;
        _animExpanding = expanding;

        if (!moveOnly && freezeBodyExpandedHeight.HasValue)
        {
            FreezeBodyLayoutForAnimation(freezeBodyExpandedHeight.Value);
        }

        uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS | (moveOnly ? SWP_NOSIZE : 0u);
        uint topmostFlags = SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_ASYNCWINDOWPOS | (moveOnly ? SWP_NOSIZE : 0u);

        void LaunchThread()
        {
            if (Volatile.Read(ref _animVersion) != myVersion) return;

            var thread = new Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                bool firstFrame = true;
                while (Volatile.Read(ref _animVersion) == myVersion)
                {
                    if (DwmFlush() != 0) Thread.Sleep(8);
                    if (Volatile.Read(ref _animVersion) != myVersion) return;

                    double p = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
                    double ease = 1.0 - Math.Pow(1.0 - p, 3.0);

                    int curX = (int)Math.Round(fX + (tX - fX) * ease);
                    int curY = (int)Math.Round(fY + (tY - fY) * ease);
                    int curW = moveOnly ? 0 : Math.Max(10, (int)Math.Round(fW + (tW - fW) * ease));
                    int curH = moveOnly ? 0 : Math.Max(10, (int)Math.Round(fH + (tH - fH) * ease));

                    if (firstFrame && expanding && isSlidingEdge)
                    {
                        SetWindowPos(hwnd, HWND_TOPMOST_WIN32, curX, curY, curW, curH, topmostFlags);
                        firstFrame = false;
                    }
                    else
                    {
                        SetWindowPos(hwnd, IntPtr.Zero, curX, curY, curW, curH, flags);
                    }
                    if (p >= 1.0) break;
                }

                if (Volatile.Read(ref _animVersion) != myVersion) return;

                Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                {
                    if (Volatile.Read(ref _animVersion) != myVersion) return;

                    ApplyBoundsAtomic(toLeft, toTop, toWidth, toHeight, moveOnly);
                    if (expanding && isSlidingEdge)
                    {
                        _windowHelper.EnsureTopmostIfPeeking();
                    }
                    Left = toLeft;
                    Top = toTop;
                    if (!moveOnly)
                    {
                        Width = toWidth;
                        Height = toHeight;
                    }
                    UnfreezeBodyLayout();
                    _isAnimatingBounds = false;
                    _isSlidingEdge = false;
                    _isApplyingBounds = false;
                    onCompleted?.Invoke();
                });
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            thread.Start();
        }

        if (deferStartUntilRendered)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Render, LaunchThread);
        }
        else
        {
            LaunchThread();
        }
    }

    public void SetPeekState(bool peeking)
    {
        _isPeeking = peeking;
        _leaveTimer.Stop();

        if (peeking)
        {
            if (_isEdgeHidden || BoxConfig.IsRolledUp)
            {
                ExpandTemporarilyForPeek();
            }
            RootGlass.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 196, 81));
            _windowHelper.SetPeekTopmostMode();
        }
        else
        {
            RootGlass.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            _windowHelper.SetDesktopLayerMode();
            if (BoxConfig.EdgeDockMode is "Top" or "Right")
            {
                DockToEdgeHidden();
            }
            else if (BoxConfig.AutoRollUpOnLeave || BoxConfig.IsRolledUp)
            {
                ApplyRollUpState(true, save: false);
            }
        }
    }

    public void ApplyPresetLayoutFromConfig()
    {
        _isEdgeHidden = false;
        ApplyVisualBoundsFromConfig();
        UpdateHeaderBadges();
        ApplyLockState(_host.IsLayoutLocked);
        if (!_isPeeking && !_windowHelper.IsPeeking) _windowHelper.EnsureDesktopBottom();
    }

    public void UpdateData(List<FileEntry> entries)
    {
        _itemsCache = entries;
        CountBadgeText.Text = entries.Count.ToString();
        EdgeStripCountText.Text = $"({entries.Count})";
        EdgeDockStrip.ToolTip = $"{BoxConfig.Title} · {entries.Count} 项（悬停或点击展开）";
        UpdateContextualActionButton();
        ApplyFilter();
    }

    private void ApplyAccentDot()
    {
        try
        {
            var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(BoxConfig.AccentHex);
            AccentDot.Background = new SolidColorBrush(c);
            EdgeStripAccentBar.Background = new SolidColorBrush(c);
            EdgeDockStrip.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(148, c.R, c.G, c.B));
            EdgeStripHandle.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(235, 255, 255, 255));
        }
        catch { }
    }

    private void UpdateHeaderBadges()
    {
        BoxTitleText.Text = BoxConfig.Title;
        EdgeStripTitleText.Text = BoxConfig.Title;
        if (BoxConfig.EdgeDockMode == "Top")
        {
            AutoRollBtn.Content = "顶边隐藏";
            AutoRollBtn.ToolTip = "当前：贴屏幕顶边自动隐藏（点击切换为离开折叠）";
        }
        else if (BoxConfig.EdgeDockMode == "Right")
        {
            AutoRollBtn.Content = "侧边隐藏";
            AutoRollBtn.ToolTip = "当前：贴屏幕右边自动隐藏（点击切换为离开折叠）";
        }
        else if (BoxConfig.AutoRollUpOnLeave)
        {
            AutoRollBtn.Content = "自动隐藏";
            AutoRollBtn.ToolTip = "当前：鼠标离开自动折叠（点击切换为固定显示）";
        }
        else
        {
            AutoRollBtn.Content = "固定显示";
            AutoRollBtn.ToolTip = "当前：固定展开不自动收起（点击开启离开自动隐藏）";
        }

        RollToggleBtn.Content = BoxConfig.IsRolledUp ? "\uE70D" : "\uE70E";
    }

    private void RefreshMonitorMetrics()
    {
        try
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                var toDev = src.CompositionTarget.TransformToDevice;
                if (toDev.M11 > 0.1) _cachedDpiX = toDev.M11;
                if (toDev.M22 > 0.1) _cachedDpiY = toDev.M22;

                var hwnd = new WindowInteropHelper(this).Handle;
                var scr = hwnd != IntPtr.Zero
                    ? System.Windows.Forms.Screen.FromHandle(hwnd)
                    : System.Windows.Forms.Screen.PrimaryScreen;
                if (scr != null)
                {
                    var wa = scr.WorkingArea;
                    var fromDev = src.CompositionTarget.TransformFromDevice;
                    var tl = fromDev.Transform(new System.Windows.Point(wa.Left, wa.Top));
                    var br = fromDev.Transform(new System.Windows.Point(wa.Right, wa.Bottom));
                    _cachedWorkArea = new Rect(tl, br);
                    _hasCachedWorkArea = true;
                    return;
                }
            }
        }
        catch { }
        _cachedWorkArea = _host.GetCurrentWorkAreaDips();
        _hasCachedWorkArea = true;
    }

    private Rect GetWorkAreaDips()
    {
        if (!_hasCachedWorkArea) RefreshMonitorMetrics();
        return _cachedWorkArea;
    }

    private void ApplyVisualBoundsFromConfig()
    {
        StopBoundsAnimation();
        RefreshMonitorMetrics();
        _isApplyingBounds = true;
        try
        {
            var wa = GetWorkAreaDips();
            BoxConfig.Width = Math.Clamp(BoxConfig.Width, 260, Math.Max(340, wa.Width - 60));
            BoxConfig.Height = Math.Clamp(BoxConfig.Height, 260, Math.Max(360, wa.Height - 24));
            BoxConfig.Left = Math.Clamp(BoxConfig.Left, wa.Left, Math.Max(wa.Left, wa.Right - BoxConfig.Width));
            BoxConfig.Top = Math.Clamp(BoxConfig.Top, wa.Top, Math.Max(wa.Top, wa.Bottom - RolledUpHeight));

            if (BoxConfig.EdgeDockMode is "Top" or "Right" && !_isPeeking)
            {
                DockToEdgeHidden(animate: false);
                return;
            }

            _isEdgeHidden = false;
            SetBlurState(true);
            EdgeDockStrip.Visibility = Visibility.Collapsed;
            BoxContentRoot.Visibility = Visibility.Visible;

            Left = BoxConfig.Left;
            Top = BoxConfig.Top;
            Width = BoxConfig.Width;

            if (BoxConfig.IsRolledUp)
            {
                BodyPanel.Visibility = Visibility.Collapsed;
                HeaderDivider.Visibility = Visibility.Collapsed;
                MinHeight = RolledUpHeight;
                Height = RolledUpHeight;
                SyncCursorProbeTimer();
            }
            else
            {
                BodyPanel.Visibility = Visibility.Visible;
                BodyPanel.Opacity = 1.0;
                HeaderDivider.Visibility = Visibility.Visible;
                MinHeight = 240;
                double maxH = Math.Max(260, wa.Bottom - Top - 8);
                Height = Math.Min(BoxConfig.Height, maxH);
                SyncCursorProbeTimer();
            }
            UpdateResizeGrips();
        }
        finally
        {
            _isApplyingBounds = false;
        }
    }

    private void ExpandTemporarilyForPeek()
    {
        StopBoundsAnimation();
        _isApplyingBounds = true;
        try
        {
            var wa = GetWorkAreaDips();
            _isEdgeHidden = false;
            SetBlurState(true);
            EdgeDockStrip.Visibility = Visibility.Collapsed;
            BoxContentRoot.Visibility = Visibility.Visible;
            BodyPanel.Visibility = Visibility.Visible;
            BodyPanel.Opacity = 1.0;
            HeaderDivider.Visibility = Visibility.Visible;
            MinWidth = 260;
            MinHeight = 240;
            Width = BoxConfig.Width;
            Left = Math.Clamp(BoxConfig.Left, wa.Left, Math.Max(wa.Left, wa.Right - BoxConfig.Width));
            Top = Math.Clamp(BoxConfig.Top, wa.Top, Math.Max(wa.Top, wa.Bottom - 260));
            Height = Math.Min(BoxConfig.Height, Math.Max(260, wa.Bottom - Top - 8));
            UpdateEdgeHintBars();
            UpdateResizeGrips();
        }
        finally
        {
            _isApplyingBounds = false;
        }
    }

    private void UpdateEdgeHintBars()
    {
        if (_isEdgeHidden && _host.ShowEdgeHintGlow && BoxConfig.EdgeDockMode == "Top")
        {
            BottomEdgeHintBar.Visibility = Visibility.Visible;
            LeftEdgeHintBar.Visibility = Visibility.Collapsed;
        }
        else if (_isEdgeHidden && _host.ShowEdgeHintGlow && BoxConfig.EdgeDockMode == "Right")
        {
            LeftEdgeHintBar.Visibility = Visibility.Visible;
            BottomEdgeHintBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            BottomEdgeHintBar.Visibility = Visibility.Collapsed;
            LeftEdgeHintBar.Visibility = Visibility.Collapsed;
        }
    }

    public void RefreshEdgeHintVisibility()
    {
        UpdateEdgeHintBars();
        if (_isEdgeHidden && BoxConfig.EdgeDockMode is "Top" or "Right")
        {
            DockToEdgeHidden(animate: false);
        }
    }

    private void ApplyRollUpState(bool rollUp, bool save)
    {
        if (BoxConfig.EdgeDockMode is "Top" or "Right")
        {
            if (rollUp) DockToEdgeHidden(animate: true);
            else UnrollFromEdge();
            return;
        }

        var wa = GetWorkAreaDips();
        if (!rollUp)
        {
            BoxConfig.IsRolledUp = false;
            BodyPanel.Visibility = Visibility.Visible;
            HeaderDivider.Visibility = Visibility.Visible;
            MinHeight = RolledUpHeight;
            double maxH = Math.Max(260, wa.Bottom - Top - 8);
            double targetH = Math.Min(BoxConfig.Height, maxH);
            UpdateHeaderBadges();
            UpdateResizeGrips();

            TryGetCurrentWindowRectDips(out var live);
            StartDwmBoundsAnimation(live.Left, live.Top, live.Width, live.Height, Left, Top, Width, targetH,
                ExpandAnimMs, moveOnly: false, expanding: true, isSlidingEdge: false,
                onCompleted: () =>
                {
                    MinHeight = 240;
                    UpdateResizeGrips();
                },
                freezeBodyExpandedHeight: targetH);
        }
        else
        {
            double currentExpandedH = Height >= 220 ? Height : BoxConfig.Height;
            if (!BoxConfig.IsRolledUp && !_isAnimatingBounds && Height >= 220)
            {
                BoxConfig.Height = Height;
            }
            BoxConfig.IsRolledUp = true;
            MinHeight = RolledUpHeight;
            UpdateHeaderBadges();
            ResizeGripsLayer.Visibility = Visibility.Collapsed;

            TryGetCurrentWindowRectDips(out var live);
            StartDwmBoundsAnimation(live.Left, live.Top, live.Width, live.Height, Left, Top, Width, RolledUpHeight,
                CollapseAnimMs, moveOnly: false, expanding: false, isSlidingEdge: false,
                onCompleted: () =>
                {
                    if (BoxConfig.IsRolledUp)
                    {
                        BodyPanel.Visibility = Visibility.Collapsed;
                        HeaderDivider.Visibility = Visibility.Collapsed;
                        UpdateResizeGrips();
                    }
                },
                freezeBodyExpandedHeight: currentExpandedH);
        }

        SyncCursorProbeTimer();
        if (save) _host.SaveConfigDebounced();
    }

    private void ParkOffScreenHidden(double parkLeft, double parkTop, double parkW, double parkH)
    {
        _isApplyingBounds = true;
        try
        {
            EdgeDockStrip.Visibility = Visibility.Collapsed;
            BoxContentRoot.Visibility = Visibility.Visible;
            BodyPanel.Visibility = Visibility.Visible;
            HeaderDivider.Visibility = Visibility.Visible;
            MinWidth = 260;
            MinHeight = 240;
            Width = parkW;
            Height = parkH;
            Left = parkLeft;
            Top = parkTop;
            ApplyBoundsAtomic(parkLeft, parkTop, parkW, parkH);
            UpdateResizeGrips();
        }
        finally
        {
            _isApplyingBounds = false;
        }
    }

    private bool HasActiveSearchQuery => !string.IsNullOrWhiteSpace(SearchBox?.Text);

    private void DockToEdgeHidden(bool animate = true)
    {
        if (SearchBox?.IsFocused == true) Keyboard.ClearFocus();
        var wa = GetWorkAreaDips();
        if (!_isEdgeHidden && !_isAnimatingBounds && Height >= 220)
        {
            BoxConfig.Height = Height;
            BoxConfig.Width = Width;
        }

        _isEdgeHidden = true;
        ResizeGripsLayer.Visibility = Visibility.Collapsed;
        EdgeDockStrip.Visibility = Visibility.Collapsed;

        double fullW = BoxConfig.Width;
        double fullH = Math.Min(BoxConfig.Height, Math.Max(260, wa.Height - 12));
        bool canSlideTop = BoxConfig.EdgeDockMode == "Top" && CanSlideFromTop(wa);
        bool canSlideRight = BoxConfig.EdgeDockMode == "Right" && CanSlideFromRight(wa);

        if (canSlideTop || canSlideRight)
        {
            bool showGlow = _host.ShowEdgeHintGlow;
            double parkLeft = canSlideTop
                ? Math.Clamp(BoxConfig.Left, wa.Left, Math.Max(wa.Left, wa.Right - fullW))
                : (showGlow ? wa.Right - 3 : wa.Right + 6);
            double parkTop = canSlideTop
                ? (showGlow ? wa.Top - fullH + 3 : wa.Top - fullH - 6)
                : Math.Clamp(BoxConfig.Top, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - fullH - 8));

            UpdateEdgeHintBars();

            if (!animate || !IsLoaded || !IsVisible)
            {
                StopBoundsAnimation();
                ParkOffScreenHidden(parkLeft, parkTop, fullW, fullH);
                UpdateEdgeHintBars();
                SetBlurState(false);
                if (!_isPeeking) _windowHelper.SetDesktopLayerMode(showWindow: false);
                SyncLeaveTimerInterval();
                SyncCursorProbeTimer();
                return;
            }

            // Pure 165Hz zero-reallocation slide off-screen (optionally keeping 3px Cyber-Jade/Gold hint line)
            TryGetCurrentWindowRectDips(out var live);
            double slideLeft = canSlideTop ? live.Left : (showGlow ? wa.Right - 3 : wa.Right + 6);
            double slideTop = canSlideTop ? (showGlow ? wa.Top - live.Height + 3 : wa.Top - live.Height - 6) : live.Top;

            StartDwmBoundsAnimation(live.Left, live.Top, live.Width, live.Height,
                slideLeft, slideTop, live.Width, live.Height,
                CollapseAnimMs, moveOnly: true, expanding: false, isSlidingEdge: true,
                onCompleted: () =>
                {
                    if (_isEdgeHidden)
                    {
                        UpdateEdgeHintBars();
                        UpdateResizeGrips();
                        SetBlurState(false);
                        if (!_isPeeking) _windowHelper.SetDesktopLayerMode(showWindow: false);
                        _host.NotifyDrawerHiddenForTrim();
                    }
                });
        }
        else
        {
            // Multi-monitor inner edge fallback: hide cleanly without leaving a colored strip
            StopBoundsAnimation();
            UpdateEdgeHintBars();
            SetBlurState(false);
            if (!_isPeeking) _windowHelper.SetDesktopLayerMode(showWindow: false);
            Visibility = Visibility.Hidden;
            UpdateResizeGrips();
        }

        SyncLeaveTimerInterval();
        SyncCursorProbeTimer();
    }

    public void SetAutoHideDelayMs(int delayMs)
    {
        BoxConfig.AutoHideDelayMs = Math.Clamp(delayMs, 0, 10000);
        SyncLeaveTimerInterval();
    }

    private void SyncLeaveTimerInterval()
    {
        var delayMs = Math.Clamp(BoxConfig.AutoHideDelayMs, 0, 10000);
        _leaveTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(delayMs, 10));
    }

    private void SyncCursorProbeTimer()
    {
        _host.SyncSharedEdgeProbeTimer();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (SearchBox.IsFocused)
        {
            Keyboard.ClearFocus();
        }
        if (!_isPeeking && !IsCursorInsideWindowBounds(5.0))
        {
            ScheduleOrRunAutoCollapse(ignoreSearchQuery: true);
        }
    }

    private void ScheduleOrRunAutoCollapse(bool ignoreSearchQuery = false)
    {
        if (_isModalDialogOpen || _isPeeking || _isDraggingHeader || _isDraggingFilesOut || _isResizing) return;
        if (_isAnimatingBounds && _animExpanding) return;
        if (!ignoreSearchQuery && HasActiveSearchQuery) return;
        if (FileListBox.ContextMenu?.IsOpen == true || HeaderBar.ContextMenu?.IsOpen == true) return;

        bool canCollapse =
            (BoxConfig.EdgeDockMode is "Top" or "Right" && !_isEdgeHidden) ||
            (BoxConfig.AutoRollUpOnLeave && !BoxConfig.IsRolledUp);
        if (!canCollapse) return;

        if (BoxConfig.AutoHideDelayMs <= 0)
        {
            _leaveTimer.Stop();
            TryAutoCollapseOnLeave();
        }
        else if (!_leaveTimer.IsEnabled)
        {
            SyncLeaveTimerInterval();
            _leaveTimer.Start();
        }
    }

    private void UnrollFromEdge()
    {
        if (!_isEdgeHidden) return;

        bool wasMidCollapseSlide = _isAnimatingBounds && _isSlidingEdge && !_animExpanding;
        var wa = GetWorkAreaDips();
        _isEdgeHidden = false;
        SetBlurState(true);
        UpdateEdgeHintBars();
        _leaveTimer.Stop();
        _edgeHotzoneHits = 0;

        double targetW = BoxConfig.Width;
        double targetLeft, targetTop, targetH;
        if (BoxConfig.EdgeDockMode == "Top")
        {
            targetLeft = Math.Clamp(BoxConfig.Left, wa.Left, Math.Max(wa.Left, wa.Right - targetW));
            targetTop = wa.Top + 4;
            targetH = Math.Min(BoxConfig.Height, Math.Max(260, wa.Bottom - targetTop - 8));
        }
        else
        {
            targetLeft = wa.Right - targetW - 8;
            targetTop = Math.Clamp(BoxConfig.Top, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - 260));
            targetH = Math.Min(BoxConfig.Height, Math.Max(260, wa.Bottom - targetTop - 8));
        }

        // True 165Hz zero-reallocation slide-in (SWP_NOSIZE) when edge is on outer desktop boundary
        bool canSlideTop = BoxConfig.EdgeDockMode == "Top" && CanSlideFromTop(wa);
        bool canSlideRight = BoxConfig.EdgeDockMode == "Right" && CanSlideFromRight(wa);

        if (!IsVisible)
        {
            Visibility = Visibility.Visible;
        }

        // Lift drawer above normal apps (browser/chat/editor) without stealing active window focus
        if (!_isPeeking)
        {
            _windowHelper.SetHoverTopmostMode();
        }

        if (canSlideTop || canSlideRight)
        {
            double startLeft = canSlideTop ? targetLeft : (wa.Right + 6);
            double startTop = canSlideTop ? (wa.Top - targetH - 6) : targetTop;
            bool needPrep = true;

            if (TryGetCurrentWindowRectDips(out var live)
                && BoxContentRoot.Visibility == Visibility.Visible
                && EdgeDockStrip.Visibility == Visibility.Collapsed
                && Math.Abs(live.Width - targetW) <= 2.0
                && Math.Abs(live.Height - targetH) <= 2.0)
            {
                // Already parked off-screen at full size (or mid-collapse): slide straight in on frame 0
                startLeft = live.Left;
                startTop = live.Top;
                targetW = live.Width;
                targetH = live.Height;
                needPrep = false;
            }
            else if (wasMidCollapseSlide && TryGetCurrentWindowRectDips(out var liveMid))
            {
                startLeft = liveMid.Left;
                startTop = liveMid.Top;
                targetW = liveMid.Width;
                targetH = liveMid.Height;
                needPrep = false;
            }

            if (needPrep)
            {
                StopBoundsAnimation();
                _isApplyingBounds = true;
                try
                {
                    EdgeDockStrip.Visibility = Visibility.Collapsed;
                    BoxContentRoot.Visibility = Visibility.Visible;
                    BodyPanel.Visibility = Visibility.Visible;
                    HeaderDivider.Visibility = Visibility.Visible;
                    MinWidth = 260;
                    MinHeight = 240;
                    Width = targetW;
                    Height = targetH;
                    Left = startLeft;
                    Top = startTop;
                    ApplyBoundsAtomic(startLeft, startTop, targetW, targetH);
                    UpdateLayout();
                }
                finally
                {
                    _isApplyingBounds = false;
                }
            }

            StartDwmBoundsAnimation(
                startLeft, startTop, targetW, targetH,
                targetLeft, targetTop, targetW, targetH,
                ExpandAnimMs, moveOnly: true, expanding: true, isSlidingEdge: true,
                onCompleted: () =>
                {
                    if (!_isEdgeHidden) _windowHelper.EnsureTopmostIfPeeking();
                    UpdateResizeGrips();
                },
                deferStartUntilRendered: needPrep);
        }
        else
        {
            _isApplyingBounds = true;
            try
            {
                EdgeDockStrip.Visibility = Visibility.Collapsed;
                BoxContentRoot.Visibility = Visibility.Visible;
                BodyPanel.Visibility = Visibility.Visible;
                HeaderDivider.Visibility = Visibility.Visible;
                MinWidth = 260;
                MinHeight = 240;
                Left = targetLeft;
                Top = targetTop;
                Width = targetW;
                Height = targetH;
                ApplyBoundsAtomic(targetLeft, targetTop, targetW, targetH);
            }
            finally
            {
                _isApplyingBounds = false;
            }
            if (!_isEdgeHidden) _windowHelper.EnsureTopmostIfPeeking();
            UpdateResizeGrips();
        }

        SyncCursorProbeTimer();
    }

    private bool TryGetCursorDips(out System.Windows.Point pt)
    {
        pt = default;
        if (!GetCursorPos(out var raw)) return false;
        double sx = _cachedDpiX > 0.1 ? _cachedDpiX : 1.0;
        double sy = _cachedDpiY > 0.1 ? _cachedDpiY : 1.0;
        pt = new System.Windows.Point(raw.X / sx, raw.Y / sy);
        return true;
    }

    private bool IsCursorInsideWindowBounds(double pad = 8.0)
    {
        if (!GetCursorPos(out var raw)) return IsMouseOver;
        return IsRawPointInsideWindowBounds(raw.X, raw.Y, pad);
    }

    private bool IsRawPointInsideWindowBounds(int rawX, int rawY, double pad = 8.0)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var wr))
        {
            int pxPad = (int)Math.Ceiling(pad * Math.Max(_cachedDpiX, 1.0));
            return rawX >= wr.Left - pxPad && rawX <= wr.Right + pxPad &&
                   rawY >= wr.Top - pxPad && rawY <= wr.Bottom + pxPad;
        }
        double sx = _cachedDpiX > 0.1 ? _cachedDpiX : 1.0;
        double sy = _cachedDpiY > 0.1 ? _cachedDpiY : 1.0;
        double px = rawX / sx;
        double py = rawY / sy;
        return px >= Left - pad && px <= Left + Width + pad &&
               py >= Top - pad && py <= Top + Height + pad;
    }

    public void ProbeCursorTick(int rawX, int rawY, ref bool? fullscreenCache)
    {
        if (_isModalDialogOpen || (!IsVisible && !_isEdgeHidden) || _isPeeking || _isDraggingHeader || _isDraggingFilesOut) return;

        bool isEdgeMode = BoxConfig.EdgeDockMode is "Top" or "Right";
        bool isRollUpExpanded = !isEdgeMode && BoxConfig.AutoRollUpOnLeave && !BoxConfig.IsRolledUp;

        if (!isEdgeMode && !isRollUpExpanded) return;

        if (isEdgeMode && _isEdgeHidden)
        {
            double sx = _cachedDpiX > 0.1 ? _cachedDpiX : 1.0;
            double sy = _cachedDpiY > 0.1 ? _cachedDpiY : 1.0;
            double px = rawX / sx;
            double py = rawY / sy;
            var wa = GetWorkAreaDips();

            double hotW = BoxConfig.Width;
            double hotH = Math.Min(BoxConfig.Height, Math.Max(260, wa.Height - 12));
            double hotLeft = Math.Clamp(BoxConfig.Left, wa.Left, Math.Max(wa.Left, wa.Right - hotW));
            double hotTop = Math.Clamp(BoxConfig.Top, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - hotH - 8));

            // Hotzone-first short-circuit: zero Win32 fullscreen queries unless cursor is actually at edge!
            bool hitHotzone = BoxConfig.EdgeDockMode == "Top"
                ? (py <= wa.Top + 6 && px >= hotLeft - 6 && px <= hotLeft + hotW + 6)
                : (px >= wa.Right - 6 && py >= hotTop - 6 && py <= hotTop + hotH + 6);

            if (!hitHotzone)
            {
                _edgeHotzoneHits = 0;
                return;
            }

            // Lazy single check shared across all boxes in this tick
            fullscreenCache ??= NativeDesktopService.IsForegroundWindowFullscreen();
            if (fullscreenCache == true)
            {
                _edgeHotzoneHits = 0;
                return;
            }

            // Do not silently unroll behind maximized Chrome/Edge/Word tabs
            if (!NativeDesktopService.IsPointOnDesktopOrWindow(rawX, rawY, new WindowInteropHelper(this).Handle))
            {
                _edgeHotzoneHits = 0;
                return;
            }

            _edgeHotzoneHits++;
            if (_edgeHotzoneHits >= 2)
            {
                _edgeHotzoneHits = 0;
                UnrollFromEdge();
            }
        }
        else
        {
            if (HasActiveSearchQuery || FileListBox.ContextMenu?.IsOpen == true || HeaderBar.ContextMenu?.IsOpen == true)
            {
                _leaveTimer.Stop();
                return;
            }

            if (IsRawPointInsideWindowBounds(rawX, rawY, 5.0))
            {
                _leaveTimer.Stop();
            }
            else
            {
                ScheduleOrRunAutoCollapse();
            }
        }
    }

    /// <summary>
    /// Gently slides the drawer open once after first-run onboarding so new users immediately see where it lives,
    /// then naturally collapses back after 3.5s unless the user moves their mouse into it.
    /// </summary>
    public void ShowWelcomePeekOnce()
    {
        if (_isEdgeHidden)
        {
            UnrollFromEdge();
        }
        else if (BoxConfig.IsRolledUp)
        {
            ApplyRollUpState(false, save: false);
        }
        var oldInterval = _leaveTimer.Interval;
        _leaveTimer.Stop();
        _leaveTimer.Interval = TimeSpan.FromMilliseconds(5500);
        _leaveTimer.Start();
        var restore = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5700) };
        restore.Tick += (_, _) =>
        {
            restore.Stop();
            if (!_leaveTimer.IsEnabled) SyncLeaveTimerInterval();
            else _leaveTimer.Interval = oldInterval;
        };
        restore.Start();
    }

    private void EdgeDockStrip_MouseDown(object sender, MouseButtonEventArgs e) => UnrollFromEdge();

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _leaveTimer.Stop();
        if (_isEdgeHidden)
        {
            UnrollFromEdge();
        }
        else if (BoxConfig.IsRolledUp && BoxConfig.AutoRollUpOnLeave)
        {
            ApplyRollUpState(false, save: false);
        }
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ScheduleOrRunAutoCollapse();
    }

    private void TryAutoCollapseOnLeave()
    {
        if (_isModalDialogOpen || IsMouseOver || IsCursorInsideWindowBounds(6.0) || _isPeeking || _isDraggingHeader || _isDraggingFilesOut) return;
        if (HasActiveSearchQuery && IsActive) return;
        if (FileListBox.ContextMenu?.IsOpen == true || HeaderBar.ContextMenu?.IsOpen == true) return;

        if (BoxConfig.EdgeDockMode is "Top" or "Right")
        {
            DockToEdgeHidden();
        }
        else if (BoxConfig.AutoRollUpOnLeave && !BoxConfig.IsRolledUp)
        {
            ApplyRollUpState(true, save: false);
        }
    }

    // === Header Drag with Magnetic Snapping ===

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (SearchBox.IsFocused) Keyboard.ClearFocus();
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;

        if (e.ClickCount == 2)
        {
            if (BoxConfig.EdgeDockMode is "Top" or "Right")
            {
                BoxConfig.EdgeDockMode = "None";
                ApplyRollUpState(false, save: true);
            }
            else
            {
                bool targetRoll = !BoxConfig.IsRolledUp;
                BoxConfig.AutoRollUpOnLeave = targetRoll;
                ApplyRollUpState(targetRoll, save: true);
            }
            UpdateHeaderBadges();
            e.Handled = true;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            if (_host.IsLayoutLocked)
            {
                FooterHint.Text = "布局已锁定（右键标题栏或托盘可解锁）";
                return;
            }

            StopBoundsAnimation();
            RefreshMonitorMetrics();
            _isDraggingHeader = true;
            _dragSiblingRects = new List<Rect>(_host.GetSiblingBoxRects(this));
            _lastDragSwpTick = 0;
            _hasPendingDragPos = false;
            GetCursorPos(out var startRaw);
            _headerDragMouseStart = new System.Windows.Point(startRaw.X, startRaw.Y);
            _headerDragWinLeftStart = Left;
            _headerDragWinTopStart = Top;
            HeaderBar.CaptureMouse();
            e.Handled = true;
        }
    }

    private void Header_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingHeader || e.LeftButton != MouseButtonState.Pressed) return;
        if (!GetCursorPos(out var curRaw)) return;

        double sx = _cachedDpiX > 0.1 ? _cachedDpiX : 1.0;
        double sy = _cachedDpiY > 0.1 ? _cachedDpiY : 1.0;
        double dx = (curRaw.X - _headerDragMouseStart.X) / sx;
        double dy = (curRaw.Y - _headerDragMouseStart.Y) / sy;

        double rawL = _headerDragWinLeftStart + dx;
        double rawT = _headerDragWinTopStart + dy;

        var (snappedL, snappedT) = ComputeMagneticSnap(rawL, rawT, Width, Height);
        _pendingDragLeft = snappedL;
        _pendingDragTop = snappedT;
        _hasPendingDragPos = true;

        long now = Stopwatch.GetTimestamp();
        if (now - _lastDragSwpTick < InputThrottleTicks) return;
        _lastDragSwpTick = now;

        _isApplyingBounds = true;
        ApplyBoundsAtomic(snappedL, snappedT, Width, Height, moveOnly: true);
        _isApplyingBounds = false;
        _hasPendingDragPos = false;
    }

    private void Header_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingHeader) return;
        _isDraggingHeader = false;
        HeaderBar.ReleaseMouseCapture();

        if (_hasPendingDragPos)
        {
            _isApplyingBounds = true;
            ApplyBoundsAtomic(_pendingDragLeft, _pendingDragTop, Width, Height, moveOnly: true);
            _isApplyingBounds = false;
            _hasPendingDragPos = false;
        }
        _dragSiblingRects = null;

        BoxConfig.Left = Left;
        BoxConfig.Top = Top;

        // If user dragged a Top/Right edge-docked drawer away from that edge, detach edge-docking cleanly
        var wa = GetWorkAreaDips();
        if (BoxConfig.EdgeDockMode == "Top" && Top > wa.Top + 48)
        {
            BoxConfig.EdgeDockMode = "None";
            UpdateHeaderBadges();
            SyncCursorProbeTimer();
        }
        else if (BoxConfig.EdgeDockMode == "Right" && (Left + Width) < wa.Right - 48)
        {
            BoxConfig.EdgeDockMode = "None";
            UpdateHeaderBadges();
            SyncCursorProbeTimer();
        }

        _host.SaveConfigDebounced();
        if (!_isPeeking && !_windowHelper.IsPeeking) _windowHelper.EnsureDesktopBottom();
    }

    private (double Left, double Top) ComputeMagneticSnap(double l, double t, double w, double h)
    {
        var wa = GetWorkAreaDips();
        double bestL = l;
        double bestT = t;
        double minDx = SnapThreshold + 1;
        double minDy = SnapThreshold + 1;

        void TryX(double targetL)
        {
            double d = Math.Abs(l - targetL);
            if (d < minDx) { minDx = d; bestL = targetL; }
        }
        void TryY(double targetT)
        {
            double d = Math.Abs(t - targetT);
            if (d < minDy) { minDy = d; bestT = targetT; }
        }

        // Screen edges
        TryX(wa.Left + 8);
        TryX(wa.Right - w - 8);
        TryY(wa.Top + 6);
        TryY(wa.Bottom - h - 8);

        // Sibling boxes magnetic alignment (use cached list during active drag)
        var siblings = _dragSiblingRects ?? _host.GetSiblingBoxRects(this);
        foreach (var other in siblings)
        {
            TryX(other.Left);
            TryX(other.Right - w);
            TryX(other.Right + 10);
            TryX(other.Left - w - 10);

            TryY(other.Top);
            TryY(other.Bottom - h);
            TryY(other.Bottom + 10);
            TryY(other.Top - h - 10);
        }

        bestL = Math.Clamp(bestL, wa.Left, Math.Max(wa.Left, wa.Right - w));
        bestT = Math.Clamp(bestT, wa.Top, Math.Max(wa.Top, wa.Bottom - RolledUpHeight));
        return (bestL, bestT);
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded || _isApplyingBounds || _isEdgeHidden) return;
        BoxConfig.Width = Width;
        if (!BoxConfig.IsRolledUp && Height >= 220)
        {
            BoxConfig.Height = Height;
        }
        _host.SaveConfigDebounced();
    }

    // === Header Buttons & Unified Context Menu ===

    private void AutoRollBtn_Click(object sender, RoutedEventArgs e)
    {
        if (BoxConfig.EdgeDockMode is "Top" or "Right")
        {
            BoxConfig.EdgeDockMode = "None";
            BoxConfig.AutoRollUpOnLeave = true;
            UnrollFromEdge();
        }
        else
        {
            BoxConfig.AutoRollUpOnLeave = !BoxConfig.AutoRollUpOnLeave;
            if (!BoxConfig.AutoRollUpOnLeave && BoxConfig.IsRolledUp)
            {
                ApplyRollUpState(false, save: false);
            }
        }
        UpdateHeaderBadges();
        _host.SaveConfigDebounced();
    }

    private void RollToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isEdgeHidden)
        {
            UnrollFromEdge();
            return;
        }
        ApplyRollUpState(!BoxConfig.IsRolledUp, save: true);
    }

    private void MenuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SearchBox.IsFocused) Keyboard.ClearFocus();
        BuildHeaderContextMenu();
        if (HeaderBar.ContextMenu != null)
        {
            HeaderBar.ContextMenu.PlacementTarget = MenuBtn;
            HeaderBar.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            HeaderBar.ContextMenu.HorizontalOffset = 0;
            HeaderBar.ContextMenu.VerticalOffset = 4;
            HeaderBar.ContextMenu.IsOpen = true;
        }
    }

    private void BuildHeaderContextMenu()
    {
        var cm = new ContextMenu();
        cm.Opened += (_, _) =>
        {
            if (cm.PlacementTarget is FrameworkElement target && cm.ActualWidth > 0)
            {
                cm.HorizontalOffset = Math.Round(target.ActualWidth - cm.ActualWidth);
            }
        };
        cm.Closed += (_, _) =>
        {
            if (!_isPeeking && !IsCursorInsideWindowBounds(5.0))
            {
                ScheduleOrRunAutoCollapse();
            }
        };

        var mAutoRoll = new MenuItem { Header = "鼠标离开自动卷成标题条 (Roll-up)", IsCheckable = true, IsChecked = BoxConfig.AutoRollUpOnLeave && BoxConfig.EdgeDockMode == "None" };
        mAutoRoll.Click += (_, _) =>
        {
            BoxConfig.EdgeDockMode = "None";
            BoxConfig.AutoRollUpOnLeave = mAutoRoll.IsChecked;
            if (!BoxConfig.AutoRollUpOnLeave && BoxConfig.IsRolledUp) ApplyRollUpState(false, save: false);
            SyncCursorProbeTimer();
            UpdateHeaderBadges();
            _host.SaveConfigDebounced();
        };

        var mDockTop = new MenuItem { Header = "贴屏幕顶边自动隐藏（彩色标题细条）", IsCheckable = true, IsChecked = BoxConfig.EdgeDockMode == "Top" };
        mDockTop.Click += (_, _) => SetEdgeDockMode(mDockTop.IsChecked ? "Top" : "None");

        var mDockRight = new MenuItem { Header = "贴屏幕右边自动隐藏（侧边细条）", IsCheckable = true, IsChecked = BoxConfig.EdgeDockMode == "Right" };
        mDockRight.Click += (_, _) => SetEdgeDockMode(mDockRight.IsChecked ? "Right" : "None");

        var mDelayMenu = new MenuItem { Header = $"移开自动隐藏延迟（{FormatDelayLabel(BoxConfig.AutoHideDelayMs)}）" };
        (int Ms, string Text)[] delayPresets =
        {
            (0, "即时隐藏 (0 秒)"),
            (200, "极快 (0.2 秒)"),
            (400, "默认 (0.4 秒)"),
            (1000, "稍慢 (1.0 秒)"),
            (2000, "较慢 (2.0 秒)"),
            (3000, "很慢 (3.0 秒)")
        };
        foreach (var (ms, text) in delayPresets)
        {
            var mi = new MenuItem
            {
                Header = text,
                IsCheckable = true,
                IsChecked = BoxConfig.AutoHideDelayMs == ms
            };
            mi.Click += (_, _) =>
            {
                SetAutoHideDelayMs(ms);
                _host.SaveConfigDebounced();
            };
            mDelayMenu.Items.Add(mi);
        }
        mDelayMenu.Items.Add(new Separator());
        var mApplyAllDelay = new MenuItem { Header = "将此延迟同步到全部格子" };
        mApplyAllDelay.Click += (_, _) => _host.ApplyAutoHideDelayToAllBoxes(BoxConfig.AutoHideDelayMs);
        mDelayMenu.Items.Add(mApplyAllDelay);

        cm.Items.Add(mAutoRoll);
        cm.Items.Add(mDockTop);
        cm.Items.Add(mDockRight);
        cm.Items.Add(mDelayMenu);
        cm.Items.Add(new Separator());

        if (BoxConfig.Kind == "Folder")
        {
            var mOpenDir = new MenuItem { Header = "在资源管理器打开此目录" };
            mOpenDir.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(BoxConfig.FolderPath) && Directory.Exists(BoxConfig.FolderPath))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{BoxConfig.FolderPath}\"") { UseShellExecute = true });
            };
            var mRename = new MenuItem { Header = "重命名此格子" };
            mRename.Click += (_, _) => PromptRenameBox();
            var mRemove = new MenuItem { Header = "移除此文件夹格子" };
            mRemove.Click += (_, _) => _host.RemoveCustomFolderBox(BoxConfig.Id);

            cm.Items.Add(mOpenDir);
            cm.Items.Add(mRename);
            cm.Items.Add(mRemove);
            cm.Items.Add(new Separator());
        }

        var mNewFolder = new MenuItem { Header = "＋ 添加文件夹抽屉..." };
        mNewFolder.Click += (_, _) => _host.PromptCreateFolderBox();

        var mPresetTop = new MenuItem { Header = "布局：顶部多窗口并排（推荐）" };
        mPresetTop.Click += (_, _) => _host.ApplyBoxLayoutPreset("TopRollup");

        var mPresetVert = new MenuItem { Header = "布局：右侧多窗口竖排" };
        mPresetVert.Click += (_, _) => _host.ApplyBoxLayoutPreset("RightVertical");

        var mPresetRight = new MenuItem { Header = "布局：右侧多窗口双列" };
        mPresetRight.Click += (_, _) => _host.ApplyBoxLayoutPreset("RightTwoCol");

        var mLockAll = new MenuItem { Header = "锁定全部抽屉位置（防误拖）", IsCheckable = true, IsChecked = _host.IsLayoutLocked };
        mLockAll.Click += (_, _) => _host.SetLayoutLocked(mLockAll.IsChecked);

        var mWallpaper = new MenuItem { Header = "打开壁纸中心" };
        mWallpaper.Click += (_, _) => _host.OpenFloatingDrawer("Wallpaper");

        var mSettings = new MenuItem { Header = "工作台设置" };
        mSettings.Click += (_, _) => _host.OpenFloatingDrawer("Settings");

        var mSingle = new MenuItem { Header = "切回单窗口模式" };
        mSingle.Click += (_, _) => _host.ApplyBoxLayoutPreset("SingleWindow");

        var mAbout = new MenuItem { Header = $"关于 {AppInfo.AppName} ({AppInfo.Version})" };
        mAbout.Click += (_, _) => _host.OpenAboutWindow();

        cm.Items.Add(mNewFolder);
        cm.Items.Add(mPresetTop);
        cm.Items.Add(mPresetVert);
        cm.Items.Add(mPresetRight);
        cm.Items.Add(mLockAll);
        cm.Items.Add(new Separator());
        if (_host.IsWallpaperFeatureEnabled)
        {
            cm.Items.Add(mWallpaper);
        }
        cm.Items.Add(mSettings);
        cm.Items.Add(mSingle);
        cm.Items.Add(new Separator());
        cm.Items.Add(mAbout);

        HeaderBar.ContextMenu = cm;
    }

    private static string FormatDelayLabel(int ms) => ms <= 0 ? "即时" : $"{ms / 1000.0:0.#}秒";

    private void SetEdgeDockMode(string mode)
    {
        BoxConfig.EdgeDockMode = mode;
        var wa = GetWorkAreaDips();
        if (mode == "Top")
        {
            BoxConfig.Top = wa.Top;
            BoxConfig.IsRolledUp = false;
        }
        else if (mode == "Right")
        {
            BoxConfig.Left = wa.Right - BoxConfig.Width - 8;
            BoxConfig.IsRolledUp = false;
        }
        else
        {
            UnrollFromEdge();
        }
        UpdateHeaderBadges();
        _host.SaveConfigDebounced();
        if (mode is "Top" or "Right" && !IsMouseOver)
        {
            DockToEdgeHidden();
        }
    }

    private void PromptRenameBox()
    {
        var res = System.Windows.Application.Current.Resources;
        var dlg = new Window
        {
            Title = "重命名抽屉",
            Width = 330,
            Height = 148,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            ShowInTaskbar = false,
            Background = res["DrawerBgBrush"] as System.Windows.Media.Brush ?? new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 17, 30)),
            Foreground = res["TextPrimaryBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White
        };
        var sp = new StackPanel { Margin = new Thickness(14) };
        var tb = new System.Windows.Controls.TextBox
        {
            Text = BoxConfig.Title,
            FontSize = 13,
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(0, 0, 0, 12),
            Background = res["InputBgBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent,
            Foreground = res["TextPrimaryBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White,
            BorderBrush = res["InputBorderBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray,
            CaretBrush = res["AccentBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Cyan
        };
        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var ok = new System.Windows.Controls.Button { Content = "确定", Width = 68, Padding = new Thickness(0, 4, 0, 4), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new System.Windows.Controls.Button { Content = "取消", Width = 68, Padding = new Thickness(0, 4, 0, 4), IsCancel = true };
        ok.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        sp.Children.Add(tb);
        sp.Children.Add(btns);
        dlg.Content = sp;
        dlg.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };

        _isModalDialogOpen = true;
        _leaveTimer.Stop();
        bool confirmed;
        try
        {
            confirmed = dlg.ShowDialog() == true;
        }
        finally
        {
            _isModalDialogOpen = false;
        }

        if (confirmed && !string.IsNullOrWhiteSpace(tb.Text))
        {
            BoxConfig.Title = tb.Text.Trim();
            Title = BoxConfig.Title;
            BoxTitleText.Text = BoxConfig.Title;
            EdgeStripTitleText.Text = BoxConfig.Title;
            BottomEdgeHintBar.ToolTip = $"{BoxConfig.Title}（悬停或点击展开）";
            LeftEdgeHintBar.ToolTip = $"{BoxConfig.Title}（悬停或点击展开）";
            _host.SaveConfigDebounced();
        }
    }

    // === Custom Folder Support ===

    private void SetupCustomFolderWatcher()
    {
        if (BoxConfig.Kind != "Folder" || string.IsNullOrWhiteSpace(BoxConfig.FolderPath) || !Directory.Exists(BoxConfig.FolderPath))
            return;

        try
        {
            _folderWatcher = new FileSystemWatcher(BoxConfig.FolderPath)
            {
                IncludeSubdirectories = false,
                InternalBufferSize = 32768,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler onChange = (_, _) => Dispatcher.BeginInvoke(() => { _folderDebounceTimer.Stop(); _folderDebounceTimer.Start(); });
            RenamedEventHandler onRename = (_, _) => Dispatcher.BeginInvoke(() => { _folderDebounceTimer.Stop(); _folderDebounceTimer.Start(); });
            _folderWatcher.Created += onChange;
            _folderWatcher.Deleted += onChange;
            _folderWatcher.Changed += onChange;
            _folderWatcher.Renamed += onRename;
            _folderWatcher.Error += (_, _) =>
            {
                try
                {
                    if (_folderWatcher != null)
                    {
                        _folderWatcher.EnableRaisingEvents = false;
                        _folderWatcher.EnableRaisingEvents = true;
                    }
                }
                catch { }
                Dispatcher.BeginInvoke(() => { _folderDebounceTimer.Stop(); _folderDebounceTimer.Start(); });
            };
        }
        catch { }
    }

    public void RefreshCustomFolderData()
    {
        if (BoxConfig.Kind != "Folder" || string.IsNullOrWhiteSpace(BoxConfig.FolderPath)) return;
        string path = BoxConfig.FolderPath;
        Task.Run(() =>
        {
            var list = _host.LoadCustomFolderEntries(path);
            Dispatcher.BeginInvoke(() => UpdateData(list));
        });
    }

    // === Sub Filters & Contextual Action ===

    private void BuildSubFilterChips()
    {
        FilterChipsPanel.Children.Clear();
        (string Key, string Label)[] chips = BoxConfig.Kind switch
        {
            "Recent" => new[]
            {
                ("ALL", "全部"), ("DESKTOP", "桌面"), ("WXWORK", "企微"), ("DOWNLOADS", "下载"), ("MODIFIED", "已修改")
            },
            "Desktop" => new[]
            {
                ("ALL", "全部"), ("PINNED", "★置顶"), ("RECENT30", "近30天"), ("FILES", "文件"), ("DIRS", "文件夹")
            },
            "Downloads" => _host.HasWxWork
                ? new[] { ("ALL", "全部"), ("WXWORK", "企微"), ("DOWNLOADS", "下载") }
                : new[] { ("ALL", "全部"), ("RECENT7", "近7天"), ("FILES", "仅文件") },
            _ => new[]
            {
                ("ALL", "全部"), ("FILES", "仅文件"), ("DIRS", "文件夹")
            }
        };

        string current = string.IsNullOrWhiteSpace(BoxConfig.SubFilter) ? "ALL" : BoxConfig.SubFilter;
        if (!chips.Any(c => c.Key == current)) current = "ALL";
        BoxConfig.SubFilter = current;

        foreach (var (key, label) in chips)
        {
            var rb = new System.Windows.Controls.RadioButton
            {
                Content = label,
                Tag = key,
                Style = (Style)FindResource("BoxChipStyle"),
                GroupName = "BoxFilter_" + BoxConfig.Id,
                IsChecked = key == current
            };
            rb.Checked += (_, _) =>
            {
                BoxConfig.SubFilter = key;
                ApplyFilter();
                _host.SaveConfigDebounced();
            };
            FilterChipsPanel.Children.Add(rb);
        }
    }

    private void UpdateContextualActionButton()
    {
        if (BoxConfig.Kind == "Desktop")
        {
            int stale = _host.CountStaleDesktopFiles(_itemsCache);
            if (stale > 0)
            {
                ActionChipBtn.Content = $"归档({stale})";
                ActionChipBtn.ToolTip = "一键归档桌面陈年旧文件至 Desktop\\00_历史归档";
                ActionChipBtn.Visibility = Visibility.Visible;
                return;
            }
        }
        else if (BoxConfig.Kind == "Folder")
        {
            ActionChipBtn.Content = "打开目录";
            ActionChipBtn.ToolTip = BoxConfig.FolderPath;
            ActionChipBtn.Visibility = Visibility.Visible;
            return;
        }
        ActionChipBtn.Visibility = Visibility.Collapsed;
    }

    private void ActionChipBtn_Click(object sender, RoutedEventArgs e)
    {
        if (BoxConfig.Kind == "Desktop")
        {
            _host.TriggerArchiveOldDesktopFiles();
        }
        else if (BoxConfig.Kind == "Folder" && !string.IsNullOrWhiteSpace(BoxConfig.FolderPath) && Directory.Exists(BoxConfig.FolderPath))
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{BoxConfig.FolderPath}\"") { UseShellExecute = true }); }
            catch { }
        }
    }

    private void CancelDiskSearch()
    {
        try
        {
            _diskSearchCts?.Cancel();
            _diskSearchCts?.Dispose();
        }
        catch { }
        _diskSearchCts = null;
    }

    private static bool MatchesTokens(FileEntry fe, string[] tokens)
    {
        foreach (var tok in tokens)
        {
            if (!PinyinHelper.MatchesQueryOrPinyin(fe.Name, tok) &&
                !fe.SourceTag.Contains(tok, StringComparison.OrdinalIgnoreCase) &&
                !PinyinHelper.MatchesQueryOrPinyin(fe.DirectoryPath, tok))
            {
                return false;
            }
        }
        return true;
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        SystemSearchService.WarmUpWindowsIndexAsync();
    }

    private void PreviewEntryWithSiblings(FileEntry fe)
    {
        var list = FileListBox.Items.OfType<FileEntry>().ToList();
        int idx = list.FindIndex(x => string.Equals(x.FullPath, fe.FullPath, StringComparison.OrdinalIgnoreCase));
        _host.QuickPreviewEntryPublic(
            fe,
            list,
            idx,
            nextFe =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    FileListBox.SelectedItem = nextFe;
                    FileListBox.ScrollIntoView(nextFe);
                });
            },
            () =>
            {
                try
                {
                    if (IsVisible)
                    {
                        var hwnd = new WindowInteropHelper(this).Handle;
                        if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);
                        Activate();
                        if (FileListBox.SelectedIndex >= 0 &&
                            FileListBox.ItemContainerGenerator.ContainerFromIndex(FileListBox.SelectedIndex) is ListBoxItem lbi)
                        {
                            lbi.Focus();
                        }
                        else
                        {
                            FileListBox.Focus();
                        }
                    }
                }
                catch { }
            });
    }

    private void ApplyFilter()
    {
        string q = SearchBox?.Text?.Trim() ?? "";
        var tokens = q.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (tokens.Length == 0)
        {
            CancelDiskSearch();
            _lastLocalSearchHits = new();
            _lastOtherDrawerHits = new();
            _lastDiskSearchHits = new();
            _lastDiskEngine = "None";
            PluginPromoBar.Visibility = Visibility.Collapsed;
            FilterChipsRow.Visibility = Visibility.Visible;
            CountBadgeText.Text = _itemsCache.Count.ToString();

            IEnumerable<FileEntry> source = _itemsCache;
            var cutoff30 = DateTime.Now.AddDays(-30);
            var cutoff7 = DateTime.Now.AddDays(-7);
            source = (BoxConfig.Kind, BoxConfig.SubFilter) switch
            {
                ("Recent", "DESKTOP") => source.Where(x => x.SourceTag == "桌面"),
                ("Recent", "WXWORK") => source.Where(x => x.SourceTag == "企微"),
                ("Recent", "DOWNLOADS") => source.Where(x => x.SourceTag == "下载"),
                ("Recent", "MODIFIED") => source.Where(x => x.IsEdited),
                ("Desktop", "PINNED") => source.Where(x => x.IsPinned),
                ("Desktop", "RECENT30") => source.Where(x => (x.ModifiedTime > x.CreatedTime ? x.ModifiedTime : x.CreatedTime) >= cutoff30),
                ("Desktop", "FILES") => source.Where(x => !x.IsDirectory),
                ("Desktop", "DIRS") => source.Where(x => x.IsDirectory),
                ("Downloads", "WXWORK") => source.Where(x => x.SourceTag == "企微"),
                ("Downloads", "DOWNLOADS") => source.Where(x => x.SourceTag == "下载"),
                ("Downloads", "RECENT7") => source.Where(x => (x.ModifiedTime > x.CreatedTime ? x.ModifiedTime : x.CreatedTime) >= cutoff7),
                ("Downloads", "FILES") => source.Where(x => !x.IsDirectory),
                ("Folder", "FILES") => source.Where(x => !x.IsDirectory),
                ("Folder", "DIRS") => source.Where(x => x.IsDirectory),
                _ => source
            };

            var list = source.ToList();
            FileListBox.ItemsSource = list;
            FooterHint.Text = list.Count == _itemsCache.Count
                ? (_host.HasWxWork
                    ? $"{list.Count} 项 · 空格预览 · 拖出直发企微"
                    : $"{list.Count} 项 · 空格预览 · 拖出直发微信 / 应用")
                : $"筛选 {list.Count} / {_itemsCache.Count} 项";
            return;
        }

        // Tier 1: current drawer matches pinned at top (0ms)
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tier1 = new List<FileEntry>();
        foreach (var fe in _itemsCache)
        {
            if (MatchesTokens(fe, tokens) && seen.Add(fe.FullPath))
            {
                tier1.Add(fe);
            }
        }

        tier1 = tier1.OrderByDescending(f => _host.GetUsageBoostScore(f.FullPath)).ToList();

        // Tier 2: other drawers matches immediately below (0ms)
        var tier2 = _host.SearchOtherDrawersPublic(tokens, BoxConfig.Id, seen, maxResults: 25);
        foreach (var fe in tier2) seen.Add(fe.FullPath);

        _lastLocalSearchHits = tier1;
        _lastOtherDrawerHits = tier2;
        _lastDiskSearchHits = new();
        _lastDiskEngine = "None";
        PluginPromoBar.Visibility = Visibility.Collapsed;
        FilterChipsRow.Visibility = Visibility.Collapsed;

        RenderThreeTierResults(searchingDisk: SystemSearchService.MeetsFullDiskThreshold(q), preservePath: null);

        // Tier 3: async full-disk handoff (Everything IPC preferred -> Windows Search Index fallback)
        if (SystemSearchService.MeetsFullDiskThreshold(q))
        {
            ScheduleDrawerFullDiskSearch(q, seen);
        }
        else
        {
            CancelDiskSearch();
        }
    }

    private void ScheduleDrawerFullDiskSearch(string query, HashSet<string> localSeenSnapshot)
    {
        CancelDiskSearch();
        int seq = Interlocked.Increment(ref _diskSearchSeq);
        var cts = new CancellationTokenSource();
        _diskSearchCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(45, cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested) return;

                var resp = await SystemSearchService.SearchFullDiskAsync(query, maxResults: 30, cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested) return;

                var diskEntries = new List<FileEntry>(resp.Hits.Count);
                foreach (var h in resp.Hits)
                {
                    if (localSeenSnapshot.Contains(h.FullPath)) continue;
                    bool isEv = string.Equals(h.EngineTag, "Everything", StringComparison.Ordinal);
                    diskEntries.Add(new FileEntry
                    {
                        FullPath = h.FullPath,
                        Name = h.Name,
                        DirectoryPath = h.DirectoryPath,
                        Extension = h.IsDirectory ? "" : (Path.GetExtension(h.FullPath) ?? "").ToLowerInvariant(),
                        IsDirectory = h.IsDirectory,
                        ModifiedTime = h.ModifiedTime,
                        CreatedTime = h.ModifiedTime,
                        SizeBytes = h.SizeBytes,
                        SourceTag = isEv ? "全盘" : "索引",
                        Icon = IconHelper.GetIcon(h.FullPath, h.IsDirectory, 24)
                    });
                }

                // Probe Everything status quietly off the UI thread if WindowsIndex was used
                PluginProbeResult? evProbe = null;
                if (resp.EngineUsed == "WindowsIndex" && _host.ShouldShowEverythingHint)
                {
                    evProbe = PluginManagerService.ProbeEverything();
                }

                var disp = Dispatcher;
                if (disp == null || disp.HasShutdownStarted) return;
                _ = disp.BeginInvoke(() =>
                {
                    if (seq != _diskSearchSeq || cts.IsCancellationRequested) return;
                    if (string.IsNullOrWhiteSpace(SearchBox?.Text)) return;

                    _lastDiskSearchHits = diskEntries;
                    _lastDiskEngine = resp.EngineUsed;
                    string? keepPath = (FileListBox.SelectedItem as FileEntry)?.FullPath;
                    RenderThreeTierResults(searchingDisk: false, preservePath: keepPath);
                    UpdatePluginPromoBar(resp.EngineUsed, evProbe);
                });
            }
            catch (OperationCanceledException) { }
            catch
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (seq == _diskSearchSeq && !string.IsNullOrWhiteSpace(SearchBox?.Text))
                        RenderThreeTierResults(searchingDisk: false, preservePath: (FileListBox.SelectedItem as FileEntry)?.FullPath);
                });
            }
        });
    }

    private void RenderThreeTierResults(bool searchingDisk, string? preservePath)
    {
        var combined = new List<FileEntry>(_lastLocalSearchHits.Count + _lastOtherDrawerHits.Count + _lastDiskSearchHits.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Append(List<FileEntry> src)
        {
            foreach (var fe in src)
            {
                if (seen.Add(fe.FullPath)) combined.Add(fe);
            }
        }
        Append(_lastLocalSearchHits);
        Append(_lastOtherDrawerHits);
        Append(_lastDiskSearchHits);

        FileListBox.ItemsSource = combined;
        CountBadgeText.Text = combined.Count.ToString();

        if (!string.IsNullOrWhiteSpace(preservePath))
        {
            var prev = combined.FirstOrDefault(x => string.Equals(x.FullPath, preservePath, StringComparison.OrdinalIgnoreCase));
            if (prev != null) FileListBox.SelectedItem = prev;
        }

        string engineLabel = _lastDiskEngine switch
        {
            "Everything" => "Everything",
            "WindowsIndex" => "系统索引",
            _ => ""
        };
        if (searchingDisk)
        {
            FooterHint.Text = $"已找到 {combined.Count} 项，正在接力搜索电脑全盘...";
        }
        else if (_lastDiskSearchHits.Count > 0)
        {
            FooterHint.Text = $"找到 {combined.Count} 项（本抽屉 {_lastLocalSearchHits.Count} · 其他 {_lastOtherDrawerHits.Count} · 全盘 {_lastDiskSearchHits.Count} [{engineLabel}]）";
        }
        else
        {
            FooterHint.Text = $"找到 {combined.Count} 项（本抽屉 {_lastLocalSearchHits.Count} · 其他 {_lastOtherDrawerHits.Count}） · 空格预览 · 拖发微信/企微";
        }
    }

    private void UpdatePluginPromoBar(string engineUsed, PluginProbeResult? evProbe)
    {
        if (engineUsed != "WindowsIndex" || evProbe == null || !_host.ShouldShowEverythingHint || evProbe.IsRunning)
        {
            PluginPromoBar.Visibility = Visibility.Collapsed;
            PluginPromoAltBtn.Visibility = Visibility.Collapsed;
            if (!HasActiveSearchQuery)
            {
                FilterChipsRow.Visibility = Visibility.Visible;
                CountBadgeText.Text = _itemsCache.Count.ToString();
            }
            return;
        }

        if (evProbe.IsInstalled && !string.IsNullOrWhiteSpace(evProbe.ExecutablePath))
        {
            _promoIsLaunchMode = true;
            _promoIsOpenWinSettingsMode = false;
            _promoEverythingExe = evProbe.ExecutablePath;
            PluginPromoText.Text = "检测到已安装 Everything（未启动），开启可毫秒搜全盘";
            PluginPromoActionBtn.Content = "后台启动";
            PluginPromoAltBtn.Visibility = Visibility.Collapsed;
            PluginPromoDismissBtn.Visibility = Visibility.Collapsed;
            PluginPromoBar.Visibility = Visibility.Visible;
        }
        else if (SystemSearchService.IsWindowsEnhancedSearchEnabled())
        {
            // User already enabled Windows Enhanced Search — stay completely quiet!
            PluginPromoBar.Visibility = Visibility.Collapsed;
            PluginPromoAltBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            _promoIsLaunchMode = false;
            _promoIsOpenWinSettingsMode = true;
            _promoEverythingExe = null;
            PluginPromoText.Text = SystemSearchService.HasNonSystemFixedDrives()
                ? "当前为 Win 经典索引（可能不含 D/E 盘）"
                : "当前为 Win 经典索引，可升级全盘秒搜";
            PluginPromoActionBtn.Content = "开启增强索引";
            PluginPromoAltBtn.Content = "装 Everything";
            PluginPromoAltBtn.Visibility = Visibility.Visible;
            PluginPromoDismissBtn.Visibility = Visibility.Visible;
            PluginPromoBar.Visibility = Visibility.Visible;
        }
    }

    private async void PluginPromoActionBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_promoIsOpenWinSettingsMode)
            {
                SystemSearchService.OpenWindowsSearchSettings();
                FooterHint.Text = "已打开系统「搜索 Windows」设置，选择「增强」即可免费索引全盘";
                return;
            }

            if (_promoIsLaunchMode && !string.IsNullOrWhiteSpace(_promoEverythingExe))
            {
                bool launched = PluginManagerService.LaunchEverythingBackground(_promoEverythingExe);
                PluginPromoBar.Visibility = Visibility.Collapsed;
                PluginPromoAltBtn.Visibility = Visibility.Collapsed;
                if (!HasActiveSearchQuery)
                {
                    FilterChipsRow.Visibility = Visibility.Visible;
                    CountBadgeText.Text = _itemsCache.Count.ToString();
                }
                FooterHint.Text = launched ? "已后台启动 Everything，稍等 1 秒再搜即享毫秒全盘" : "启动 Everything 失败，请在设置中检查";
                return;
            }

            await InstallEverythingFromPromoBarAsync();
        }
        catch { }
    }

    private async void PluginPromoAltBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await InstallEverythingFromPromoBarAsync();
        }
        catch { }
    }

    private async Task InstallEverythingFromPromoBarAsync()
    {
        PluginPromoActionBtn.IsEnabled = false;
        PluginPromoAltBtn.IsEnabled = false;
        PluginPromoText.Text = "正在通过官方源安装 Everything 插件...";
        var (ok, msg) = await _host.InstallEverythingPluginPublic(progress =>
            Dispatcher.BeginInvoke(() => PluginPromoText.Text = progress));
        PluginPromoActionBtn.IsEnabled = true;
        PluginPromoAltBtn.IsEnabled = true;
        PluginPromoText.Text = msg;
        if (ok)
        {
            PluginPromoBar.Visibility = Visibility.Collapsed;
            PluginPromoAltBtn.Visibility = Visibility.Collapsed;
            if (!HasActiveSearchQuery)
            {
                FilterChipsRow.Visibility = Visibility.Visible;
                CountBadgeText.Text = _itemsCache.Count.ToString();
            }
            FooterHint.Text = msg;
        }
    }

    private void PluginPromoDismissBtn_Click(object sender, RoutedEventArgs e)
    {
        _host.DismissEverythingHintPublic();
        PluginPromoBar.Visibility = Visibility.Collapsed;
        PluginPromoAltBtn.Visibility = Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilter();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        Keyboard.ClearFocus();
    }

    // === File Operations & Multi-Select Drag-Out ===

    private List<FileEntry> GetSelectedEntries() => FileListBox.SelectedItems.OfType<FileEntry>().ToList();

    private void BuildFileContextMenu()
    {
        var cm = new ContextMenu();

        var mOpen = new MenuItem { Header = "打开 (Enter)" };
        mOpen.Click += (_, _) => { foreach (var fe in GetSelectedEntries().Take(5)) _host.OpenEntryPublic(fe); };

        var mPreview = new MenuItem { Header = "快速预览 (Space)" };
        mPreview.Click += (_, _) => { if (FileListBox.SelectedItem is FileEntry fe) PreviewEntryWithSiblings(fe); };

        var mReveal = new MenuItem { Header = "打开文件位置 (Alt+Enter)" };
        mReveal.Click += (_, _) => { if (FileListBox.SelectedItem is FileEntry fe) _host.RevealInExplorerPublic(fe); };

        var mPin = new MenuItem { Header = "星标置顶 / 取消置顶" };
        mPin.Click += (_, _) =>
        {
            var items = GetSelectedEntries();
            if (items.Count > 0)
            {
                _host.BatchTogglePinPublic(items);
                if (BoxConfig.Kind == "Folder") RefreshCustomFolderData();
            }
        };

        var mCopyFile = new MenuItem { Header = "复制文件 (Ctrl+C，支持多选直贴企微)" };
        mCopyFile.Click += (_, _) => CopySelectedToClipboard();

        var mCopyPath = new MenuItem { Header = "复制完整路径" };
        mCopyPath.Click += (_, _) =>
        {
            var items = GetSelectedEntries();
            if (items.Count > 0)
            {
                try
                {
                    System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, items.Select(x => x.FullPath)));
                    FooterHint.Text = items.Count == 1 ? $"已复制路径：{items[0].Name}" : $"已复制 {items.Count} 条路径";
                }
                catch { }
            }
        };

        var mRename = new MenuItem { Header = "重命名 (F2)" };
        mRename.Click += (_, _) => PromptRenameSelectedEntry();

        var mNewFolder = new MenuItem { Header = "📁 新建文件夹..." };
        mNewFolder.Click += (_, _) => PromptCreateSubfolder();

        var mProps = new MenuItem { Header = "属性" };
        mProps.Click += (_, _) => { if (FileListBox.SelectedItem is FileEntry fe) NativeDesktopService.ShowProperties(fe.FullPath, _windowHelper.Handle); };

        var mDelete = new MenuItem { Header = "移至回收站" };
        mDelete.Click += (_, _) =>
        {
            _host.RecycleEntriesPublic(GetSelectedEntries());
            if (BoxConfig.Kind == "Folder") RefreshCustomFolderData();
        };

        var mRefresh = new MenuItem { Header = "刷新列表" };
        mRefresh.Click += (_, _) =>
        {
            if (BoxConfig.Kind == "Folder") RefreshCustomFolderData();
            else _host.RefreshAllDataPublic();
        };

        bool supportsWrite = BoxConfig.Kind is "Desktop" or "Folder";
        cm.Items.Add(mOpen);
        cm.Items.Add(mPreview);
        cm.Items.Add(mReveal);
        cm.Items.Add(new Separator());
        cm.Items.Add(mPin);
        cm.Items.Add(mCopyFile);
        cm.Items.Add(mCopyPath);
        cm.Items.Add(mRename);
        if (supportsWrite)
        {
            cm.Items.Add(mNewFolder);
        }
        cm.Items.Add(mProps);
        cm.Items.Add(new Separator());
        cm.Items.Add(mDelete);
        cm.Items.Add(mRefresh);

        cm.Opened += (_, _) =>
        {
            bool hasSel = FileListBox.SelectedItem is FileEntry;
            foreach (var obj in cm.Items)
            {
                if (obj is MenuItem mi)
                {
                    if (ReferenceEquals(mi, mNewFolder) || ReferenceEquals(mi, mRefresh))
                    {
                        mi.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        mi.Visibility = hasSel ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
                else if (obj is Separator sep)
                {
                    sep.Visibility = hasSel ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        };

        cm.Closed += (_, _) =>
        {
            if (!_isPeeking && !IsCursorInsideWindowBounds(5.0))
            {
                ScheduleOrRunAutoCollapse();
            }
        };

        FileListBox.ContextMenu = cm;
    }

    private void CopySelectedToClipboard()
    {
        var valid = GetSelectedEntries().Where(e => File.Exists(e.FullPath) || Directory.Exists(e.FullPath)).ToList();
        if (valid.Count == 0) return;
        try
        {
            var sc = new StringCollection();
            foreach (var fe in valid) sc.Add(fe.FullPath);
            System.Windows.Clipboard.SetFileDropList(sc);
            FooterHint.Text = valid.Count == 1 ? $"已复制：{valid[0].Name}" : $"已批量复制 {valid.Count} 个文件";
        }
        catch { }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is FileEntry fe)
        {
            _host.TogglePinPublic(fe);
            if (BoxConfig.Kind == "Folder") RefreshCustomFolderData();
        }
    }

    private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi?.DataContext is FileEntry fe) _host.OpenEntryPublic(fe);
    }

    private void FileList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindListBoxItem(e.OriginalSource as DependencyObject) == null)
        {
            FileListBox.SelectedItems.Clear();
        }
    }

    private void ViewModeBtn_Click(object sender, RoutedEventArgs e)
    {
        BoxConfig.ViewMode = string.Equals(BoxConfig.ViewMode, "Grid", StringComparison.OrdinalIgnoreCase) ? "List" : "Grid";
        ApplyViewMode(save: true);
    }

    private void ApplyViewMode(bool save)
    {
        bool isGrid = string.Equals(BoxConfig.ViewMode, "Grid", StringComparison.OrdinalIgnoreCase);
        if (isGrid)
        {
            FileListBox.ItemsPanel = (ItemsPanelTemplate)FindResource("BoxGridItemsPanel");
            FileListBox.ItemContainerStyle = (Style)FindResource("BoxFileGridItemStyle");
            FileListBox.ItemTemplate = (DataTemplate)FindResource("BoxFileGridTemplate");
            ViewModeBtn.Content = "\uE8FD";
            ViewModeBtn.ToolTip = "当前：缩略图网格视图（点击切回列表视图）";
        }
        else
        {
            foreach (var fe in _itemsCache) fe.ReleaseGridThumbnail();
            FileListBox.ItemsPanel = (ItemsPanelTemplate)FindResource("BoxListItemsPanel");
            FileListBox.ItemContainerStyle = (Style)FindResource("BoxFileItemStyle");
            FileListBox.ItemTemplate = (DataTemplate)FindResource("BoxFileRowTemplate");
            ViewModeBtn.Content = "\uF0E2";
            ViewModeBtn.ToolTip = "当前：列表视图（点击切换缩略图网格视图）";
        }
        if (save) _host.SaveConfigDebounced();
    }

    private void PromptRenameSelectedEntry()
    {
        if (FileListBox.SelectedItem is not FileEntry fe) return;
        _isModalDialogOpen = true;
        _leaveTimer.Stop();
        bool renamed;
        try
        {
            renamed = _host.PromptRenameEntry(fe);
        }
        finally
        {
            _isModalDialogOpen = false;
        }
        if (renamed)
        {
            if (BoxConfig.Kind == "Folder") RefreshCustomFolderData();
            else _host.RefreshAllDataPublic();
        }
    }

    private void PromptCreateSubfolder()
    {
        string? targetDir = BoxConfig.Kind == "Desktop"
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : BoxConfig.Kind == "Folder" ? BoxConfig.FolderPath : null;
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir)) return;

        _isModalDialogOpen = true;
        _leaveTimer.Stop();
        bool created;
        string createdName;
        try
        {
            created = _host.PromptCreateNewFolderIn(targetDir, out createdName);
        }
        finally
        {
            _isModalDialogOpen = false;
        }
        if (created)
        {
            FooterHint.Text = $"已新建文件夹：{createdName}";
            if (BoxConfig.Kind == "Folder") RefreshCustomFolderData();
            else _host.RefreshAllDataPublic();
        }
    }

    private void FileList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (FileListBox.SelectedItem == null && BoxConfig.Kind is not ("Desktop" or "Folder"))
        {
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (SearchBox.IsFocused)
        {
            if (e.Key == Key.Down && FileListBox.Items.Count > 0)
            {
                if (FileListBox.SelectedIndex < 0) FileListBox.SelectedIndex = 0;
                FileListBox.ScrollIntoView(FileListBox.SelectedItem);
                if (FileListBox.ItemContainerGenerator.ContainerFromIndex(FileListBox.SelectedIndex) is ListBoxItem lbi)
                {
                    lbi.Focus();
                }
                else
                {
                    FileListBox.Focus();
                }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Return || e.SystemKey == Key.Return)
            {
                var target = FileListBox.SelectedItem as FileEntry
                             ?? (FileListBox.Items.Count > 0 ? FileListBox.Items[0] as FileEntry : null);
                if (target != null)
                {
                    if (Keyboard.Modifiers == ModifierKeys.Alt) _host.RevealInExplorerPublic(target);
                    else _host.OpenEntryPublic(target);
                    e.Handled = true;
                    return;
                }
            }
            bool isSearchPreviewKey = (e.Key == Key.F3 && Keyboard.Modifiers == ModifierKeys.None)
                || (e.SystemKey == Key.P && Keyboard.Modifiers == ModifierKeys.Alt)
                || (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control);
            if (isSearchPreviewKey)
            {
                var target = FileListBox.SelectedItem as FileEntry
                             ?? (FileListBox.Items.Count > 0 ? FileListBox.Items[0] as FileEntry : null);
                if (target != null)
                {
                    PreviewEntryWithSiblings(target);
                    e.Handled = true;
                    return;
                }
            }
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.Clear();
                }
                else
                {
                    Keyboard.ClearFocus();
                    FileListBox.Focus();
                }
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.F2 && FileListBox.SelectedItem is FileEntry)
        {
            PromptRenameSelectedEntry();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (BoxConfig.IsRolledUp) ApplyRollUpState(false, save: false);
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CopySelectedToClipboard();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None && FileListBox.SelectedItem is FileEntry fe)
        {
            PreviewEntryWithSiblings(fe);
            e.Handled = true;
            return;
        }
        if ((e.Key == Key.Enter || e.SystemKey == Key.Enter) && FileListBox.SelectedItem is FileEntry ofe)
        {
            if (Keyboard.Modifiers == ModifierKeys.Alt)
            {
                _host.RevealInExplorerPublic(ofe);
            }
            else
            {
                _host.OpenEntryPublic(ofe);
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Clear();
            }
            else if (_isPeeking)
            {
                _host.ExitPeekAllPublic();
            }
            else if (BoxConfig.EdgeDockMode is "Top" or "Right" && !_isEdgeHidden)
            {
                DockToEdgeHidden(animate: true);
            }
            else if (!BoxConfig.IsRolledUp)
            {
                ApplyRollUpState(true, save: false);
            }
            e.Handled = true;
        }
    }

    private static ListBoxItem? FindListBoxItem(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ListBoxItem lbi) return lbi;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private static bool IsInsideButton(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is System.Windows.Controls.Button) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsActive)
        {
            try { Activate(); } catch { }
        }
        if (SearchBox.IsFocused) Keyboard.ClearFocus();
        _fileDragStartPoint = e.GetPosition(null);
        _isDraggingFilesOut = false;
        _canStartFileDrag = false;
        _deferSingleSelectOnMouseUp = false;
        _deferredClickItem = null;

        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi == null) return;
        _canStartFileDrag = true;

        if (FileListBox.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (lbi.IsSelected && lbi.DataContext is FileEntry fe)
            {
                _deferSingleSelectOnMouseUp = true;
                _deferredClickItem = fe;
                e.Handled = true;
            }
        }
    }

    private void FileList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_deferSingleSelectOnMouseUp && !_isDraggingFilesOut && _deferredClickItem != null)
        {
            FileListBox.SelectedItems.Clear();
            FileListBox.SelectedItem = _deferredClickItem;
        }
        _canStartFileDrag = false;
        _deferSingleSelectOnMouseUp = false;
        _deferredClickItem = null;
    }

    private void FileList_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDraggingFilesOut || !_canStartFileDrag) return;

        var diff = _fileDragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var selected = GetSelectedEntries()
            .Where(f => File.Exists(f.FullPath) || Directory.Exists(f.FullPath))
            .ToList();
        if (selected.Count == 0) return;

        _deferSingleSelectOnMouseUp = false;
        _isDraggingFilesOut = true;
        TryGetCurrentWindowRectDips(out var savedRect);
        bool dodged = false;
        System.Windows.GiveFeedbackEventHandler feedbackHandler = (_, _) =>
        {
            if (!dodged && !IsCursorInsideWindowBounds(-4.0))
            {
                dodged = true;
                var wa = GetWorkAreaDips();
                double parkLeft;
                double parkTop;
                if (BoxConfig.EdgeDockMode == "Right" && CanSlideFromRight(wa))
                {
                    parkLeft = wa.Right + 14;
                    parkTop = savedRect.Top;
                }
                else if (CanSlideFromTop(wa))
                {
                    parkLeft = savedRect.Left;
                    parkTop = wa.Top - savedRect.Height - 14;
                }
                else
                {
                    parkLeft = -32000;
                    parkTop = -32000;
                }

                // Keep Visibility = Visible so OLE DoDragDrop stays alive while avoiding the black DirectX backbuffer
                _isApplyingBounds = true;
                try { ApplyBoundsAtomic(parkLeft, parkTop, savedRect.Width, savedRect.Height); }
                finally { _isApplyingBounds = false; }
            }
        };
        FileListBox.GiveFeedback += feedbackHandler;
        try
        {
            var paths = selected.Select(f => f.FullPath).ToArray();
            var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, paths);
            DragDrop.DoDragDrop(FileListBox, data, System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Link);
        }
        catch { }
        finally
        {
            FileListBox.GiveFeedback -= feedbackHandler;
            _isDraggingFilesOut = false;
            _canStartFileDrag = false;
            if (dodged)
            {
                if (!_isPeeking && BoxConfig.EdgeDockMode is "Top" or "Right")
                {
                    DockToEdgeHidden(animate: false);
                    _host.NotifyDrawerHiddenForTrim();
                }
                else
                {
                    _isApplyingBounds = true;
                    try
                    {
                        Left = savedRect.Left;
                        Top = savedRect.Top;
                        ApplyBoundsAtomic(savedRect.Left, savedRect.Top, savedRect.Width, savedRect.Height);
                    }
                    finally { _isApplyingBounds = false; }
                }
            }
        }
    }

    private void FileListBox_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (!_isDraggingFilesOut &&
            (BoxConfig.Kind == "Desktop" || BoxConfig.Kind == "Folder") &&
            e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            bool moveMode = (e.KeyStates & System.Windows.DragDropKeyStates.ShiftKey) != 0;
            e.Effects = moveMode ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.Copy;
            FooterHint.Text = moveMode ? "松手移动到此格子" : "松手复制到此格子（按住 Shift 移动）";
            e.Handled = true;
        }
    }

    private void FileListBox_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (_isDraggingFilesOut || !e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] items) return;

        string? destDir = BoxConfig.Kind == "Desktop"
            ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            : BoxConfig.Kind == "Folder" ? BoxConfig.FolderPath : null;

        if (string.IsNullOrWhiteSpace(destDir) || !Directory.Exists(destDir)) return;

        bool moveMode = (e.KeyStates & System.Windows.DragDropKeyStates.ShiftKey) != 0;
        var itemsCopy = items.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        if (itemsCopy.Length == 0) return;

        FooterHint.Text = moveMode ? $"正在移动 {itemsCopy.Length} 项到此格子..." : $"正在复制 {itemsCopy.Length} 项到此格子...";

        _ = Task.Run(() =>
        {
            int done = 0;
            foreach (var src in itemsCopy)
            {
                bool isFile = File.Exists(src);
                bool isDir = Directory.Exists(src);
                if (!isFile && !isDir) continue;
                try
                {
                    string name = Path.GetFileName(src.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var dest = Path.Combine(destDir, name);
                    if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) continue;

                    if (isFile)
                    {
                        if (File.Exists(dest))
                        {
                            dest = Path.Combine(destDir, $"{Path.GetFileNameWithoutExtension(name)}_{DateTime.Now:HHmmss}{Path.GetExtension(name)}");
                        }
                        if (moveMode)
                        {
                            try { File.Move(src, dest); }
                            catch
                            {
                                File.Copy(src, dest);
                                File.Delete(src);
                            }
                        }
                        else
                        {
                            File.Copy(src, dest);
                        }
                        done++;
                    }
                    else if (isDir && !Path.GetFullPath(dest).StartsWith(Path.GetFullPath(src) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        if (Directory.Exists(dest))
                        {
                            dest = Path.Combine(destDir, $"{name}_{DateTime.Now:HHmmss}");
                        }
                        if (moveMode)
                        {
                            try
                            {
                                Directory.Move(src, dest);
                            }
                            catch (IOException)
                            {
                                CopyDirectoryRecursive(src, dest);
                                Directory.Delete(src, recursive: true);
                            }
                            done++;
                        }
                        else
                        {
                            CopyDirectoryRecursive(src, dest);
                            done++;
                        }
                    }
                }
                catch { }
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (done > 0)
                {
                    FooterHint.Text = moveMode ? $"已移动 {done} 项到此格子" : $"已复制 {done} 项到此格子";
                    if (BoxConfig.Kind == "Folder") RefreshCustomFolderData();
                    else _host.RefreshAllDataPublic();
                }
                else
                {
                    FooterHint.Text = moveMode ? "未移动任何文件" : "未复制任何文件";
                }
            });
        });
    }

    private static void CopyDirectoryRecursive(string srcDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(srcDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: false);
        }
        foreach (var sub in Directory.EnumerateDirectories(srcDir))
        {
            CopyDirectoryRecursive(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }

    public void CleanDispose()
    {
        CancelDiskSearch();
        StopBoundsAnimation();
        _leaveTimer.Stop();
        _folderDebounceTimer.Stop();
        if (_folderWatcher != null)
        {
            _folderWatcher.EnableRaisingEvents = false;
            _folderWatcher.Dispose();
            _folderWatcher = null;
        }
        _windowHelper.Dispose();
    }
}
