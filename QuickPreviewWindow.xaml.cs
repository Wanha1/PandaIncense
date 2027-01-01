using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskWorkbench.Models;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class QuickPreviewWindow : Window
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int MultiByteToWideChar(uint codePage, uint dwFlags, byte[] lpMultiByteStr, int cbMultiByte, char[]? lpWideCharStr, int cchWideChar);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const uint CP_ACP = 0;

    public string PreviewedFilePath => _filePath;

    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico" };

    private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".json", ".xml", ".yaml", ".yml", ".csv", ".log", ".ini", ".cfg", ".conf", ".toml",
          ".pem", ".key", ".crt", ".cer", ".pub", ".env", ".gitignore", ".editorconfig", ".reg", ".properties",
          ".srt", ".vtt", ".lrc", ".diff", ".patch", ".lua", ".cpp", ".c", ".h", ".hpp", ".java", ".kt", ".go",
          ".rs", ".rb", ".php", ".vue", ".jsx", ".tsx", ".scss", ".less", ".vb", ".vbs",
          ".css", ".js", ".ts", ".cs", ".py", ".ps1", ".bat", ".cmd", ".sql", ".sh", ".bas" };

    private static readonly HashSet<string> BinaryNoPromoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".sys", ".msi", ".iso", ".bin", ".dat", ".dmp", ".pdb", ".lnk", ".url" };

    private static readonly HashSet<string> RichShellCandidateExts = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".docx", ".doc", ".docm", ".rtf", ".xlsx", ".xls", ".xlsm", ".xlsb",
          ".pptx", ".ppt", ".pptm", ".md", ".html", ".htm", ".svg", ".dwg", ".dxf" };

    private static readonly HashSet<string> ExcelExts = new(StringComparer.OrdinalIgnoreCase)
        { ".xlsx", ".xlsm" };

    private static readonly HashSet<string> WordExts = new(StringComparer.OrdinalIgnoreCase)
        { ".docx" };

    private static readonly HashSet<string> PptExts = new(StringComparer.OrdinalIgnoreCase)
        { ".pptx" };

    private static readonly HashSet<string> ZipExts = new(StringComparer.OrdinalIgnoreCase)
        { ".zip" };

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".m4v" };

    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".m4a", ".flac", ".aac", ".wma", ".ogg" };

    private string _filePath;
    private readonly bool _darkTheme;
    private readonly WallpaperEntry? _wallpaperEntry;
    private readonly Action<WallpaperEntry>? _onApplyWallpaper;
    private readonly Action<WallpaperEntry>? _onToggleFavorite;
    private readonly Func<Action<string>, Task<(bool Ok, string Message)>>? _onInstallQuickLook;
    private FileEntry? _fileEntry;
    private readonly IReadOnlyList<FileEntry>? _siblingList;
    private int _currentIndex;
    private readonly Action<FileEntry>? _onNavigateSelection;
    private readonly Action<string>? _onClosedBySpace;

    private ShellPreviewHost? _shellHost;
    private Guid? _shellClsid;
    private bool _usingBuiltInMode;
    private bool _userLockedFastMode;
    private DispatcherTimer? _mediaTimer;
    private bool _isPlaying;
    private bool _isDraggingSeek;
    private bool _isZoomed;
    private Rect _restoreBounds;
    private bool _isClosed;
    private long _openedTick;
    private int _loadSeq;

    public QuickPreviewWindow(
        FileEntry entry,
        bool darkTheme,
        Func<Action<string>, Task<(bool Ok, string Message)>>? onInstallQuickLook = null,
        IReadOnlyList<FileEntry>? siblingList = null,
        int currentIndex = -1,
        Action<FileEntry>? onNavigateSelection = null,
        Action<string>? onClosedBySpace = null)
    {
        InitializeComponent();
        _filePath = entry.FullPath;
        _fileEntry = entry;
        _darkTheme = darkTheme;
        _onInstallQuickLook = onInstallQuickLook;
        _siblingList = siblingList;
        _currentIndex = currentIndex;
        _onNavigateSelection = onNavigateSelection;
        _onClosedBySpace = onClosedBySpace;
        _openedTick = Environment.TickCount64;

        WindowStartupLocation = WindowStartupLocation.Manual;

        string previewExt = (Path.GetExtension(entry.FullPath) ?? string.Empty).ToLowerInvariant();
        if (!entry.IsDirectory && RichShellCandidateExts.Contains(previewExt))
        {
            var wa = GetCursorMonitorWorkAreaDips();
            Width = Math.Min(960, Math.Max(780, wa.Width * 0.72));
            Height = Math.Min(700, Math.Max(540, wa.Height * 0.78));
        }

        UpdateSiblingNavUi();
        ApplyEntryHeaderAndLoad(entry);
    }

    private void UpdateSiblingNavUi()
    {
        if (_siblingList != null && _siblingList.Count > 1 && _currentIndex >= 0 && _currentIndex < _siblingList.Count)
        {
            SiblingNavPanel.Visibility = Visibility.Visible;
            SiblingIndexText.Text = $"{_currentIndex + 1} / {_siblingList.Count}";
            PrevFileBtn.IsEnabled = _currentIndex > 0;
            NextFileBtn.IsEnabled = _currentIndex < _siblingList.Count - 1;
        }
        else
        {
            SiblingNavPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void NavigateSibling(int delta)
    {
        if (_siblingList == null || _siblingList.Count <= 1 || _currentIndex < 0) return;
        int next = Math.Clamp(_currentIndex + delta, 0, _siblingList.Count - 1);
        if (next == _currentIndex) return;

        _currentIndex = next;
        var nextEntry = _siblingList[next];
        _fileEntry = nextEntry;
        _filePath = nextEntry.FullPath;
        _openedTick = Environment.TickCount64;
        _onNavigateSelection?.Invoke(nextEntry);
        UpdateSiblingNavUi();
        ApplyEntryHeaderAndLoad(nextEntry);
    }

    private void PrevFileBtn_Click(object sender, RoutedEventArgs e) => NavigateSibling(-1);
    private void NextFileBtn_Click(object sender, RoutedEventArgs e) => NavigateSibling(1);

    private void ApplyEntryHeaderAndLoad(FileEntry entry)
    {
        Interlocked.Increment(ref _loadSeq);
        StopMediaPlayback();
        DisposeShellHost();
        HideAllPreviewViews();
        TogglePreviewModeBtn.Visibility = Visibility.Collapsed;
        _shellClsid = null;
        _usingBuiltInMode = false;

        TitleText.Text = entry.Name;
        FileIconImg.Source = entry.Icon ?? IconHelper.GetIcon(entry.FullPath, entry.IsDirectory, 24);
        FooterPath.Text = $"{entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";
        LoadPreview(entry);
    }

    public QuickPreviewWindow(
        WallpaperEntry wallpaper,
        bool darkTheme,
        Action<WallpaperEntry> onApplyWallpaper,
        Action<WallpaperEntry> onToggleFavorite)
    {
        InitializeComponent();
        _filePath = wallpaper.FullPath;
        _darkTheme = darkTheme;
        _wallpaperEntry = wallpaper;
        _onApplyWallpaper = onApplyWallpaper;
        _onToggleFavorite = onToggleFavorite;

        var wa = GetCursorMonitorWorkAreaDips();
        Width = Math.Min(980, Math.Max(680, wa.Width * 0.84));
        Height = Math.Min(660, Math.Max(480, wa.Height * 0.84));
        WindowStartupLocation = WindowStartupLocation.Manual;

        TitleText.Text = wallpaper.Title;
        FileIconImg.Source = IconHelper.GetIcon(wallpaper.FullPath, isDirectory: false, targetSize: 24);
        FileOpenBtn.Visibility = Visibility.Collapsed;
        WpFavBtn.Visibility = Visibility.Visible;
        WpApplyBtn.Visibility = Visibility.Visible;
        WpFavBtn.Content = wallpaper.IsFavorite ? "★ 已收藏" : "☆ 收藏";
        WpApplyBtn.Content = wallpaper.IsCurrent ? "当前壁纸" : "设为桌面壁纸 (Enter)";
        WpApplyBtn.IsEnabled = !wallpaper.IsCurrent;

        LoadWallpaperPreview(wallpaper);
    }

    private static Rect GetCursorMonitorWorkAreaDips()
    {
        try
        {
            var scr = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            var waPx = scr.WorkingArea;
            double sx = 1.0, sy = 1.0;
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
            {
                if (g.DpiX > 0) sx = g.DpiX / 96.0;
                if (g.DpiY > 0) sy = g.DpiY / 96.0;
            }
            return new Rect(waPx.Left / sx, waPx.Top / sy, waPx.Width / sx, waPx.Height / sy);
        }
        catch
        {
            return SystemParameters.WorkArea;
        }
    }

    private void CenterOnCursorMonitor()
    {
        var wa = GetCursorMonitorWorkAreaDips();
        try
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                var scr = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
                var waPx = scr.WorkingArea;
                var fromDev = src.CompositionTarget.TransformFromDevice;
                var tl = fromDev.Transform(new System.Windows.Point(waPx.Left, waPx.Top));
                var br = fromDev.Transform(new System.Windows.Point(waPx.Right, waPx.Bottom));
                wa = new Rect(tl, br);
            }
        }
        catch { }
        Left = wa.Left + Math.Max(10, (wa.Width - Width) / 2.0);
        Top = wa.Top + Math.Max(10, (wa.Height - Height) / 2.0);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) SetForegroundWindow(hwnd);
            Activate();
            Focus();
        }
        catch { }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        BackdropHelper.ApplyWin11Acrylic(this, _darkTheme);
        CenterOnCursorMonitor();
    }

    private void LoadWallpaperPreview(WallpaperEntry wp)
    {
        if (!File.Exists(wp.FullPath))
        {
            FooterPath.Text = "图片文件不存在：" + wp.FullPath;
            return;
        }
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 1920;
            bmp.UriSource = new Uri(wp.FullPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            ImagePreview.Source = bmp;
            ImagePreview.Visibility = Visibility.Visible;

            long sizeBytes = new FileInfo(wp.FullPath).Length;
            string dims = GetImageDimensions(wp.FullPath);
            FooterPath.Text = $"{wp.SourceTag}" +
                              (string.IsNullOrEmpty(dims) ? "" : $"  ·  {dims}") +
                              $"  ·  {FileEntry.FormatFileSize(sizeBytes)}  ·  {wp.FullPath}  ·  Enter 设为壁纸 / 空格·Esc 关闭";
        }
        catch (Exception ex)
        {
            FooterPath.Text = "预览加载失败：" + ex.Message;
        }
    }

    private static string GetImageDimensions(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var img = System.Drawing.Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);
            return $"{img.Width}×{img.Height}";
        }
        catch { return string.Empty; }
    }

    private void LoadPreview(FileEntry entry)
    {
        string ext = (Path.GetExtension(entry.FullPath) ?? string.Empty).ToLowerInvariant();

        // 1. Folder directory listing
        if (entry.IsDirectory && Directory.Exists(entry.FullPath))
        {
            LoadTextAsync(() => DocumentPreviewParser.ParseDirectory(entry.FullPath, 100), entry, "文件夹清单");
            return;
        }

        if (!File.Exists(entry.FullPath))
        {
            ShowMetadataFallback(entry, "文件不存在或已被移动。");
            return;
        }

        // 2. Images
        if (ImageExts.Contains(ext))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 1600;
                bmp.UriSource = new Uri(entry.FullPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                ImagePreview.Source = bmp;
                ImagePreview.Visibility = Visibility.Visible;
                return;
            }
            catch { }
        }

        // 3. Plain text / code (fast themed preview)
        if (TextExts.Contains(ext))
        {
            LoadTextAsync(() => ReadPlainText(entry.FullPath), entry, "文本预览");
            return;
        }

        // 4. ZIP archive listing
        if (ZipExts.Contains(ext))
        {
            LoadTextAsync(() => DocumentPreviewParser.ParseZipArchive(entry.FullPath), entry, "压缩包目录");
            return;
        }

        // 5. Audio / Video
        if (VideoExts.Contains(ext) || AudioExts.Contains(ext))
        {
            StartMediaPreview(entry.FullPath, AudioExts.Contains(ext));
            return;
        }

        // 6. Office (.docx / .xlsx / .xlsm / .pptx): instant 40ms styled built-in view first,
        // then seamlessly auto-upgrade to Microsoft's native original layout after a short grace delay.
        var clsid = ShellPreviewHost.FindPreviewHandlerClsid(ext);
        bool isInstantOffice = WordExts.Contains(ext) || ExcelExts.Contains(ext) || PptExts.Contains(ext);
        if (isInstantOffice)
        {
            _shellClsid = clsid;
            _usingBuiltInMode = true;
            LoadBuiltInFallback(entry, ext, shellFailed: false);
            if (clsid.HasValue)
            {
                TogglePreviewModeBtn.Visibility = Visibility.Visible;
                if (_userLockedFastMode)
                {
                    TogglePreviewModeBtn.Content = "📄 原版排版";
                }
                else
                {
                    TogglePreviewModeBtn.Content = "⏳ 原版加载中...";
                    int seq = _loadSeq;
                    _ = ScheduleProgressiveShellUpgradeAsync(entry, ext, clsid.Value, seq);
                }
            }
            return;
        }

        // 7. Native Windows Shell IPreviewHandler first for PDF / CAD (.dwg) / Markdown / SVG / HTML / old .doc/.xls/.ppt
        if (clsid.HasValue)
        {
            _shellClsid = clsid;
            bool hasFastBuiltIn = ext is ".md" or ".html" or ".htm" or ".svg";
            if (hasFastBuiltIn)
            {
                TogglePreviewModeBtn.Visibility = Visibility.Visible;
                TogglePreviewModeBtn.Content = "⚡ 极速速览";
            }
            _usingBuiltInMode = false;
            MountShellPreviewAsync(entry, ext, clsid.Value, hasFastBuiltIn);
            return;
        }

        // 8. Generic plain-text sniffer (covers .pem, .hosts, extensionless configs, unknown text formats <= 512 KB)
        if (LooksLikePlainTextFile(entry.FullPath))
        {
            LoadTextAsync(() => ReadPlainText(entry.FullPath), entry, "文本预览");
            return;
        }

        // 9. Zero-dependency built-in fallbacks
        LoadBuiltInFallback(entry, ext, shellFailed: false);
    }

    private void HideAllPreviewViews()
    {
        ImagePreview.Visibility = Visibility.Collapsed;
        TextPreview.Visibility = Visibility.Collapsed;
        WordFlowPreview.Visibility = Visibility.Collapsed;
        WordFlowPreview.Document = null;
        ExcelPreviewPanel.Visibility = Visibility.Collapsed;
        MediaPreviewPanel.Visibility = Visibility.Collapsed;
        ShellHostContainer.Visibility = Visibility.Collapsed;
        MetaPreview.Visibility = Visibility.Collapsed;
        LoadingText.Visibility = Visibility.Collapsed;
    }

    private void StopMediaPlayback()
    {
        try { _mediaTimer?.Stop(); } catch { }
        _mediaTimer = null;
        try
        {
            MediaPlayer.Stop();
            MediaPlayer.Close();
            MediaPlayer.Source = null;
        }
        catch { }
        _isPlaying = false;
    }

    private void DisposeShellHost()
    {
        try
        {
            if (_shellHost != null)
            {
                ShellHostContainer.Children.Remove(_shellHost);
                _shellHost.Dispose();
                _shellHost = null;
            }
        }
        catch { }
    }

    private async Task ScheduleProgressiveShellUpgradeAsync(FileEntry entry, string ext, Guid clsid, int seq)
    {
        try
        {
            await Task.Delay(180);
        }
        catch { return; }
        if (_isClosed || seq != _loadSeq || _userLockedFastMode) return;

        await Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed || seq != _loadSeq || _userLockedFastMode) return;
            _usingBuiltInMode = false;
            TogglePreviewModeBtn.Content = "⚡ 极速速览";
            MountShellPreviewAsync(entry, ext, clsid, hasFastBuiltIn: true, keepCurrentViewVisible: true);
        });
    }

    private void MountShellPreviewAsync(FileEntry entry, string ext, Guid clsid, bool hasFastBuiltIn, bool keepCurrentViewVisible = false)
    {
        int seq = _loadSeq;
        DisposeShellHost();
        if (!keepCurrentViewVisible)
        {
            HideAllPreviewViews();
            LoadingText.Text = hasFastBuiltIn
                ? "正在加载原版排版预览（可点右上角「⚡ 极速速览」瞬间查看）..."
                : "正在加载原版排版预览...";
            LoadingText.Visibility = Visibility.Visible;
            FooterPath.Text = $"系统原版预览  ·  {entry.FullPath}   ·   空格 / Esc 关闭 · Enter 打开";
        }
        else
        {
            FooterPath.Text = $"正在切换至微软原版排版...  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置";
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_isClosed || _usingBuiltInMode || seq != _loadSeq) return;
            try
            {
                var host = new ShellPreviewHost(entry.FullPath, clsid)
                {
                    OnLoadSucceeded = () =>
                    {
                        if (_isClosed || _usingBuiltInMode || seq != _loadSeq) return;
                        LoadingText.Visibility = Visibility.Collapsed;
                        WordFlowPreview.Visibility = Visibility.Collapsed;
                        WordFlowPreview.Document = null;
                        ExcelPreviewPanel.Visibility = Visibility.Collapsed;
                        TextPreview.Visibility = Visibility.Collapsed;
                        MetaPreview.Visibility = Visibility.Collapsed;
                        TogglePreviewModeBtn.Content = "⚡ 极速速览";
                        FooterPath.Text = $"系统原版排版  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";
                    },
                    OnLoadFailed = () =>
                    {
                        if (_isClosed || _usingBuiltInMode || seq != _loadSeq) return;
                        DisposeShellHost();
                        ShellHostContainer.Visibility = Visibility.Collapsed;
                        LoadingText.Visibility = Visibility.Collapsed;
                        _usingBuiltInMode = true;
                        TogglePreviewModeBtn.Content = "📄 原版排版";
                        bool builtInVisible = WordFlowPreview.Visibility == Visibility.Visible
                                              || ExcelPreviewPanel.Visibility == Visibility.Visible
                                              || TextPreview.Visibility == Visibility.Visible;
                        if (!keepCurrentViewVisible || !builtInVisible)
                        {
                            LoadBuiltInFallback(entry, ext, shellFailed: true);
                        }
                        else
                        {
                            FooterPath.Text = $"原版预览器加载失败，已保留极速速览  ·  {entry.FullPath}";
                        }
                    }
                };
                _shellHost = host;
                ShellHostContainer.Children.Clear();
                ShellHostContainer.Children.Add(host);
                ShellHostContainer.Visibility = Visibility.Visible;
                if (!keepCurrentViewVisible) LoadingText.Visibility = Visibility.Collapsed;
            }
            catch
            {
                DisposeShellHost();
                ShellHostContainer.Visibility = Visibility.Collapsed;
                LoadingText.Visibility = Visibility.Collapsed;
                _usingBuiltInMode = true;
                TogglePreviewModeBtn.Content = "📄 原版排版";
                bool builtInVisible = WordFlowPreview.Visibility == Visibility.Visible
                                      || ExcelPreviewPanel.Visibility == Visibility.Visible
                                      || TextPreview.Visibility == Visibility.Visible;
                if (!keepCurrentViewVisible || !builtInVisible)
                {
                    LoadBuiltInFallback(entry, ext, shellFailed: true);
                }
            }
        });
    }

    private void TogglePreviewMode_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEntry == null || !_shellClsid.HasValue) return;
        string ext = (Path.GetExtension(_fileEntry.FullPath) ?? string.Empty).ToLowerInvariant();
        bool waitingForUpgrade = TogglePreviewModeBtn.Content?.ToString()?.StartsWith("⏳", StringComparison.Ordinal) == true;
        if (!_usingBuiltInMode || waitingForUpgrade)
        {
            _userLockedFastMode = true;
            _usingBuiltInMode = true;
            Interlocked.Increment(ref _loadSeq);
            DisposeShellHost();
            ShellHostContainer.Visibility = Visibility.Collapsed;
            TogglePreviewModeBtn.Content = "📄 原版排版";
            bool builtInVisible = WordFlowPreview.Visibility == Visibility.Visible
                                  || ExcelPreviewPanel.Visibility == Visibility.Visible
                                  || TextPreview.Visibility == Visibility.Visible;
            if (!builtInVisible)
            {
                HideAllPreviewViews();
                LoadBuiltInFallback(_fileEntry, ext, shellFailed: false);
            }
        }
        else
        {
            _userLockedFastMode = false;
            _usingBuiltInMode = false;
            TogglePreviewModeBtn.Content = "⚡ 极速速览";
            MountShellPreviewAsync(_fileEntry, ext, _shellClsid.Value, hasFastBuiltIn: true, keepCurrentViewVisible: true);
        }
    }

    private static bool LooksLikePlainTextFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0 || fi.Length > 512 * 1024) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int len = (int)Math.Min(fi.Length, 4096);
            var buf = new byte[len];
            int read = fs.Read(buf, 0, len);
            if (read <= 0) return false;

            int suspicious = 0;
            for (int i = 0; i < read; i++)
            {
                byte b = buf[i];
                if (b == 0) return false;
                if (b < 0x09 || (b > 0x0D && b < 0x20 && b != 0x1B)) suspicious++;
            }
            return (suspicious / (double)read) < 0.05;
        }
        catch { return false; }
    }

    private void LoadBuiltInFallback(FileEntry entry, string ext, bool shellFailed)
    {
        if (ExcelExts.Contains(ext))
        {
            int seq = _loadSeq;
            LoadingText.Visibility = Visibility.Visible;
            string path = entry.FullPath;
            _ = Task.Run(() =>
            {
                try
                {
                    var sheets = DocumentPreviewParser.ParseExcel(path);
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || seq != _loadSeq || !_usingBuiltInMode) return;
                        LoadingText.Visibility = Visibility.Collapsed;
                        if (sheets.Count == 0)
                        {
                            ShowMetadataFallback(entry, "工作簿中未检测到可预览的工作表。");
                            return;
                        }
                        ShowExcelSheets(sheets);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || seq != _loadSeq || !_usingBuiltInMode) return;
                        LoadingText.Visibility = Visibility.Collapsed;
                        ShowMetadataFallback(entry, $"表格快速解析失败（{ex.Message}），可按 Enter 用 Excel/WPS 打开。");
                    });
                }
            });
            return;
        }

        if (WordExts.Contains(ext))
        {
            int seq = _loadSeq;
            LoadingText.Text = "正在极速渲染 Word 文档...";
            LoadingText.Visibility = Visibility.Visible;
            string path = entry.FullPath;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_isClosed || seq != _loadSeq || !_usingBuiltInMode) return;
                try
                {
                    var flowDoc = DocumentPreviewParser.BuildWordFlowDocument(path, _darkTheme);
                    LoadingText.Visibility = Visibility.Collapsed;
                    WordFlowPreview.Document = flowDoc;
                    WordFlowPreview.Visibility = Visibility.Visible;
                    FooterPath.Text = $"Word 极速排版  ·  {entry.FullPath}  ·  可点右上角「📄 原版排版」查看插图/红头";
                }
                catch (Exception ex)
                {
                    LoadingText.Visibility = Visibility.Collapsed;
                    ShowMetadataFallback(entry, $"Word 快速解析失败（{ex.Message}），可按 Enter 用 Word/WPS 打开。");
                }
            });
            return;
        }

        if (PptExts.Contains(ext))
        {
            LoadTextAsync(() => DocumentPreviewParser.ParsePowerPoint(entry.FullPath), entry, "PPT 大纲速览");
            return;
        }

        if (ext is ".md" or ".html" or ".htm" or ".svg")
        {
            LoadTextAsync(() => ReadPlainText(entry.FullPath), entry, "源码速览");
            return;
        }

        if (ext == ".pdf")
        {
            ShowMetadataFallback(
                entry,
                shellFailed
                    ? "系统原生 PDF 预览器加载失败。\n你可以按 Enter 用默认软件打开，或安装轻量开源插件 QuickLook 查看完整 PDF 排版。"
                    : "当前系统未注册原生 PDF 预览器。\n你可以按 Enter 用默认软件打开，或安装轻量开源插件 QuickLook 查看完整 PDF 排版。",
                offerQuickLook: true);
            return;
        }

        bool shouldOfferQuickLook = !BinaryNoPromoExts.Contains(ext)
                                    && !PluginManagerService.ProbeQuickLook().IsInstalled
                                    && (ext is ".pdf" or ".doc" or ".xls" or ".ppt" or ".dwg" or ".psd" or ".7z" or ".rar");
        ShowMetadataFallback(
            entry,
            shellFailed
                ? "系统预览器加载此文件失败，可按 Enter 用默认程序打开。"
                : null,
            offerQuickLook: shouldOfferQuickLook);
    }

    private void LoadTextAsync(Func<string> loader, FileEntry entry, string modeLabel)
    {
        int seq = _loadSeq;
        LoadingText.Visibility = Visibility.Visible;
        _ = Task.Run(() =>
        {
            try
            {
                string text = loader();
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq) return;
                    if (_shellHost != null && !_usingBuiltInMode) return;
                    LoadingText.Visibility = Visibility.Collapsed;
                    TextPreview.Text = text;
                    TextPreview.Visibility = Visibility.Visible;
                    FooterPath.Text = $"{modeLabel}  ·  {entry.FullPath}  ·  空格 / Esc 关闭";
                });
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq) return;
                    if (_shellHost != null && !_usingBuiltInMode) return;
                    LoadingText.Visibility = Visibility.Collapsed;
                    ShowMetadataFallback(entry, $"快速解析失败（{ex.Message}），按 Enter 用默认程序打开。");
                });
            }
        });
    }

    private void ShowExcelSheets(List<ExcelSheetPreview> sheets)
    {
        ExcelSheetTabsPanel.Children.Clear();
        ExcelPreviewPanel.Visibility = Visibility.Visible;

        for (int i = 0; i < sheets.Count; i++)
        {
            var sheet = sheets[i];
            var rb = new System.Windows.Controls.RadioButton
            {
                Content = sheet.SheetName,
                GroupName = "PreviewExcelSheet",
                IsChecked = i == 0,
                Style = (Style)FindResource("SheetChipStyle")
            };
            rb.Checked += (_, _) =>
            {
                ExcelDataGrid.ItemsSource = sheet.Table.DefaultView;
                FooterPath.Text = $"Excel 表格速览 · {sheet.SheetName}（{sheet.Table.Rows.Count} 行）" +
                                  (sheet.Truncated ? " [已截断前部内容]" : "") +
                                  $"  ·  {_filePath}";
            };
            ExcelSheetTabsPanel.Children.Add(rb);
        }

        var first = sheets[0];
        ExcelDataGrid.ItemsSource = first.Table.DefaultView;
        FooterPath.Text = $"Excel 表格速览 · {first.SheetName}（{first.Table.Rows.Count} 行）" +
                          (first.Truncated ? " [已截断前部内容]" : "") +
                          $"  ·  {_filePath}";
    }

    private void StartMediaPreview(string path, bool isAudioOnly)
    {
        MediaPreviewPanel.Visibility = Visibility.Visible;
        AudioOnlyLabel.Visibility = isAudioOnly ? Visibility.Visible : Visibility.Collapsed;
        AudioOnlyLabel.Text = $"♪ {Path.GetFileName(path)}";
        MediaPlayer.Source = new Uri(path, UriKind.Absolute);
        MediaPlayer.Play();
        _isPlaying = true;
        MediaPlayPauseBtn.Content = "暂停";

        _mediaTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _mediaTimer.Tick += (_, _) =>
        {
            if (_isDraggingSeek || !MediaPlayer.NaturalDuration.HasTimeSpan) return;
            var total = MediaPlayer.NaturalDuration.TimeSpan;
            var pos = MediaPlayer.Position;
            if (total.TotalSeconds > 0)
            {
                MediaSeekSlider.Maximum = total.TotalSeconds;
                MediaSeekSlider.Value = Math.Clamp(pos.TotalSeconds, 0, total.TotalSeconds);
            }
            MediaTimeText.Text = $"{pos:mm\\:ss} / {total:mm\\:ss}";
        };
        _mediaTimer.Start();
    }

    private void MediaPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (MediaPlayer.NaturalDuration.HasTimeSpan)
        {
            var total = MediaPlayer.NaturalDuration.TimeSpan;
            MediaSeekSlider.Maximum = Math.Max(1, total.TotalSeconds);
            MediaTimeText.Text = $"00:00 / {total:mm\\:ss}";
        }
    }

    private void MediaPlayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        _isPlaying = false;
        MediaPlayPauseBtn.Content = "重播";
    }

    private void MediaPlayer_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        MediaPreviewPanel.Visibility = Visibility.Collapsed;
        FooterPath.Text = "系统解码器暂不支持此音视频格式，按 Enter 用默认播放器打开";
    }

    private void MediaPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_isPlaying)
        {
            MediaPlayer.Pause();
            _isPlaying = false;
            MediaPlayPauseBtn.Content = "播放";
        }
        else
        {
            if (MediaPlayer.NaturalDuration.HasTimeSpan &&
                MediaPlayer.Position >= MediaPlayer.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(200))
            {
                MediaPlayer.Position = TimeSpan.Zero;
            }
            MediaPlayer.Play();
            _isPlaying = true;
            MediaPlayPauseBtn.Content = "暂停";
        }
    }

    private void MediaMute_Click(object sender, RoutedEventArgs e)
    {
        MediaPlayer.IsMuted = !MediaPlayer.IsMuted;
        MediaMuteBtn.Content = MediaPlayer.IsMuted ? "取消静音" : "静音";
    }

    private void MediaSeekSlider_MouseDown(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

    private void MediaSeekSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = false;
        if (MediaPlayer.NaturalDuration.HasTimeSpan)
        {
            MediaPlayer.Position = TimeSpan.FromSeconds(MediaSeekSlider.Value);
        }
    }

    private void MediaSeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSeek && MediaPlayer.NaturalDuration.HasTimeSpan)
        {
            MediaPlayer.Position = TimeSpan.FromSeconds(e.NewValue);
        }
    }

    private void ShowMetadataFallback(FileEntry entry, string? extraTip, bool offerQuickLook = false)
    {
        MetaBigIcon.Source = IconHelper.GetIcon(entry.FullPath, entry.IsDirectory, targetSize: 48) ?? entry.Icon;
        MetaFileName.Text = entry.Name;

        var sb = new StringBuilder();
        sb.AppendLine($"来源分区：{entry.SourceTag}");
        if (!entry.IsDirectory && entry.SizeBytes > 0) sb.AppendLine($"文件大小：{FileEntry.FormatFileSize(entry.SizeBytes)}");
        if (entry.CreatedTime > DateTime.MinValue) sb.AppendLine($"创建时间：{entry.CreatedTime:yyyy-MM-dd HH:mm:ss}");
        if (entry.ModifiedTime > DateTime.MinValue) sb.AppendLine($"修改时间：{entry.ModifiedTime:yyyy-MM-dd HH:mm:ss}");
        if (entry.OpenedTime > DateTime.MinValue)
        {
            sb.AppendLine($"最近打开：{entry.OpenedTime:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"编辑状态：{entry.EditStatusDescription}");
        }
        if (!string.IsNullOrWhiteSpace(extraTip))
        {
            sb.AppendLine();
            sb.AppendLine(extraTip);
        }
        else
        {
            sb.AppendLine("\n提示：按 Enter 立即用系统默认程序打开。");
        }
        MetaDetails.Text = sb.ToString();
        InstallQuickLookBtn.Visibility = offerQuickLook && _onInstallQuickLook != null ? Visibility.Visible : Visibility.Collapsed;
        MetaPreview.Visibility = Visibility.Visible;
    }

    private async void InstallQuickLookBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_onInstallQuickLook == null) return;
        InstallQuickLookBtn.IsEnabled = false;
        InstallQuickLookBtn.Content = "正在通过官方源安装 QuickLook...";
        var (ok, msg) = await _onInstallQuickLook(progress =>
            Dispatcher.BeginInvoke(() => InstallQuickLookBtn.Content = progress));
        if (ok)
        {
            Close();
        }
        else
        {
            InstallQuickLookBtn.IsEnabled = true;
            InstallQuickLookBtn.Content = msg;
        }
    }

    private static string ReadPlainText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int toRead = (int)Math.Min(fs.Length, 128 * 1024);
        var buf = new byte[toRead];
        int n = fs.Read(buf, 0, toRead);
        string content = DecodeTextSmart(buf, n);
        if (fs.Length > toRead) content += "\n\n... (文件较大，仅快速预览前 128 KB，按 Enter 用默认程序完整打开)";
        return content;
    }

    private static string DecodeTextSmart(byte[] buf, int count)
    {
        if (count <= 0) return string.Empty;
        if (count >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
            return Encoding.UTF8.GetString(buf, 3, count - 3);
        if (count >= 2 && buf[0] == 0xFF && buf[1] == 0xFE)
            return Encoding.Unicode.GetString(buf, 2, count - 2);
        if (count >= 2 && buf[0] == 0xFE && buf[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(buf, 2, count - 2);

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(buf, 0, count);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                int charLen = MultiByteToWideChar(CP_ACP, 0, buf, count, null, 0);
                if (charLen > 0)
                {
                    var chars = new char[charLen];
                    MultiByteToWideChar(CP_ACP, 0, buf, count, chars, charLen);
                    return new string(chars);
                }
            }
            catch { }
            return Encoding.UTF8.GetString(buf, 0, count);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var dep = e.OriginalSource as DependencyObject;
        while (dep != null)
        {
            if (dep is System.Windows.Controls.Primitives.ButtonBase) return;
            dep = VisualTreeHelper.GetParent(dep);
        }

        if (e.ClickCount == 2)
        {
            var wa = GetCursorMonitorWorkAreaDips();
            if (!_isZoomed)
            {
                _restoreBounds = new Rect(Left, Top, Width, Height);
                Left = wa.Left + 24;
                Top = wa.Top + 24;
                Width = Math.Max(MinWidth, wa.Width - 48);
                Height = Math.Max(MinHeight, wa.Height - 48);
                _isZoomed = true;
            }
            else
            {
                Left = _restoreBounds.Left;
                Top = _restoreBounds.Top;
                Width = _restoreBounds.Width;
                Height = _restoreBounds.Height;
                _isZoomed = false;
            }
            e.Handled = true;
            return;
        }

        try { DragMove(); } catch { }
    }

    private void PreviewResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb thumb || thumb.Tag is not string dir) return;
        var wa = GetCursorMonitorWorkAreaDips();
        double minW = MinWidth > 0 ? MinWidth : 480;
        double minH = MinHeight > 0 ? MinHeight : 360;

        if (dir.Contains('R'))
            Width = Math.Clamp(Width + e.HorizontalChange, minW, Math.Max(minW, wa.Right - Left));
        if (dir.Contains('L'))
        {
            double right = Left + Width;
            double nextW = Math.Clamp(Width - e.HorizontalChange, minW, Math.Max(minW, right - wa.Left));
            Left = right - nextW;
            Width = nextW;
        }
        if (dir.Contains('B'))
            Height = Math.Clamp(Height + e.VerticalChange, minH, Math.Max(minH, wa.Bottom - Top));
        if (dir.Contains('T'))
        {
            double bottom = Top + Height;
            double nextH = Math.Clamp(Height - e.VerticalChange, minH, Math.Max(minH, bottom - wa.Top));
            Top = bottom - nextH;
            Height = nextH;
        }
    }

    private void WpFavBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_wallpaperEntry == null) return;
        _onToggleFavorite?.Invoke(_wallpaperEntry);
        WpFavBtn.Content = _wallpaperEntry.IsFavorite ? "★ 已收藏" : "☆ 收藏";
    }

    private void WpApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_wallpaperEntry == null) return;
        _onApplyWallpaper?.Invoke(_wallpaperEntry);
        Close();
    }

    private void RevealBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(_filePath) || Directory.Exists(_filePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_filePath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void OpenBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_wallpaperEntry != null)
        {
            WpApplyBtn_Click(sender, e);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _filePath, UseShellExecute = true });
        }
        catch { }
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        StopMediaPlayback();
        DisposeShellHost();
        WordFlowPreview.Document = null;
        ImagePreview.Source = null;
        base.OnClosed(e);
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            // Zero-delay double-Space opens containing folder; single-Space after reading closes cleanly!
            long elapsed = Environment.TickCount64 - _openedTick;
            if (_wallpaperEntry == null && elapsed <= 360)
            {
                e.Handled = true;
                Close();
                RevealBtn_Click(sender, e);
                return;
            }
            string closedPath = _filePath;
            e.Handled = true;
            Close();
            if (_wallpaperEntry == null)
            {
                _onClosedBySpace?.Invoke(closedPath);
            }
            return;
        }
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }
        if (_wallpaperEntry == null && _siblingList != null && _siblingList.Count > 1)
        {
            if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.None)
            {
                NavigateSibling(-1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.None)
            {
                NavigateSibling(1);
                e.Handled = true;
                return;
            }
            bool allowUpDownNav = TextPreview.Visibility != Visibility.Visible
                                  && WordFlowPreview.Visibility != Visibility.Visible
                                  && ExcelPreviewPanel.Visibility != Visibility.Visible;
            if (allowUpDownNav && e.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.None)
            {
                NavigateSibling(-1);
                e.Handled = true;
                return;
            }
            if (allowUpDownNav && e.Key == Key.Down && Keyboard.Modifiers == ModifierKeys.None)
            {
                NavigateSibling(1);
                e.Handled = true;
                return;
            }
        }
        if ((e.Key == Key.Enter || e.SystemKey == Key.Enter) && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            RevealBtn_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            OpenBtn_Click(sender, e);
            e.Handled = true;
        }
    }
}
