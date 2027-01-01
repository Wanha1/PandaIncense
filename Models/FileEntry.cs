using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace DeskWorkbench.Models;

public enum FileEditStatus
{
    ViewOnly = 0,
    EditedPreviously = 1,
    ModifiedThisOpen = 2
}

public class FileEntry : INotifyPropertyChanged
{
    public static bool UseDarkPalette { get; set; }

    private static readonly HashSet<string> GridThumbExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

    private bool _isPinned;
    private ImageSource? _gridThumbnail;
    private int _gridThumbLoading;

    public string FullPath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DirectoryPath { get; set; } = string.Empty;
    public string Extension { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }

    public DateTime OpenedTime { get; set; }
    public DateTime ModifiedTime { get; set; }
    public DateTime CreatedTime { get; set; }
    public long SizeBytes { get; set; }

    public string SourceTag { get; set; } = "其他";
    public FileEditStatus EditStatus { get; set; } = FileEditStatus.ViewOnly;
    public bool IsEdited => EditStatus != FileEditStatus.ViewOnly;
    public bool ShowOpenedTime { get; set; }
    public ImageSource? Icon { get; set; }

    public ImageSource? GridThumbnail
    {
        get
        {
            if (_gridThumbnail != null) return _gridThumbnail;
            if (!IsDirectory && !string.IsNullOrWhiteSpace(FullPath) && GridThumbExts.Contains(Extension))
            {
                if (System.Threading.Interlocked.CompareExchange(ref _gridThumbLoading, 1, 0) == 0)
                {
                    string path = FullPath;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        var loaded = TryLoadSmallThumb(path);
                        if (loaded != null && System.Threading.Volatile.Read(ref _gridThumbLoading) == 1)
                        {
                            _gridThumbnail = loaded;
                            var disp = System.Windows.Application.Current?.Dispatcher;
                            if (disp != null && !disp.HasShutdownStarted)
                                disp.BeginInvoke(() => OnPropertyChanged(nameof(GridThumbnail)));
                        }
                    });
                }
                return Icon;
            }
            return Services.IconHelper.GetIcon(FullPath, IsDirectory, targetSize: 48) ?? Icon;
        }
    }

    public void ReleaseGridThumbnail()
    {
        System.Threading.Interlocked.Exchange(ref _gridThumbLoading, 0);
        if (_gridThumbnail != null)
        {
            _gridThumbnail = null;
            OnPropertyChanged(nameof(GridThumbnail));
        }
    }

    private static ImageSource? TryLoadSmallThumb(string path)
    {
        try
        {
            if (!System.IO.File.Exists(path)) return null;
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 96;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned != value)
            {
                _isPinned = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PinGlyph));
                OnPropertyChanged(nameof(PinColor));
            }
        }
    }

    private static SolidColorBrush FreezeBrush(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private static readonly SolidColorBrush BrPinActive = FreezeBrush(0xFF, 0xF5, 0x9E, 0x0B);
    private static readonly SolidColorBrush BrPinIdleDark = FreezeBrush(0xFF, 0x64, 0x74, 0x8B);
    private static readonly SolidColorBrush BrPinIdleLight = FreezeBrush(0xFF, 0x94, 0xA3, 0xB8);

    private static readonly SolidColorBrush BrSrcDeskBgD = FreezeBrush(0x33, 0x3B, 0x82, 0xF6);
    private static readonly SolidColorBrush BrSrcDeskBgL = FreezeBrush(0x1F, 0x25, 0x63, 0xEB);
    private static readonly SolidColorBrush BrSrcWxBgD = FreezeBrush(0x33, 0x10, 0xB9, 0x81);
    private static readonly SolidColorBrush BrSrcWxBgL = FreezeBrush(0x1F, 0x05, 0x96, 0x69);
    private static readonly SolidColorBrush BrSrcDlBgD = FreezeBrush(0x33, 0xF5, 0x9E, 0x0B);
    private static readonly SolidColorBrush BrSrcDlBgL = FreezeBrush(0x22, 0xD9, 0x77, 0x06);
    private static readonly SolidColorBrush BrSrcWeChatBgD = FreezeBrush(0x33, 0x22, 0xC5, 0x5E);
    private static readonly SolidColorBrush BrSrcWeChatBgL = FreezeBrush(0x1F, 0x16, 0xA3, 0x4A);
    private static readonly SolidColorBrush BrSrcDocBgD = FreezeBrush(0x33, 0x8B, 0x5C, 0xF6);
    private static readonly SolidColorBrush BrSrcDocBgL = FreezeBrush(0x1F, 0x7C, 0x3A, 0xED);
    private static readonly SolidColorBrush BrSrcOtherBgD = FreezeBrush(0x2E, 0x94, 0xA3, 0xB8);
    private static readonly SolidColorBrush BrSrcOtherBgL = FreezeBrush(0x1C, 0x64, 0x74, 0x8B);

    private static readonly SolidColorBrush BrSrcDeskFgD = FreezeBrush(0xFF, 0x93, 0xC5, 0xFD);
    private static readonly SolidColorBrush BrSrcDeskFgL = FreezeBrush(0xFF, 0x1D, 0x4E, 0xD8);
    private static readonly SolidColorBrush BrSrcWxFgD = FreezeBrush(0xFF, 0x6E, 0xE7, 0xB7);
    private static readonly SolidColorBrush BrSrcWxFgL = FreezeBrush(0xFF, 0x04, 0x78, 0x57);
    private static readonly SolidColorBrush BrSrcDlFgD = FreezeBrush(0xFF, 0xFC, 0xD3, 0x4D);
    private static readonly SolidColorBrush BrSrcDlFgL = FreezeBrush(0xFF, 0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush BrSrcWeChatFgD = FreezeBrush(0xFF, 0x86, 0xEF, 0xAC);
    private static readonly SolidColorBrush BrSrcWeChatFgL = FreezeBrush(0xFF, 0x15, 0x80, 0x3D);
    private static readonly SolidColorBrush BrSrcDocFgD = FreezeBrush(0xFF, 0xC4, 0xB5, 0xFD);
    private static readonly SolidColorBrush BrSrcDocFgL = FreezeBrush(0xFF, 0x6D, 0x28, 0xD9);
    private static readonly SolidColorBrush BrSrcOtherFgD = FreezeBrush(0xFF, 0xCB, 0xD5, 0xE1);
    private static readonly SolidColorBrush BrSrcOtherFgL = FreezeBrush(0xFF, 0x47, 0x55, 0x69);

    private static readonly SolidColorBrush BrStatModBgD = FreezeBrush(0x40, 0xF5, 0x9E, 0x0B);
    private static readonly SolidColorBrush BrStatModBgL = FreezeBrush(0x28, 0xD9, 0x77, 0x06);
    private static readonly SolidColorBrush BrStatEdBgD = FreezeBrush(0x36, 0x0E, 0xA5, 0xE9);
    private static readonly SolidColorBrush BrStatEdBgL = FreezeBrush(0x20, 0x02, 0x84, 0xC7);
    private static readonly SolidColorBrush BrStatViewBgD = FreezeBrush(0x2B, 0x94, 0xA3, 0xB8);
    private static readonly SolidColorBrush BrStatViewBgL = FreezeBrush(0x18, 0x64, 0x74, 0x8B);

    private static readonly SolidColorBrush BrStatModFgD = FreezeBrush(0xFF, 0xFC, 0xD3, 0x4D);
    private static readonly SolidColorBrush BrStatModFgL = FreezeBrush(0xFF, 0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush BrStatEdFgD = FreezeBrush(0xFF, 0x7D, 0xD3, 0xFC);
    private static readonly SolidColorBrush BrStatEdFgL = FreezeBrush(0xFF, 0x03, 0x69, 0xA1);
    private static readonly SolidColorBrush BrStatViewFgD = FreezeBrush(0xFF, 0xCB, 0xD5, 0xE1);
    private static readonly SolidColorBrush BrStatViewFgL = FreezeBrush(0xFF, 0x47, 0x55, 0x69);

    public string PinGlyph => IsPinned ? "★" : "☆";
    public System.Windows.Media.Brush PinColor => IsPinned ? BrPinActive : (UseDarkPalette ? BrPinIdleDark : BrPinIdleLight);

    public System.Windows.Media.Brush SourceBadgeBg => SourceTag switch
    {
        "桌面" => UseDarkPalette ? BrSrcDeskBgD : BrSrcDeskBgL,
        "企微" => UseDarkPalette ? BrSrcWxBgD : BrSrcWxBgL,
        "下载" => UseDarkPalette ? BrSrcDlBgD : BrSrcDlBgL,
        "微信" => UseDarkPalette ? BrSrcWeChatBgD : BrSrcWeChatBgL,
        "文档" => UseDarkPalette ? BrSrcDocBgD : BrSrcDocBgL,
        "全盘" => UseDarkPalette ? BrSrcDlBgD : BrSrcDlBgL,
        "索引" => UseDarkPalette ? BrSrcDocBgD : BrSrcDocBgL,
        _ => UseDarkPalette ? BrSrcOtherBgD : BrSrcOtherBgL
    };

    public System.Windows.Media.Brush SourceBadgeFg => SourceTag switch
    {
        "桌面" => UseDarkPalette ? BrSrcDeskFgD : BrSrcDeskFgL,
        "企微" => UseDarkPalette ? BrSrcWxFgD : BrSrcWxFgL,
        "下载" => UseDarkPalette ? BrSrcDlFgD : BrSrcDlFgL,
        "微信" => UseDarkPalette ? BrSrcWeChatFgD : BrSrcWeChatFgL,
        "文档" => UseDarkPalette ? BrSrcDocFgD : BrSrcDocFgL,
        "全盘" => UseDarkPalette ? BrSrcDlFgD : BrSrcDlFgL,
        "索引" => UseDarkPalette ? BrSrcDocFgD : BrSrcDocFgL,
        _ => UseDarkPalette ? BrSrcOtherFgD : BrSrcOtherFgL
    };

    public Visibility StatusBadgeVisibility => ShowOpenedTime && !IsDirectory ? Visibility.Visible : Visibility.Collapsed;

    public string StatusText => EditStatus switch
    {
        FileEditStatus.ModifiedThisOpen => "本次修改",
        FileEditStatus.EditedPreviously => "曾修改",
        _ => "仅查看"
    };

    public System.Windows.Media.Brush StatusBadgeBg => EditStatus switch
    {
        FileEditStatus.ModifiedThisOpen => UseDarkPalette ? BrStatModBgD : BrStatModBgL,
        FileEditStatus.EditedPreviously => UseDarkPalette ? BrStatEdBgD : BrStatEdBgL,
        _ => UseDarkPalette ? BrStatViewBgD : BrStatViewBgL
    };

    public System.Windows.Media.Brush StatusBadgeFg => EditStatus switch
    {
        FileEditStatus.ModifiedThisOpen => UseDarkPalette ? BrStatModFgD : BrStatModFgL,
        FileEditStatus.EditedPreviously => UseDarkPalette ? BrStatEdFgD : BrStatEdFgL,
        _ => UseDarkPalette ? BrStatViewFgD : BrStatViewFgL
    };

    public string PrimaryTimeLabel
    {
        get
        {
            var dt = ShowOpenedTime ? OpenedTime : (ModifiedTime > CreatedTime ? ModifiedTime : CreatedTime);
            string prefix = ShowOpenedTime ? "打开 " : "";
            return prefix + FormatFriendlyTime(dt);
        }
    }

    public string SecondaryMetaLabel
    {
        get
        {
            if (IsDirectory) return "文件夹";
            if (ShowOpenedTime)
            {
                return EditStatus == FileEditStatus.ViewOnly
                    ? $"存留 {FormatFriendlyTime(CreatedTime)}"
                    : $"改于 {FormatFriendlyTime(ModifiedTime)}";
            }
            return FormatFileSize(SizeBytes);
        }
    }

    public string EditStatusDescription => EditStatus switch
    {
        FileEditStatus.ModifiedThisOpen => "本次修改（创建后有编辑，且在打开期间/之后保存）",
        FileEditStatus.EditedPreviously => "曾修改（历史上修改过，本次打开未保存新改动）",
        _ => "仅查看（下载/创建后未被修改）"
    };

    public string TooltipText =>
        $"{Name}\n位置: {FullPath}" +
        (CreatedTime > DateTime.MinValue ? $"\n创建时间: {CreatedTime:yyyy-MM-dd HH:mm:ss}" : "") +
        $"\n修改时间: {ModifiedTime:yyyy-MM-dd HH:mm:ss}" +
        (OpenedTime > DateTime.MinValue ? $"\n最近打开: {OpenedTime:yyyy-MM-dd HH:mm:ss}\n状态: {EditStatusDescription}" : "") +
        (IsDirectory ? "" : $"\n大小: {FormatFileSize(SizeBytes)}");

    public void RefreshThemeBindings()
    {
        OnPropertyChanged(nameof(PinColor));
        OnPropertyChanged(nameof(SourceBadgeBg));
        OnPropertyChanged(nameof(SourceBadgeFg));
        OnPropertyChanged(nameof(StatusBadgeBg));
        OnPropertyChanged(nameof(StatusBadgeFg));
    }

    public static string FormatFriendlyTime(DateTime dt)
    {
        if (dt == DateTime.MinValue) return "";
        var now = DateTime.Now;
        if (dt.Date == now.Date) return $"今天 {dt:HH:mm}";
        if (dt.Date == now.Date.AddDays(-1)) return $"昨天 {dt:HH:mm}";
        if (dt.Year == now.Year) return dt.ToString("MM-dd HH:mm");
        return dt.ToString("yyyy-MM-dd");
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0) return "";
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
