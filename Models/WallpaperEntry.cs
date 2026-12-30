using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskWorkbench.Models;

public enum WallpaperSourceKind
{
    Bing = 0,
    WindowsInsider = 1,
    LocalFolder = 2
}

public class WallpaperEntry : INotifyPropertyChanged
{
    private bool _isCurrent;
    private bool _isFavorite;
    private ImageSource? _thumbnail;
    private int _thumbLoading;

    public string Id { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string DateLabel { get; set; } = string.Empty;
    public WallpaperSourceKind Source { get; set; }
    public DateTime SortTime { get; set; }

    public string SourceTag => Source switch
    {
        WallpaperSourceKind.Bing => "Bing 每日",
        WallpaperSourceKind.WindowsInsider => "Win 内测",
        _ => "本地图库"
    };
    public string SourceBadgeBg => Source switch
    {
        WallpaperSourceKind.Bing => "#2806B6D4",
        WallpaperSourceKind.WindowsInsider => "#2CF5C451",
        _ => "#2CA855F7"
    };
    public string SourceBadgeFg => Source switch
    {
        WallpaperSourceKind.Bing => "#22D3EE",
        WallpaperSourceKind.WindowsInsider => "#F5C451",
        _ => "#C084FC"
    };

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent != value)
            {
                _isCurrent = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CurrentBadgeText));
                OnPropertyChanged(nameof(CurrentBorderBrush));
            }
        }
    }

    public string CurrentBadgeText => IsCurrent ? "✓ 当前壁纸" : "点击应用";
    public string CurrentBorderBrush => IsCurrent ? "#F5C451" : "#2E64748B";

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FavoriteBadgeVisibility));
                OnPropertyChanged(nameof(FavoriteGlyph));
            }
        }
    }

    public Visibility FavoriteBadgeVisibility => IsFavorite ? Visibility.Visible : Visibility.Collapsed;
    public string FavoriteGlyph => IsFavorite ? "★" : "☆";

    public ImageSource? Thumbnail
    {
        get
        {
            if (_thumbnail == null && !string.IsNullOrWhiteSpace(FullPath))
            {
                if (System.Threading.Interlocked.CompareExchange(ref _thumbLoading, 1, 0) == 0)
                {
                    string path = FullPath;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        var loaded = File.Exists(path) ? LoadLowResThumbnail(path) : null;
                        if (loaded != null && System.Threading.Volatile.Read(ref _thumbLoading) == 1)
                        {
                            _thumbnail = loaded;
                            var disp = System.Windows.Application.Current?.Dispatcher;
                            if (disp != null && !disp.HasShutdownStarted)
                            {
                                disp.BeginInvoke(() => OnPropertyChanged(nameof(Thumbnail)));
                            }
                            else
                            {
                                OnPropertyChanged(nameof(Thumbnail));
                            }
                        }
                    });
                }
            }
            return _thumbnail;
        }
    }

    public void ReleaseThumbnail()
    {
        System.Threading.Interlocked.Exchange(ref _thumbLoading, 0);
        if (_thumbnail != null)
        {
            _thumbnail = null;
            OnPropertyChanged(nameof(Thumbnail));
        }
    }

    public string TooltipText =>
        $"{Title}\n来源: {SourceTag}" +
        (string.IsNullOrWhiteSpace(Subtitle) ? "" : $"\n说明: {Subtitle}") +
        (string.IsNullOrWhiteSpace(DateLabel) ? "" : $"\n日期: {DateLabel}") +
        $"\n文件: {FullPath}";

    private static ImageSource? LoadLowResThumbnail(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 240;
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

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// View-model for an official Windows Insider / Microsoft Design wallpaper pack in the on-demand catalog.
/// </summary>
public class OfficialInsiderPackItem : INotifyPropertyChanged
{
    private bool _isDownloaded;
    private bool _isDownloading;
    private bool _needsBrowser;
    private string _statusText = string.Empty;

    public string Id { get; set; } = string.Empty;
    public string Year { get; set; } = "2026";
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string CategoryTag { get; set; } = "官方内测";
    public string FileName { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool IsZip { get; set; }

    public bool IsDownloaded
    {
        get => _isDownloaded;
        set
        {
            if (_isDownloaded != value)
            {
                _isDownloaded = value;
                NotifyStateChanged();
            }
        }
    }

    public bool IsDownloading
    {
        get => _isDownloading;
        set
        {
            if (_isDownloading != value)
            {
                _isDownloading = value;
                NotifyStateChanged();
            }
        }
    }

    public bool NeedsBrowser
    {
        get => _needsBrowser;
        set
        {
            if (_needsBrowser != value)
            {
                _needsBrowser = value;
                NotifyStateChanged();
            }
        }
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText != value)
            {
                _statusText = value;
                OnPropertyChanged();
            }
        }
    }

    public string ActionButtonText =>
        IsDownloading ? "下载中..." :
        IsDownloaded ? "重新下载" :
        NeedsBrowser ? "浏览器下" : "按需下载";

    public bool IsActionEnabled => !IsDownloading;

    public string BadgeBg => IsDownloaded ? "#2610B981" : "#2CF5C451";
    public string BadgeFg => IsDownloaded ? "#34D399" : "#F5C451";
    public string BadgeLabel => IsDownloaded ? "已收录" : $"{Year} · {CategoryTag}";
    public string CurrentBorderBrush => IsDownloading ? "#22D3EE" : (IsDownloaded ? "#5522D3EE" : "#34D4A853");

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsDownloaded));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(NeedsBrowser));
        OnPropertyChanged(nameof(ActionButtonText));
        OnPropertyChanged(nameof(IsActionEnabled));
        OnPropertyChanged(nameof(BadgeBg));
        OnPropertyChanged(nameof(BadgeFg));
        OnPropertyChanged(nameof(BadgeLabel));
        OnPropertyChanged(nameof(CurrentBorderBrush));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
