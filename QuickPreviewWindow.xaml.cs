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

    public QuickPreviewWindow(FileEntry entry, bool darkTheme)
    {
        InitializeComponent();
        _filePath = entry.FullPath;
        _darkTheme = darkTheme;

        TitleText.Text = entry.Name;
        FileIconImg.Source = entry.Icon;
        FooterPath.Text = $"{entry.FullPath}   ·   空格 / Esc 关闭";

        LoadPreview(entry);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        BackdropHelper.ApplyWin11Acrylic(this, _darkTheme);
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

    private void OpenBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _filePath, UseShellExecute = true });
        }
        catch { }
        Close();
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
