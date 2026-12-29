using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class AboutWindow : Window
{
    private readonly Action _onReorderClick;
    private readonly Func<Task<UpdateCheckResult>> _onCheckUpdate;
    private readonly Func<UpdateCheckResult, Action<string>, Task<(bool Ok, string Message)>> _onApplyUpdate;
    private UpdateCheckResult? _pendingUpdate;
    private string _releasePageUrl = AppInfo.GitHubReleasesUrl;

    public AboutWindow(
        string diagnosticText,
        Action onReorderClick,
        Func<Task<UpdateCheckResult>> onCheckUpdate,
        Func<UpdateCheckResult, Action<string>, Task<(bool Ok, string Message)>> onApplyUpdate)
    {
        InitializeComponent();
        _onReorderClick = onReorderClick;
        _onCheckUpdate = onCheckUpdate;
        _onApplyUpdate = onApplyUpdate;

        Title = $"关于 {AppInfo.AppName}";
        TitleHeaderText.Text = "赛博道观 · 祭拜三清";
        BrandHeadingText.Text = AppInfo.AppName;
        VersionBadgeText.Text = AppInfo.Version;
        SubtitleText.Text = AppInfo.AppSubtitle;
        AuthorFooterText.Text = $"制作：{AppInfo.AuthorLine} · GitHub: {AppInfo.GitHubRepo} · {AppInfo.GreenPledge}";
        DiagInfoText.Text = diagnosticText;

        Loaded += (_, _) => StartAmbientGlow();
    }

    private void StartAmbientGlow()
    {
        var auraAnim = new DoubleAnimation(0.42, 0.72, TimeSpan.FromMilliseconds(2200))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        BadgeAura.BeginAnimation(OpacityProperty, auraAnim);
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        UpdateBanner.Visibility = Visibility.Visible;
        ApplyUpdateBtn.Visibility = Visibility.Collapsed;
        OpenReleasePageBtn.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = "正在检测本地新版本与 GitHub Releases...";

        try
        {
            var res = await _onCheckUpdate();
            _pendingUpdate = res.HasUpdate ? res : null;
            _releasePageUrl = !string.IsNullOrWhiteSpace(res.ReleasePageUrl) ? res.ReleasePageUrl! : AppInfo.GitHubReleasesUrl;

            UpdateStatusText.Text = res.Summary;
            ApplyUpdateBtn.Visibility = res.HasUpdate && !string.IsNullOrWhiteSpace(res.DownloadOrSourcePath)
                ? Visibility.Visible
                : Visibility.Collapsed;
            OpenReleasePageBtn.Visibility = res.HasUpdate || res.SourceKind is "Error" or "Unreachable"
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = "检查更新异常：" + ex.Message;
            OpenReleasePageBtn.Visibility = Visibility.Visible;
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private async void ApplyUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate == null) return;
        ApplyUpdateBtn.IsEnabled = false;
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = "正在准备下载并校验更新...";

        var (ok, msg) = await _onApplyUpdate(
            _pendingUpdate,
            progress => Dispatcher.BeginInvoke(() => UpdateStatusText.Text = progress));

        UpdateStatusText.Text = msg;
        if (!ok)
        {
            ApplyUpdateBtn.IsEnabled = true;
            CheckUpdateBtn.IsEnabled = true;
            OpenReleasePageBtn.Visibility = Visibility.Visible;
        }
    }

    private void OpenReleasePage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_releasePageUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void Footer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(AppInfo.GitHubRepoUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void ReorderNow_Click(object sender, RoutedEventArgs e) => _onReorderClick?.Invoke();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
