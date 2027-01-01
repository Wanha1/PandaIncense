using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class AboutWindow : Window
{
    private const double DefaultWindowWidth = 530.0;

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
        VersionBadgeText.Text = $"{AppInfo.Version} · LTS";
        SubtitleText.Text = AppInfo.AppSubtitle;
        FooterAuthorText.Text = $"制作：{AppInfo.AuthorLine}";
        PopulateDiagnosticsRows(diagnosticText);

        Loaded += (_, _) => StartAmbientGlow();
    }

    private void PopulateDiagnosticsRows(string diagnosticText)
    {
        DiagRowsPanel.Children.Clear();
        if (string.IsNullOrWhiteSpace(diagnosticText)) return;

        var labelBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x94, 0xA3, 0xB8));
        var valueBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE2, 0xE8, 0xF0));
        labelBrush.Freeze();
        valueBrush.Freeze();

        var lines = diagnosticText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            int sepIdx = line.IndexOf('：');
            if (sepIdx < 0) sepIdx = line.IndexOf(':');

            if (sepIdx > 0 && sepIdx < 12)
            {
                string key = line[..sepIdx].Trim();
                string val = line[(sepIdx + 1)..].Trim();

                var row = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var keyTb = new TextBlock
                {
                    Text = key,
                    FontSize = 11.1,
                    Foreground = labelBrush,
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(keyTb, 0);

                var valTb = new TextBlock
                {
                    Text = val,
                    FontSize = 11.1,
                    Foreground = valueBrush,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 17.5,
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(valTb, 1);

                row.Children.Add(keyTb);
                row.Children.Add(valTb);
                DiagRowsPanel.Children.Add(row);
            }
            else
            {
                DiagRowsPanel.Children.Add(new TextBlock
                {
                    Text = line,
                    FontSize = 11.1,
                    Foreground = valueBrush,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 17.5,
                    Margin = new Thickness(0, 1.5, 0, 1.5)
                });
            }
        }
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

    private void OpenConfigDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppConfigService.ConfigDir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void Footer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        try
        {
            Process.Start(new ProcessStartInfo(AppInfo.GitHubRepoUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;

        if (e.ClickCount == 2)
        {
            e.Handled = true;
            Width = DefaultWindowWidth;
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + Math.Max(8, (wa.Width - ActualWidth) / 2.0);
            Top = wa.Top + Math.Max(8, (wa.Height - ActualHeight) / 2.0);
            return;
        }

        e.Handled = true;
        try { DragMove(); } catch { }
    }

    private void RootCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;

        try { DragMove(); } catch { }
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.TextBox or Thumb) return true;
            if (source is TextBlock tb && tb.Name == "FooterGitHubLink") return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void AboutResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb thumb || thumb.Tag is not string side) return;
        double minW = MinWidth > 0 ? MinWidth : 460.0;
        double maxW = MaxWidth > 0 ? MaxWidth : 760.0;
        var wa = SystemParameters.WorkArea;

        if (side == "R")
        {
            Width = Math.Clamp(Width + e.HorizontalChange, minW, Math.Min(maxW, wa.Right - Left));
        }
        else if (side == "L")
        {
            double right = Left + Width;
            double nextW = Math.Clamp(Width - e.HorizontalChange, minW, Math.Min(maxW, right - wa.Left));
            Left = right - nextW;
            Width = nextW;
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
