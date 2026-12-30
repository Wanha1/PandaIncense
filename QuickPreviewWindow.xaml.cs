using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DeskWorkbench.Models;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class QuickPreviewWindow : Window
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int MultiByteToWideChar(uint codePage, uint dwFlags, byte[] lpMultiByteStr, int cbMultiByte, char[]? lpWideCharStr, int cchWideChar);

    private const uint CP_ACP = 0;

    public string PreviewedFilePath => _filePath;
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico" };

    private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".json", ".xml", ".yaml", ".yml", ".csv", ".log", ".ini", ".cfg",
          ".html", ".htm", ".css", ".js", ".ts", ".cs", ".py", ".ps1", ".bat", ".cmd", ".sql", ".sh" };

    private readonly string _filePath;
    private readonly bool _darkTheme;
    private readonly WallpaperEntry? _wallpaperEntry;
    private readonly Action<WallpaperEntry>? _onApplyWallpaper;
    private readonly Action<WallpaperEntry>? _onToggleFavorite;

    public QuickPreviewWindow(FileEntry entry, bool darkTheme)
    {
        InitializeComponent();
        _filePath = entry.FullPath;
        _darkTheme = darkTheme;

        TitleText.Text = entry.Name;
        FileIconImg.Source = entry.Icon;
        FooterPath.Text = $"{entry.FullPath}   ·   空格 / Esc 关闭";

        LoadPreview(entry);
        WindowStartupLocation = WindowStartupLocation.Manual;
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
        WpApplyBtn.Content = wallpaper.IsCurrent ? "当前供奉中" : "设为桌面壁纸 (Enter)";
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
        catch
        {
            return string.Empty;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        BackdropHelper.ApplyWin11Acrylic(this, _darkTheme);
        CenterOnCursorMonitor();
    }

    private void LoadPreview(FileEntry entry)
    {
        string ext = Path.GetExtension(entry.FullPath);

        if (!entry.IsDirectory && ImageExts.Contains(ext) && File.Exists(entry.FullPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 1400;
                bmp.UriSource = new Uri(entry.FullPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                ImagePreview.Source = bmp;
                ImagePreview.Visibility = Visibility.Visible;
                return;
            }
            catch { }
        }

        if (!entry.IsDirectory && TextExts.Contains(ext) && File.Exists(entry.FullPath))
        {
            try
            {
                using var fs = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int toRead = (int)Math.Min(fs.Length, 128 * 1024);
                var buf = new byte[toRead];
                int n = fs.Read(buf, 0, toRead);
                string content = DecodeTextSmart(buf, n);
                if (fs.Length > toRead) content += "\n\n... (文件较大，仅快速预览前 128 KB，按 Enter 用默认程序完整打开)";
                TextPreview.Text = content;
                TextPreview.Visibility = Visibility.Visible;
                return;
            }
            catch { }
        }

        // Rich metadata preview for Office / PDF / folders / binaries
        MetaBigIcon.Source = IconHelper.GetIcon(entry.FullPath, entry.IsDirectory, targetSize: 48) ?? entry.Icon;
        MetaFileName.Text = entry.Name;

        var sb = new StringBuilder();
        sb.AppendLine($"来源分区：{entry.SourceTag}");
        if (!entry.IsDirectory) sb.AppendLine($"文件大小：{FileEntry.FormatFileSize(entry.SizeBytes)}");
        if (entry.CreatedTime > DateTime.MinValue) sb.AppendLine($"创建时间：{entry.CreatedTime:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"修改时间：{entry.ModifiedTime:yyyy-MM-dd HH:mm:ss}");
        if (entry.OpenedTime > DateTime.MinValue)
        {
            sb.AppendLine($"最近打开：{entry.OpenedTime:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"编辑状态：{entry.EditStatusDescription}");
        }
        if (entry.IsDirectory && Directory.Exists(entry.FullPath))
        {
            try
            {
                int fc = Directory.EnumerateFiles(entry.FullPath).Take(500).Count();
                int dc = Directory.EnumerateDirectories(entry.FullPath).Take(500).Count();
                sb.AppendLine($"目录内容：{dc} 个子文件夹，{fc} 个文件");
            }
            catch { }
        }
        sb.AppendLine("\n提示：按 Enter 立即用系统默认程序打开。");
        MetaDetails.Text = sb.ToString();
        MetaPreview.Visibility = Visibility.Visible;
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
            // Fallback to Windows system ANSI / GBK (CP_ACP / 936 on zh-CN Windows) to prevent Chinese mojibake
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
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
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
        ImagePreview.Source = null;
        base.OnClosed(e);
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            OpenBtn_Click(sender, e);
            e.Handled = true;
        }
    }
}
