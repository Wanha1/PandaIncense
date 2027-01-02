using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskWorkbench.Models;
using DeskWorkbench.Services;
using Microsoft.Win32;

namespace DeskWorkbench;

public partial class MainWindow : Window
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CURSOR_POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CURSOR_POINT lpPoint);

    public static string AppVersion => AppInfo.Version;

    private readonly WorkbenchConfig _config;
    private readonly FileAggregatorService _aggregator;
    private readonly WallpaperService _wallpapers;
    private readonly DesktopWindowHelper _windowHelper;
    private readonly NativeDesktopLayoutService _desktopLayout;
    private readonly System.Threading.Timer _geometrySaveTimer;
    private readonly DispatcherTimer _edgeCollapseTimer;
    private readonly DispatcherTimer _sharedEdgeProbeTimer;
    private readonly DispatcherTimer _wallpaperAutoTimer;
    private readonly DispatcherTimer _newItemArrangeTimer;
    private readonly DispatcherTimer _newItemRetryTimer;
    private readonly DispatcherTimer _layoutPollTimer;
    private readonly DispatcherTimer _trayAnimTimer;
    private readonly DispatcherTimer _memoryTrimTimer;
    private readonly DispatcherTimer _autoRuleTimer;
    private readonly ConcurrentQueue<string> _pendingAutoRuleFiles = new();
    private readonly bool _isElevated;
    private bool _isSessionLocked;
    private int _trayAnimTickCount;
    private int _refreshRecentInFlight;
    private int _refreshDesktopInFlight;
    private int _refreshDownloadsInFlight;
    private bool _didInitialGcTrim;
    private bool _isInitializingSettingsUi;
    private bool _isCleanScreenHidden;
    private bool _isEdgeRolledUp;
    private bool _isMultiBoxPeeking;
    private bool _isShowingFloatingDrawer;
    private bool _runtimeInitialized;
    private bool _backdropApplied;
    private LeftAppsWindow? _leftAppsWindow;
    private AboutWindow? _aboutWindow;
    private QuickPreviewWindow? _activePreviewWindow;
    private long _lastPreviewClosedBySpaceTick;
    private string? _lastPreviewClosedBySpacePath;
    private QuickSearchWindow? _quickSearchWindow;
    private List<QuickSearchResultItem> _cachedStartMenuItems = new();
    private DateTime _cachedStartMenuItemsUtc = DateTime.MinValue;
    private bool _cachedStartMenuDarkTheme;
    private int _startMenuWarmInFlight;
    private RulesManagerWindow? _rulesManagerWindow;
    private List<AppShortcutEntry> _shortcutsCache = new();
    private readonly List<DeskBoxWindow> _boxWindows = new();

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private PandaIncenseIconEngine? _trayIconEngine;
    private System.Windows.Forms.ToolStripMenuItem? _quickSearchMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _reorderMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _undoReorderMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _snapshotsMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _nativeSplitMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _showDesktopBoxMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _dblClickToggleMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _autoStartMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _takeoverMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _edgeAutoHideMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _multiBoxMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _lockBoxesMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _autoWpThemeMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _trayAnimMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _nextWallpaperMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _openWallpaperMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _wallpaperEnabledMenuItem;

    public bool IsDarkTheme => _isDarkTheme;
    public bool IsLayoutLocked => _config.LockAllBoxes;
    public bool IsWallpaperFeatureEnabled => _config.WallpaperFeatureEnabled;
    public bool ShowEdgeHintGlow => _config.ShowEdgeHintGlow;
    public bool HasWxWork => !string.IsNullOrWhiteSpace(_aggregator.WxWorkCacheRoot);

    private List<FileEntry> _recentCache = new();
    private List<FileEntry> _desktopCache = new();
    private List<FileEntry> _downloadsCache = new();
    private List<WallpaperEntry> _wallpaperCache = new();
    private List<OfficialInsiderPackItem> _catalogCache = new();
    private bool _isCatalogViewActive;

    private string _activeTab = "Recent";
    private string _activeSubFilter = "ALL";
    private bool _isDarkTheme;
    private System.Windows.Point _dragStartPoint;
    private bool _canStartDragOut;
    private bool _isDraggingOut;
    private bool _deferSingleSelectOnMouseUp;
    private FileEntry? _deferredClickItem;
    private WallpaperEntry? _wpPressedEntry;
    private bool _isExiting;
    private bool _hasCleanedUp;

    private double _expandedWidth = 436;
    private double _expandedHeight = 820;
    private double _expandedLeft;
    private double _expandedTop;

    public MainWindow()
    {
        InitializeComponent();

        _config = AppConfigService.Load();
        _aggregator = new FileAggregatorService(_config.WxWorkFileCacheRoot);
        _wallpapers = new WallpaperService();
        _windowHelper = new DesktopWindowHelper(this, registerHotkey: true);
        _desktopLayout = new NativeDesktopLayoutService();
        _geometrySaveTimer = new System.Threading.Timer(_ => Dispatcher.BeginInvoke(SaveWindowGeometry), null, Timeout.Infinite, Timeout.Infinite);
        _isElevated = CheckIsElevated();

        _edgeCollapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _edgeCollapseTimer.Tick += (_, _) =>
        {
            _edgeCollapseTimer.Stop();
            TryRollUpToEdge();
        };

        _wallpaperAutoTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _wallpaperAutoTimer.Tick += async (_, _) => await RunScheduledWallpaperCheckAsync();

        _newItemRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        _newItemRetryTimer.Tick += (_, _) =>
        {
            _newItemRetryTimer.Stop();
            _desktopLayout.ArrangeNewItemsIfAny();
        };

        _newItemArrangeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _newItemArrangeTimer.Tick += (_, _) =>
        {
            _newItemArrangeTimer.Stop();
            int moved = _desktopLayout.ArrangeNewItemsIfAny();
            if (moved == 0)
            {
                // Explorer sometimes inserts the ListView item slightly after FileSystemWatcher fires
                _newItemRetryTimer.Stop();
                _newItemRetryTimer.Start();
            }
        };

        _layoutPollTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(8000) };
        _layoutPollTimer.Tick += (_, _) =>
        {
            if (!_isSessionLocked && _config.NativeSplitDesktop && !_config.TakeoverNativeDesktop && _desktopLayout.HasItemCountChanged())
            {
                _desktopLayout.ArrangeNewItemsIfAny();
            }
        };

        _sharedEdgeProbeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(110) };
        _sharedEdgeProbeTimer.Tick += (_, _) => SharedEdgeProbeTick();

        _memoryTrimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(2200) };
        _memoryTrimTimer.Tick += (_, _) =>
        {
            _memoryTrimTimer.Stop();
            if (_isExiting || _isShowingFloatingDrawer) return;
            if (WallpaperDrawer.Visibility == Visibility.Visible || SettingsDrawer.Visibility == Visibility.Visible) return;
            GC.Collect(2, GCCollectionMode.Optimized, false);
            NativeDesktopService.TrimProcessWorkingSet();
        };

        _autoRuleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
        _autoRuleTimer.Tick += (_, _) =>
        {
            _autoRuleTimer.Stop();
            if (_isExiting || !_config.AutoApplyRulesOnNewDesktopFile || _config.ClassificationRules.Count == 0)
            {
                while (_pendingAutoRuleFiles.TryDequeue(out _)) { }
                return;
            }
            int moved = 0;
            var seenBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (_pendingAutoRuleFiles.TryDequeue(out var fp))
            {
                if (!seenBatch.Add(fp)) continue;
                var res = DesktopRuleService.ApplyRulesToSingleFile(fp, _config.ClassificationRules);
                if (res.Moved) moved++;
            }
            if (moved > 0)
            {
                RefreshDesktopData();
                if (_config.NativeSplitDesktop && !_config.TakeoverNativeDesktop)
                {
                    _desktopLayout.ArrangeNewItemsIfAny();
                }
            }
        };

        _trayAnimTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1400) };
        _trayAnimTimer.Tick += (_, _) =>
        {
            if (_isExiting || _isSessionLocked || _trayIcon == null || _trayIconEngine == null) return;
            try
            {
                bool burst = _trayIconEngine.IsBurstActive;
                if (!burst)
                {
                    if (_trayAnimTimer.Interval.TotalMilliseconds < 1000)
                        _trayAnimTimer.Interval = TimeSpan.FromMilliseconds(1400);
                    if (!_config.TrayAnimationEnabled && _trayIconEngine.Mode != TrayVisualMode.IconsHiddenQuiet)
                        return;
                    // Skip Explorer Shell_NotifyIcon IPC while a fullscreen game/video is active
                    if ((++_trayAnimTickCount % 4) == 0 && NativeDesktopService.IsForegroundWindowFullscreen())
                        return;
                }

                var nextIcon = _trayIconEngine.AdvanceFrame(_config.TrayAnimationEnabled);
                if (!ReferenceEquals(_trayIcon.Icon, nextIcon))
                {
                    _trayIcon.Icon = nextIcon;
                }

                if (burst && !_trayIconEngine.IsBurstActive)
                {
                    _trayAnimTimer.Interval = TimeSpan.FromMilliseconds(1400);
                }
            }
            catch { }
        };

        _aggregator.RecentChanged += () => Dispatcher.BeginInvoke(RefreshRecentData);
        _aggregator.DesktopChanged += () => Dispatcher.BeginInvoke(RefreshDesktopData);
        _aggregator.DesktopFileCreated += fp => Dispatcher.BeginInvoke(() =>
        {
            if (!_config.AutoApplyRulesOnNewDesktopFile || _config.ClassificationRules.Count == 0) return;
            _pendingAutoRuleFiles.Enqueue(fp);
            _autoRuleTimer.Stop();
            _autoRuleTimer.Start();
        });
        _aggregator.DownloadsChanged += () => Dispatcher.BeginInvoke(RefreshDownloadsData);
        _aggregator.ShortcutsChanged += () => Dispatcher.BeginInvoke(() =>
        {
            _shortcutsCache.Clear();
            RefreshLeftShortcuts();
        });
        _desktopLayout.NewItemDetected += () => Dispatcher.BeginInvoke(ScheduleNewItemArrange);
        _windowHelper.PeekToggleRequested += () => Dispatcher.BeginInvoke(TogglePeekMode);
        _windowHelper.ReorderDesktopRequested += () => Dispatcher.BeginInvoke(ReorderNativeDesktopNow);
        _windowHelper.QuickSearchRequested += () => Dispatcher.BeginInvoke(ToggleQuickSearchWindow);
        _windowHelper.GracefulExitRequested += () => Dispatcher.BeginInvoke(ExitApp);
        _windowHelper.ExplorerRestarted += () => Dispatcher.BeginInvoke(OnExplorerRestarted);
        _windowHelper.BlankDesktopDoubleClicked += (sx, sy) => Dispatcher.BeginInvoke(() => ToggleCleanScreenMode(sx, sy));
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _isDarkTheme = ResolveIsDarkTheme();
        ApplyThemeResources(_isDarkTheme);
        ApplyFontSizeResource(_config.FontSizeBase);

        SetupInitialBounds();
        BuildSubFilterChips();
        BuildContextMenus();
        SetupTrayIcon();
        TabDownloads.ToolTip = HasWxWork
            ? $"下载目录 + 当前活跃企微缓存\n账号: {_aggregator.ActiveWxWorkAccountLabel}\n路径: {_aggregator.WxWorkCacheRoot}"
            : "下载目录（未检测到企业微信缓存，已自动适配通用模式）";
    }

    private static bool CheckIsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Start()
    {
        if (_config.MultiBoxMode)
        {
            // Ensure native HWND exists for WM_HOTKEY / TaskbarCreated / WH_MOUSE_LL without ever showing MainWindow or creating a DWM Acrylic slab.
            new WindowInteropHelper(this).EnsureHandle();
            InitializeRuntime();
        }
        else
        {
            Show();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!_config.MultiBoxMode || IsVisible)
        {
            EnsureBackdropApplied();
        }
    }

    private void EnsureBackdropApplied()
    {
        if (_backdropApplied) return;
        BackdropHelper.ApplyWin11Acrylic(this, _isDarkTheme);
        _backdropApplied = true;
    }

    private bool ResolveIsDarkTheme()
    {
        if (_config.AutoThemeByWallpaper)
        {
            var wpDark = WallpaperService.AnalyzeIsDarkWallpaper(_config.CurrentWallpaperPath);
            if (wpDark.HasValue) return wpDark.Value;
        }
        return _config.ThemeMode switch
        {
            "Dark" => true,
            "Light" => false,
            _ => BackdropHelper.IsSystemDarkTheme()
        };
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General)
        {
            Dispatcher.BeginInvoke(() => SyncThemeToWallpaperIfEnabled(saveIfChanged: false));
        }
    }

    private void SyncThemeToWallpaperIfEnabled(bool saveIfChanged = false)
    {
        if (!_config.AutoThemeByWallpaper) return;
        var wpDark = WallpaperService.AnalyzeIsDarkWallpaper(_config.CurrentWallpaperPath);
        if (!wpDark.HasValue || wpDark.Value == _isDarkTheme) return;

        ApplyResolvedTheme(wpDark.Value);
        if (saveIfChanged) AppConfigService.Save(_config);
    }

    private void ApplyResolvedTheme(bool dark)
    {
        _isDarkTheme = dark;
        ApplyThemeResources(_isDarkTheme);
        if (_backdropApplied && IsVisible)
        {
            BackdropHelper.ApplyWin11Acrylic(this, _isDarkTheme);
        }

        foreach (var fe in _recentCache) fe.RefreshThemeBindings();
        foreach (var fe in _desktopCache) fe.RefreshThemeBindings();
        foreach (var fe in _downloadsCache) fe.RefreshThemeBindings();
        if (PinnedListBox.ItemsSource is IEnumerable<FileEntry> pinned)
        {
            foreach (var fe in pinned) fe.RefreshThemeBindings();
        }
        foreach (var b in _boxWindows) b.RefreshBackdrop();

        // Destroy singleton QuickSearchWindow & QuickPreviewWindow on theme change so next open picks up new brushes & icons
        if (_quickSearchWindow != null)
        {
            _quickSearchWindow.AllowPermanentClose = true;
            try { _quickSearchWindow.Close(); } catch { }
            _quickSearchWindow = null;
        }
        if (_activePreviewWindow != null)
        {
            _activePreviewWindow.AllowPermanentClose = true;
            try { _activePreviewWindow.Close(); } catch { }
            _activePreviewWindow = null;
        }
        _cachedStartMenuItemsUtc = DateTime.MinValue;
        WarmUpStartMenuAppsCacheAsync(force: true);
    }

    private void ApplyFontSizeResource(double size)
    {
        System.Windows.Application.Current.Resources["ListFontSize"] = Math.Clamp(size, 11.0, 14.5);
    }

    private void ApplyThemeResources(bool dark)
    {
        FileEntry.UseDarkPalette = dark;
        var res = System.Windows.Application.Current.Resources;

        if (dark)
        {
            // Cyber Taoism Dark Palette (玄墨赛博道观：深玄墨 + 赛博青玉 + 三清鎏金 + 朱砂)
            byte darkAlpha = (byte)Math.Clamp((int)Math.Round(_config.GlassOpacity * 255.0), 26, 234);
            byte inputAlpha = (byte)Math.Clamp((int)Math.Round(darkAlpha * 0.72), 26, 172);
            res["GlassTintBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(darkAlpha, 11, 16, 30));
            SetBrush(res, "DrawerBgBrush", "#FA0C111E");
            SetBrush(res, "GlassTopHighlightBrush", "#5522D3EE");
            SetBrush(res, "CardBorderBrush", "#4ED4A853");
            SetBrush(res, "SurfaceBrush", "Transparent");
            SetBrush(res, "SurfaceHoverBrush", "#2422D3EE");
            SetBrush(res, "SurfaceSelectedBrush", "#3A0891B2");
            SetBrush(res, "SubtleBgBrush", "#1CE2E8F0");
            SetBrush(res, "SubtleHoverBrush", "#3222D3EE");
            res["InputBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(inputAlpha, 15, 23, 40));
            SetBrush(res, "InputBorderBrush", "#3CD4A853");
            SetBrush(res, "TextPrimaryBrush", "#F8F6F0");
            SetBrush(res, "TextSecondaryBrush", "#CBD5E1");
            SetBrush(res, "TextMutedBrush", "#94A3B8");
            SetBrush(res, "TabActiveBgBrush", "#A8162238");
            SetBrush(res, "AccentBrush", "#22D3EE");
            SetBrush(res, "AccentSecondaryBrush", "#E11D48");
            SetBrush(res, "AccentGoldBrush", "#F5C451");
            SetBrush(res, "AccentSoftBrush", "#2822D3EE");
            SetBrush(res, "PinnedBgBrush", "#28F5C451");
            SetBrush(res, "PinnedBorderBrush", "#5CF5C451");
            SetBrush(res, "PinnedFgBrush", "#FDE047");
            SetBrush(res, "RowBorderBrush", "#1ED4A853");
            SetBrush(res, "MenuBgBrush", "#FA0E1526");
            SetBrush(res, "MenuBorderBrush", "#55D4A853");
            SetBrush(res, "MenuHoverBrush", "#2A22D3EE");
            SetBrush(res, "MenuSeparatorBrush", "#28D4A853");
            if (ThemeBtn != null) ThemeBtn.Content = "\uE706";
        }
        else
        {
            // Guochao Xuan-Paper Light Palette (国潮宣纸朱砂：暖宣纸 + 朱砂红 + 玄青玉 + 赤金)
            byte lightAlpha = (byte)Math.Clamp((int)Math.Round(_config.GlassOpacity * 255.0), 26, 238);
            byte inputAlpha = (byte)Math.Clamp((int)Math.Round(lightAlpha * 0.76), 28, 192);
            res["GlassTintBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(lightAlpha, 249, 246, 240));
            SetBrush(res, "DrawerBgBrush", "#FAFBF8F3");
            SetBrush(res, "GlassTopHighlightBrush", "#66F5C451");
            SetBrush(res, "CardBorderBrush", "#44B47B2B");
            SetBrush(res, "SurfaceBrush", "Transparent");
            SetBrush(res, "SurfaceHoverBrush", "#52FFFFFF");
            SetBrush(res, "SurfaceSelectedBrush", "#2BC81E2B");
            SetBrush(res, "SubtleBgBrush", "#1418181B");
            SetBrush(res, "SubtleHoverBrush", "#24C81E2B");
            res["InputBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(inputAlpha, 255, 253, 249));
            SetBrush(res, "InputBorderBrush", "#2C785E3A");
            SetBrush(res, "TextPrimaryBrush", "#18181B");
            SetBrush(res, "TextSecondaryBrush", "#4B5563");
            SetBrush(res, "TextMutedBrush", "#71717A");
            SetBrush(res, "TabActiveBgBrush", "#D8FFFFFF");
            SetBrush(res, "AccentBrush", "#C81E2B");
            SetBrush(res, "AccentSecondaryBrush", "#0E7490");
            SetBrush(res, "AccentGoldBrush", "#B47B2B");
            SetBrush(res, "AccentSoftBrush", "#1EC81E2B");
            SetBrush(res, "PinnedBgBrush", "#24F5C451");
            SetBrush(res, "PinnedBorderBrush", "#55B47B2B");
            SetBrush(res, "PinnedFgBrush", "#A16207");
            SetBrush(res, "RowBorderBrush", "#1A785E3A");
            SetBrush(res, "MenuBgBrush", "#FAFAF6EE");
            SetBrush(res, "MenuBorderBrush", "#44B47B2B");
            SetBrush(res, "MenuHoverBrush", "#1EC81E2B");
            SetBrush(res, "MenuSeparatorBrush", "#22785E3A");
            if (ThemeBtn != null) ThemeBtn.Content = "\uE708";
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        res[key] = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
    }

    public Rect GetCurrentWorkAreaDips()
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var screen = _windowHelper.Handle != IntPtr.Zero
                ? System.Windows.Forms.Screen.FromHandle(_windowHelper.Handle)
                : System.Windows.Forms.Screen.PrimaryScreen;
            if (screen != null && dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
            {
                var b = screen.WorkingArea;
                return new Rect(b.Left / dpi.DpiScaleX, b.Top / dpi.DpiScaleY, b.Width / dpi.DpiScaleX, b.Height / dpi.DpiScaleY);
            }
        }
        catch { }
        return SystemParameters.WorkArea;
    }

    public void SaveConfigDebounced() => _geometrySaveTimer.Change(500, Timeout.Infinite);

    public IEnumerable<Rect> GetSiblingBoxRects(DeskBoxWindow caller)
    {
        foreach (var b in _boxWindows)
        {
            if (ReferenceEquals(b, caller) || !b.IsVisible) continue;
            yield return new Rect(b.Left, b.Top, b.Width, b.Height);
        }
    }

    public List<FileEntry> LoadCustomFolderEntries(string folderPath)
    {
        var pinnedSet = new HashSet<string>(_config.PinnedPaths, StringComparer.OrdinalIgnoreCase);
        return _aggregator.LoadCustomFolderEntries(folderPath, pinnedSet, 150);
    }

    public int CountStaleDesktopFiles(List<FileEntry> desktopList)
    {
        var cutoff = DateTime.Now.AddDays(-_config.ArchiveStaleDays);
        return desktopList.Count(x => !x.IsDirectory && (x.ModifiedTime > x.CreatedTime ? x.ModifiedTime : x.CreatedTime) < cutoff);
    }

    public void TriggerArchiveOldDesktopFiles() => ArchiveOldFiles_Click(this, new RoutedEventArgs());
    public void OpenEntryPublic(FileEntry fe) => OpenEntry(fe);
    public void QuickPreviewEntryPublic(
        FileEntry fe,
        IReadOnlyList<FileEntry>? siblingList = null,
        int currentIndex = -1,
        Action<FileEntry>? onNavigateSelection = null,
        Action? onReturnFocus = null)
        => QuickPreviewEntry(fe, siblingList, currentIndex, onNavigateSelection, onReturnFocus);
    public void RevealInExplorerPublic(FileEntry fe) => RevealInExplorer(fe);
    public void TogglePinPublic(FileEntry fe) => TogglePin(fe);
    public void BatchTogglePinPublic(List<FileEntry> entries)
    {
        if (entries.Count == 1) TogglePin(entries[0]);
        else if (entries.Count > 1) BatchTogglePin(entries);
    }
    public void RecycleEntriesPublic(List<FileEntry> entries) => RecycleEntries(entries);
    public void RefreshAllDataPublic() => RefreshAllData();
    public bool ShouldShowEverythingHint => !_config.DismissEverythingHint && !PluginManagerService.IsListaryPresent();

    public void DismissEverythingHintPublic()
    {
        _config.DismissEverythingHint = true;
        AppConfigService.Save(_config);
    }

    public async Task<(bool Ok, string Message)> InstallEverythingPluginPublic(Action<string>? onProgress = null)
    {
        var probe = PluginManagerService.ProbeEverything();
        return await PluginManagerService.InstallOrUpdatePluginAsync("everything", isUpdate: probe.IsInstalled, onProgress);
    }

    public List<FileEntry> SearchOtherDrawersPublic(
        string[] tokens,
        string excludeBoxId,
        HashSet<string> alreadySeenPaths,
        int maxResults = 25)
    {
        var results = new List<FileEntry>();
        if (tokens.Length == 0 || maxResults <= 0) return results;

        static bool Matches(FileEntry fe, string[] toks)
        {
            foreach (var tok in toks)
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

        void Scan(IEnumerable<FileEntry> src)
        {
            foreach (var fe in src)
            {
                if (results.Count >= maxResults) return;
                if (string.IsNullOrWhiteSpace(fe.FullPath) || alreadySeenPaths.Contains(fe.FullPath)) continue;
                if (Matches(fe, tokens))
                {
                    alreadySeenPaths.Add(fe.FullPath);
                    results.Add(fe);
                }
            }
        }

        if (!string.Equals(excludeBoxId, "recent", StringComparison.OrdinalIgnoreCase)) Scan(_recentCache);
        if (!string.Equals(excludeBoxId, "desktop", StringComparison.OrdinalIgnoreCase)) Scan(_desktopCache);
        if (!string.Equals(excludeBoxId, "downloads", StringComparison.OrdinalIgnoreCase)) Scan(_downloadsCache);
        foreach (var box in _boxWindows)
        {
            if (box.BoxConfig.Kind == "Folder" && !string.Equals(box.BoxConfig.Id, excludeBoxId, StringComparison.OrdinalIgnoreCase))
            {
                Scan(box.GetCachedItems());
            }
        }
        return results
            .OrderByDescending(f => GetUsageBoostScore(f.FullPath))
            .ToList();
    }
    public void ExitPeekAllPublic()
    {
        if (_config.MultiBoxMode && _isMultiBoxPeeking) TogglePeekMode();
    }

    private void SetupInitialBounds()
    {
        var wa = SystemParameters.WorkArea;
        _expandedWidth = _config.WindowWidth is >= 340 and <= 720 ? _config.WindowWidth : 436;
        _expandedHeight = _config.WindowHeight is >= 500 ? Math.Min(_config.WindowHeight.Value, wa.Height - 20) : Math.Max(520, wa.Height - 20);
        _expandedLeft = _config.WindowLeft ?? (wa.Right - _expandedWidth - 10);
        _expandedTop = _config.WindowTop ?? (wa.Top + 10);

        ClampExpandedBounds(wa);

        Width = _expandedWidth;
        Height = _expandedHeight;
        Left = _expandedLeft;
        Top = _expandedTop;
    }

    private void SnapToRightFullHeight(bool save)
    {
        var wa = GetCurrentWorkAreaDips();
        _expandedWidth = _config.WindowWidth is >= 360 and <= 640 ? _config.WindowWidth : 436;
        _expandedHeight = Math.Max(520, wa.Height - 20);
        _expandedLeft = wa.Right - _expandedWidth - 10;
        _expandedTop = wa.Top + 10;

        if (!_config.IsCollapsed && !_isEdgeRolledUp)
        {
            Width = _expandedWidth;
            Height = _expandedHeight;
            Left = _expandedLeft;
            Top = _expandedTop;
        }
        if (save) SaveWindowGeometry();
    }

    private void ClampExpandedBounds(Rect wa)
    {
        if (_expandedWidth is < 340 or > 720) _expandedWidth = 436;
        if (_expandedHeight > wa.Height - 16) _expandedHeight = Math.Max(420, wa.Height - 20);
        if (_expandedLeft < wa.Left || _expandedLeft + 100 > wa.Right) _expandedLeft = wa.Right - _expandedWidth - 10;
        if (_expandedTop < wa.Top || _expandedTop + 100 > wa.Bottom) _expandedTop = wa.Top + 10;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var wa = GetCurrentWorkAreaDips();
            ClampExpandedBounds(wa);
            if (!_config.MultiBoxMode)
            {
                if (_isEdgeRolledUp)
                {
                    Left = wa.Right - 10;
                    Top = wa.Top + 80;
                    Height = Math.Max(220, wa.Height - 160);
                }
                else if (_config.IsCollapsed)
                {
                    Left = wa.Right - Width - 10;
                    Top = wa.Top + 10;
                }
                else
                {
                    Left = _expandedLeft;
                    Top = _expandedTop;
                    Width = _expandedWidth;
                    Height = _expandedHeight;
                }
                if (!_windowHelper.IsPeeking && IsVisible)
                {
                    _windowHelper.SetDesktopLayerMode(showWindow: false);
                }
            }
            _leftAppsWindow?.Reanchor();
            foreach (var b in _boxWindows)
            {
                b.ApplyPresetLayoutFromConfig();
                b.Reanchor();
            }
        });
    }

    private async void OnExplorerRestarted()
    {
        await Task.Delay(700);
        if (_isExiting) return;

        RebuildTrayIcon();
        if (_config.TakeoverNativeDesktop)
        {
            NativeDesktopService.HideNativeIcons();
            _leftAppsWindow?.Reanchor();
        }
        else if (_config.NativeSplitDesktop)
        {
            _isCleanScreenHidden = !NativeDesktopService.IsNativeIconsVisible();
            _desktopLayout.CaptureCurrentSnapshot();
        }
        if (!_windowHelper.IsPeeking && !_config.MultiBoxMode && IsVisible)
        {
            _windowHelper.SetDesktopLayerMode(showWindow: false);
        }
        foreach (var b in _boxWindows) b.Reanchor();
        SetStatus("检测到资源管理器重启，已自动完成托盘与桌面层自愈");
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        InitializeRuntime();
    }

    private void InitializeRuntime()
    {
        if (_runtimeInitialized) return;
        _runtimeInitialized = true;

        _windowHelper.Attach(showOnAttach: !_config.MultiBoxMode, enableSearchHotkey: _config.EnableQuickSearchHotkey);
        _windowHelper.SetDoubleCtrlQuickSearchEnabled(_config.EnableDoubleCtrlQuickSearch);
        _windowHelper.SetBlankDesktopDoubleClickEnabled(_config.DoubleClickDesktopToggle);
        HotkeyBadge.Text = _windowHelper.ActiveHotkeyLabel;
        if (_quickSearchMenuItem != null)
        {
            _quickSearchMenuItem.Text = $"🔍 全局搜索 ({_windowHelper.SearchHotkeyLabel})";
        }
        if (_reorderMenuItem != null)
        {
            _reorderMenuItem.Text = $"✨ 一键整理桌面图标 ({_windowHelper.ReorderHotkeyLabel})";
        }
        ThemeBtn.Content = _isDarkTheme ? "\uE706" : "\uE708";
        if (WallpaperBtn != null) WallpaperBtn.Visibility = _config.WallpaperFeatureEnabled ? Visibility.Visible : Visibility.Collapsed;
        _trayIconEngine?.SetIconsHidden(!NativeDesktopService.IsNativeIconsVisible());
        RefreshTrayIconImmediate();
        _trayAnimTimer.Start();

        var wa = GetCurrentWorkAreaDips();
        bool needInitialSplitReorder = false;
        bool shouldShowOnboarding = false;

        if (_config.IsFirstLaunch)
        {
            // First-time user: never silently rearrange desktop icons or hijack wallpaper
            _config.ConfigSchemaVersion = 350;
            _config.TakeoverNativeDesktop = false;
            _config.NativeSplitDesktop = true;
            _config.ShowDesktopBox = false;
            _config.WallpaperAutoMode = "Manual";
            _config.ShowEdgeHintGlow = true;
            if (_config.Boxes.Count == 0)
            {
                _config.Boxes = AppConfigService.CreateDefaultTopRollupBoxes(wa, showDesktopBox: false, hasWxWork: HasWxWork);
            }
            shouldShowOnboarding = true;
            AppConfigService.Save(_config);
        }
        else if (_config.ConfigSchemaVersion < 320)
        {
            // One-time seamless migration for existing pre-v3.2.0 users
            _config.ConfigSchemaVersion = 320;
            _config.TakeoverNativeDesktop = false;
            _config.NativeSplitDesktop = true;
            _config.ShowDesktopBox = false;
            needInitialSplitReorder = true;

            if (_config.Boxes.Count == 0)
            {
                _config.Boxes = AppConfigService.CreateDefaultTopRollupBoxes(wa, showDesktopBox: false, hasWxWork: HasWxWork);
            }
            else
            {
                var defaults2 = AppConfigService.CreateDefaultTopRollupBoxes(wa, showDesktopBox: false, hasWxWork: HasWxWork)
                    .ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var b in _config.Boxes)
                {
                    if (b.Id.Equals("desktop", StringComparison.OrdinalIgnoreCase))
                    {
                        b.IsVisible = false;
                    }
                    else if (defaults2.TryGetValue(b.Id, out var d))
                    {
                        b.Left = d.Left;
                        b.Top = d.Top;
                        b.IsVisible = true;
                    }
                }
            }
            AppConfigService.Save(_config);
        }

        if (_config.Boxes.Count == 0)
        {
            _config.Boxes = AppConfigService.CreateDefaultTopRollupBoxes(wa, _config.ShowDesktopBox, HasWxWork);
            AppConfigService.Save(_config);
        }
        else
        {
            var deskBox = _config.Boxes.FirstOrDefault(b => b.Id.Equals("desktop", StringComparison.OrdinalIgnoreCase));
            if (deskBox != null) deskBox.IsVisible = _config.ShowDesktopBox;
        }

        SyncTrayMenuChecks();

        if (_config.WindowLeft == null || _config.WindowHeight == null || _config.WindowHeight < 500 ||
            _config.WindowLeft < wa.Left || _config.WindowLeft + 100 > wa.Right)
        {
            SnapToRightFullHeight(save: true);
        }
        else if (!_config.IsCollapsed)
        {
            ClampExpandedBounds(wa);
            Width = _expandedWidth;
            Height = _expandedHeight;
            Left = _expandedLeft;
            Top = _expandedTop;
        }

        if (_config.MultiBoxMode)
        {
            if (_config.IsCollapsed)
            {
                _config.IsCollapsed = false;
                AppConfigService.Save(_config);
            }
            CollapsedView.Visibility = Visibility.Collapsed;
            EdgeStripView.Visibility = Visibility.Collapsed;
            CreateAndShowBoxWindows();
        }
        else if (_config.IsCollapsed)
        {
            ApplyCollapseState(true, save: false);
        }
        else if (_config.EdgeAutoHide)
        {
            RollUpToEdge();
        }

        ApplyTakeoverMode(_config.TakeoverNativeDesktop, save: false);
        _desktopLayout.SetEnabled(_config.NativeSplitDesktop && !_config.TakeoverNativeDesktop);
        _layoutPollTimer.Start();

        if (shouldShowOnboarding)
        {
            Dispatcher.BeginInvoke(() => ShowOnboardingWindow(isFirstRun: true), DispatcherPriority.ApplicationIdle);
        }
        else if (needInitialSplitReorder && _config.NativeSplitDesktop && !_config.TakeoverNativeDesktop)
        {
            _ = TriggerInitialSplitReorderAsync();
        }

        RefreshAllData();
        RefreshLeftShortcuts();

        if (_config.WallpaperFeatureEnabled)
        {
            _wallpaperAutoTimer.Start();
            _ = InitializeWallpapersBackgroundAsync();
        }

        // Auto-heal registry auto-start path if the user moved the single-file EXE to another folder
        AppConfigService.SyncAutoStartPathIfEnabled();

        // Quietly warm up Start Menu app icons in the background so Alt+Space opens in <10ms
        _ = Task.Run(async () =>
        {
            await Task.Delay(1800);
            if (!_isExiting) WarmUpStartMenuAppsCacheAsync();
        });

        // Low-priority daily silent GitHub release check (balloon notification only, zero auto-install)
        if (_config.AutoCheckUpdates && !string.Equals(_config.LastUpdateCheckDate, DateTime.Now.ToString("yyyy-MM-dd"), StringComparison.Ordinal))
        {
            _ = CheckForUpdatesSilentlyAsync();
        }
    }

    private async Task CheckForUpdatesSilentlyAsync()
    {
        try
        {
            await Task.Delay(15000);
            if (_isExiting) return;

            var res = await UpdateService.CheckForUpdatesAsync(_config, allowLocalBuild: false);
            _config.LastUpdateCheckDate = DateTime.Now.ToString("yyyy-MM-dd");

            if (res.HasUpdate && !string.Equals(_config.LastUpdateNotifiedVersion, res.LatestVersion, StringComparison.OrdinalIgnoreCase))
            {
                _config.LastUpdateNotifiedVersion = res.LatestVersion;
                AppConfigService.Save(_config);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        _trayIcon?.ShowBalloonTip(
                            4500,
                            $"发现熊猫烧香 {res.LatestVersion} 新版本",
                            "右键托盘点击「检查更新」或打开「关于」即可一键在线热更新",
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                    catch { }
                });
            }
            else
            {
                AppConfigService.Save(_config);
            }
        }
        catch { }
    }

    private void ShowOnboardingWindow(bool isFirstRun)
    {
        try
        {
            var dlg = new OnboardingWindow();
            dlg.ShowDialog();

            _config.HasCompletedOnboarding = true;
            _config.IsFirstLaunch = false;
            if (dlg.WantsAutoStart)
            {
                AppConfigService.SetAutoStart(true);
                if (_autoStartMenuItem != null) _autoStartMenuItem.Checked = true;
            }
            AppConfigService.Save(_config);

            if (dlg.WantsInitialReorder)
            {
                ReorderNativeDesktopNow();
            }

            if (isFirstRun)
            {
                try
                {
                    _trayIcon?.ShowBalloonTip(
                        4000,
                        "熊猫烧香已就绪",
                        $"移至顶边微光呼出抽屉 · 按 {_windowHelper.SearchHotkeyLabel} 全局搜索 · 右键托盘看更多",
                        System.Windows.Forms.ToolTipIcon.Info);
                }
                catch { }

                // Smoothly slide out the Recent drawer once so first-time users immediately see where it lives
                _ = Dispatcher.BeginInvoke(async () =>
                {
                    await Task.Delay(320);
                    if (_isExiting) return;
                    var recentBox = _boxWindows.FirstOrDefault(b => b.BoxConfig.Kind == "Recent");
                    recentBox?.ShowWelcomePeekOnce();
                }, DispatcherPriority.ApplicationIdle);
            }
        }
        catch { }
    }

    private async Task TriggerInitialSplitReorderAsync()
    {
        await Task.Delay(450);
        if (_isExiting || !_config.NativeSplitDesktop || _config.TakeoverNativeDesktop) return;
        await Dispatcher.InvokeAsync(ReorderNativeDesktopNow);
    }

    private void SyncTrayMenuChecks()
    {
        if (_nativeSplitMenuItem != null) _nativeSplitMenuItem.Checked = _config.NativeSplitDesktop;
        if (_showDesktopBoxMenuItem != null) _showDesktopBoxMenuItem.Checked = _config.ShowDesktopBox;
        if (_dblClickToggleMenuItem != null) _dblClickToggleMenuItem.Checked = _config.DoubleClickDesktopToggle;
        if (_takeoverMenuItem != null) _takeoverMenuItem.Checked = _config.TakeoverNativeDesktop;
        if (_trayAnimMenuItem != null) _trayAnimMenuItem.Checked = _config.TrayAnimationEnabled;
        if (_multiBoxMenuItem != null) _multiBoxMenuItem.Checked = _config.MultiBoxMode;
        if (_wallpaperEnabledMenuItem != null) _wallpaperEnabledMenuItem.Checked = _config.WallpaperFeatureEnabled;
        if (_nextWallpaperMenuItem != null) _nextWallpaperMenuItem.Visible = _config.WallpaperFeatureEnabled;
        if (_openWallpaperMenuItem != null) _openWallpaperMenuItem.Visible = _config.WallpaperFeatureEnabled;
        if (WallpaperBtn != null) WallpaperBtn.Visibility = _config.WallpaperFeatureEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshTrayIconImmediate()
    {
        if (_trayIcon == null || _trayIconEngine == null) return;
        try
        {
            _trayIcon.Icon = _config.TrayAnimationEnabled || _trayIconEngine.Mode == TrayVisualMode.IconsHiddenQuiet
                ? _trayIconEngine.CurrentIcon
                : _trayIconEngine.StaticFrame;
        }
        catch { }
    }

    private void ScheduleNewItemArrange()
    {
        if (!_config.NativeSplitDesktop || _config.TakeoverNativeDesktop) return;
        _newItemRetryTimer.Stop();
        _newItemArrangeTimer.Stop();
        _newItemArrangeTimer.Start();
    }

    public void ReorderNativeDesktopNow()
    {
        if (_config.TakeoverNativeDesktop)
        {
            SetNativeSplitDesktop(true, save: true);
        }

        if (!NativeDesktopService.IsNativeIconsVisible())
        {
            NativeDesktopService.RestoreNativeIcons(force: true);
            _desktopLayout.NotifyIconsRestored();
            _isCleanScreenHidden = false;
            _trayIconEngine?.SetIconsHidden(false);
            System.Threading.Thread.Sleep(150);
        }

        _trayIconEngine?.TriggerReorderBurst(8);
        _trayAnimTimer.Interval = TimeSpan.FromMilliseconds(240);
        if (!_trayAnimTimer.IsEnabled && !_isSessionLocked) _trayAnimTimer.Start();
        RefreshTrayIconImmediate();
        var result = _desktopLayout.ReorderAllIcons();
        SetStatus(result.Message);
    }

    public void SetNativeSplitDesktop(bool enable, bool save)
    {
        _config.NativeSplitDesktop = enable;
        if (enable && _config.TakeoverNativeDesktop)
        {
            ApplyTakeoverMode(false, save: false);
        }
        _desktopLayout.SetEnabled(enable && !_config.TakeoverNativeDesktop);
        if (enable && !_config.TakeoverNativeDesktop)
        {
            if (!NativeDesktopService.IsNativeIconsVisible())
            {
                NativeDesktopService.RestoreNativeIcons(force: true);
                _isCleanScreenHidden = false;
            }
            _desktopLayout.CaptureCurrentSnapshot();
            SetStatus("已开启原生桌面左右分栏（左软件 / 右文件，新文件自动归位）");
        }
        else
        {
            SetStatus("已关闭原生桌面自动分栏");
        }

        SyncTrayMenuChecks();
        if (save) AppConfigService.Save(_config);
    }

    public void SetShowDesktopBox(bool show, bool save)
    {
        _config.ShowDesktopBox = show;
        var deskBox = _config.Boxes.FirstOrDefault(b => b.Id.Equals("desktop", StringComparison.OrdinalIgnoreCase));
        if (deskBox == null && show)
        {
            var wa = GetCurrentWorkAreaDips();
            var def = AppConfigService.CreateDefaultTopRollupBoxes(wa, showDesktopBox: true)
                .FirstOrDefault(b => b.Id.Equals("desktop", StringComparison.OrdinalIgnoreCase));
            if (def != null)
            {
                _config.Boxes.Insert(Math.Min(1, _config.Boxes.Count), def);
                deskBox = def;
            }
        }
        if (deskBox != null)
        {
            deskBox.IsVisible = show;
        }

        if (_config.MultiBoxMode)
        {
            CreateAndShowBoxWindows();
        }

        SyncTrayMenuChecks();
        if (save) AppConfigService.Save(_config);
        SetStatus(show ? "已开启顶部「桌面文件」抽屉" : "已关闭顶部「桌面文件」抽屉（使用原生桌面）");
    }

    public void SetDoubleClickDesktopToggle(bool enable, bool save)
    {
        _config.DoubleClickDesktopToggle = enable;
        _windowHelper.SetBlankDesktopDoubleClickEnabled(enable);
        SyncTrayMenuChecks();
        if (save) AppConfigService.Save(_config);
    }

    // === v3.0 Multi-Box Manager ===

    private void CreateAndShowBoxWindows()
    {
        DisposeBoxWindows();
        foreach (var boxCfg in _config.Boxes)
        {
            if (!boxCfg.IsVisible) continue;
            if (boxCfg.Kind == "Folder" && (string.IsNullOrWhiteSpace(boxCfg.FolderPath) || !Directory.Exists(boxCfg.FolderPath)))
                continue;

            var win = new DeskBoxWindow(this, boxCfg);
            _boxWindows.Add(win);
            win.Show();
        }
        PushCachesToBoxWindows();
        SyncSharedEdgeProbeTimer();
    }

    private void DisposeBoxWindows()
    {
        foreach (var b in _boxWindows)
        {
            b.CleanDispose();
            b.Close();
        }
        _boxWindows.Clear();
        SyncSharedEdgeProbeTimer();
    }

    private void PushCachesToBoxWindows()
    {
        foreach (var b in _boxWindows)
        {
            switch (b.BoxConfig.Kind)
            {
                case "Recent": b.UpdateData(_recentCache); break;
                case "Desktop": b.UpdateData(_desktopCache); break;
                case "Downloads": b.UpdateData(_downloadsCache); break;
                case "Folder": b.RefreshCustomFolderData(); break;
            }
        }
    }

    public void SetMultiBoxMode(bool enable)
    {
        if (_config.MultiBoxMode == enable) return;
        _config.MultiBoxMode = enable;
        if (_multiBoxMenuItem != null) _multiBoxMenuItem.Checked = enable;

        if (enable)
        {
            if (_config.Boxes.Count == 0)
            {
                _config.Boxes = AppConfigService.CreateDefaultTopRollupBoxes(GetCurrentWorkAreaDips(), _config.ShowDesktopBox);
            }
            if (_config.LayoutPreset == "SingleWindow")
            {
                _config.LayoutPreset = "TopRollup";
                AppConfigService.ApplyTopRollupPreset(_config.Boxes, GetCurrentWorkAreaDips(), _config.ShowDesktopBox);
            }
            _config.IsCollapsed = false;
            _isShowingFloatingDrawer = false;
            CollapsedView.Visibility = Visibility.Collapsed;
            EdgeStripView.Visibility = Visibility.Collapsed;
            WallpaperDrawer.Visibility = Visibility.Collapsed;
            SettingsDrawer.Visibility = Visibility.Collapsed;
            SetLegacyContentVisible(true);
            MainListBox.ItemsSource = null;
            PinnedListBox.ItemsSource = null;
            _windowHelper.ResetPeekFlagWithoutShow();
            Hide();
            CreateAndShowBoxWindows();
        }
        else
        {
            _config.LayoutPreset = "SingleWindow";
            DisposeBoxWindows();
            _isMultiBoxPeeking = false;
            _isShowingFloatingDrawer = false;
            WallpaperDrawer.Visibility = Visibility.Collapsed;
            SettingsDrawer.Visibility = Visibility.Collapsed;
            Grid.SetRow(WallpaperDrawer, 1);
            Grid.SetRowSpan(WallpaperDrawer, 6);
            Grid.SetRow(SettingsDrawer, 1);
            Grid.SetRowSpan(SettingsDrawer, 6);
            SetLegacyContentVisible(true);
            Show();
            EnsureBackdropApplied();
            BackdropHelper.SetBlurEnabled(this, true);
            if (!_config.IsCollapsed && !_isEdgeRolledUp)
            {
                SnapToRightFullHeight(save: false);
            }
            _windowHelper.SetDesktopLayerMode(showWindow: true);
            UpdateModeVisuals();
            UpdateMainResizeGrips();
            RefreshAllData();
        }

        SyncTrayMenuChecks();
        AppConfigService.Save(_config);
    }

    public void SetLayoutLocked(bool locked)
    {
        _config.LockAllBoxes = locked;
        if (_lockBoxesMenuItem != null) _lockBoxesMenuItem.Checked = locked;
        foreach (var b in _boxWindows) b.ApplyLockState(locked);
        AppConfigService.Save(_config);
    }

    public void ApplyBoxLayoutPreset(string presetName)
    {
        if (presetName == "SingleWindow")
        {
            _config.LayoutPreset = "SingleWindow";
            SetMultiBoxMode(false);
            return;
        }

        var wa = GetCurrentWorkAreaDips();
        if (_config.Boxes.Count == 0)
        {
            _config.Boxes = AppConfigService.CreateDefaultTopRollupBoxes(wa, _config.ShowDesktopBox);
        }

        if (presetName == "RightVertical")
        {
            AppConfigService.ApplyRightVerticalPreset(_config.Boxes, wa, _config.ShowDesktopBox);
            _config.LayoutPreset = "RightVertical";
        }
        else if (presetName == "RightTwoCol")
        {
            AppConfigService.ApplyRightTwoColPreset(_config.Boxes, wa, _config.ShowDesktopBox);
            _config.LayoutPreset = "RightTwoCol";
        }
        else
        {
            AppConfigService.ApplyTopRollupPreset(_config.Boxes, wa, _config.ShowDesktopBox);
            _config.LayoutPreset = "TopRollup";
        }

        AppConfigService.Save(_config);

        if (!_config.MultiBoxMode)
        {
            SetMultiBoxMode(true);
            return;
        }

        CreateAndShowBoxWindows();
    }

    public void PromptCreateFolderBox()
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择要固定到桌面的工作文件夹（生成独立毛玻璃格子）",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
            return;

        string folder = dlg.SelectedPath;
        if (!Directory.Exists(folder)) return;

        var existing = _config.Boxes.FirstOrDefault(b =>
            b.Kind == "Folder" && string.Equals(b.FolderPath, folder, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.IsVisible = true;
            if (!_config.MultiBoxMode) SetMultiBoxMode(true);
            else CreateAndShowBoxWindows();
            return;
        }

        var wa = GetCurrentWorkAreaDips();
        int customCount = _config.Boxes.Count(b => b.Kind == "Folder");
        string title = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(title)) title = folder;

        var newCfg = new DeskBoxConfig
        {
            Id = "folder_" + Guid.NewGuid().ToString("N")[..8],
            Title = title,
            Kind = "Folder",
            FolderPath = folder,
            Left = wa.Left + 220 + (customCount % 3) * 380,
            Top = wa.Top + 60 + (customCount / 3) * 52,
            Width = 370,
            Height = 520,
            IsRolledUp = false,
            AutoRollUpOnLeave = true,
            EdgeDockMode = "None",
            SubFilter = "ALL",
            IsVisible = true
        };

        _config.Boxes.Add(newCfg);
        AppConfigService.Save(_config);

        if (!_config.MultiBoxMode)
        {
            SetMultiBoxMode(true);
        }
        else
        {
            var win = new DeskBoxWindow(this, newCfg);
            _boxWindows.Add(win);
            win.Show();
        }
    }

    public void RemoveCustomFolderBox(string boxId)
    {
        var target = _boxWindows.FirstOrDefault(b => b.BoxConfig.Id.Equals(boxId, StringComparison.OrdinalIgnoreCase));
        if (target != null)
        {
            target.CleanDispose();
            target.Close();
            _boxWindows.Remove(target);
        }
        _config.Boxes.RemoveAll(b => b.Id.Equals(boxId, StringComparison.OrdinalIgnoreCase));
        AppConfigService.Save(_config);
    }

    public void OpenFloatingDrawer(string drawerName)
    {
        if (_config.MultiBoxMode)
        {
            _isShowingFloatingDrawer = true;
            var wa = GetCurrentWorkAreaDips();
            CollapsedView.Visibility = Visibility.Collapsed;
            EdgeStripView.Visibility = Visibility.Collapsed;
            ExpandedView.Visibility = Visibility.Visible;
            // Full-bleed drawer in Multi-Box mode so the legacy single-window header bar ("收起" etc.) never appears.
            Grid.SetRow(WallpaperDrawer, 0);
            Grid.SetRowSpan(WallpaperDrawer, 7);
            Grid.SetRow(SettingsDrawer, 0);
            Grid.SetRowSpan(SettingsDrawer, 7);
            UpdateMainResizeGrips();
            double defaultW = Math.Min(540.0, Math.Max(420.0, wa.Width - 36));
            double defaultH = Math.Min(740.0, Math.Max(440.0, wa.Height - 50));
            double targetW = _config.FloatingDrawerWidth.HasValue
                ? Math.Clamp(_config.FloatingDrawerWidth.Value, 420.0, Math.Min(1180.0, Math.Max(480.0, wa.Width - 36)))
                : defaultW;
            double targetH = _config.FloatingDrawerHeight.HasValue
                ? Math.Clamp(_config.FloatingDrawerHeight.Value, 420.0, Math.Max(440.0, wa.Height - 28))
                : defaultH;
            Width = targetW;
            Height = targetH;
            Left = wa.Left + Math.Max(8, (wa.Width - Width) / 2.0);
            Top = wa.Top + Math.Max(8, (wa.Height - Height) / 2.0);
            Show();
            EnsureBackdropApplied();
            BackdropHelper.SetBlurEnabled(this, true);
            _windowHelper.SetPeekTopmostMode();
        }
        else
        {
            Grid.SetRow(WallpaperDrawer, 1);
            Grid.SetRowSpan(WallpaperDrawer, 6);
            Grid.SetRow(SettingsDrawer, 1);
            Grid.SetRowSpan(SettingsDrawer, 6);
            EnsureExpandedVisible();
        }

        if (drawerName == "Wallpaper") OpenWallpaperDrawer();
        else OpenSettingsDrawerInternal();
    }

    // === v3.2.0: Blank-desktop double-click toggle all native desktop icons (with icon hit-test guard) ===

    private void ToggleCleanScreenMode(int screenX, int screenY)
    {
        if (!_config.DoubleClickDesktopToggle) return;

        if (!_config.TakeoverNativeDesktop)
        {
            if (NativeDesktopService.IsNativeIconsVisible())
            {
                // Guard: never hide desktop when user double-clicks an actual icon to open it
                if (screenX >= 0 && screenY >= 0 && NativeDesktopLayoutService.IsPointOnAnyDesktopIcon(screenX, screenY))
                {
                    return;
                }
                if (NativeDesktopService.HideNativeIcons())
                {
                    _isCleanScreenHidden = true;
                    _trayIconEngine?.SetIconsHidden(true);
                    RefreshTrayIconImmediate();
                }
            }
            else
            {
                NativeDesktopService.RestoreNativeIcons(force: true);
                _desktopLayout.NotifyIconsRestored();
                _isCleanScreenHidden = false;
                _trayIconEngine?.SetIconsHidden(false);
                RefreshTrayIconImmediate();
                if (_config.NativeSplitDesktop)
                {
                    ScheduleNewItemArrange();
                }
            }
            return;
        }

        // Legacy Takeover mode fallback
        _isCleanScreenHidden = !_isCleanScreenHidden;
        if (_isCleanScreenHidden)
        {
            Hide();
            _leftAppsWindow?.Hide();
            foreach (var b in _boxWindows) b.Hide();
        }
        else
        {
            if (_config.MultiBoxMode)
            {
                foreach (var b in _boxWindows)
                {
                    b.Show();
                    b.Reanchor();
                }
            }
            else
            {
                Show();
                if (!_windowHelper.IsPeeking) _windowHelper.SetDesktopLayerMode();
            }
            if (_config.TakeoverNativeDesktop && _leftAppsWindow != null)
            {
                _leftAppsWindow.Show();
                _leftAppsWindow.Reanchor();
            }
            SetStatus("已退出清屏模式");
        }
    }

    private void ToggleNativeIconsVisibilityFromTray()
    {
        if (_config.TakeoverNativeDesktop)
        {
            ToggleCleanScreenMode(-1, -1);
            return;
        }

        if (NativeDesktopService.IsNativeIconsVisible())
        {
            if (NativeDesktopService.HideNativeIcons())
            {
                _isCleanScreenHidden = true;
                _trayIconEngine?.SetIconsHidden(true);
                RefreshTrayIconImmediate();
            }
        }
        else
        {
            NativeDesktopService.RestoreNativeIcons(force: true);
            _desktopLayout.NotifyIconsRestored();
            _isCleanScreenHidden = false;
            _trayIconEngine?.SetIconsHidden(false);
            RefreshTrayIconImmediate();
            if (_config.NativeSplitDesktop)
            {
                ScheduleNewItemArrange();
            }
        }
    }

    // === P1: Edge Auto-Hide (Roll-up) ===

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_config.MultiBoxMode) return;
        _edgeCollapseTimer.Stop();
        if (_isEdgeRolledUp)
        {
            UnrollFromEdge();
        }
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_config.MultiBoxMode) return;
        if (_config.EdgeAutoHide && !_config.IsCollapsed && !_isEdgeRolledUp && CanAutoRollUp())
        {
            _edgeCollapseTimer.Stop();
            _edgeCollapseTimer.Start();
        }
    }

    private bool CanAutoRollUp()
    {
        if (_config.MultiBoxMode || _isShowingFloatingDrawer) return false;
        if (_windowHelper.IsPeeking) return false;
        if (WallpaperDrawer.Visibility == Visibility.Visible || SettingsDrawer.Visibility == Visibility.Visible) return false;
        if (SearchBox.IsFocused) return false;
        if (MainListBox.ContextMenu?.IsOpen == true || PinnedListBox.ContextMenu?.IsOpen == true) return false;
        return true;
    }

    private void TryRollUpToEdge()
    {
        if (_config.MultiBoxMode || !_config.EdgeAutoHide || _config.IsCollapsed || _isEdgeRolledUp || IsMouseOver) return;
        if (!CanAutoRollUp()) return;
        RollUpToEdge();
    }

    private void RollUpToEdge()
    {
        if (_config.MultiBoxMode) return;
        var wa = GetCurrentWorkAreaDips();
        if (!_isEdgeRolledUp && !_config.IsCollapsed)
        {
            _expandedWidth = Width;
            _expandedHeight = Height;
            _expandedLeft = Left;
            _expandedTop = Top;
        }
        _isEdgeRolledUp = true;
        ExpandedView.Visibility = Visibility.Collapsed;
        CollapsedView.Visibility = Visibility.Collapsed;
        EdgeStripView.Visibility = Visibility.Visible;
        UpdateMainResizeGrips();
        MinWidth = 10;
        MinHeight = 160;
        Width = 10;
        Height = Math.Max(220, wa.Height - 160);
        Left = wa.Right - 10;
        Top = wa.Top + 80;
    }

    private void UnrollFromEdge()
    {
        if (!_isEdgeRolledUp) return;
        var wa = GetCurrentWorkAreaDips();
        _isEdgeRolledUp = false;
        EdgeStripView.Visibility = Visibility.Collapsed;
        ExpandedView.Visibility = Visibility.Visible;
        UpdateMainResizeGrips();
        MinWidth = 340;
        MinHeight = 420;
        Width = _expandedWidth;
        Height = _expandedHeight;
        Left = wa.Right - _expandedWidth - 10;
        Top = Math.Clamp(_expandedTop, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - _expandedHeight - 8));
    }

    private void UpdateMainResizeGrips()
    {
        bool canResize = (!_config.MultiBoxMode && !_config.IsCollapsed && !_isEdgeRolledUp)
                         || (_config.MultiBoxMode && _isShowingFloatingDrawer);
        MainResizeGripsLayer.Visibility = canResize ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MainResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        bool isFloating = _config.MultiBoxMode && _isShowingFloatingDrawer;
        bool isLegacy = !_config.MultiBoxMode && !_config.IsCollapsed && !_isEdgeRolledUp;
        if (!isFloating && !isLegacy) return;
        if (sender is not Thumb thumb || thumb.Tag is not string dir) return;

        var wa = GetCurrentWorkAreaDips();
        double minW = isFloating ? 420.0 : 340.0;
        double maxW = isFloating ? Math.Min(1180.0, Math.Max(480.0, wa.Width - 36)) : 720.0;
        double minH = 420.0;
        double maxH = isFloating ? Math.Max(440.0, wa.Height - 28) : Math.Max(420.0, wa.Height - 20);

        if (dir.Contains('R'))
        {
            Width = Math.Clamp(Width + e.HorizontalChange, minW, Math.Min(maxW, wa.Right - Left));
        }
        if (dir.Contains('L'))
        {
            double right = Left + Width;
            double nextW = Math.Clamp(Width - e.HorizontalChange, minW, Math.Min(maxW, right - wa.Left));
            Left = right - nextW;
            Width = nextW;
        }
        if (dir.Contains('B'))
        {
            Height = Math.Clamp(Height + e.VerticalChange, minH, Math.Min(maxH, wa.Bottom - Top));
        }
        if (dir.Contains('T'))
        {
            double bottom = Top + Height;
            double nextH = Math.Clamp(Height - e.VerticalChange, minH, Math.Min(maxH, bottom - wa.Top));
            Top = bottom - nextH;
            Height = nextH;
        }
    }

    private void MainResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_config.MultiBoxMode && _isShowingFloatingDrawer)
        {
            _config.FloatingDrawerWidth = Math.Round(Width, 1);
            _config.FloatingDrawerHeight = Math.Round(Height, 1);
            AppConfigService.Save(_config);
            return;
        }
        SaveWindowGeometry();
    }

    private void EdgeStrip_MouseDown(object sender, MouseButtonEventArgs e) => UnrollFromEdge();

    // === Takeover & Left Apps ===

    private void ApplyTakeoverMode(bool enableTakeover, bool save)
    {
        _config.TakeoverNativeDesktop = enableTakeover;
        if (enableTakeover && _config.NativeSplitDesktop)
        {
            _config.NativeSplitDesktop = false;
            _desktopLayout.SetEnabled(false);
        }
        SyncTrayMenuChecks();

        if (enableTakeover)
        {
            NativeDesktopService.HideNativeIcons();
            if (_leftAppsWindow == null)
            {
                _leftAppsWindow = new LeftAppsWindow(
                    msg => Dispatcher.BeginInvoke(() => SetStatus(msg)),
                    () => Dispatcher.BeginInvoke(RefreshLeftShortcuts),
                    () => Dispatcher.BeginInvoke(ToggleLeftShortcutGrouping),
                    order => Dispatcher.BeginInvoke(() => SaveLeftShortcutOrder(order)),
                    () => Dispatcher.BeginInvoke(ResetLeftShortcutOrder));
                _leftAppsWindow.Show();
            }
            else if (!_isCleanScreenHidden)
            {
                _leftAppsWindow.Show();
                _leftAppsWindow.Reanchor();
            }
            RefreshLeftShortcuts();
            SetStatus(_isElevated
                ? $"⚠ 管理员权限运行中（请点右上角 ⚙ 一键恢复普通权限）· 企微 {_aggregator.ActiveWxWorkAccountLabel}"
                : $"旧版接管模式 · 企微 {_aggregator.ActiveWxWorkAccountLabel}");
        }
        else
        {
            _leftAppsWindow?.Hide();
            NativeDesktopService.RestoreNativeIcons(force: true);
            _isCleanScreenHidden = false;
            if (_config.NativeSplitDesktop)
            {
                _desktopLayout.SetEnabled(true);
            }
            SetStatus("已启用 Windows 原生桌面图标显示");
        }

        if (save) AppConfigService.Save(_config);
    }

    private void ToggleLeftShortcutGrouping()
    {
        _config.GroupLeftShortcuts = !_config.GroupLeftShortcuts;
        _config.LeftShortcutOrder.Clear();
        AppConfigService.Save(_config);
        RefreshLeftShortcuts();
        SetStatus(_config.GroupLeftShortcuts ? "左侧软件已切换为：常用/游戏分组排序" : "左侧软件已切换为：名称字母排序");
    }

    private void SaveLeftShortcutOrder(List<string> orderKeys)
    {
        _config.LeftShortcutOrder = orderKeys;
        AppConfigService.Save(_config);
    }

    private void ResetLeftShortcutOrder()
    {
        _config.LeftShortcutOrder.Clear();
        AppConfigService.Save(_config);
        RefreshLeftShortcuts();
        SetStatus("已重置左侧图标顺序为默认排列");
    }

    // === Closing & Geometry ===

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _ = OnSystemPowerResumedAsync();
        }
    }

    private async Task OnSystemPowerResumedAsync()
    {
        await Task.Delay(1500);
        if (_isExiting) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (_isExiting) return;
            NativeDesktopService.InvalidateDesktopShellCache();
            _windowHelper.RefreshDesktopShellCache();
            foreach (var b in _boxWindows) b.Reanchor();
            if (_config.TakeoverNativeDesktop) _leftAppsWindow?.Reanchor();
            else if (!_config.MultiBoxMode && !_windowHelper.IsPeeking && IsVisible)
            {
                _windowHelper.SetDesktopLayerMode(showWindow: false);
            }
            SyncSharedEdgeProbeTimer();
        });
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _isSessionLocked = true;
            _trayAnimTimer.Stop();
            _sharedEdgeProbeTimer.Stop();
            _layoutPollTimer.Stop();
            _windowHelper.SetSessionLocked(true);
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _isSessionLocked = false;
            _windowHelper.SetSessionLocked(false);
            if (!_isExiting)
            {
                _trayAnimTimer.Start();
                _layoutPollTimer.Start();
                SyncSharedEdgeProbeTimer();
            }
        }
    }

    public void SyncSharedEdgeProbeTimer()
    {
        if (_isExiting || _isSessionLocked || !_config.MultiBoxMode)
        {
            _sharedEdgeProbeTimer.Stop();
            return;
        }
        bool anyNeeds = _boxWindows.Any(b => b.NeedsCursorProbe);
        if (anyNeeds)
        {
            if (!_sharedEdgeProbeTimer.IsEnabled) _sharedEdgeProbeTimer.Start();
        }
        else
        {
            _sharedEdgeProbeTimer.Stop();
        }
    }

    private void SharedEdgeProbeTick()
    {
        if (_isExiting || _isSessionLocked || !_config.MultiBoxMode || _boxWindows.Count == 0)
        {
            _sharedEdgeProbeTimer.Stop();
            return;
        }
        if (!GetCursorPos(out var raw)) return;
        bool? fullscreenCache = null;
        for (int i = 0; i < _boxWindows.Count; i++)
        {
            _boxWindows[i].ProbeCursorTick(raw.X, raw.Y, ref fullscreenCache);
        }
    }

    private void ScheduleMemoryTrim(int delayMs = 2200)
    {
        _memoryTrimTimer.Stop();
        _memoryTrimTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, delayMs));
        _memoryTrimTimer.Start();
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        NativeDesktopService.RestoreNativeIcons(force: _config.TakeoverNativeDesktop || _isCleanScreenHidden || NativeDesktopService.HiddenByUs);
    }

    private void PerformFinalCleanup()
    {
        if (_hasCleanedUp) return;
        _hasCleanedUp = true;

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _edgeCollapseTimer.Stop();
        _sharedEdgeProbeTimer.Stop();
        _memoryTrimTimer.Stop();
        _wallpaperAutoTimer.Stop();
        _newItemArrangeTimer.Stop();
        _newItemRetryTimer.Stop();
        _layoutPollTimer.Stop();
        _trayAnimTimer.Stop();
        _autoRuleTimer.Stop();
        _geometrySaveTimer.Dispose();
        SaveWindowGeometry();

        if (_aboutWindow != null)
        {
            try { _aboutWindow.Close(); } catch { }
            _aboutWindow = null;
        }

        if (_quickSearchWindow != null)
        {
            _quickSearchWindow.AllowPermanentClose = true;
            try { _quickSearchWindow.Close(); } catch { }
            _quickSearchWindow = null;
        }

        if (_rulesManagerWindow != null)
        {
            try { _rulesManagerWindow.Close(); } catch { }
            _rulesManagerWindow = null;
        }

        if (_activePreviewWindow != null)
        {
            _activePreviewWindow.AllowPermanentClose = true;
            try { _activePreviewWindow.Close(); } catch { }
            _activePreviewWindow = null;
        }
        ShellPreviewAnchorPool.ReleaseAll();

        if (_leftAppsWindow != null)
        {
            _leftAppsWindow.CleanDispose();
            try { _leftAppsWindow.Close(); } catch { }
            _leftAppsWindow = null;
        }

        DisposeBoxWindows();

        // Always restore native desktop icons on exit if hidden by us (Takeover or Clean-Screen)
        NativeDesktopService.RestoreNativeIcons(force: _config.TakeoverNativeDesktop || _isCleanScreenHidden || NativeDesktopService.HiddenByUs);
        _desktopLayout.Dispose();
        _windowHelper.Dispose();
        _aggregator.Dispose();

        DisposeTrayIcon();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isExiting)
        {
            e.Cancel = true;
            if (_config.MultiBoxMode && _isShowingFloatingDrawer)
            {
                CloseDrawers_Click(this, new RoutedEventArgs());
            }
            else if (!_config.MultiBoxMode)
            {
                ApplyCollapseState(true, save: true);
            }
            else
            {
                _windowHelper.ResetPeekFlagWithoutShow();
                Hide();
            }
            return;
        }

        PerformFinalCleanup();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsLoaded && !_config.MultiBoxMode && !_isShowingFloatingDrawer && !_config.IsCollapsed && !_isEdgeRolledUp)
        {
            _expandedWidth = Width;
            _expandedHeight = Height;
            _geometrySaveTimer.Change(600, Timeout.Infinite);
        }
    }

    private void Window_LocationChanged(object? sender, EventArgs e)
    {
        if (IsLoaded && !_config.MultiBoxMode && !_isShowingFloatingDrawer && !_config.IsCollapsed && !_isEdgeRolledUp)
        {
            _expandedLeft = Left;
            _expandedTop = Top;
            _geometrySaveTimer.Change(600, Timeout.Infinite);
        }
    }

    private void SaveWindowGeometry()
    {
        if (!_config.MultiBoxMode && !_isShowingFloatingDrawer && !_config.IsCollapsed && !_isEdgeRolledUp)
        {
            _config.WindowLeft = Left;
            _config.WindowTop = Top;
            _config.WindowWidth = Width;
            _config.WindowHeight = Height;
        }
        AppConfigService.Save(_config);
    }

    // === Dynamic Panda Incense Tray Icon (with Explorer-restart rebuild support) ===

    private void DisposeTrayIcon()
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _trayIconEngine?.Dispose();
        _trayIconEngine = null;
    }

    private void RebuildTrayIcon()
    {
        DisposeTrayIcon();
        SetupTrayIcon();
    }

    private void SetupTrayIcon()
    {
        _trayIconEngine = new PandaIncenseIconEngine();
        _trayIconEngine.SetIconsHidden(!NativeDesktopService.IsNativeIconsVisible());

        string tip = _isElevated
            ? $"{AppInfo.AppName} {AppInfo.Version} (管理员模式-点设置修复)"
            : $"{AppInfo.AppName} {AppInfo.Version} · 左键呼出抽屉 · {_windowHelper.SearchHotkeyLabel} 搜索";

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _config.TrayAnimationEnabled || _trayIconEngine.Mode == TrayVisualMode.IconsHiddenQuiet
                ? _trayIconEngine.CurrentIcon
                : _trayIconEngine.StaticFrame,
            Text = AppInfo.SafeTrayText(tip),
            Visible = true
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == System.Windows.Forms.MouseButtons.Left)
            {
                Dispatcher.BeginInvoke(TogglePeekMode);
            }
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();

        // Top-level high-frequency actions (slim, zero overwhelm)
        _quickSearchMenuItem = new System.Windows.Forms.ToolStripMenuItem($"🔍 全局搜索 ({_windowHelper.SearchHotkeyLabel})");
        _quickSearchMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(ToggleQuickSearchWindow);
        menu.Items.Add(_quickSearchMenuItem);

        menu.Items.Add($"📂 呼出 / 隐藏抽屉 ({_windowHelper.ActiveHotkeyLabel})", null, (_, _) => Dispatcher.BeginInvoke(TogglePeekMode));

        _reorderMenuItem = new System.Windows.Forms.ToolStripMenuItem($"✨ 一键整理桌面图标 ({_windowHelper.ReorderHotkeyLabel})");
        _reorderMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(ReorderNativeDesktopNow);
        menu.Items.Add(_reorderMenuItem);

        menu.Items.Add("👁 隐藏 / 显示桌面图标", null, (_, _) => Dispatcher.BeginInvoke(ToggleNativeIconsVisibilityFromTray));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        // Submenu 1: Desktop Organize & Snapshots
        var desktopSub = new System.Windows.Forms.ToolStripMenuItem("桌面整理与快照");
        _undoReorderMenuItem = new System.Windows.Forms.ToolStripMenuItem("↩ 撤销上次重排（暂无快照）");
        _undoReorderMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(UndoReorderDesktopNow);
        desktopSub.DropDownItems.Add(_undoReorderMenuItem);

        _snapshotsMenuItem = new System.Windows.Forms.ToolStripMenuItem("💾 布局快照");
        _snapshotsMenuItem.DropDownOpening += (_, _) => PopulateSnapshotsSubMenu();
        desktopSub.DropDownItems.Add(_snapshotsMenuItem);

        desktopSub.DropDownOpening += (_, _) =>
        {
            if (_undoReorderMenuItem != null)
            {
                bool canUndo = _desktopLayout.HasUndoSnapshot;
                _undoReorderMenuItem.Enabled = canUndo;
                _undoReorderMenuItem.Text = canUndo
                    ? $"↩ 撤销上次重排 ({_desktopLayout.UndoSnapshotDescription})"
                    : "↩ 撤销上次重排（暂无快照）";
            }
        };

        desktopSub.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        desktopSub.DropDownItems.Add("自动分类规则...", null, (_, _) => Dispatcher.BeginInvoke(OpenRulesManagerWindow));
        desktopSub.DropDownItems.Add("按规则整理桌面", null, (_, _) => Dispatcher.BeginInvoke(ApplyDesktopRulesNow));
        desktopSub.DropDownItems.Add("＋ 添加文件夹抽屉...", null, (_, _) => Dispatcher.BeginInvoke(PromptCreateFolderBox));
        menu.Items.Add(desktopSub);

        // Submenu 2: Wallpaper Center
        var wallpaperSub = new System.Windows.Forms.ToolStripMenuItem("壁纸中心");
        _openWallpaperMenuItem = new System.Windows.Forms.ToolStripMenuItem("打开壁纸中心");
        _openWallpaperMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => OpenFloatingDrawer("Wallpaper"));
        _openWallpaperMenuItem.Visible = _config.WallpaperFeatureEnabled;
        wallpaperSub.DropDownItems.Add(_openWallpaperMenuItem);

        _nextWallpaperMenuItem = new System.Windows.Forms.ToolStripMenuItem("切换下一张壁纸");
        _nextWallpaperMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(ApplyNextWallpaper);
        _nextWallpaperMenuItem.Visible = _config.WallpaperFeatureEnabled;
        wallpaperSub.DropDownItems.Add(_nextWallpaperMenuItem);

        wallpaperSub.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        _wallpaperEnabledMenuItem = new System.Windows.Forms.ToolStripMenuItem("启用内置壁纸中心")
        {
            CheckOnClick = true,
            Checked = _config.WallpaperFeatureEnabled
        };
        _wallpaperEnabledMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetWallpaperFeatureEnabled(_wallpaperEnabledMenuItem.Checked));
        wallpaperSub.DropDownItems.Add(_wallpaperEnabledMenuItem);

        _autoWpThemeMenuItem = new System.Windows.Forms.ToolStripMenuItem("按壁纸明暗自动切深 / 浅色")
        {
            CheckOnClick = true,
            Checked = _config.AutoThemeByWallpaper
        };
        _autoWpThemeMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetAutoWallpaperTheme(_autoWpThemeMenuItem.Checked));
        wallpaperSub.DropDownItems.Add(_autoWpThemeMenuItem);
        menu.Items.Add(wallpaperSub);

        // Submenu 3: Layout & Appearance
        var layoutSub = new System.Windows.Forms.ToolStripMenuItem("抽屉布局与外观");
        layoutSub.DropDownItems.Add("顶部多窗口并排（推荐）", null, (_, _) => Dispatcher.BeginInvoke(() => ApplyBoxLayoutPreset("TopRollup")));
        layoutSub.DropDownItems.Add("右侧多窗口竖排", null, (_, _) => Dispatcher.BeginInvoke(() => ApplyBoxLayoutPreset("RightVertical")));
        layoutSub.DropDownItems.Add("右侧多窗口双列", null, (_, _) => Dispatcher.BeginInvoke(() => ApplyBoxLayoutPreset("RightTwoCol")));
        layoutSub.DropDownItems.Add("单窗口模式", null, (_, _) => Dispatcher.BeginInvoke(() => ApplyBoxLayoutPreset("SingleWindow")));
        layoutSub.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        layoutSub.DropDownItems.Add("切换深色 / 浅色外观", null, (_, _) => Dispatcher.BeginInvoke(ToggleTheme));

        _lockBoxesMenuItem = new System.Windows.Forms.ToolStripMenuItem("锁定全部抽屉位置")
        {
            CheckOnClick = true,
            Checked = _config.LockAllBoxes
        };
        _lockBoxesMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetLayoutLocked(_lockBoxesMenuItem.Checked));
        layoutSub.DropDownItems.Add(_lockBoxesMenuItem);

        _showDesktopBoxMenuItem = new System.Windows.Forms.ToolStripMenuItem("显示顶部「桌面文件」抽屉")
        {
            CheckOnClick = true,
            Checked = _config.ShowDesktopBox
        };
        _showDesktopBoxMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetShowDesktopBox(_showDesktopBoxMenuItem.Checked, save: true));
        layoutSub.DropDownItems.Add(_showDesktopBoxMenuItem);

        _nativeSplitMenuItem = new System.Windows.Forms.ToolStripMenuItem("原生桌面左右分栏")
        {
            CheckOnClick = true,
            Checked = _config.NativeSplitDesktop
        };
        _nativeSplitMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetNativeSplitDesktop(_nativeSplitMenuItem.Checked, save: true));
        layoutSub.DropDownItems.Add(_nativeSplitMenuItem);

        _dblClickToggleMenuItem = new System.Windows.Forms.ToolStripMenuItem("双击桌面空白处隐藏图标")
        {
            CheckOnClick = true,
            Checked = _config.DoubleClickDesktopToggle
        };
        _dblClickToggleMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetDoubleClickDesktopToggle(_dblClickToggleMenuItem.Checked, save: true));
        layoutSub.DropDownItems.Add(_dblClickToggleMenuItem);

        _multiBoxMenuItem = new System.Windows.Forms.ToolStripMenuItem("多抽屉独立模式")
        {
            CheckOnClick = true,
            Checked = _config.MultiBoxMode
        };
        _multiBoxMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetMultiBoxMode(_multiBoxMenuItem.Checked));
        layoutSub.DropDownItems.Add(_multiBoxMenuItem);

        layoutSub.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        layoutSub.DropDownItems.Add("立即刷新列表", null, (_, _) => Dispatcher.BeginInvoke(() => { RefreshAllData(); RefreshLeftShortcuts(); }));

        // Keep legacy check-item fields wired for SyncTrayMenuChecks() without cluttering menu
        _trayAnimMenuItem = new System.Windows.Forms.ToolStripMenuItem("托盘动态香火微动效")
        {
            CheckOnClick = true,
            Checked = _config.TrayAnimationEnabled
        };
        _trayAnimMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetTrayAnimationEnabled(_trayAnimMenuItem.Checked));
        _edgeAutoHideMenuItem = new System.Windows.Forms.ToolStripMenuItem("单窗口模式：右侧贴边自动隐藏")
        {
            CheckOnClick = true,
            Checked = _config.EdgeAutoHide
        };
        _edgeAutoHideMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => SetEdgeAutoHide(_edgeAutoHideMenuItem.Checked, save: true));
        _takeoverMenuItem = new System.Windows.Forms.ToolStripMenuItem("旧版接管模式（隐藏原生桌面）")
        {
            CheckOnClick = true,
            Checked = _config.TakeoverNativeDesktop
        };
        _takeoverMenuItem.Click += (_, _) => Dispatcher.BeginInvoke(() => ApplyTakeoverMode(_takeoverMenuItem.Checked, save: true));
        menu.Items.Add(layoutSub);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("⚙ 设置...", null, (_, _) => Dispatcher.BeginInvoke(() => OpenFloatingDrawer("Settings")));

        _autoStartMenuItem = new System.Windows.Forms.ToolStripMenuItem("开机自动启动")
        {
            CheckOnClick = true,
            Checked = AppConfigService.IsAutoStartEnabled()
        };
        _autoStartMenuItem.Click += (_, _) => AppConfigService.SetAutoStart(_autoStartMenuItem.Checked);
        menu.Items.Add(_autoStartMenuItem);

        if (_isElevated)
        {
            menu.Items.Add("以普通权限重启（修复拖拽发企微）", null, (_, _) => Dispatcher.BeginInvoke(RelaunchAsNonElevated));
        }

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("检查更新...", null, (_, _) => Dispatcher.BeginInvoke(async () => await CheckForUpdatesInteractiveAsync()));
        menu.Items.Add($"关于 {AppInfo.AppName} ({AppInfo.Version})...", null, (_, _) => Dispatcher.BeginInvoke(OpenAboutWindow));
        menu.Items.Add("退出熊猫烧香", null, (_, _) => Dispatcher.BeginInvoke(ExitApp));

        _trayIcon.ContextMenuStrip = menu;
    }

    public void SetWallpaperFeatureEnabled(bool enable)
    {
        _config.WallpaperFeatureEnabled = enable;
        if (!enable)
        {
            _wallpaperAutoTimer.Stop();
            ReleaseWallpaperCacheThumbnails();
        }
        else
        {
            _wallpaperAutoTimer.Start();
            _ = InitializeWallpapersBackgroundAsync();
        }
        SyncTrayMenuChecks();
        AppConfigService.Save(_config);

        if (WallpaperDrawer.Visibility == Visibility.Visible)
        {
            RefreshWallpaperGalleryUi();
        }
        if (SettingsDrawer.Visibility == Visibility.Visible)
        {
            _isInitializingSettingsUi = true;
            try
            {
                WallpaperFeatureCheck.IsChecked = enable;
                SettingsDiagText.Text = BuildDiagnosticsText();
            }
            finally { _isInitializingSettingsUi = false; }
        }
    }

    public void SetTrayAnimationEnabled(bool enable)
    {
        _config.TrayAnimationEnabled = enable;
        if (_trayAnimMenuItem != null) _trayAnimMenuItem.Checked = enable;
        RefreshTrayIconImmediate();
        AppConfigService.Save(_config);
    }

    public void OpenAboutWindow()
    {
        // Close floating Settings/Wallpaper drawer first so AboutWindow never overlaps or bleeds over it
        if (_isShowingFloatingDrawer || SettingsDrawer.Visibility == Visibility.Visible || WallpaperDrawer.Visibility == Visibility.Visible)
        {
            CloseDrawers_Click(this, new RoutedEventArgs());
        }

        if (_aboutWindow != null && _aboutWindow.IsLoaded)
        {
            _aboutWindow.Activate();
            return;
        }

        _aboutWindow = new AboutWindow(
            BuildDiagnosticsText(),
            ReorderNativeDesktopNow,
            () => UpdateService.CheckForUpdatesAsync(_config),
            (upd, onProgress) => UpdateService.PrepareAndLaunchHotUpdateAsync(upd, () => Dispatcher.BeginInvoke(ExitApp), onProgress));
        _aboutWindow.Closed += (_, _) =>
        {
            _aboutWindow = null;
            ScheduleMemoryTrim(2200);
        };
        _aboutWindow.Show();
        _aboutWindow.Activate();
    }

    private void About_Click(object sender, RoutedEventArgs e) => OpenAboutWindow();

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsUpdateBtn != null) SettingsUpdateBtn.IsEnabled = false;
        try
        {
            await CheckForUpdatesInteractiveAsync();
        }
        finally
        {
            if (SettingsUpdateBtn != null) SettingsUpdateBtn.IsEnabled = true;
        }
    }

    private async Task CheckForUpdatesInteractiveAsync()
    {
        var res = await UpdateService.CheckForUpdatesAsync(_config);
        if (res.HasUpdate && !string.IsNullOrWhiteSpace(res.DownloadOrSourcePath))
        {
            var answer = System.Windows.MessageBox.Show(
                $"{res.Summary}\n\n{res.ReleaseNotes}\n\n是否立即下载并执行在线热更新（含 SHA-256 校验）？",
                $"{AppInfo.AppName} 发现新版本",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (answer == MessageBoxResult.Yes)
            {
                var (ok, msg) = await UpdateService.PrepareAndLaunchHotUpdateAsync(res, () => Dispatcher.BeginInvoke(ExitApp));
                if (!ok)
                {
                    var openWeb = System.Windows.MessageBox.Show(
                        $"{msg}\n\n是否打开 GitHub 发布页手动下载？",
                        $"{AppInfo.AppName} 更新失败",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (openWeb == MessageBoxResult.Yes)
                    {
                        try { Process.Start(new ProcessStartInfo(res.ReleasePageUrl ?? AppInfo.GitHubReleasesUrl) { UseShellExecute = true }); }
                        catch { }
                    }
                }
            }
            return;
        }

        if (res.SourceKind is "Error" or "Unreachable")
        {
            var openWeb = System.Windows.MessageBox.Show(
                $"{res.Summary}\n\n是否打开 GitHub 发布页手动查看？",
                $"{AppInfo.AppName} 检查更新",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (openWeb == MessageBoxResult.Yes)
            {
                try { Process.Start(new ProcessStartInfo(res.ReleasePageUrl ?? AppInfo.GitHubReleasesUrl) { UseShellExecute = true }); }
                catch { }
            }
            return;
        }

        System.Windows.MessageBox.Show(
            res.Summary,
            $"{AppInfo.AppName} 检查更新",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private string BuildDiagnosticsText()
    {
        string layoutLabel = _config.LayoutPreset switch
        {
            "RightVertical" => "右侧多窗口竖排",
            "RightTwoCol" => "右侧多窗口双列",
            "SingleWindow" => "旧版单窗口模式",
            _ => "顶部多窗口并排"
        };
        string wpSourceLabel = _config.WallpaperSourceMode switch
        {
            "Bing" => "Bing 每日",
            "Insider" => "Win 内测",
            "Local" => "本地目录",
            "Favorites" => "收藏壁纸",
            _ => "三源融合"
        };
        string wpAutoLabel = _config.WallpaperAutoMode switch
        {
            "Daily" => "每天轮换",
            "Every6Hours" => "每 6 小时轮换",
            "Hourly" => "每小时轮换",
            _ => "手动切换"
        };
        string wxLine = HasWxWork
            ? $"企微缓存：已接入（账号 {_aggregator.ActiveWxWorkAccountLabel}）\n"
            : "";

        return
            $"软件版本：{AppInfo.AppName} {AppInfo.Version}（{AppInfo.AppEnglishName}）\n" +
            $"原生分栏：{(_config.NativeSplitDesktop ? "已开启（左软件↓→ · 右文件↓← · 新文件自动归位）" : "已关闭")}\n" +
            $"当前布局：{layoutLabel}（{(_config.MultiBoxMode ? $"{_boxWindows.Count} 个独立抽屉" : "单窗口模式")}）\n" +
            $"全盘搜索：{SystemSearchService.GetDefaultEngineStatusLabel()}\n" +
            $"壁纸引擎：{(_config.WallpaperFeatureEnabled ? $"已启用（{wpSourceLabel} · {wpAutoLabel}）" : "已关闭（零后台占用）")}\n" +
            $"快捷键：搜索 {_windowHelper.SearchHotkeyLabel} · 重排 {_windowHelper.ReorderHotkeyLabel} · 呼出 {_windowHelper.ActiveHotkeyLabel}\n" +
            wxLine +
            $"运行环境：.NET 10 LTS · {(_isElevated ? "管理员（可能拦截拖拽发企微）" : "标准用户（拖拽发微信/企微畅通）")}";
    }

    private void EnsureExpandedVisible()
    {
        if (_config.TakeoverNativeDesktop && _isCleanScreenHidden) ToggleCleanScreenMode(-1, -1);
        if (_config.IsCollapsed) ApplyCollapseState(false, save: false);
        if (_isEdgeRolledUp) UnrollFromEdge();
    }

    private void ExitApp()
    {
        _isExiting = true;
        PerformFinalCleanup();
        try { Close(); } catch { }
        System.Windows.Application.Current.Shutdown();
    }

    private void RelaunchAsNonElevated()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return;
        int myPid = Environment.ProcessId;
        if (NativeDesktopService.LaunchNonElevatedViaExplorer(exe, $"--wait-pid={myPid}"))
        {
            ExitApp();
        }
        else
        {
            SetStatus("未能通过 Explorer 启动普通权限实例，请手动从开始菜单重新打开");
        }
    }

    public void SetAutoWallpaperTheme(bool enable)
    {
        _config.AutoThemeByWallpaper = enable;
        if (_autoWpThemeMenuItem != null) _autoWpThemeMenuItem.Checked = enable;
        AppConfigService.Save(_config);
        if (enable)
        {
            SyncThemeToWallpaperIfEnabled(saveIfChanged: false);
        }
    }

    private void ToggleTheme()
    {
        _config.AutoThemeByWallpaper = false;
        if (_autoWpThemeMenuItem != null) _autoWpThemeMenuItem.Checked = false;
        bool nextDark = !_isDarkTheme;
        _config.ThemeMode = nextDark ? "Dark" : "Light";
        AppConfigService.Save(_config);
        ApplyResolvedTheme(nextDark);
    }

    private void TogglePeekMode()
    {
        if (_config.TakeoverNativeDesktop && _isCleanScreenHidden) ToggleCleanScreenMode(-1, -1);

        if (_config.MultiBoxMode)
        {
            _isMultiBoxPeeking = !_isMultiBoxPeeking;
            foreach (var b in _boxWindows) b.SetPeekState(_isMultiBoxPeeking);
            return;
        }

        if (_config.IsCollapsed) ApplyCollapseState(false, save: false);
        if (_isEdgeRolledUp) UnrollFromEdge();

        if (_windowHelper.IsPeeking)
        {
            _windowHelper.SetDesktopLayerMode();
            UpdateModeVisuals();
        }
        else
        {
            _windowHelper.SetPeekTopmostMode();
            UpdateModeVisuals();
            SearchBox.Focus();
        }
    }

    private void UpdateModeVisuals()
    {
        if (_windowHelper.IsPeeking)
        {
            RootGlass.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 196, 81));
            ModeDot.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(225, 29, 72));
            PeekToggleBtn.Content = "退回";
            SetStatus($"☯ 悬浮护道中 · 按 Esc 或 {_windowHelper.ActiveHotkeyLabel} 退回壁纸层");
        }
        else
        {
            RootGlass.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            ModeDot.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 196, 81));
            PeekToggleBtn.Content = "置顶";
            SetStatus($"☯ {AppInfo.AppName} · {AppInfo.SanqingMotto} · 支持多选批拖、空格预览");
        }
    }

    private void ApplyCollapseState(bool collapse, bool save)
    {
        if (_config.MultiBoxMode)
        {
            _config.IsCollapsed = false;
            CollapsedView.Visibility = Visibility.Collapsed;
            EdgeStripView.Visibility = Visibility.Collapsed;
            if (_isShowingFloatingDrawer)
            {
                CloseDrawers_Click(this, new RoutedEventArgs());
            }
            return;
        }

        var wa = GetCurrentWorkAreaDips();
        if (_isEdgeRolledUp) UnrollFromEdge();

        if (collapse)
        {
            if (!_config.IsCollapsed)
            {
                _expandedLeft = Left;
                _expandedTop = Top;
                _expandedWidth = Width;
                _expandedHeight = Height;
            }
            _config.IsCollapsed = true;
            ExpandedView.Visibility = Visibility.Collapsed;
            EdgeStripView.Visibility = Visibility.Collapsed;
            CollapsedView.Visibility = Visibility.Visible;
            UpdateMainResizeGrips();
            MinWidth = 150;
            MinHeight = 40;
            Width = 188;
            Height = 44;
            Left = wa.Right - Width - 10;
            Top = wa.Top + 10;
        }
        else
        {
            _config.IsCollapsed = false;
            CollapsedView.Visibility = Visibility.Collapsed;
            EdgeStripView.Visibility = Visibility.Collapsed;
            ExpandedView.Visibility = Visibility.Visible;
            UpdateMainResizeGrips();
            MinWidth = 340;
            MinHeight = 420;
            Width = _expandedWidth;
            Height = _expandedHeight;
            Left = _expandedLeft;
            Top = _expandedTop;
        }

        if (save) AppConfigService.Save(_config);
    }

    private void SetEdgeAutoHide(bool enable, bool save)
    {
        _config.EdgeAutoHide = enable;
        if (_edgeAutoHideMenuItem != null) _edgeAutoHideMenuItem.Checked = enable;
        if (save) AppConfigService.Save(_config);

        if (_config.MultiBoxMode) return;

        if (enable && !_config.IsCollapsed && !IsMouseOver && CanAutoRollUp())
        {
            RollUpToEdge();
        }
        else if (!enable && _isEdgeRolledUp)
        {
            UnrollFromEdge();
        }
    }

    // === Data Refresh ===

    private void RefreshLeftShortcuts()
    {
        if (!_config.TakeoverNativeDesktop || _leftAppsWindow == null) return;
        bool grouped = _config.GroupLeftShortcuts;
        var customOrder = _config.LeftShortcutOrder.ToList();

        Task.Run(() =>
        {
            var shortcuts = _aggregator.LoadDesktopShortcuts(grouped, customOrder);
            Dispatcher.BeginInvoke(() => _leftAppsWindow?.UpdateShortcuts(shortcuts));
        });
    }

    private void RefreshAllData()
    {
        var pinnedSet = new HashSet<string>(_config.PinnedPaths, StringComparer.OrdinalIgnoreCase);

        Task.Run(() =>
        {
            var recent = _aggregator.LoadRecentEntries(pinnedSet, 90);
            var desktop = _aggregator.LoadDesktopEntries(pinnedSet);
            var downloads = _aggregator.LoadDownloadsAndWxWorkEntries(pinnedSet, 120);
            var pinned = _aggregator.LoadPinnedEntries(_config.PinnedPaths);

            Dispatcher.BeginInvoke(() =>
            {
                _recentCache = recent;
                _desktopCache = desktop;
                _downloadsCache = downloads;

                TabRecent.Content = $"最近打开 ({recent.Count})";
                TabDesktop.Content = $"桌面文件 ({desktop.Count})";
                TabDownloads.Content = HasWxWork ? $"下载/企微 ({downloads.Count})" : $"下载中心 ({downloads.Count})";
                PillCountText.Text = pinned.Count > 0 ? $" · ★{pinned.Count} / {desktop.Count}" : $" · {desktop.Count} 文件";

                // Memory slimming: skip binding WPF ListBox containers while MainWindow is hidden in MultiBoxMode
                if (!_config.MultiBoxMode)
                {
                    PinnedListBox.ItemsSource = pinned;
                    PinnedPanel.Visibility = pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    PinnedCountText.Text = $"{pinned.Count} 项";
                    UpdateArchiveButtonVisibility();
                    ApplyViewFilter();
                }
                else if (MainListBox.ItemsSource != null || PinnedListBox.ItemsSource != null)
                {
                    MainListBox.ItemsSource = null;
                    PinnedListBox.ItemsSource = null;
                }

                PushCachesToBoxWindows();

                if (!_didInitialGcTrim)
                {
                    _didInitialGcTrim = true;
                    ScheduleMemoryTrim(3800);
                }
            });
        });
    }

    private void RefreshRecentData()
    {
        if (Interlocked.CompareExchange(ref _refreshRecentInFlight, 1, 0) != 0) return;
        var pinnedSet = new HashSet<string>(_config.PinnedPaths, StringComparer.OrdinalIgnoreCase);

        Task.Run(() =>
        {
            try
            {
                var recent = _aggregator.LoadRecentEntries(pinnedSet, 90);
                Dispatcher.BeginInvoke(() =>
                {
                    _recentCache = recent;
                    TabRecent.Content = $"最近打开 ({recent.Count})";
                    if (!_config.MultiBoxMode && _activeTab == "Recent")
                    {
                        ApplyViewFilter();
                    }
                    foreach (var b in _boxWindows)
                    {
                        if (b.BoxConfig.Kind == "Recent") b.UpdateData(recent);
                    }
                });
            }
            finally
            {
                Interlocked.Exchange(ref _refreshRecentInFlight, 0);
            }
        });
    }

    private void RefreshDesktopData()
    {
        if (Interlocked.CompareExchange(ref _refreshDesktopInFlight, 1, 0) != 0) return;
        var pinnedSet = new HashSet<string>(_config.PinnedPaths, StringComparer.OrdinalIgnoreCase);

        Task.Run(() =>
        {
            try
            {
                var desktop = _aggregator.LoadDesktopEntries(pinnedSet);
                Dispatcher.BeginInvoke(() =>
                {
                    _desktopCache = desktop;
                    TabDesktop.Content = $"桌面文件 ({desktop.Count})";
                    PillCountText.Text = _config.PinnedPaths.Count > 0
                        ? $" · ★{_config.PinnedPaths.Count} / {desktop.Count}"
                        : $" · {desktop.Count} 文件";
                    if (!_config.MultiBoxMode && _activeTab == "Desktop")
                    {
                        UpdateArchiveButtonVisibility();
                        ApplyViewFilter();
                    }
                    foreach (var b in _boxWindows)
                    {
                        if (b.BoxConfig.Kind == "Desktop") b.UpdateData(desktop);
                    }
                });
            }
            finally
            {
                Interlocked.Exchange(ref _refreshDesktopInFlight, 0);
            }
        });
    }

    private void RefreshDownloadsData()
    {
        if (Interlocked.CompareExchange(ref _refreshDownloadsInFlight, 1, 0) != 0) return;
        var pinnedSet = new HashSet<string>(_config.PinnedPaths, StringComparer.OrdinalIgnoreCase);

        Task.Run(() =>
        {
            try
            {
                var downloads = _aggregator.LoadDownloadsAndWxWorkEntries(pinnedSet, 120);
                Dispatcher.BeginInvoke(() =>
                {
                    _downloadsCache = downloads;
                    TabDownloads.Content = HasWxWork ? $"下载/企微 ({downloads.Count})" : $"下载中心 ({downloads.Count})";
                    if (!_config.MultiBoxMode && _activeTab == "Downloads")
                    {
                        ApplyViewFilter();
                    }
                    foreach (var b in _boxWindows)
                    {
                        if (b.BoxConfig.Kind == "Downloads") b.UpdateData(downloads);
                    }
                });
            }
            finally
            {
                Interlocked.Exchange(ref _refreshDownloadsInFlight, 0);
            }
        });
    }

    private void UpdateArchiveButtonVisibility()
    {
        if (_activeTab != "Desktop")
        {
            ArchiveOldBtn.Visibility = Visibility.Collapsed;
            return;
        }
        var cutoff = DateTime.Now.AddDays(-_config.ArchiveStaleDays);
        int staleCount = _desktopCache.Count(x => !x.IsDirectory && (x.ModifiedTime > x.CreatedTime ? x.ModifiedTime : x.CreatedTime) < cutoff);
        if (staleCount > 0)
        {
            ArchiveOldBtn.Content = $"归档旧文件 ({staleCount})";
            ArchiveOldBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ArchiveOldBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void BuildSubFilterChips()
    {
        FilterChipsPanel.Children.Clear();
        (string Key, string Label)[] chips = _activeTab switch
        {
            "Recent" => new[]
            {
                ("ALL", "全部"),
                ("DESKTOP", "桌面"),
                ("WXWORK", "企微"),
                ("DOWNLOADS", "下载"),
                ("MODIFIED", "已修改"),
                ("VIEWONLY", "仅查看")
            },
            "Desktop" => new[]
            {
                ("ALL", "全部"),
                ("RECENT30", "近30天"),
                ("FILES", "仅文件"),
                ("DIRS", "文件夹")
            },
            _ => new[]
            {
                ("ALL", "全部"),
                ("DOWNLOADS", "下载目录"),
                ("WXWORK", "企微缓存")
            }
        };

        _activeSubFilter = "ALL";
        bool first = true;
        foreach (var (key, label) in chips)
        {
            var rb = new System.Windows.Controls.RadioButton
            {
                Content = label,
                Tag = key,
                Style = (Style)FindResource("ChipStyle"),
                GroupName = "SubFilterGroup",
                IsChecked = first
            };
            rb.Checked += (_, _) =>
            {
                _activeSubFilter = key;
                ApplyViewFilter();
            };
            FilterChipsPanel.Children.Add(rb);
            first = false;
        }
    }

    private void ApplyViewFilter()
    {
        IEnumerable<FileEntry> source = _activeTab switch
        {
            "Recent" => _recentCache,
            "Desktop" => _desktopCache,
            _ => _downloadsCache
        };

        var cutoff30 = DateTime.Now.AddDays(-30);
        source = (_activeTab, _activeSubFilter) switch
        {
            ("Recent", "DESKTOP") => source.Where(x => x.SourceTag == "桌面"),
            ("Recent", "WXWORK") => source.Where(x => x.SourceTag == "企微"),
            ("Recent", "DOWNLOADS") => source.Where(x => x.SourceTag == "下载"),
            ("Recent", "MODIFIED") => source.Where(x => x.IsEdited),
            ("Recent", "VIEWONLY") => source.Where(x => !x.IsEdited),
            ("Desktop", "RECENT30") => source.Where(x => (x.ModifiedTime > x.CreatedTime ? x.ModifiedTime : x.CreatedTime) >= cutoff30),
            ("Desktop", "FILES") => source.Where(x => !x.IsDirectory),
            ("Desktop", "DIRS") => source.Where(x => x.IsDirectory),
            ("Downloads", "DOWNLOADS") => source.Where(x => x.SourceTag == "下载"),
            ("Downloads", "WXWORK") => source.Where(x => x.SourceTag == "企微"),
            _ => source
        };

        string q = SearchBox?.Text?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(q))
        {
            source = source.Where(x =>
                x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.SourceTag.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.DirectoryPath.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var list = source.ToList();
        MainListBox.ItemsSource = list;
        CountText.Text = $"{list.Count} 项";
    }

    // === Multi-Select Helpers & Context Menu ===

    private static List<FileEntry> GetSelectedEntries(System.Windows.Controls.ListBox listBox)
    {
        return listBox.SelectedItems.OfType<FileEntry>().ToList();
    }

    private void BuildContextMenus()
    {
        MainListBox.ContextMenu = CreateFileContextMenu(MainListBox);
        PinnedListBox.ContextMenu = CreateFileContextMenu(PinnedListBox);
        WallpaperListBox.ContextMenu = CreateWallpaperContextMenu();
    }

    private System.Windows.Controls.ContextMenu CreateWallpaperContextMenu()
    {
        var cm = new System.Windows.Controls.ContextMenu();

        var mPreviewWp = new MenuItem { Header = "🔍 预览高清大图 (Space)" };
        mPreviewWp.Click += (_, _) =>
        {
            if (WallpaperListBox.SelectedItem is WallpaperEntry we) PreviewWallpaperEntry(we);
        };

        var mApply = new MenuItem { Header = "设为桌面壁纸" };
        mApply.Click += (_, _) =>
        {
            if (WallpaperListBox.SelectedItem is WallpaperEntry we) ApplyWallpaperEntry(we);
        };

        var mFav = new MenuItem { Header = "★ 收藏 / 取消收藏此壁纸" };
        mFav.Click += (_, _) =>
        {
            if (WallpaperListBox.SelectedItem is WallpaperEntry we) ToggleWallpaperFavorite(we);
        };

        var mReveal = new MenuItem { Header = "打开文件位置" };
        mReveal.Click += (_, _) =>
        {
            if (WallpaperListBox.SelectedItem is WallpaperEntry we && File.Exists(we.FullPath))
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{we.FullPath}\"") { UseShellExecute = true }); }
                catch { }
            }
        };

        var mLock = new MenuItem { Header = "打开 Windows 锁屏壁纸设置" };
        mLock.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:lockscreen") { UseShellExecute = true }); }
            catch { }
        };

        var mDelete = new MenuItem { Header = "删除此壁纸（移至回收站）" };
        mDelete.Click += (_, _) =>
        {
            if (WallpaperListBox.SelectedItem is WallpaperEntry we) DeleteWallpaperEntry(we);
        };

        cm.Items.Add(mPreviewWp);
        cm.Items.Add(mApply);
        cm.Items.Add(mFav);
        cm.Items.Add(new Separator());
        cm.Items.Add(mReveal);
        cm.Items.Add(mLock);
        cm.Items.Add(new Separator());
        cm.Items.Add(mDelete);
        return cm;
    }

    private void ToggleWallpaperFavorite(WallpaperEntry entry)
    {
        string fn = Path.GetFileName(entry.FullPath);
        int idx = _config.FavoriteWallpaperPaths.FindIndex(p =>
            string.Equals(p, entry.FullPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(p), fn, StringComparison.OrdinalIgnoreCase));

        if (idx >= 0)
        {
            _config.FavoriteWallpaperPaths.RemoveAt(idx);
            entry.IsFavorite = false;
            SetStatus($"已取消收藏：{entry.Title}");
        }
        else
        {
            _config.FavoriteWallpaperPaths.Insert(0, entry.FullPath);
            entry.IsFavorite = true;
            SetStatus($"★ 已收藏壁纸：{entry.Title}");
        }
        AppConfigService.Save(_config);
        if (_config.WallpaperSourceMode == "Favorites")
        {
            RefreshWallpaperGalleryUi(reloadFromDisk: false);
        }
    }

    private void DeleteWallpaperEntry(WallpaperEntry entry)
    {
        if (!_wallpapers.DeleteWallpaper(entry))
        {
            SetStatus("删除壁纸失败：" + entry.Title);
            return;
        }
        string fn = Path.GetFileName(entry.FullPath);
        _config.FavoriteWallpaperPaths.RemoveAll(p =>
            string.Equals(p, entry.FullPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(p), fn, StringComparison.OrdinalIgnoreCase));
        entry.ReleaseThumbnail();
        _wallpaperCache.Remove(entry);
        AppConfigService.Save(_config);
        RefreshWallpaperGalleryUi(reloadFromDisk: false);
        SetStatus($"已移至回收站：{entry.Title}");
    }

    private System.Windows.Controls.ContextMenu CreateFileContextMenu(System.Windows.Controls.ListBox listBox)
    {
        var cm = new System.Windows.Controls.ContextMenu();

        var mOpen = new MenuItem { Header = "打开 (Enter)" };
        mOpen.Click += (_, _) =>
        {
            foreach (var fe in GetSelectedEntries(listBox).Take(5)) OpenEntry(fe);
        };

        var mPreview = new MenuItem { Header = "快速预览 (Space)" };
        mPreview.Click += (_, _) => { if (listBox.SelectedItem is FileEntry fe) QuickPreviewEntry(fe); };

        var mReveal = new MenuItem { Header = "打开文件位置" };
        mReveal.Click += (_, _) => { if (listBox.SelectedItem is FileEntry fe) RevealInExplorer(fe); };

        var mPin = new MenuItem { Header = "星标置顶 / 取消置顶" };
        mPin.Click += (_, _) =>
        {
            var items = GetSelectedEntries(listBox);
            if (items.Count == 1) TogglePin(items[0]);
            else if (items.Count > 1) BatchTogglePin(items);
        };

        var mCopyFile = new MenuItem { Header = "复制文件 (Ctrl+C，支持多选直贴企微)" };
        mCopyFile.Click += (_, _) => CopyFilesToClipboard(GetSelectedEntries(listBox));

        var mCopyPath = new MenuItem { Header = "复制完整路径" };
        mCopyPath.Click += (_, _) =>
        {
            var items = GetSelectedEntries(listBox);
            if (items.Count > 0)
            {
                try
                {
                    System.Windows.Clipboard.SetText(string.Join(Environment.NewLine, items.Select(x => x.FullPath)));
                    SetStatus(items.Count == 1 ? "已复制路径：" + items[0].Name : $"已复制 {items.Count} 条路径");
                }
                catch (Exception ex)
                {
                    SetStatus("剪贴板被占用，复制路径失败：" + ex.Message);
                }
            }
        };

        var mCopyDesktop = new MenuItem { Header = "复制到桌面" };
        mCopyDesktop.Click += (_, _) => CopyEntriesToDesktop(GetSelectedEntries(listBox));

        var mRename = new MenuItem { Header = "重命名 (F2)" };
        mRename.Click += (_, _) =>
        {
            if (listBox.SelectedItem is FileEntry fe && PromptRenameEntry(fe))
            {
                RefreshAllData();
            }
        };

        var mProps = new MenuItem { Header = "属性" };
        mProps.Click += (_, _) => { if (listBox.SelectedItem is FileEntry fe) NativeDesktopService.ShowProperties(fe.FullPath, _windowHelper.Handle); };

        var mDelete = new MenuItem { Header = "移至回收站" };
        mDelete.Click += (_, _) => RecycleEntries(GetSelectedEntries(listBox));

        cm.Items.Add(mOpen);
        cm.Items.Add(mPreview);
        cm.Items.Add(mReveal);
        cm.Items.Add(new Separator());
        cm.Items.Add(mPin);
        cm.Items.Add(mCopyFile);
        cm.Items.Add(mCopyPath);
        cm.Items.Add(mCopyDesktop);
        cm.Items.Add(mRename);
        cm.Items.Add(mProps);
        cm.Items.Add(new Separator());
        cm.Items.Add(mDelete);

        return cm;
    }

    public int GetUsageBoostScore(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        return _config.FileOpenCounts.TryGetValue(path, out int c) ? Math.Min(28, c * 4) : 0;
    }

    private void RecordFileOpen(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _config.FileOpenCounts.TryGetValue(path, out int cur);
        _config.FileOpenCounts[path] = Math.Min(999, cur + 1);
        if (_config.FileOpenCounts.Count > 120)
        {
            var top = _config.FileOpenCounts
                .OrderByDescending(kv => kv.Value)
                .Take(100)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            _config.FileOpenCounts = top;
        }
        SaveConfigDebounced();
    }

    private void QuickPreviewEntry(
        FileEntry fe,
        IReadOnlyList<FileEntry>? siblingList = null,
        int currentIndex = -1,
        Action<FileEntry>? onNavigateSelection = null,
        Action? onReturnFocus = null,
        Action? onPreviewClosed = null)
    {
        if (Environment.TickCount64 - _lastPreviewClosedBySpaceTick <= 360 &&
            string.Equals(_lastPreviewClosedBySpacePath, fe.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            _lastPreviewClosedBySpaceTick = 0;
            _lastPreviewClosedBySpacePath = null;
            RevealInExplorer(fe);
            onPreviewClosed?.Invoke();
            return;
        }

        if (!_config.PreferBuiltInPreview)
        {
            var ql = NativeDesktopService.FindQuickLookExecutable();
            if (!string.IsNullOrWhiteSpace(ql))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(ql, $"\"{fe.FullPath}\"") { UseShellExecute = true });
                    onPreviewClosed?.Invoke();
                    return;
                }
                catch { }
            }
        }

        if (_activePreviewWindow != null && _activePreviewWindow.IsVisible)
        {
            bool sameFile = string.Equals(_activePreviewWindow.PreviewedFilePath, fe.FullPath, StringComparison.OrdinalIgnoreCase);
            if (sameFile)
            {
                _activePreviewWindow.HideForReuse();
                return;
            }
        }

        if (_activePreviewWindow == null)
        {
            _activePreviewWindow = new QuickPreviewWindow(_isDarkTheme) { AllowPermanentClose = false };
        }

        _activePreviewWindow.ShowFile(
            fe,
            onProgress => PluginManagerService.InstallOrUpdatePluginAsync("quicklook", isUpdate: false, onProgress),
            siblingList,
            currentIndex,
            onNavigateSelection,
            closedPath =>
            {
                _lastPreviewClosedBySpaceTick = Environment.TickCount64;
                _lastPreviewClosedBySpacePath = closedPath;
                onReturnFocus?.Invoke();
            },
            onProgress => PluginManagerService.InstallOrUpdatePluginAsync("powertoys", isUpdate: false, onProgress),
            preferFastOfficePreview: _config.PreferFastOfficePreview,
            onFastOfficePrefChanged: fast =>
            {
                _config.PreferFastOfficePreview = fast;
                SaveConfigDebounced();
            },
            onHidden: () =>
            {
                onPreviewClosed?.Invoke();
                ScheduleMemoryTrim(2200);
            },
            onIdleWebViewDisposed: () => ScheduleMemoryTrim(800));
    }

    private void OpenEntry(FileEntry fe)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = fe.FullPath, UseShellExecute = true });
            RecordFileOpen(fe.FullPath);
            SetStatus("已打开：" + fe.Name);
        }
        catch (Exception ex)
        {
            SetStatus("打开失败：" + ex.Message);
        }
    }

    private void RevealInExplorer(FileEntry fe)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fe.FullPath}\"") { UseShellExecute = true }); }
        catch (Exception ex) { SetStatus("定位失败：" + ex.Message); }
    }

    private void CopyFilesToClipboard(List<FileEntry> entries)
    {
        var valid = entries.Where(e => File.Exists(e.FullPath) || Directory.Exists(e.FullPath)).ToList();
        if (valid.Count == 0) return;

        try
        {
            var sc = new StringCollection();
            foreach (var fe in valid) sc.Add(fe.FullPath);
            System.Windows.Clipboard.SetFileDropList(sc);
            SetStatus(valid.Count == 1
                ? "已复制文件，可直接 Ctrl+V 发企微/微信：" + valid[0].Name
                : $"已批量复制 {valid.Count} 个文件，可直接 Ctrl+V 发企微/微信");
        }
        catch (Exception ex)
        {
            SetStatus("复制失败：" + ex.Message);
        }
    }

    private void CopyEntriesToDesktop(List<FileEntry> entries)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        int copied = 0;
        foreach (var fe in entries)
        {
            if (fe.IsDirectory || !File.Exists(fe.FullPath)) continue;
            try
            {
                var dest = Path.Combine(desktop, fe.Name);
                if (string.Equals(fe.FullPath, dest, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(dest))
                {
                    dest = Path.Combine(desktop, $"{Path.GetFileNameWithoutExtension(fe.Name)}_{DateTime.Now:HHmmss}{Path.GetExtension(fe.Name)}");
                }
                File.Copy(fe.FullPath, dest);
                copied++;
            }
            catch { }
        }
        if (copied > 0)
        {
            SetStatus($"已复制 {copied} 个文件到桌面");
            RefreshAllData();
        }
    }

    private void RecycleEntries(List<FileEntry> entries)
    {
        int deleted = 0;
        foreach (var fe in entries)
        {
            try
            {
                if (fe.IsDirectory)
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(fe.FullPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(fe.FullPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                deleted++;
            }
            catch { }
        }
        if (deleted > 0)
        {
            SetStatus(deleted == 1 ? "已移至回收站：" + entries[0].Name : $"已将 {deleted} 项移至回收站");
            RefreshAllData();
            RefreshLeftShortcuts();
        }
    }

    private void TogglePin(FileEntry fe)
    {
        int existingIdx = _config.PinnedPaths.FindIndex(p => p.Equals(fe.FullPath, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
        {
            _config.PinnedPaths.RemoveAt(existingIdx);
            SetStatus("已取消置顶：" + fe.Name);
        }
        else
        {
            _config.PinnedPaths.Insert(0, fe.FullPath);
            SetStatus("已星标置顶：" + fe.Name);
        }
        AppConfigService.Save(_config);
        RefreshAllData();
    }

    private void BatchTogglePin(List<FileEntry> entries)
    {
        int added = 0;
        foreach (var fe in entries)
        {
            if (!_config.PinnedPaths.Any(p => p.Equals(fe.FullPath, StringComparison.OrdinalIgnoreCase)))
            {
                _config.PinnedPaths.Insert(0, fe.FullPath);
                added++;
            }
        }
        if (added > 0)
        {
            AppConfigService.Save(_config);
            SetStatus($"已批量星标置顶 {added} 项");
            RefreshAllData();
        }
    }

    private void SetStatus(string message) => StatusText.Text = message;

    // === Dual-Source Wallpaper Fusion Engine (Bing Daily + Win Official Insider) ===

    private async Task InitializeWallpapersBackgroundAsync()
    {
        if (!_config.WallpaperFeatureEnabled) return;
        try
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            bool needBingSync = !string.Equals(_config.LastBingSyncDate, today, StringComparison.Ordinal);
            string? dedupReplacement = null;

            await Task.Run(async () =>
            {
                _wallpapers.DeduplicateBingDirectory(_config.CurrentWallpaperPath, out dedupReplacement);
                string? curPath = dedupReplacement ?? _config.CurrentWallpaperPath;
                if (needBingSync)
                {
                    var bingRes = await _wallpapers.SyncBingDailyAsync(8, currentWallpaperPath: curPath, protectedPaths: _config.FavoriteWallpaperPaths);
                    if (!string.IsNullOrWhiteSpace(bingRes.ReplacementWallpaperPath))
                    {
                        dedupReplacement = bingRes.ReplacementWallpaperPath;
                    }
                    _config.LastBingSyncDate = today;
                }
                else
                {
                    _wallpapers.MirrorLocalBingAppCache();
                }

                // Local-only Insider scan (no unsolicited huge online downloads on startup)
                _wallpapers.SyncLocalInsiderOnly();
            });

            await Dispatcher.InvokeAsync(() =>
            {
                if (!string.IsNullOrWhiteSpace(dedupReplacement))
                {
                    _config.CurrentWallpaperPath = dedupReplacement;
                }

                if (WallpaperDrawer.Visibility == Visibility.Visible)
                {
                    RefreshWallpaperGalleryUi();
                }

                if (_wallpapers.ShouldAutoRotate(_config) && !NativeDesktopService.IsBingWallpaperAppRunning())
                {
                    ApplyNextWallpaper();
                }
                else if (needBingSync || !string.IsNullOrWhiteSpace(dedupReplacement))
                {
                    AppConfigService.Save(_config);
                }
            });
        }
        catch { }
    }

    private async Task RunScheduledWallpaperCheckAsync()
    {
        if (!_config.WallpaperFeatureEnabled) return;
        try
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            if (!string.Equals(_config.LastBingSyncDate, today, StringComparison.Ordinal))
            {
                var bingRes = await _wallpapers.SyncBingDailyAsync(8, currentWallpaperPath: _config.CurrentWallpaperPath, protectedPaths: _config.FavoriteWallpaperPaths);
                if (!string.IsNullOrWhiteSpace(bingRes.ReplacementWallpaperPath))
                {
                    _config.CurrentWallpaperPath = bingRes.ReplacementWallpaperPath;
                }
                _config.LastBingSyncDate = today;
                AppConfigService.Save(_config);
            }

            if (_wallpapers.ShouldAutoRotate(_config) && !NativeDesktopService.IsBingWallpaperAppRunning())
            {
                ApplyNextWallpaper();
            }
        }
        catch { }
    }

    private void ReleaseWallpaperCacheThumbnails()
    {
        if (_wallpaperCache.Count > 0)
        {
            foreach (var w in _wallpaperCache) w.ReleaseThumbnail();
            _wallpaperCache.Clear();
        }
        WallpaperListBox.ItemsSource = null;
        InsiderCatalogListBox.ItemsSource = null;
    }

    private void OpenWallpaperDrawer()
    {
        SettingsDrawer.Visibility = Visibility.Collapsed;
        SetLegacyContentVisible(false);
        Grid.SetRow(WallpaperDrawer, 0);
        Grid.SetRowSpan(WallpaperDrawer, 7);
        WallpaperDrawer.Visibility = Visibility.Visible;
        _isCatalogViewActive = false;
        RefreshWallpaperGalleryUi(reloadFromDisk: true);
    }

    private void RefreshWallpaperGalleryUi(bool reloadFromDisk = true)
    {
        _isInitializingSettingsUi = true;
        try
        {
            WpEnabledInlineCheck.IsChecked = _config.WallpaperFeatureEnabled;
            WallpaperDisabledBanner.Visibility = _config.WallpaperFeatureEnabled ? Visibility.Collapsed : Visibility.Visible;

            if (reloadFromDisk || _wallpaperCache.Count == 0)
            {
                foreach (var w in _wallpaperCache) w.ReleaseThumbnail();
                var favSet = new HashSet<string>(_config.FavoriteWallpaperPaths, StringComparer.OrdinalIgnoreCase);
                _wallpaperCache = _wallpapers.LoadAllWallpapers(_config.CurrentWallpaperPath, favSet, _config.CustomWallpaperFolders);
            }

            WpModeFusion.IsChecked = !_isCatalogViewActive && _config.WallpaperSourceMode == "Fusion";
            WpModeBing.IsChecked = !_isCatalogViewActive && _config.WallpaperSourceMode == "Bing";
            WpModeInsider.IsChecked = !_isCatalogViewActive && _config.WallpaperSourceMode == "Insider";
            WpModeLocal.IsChecked = !_isCatalogViewActive && _config.WallpaperSourceMode == "Local";
            WpModeFav.IsChecked = !_isCatalogViewActive && _config.WallpaperSourceMode == "Favorites";
            WpModeCatalog.IsChecked = _isCatalogViewActive;

            foreach (ComboBoxItem item in WpAutoRotateCombo.Items)
            {
                if ((item.Tag as string) == _config.WallpaperAutoMode)
                {
                    WpAutoRotateCombo.SelectedItem = item;
                    break;
                }
            }
            WpAutoRotateCombo.IsEnabled = _config.WallpaperFeatureEnabled;

            BingAppConflictHint.Visibility = _config.WallpaperFeatureEnabled && NativeDesktopService.IsBingWallpaperAppRunning()
                ? Visibility.Visible
                : Visibility.Collapsed;

            int bingCnt = _wallpaperCache.Count(x => x.Source == WallpaperSourceKind.Bing);
            int insCnt = _wallpaperCache.Count(x => x.Source == WallpaperSourceKind.WindowsInsider);
            int locCnt = _wallpaperCache.Count(x => x.Source == WallpaperSourceKind.LocalFolder);
            WallpaperCountLabel.Text = locCnt > 0
                ? $"Bing {bingCnt} · 内测 {insCnt} · 本地 {locCnt}"
                : $"Bing {bingCnt} · 内测 {insCnt}";

            if (_isCatalogViewActive)
            {
                WpLocalActionBar.Visibility = Visibility.Collapsed;
                WpCatalogActionBar.Visibility = Visibility.Visible;
                WallpaperListBox.Visibility = Visibility.Collapsed;
                InsiderCatalogListBox.Visibility = Visibility.Visible;
                WallpaperFooterHint.Text = "点选任意微软官方包即可按需流式下载并自动解压，无需一次囤积所有大包";
            }
            else
            {
                WpLocalActionBar.Visibility = Visibility.Visible;
                WpCatalogActionBar.Visibility = Visibility.Collapsed;
                InsiderCatalogListBox.Visibility = Visibility.Collapsed;
                WallpaperListBox.Visibility = Visibility.Visible;
                WallpaperFooterHint.Text = _config.WallpaperSourceMode == "Favorites"
                    ? "右键任意壁纸可「★ 收藏 / 定位 / 设为锁屏 / 移至回收站」"
                    : "Bing 每日 UHD 已自动去重 · 右键壁纸可收藏、设为锁屏或删除";

                var filtered = _wallpapers.FilterBySourceMode(_wallpaperCache, _config.WallpaperSourceMode);
                WallpaperListBox.ItemsSource = null;
                WallpaperListBox.ItemsSource = filtered;
            }
        }
        finally
        {
            _isInitializingSettingsUi = false;
        }
    }

    private async Task LoadInsiderCatalogAsync(bool forceRefresh)
    {
        RefreshCatalogBtn.IsEnabled = false;
        WallpaperFooterHint.Text = forceRefresh ? "正在刷新微软官方壁纸目录..." : "正在加载微软官方壁纸目录...";
        try
        {
            _catalogCache = await _wallpapers.DiscoverOfficialInsiderPacksAsync(forceRefresh);
            InsiderCatalogListBox.ItemsSource = null;
            InsiderCatalogListBox.ItemsSource = _catalogCache;
            WallpaperFooterHint.Text = $"已发现 {_catalogCache.Count} 个微软官方壁纸包（仅点击的包才会下载）";
        }
        catch (Exception ex)
        {
            WallpaperFooterHint.Text = "目录加载受限（已显示内置官方包）：" + ex.Message;
        }
        finally
        {
            RefreshCatalogBtn.IsEnabled = true;
        }
    }

    private void ApplyWallpaperEntry(WallpaperEntry entry)
    {
        if (NativeDesktopService.SetDesktopWallpaper(entry.FullPath))
        {
            _config.CurrentWallpaperPath = entry.FullPath;
            _config.LastWallpaperSwitchUtc = DateTime.UtcNow;
            AppConfigService.Save(_config);

            foreach (var w in _wallpaperCache)
            {
                w.IsCurrent = string.Equals(w.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase);
            }
            SyncThemeToWallpaperIfEnabled(saveIfChanged: false);
            SetStatus($"已切换壁纸 [{entry.SourceTag}]：{entry.Title}");
        }
        else
        {
            SetStatus("切换壁纸失败：" + entry.Title);
        }
    }

    private void ApplyNextWallpaper()
    {
        if (!_config.WallpaperFeatureEnabled)
        {
            SetStatus("内置壁纸功能已关闭，可在设置中随时重新开启");
            return;
        }

        bool ephemeralLoad = _wallpaperCache.Count == 0 && WallpaperDrawer.Visibility != Visibility.Visible;
        var favSet = new HashSet<string>(_config.FavoriteWallpaperPaths, StringComparer.OrdinalIgnoreCase);
        var pool = ephemeralLoad ? _wallpapers.LoadAllWallpapers(_config.CurrentWallpaperPath, favSet, _config.CustomWallpaperFolders) : _wallpaperCache;
        var next = _wallpapers.PickNextWallpaper(pool, _config.WallpaperSourceMode, _config.CurrentWallpaperPath);
        if (next != null)
        {
            ApplyWallpaperEntry(next);
        }
        else
        {
            SetStatus("当前壁纸源暂无可用壁纸，请点「同步去重」或前往「官方包库」按需下载");
        }
        if (ephemeralLoad)
        {
            foreach (var w in pool) w.ReleaseThumbnail();
        }
    }

    private void WallpaperDrawer_Toggle(object sender, RoutedEventArgs e)
    {
        if (WallpaperDrawer.Visibility == Visibility.Visible)
        {
            CloseDrawers_Click(sender, e);
        }
        else
        {
            OpenWallpaperDrawer();
        }
    }

    private void WpEnabledInline_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettingsUi) return;
        SetWallpaperFeatureEnabled(WpEnabledInlineCheck.IsChecked == true);
    }

    private async void WpSourceMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettingsUi) return;
        if (WpModeCatalog.IsChecked == true)
        {
            _isCatalogViewActive = true;
            RefreshWallpaperGalleryUi(reloadFromDisk: false);
            await LoadInsiderCatalogAsync(forceRefresh: _catalogCache.Count == 0);
            return;
        }

        _isCatalogViewActive = false;
        _config.WallpaperSourceMode = WpModeBing.IsChecked == true ? "Bing"
            : WpModeInsider.IsChecked == true ? "Insider"
            : WpModeLocal.IsChecked == true ? "Local"
            : WpModeFav.IsChecked == true ? "Favorites"
            : "Fusion";
        AppConfigService.Save(_config);
        RefreshWallpaperGalleryUi(reloadFromDisk: false);
    }

    private async void OpenCatalogTab_Click(object sender, RoutedEventArgs e)
    {
        WpModeCatalog.IsChecked = true;
        if (!_isCatalogViewActive)
        {
            _isCatalogViewActive = true;
            RefreshWallpaperGalleryUi(reloadFromDisk: false);
            await LoadInsiderCatalogAsync(forceRefresh: _catalogCache.Count == 0);
        }
    }

    private async void RefreshCatalog_Click(object sender, RoutedEventArgs e)
    {
        await LoadInsiderCatalogAsync(forceRefresh: true);
    }

    private async void DownloadCatalogPack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not OfficialInsiderPackItem pack) return;

        if (pack.NeedsBrowser)
        {
            try
            {
                Process.Start(new ProcessStartInfo(pack.Url) { UseShellExecute = true });
                pack.StatusText = "已在浏览器触发下载，下到 Downloads 后点「同步去重」自动解压收录";
            }
            catch { }
            return;
        }

        pack.IsDownloading = true;
        pack.StatusText = "正在连接微软官方源...";
        try
        {
            var (ok, added, waf, msg) = await _wallpapers.DownloadInsiderPackAsync(
                pack,
                progress => Dispatcher.BeginInvoke(() => pack.StatusText = progress));

            pack.StatusText = msg;
            if (ok)
            {
                pack.IsDownloaded = true;
                pack.NeedsBrowser = false;
                var all = _wallpapers.LoadAllWallpapers(_config.CurrentWallpaperPath, customFolders: _config.CustomWallpaperFolders);
                int bingCnt = all.Count(x => x.Source == WallpaperSourceKind.Bing);
                int insCnt = all.Count(x => x.Source == WallpaperSourceKind.WindowsInsider);
                int locCnt = all.Count(x => x.Source == WallpaperSourceKind.LocalFolder);
                WallpaperCountLabel.Text = locCnt > 0
                    ? $"Bing {bingCnt} · 内测 {insCnt} · 本地 {locCnt}"
                    : $"Bing {bingCnt} · 内测 {insCnt}";
                foreach (var w in all) w.ReleaseThumbnail();
                SetStatus($"{pack.Title}：{msg}");
            }
            else if (waf)
            {
                pack.NeedsBrowser = true;
            }
        }
        finally
        {
            pack.IsDownloading = false;
        }
    }

    private void WpAutoRotate_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettingsUi) return;
        if (WpAutoRotateCombo.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            _config.WallpaperAutoMode = mode;
            if (mode != "Manual" && _config.LastWallpaperSwitchUtc == null)
            {
                _config.LastWallpaperSwitchUtc = DateTime.UtcNow;
            }
            AppConfigService.Save(_config);
            SetStatus("壁纸轮换周期已设为：" + item.Content);
        }
    }

    private async void SyncWallpapers_Click(object sender, RoutedEventArgs e)
    {
        SyncWallpaperBtn.IsEnabled = false;
        SetStatus("正在同步 Bing 每日 UHD 并执行去重与本地内测扫描...");
        try
        {
            var bingRes = await _wallpapers.SyncBingDailyAsync(
                8,
                currentWallpaperPath: _config.CurrentWallpaperPath,
                protectedPaths: _config.FavoriteWallpaperPaths);
            if (!string.IsNullOrWhiteSpace(bingRes.ReplacementWallpaperPath))
            {
                _config.CurrentWallpaperPath = bingRes.ReplacementWallpaperPath;
            }
            int localIns = _wallpapers.SyncLocalInsiderOnly();
            _config.LastBingSyncDate = DateTime.Now.ToString("yyyy-MM-dd");
            AppConfigService.Save(_config);
            RefreshWallpaperGalleryUi(reloadFromDisk: true);
            SetStatus($"{bingRes.Summary}；本地内测新增 {localIns} 张");
        }
        catch (Exception ex)
        {
            SetStatus("壁纸同步异常：" + ex.Message);
        }
        finally
        {
            SyncWallpaperBtn.IsEnabled = true;
        }
    }

    private void NextWallpaper_Click(object sender, RoutedEventArgs e) => ApplyNextWallpaper();

    private void ImportInsider_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入 Windows Insider 官方邮件壁纸（支持 ZIP 压缩包或图片多选）",
            Filter = "壁纸或官方压缩包 (*.zip;*.jpg;*.jpeg;*.png;*.webp)|*.zip;*.jpg;*.jpeg;*.png;*.webp|所有文件 (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
        {
            int added = _wallpapers.ImportInsiderFiles(dlg.FileNames);
            RefreshWallpaperGalleryUi();
            SetStatus(added > 0 ? $"已导入 {added} 张 Win 官方内测壁纸" : "未发现新的有效图片文件");
        }
    }

    private void OpenInsiderWeb_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(WallpaperService.MicrosoftWallpapersGalleryUrl) { UseShellExecute = true });
            SetStatus("已打开微软官方壁纸库，下载 ZIP 到 Downloads 后点「同步去重」即可自动收录");
        }
        catch { }
    }

    private void WallpaperListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _wpPressedEntry = null;
        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi?.DataContext is WallpaperEntry entry)
        {
            _wpPressedEntry = entry;
        }
    }

    private void WallpaperListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pressed = _wpPressedEntry;
        _wpPressedEntry = null;
        if (_isInitializingSettingsUi || pressed == null) return;
        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi?.DataContext is WallpaperEntry entry && ReferenceEquals(entry, pressed))
        {
            WallpaperListBox.SelectedItem = entry;
            ApplyWallpaperEntry(entry);
        }
    }

    private void WallpaperListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var lbi = FindListBoxItem(e.OriginalSource as DependencyObject);
        if (lbi?.DataContext is WallpaperEntry entry)
        {
            WallpaperListBox.SelectedItem = entry;
        }
    }

    private void PreviewWallpaperBtn_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is WallpaperEntry entry)
        {
            WallpaperListBox.SelectedItem = entry;
            PreviewWallpaperEntry(entry);
        }
    }

    private void WallpaperListBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Space && WallpaperListBox.SelectedItem is WallpaperEntry entry)
        {
            PreviewWallpaperEntry(entry);
            e.Handled = true;
        }
    }

    private void PreviewWallpaperEntry(WallpaperEntry entry)
    {
        if (_activePreviewWindow != null && _activePreviewWindow.IsVisible)
        {
            bool same = string.Equals(_activePreviewWindow.PreviewedFilePath, entry.FullPath, StringComparison.OrdinalIgnoreCase);
            if (same)
            {
                _activePreviewWindow.HideForReuse();
                return;
            }
        }

        if (_activePreviewWindow == null)
        {
            _activePreviewWindow = new QuickPreviewWindow(_isDarkTheme) { AllowPermanentClose = false };
        }

        _activePreviewWindow.ShowWallpaper(
            entry,
            ApplyWallpaperEntry,
            ToggleWallpaperFavorite,
            onHidden: () => ScheduleMemoryTrim(2200));
    }

    private void AddLocalWallpaperFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择包含壁纸图片的本地文件夹（将扫描顶层及一级子目录）",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
            return;

        string dir = dlg.SelectedPath;
        if (!_config.CustomWallpaperFolders.Any(p => string.Equals(p, dir, StringComparison.OrdinalIgnoreCase)))
        {
            _config.CustomWallpaperFolders.Add(dir);
            _config.WallpaperSourceMode = "Local";
            AppConfigService.Save(_config);
            RefreshWallpaperGalleryUi(reloadFromDisk: true);
            SetStatus($"已挂载本地壁纸目录：{dir}");
        }
        else
        {
            SetStatus("该目录已在本地壁纸库中");
        }
    }

    private void ManageLocalWallpaperFolders_Click(object sender, RoutedEventArgs e)
    {
        var cm = new ContextMenu();
        if (_config.CustomWallpaperFolders.Count == 0)
        {
            cm.Items.Add(new MenuItem { Header = "尚未挂载本地目录（点「＋ 挂本地目录」添加）", IsEnabled = false });
        }
        else
        {
            foreach (var dir in _config.CustomWallpaperFolders.ToList())
            {
                string captured = dir;
                var item = new MenuItem { Header = $"移除：{captured}" };
                item.Click += (_, _) =>
                {
                    _config.CustomWallpaperFolders.RemoveAll(p => string.Equals(p, captured, StringComparison.OrdinalIgnoreCase));
                    AppConfigService.Save(_config);
                    RefreshWallpaperGalleryUi(reloadFromDisk: true);
                    SetStatus($"已移除本地壁纸目录：{captured}");
                };
                cm.Items.Add(item);
            }
            cm.Items.Add(new Separator());
            var openFirst = new MenuItem { Header = "打开第一个本地目录" };
            openFirst.Click += (_, _) =>
            {
                var d = _config.CustomWallpaperFolders.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
                {
                    try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{d}\"") { UseShellExecute = true }); } catch { }
                }
            };
            cm.Items.Add(openFirst);
        }
        cm.PlacementTarget = ManageLocalDirsBtn;
        cm.Placement = PlacementMode.Bottom;
        cm.IsOpen = true;
    }

    private void WallpaperDrawer_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void WallpaperDrawer_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files) return;

        int added = _wallpapers.ImportInsiderFiles(files);
        RefreshWallpaperGalleryUi();
        SetStatus(added > 0 ? $"已拖入收录 {added} 张 Win 官方内测壁纸" : "拖入的文件中未找到新的壁纸图片");
    }

    // === Settings Drawer ===

    private void SettingsDrawer_Toggle(object sender, RoutedEventArgs e)
    {
        if (SettingsDrawer.Visibility == Visibility.Visible)
        {
            CloseDrawers_Click(sender, e);
            return;
        }
        OpenSettingsDrawerInternal();
    }

    private void SetLegacyContentVisible(bool visible)
    {
        var vis = visible ? Visibility.Visible : Visibility.Collapsed;
        LegacyHeaderBar.Visibility = vis;
        LegacySearchBox.Visibility = vis;
        LegacyTabBar.Visibility = vis;
        LegacyFilterBar.Visibility = vis;
        MainListBox.Visibility = vis;
        LegacyFooterBar.Visibility = vis;
        if (!visible)
        {
            PinnedPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            PinnedPanel.Visibility = PinnedListBox.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OpenSettingsDrawerInternal()
    {
        WallpaperDrawer.Visibility = Visibility.Collapsed;
        SetLegacyContentVisible(false);
        Grid.SetRow(SettingsDrawer, 0);
        Grid.SetRowSpan(SettingsDrawer, 7);
        _isInitializingSettingsUi = true;
        try
        {
            GlassOpacitySlider.Value = _config.GlassOpacity;
            OpacityValText.Text = $"{(int)Math.Round(_config.GlassOpacity * 100)}%";

            foreach (ComboBoxItem item in FontSizeCombo.Items)
            {
                if (double.TryParse(item.Tag as string, out double v) && Math.Abs(v - _config.FontSizeBase) < 0.2)
                {
                    FontSizeCombo.SelectedItem = item;
                    break;
                }
            }
            foreach (ComboBoxItem item in ArchiveDaysCombo.Items)
            {
                if (int.TryParse(item.Tag as string, out int d) && d == _config.ArchiveStaleDays)
                {
                    ArchiveDaysCombo.SelectedItem = item;
                    break;
                }
            }
            int currentDelay = _config.Boxes.FirstOrDefault()?.AutoHideDelayMs ?? 400;
            ComboBoxItem? matchedDelay = null;
            foreach (ComboBoxItem item in AutoHideDelayCombo.Items)
            {
                if (int.TryParse(item.Tag as string, out int ms) && ms == currentDelay)
                {
                    matchedDelay = item;
                    break;
                }
            }
            AutoHideDelayCombo.SelectedItem = matchedDelay ?? AutoHideDelayCombo.Items[2];

            SettingsBrandTitle.Text = $"{AppInfo.AppName} {AppInfo.Version}";

            string currentLayout = _config.MultiBoxMode ? _config.LayoutPreset : "SingleWindow";
            foreach (ComboBoxItem item in LayoutModeCombo.Items)
            {
                if (string.Equals(item.Tag as string, currentLayout, StringComparison.OrdinalIgnoreCase))
                {
                    LayoutModeCombo.SelectedItem = item;
                    break;
                }
            }

            NativeSplitDesktopCheck.IsChecked = _config.NativeSplitDesktop;
            EdgeHintGlowCheck.IsChecked = _config.ShowEdgeHintGlow;
            ShowDesktopBoxCheck.IsChecked = _config.ShowDesktopBox;
            WallpaperFeatureCheck.IsChecked = _config.WallpaperFeatureEnabled;
            AutoWallpaperThemeCheck.IsChecked = _config.AutoThemeByWallpaper;
            LockAllBoxesCheck.IsChecked = _config.LockAllBoxes;
            EdgeAutoHideCheck.IsChecked = _config.EdgeAutoHide;
            DoubleClickToggleCheck.IsChecked = _config.DoubleClickDesktopToggle;
            TakeoverCheck.IsChecked = _config.TakeoverNativeDesktop;
            TrayAnimationCheck.IsChecked = _config.TrayAnimationEnabled;
            QuickSearchHotkeyCheck.IsChecked = _config.EnableQuickSearchHotkey;
            DoubleCtrlQuickSearchCheck.IsChecked = _config.EnableDoubleCtrlQuickSearch;
            PreferBuiltInPreviewCheck.IsChecked = _config.PreferBuiltInPreview;
            AutoCheckUpdatesCheck.IsChecked = _config.AutoCheckUpdates;
            AutoStartCheck.IsChecked = AppConfigService.IsAutoStartEnabled();

            SettingsDiagText.Text = BuildDiagnosticsText();
            ElevatedRelaunchBtn.Visibility = _isElevated ? Visibility.Visible : Visibility.Collapsed;
            RefreshPluginsCenterUi();
        }
        finally
        {
            _isInitializingSettingsUi = false;
        }

        SettingsDrawer.Visibility = Visibility.Visible;
    }

    private void CloseDrawers_Click(object sender, RoutedEventArgs e)
    {
        bool hadWallpaperOpen = WallpaperDrawer.Visibility == Visibility.Visible;
        WallpaperDrawer.Visibility = Visibility.Collapsed;
        SettingsDrawer.Visibility = Visibility.Collapsed;
        if (hadWallpaperOpen)
        {
            ReleaseWallpaperCacheThumbnails();
        }
        Grid.SetRow(WallpaperDrawer, 1);
        Grid.SetRowSpan(WallpaperDrawer, 6);
        Grid.SetRow(SettingsDrawer, 1);
        Grid.SetRowSpan(SettingsDrawer, 6);
        SetLegacyContentVisible(true);
        if (_config.MultiBoxMode && _isShowingFloatingDrawer)
        {
            _isShowingFloatingDrawer = false;
            BackdropHelper.SetBlurEnabled(this, false);
            _windowHelper.ResetPeekFlagWithoutShow();
            Hide();
            ScheduleMemoryTrim(1800);
        }
        else if (hadWallpaperOpen)
        {
            ScheduleMemoryTrim(1800);
        }
    }

    private void FloatingDrawerHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !_config.MultiBoxMode || !_isShowingFloatingDrawer) return;
        // Skip drags/double-clicks originating from header buttons or checkboxes
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null)
        {
            if (dep is System.Windows.Controls.Primitives.ButtonBase) return;
            dep = VisualTreeHelper.GetParent(dep);
        }

        if (e.ClickCount == 2)
        {
            var wa = GetCurrentWorkAreaDips();
            Width = Math.Min(540.0, Math.Max(420.0, wa.Width - 36));
            Height = Math.Min(740.0, Math.Max(440.0, wa.Height - 50));
            Left = wa.Left + Math.Max(8, (wa.Width - Width) / 2.0);
            Top = wa.Top + Math.Max(8, (wa.Height - Height) / 2.0);
            _config.FloatingDrawerWidth = null;
            _config.FloatingDrawerHeight = null;
            AppConfigService.Save(_config);
            e.Handled = true;
            return;
        }

        try { DragMove(); } catch { }
    }

    private void ReorderNativeDesktop_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        ReorderNativeDesktopNow();
    }

    private void NewFolderBox_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        PromptCreateFolderBox();
    }

    private void UndoReorderDesktop_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        UndoReorderDesktopNow();
    }

    private void SaveDesktopSnapshot_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        SaveDesktopSnapshotNow();
    }

    private void OpenRulesManager_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        OpenRulesManagerWindow();
    }

    // === v3.7.0: Desktop Snapshots & Undo ===

    public void UndoReorderDesktopNow()
    {
        if (!NativeDesktopService.IsNativeIconsVisible())
        {
            NativeDesktopService.RestoreNativeIcons(force: true);
            _desktopLayout.NotifyIconsRestored();
            _isCleanScreenHidden = false;
            _trayIconEngine?.SetIconsHidden(false);
            System.Threading.Thread.Sleep(150);
        }
        var res = _desktopLayout.UndoLastReorder();
        SetStatus(res.Message);
        try
        {
            _trayIcon?.ShowBalloonTip(2200, AppInfo.AppName, res.Message,
                res.Success ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
        }
        catch { }
    }

    public void SaveDesktopSnapshotNow()
    {
        var res = _desktopLayout.SaveManualSnapshot();
        SetStatus(res.Message);
        try
        {
            _trayIcon?.ShowBalloonTip(2200, AppInfo.AppName, res.Message,
                res.Success ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
        }
        catch { }
    }

    private void PopulateSnapshotsSubMenu()
    {
        if (_snapshotsMenuItem == null) return;
        _snapshotsMenuItem.DropDownItems.Clear();

        var saveItem = new System.Windows.Forms.ToolStripMenuItem("＋ 保存当前桌面布局快照");
        saveItem.Click += (_, _) => Dispatcher.BeginInvoke(SaveDesktopSnapshotNow);
        _snapshotsMenuItem.DropDownItems.Add(saveItem);

        var list = _desktopLayout.GetManualSnapshots();
        if (list.Count == 0)
        {
            var empty = new System.Windows.Forms.ToolStripMenuItem("（暂无手动快照）") { Enabled = false };
            _snapshotsMenuItem.DropDownItems.Add(empty);
            return;
        }

        _snapshotsMenuItem.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        foreach (var snap in list)
        {
            string id = snap.Id;
            var mi = new System.Windows.Forms.ToolStripMenuItem($"恢复：{snap.DisplayLabel}");
            mi.Click += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                var res = _desktopLayout.RestoreManualSnapshot(id);
                SetStatus(res.Message);
                try
                {
                    _trayIcon?.ShowBalloonTip(2200, AppInfo.AppName, res.Message,
                        res.Success ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
                }
                catch { }
            });
            _snapshotsMenuItem.DropDownItems.Add(mi);
        }

        _snapshotsMenuItem.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        var clearItem = new System.Windows.Forms.ToolStripMenuItem("清空全部手动快照");
        clearItem.Click += (_, _) => Dispatcher.BeginInvoke(() => _desktopLayout.ClearManualSnapshots());
        _snapshotsMenuItem.DropDownItems.Add(clearItem);
    }

    // === v3.7.0: Global Unified Quick Search ===

    private void WarmUpStartMenuAppsCacheAsync(bool force = false)
    {
        bool dark = _isDarkTheme;
        if (!force &&
            _cachedStartMenuItems.Count > 0 &&
            _cachedStartMenuDarkTheme == dark &&
            (DateTime.UtcNow - _cachedStartMenuItemsUtc) < TimeSpan.FromMinutes(5))
        {
            return;
        }
        if (Interlocked.CompareExchange(ref _startMenuWarmInFlight, 1, 0) != 0) return;

        _ = Task.Run(() =>
        {
            try
            {
                static SolidColorBrush MakeBrush(string hex)
                {
                    var b = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
                    b.Freeze();
                    return b;
                }
                var startBg = MakeBrush(dark ? "#2B6366F1" : "#1C4F46E5");
                var startFg = MakeBrush(dark ? "#A5B4FC" : "#4338CA");

                var hits = SystemSearchService.GetStartMenuApps(forceRefresh: force);
                var items = new List<QuickSearchResultItem>(hits.Count);
                foreach (var sm in hits)
                {
                    var icon = IconHelper.GetIcon(sm.FullPath, isDirectory: false, 24);
                    items.Add(new QuickSearchResultItem
                    {
                        Key = sm.FullPath,
                        Title = sm.DisplayName,
                        Subtitle = string.IsNullOrWhiteSpace(sm.FolderLabel) ? sm.FullPath : $"{sm.FolderLabel}  ·  开始菜单",
                        BadgeText = "开始菜单",
                        BadgeBg = startBg,
                        BadgeFg = startFg,
                        Icon = icon,
                        Scope = "App",
                        FilePath = sm.FullPath,
                        AppEntry = new AppShortcutEntry
                        {
                            DisplayName = sm.DisplayName,
                            FullPath = sm.FullPath,
                            Category = "常用",
                            Icon = icon
                        },
                        SortTime = DateTime.MinValue
                    });
                }

                _cachedStartMenuItems = items;
                _cachedStartMenuDarkTheme = dark;
                _cachedStartMenuItemsUtc = DateTime.UtcNow;
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _startMenuWarmInFlight, 0);
            }
        });
    }

    public void ToggleQuickSearchWindow()
    {
        if (_quickSearchWindow != null && _quickSearchWindow.IsVisible)
        {
            _quickSearchWindow.HideForReuse();
            ScheduleMemoryTrim(2200);
            return;
        }

        if (_shortcutsCache.Count == 0)
        {
            _shortcutsCache = _aggregator.LoadDesktopShortcuts(_config.GroupLeftShortcuts, _config.LeftShortcutOrder);
        }

        var corpus = BuildQuickSearchCorpus();
        if (_quickSearchWindow == null)
        {
            var win = new QuickSearchWindow(
                corpus,
                _isDarkTheme,
                (fe, siblings, idx, onNav, onReturnFocus, onPreviewClosed) =>
                    QuickPreviewEntry(fe, siblings, idx, onNav, onReturnFocus, onPreviewClosed),
                OpenEntry,
                LaunchAppShortcut,
                fe => RecycleEntries(new List<FileEntry> { fe }));
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_quickSearchWindow, win)) _quickSearchWindow = null;
            };
            _quickSearchWindow = win;
        }

        _quickSearchWindow.ShowAndFocus(corpus, GetUsageBoostScore);
    }

    private List<QuickSearchResultItem> BuildQuickSearchCorpus()
    {
        var list = new List<QuickSearchResultItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static SolidColorBrush MakeBrush(string hex)
        {
            var b = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        var appBg = MakeBrush(_isDarkTheme ? "#3306B6D4" : "#1E0284C7");
        var appFg = MakeBrush(_isDarkTheme ? "#67E8F9" : "#0369A1");

        // 1. Desktop Apps & Shortcuts
        foreach (var app in _shortcutsCache)
        {
            string key = string.IsNullOrWhiteSpace(app.FullPath) ? "sys:" + app.DisplayName : app.FullPath;
            if (!seen.Add(key)) continue;
            list.Add(new QuickSearchResultItem
            {
                Key = key,
                Title = app.DisplayName,
                Subtitle = app.SystemKind == SystemShortcutKind.None ? app.FullPath : "系统快捷入口",
                BadgeText = app.Category == "游戏" ? "游戏" : "软件",
                BadgeBg = appBg,
                BadgeFg = appFg,
                Icon = app.Icon,
                Scope = "App",
                FilePath = app.FullPath,
                AppEntry = app,
                SortTime = DateTime.MinValue
            });
        }

        // 1b. Pre-warmed Start Menu installed apps (ZERO sync icon extraction on UI thread!)
        var seenAppTitles = new HashSet<string>(
            list.Where(x => x.Scope == "App").Select(x => x.Title),
            StringComparer.OrdinalIgnoreCase);
        var smSnapshot = _cachedStartMenuItems;
        foreach (var smItem in smSnapshot)
        {
            if (!seen.Add(smItem.FilePath) || !seenAppTitles.Add(smItem.Title)) continue;
            list.Add(smItem);
        }
        WarmUpStartMenuAppsCacheAsync();

        void AddFiles(IEnumerable<FileEntry> entries, string scope)
        {
            foreach (var fe in entries)
            {
                if (string.IsNullOrWhiteSpace(fe.FullPath) || !seen.Add(fe.FullPath)) continue;
                list.Add(new QuickSearchResultItem
                {
                    Key = fe.FullPath,
                    Title = fe.Name,
                    Subtitle = $"{fe.PrimaryTimeLabel}  ·  {fe.DirectoryPath}",
                    BadgeText = fe.IsPinned ? $"★ {fe.SourceTag}" : fe.SourceTag,
                    BadgeBg = fe.SourceBadgeBg,
                    BadgeFg = fe.SourceBadgeFg,
                    Icon = fe.Icon,
                    Scope = scope,
                    FilePath = fe.FullPath,
                    FileEntry = fe,
                    SortTime = fe.ShowOpenedTime ? fe.OpenedTime : (fe.ModifiedTime > fe.CreatedTime ? fe.ModifiedTime : fe.CreatedTime)
                });
            }
        }

        AddFiles(_recentCache, "Recent");
        AddFiles(_desktopCache, "Desktop");
        AddFiles(_downloadsCache, "Downloads");

        // Include items cached inside user-created custom folder drawers
        foreach (var box in _boxWindows)
        {
            if (box.BoxConfig.Kind == "Folder")
            {
                AddFiles(box.GetCachedItems(), "Desktop");
            }
        }

        // Include already-loaded pinned items from memory (avoid sync disk I/O on hotkey open)
        if (_config.PinnedPaths.Count > 0 && PinnedListBox.ItemsSource is IEnumerable<FileEntry> loadedPins)
        {
            AddFiles(loadedPins, "Recent");
        }

        return list;
    }

    private void LaunchAppShortcut(AppShortcutEntry app)
    {
        try
        {
            if (app.SystemKind == SystemShortcutKind.ThisPC)
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:MyComputerFolder") { UseShellExecute = true });
            else if (app.SystemKind == SystemShortcutKind.RecycleBin)
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
            else if (!string.IsNullOrWhiteSpace(app.FullPath))
            {
                Process.Start(new ProcessStartInfo { FileName = app.FullPath, UseShellExecute = true });
                RecordFileOpen(app.FullPath);
            }
        }
        catch (Exception ex)
        {
            SetStatus("启动失败：" + ex.Message);
        }
    }

    // === v3.7.0: Auto-Classification Rules Manager ===

    public void OpenRulesManagerWindow()
    {
        if (_rulesManagerWindow != null && _rulesManagerWindow.IsLoaded)
        {
            _rulesManagerWindow.Activate();
            return;
        }

        var win = new RulesManagerWindow(
            _config,
            _isDarkTheme,
            () => { },
            PinFolderPathAsDrawer,
            () =>
            {
                RefreshDesktopData();
                if (_config.NativeSplitDesktop && !_config.TakeoverNativeDesktop)
                {
                    _desktopLayout.ArrangeNewItemsIfAny();
                }
            });
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_rulesManagerWindow, win)) _rulesManagerWindow = null;
            ScheduleMemoryTrim(2200);
        };
        _rulesManagerWindow = win;
        win.Show();
    }

    public void ApplyDesktopRulesNow()
    {
        if (_config.ClassificationRules.Count == 0)
        {
            OpenRulesManagerWindow();
            return;
        }
        var (previewCount, previewPerRule, _) = DesktopRuleService.ApplyRulesToDesktop(_config.ClassificationRules, dryRun: true);
        if (previewCount == 0)
        {
            string emptyMsg = "当前桌面没有匹配已启用规则的文件";
            SetStatus(emptyMsg);
            try { _trayIcon?.ShowBalloonTip(2200, AppInfo.AppName, emptyMsg, System.Windows.Forms.ToolTipIcon.Info); } catch { }
            return;
        }

        string previewDetail = string.Join(" · ", previewPerRule.Select(kv => $"{kv.Key} {kv.Value}"));
        var confirm = System.Windows.MessageBox.Show(
            $"即将按已启用规则整理桌面上的 {previewCount} 个文件：\n{previewDetail}\n\n（绝不会移动软件快捷方式与文件夹）\n是否立即执行？",
            $"{AppInfo.AppName} · 确认按规则整理",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var (moved, perRule, _) = DesktopRuleService.ApplyRulesToDesktop(_config.ClassificationRules, dryRun: false);
        string msg = moved > 0
            ? $"按规则整理完成：{moved} 个文件（{string.Join(" · ", perRule.Select(kv => $"{kv.Key} {kv.Value}"))}）"
            : "未能移动匹配文件（可能被其他程序占用）";
        SetStatus(msg);
        try { _trayIcon?.ShowBalloonTip(2500, AppInfo.AppName, msg, System.Windows.Forms.ToolTipIcon.Info); } catch { }
        if (moved > 0) RefreshDesktopData();
    }

    public void PinFolderPathAsDrawer(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var existing = _config.Boxes.FirstOrDefault(b =>
            b.Kind == "Folder" && string.Equals(b.FolderPath, folder, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.IsVisible = true;
            AppConfigService.Save(_config);
            if (!_config.MultiBoxMode) SetMultiBoxMode(true);
            else CreateAndShowBoxWindows();
            return;
        }

        var wa = GetCurrentWorkAreaDips();
        int customCount = _config.Boxes.Count(b => b.Kind == "Folder");
        string title = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(title)) title = folder;

        var newCfg = new DeskBoxConfig
        {
            Id = "folder_" + Guid.NewGuid().ToString("N")[..8],
            Title = title,
            Kind = "Folder",
            FolderPath = folder,
            Left = wa.Left + 220 + (customCount % 3) * 380,
            Top = wa.Top + 60 + (customCount / 3) * 52,
            Width = 370,
            Height = 520,
            IsRolledUp = false,
            AutoRollUpOnLeave = true,
            EdgeDockMode = "None",
            SubFilter = "ALL",
            IsVisible = true
        };
        _config.Boxes.Add(newCfg);
        AppConfigService.Save(_config);

        if (!_config.MultiBoxMode) SetMultiBoxMode(true);
        else
        {
            var win = new DeskBoxWindow(this, newCfg);
            _boxWindows.Add(win);
            win.Show();
        }
    }

    // === v3.7.0: Shared Themed Rename & New Folder Dialogs ===

    public bool PromptRenameEntry(FileEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.FullPath) || (!File.Exists(entry.FullPath) && !Directory.Exists(entry.FullPath)))
            return false;

        string? newName = ShowInputDialog(
            entry.IsDirectory ? "重命名文件夹" : "重命名文件",
            entry.Name,
            selectStemOnly: !entry.IsDirectory);
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, entry.Name, StringComparison.Ordinal))
            return false;

        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            SetStatus("重命名失败：文件名包含非法字符");
            return false;
        }

        string parentDir = Path.GetDirectoryName(entry.FullPath) ?? "";
        string destPath = Path.Combine(parentDir, newName);
        if (File.Exists(destPath) || Directory.Exists(destPath))
        {
            SetStatus("重命名失败：目标名称已存在");
            return false;
        }

        try
        {
            if (entry.IsDirectory) Directory.Move(entry.FullPath, destPath);
            else File.Move(entry.FullPath, destPath);

            int pinIdx = _config.PinnedPaths.FindIndex(p => p.Equals(entry.FullPath, StringComparison.OrdinalIgnoreCase));
            if (pinIdx >= 0)
            {
                _config.PinnedPaths[pinIdx] = destPath;
                AppConfigService.Save(_config);
            }
            SetStatus($"已重命名为：{newName}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("重命名失败：" + ex.Message);
            return false;
        }
    }

    public bool PromptCreateNewFolderIn(string parentDir, out string createdName)
    {
        createdName = string.Empty;
        if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir)) return false;

        string defaultName = "新建文件夹";
        int seq = 2;
        while (Directory.Exists(Path.Combine(parentDir, defaultName)) && seq < 100)
        {
            defaultName = $"新建文件夹 ({seq++})";
        }

        string? name = ShowInputDialog("新建文件夹", defaultName, selectStemOnly: false);
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            SetStatus("新建失败：文件夹名称包含非法字符");
            return false;
        }

        string target = Path.Combine(parentDir, name);
        try
        {
            Directory.CreateDirectory(target);
            createdName = name;
            SetStatus($"已新建文件夹：{name}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("新建文件夹失败：" + ex.Message);
            return false;
        }
    }

    private string? ShowInputDialog(string title, string initialValue, bool selectStemOnly)
    {
        var res = System.Windows.Application.Current.Resources;
        var dlg = new Window
        {
            Title = title,
            Width = 350,
            Height = 152,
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
            Text = initialValue,
            FontSize = 13,
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 12),
            Background = res["InputBgBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent,
            Foreground = res["TextPrimaryBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White,
            BorderBrush = res["InputBorderBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray,
            CaretBrush = res["AccentBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Cyan
        };
        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var ok = new System.Windows.Controls.Button { Content = "确定", Width = 72, Padding = new Thickness(0, 4, 0, 4), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new System.Windows.Controls.Button { Content = "取消", Width = 72, Padding = new Thickness(0, 4, 0, 4), IsCancel = true };
        ok.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        sp.Children.Add(tb);
        sp.Children.Add(btns);
        dlg.Content = sp;
        dlg.Loaded += (_, _) =>
        {
            tb.Focus();
            if (selectStemOnly)
            {
                int dot = initialValue.LastIndexOf('.');
                if (dot > 0) tb.Select(0, dot);
                else tb.SelectAll();
            }
            else
            {
                tb.SelectAll();
            }
        };

        return dlg.ShowDialog() == true ? tb.Text.Trim() : null;
    }

    private void PresetTopRollup_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        ApplyBoxLayoutPreset("TopRollup");
    }

    private void PresetRightVertical_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        ApplyBoxLayoutPreset("RightVertical");
    }

    private void PresetRightTwoCol_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        ApplyBoxLayoutPreset("RightTwoCol");
    }

    private void PresetSingleWindow_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        ApplyBoxLayoutPreset("SingleWindow");
    }

    private void LayoutModeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettingsUi || !IsLoaded) return;
        if (LayoutModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag && !string.IsNullOrWhiteSpace(tag))
        {
            bool keepSettingsOpen = SettingsDrawer.Visibility == Visibility.Visible;
            ApplyBoxLayoutPreset(tag);
            if (keepSettingsOpen)
            {
                OpenFloatingDrawer("Settings");
            }
        }
    }

    private void GlassOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingSettingsUi || !IsLoaded) return;
        _config.GlassOpacity = Math.Clamp(e.NewValue, 0.10, 0.90);
        OpacityValText.Text = $"{(int)Math.Round(_config.GlassOpacity * 100)}%";
        ApplyThemeResources(_isDarkTheme);
        _geometrySaveTimer.Change(400, Timeout.Infinite);
    }

    private void FontSizeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettingsUi || !IsLoaded) return;
        if (FontSizeCombo.SelectedItem is ComboBoxItem item && double.TryParse(item.Tag as string, out double val))
        {
            _config.FontSizeBase = val;
            ApplyFontSizeResource(val);
            AppConfigService.Save(_config);
        }
    }

    private void ArchiveDaysCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettingsUi || !IsLoaded) return;
        if (ArchiveDaysCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag as string, out int days))
        {
            _config.ArchiveStaleDays = days;
            AppConfigService.Save(_config);
            UpdateArchiveButtonVisibility();
        }
    }

    private void AutoHideDelayCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingSettingsUi || !IsLoaded) return;
        if (AutoHideDelayCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag as string, out int ms))
        {
            ApplyAutoHideDelayToAllBoxes(ms);
        }
    }

    public void ApplyAutoHideDelayToAllBoxes(int delayMs)
    {
        int clamped = Math.Clamp(delayMs, 0, 10000);
        foreach (var cfg in _config.Boxes)
        {
            cfg.AutoHideDelayMs = clamped;
        }
        foreach (var box in _boxWindows)
        {
            box.SetAutoHideDelayMs(clamped);
        }
        AppConfigService.Save(_config);
    }

    private void SettingsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingSettingsUi || !IsLoaded) return;

        bool nativeSplit = NativeSplitDesktopCheck.IsChecked == true;
        if (nativeSplit != _config.NativeSplitDesktop)
        {
            SetNativeSplitDesktop(nativeSplit, save: false);
            _isInitializingSettingsUi = true;
            TakeoverCheck.IsChecked = _config.TakeoverNativeDesktop;
            _isInitializingSettingsUi = false;
        }

        bool edgeHintGlow = EdgeHintGlowCheck.IsChecked == true;
        if (edgeHintGlow != _config.ShowEdgeHintGlow)
        {
            _config.ShowEdgeHintGlow = edgeHintGlow;
            foreach (var b in _boxWindows) b.RefreshEdgeHintVisibility();
        }

        bool showDeskBox = ShowDesktopBoxCheck.IsChecked == true;
        if (showDeskBox != _config.ShowDesktopBox) SetShowDesktopBox(showDeskBox, save: false);

        bool wpEnabled = WallpaperFeatureCheck.IsChecked == true;
        if (wpEnabled != _config.WallpaperFeatureEnabled) SetWallpaperFeatureEnabled(wpEnabled);

        bool autoWpTheme = AutoWallpaperThemeCheck.IsChecked == true;
        if (autoWpTheme != _config.AutoThemeByWallpaper) SetAutoWallpaperTheme(autoWpTheme);

        bool lockBoxes = LockAllBoxesCheck.IsChecked == true;
        if (lockBoxes != _config.LockAllBoxes) SetLayoutLocked(lockBoxes);

        bool edgeHide = EdgeAutoHideCheck.IsChecked == true;
        if (edgeHide != _config.EdgeAutoHide) SetEdgeAutoHide(edgeHide, save: false);

        bool dblClick = DoubleClickToggleCheck.IsChecked == true;
        if (dblClick != _config.DoubleClickDesktopToggle)
        {
            SetDoubleClickDesktopToggle(dblClick, save: false);
        }

        bool takeover = TakeoverCheck.IsChecked == true;
        if (takeover != _config.TakeoverNativeDesktop)
        {
            ApplyTakeoverMode(takeover, save: false);
            _isInitializingSettingsUi = true;
            NativeSplitDesktopCheck.IsChecked = _config.NativeSplitDesktop;
            _isInitializingSettingsUi = false;
        }

        bool trayAnim = TrayAnimationCheck.IsChecked == true;
        if (trayAnim != _config.TrayAnimationEnabled)
        {
            SetTrayAnimationEnabled(trayAnim);
        }

        bool quickSearchHotkey = QuickSearchHotkeyCheck.IsChecked == true;
        if (quickSearchHotkey != _config.EnableQuickSearchHotkey)
        {
            _config.EnableQuickSearchHotkey = quickSearchHotkey;
            _windowHelper.SetQuickSearchHotkeyEnabled(quickSearchHotkey);
            if (_quickSearchMenuItem != null)
            {
                _quickSearchMenuItem.Text = $"🔍 全局搜索 ({_windowHelper.SearchHotkeyLabel})";
            }
        }

        bool doubleCtrl = DoubleCtrlQuickSearchCheck.IsChecked == true;
        if (doubleCtrl != _config.EnableDoubleCtrlQuickSearch)
        {
            _config.EnableDoubleCtrlQuickSearch = doubleCtrl;
            _windowHelper.SetDoubleCtrlQuickSearchEnabled(doubleCtrl);
        }

        bool preferBuiltIn = PreferBuiltInPreviewCheck.IsChecked == true;
        if (preferBuiltIn != _config.PreferBuiltInPreview)
        {
            _config.PreferBuiltInPreview = preferBuiltIn;
        }

        bool autoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true;
        if (autoCheckUpdates != _config.AutoCheckUpdates)
        {
            _config.AutoCheckUpdates = autoCheckUpdates;
        }

        bool autoStart = AutoStartCheck.IsChecked == true;
        AppConfigService.SetAutoStart(autoStart);
        if (_autoStartMenuItem != null) _autoStartMenuItem.Checked = autoStart;

        AppConfigService.Save(_config);
    }

    private void RelaunchNormal_Click(object sender, RoutedEventArgs e) => RelaunchAsNonElevated();

    private void OpenWallpapersFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_wallpapers.WallpapersRootDir}\"") { UseShellExecute = true }); }
        catch { }
    }

    private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppConfigService.ConfigDir}\"") { UseShellExecute = true }); }
        catch { }
    }

    private void ResetLeftOrder_Click(object sender, RoutedEventArgs e) => ResetLeftShortcutOrder();

    private void RefreshPluginsBtn_Click(object sender, RoutedEventArgs e) => RefreshPluginsCenterUi();

    private void RefreshPluginsCenterUi()
    {
        if (PluginsListPanel == null) return;
        PluginsListPanel.Children.Clear();
        PluginsFootNote.Text = "正在检测插件状态...";

        _ = Task.Run(() =>
        {
            var snapshots = PluginManagerService.RegisteredPlugins
                .Select(p => (Desc: p, Probe: p.Probe()))
                .ToList();
            bool hasListary = PluginManagerService.IsListaryPresent();

            Dispatcher.BeginInvoke(() =>
            {
                PluginsListPanel.Children.Clear();
                foreach (var (desc, probe) in snapshots)
                {
                    PluginsListPanel.Children.Add(BuildPluginRowCard(desc, probe));
                }
                PluginsFootNote.Text = hasListary
                    ? "检测到本机已安装 Listary，抽屉搜索将继续和平共存，不会重复打扰推荐。"
                    : "全部插件均通过微软官方 winget 源按需安装，独立升级/卸载，熊猫本体始终纯净。";
            });
        });
    }

    private Border BuildPluginRowCard(PluginDescriptor desc, PluginProbeResult probe)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(0, 0, 0, 6),
            BorderThickness = new Thickness(1)
        };
        card.SetResourceReference(Border.BackgroundProperty, "InputBgBrush");
        card.SetResourceReference(Border.BorderBrushProperty, probe.IsRunning ? "AccentGoldBrush" : "RowBorderBrush");

        var root = new StackPanel();
        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var nameTb = new TextBlock
        {
            Text = desc.Name,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        titleStack.Children.Add(nameTb);

        var catBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(6, 0, 0, 0)
        };
        catBadge.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        var catText = new TextBlock
        {
            Text = $"{desc.Category} · {desc.ApproxSize}",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold
        };
        catText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        catBadge.Child = catText;
        titleStack.Children.Add(catBadge);
        Grid.SetColumn(titleStack, 0);
        topRow.Children.Add(titleStack);

        var statusTb = new TextBlock
        {
            Text = probe.StatusText,
            FontSize = 10,
            FontWeight = probe.IsRunning ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = probe.IsRunning
                ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0xC4, 0x51))
                : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x94, 0xA3, 0xB8)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(statusTb, 1);
        topRow.Children.Add(statusTb);
        root.Children.Add(topRow);

        var descTb = new TextBlock
        {
            Text = $"{desc.Tagline}（{desc.License}）",
            FontSize = 10.2,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 6)
        };
        descTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        root.Children.Add(descTb);

        var actions = new WrapPanel();
        var btnStyle = (Style)FindResource("HeaderBtnStyle");

        if (!probe.IsInstalled)
        {
            var installBtn = new System.Windows.Controls.Button { Content = "一键安装", Style = btnStyle, Margin = new Thickness(0, 0, 5, 2) };
            installBtn.Click += async (_, _) =>
            {
                installBtn.IsEnabled = false;
                statusTb.Text = "正在安装...";
                var (ok, msg) = await PluginManagerService.InstallOrUpdatePluginAsync(desc.Id, isUpdate: false, p => Dispatcher.BeginInvoke(() => statusTb.Text = p));
                statusTb.Text = msg;
                SetStatus(msg);
                RefreshPluginsCenterUi();
            };
            actions.Children.Add(installBtn);
        }
        else
        {
            if (!probe.IsRunning && !string.IsNullOrWhiteSpace(probe.ExecutablePath) && desc.TryLaunchBackground != null)
            {
                var startBtn = new System.Windows.Controls.Button { Content = "后台启动", Style = btnStyle, Margin = new Thickness(0, 0, 5, 2) };
                startBtn.Click += (_, _) =>
                {
                    bool ok = desc.TryLaunchBackground(probe.ExecutablePath);
                    SetStatus(ok ? $"已后台启动 {desc.Name}" : $"启动 {desc.Name} 失败");
                    RefreshPluginsCenterUi();
                };
                actions.Children.Add(startBtn);
            }

            var updBtn = new System.Windows.Controls.Button { Content = "检查更新", Style = btnStyle, Margin = new Thickness(0, 0, 5, 2) };
            updBtn.Click += async (_, _) =>
            {
                updBtn.IsEnabled = false;
                statusTb.Text = "正在检查更新...";
                var (ok, msg) = await PluginManagerService.InstallOrUpdatePluginAsync(desc.Id, isUpdate: true, p => Dispatcher.BeginInvoke(() => statusTb.Text = p));
                SetStatus(msg);
                RefreshPluginsCenterUi();
            };
            actions.Children.Add(updBtn);

            var uninstBtn = new System.Windows.Controls.Button { Content = "卸载", Style = btnStyle, Margin = new Thickness(0, 0, 5, 2) };
            uninstBtn.Click += async (_, _) =>
            {
                var ans = System.Windows.MessageBox.Show($"确定要卸载插件「{desc.Name}」吗？\n卸载后熊猫烧香会自动平滑退回内置功能。", "卸载插件", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ans != MessageBoxResult.Yes) return;
                uninstBtn.IsEnabled = false;
                var (_, msg) = await PluginManagerService.UninstallPluginAsync(desc.Id, p => Dispatcher.BeginInvoke(() => statusTb.Text = p));
                SetStatus(msg);
                RefreshPluginsCenterUi();
            };
            actions.Children.Add(uninstBtn);
        }

        var webBtn = new System.Windows.Controls.Button { Content = "官网", Style = btnStyle, Margin = new Thickness(0, 0, 0, 2) };
        webBtn.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(desc.OfficialUrl) { UseShellExecute = true }); } catch { }
        };
        actions.Children.Add(webBtn);

        root.Children.Add(actions);
        card.Child = root;
        return card;
    }

    private void ShowOnboarding_Click(object sender, RoutedEventArgs e)
    {
        CloseDrawers_Click(sender, e);
        ShowOnboardingWindow(isFirstRun: false);
    }

    // === UI Event Handlers ===

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_config.MultiBoxMode)
        {
            if (e.LeftButton == MouseButtonState.Pressed && _isShowingFloatingDrawer)
            {
                try { DragMove(); } catch { }
            }
            return;
        }
        if (e.ClickCount == 2)
        {
            ApplyCollapseState(true, save: true);
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
            var wa = GetCurrentWorkAreaDips();
            if (Math.Abs((Left + Width) - wa.Right) <= 28) Left = wa.Right - Width - 10;
            if (Math.Abs(Top - wa.Top) <= 24) Top = wa.Top + 10;
            SaveWindowGeometry();
            _windowHelper.EnsureDesktopBottom();
        }
    }

    private void SnapRight_Click(object sender, RoutedEventArgs e)
    {
        if (_config.MultiBoxMode) return;
        SnapToRightFullHeight(save: true);
        _windowHelper.EnsureDesktopBottom();
        SetStatus("已靠右贴边并铺满工作区高度");
    }

    private void CollapsedPill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_config.MultiBoxMode)
        {
            CollapsedView.Visibility = Visibility.Collapsed;
            Hide();
            return;
        }
        ApplyCollapseState(false, save: true);
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        if (_config.MultiBoxMode)
        {
            CloseDrawers_Click(sender, e);
            return;
        }
        ApplyCollapseState(true, save: true);
    }
    private void PeekToggle_Click(object sender, RoutedEventArgs e) => TogglePeekMode();
    private void ThemeToggle_Click(object sender, RoutedEventArgs e) => ToggleTheme();

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshAllData();
        RefreshLeftShortcuts();
        SetStatus("列表与左侧图标已刷新 · " + DateTime.Now.ToString("HH:mm:ss"));
    }

    private void ArchiveOldFiles_Click(object sender, RoutedEventArgs e)
    {
        int days = _config.ArchiveStaleDays;
        var res = System.Windows.MessageBox.Show(
            $"将桌面上超过 {days} 天未修改的旧文件按类型（表格/文档/安装包/图片等）统一收纳到桌面「00_历史归档」文件夹中？\n\n· 不会动任何软件图标\n· 不会动近 {days} 天的活跃工作文件\n· 所有文件随时可在 00_历史归档 中找到",
            "一键归档桌面旧文件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res != MessageBoxResult.Yes) return;

        var (moved, _) = _aggregator.ArchiveStaleDesktopFiles(days);
        SetStatus(moved > 0 ? $"已归档 {moved} 个陈年旧文件至 Desktop\\00_历史归档" : $"没有需要归档的 {days} 天前旧文件");
        RefreshAllData();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (TabRecent.IsChecked == true) _activeTab = "Recent";
        else if (TabDesktop.IsChecked == true) _activeTab = "Desktop";
        else _activeTab = "Downloads";

        BuildSubFilterChips();
        UpdateArchiveButtonVisibility();
        ApplyViewFilter();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearchBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        ApplyViewFilter();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F2 && !SearchBox.IsFocused && WallpaperDrawer.Visibility != Visibility.Visible && SettingsDrawer.Visibility != Visibility.Visible)
        {
            var fe = MainListBox.SelectedItem as FileEntry ?? PinnedListBox.SelectedItem as FileEntry;
            if (fe != null && PromptRenameEntry(fe)) RefreshAllData();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_config.MultiBoxMode && _isShowingFloatingDrawer)
            {
                e.Handled = true;
                return;
            }
            if (WallpaperDrawer.Visibility == Visibility.Visible || SettingsDrawer.Visibility == Visibility.Visible)
            {
                CloseDrawers_Click(sender, e);
            }
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !SearchBox.IsFocused)
        {
            var sel = GetSelectedEntries(MainListBox);
            if (sel.Count == 0) sel = GetSelectedEntries(PinnedListBox);
            if (sel.Count > 0) CopyFilesToClipboard(sel);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Space && !SearchBox.IsFocused && WallpaperDrawer.Visibility != Visibility.Visible && SettingsDrawer.Visibility != Visibility.Visible)
        {
            if (MainListBox.SelectedItem is FileEntry fe)
            {
                QuickPreviewEntry(fe, onReturnFocus: () => { try { Activate(); MainListBox.Focus(); } catch { } });
                e.Handled = true;
                return;
            }
            if (PinnedListBox.SelectedItem is FileEntry pfe)
            {
                QuickPreviewEntry(pfe, onReturnFocus: () => { try { Activate(); PinnedListBox.Focus(); } catch { } });
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Enter && !SearchBox.IsFocused && WallpaperDrawer.Visibility != Visibility.Visible && SettingsDrawer.Visibility != Visibility.Visible)
        {
            if (MainListBox.SelectedItem is FileEntry fe) OpenEntry(fe);
            else if (PinnedListBox.SelectedItem is FileEntry pfe) OpenEntry(pfe);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (WallpaperDrawer.Visibility == Visibility.Visible || SettingsDrawer.Visibility == Visibility.Visible)
            {
                CloseDrawers_Click(sender, e);
            }
            else if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Clear();
            }
            else if (_windowHelper.IsPeeking)
            {
                _windowHelper.SetDesktopLayerMode();
                UpdateModeVisuals();
            }
            e.Handled = true;
        }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is FileEntry fe)
        {
            TogglePin(fe);
        }
    }

    public void NotifyDrawerHiddenForTrim()
    {
        if (!_isExiting && !_isShowingFloatingDrawer && !_isSessionLocked)
        {
            ScheduleMemoryTrim(5000);
        }
    }

    private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi?.DataContext is FileEntry fe)
        {
            OpenEntry(fe);
        }
    }

    private void FileList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is System.Windows.Controls.ListBox lb && lb.SelectedItem == null)
        {
            e.Handled = true;
        }
    }

    // === P0: Native-grade Multi-Select Batch Drag-Out ===

    private static ListBoxItem? FindListBoxItem(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ListBoxItem lbi) return lbi;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _isDraggingOut = false;
        _canStartDragOut = false;
        _deferSingleSelectOnMouseUp = false;
        _deferredClickItem = null;

        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi == null) return;
        _canStartDragOut = true;

        if (sender is System.Windows.Controls.ListBox lb &&
            lb.SelectedItems.Count > 1 &&
            Keyboard.Modifiers == ModifierKeys.None)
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
        if (_deferSingleSelectOnMouseUp && !_isDraggingOut && sender is System.Windows.Controls.ListBox lb && _deferredClickItem != null)
        {
            lb.SelectedItems.Clear();
            lb.SelectedItem = _deferredClickItem;
        }
        _canStartDragOut = false;
        _deferSingleSelectOnMouseUp = false;
        _deferredClickItem = null;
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

    private void FileList_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDraggingOut || !_canStartDragOut) return;

        var diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is System.Windows.Controls.ListBox lb)
        {
            var selected = GetSelectedEntries(lb)
                .Where(f => File.Exists(f.FullPath) || Directory.Exists(f.FullPath))
                .ToList();
            if (selected.Count == 0) return;

            _deferSingleSelectOnMouseUp = false;
            _isDraggingOut = true;
            try
            {
                var paths = selected.Select(f => f.FullPath).ToArray();
                var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, paths);
                SetStatus(paths.Length == 1 ? $"正在拖拽：{selected[0].Name}" : $"正在批量拖拽 {paths.Length} 个文件...");
                DragDrop.DoDragDrop(lb, data, System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Link);
            }
            catch { }
            finally
            {
                _isDraggingOut = false;
                _canStartDragOut = false;
            }
        }
    }

    // === Drag-Drop INTO Workbench ===

    private void PinnedPanel_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (!_isDraggingOut && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Link;
            e.Handled = true;
        }
    }

    private void PinnedPanel_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (_isDraggingOut || !e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files) return;

        int added = 0;
        foreach (var f in files)
        {
            if (!_config.PinnedPaths.Any(p => p.Equals(f, StringComparison.OrdinalIgnoreCase)))
            {
                _config.PinnedPaths.Insert(0, f);
                added++;
            }
        }
        if (added > 0)
        {
            AppConfigService.Save(_config);
            SetStatus($"已拖入星标置顶 {added} 项");
            RefreshAllData();
        }
    }

    private void MainListBox_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (!_isDraggingOut && _activeTab == "Desktop" && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void MainListBox_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (_isDraggingOut || _activeTab != "Desktop" || !e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files) return;

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        int copied = 0;
        foreach (var f in files)
        {
            if (!File.Exists(f)) continue;
            try
            {
                var dest = Path.Combine(desktop, Path.GetFileName(f));
                if (string.Equals(f, dest, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(dest))
                {
                    dest = Path.Combine(desktop, $"{Path.GetFileNameWithoutExtension(f)}_{DateTime.Now:HHmmss}{Path.GetExtension(f)}");
                }
                File.Copy(f, dest);
                copied++;
            }
            catch { }
        }
        if (copied > 0)
        {
            SetStatus($"已复制 {copied} 个文件到桌面");
            RefreshAllData();
        }
    }
}
