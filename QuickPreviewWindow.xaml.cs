using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskWorkbench.Models;
using DeskWorkbench.Services;
using Microsoft.Web.WebView2.Core;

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
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico", ".heic", ".heif", ".avif", ".tif", ".tiff" };

    private static readonly HashSet<string> AppleIWorkExts = new(StringComparer.OrdinalIgnoreCase)
        { ".pages", ".numbers", ".key" };

    private static readonly HashSet<string> WpsNativeExts = new(StringComparer.OrdinalIgnoreCase)
        { ".wps", ".et", ".dps" };

    private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".json", ".xml", ".yaml", ".yml", ".log", ".ini", ".cfg", ".conf", ".toml",
          ".pem", ".key", ".crt", ".cer", ".pub", ".env", ".gitignore", ".editorconfig", ".reg", ".properties",
          ".srt", ".vtt", ".lrc", ".diff", ".patch", ".lua", ".cpp", ".c", ".h", ".hpp", ".java", ".kt", ".go",
          ".rs", ".rb", ".php", ".vue", ".jsx", ".tsx", ".scss", ".less", ".vb", ".vbs",
          ".css", ".js", ".ts", ".cs", ".py", ".ps1", ".bat", ".cmd", ".sql", ".sh", ".bas" };

    private static readonly HashSet<string> CsvExts = new(StringComparer.OrdinalIgnoreCase)
        { ".csv", ".tsv" };

    private static readonly HashSet<string> XMindExts = new(StringComparer.OrdinalIgnoreCase)
        { ".xmind" };

    private static readonly HashSet<string> EmlExts = new(StringComparer.OrdinalIgnoreCase)
        { ".eml" };

    private static readonly HashSet<string> WebViewDirectExts = new(StringComparer.OrdinalIgnoreCase)
        { ".html", ".htm", ".mhtml", ".mht", ".svg", ".pdf" };

    private static readonly HashSet<string> MarkdownExts = new(StringComparer.OrdinalIgnoreCase)
        { ".md", ".markdown" };

    private static readonly HashSet<string> BinaryNoPromoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".sys", ".msi", ".iso", ".bin", ".dat", ".dmp", ".pdb", ".lnk", ".url" };

    private static readonly HashSet<string> RichShellCandidateExts = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".docx", ".doc", ".docm", ".dotx", ".dotm", ".rtf",
          ".xlsx", ".xls", ".xlsm", ".xlsb", ".xltx", ".xltm",
          ".pptx", ".ppt", ".pptm", ".potx", ".potm",
          ".wps", ".et", ".dps", ".md", ".markdown", ".html", ".htm", ".mhtml", ".mht",
          ".svg", ".dwg", ".dxf", ".csv", ".tsv", ".xmind" };

    private static readonly HashSet<string> ExcelExts = new(StringComparer.OrdinalIgnoreCase)
        { ".xlsx", ".xlsm", ".xltx", ".xltm" };

    private static readonly HashSet<string> WordExts = new(StringComparer.OrdinalIgnoreCase)
        { ".docx", ".dotx", ".dotm" };

    private static readonly HashSet<string> PptExts = new(StringComparer.OrdinalIgnoreCase)
        { ".pptx", ".potx", ".potm" };

    private static readonly HashSet<string> LegacyOfficeExts = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".xls", ".ppt", ".wps", ".et", ".dps" };

    private static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase)
        { ".zip", ".tar", ".gz", ".tgz", ".7z", ".rar", ".bz2", ".xz", ".zst", ".iso", ".cab" };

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
    private readonly Func<Action<string>, Task<(bool Ok, string Message)>>? _onInstallPowerToys;
    private FileEntry? _fileEntry;
    private readonly IReadOnlyList<FileEntry>? _siblingList;
    private int _currentIndex;
    private readonly Action<FileEntry>? _onNavigateSelection;
    private readonly Action<string>? _onClosedBySpace;

    private ShellPreviewHost? _shellHost;
    private Guid? _shellClsid;
    private bool _usingBuiltInMode;
    private bool _userLockedFastMode;
    private bool _usingWebViewMode;
    private bool _webViewInitialized;
    private int _webViewLoadSeq;
    private string _currentContainerKind = "OTHER";
    private DispatcherTimer? _mediaTimer;
    private DispatcherTimer? _shimmerSafetyTimer;

    private static Task<CoreWebView2Environment>? _sharedWebEnvTask;
    private static bool? _isWebView2Available;

    private static bool IsWebView2RuntimeAvailable()
    {
        if (_isWebView2Available.HasValue) return _isWebView2Available.Value;
        try
        {
            string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
            _isWebView2Available = !string.IsNullOrWhiteSpace(ver);
        }
        catch
        {
            _isWebView2Available = false;
        }
        return _isWebView2Available.Value;
    }

    private static Task<CoreWebView2Environment> GetSharedWebView2EnvironmentAsync()
    {
        if (_sharedWebEnvTask != null && !_sharedWebEnvTask.IsFaulted && !_sharedWebEnvTask.IsCanceled)
            return _sharedWebEnvTask;

        string userDataFolder = Path.Combine(AppConfigService.ConfigDir, "WebView2Cache");
        try { Directory.CreateDirectory(userDataFolder); } catch { }
        _sharedWebEnvTask = CoreWebView2Environment.CreateAsync(null, userDataFolder);
        return _sharedWebEnvTask;
    }
    private bool _isPlaying;
    private bool _isDraggingSeek;
    private bool _isZoomed;
    private Rect _restoreBounds;
    private bool _isClosed;
    private long _openedTick;
    private int _loadSeq;
    private FileEntry? _pendingInitialEntry;

    public QuickPreviewWindow(
        FileEntry entry,
        bool darkTheme,
        Func<Action<string>, Task<(bool Ok, string Message)>>? onInstallQuickLook = null,
        IReadOnlyList<FileEntry>? siblingList = null,
        int currentIndex = -1,
        Action<FileEntry>? onNavigateSelection = null,
        Action<string>? onClosedBySpace = null,
        Func<Action<string>, Task<(bool Ok, string Message)>>? onInstallPowerToys = null)
    {
        InitializeComponent();
        _filePath = entry.FullPath;
        _fileEntry = entry;
        _darkTheme = darkTheme;
        _onInstallQuickLook = onInstallQuickLook;
        _onInstallPowerToys = onInstallPowerToys;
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
        TitleText.Text = entry.Name;
        var initIcon = entry.Icon ?? IconHelper.GetIcon(entry.FullPath, entry.IsDirectory, 24);
        FileIconImg.Source = initIcon;
        LoadingIcon.Source = IconHelper.GetIcon(entry.FullPath, entry.IsDirectory, 48) ?? initIcon;
        _pendingInitialEntry = entry;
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
        OpenInOfficeCopyBtn.Visibility = Visibility.Collapsed;
        _shellClsid = null;
        _usingBuiltInMode = false;
        _usingWebViewMode = false;
        _currentContainerKind = "OTHER";

        TitleText.Text = entry.Name;
        var iconSrc = entry.Icon ?? IconHelper.GetIcon(entry.FullPath, entry.IsDirectory, 24);
        FileIconImg.Source = iconSrc;
        LoadingIcon.Source = IconHelper.GetIcon(entry.FullPath, entry.IsDirectory, 48) ?? iconSrc;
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

        if (_pendingInitialEntry != null)
        {
            var init = _pendingInitialEntry;
            _pendingInitialEntry = null;
            ApplyEntryHeaderAndLoad(init);
        }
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

        // 2. Images (including iPhone .heic/.heif, .avif, .tif/.tiff via Windows WIC codec) — decoded off UI thread!
        if (ImageExts.Contains(ext))
        {
            int seq = _loadSeq;
            string path = entry.FullPath;
            long fileLen = 0;
            try { fileLen = new FileInfo(path).Length; } catch { }
            if (fileLen > 400 * 1024)
            {
                ShowLoadingOverlay("正在解码高清图片...", $"{FileEntry.FormatFileSize(fileLen)}");
            }
            _ = Task.Run(() =>
            {
                BitmapImage? decoded = null;
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 1600;
                    bmp.UriSource = new Uri(path, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();
                    decoded = bmp;
                }
                catch { }

                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq) return;
                    HideLoadingOverlay();
                    if (decoded != null)
                    {
                        ImagePreview.Source = decoded;
                        ImagePreview.Visibility = Visibility.Visible;
                        FooterPath.Text = $"图片预览  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";
                    }
                    else
                    {
                        ShowMetadataFallback(entry, "系统暂未安装此图片格式的解码器，可按 Enter 用系统看图软件打开。");
                    }
                });
            });
            return;
        }

        // 2b. Apple iWork (.pages / .numbers / .key) embedded preview image — off UI thread!
        if (AppleIWorkExts.Contains(ext))
        {
            int seq = _loadSeq;
            string path = entry.FullPath;
            ShowLoadingOverlay("正在读取苹果文档预览...", "提取内嵌高清缩略图");
            _ = Task.Run(() =>
            {
                var iworkBmp = DocumentPreviewParser.TryExtractAppleIWorkPreviewImage(path);
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq) return;
                    HideLoadingOverlay();
                    if (iworkBmp != null)
                    {
                        ImagePreview.Source = iworkBmp;
                        ImagePreview.Visibility = Visibility.Visible;
                        FooterPath.Text = $"苹果 iWork 预览  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";
                    }
                    else
                    {
                        ShowMetadataFallback(entry, "未在此苹果文档中找到内嵌预览图，可按 Enter 用默认程序打开。");
                    }
                });
            });
            return;
        }

        // 2c. XMind mind maps (.xmind) thumbnail or outline fallback — off UI thread!
        if (XMindExts.Contains(ext))
        {
            int seq = _loadSeq;
            string path = entry.FullPath;
            ShowLoadingOverlay("正在读取思维导图...", "优先加载高清画布缩略图");
            _ = Task.Run(() =>
            {
                var xmindBmp = DocumentPreviewParser.TryExtractXMindPreviewImage(path);
                if (xmindBmp != null)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || seq != _loadSeq) return;
                        HideLoadingOverlay();
                        ImagePreview.Source = xmindBmp;
                        ImagePreview.Visibility = Visibility.Visible;
                        FooterPath.Text = $"思维导图预览  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";
                    });
                    return;
                }
                string outline;
                try { outline = DocumentPreviewParser.ParseXMindOutline(path); }
                catch (Exception ex) { outline = $"导图大纲读取失败：{ex.Message}"; }
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq) return;
                    HideLoadingOverlay();
                    TextPreview.Text = outline;
                    TextPreview.Visibility = Visibility.Visible;
                    FooterPath.Text = $"思维导图大纲  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置";
                });
            });
            return;
        }

        // 2d. CSV / TSV as crisp structured table
        if (CsvExts.Contains(ext))
        {
            int seq = _loadSeq;
            ShowLoadingOverlay("正在解析表格数据...", "自动识别编码与分隔符");
            string path = entry.FullPath;
            _ = Task.Run(() =>
            {
                try
                {
                    var wb = DocumentPreviewParser.ParseCsvAsExcelWorkbook(path);
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || seq != _loadSeq) return;
                        HideLoadingOverlay();
                        ShowExcelSheets(wb);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || seq != _loadSeq) return;
                        HideLoadingOverlay();
                        ShowMetadataFallback(entry, $"表格解析失败（{ex.Message}），可按 Enter 用默认程序打开。");
                    });
                }
            });
            return;
        }

        // 2e. EML email preview
        if (EmlExts.Contains(ext))
        {
            LoadTextAsync(() => DocumentPreviewParser.ParseEmlPreview(entry.FullPath), entry, "邮件内容速览");
            return;
        }

        // 2f. WebView2 native universal preview (HTML/HTM/MHTML/SVG/PDF/Markdown)
        // Completely bypasses PowerToys Monaco 50KB cap & works on 100% of bare Win11 PCs!
        bool isWebViewDirect = WebViewDirectExts.Contains(ext);
        bool isMarkdown = MarkdownExts.Contains(ext);
        if ((isWebViewDirect || isMarkdown) && IsWebView2RuntimeAvailable())
        {
            bool canToggleSource = ext is ".html" or ".htm" or ".svg" or ".md" or ".markdown";
            if (canToggleSource && _userLockedFastMode)
            {
                _usingBuiltInMode = true;
                _usingWebViewMode = false;
                TogglePreviewModeBtn.Visibility = Visibility.Visible;
                TogglePreviewModeBtn.Content = "🌐 网页排版";
                LoadTextAsync(() => ReadPlainText(entry.FullPath), entry, "源码速览");
                return;
            }

            if (canToggleSource)
            {
                TogglePreviewModeBtn.Visibility = Visibility.Visible;
                TogglePreviewModeBtn.Content = "⚡ 查看源码";
            }
            _usingBuiltInMode = false;
            _usingWebViewMode = true;
            _ = MountWebViewPreviewAsync(entry, isMarkdown);
            return;
        }

        // 3. Plain text / code (fast themed preview)
        if (TextExts.Contains(ext))
        {
            LoadTextAsync(() => ReadPlainText(entry.FullPath), entry, "文本预览");
            return;
        }

        // 4. All mainstream archives (.zip / .tar / .gz / .tgz / .7z / .rar / .bz2 / .xz / .zst / .iso / .cab)
        if (ArchiveExts.Contains(ext))
        {
            string label = ext == ".zip" ? "ZIP 压缩包目录" : "压缩包目录";
            LoadTextAsync(() => DocumentPreviewParser.ParseArchiveGeneric(entry.FullPath), entry, label);
            return;
        }

        // 5. Audio / Video
        if (VideoExts.Contains(ext) || AudioExts.Contains(ext))
        {
            StartMediaPreview(entry.FullPath, AudioExts.Contains(ext));
            return;
        }

        // Detect container magic bytes for WPS/legacy documents (.wps / .et / .dps / .doc / .xls / .ppt)
        bool isWps = WpsNativeExts.Contains(ext);
        if (isWps || LegacyOfficeExts.Contains(ext))
        {
            _currentContainerKind = DocumentPreviewParser.DetectFileContainerKind(entry.FullPath);
            if (isWps && _currentContainerKind == "ZIP")
            {
                OpenInOfficeCopyBtn.Visibility = Visibility.Visible;
            }
        }

        // 6. Plan A: Native Windows Shell IPreviewHandler directly with sleek Google/Fluent shimmer loading animation
        // (never swaps a dark built-in view into a white native sheet mid-read!).
        var clsid = ShellPreviewHost.FindPreviewHandlerClsid(ext);
        bool hasFastBuiltIn = WordExts.Contains(ext) || ExcelExts.Contains(ext) || PptExts.Contains(ext)
                              || ext is ".md" or ".markdown" or ".html" or ".htm" or ".svg"
                              || (isWps && _currentContainerKind is "ZIP" or "OLE2")
                              || (LegacyOfficeExts.Contains(ext) && _currentContainerKind == "OLE2");

        if (clsid.HasValue)
        {
            _shellClsid = clsid;
            if (hasFastBuiltIn && _userLockedFastMode)
            {
                _usingBuiltInMode = true;
                TogglePreviewModeBtn.Visibility = Visibility.Visible;
                TogglePreviewModeBtn.Content = "📄 原版排版";
                LoadBuiltInFallback(entry, ext, shellFailed: false);
                return;
            }

            if (hasFastBuiltIn)
            {
                TogglePreviewModeBtn.Visibility = Visibility.Visible;
                TogglePreviewModeBtn.Content = "⚡ 极速速览";
            }
            _usingBuiltInMode = false;
            MountShellPreviewAsync(entry, ext, clsid.Value, hasFastBuiltIn);
            return;
        }

        // 7. Generic plain-text sniffer (covers .pem, .hosts, extensionless configs, unknown text formats <= 512 KB)
        if (!BinaryNoPromoExts.Contains(ext) && !isWps && !LegacyOfficeExts.Contains(ext) && LooksLikePlainTextFile(entry.FullPath))
        {
            LoadTextAsync(() => ReadPlainText(entry.FullPath), entry, "文本预览");
            return;
        }

        // 8. Zero-dependency built-in fallbacks (for WPS-only / bare Windows PCs)
        _usingBuiltInMode = true;
        LoadBuiltInFallback(entry, ext, shellFailed: false);
    }

    private void ShowLoadingOverlay(string title, string subtitle)
    {
        LoadingTitle.Text = title;
        LoadingSubtitle.Text = subtitle;
        LoadingOverlay.Visibility = Visibility.Visible;
        try
        {
            LoadingShimmerTransform.BeginAnimation(TranslateTransform.XProperty, null);
            LoadingShimmerTransform.X = -88;
            var anim = new DoubleAnimation(-88, 220, TimeSpan.FromMilliseconds(1050))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            LoadingShimmerTransform.BeginAnimation(TranslateTransform.XProperty, anim);
        }
        catch { }
    }

    private void HideLoadingOverlay()
    {
        try
        {
            _shimmerSafetyTimer?.Stop();
            _shimmerSafetyTimer = null;
            LoadingShimmerTransform.BeginAnimation(TranslateTransform.XProperty, null);
        }
        catch { }
        LoadingOverlay.Visibility = Visibility.Collapsed;
    }

    private void ResetWebView2()
    {
        try
        {
            WebPreview.Visibility = Visibility.Collapsed;
            if (_webViewInitialized && WebPreview.CoreWebView2 != null)
            {
                WebPreview.CoreWebView2.Navigate("about:blank");
            }
        }
        catch { }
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
        ResetWebView2();
        MetaPreview.Visibility = Visibility.Collapsed;
        HideLoadingOverlay();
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

    private async Task EnsureWebView2InitializedAsync()
    {
        if (_webViewInitialized && WebPreview.CoreWebView2 != null) return;
        var env = await GetSharedWebView2EnvironmentAsync();
        await WebPreview.EnsureCoreWebView2Async(env);

        var core = WebPreview.CoreWebView2;
        if (core == null) return;

        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;

        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (!string.IsNullOrWhiteSpace(e.Uri) &&
                (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
            }
        };

        core.NavigationCompleted += (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed || !_usingWebViewMode) return;
                HideLoadingOverlay();
                WebPreview.Visibility = Visibility.Visible;
            });
        };

        core.WebMessageReceived += (_, e) =>
        {
            string msg;
            try { msg = e.TryGetWebMessageAsString(); } catch { return; }
            if (string.IsNullOrEmpty(msg) || !msg.StartsWith("KEY:", StringComparison.Ordinal)) return;
            Dispatcher.BeginInvoke(() =>
            {
                switch (msg)
                {
                    case "KEY:Space": HandlePreviewKey(Key.Space, ModifierKeys.None); break;
                    case "KEY:Escape": HandlePreviewKey(Key.Escape, ModifierKeys.None); break;
                    case "KEY:ArrowLeft": HandlePreviewKey(Key.Left, ModifierKeys.None); break;
                    case "KEY:ArrowRight": HandlePreviewKey(Key.Right, ModifierKeys.None); break;
                    case "KEY:Enter": HandlePreviewKey(Key.Enter, ModifierKeys.None); break;
                    case "KEY:AltEnter": HandlePreviewKey(Key.Enter, ModifierKeys.Alt); break;
                }
            });
        };

        await core.AddScriptToExecuteOnDocumentCreatedAsync(
            """
            window.addEventListener('keydown', function(e) {
              var tag = (e.target && e.target.tagName) ? e.target.tagName.toLowerCase() : '';
              if (tag === 'input' || tag === 'textarea' || tag === 'select' || (e.target && e.target.isContentEditable)) return;
              if (e.code === 'Space' && !e.ctrlKey && !e.altKey && !e.metaKey) {
                e.preventDefault(); window.chrome.webview.postMessage('KEY:Space');
              } else if (e.key === 'Escape') {
                e.preventDefault(); window.chrome.webview.postMessage('KEY:Escape');
              } else if (e.key === 'ArrowLeft' && !e.ctrlKey && !e.altKey) {
                e.preventDefault(); window.chrome.webview.postMessage('KEY:ArrowLeft');
              } else if (e.key === 'ArrowRight' && !e.ctrlKey && !e.altKey) {
                e.preventDefault(); window.chrome.webview.postMessage('KEY:ArrowRight');
              } else if (e.key === 'Enter' && e.altKey) {
                e.preventDefault(); window.chrome.webview.postMessage('KEY:AltEnter');
              }
            }, true);
            """);

        _webViewInitialized = true;
    }

    private async Task MountWebViewPreviewAsync(FileEntry entry, bool isMarkdown)
    {
        int seq = _loadSeq;
        int wvSeq = Interlocked.Increment(ref _webViewLoadSeq);
        string ext = (Path.GetExtension(entry.FullPath) ?? string.Empty).ToLowerInvariant();

        HideAllPreviewViews();
        DisposeShellHost();
        ShowLoadingOverlay(
            isMarkdown ? "正在渲染 Markdown..." : ext == ".pdf" ? "正在打开 PDF 文档..." : "正在加载网页视图...",
            "使用系统内置浏览器内核秒开渲染");

        try
        {
            await Task.Delay(30);
            if (_isClosed || seq != _loadSeq || wvSeq != _webViewLoadSeq || !_usingWebViewMode) return;

            await EnsureWebView2InitializedAsync();
            if (_isClosed || seq != _loadSeq || wvSeq != _webViewLoadSeq || !_usingWebViewMode) return;

            if (isMarkdown)
            {
                string html = await Task.Run(() => DocumentPreviewParser.RenderMarkdownToHtml(entry.FullPath, _darkTheme));
                if (_isClosed || seq != _loadSeq || wvSeq != _webViewLoadSeq || !_usingWebViewMode) return;
                WebPreview.NavigateToString(html);
                FooterPath.Text = $"Markdown 排版预览  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";
            }
            else
            {
                string uri = new Uri(entry.FullPath, UriKind.Absolute).AbsoluteUri;
                if (ext == ".pdf") uri += "#view=FitH";
                WebPreview.CoreWebView2.Navigate(uri);
                FooterPath.Text = ext == ".pdf"
                    ? $"PDF 原版预览  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页"
                    : $"网页原版交互预览  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";
            }
        }
        catch
        {
            if (_isClosed || seq != _loadSeq || wvSeq != _webViewLoadSeq) return;
            _sharedWebEnvTask = null;
            _usingWebViewMode = false;
            HideLoadingOverlay();
            ResetWebView2();

            // Clean fallback: ShellPreviewHost for PDF if available, else text/source view
            var clsid = ShellPreviewHost.FindPreviewHandlerClsid(ext);
            if (clsid.HasValue)
            {
                _shellClsid = clsid;
                MountShellPreviewAsync(entry, ext, clsid.Value, hasFastBuiltIn: !isMarkdown && ext != ".pdf");
            }
            else if (ext is ".html" or ".htm" or ".svg" or ".md" or ".markdown")
            {
                LoadTextAsync(() => ReadPlainText(entry.FullPath), entry, "源码速览");
            }
            else
            {
                LoadBuiltInFallback(entry, ext, shellFailed: true);
            }
        }
    }

    private void WebPreview_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        Key k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (HandlePreviewKey(k, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    private async void MountShellPreviewAsync(FileEntry entry, string ext, Guid clsid, bool hasFastBuiltIn)
    {
        try
        {
            int seq = _loadSeq;
            HideAllPreviewViews();
            DisposeShellHost();
            ShowLoadingOverlay(
                "正在加载原版排版...",
                hasFastBuiltIn ? "系统原版组件渲染中 · 可点右上角「⚡ 极速速览」秒看" : "系统原版组件渲染中，请稍候...");
            FooterPath.Text = $"系统原版预览  ·  {entry.FullPath}   ·   空格 关闭 · 双击空格 打开文件位置 · ←/→ 翻页";

            // Allow WPF to render the shimmer animation frame before synchronous COM initialization
            await Task.Delay(45);
            if (_isClosed || _usingBuiltInMode || seq != _loadSeq) return;

            // Safety timeout in case a quirky third-party previewer never fires OnLoadSucceeded
            _shimmerSafetyTimer?.Stop();
            _shimmerSafetyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5000) };
            _shimmerSafetyTimer.Tick += (_, _) =>
            {
                _shimmerSafetyTimer?.Stop();
                if (!_isClosed && seq == _loadSeq) HideLoadingOverlay();
            };
            _shimmerSafetyTimer.Start();

            var host = new ShellPreviewHost(entry.FullPath, clsid)
            {
                OnLoadSucceeded = () =>
                {
                    if (_isClosed || _usingBuiltInMode || seq != _loadSeq) return;
                    HideLoadingOverlay();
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
                    HideLoadingOverlay();
                    _usingBuiltInMode = true;
                    TogglePreviewModeBtn.Content = hasFastBuiltIn ? "📄 原版排版" : string.Empty;
                    if (!hasFastBuiltIn) TogglePreviewModeBtn.Visibility = Visibility.Collapsed;
                    LoadBuiltInFallback(entry, ext, shellFailed: true);
                }
            };
            _shellHost = host;
            ShellHostContainer.Children.Clear();
            ShellHostContainer.Children.Add(host);
            ShellHostContainer.Visibility = Visibility.Visible;
            // IMPORTANT: Do NOT call HideLoadingOverlay() here — keep shimmer running until OnLoadSucceeded / OnLoadFailed!
        }
        catch
        {
            DisposeShellHost();
            ShellHostContainer.Visibility = Visibility.Collapsed;
            HideLoadingOverlay();
            _usingBuiltInMode = true;
            if (hasFastBuiltIn) TogglePreviewModeBtn.Content = "📄 原版排版";
            else TogglePreviewModeBtn.Visibility = Visibility.Collapsed;
            LoadBuiltInFallback(entry, ext, shellFailed: true);
        }
    }

    private void TogglePreviewMode_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEntry == null) return;
        string ext = (Path.GetExtension(_fileEntry.FullPath) ?? string.Empty).ToLowerInvariant();
        bool isWebViewSourceToggle = (ext is ".html" or ".htm" or ".svg" or ".md" or ".markdown") && IsWebView2RuntimeAvailable();

        if (isWebViewSourceToggle)
        {
            if (!_usingBuiltInMode)
            {
                _userLockedFastMode = true;
                _usingBuiltInMode = true;
                _usingWebViewMode = false;
                Interlocked.Increment(ref _loadSeq);
                ResetWebView2();
                HideAllPreviewViews();
                TogglePreviewModeBtn.Content = "🌐 网页排版";
                LoadTextAsync(() => ReadPlainText(_fileEntry.FullPath), _fileEntry, "源码速览");
            }
            else
            {
                _userLockedFastMode = false;
                _usingBuiltInMode = false;
                _usingWebViewMode = true;
                Interlocked.Increment(ref _loadSeq);
                TogglePreviewModeBtn.Content = "⚡ 查看源码";
                _ = MountWebViewPreviewAsync(_fileEntry, MarkdownExts.Contains(ext));
            }
            return;
        }

        if (!_shellClsid.HasValue) return;
        if (!_usingBuiltInMode)
        {
            _userLockedFastMode = true;
            _usingBuiltInMode = true;
            Interlocked.Increment(ref _loadSeq);
            DisposeShellHost();
            HideAllPreviewViews();
            TogglePreviewModeBtn.Content = "📄 原版排版";
            LoadBuiltInFallback(_fileEntry, ext, shellFailed: false);
        }
        else
        {
            _userLockedFastMode = false;
            _usingBuiltInMode = false;
            Interlocked.Increment(ref _loadSeq);
            TogglePreviewModeBtn.Content = "⚡ 极速速览";
            MountShellPreviewAsync(_fileEntry, ext, _shellClsid.Value, hasFastBuiltIn: true);
        }
    }

    private void OpenInOfficeCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEntry == null || !File.Exists(_fileEntry.FullPath)) return;
        string ext = (Path.GetExtension(_fileEntry.FullPath) ?? string.Empty).ToLowerInvariant();
        string stdExt = ext switch
        {
            ".wps" => ".docx",
            ".et" => ".xlsx",
            ".dps" => ".pptx",
            _ => ext
        };
        try
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "PandaIncense_OfficeConvert");
            Directory.CreateDirectory(tempDir);
            string safeBase = Path.GetFileNameWithoutExtension(_fileEntry.FullPath);
            string dest = Path.Combine(tempDir, $"{safeBase}{stdExt}");
            File.Copy(_fileEntry.FullPath, dest, overwrite: true);
            Process.Start(new ProcessStartInfo(dest) { UseShellExecute = true });
            Close();
        }
        catch (Exception ex)
        {
            FooterPath.Text = "创建标准副本失败：" + ex.Message;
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
        bool isWpsZip = WpsNativeExts.Contains(ext) && _currentContainerKind == "ZIP";
        if (ExcelExts.Contains(ext) || (isWpsZip && ext == ".et"))
        {
            int seq = _loadSeq;
            ShowLoadingOverlay("正在极速解析表格...", "读取工作表与日期/百分比格式");
            string path = entry.FullPath;
            _ = Task.Run(() =>
            {
                try
                {
                    var wb = DocumentPreviewParser.ParseExcelWorkbook(path);
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || seq != _loadSeq || !_usingBuiltInMode) return;
                        HideLoadingOverlay();
                        if (wb.Sheets.Count == 0)
                        {
                            ShowMetadataFallback(entry, "工作簿中未检测到可预览的工作表。");
                            return;
                        }
                        ShowExcelSheets(wb);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_isClosed || seq != _loadSeq || !_usingBuiltInMode) return;
                        HideLoadingOverlay();
                        ShowMetadataFallback(entry, $"表格快速解析失败（{ex.Message}），可按 Enter 用 Excel/WPS 打开。");
                    });
                }
            });
            return;
        }

        if (WordExts.Contains(ext) || (isWpsZip && ext == ".wps"))
        {
            int seq = _loadSeq;
            ShowLoadingOverlay("正在极速渲染文档...", "解析红头字色、内嵌图片与合并表格");
            string path = entry.FullPath;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_isClosed || seq != _loadSeq || !_usingBuiltInMode) return;
                try
                {
                    var flowDoc = DocumentPreviewParser.BuildWordFlowDocument(path, _darkTheme);
                    HideLoadingOverlay();
                    WordFlowPreview.Document = flowDoc;
                    WordFlowPreview.Visibility = Visibility.Visible;
                    FooterPath.Text = ext == ".wps"
                        ? $"WPS 文档极速预览  ·  {entry.FullPath}  ·  可点右上角「用 Office 副本打开」"
                        : $"Word 极速排版  ·  {entry.FullPath}  ·  已保留颜色、图片与合并表格";
                }
                catch (Exception ex)
                {
                    HideLoadingOverlay();
                    ShowMetadataFallback(entry, $"文档快速解析失败（{ex.Message}），可按 Enter 用 Word/WPS 打开。");
                }
            });
            return;
        }

        if (PptExts.Contains(ext) || (isWpsZip && ext == ".dps"))
        {
            LoadTextAsync(() => DocumentPreviewParser.ParsePowerPoint(entry.FullPath), entry, "PPT 大纲速览");
            return;
        }

        if (LegacyOfficeExts.Contains(ext) && _currentContainerKind == "OLE2")
        {
            int seq = _loadSeq;
            ShowLoadingOverlay("正在提取文档文字...", "兼容模式安全读取中");
            string path = entry.FullPath;
            _ = Task.Run(() =>
            {
                string extracted = string.Empty;
                try { extracted = DocumentPreviewParser.ExtractLegacyBinaryPreviewText(path); } catch { }
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq || !_usingBuiltInMode) return;
                    HideLoadingOverlay();
                    if (extracted.Length >= 20)
                    {
                        TextPreview.Text = extracted;
                        TextPreview.Visibility = Visibility.Visible;
                        FooterPath.Text = $"文档文字速览（兼容模式）  ·  {entry.FullPath}  ·  按 Enter 用默认软件打开";
                    }
                    else
                    {
                        ShowMetadataFallback(
                            entry,
                            "当前系统未注册此格式的原生预览器（且未提取到足够可读正文）。\n你可以按 Enter 用 WPS / Office 打开，或按需安装预览增强工具。",
                            offerPreviewPlugins: true);
                    }
                });
            });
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
                    ? "系统原生 PDF 预览器加载失败。\n你可以按 Enter 用默认软件打开，或按需安装轻量 QuickLook / 微软 PowerToys 查看完整 PDF 排版。"
                    : "当前系统未注册原生 PDF 预览器。\n你可以按 Enter 用默认软件打开，或按需安装轻量 QuickLook / 微软 PowerToys 补齐原版 PDF 预览。",
                offerPreviewPlugins: true);
            return;
        }

        bool shouldOfferPlugins = !BinaryNoPromoExts.Contains(ext)
                                  && (ext is ".pdf" or ".doc" or ".xls" or ".ppt" or ".wps" or ".et" or ".dps" or ".dwg" or ".psd" or ".7z" or ".rar");
        ShowMetadataFallback(
            entry,
            shellFailed
                ? "系统预览器加载此文件失败，可按 Enter 用默认程序打开。"
                : null,
            offerPreviewPlugins: shouldOfferPlugins);
    }

    private void LoadTextAsync(Func<string> loader, FileEntry entry, string modeLabel)
    {
        int seq = _loadSeq;
        ShowLoadingOverlay("正在极速解析...", modeLabel);
        _ = Task.Run(() =>
        {
            try
            {
                string text = loader();
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq) return;
                    if (_shellHost != null && !_usingBuiltInMode) return;
                    HideLoadingOverlay();
                    TextPreview.Text = text;
                    TextPreview.Visibility = Visibility.Visible;
                    FooterPath.Text = $"{modeLabel}  ·  {entry.FullPath}  ·  空格 关闭 · 双击空格 打开文件位置";
                });
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || seq != _loadSeq) return;
                    if (_shellHost != null && !_usingBuiltInMode) return;
                    HideLoadingOverlay();
                    ShowMetadataFallback(entry, $"快速解析失败（{ex.Message}），按 Enter 用默认程序打开。");
                });
            }
        });
    }

    private void ShowExcelSheets(ExcelWorkbookPreview workbook)
    {
        var sheets = workbook.Sheets;
        int activeIdx = Math.Clamp(workbook.ActiveSheetIndex, 0, sheets.Count - 1);
        ExcelSheetTabsPanel.Children.Clear();
        ExcelPreviewPanel.Visibility = Visibility.Visible;

        for (int i = 0; i < sheets.Count; i++)
        {
            var sheet = sheets[i];
            var rb = new System.Windows.Controls.RadioButton
            {
                Content = sheet.SheetName,
                GroupName = "PreviewExcelSheet",
                IsChecked = i == activeIdx,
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

        var initial = sheets[activeIdx];
        ExcelDataGrid.ItemsSource = initial.Table.DefaultView;
        FooterPath.Text = $"Excel 表格速览 · {initial.SheetName}（{initial.Table.Rows.Count} 行）" +
                          (initial.Truncated ? " [已截断前部内容]" : "") +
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

    private void ShowMetadataFallback(FileEntry entry, string? extraTip, bool offerPreviewPlugins = false)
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

        bool neitherInstalled = !PluginManagerService.ProbeQuickLook().IsInstalled
                                && !PluginManagerService.ProbePowerToys().IsInstalled;
        bool showPromo = offerPreviewPlugins && neitherInstalled && (_onInstallQuickLook != null || _onInstallPowerToys != null);
        PreviewPluginPromoPanel.Visibility = showPromo ? Visibility.Visible : Visibility.Collapsed;
        InstallQuickLookBtn.Visibility = _onInstallQuickLook != null ? Visibility.Visible : Visibility.Collapsed;
        InstallPowerToysBtn.Visibility = _onInstallPowerToys != null ? Visibility.Visible : Visibility.Collapsed;
        MetaPreview.Visibility = Visibility.Visible;
    }

    private async void InstallQuickLookBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_onInstallQuickLook == null) return;
        try
        {
            InstallQuickLookBtn.IsEnabled = false;
            InstallPowerToysBtn.IsEnabled = false;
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
                InstallPowerToysBtn.IsEnabled = true;
                InstallQuickLookBtn.Content = msg;
            }
        }
        catch
        {
            InstallQuickLookBtn.IsEnabled = true;
            InstallPowerToysBtn.IsEnabled = true;
        }
    }

    private async void InstallPowerToysBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_onInstallPowerToys == null) return;
        try
        {
            InstallQuickLookBtn.IsEnabled = false;
            InstallPowerToysBtn.IsEnabled = false;
            InstallPowerToysBtn.Content = "正在通过微软官方源安装 PowerToys...";
            var (ok, msg) = await _onInstallPowerToys(progress =>
                Dispatcher.BeginInvoke(() => InstallPowerToysBtn.Content = progress));
            if (ok)
            {
                Close();
            }
            else
            {
                InstallQuickLookBtn.IsEnabled = true;
                InstallPowerToysBtn.IsEnabled = true;
                InstallPowerToysBtn.Content = msg;
            }
        }
        catch
        {
            InstallQuickLookBtn.IsEnabled = true;
            InstallPowerToysBtn.IsEnabled = true;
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
        HideLoadingOverlay();
        StopMediaPlayback();
        DisposeShellHost();
        try { ResetWebView2(); WebPreview.Dispose(); } catch { }
        WordFlowPreview.Document = null;
        ImagePreview.Source = null;
        base.OnClosed(e);
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        Key k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (HandlePreviewKey(k, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    private bool HandlePreviewKey(Key key, ModifierKeys mods)
    {
        if (key == Key.Space && mods == ModifierKeys.None)
        {
            // Zero-delay double-Space opens containing folder; single-Space after reading closes cleanly!
            long elapsed = Environment.TickCount64 - _openedTick;
            if (_wallpaperEntry == null && elapsed <= 360)
            {
                Close();
                RevealBtn_Click(this, new RoutedEventArgs());
                return true;
            }
            string closedPath = _filePath;
            Close();
            if (_wallpaperEntry == null)
            {
                _onClosedBySpace?.Invoke(closedPath);
            }
            return true;
        }
        if (key == Key.Escape)
        {
            Close();
            return true;
        }
        if (_wallpaperEntry == null && _siblingList != null && _siblingList.Count > 1)
        {
            if (key == Key.Left && mods == ModifierKeys.None)
            {
                NavigateSibling(-1);
                return true;
            }
            if (key == Key.Right && mods == ModifierKeys.None)
            {
                NavigateSibling(1);
                return true;
            }
            bool allowUpDownNav = TextPreview.Visibility != Visibility.Visible
                                  && WordFlowPreview.Visibility != Visibility.Visible
                                  && ExcelPreviewPanel.Visibility != Visibility.Visible
                                  && !_usingWebViewMode;
            if (allowUpDownNav && key == Key.Up && mods == ModifierKeys.None)
            {
                NavigateSibling(-1);
                return true;
            }
            if (allowUpDownNav && key == Key.Down && mods == ModifierKeys.None)
            {
                NavigateSibling(1);
                return true;
            }
        }
        if (key == Key.Enter && mods == ModifierKeys.Alt)
        {
            RevealBtn_Click(this, new RoutedEventArgs());
            return true;
        }
        if (key == Key.Enter && mods == ModifierKeys.None)
        {
            OpenBtn_Click(this, new RoutedEventArgs());
            return true;
        }
        return false;
    }
}
