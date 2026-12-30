using System.IO;
using System.Windows;
using System.Windows.Input;
using DeskWorkbench.Models;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class RulesManagerWindow : Window
{
    private readonly WorkbenchConfig _config;
    private readonly bool _darkTheme;
    private readonly Action _onRulesChanged;
    private readonly Action<string> _onPinFolderAsDrawer;
    private readonly Action _onDesktopOrganized;

    public RulesManagerWindow(
        WorkbenchConfig config,
        bool darkTheme,
        Action onRulesChanged,
        Action<string> onPinFolderAsDrawer,
        Action onDesktopOrganized)
    {
        InitializeComponent();
        _config = config;
        _darkTheme = darkTheme;
        _onRulesChanged = onRulesChanged;
        _onPinFolderAsDrawer = onPinFolderAsDrawer;
        _onDesktopOrganized = onDesktopOrganized;

        AutoApplyCheck.IsChecked = _config.AutoApplyRulesOnNewDesktopFile;
        RefreshList();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        BackdropHelper.ApplyWin11Acrylic(this, _darkTheme);
    }

    private void RefreshList()
    {
        RulesListBox.ItemsSource = null;
        RulesListBox.ItemsSource = _config.ClassificationRules;
        if (_config.ClassificationRules.Count == 0)
        {
            RuleStatusText.Text = "暂无规则，可点击右上角「载入推荐预设」或在下方添加";
        }
    }

    private void SaveAndNotify()
    {
        AppConfigService.Save(_config);
        _onRulesChanged();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void AutoApplyCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _config.AutoApplyRulesOnNewDesktopFile = AutoApplyCheck.IsChecked == true;
        SaveAndNotify();
        RuleStatusText.Text = _config.AutoApplyRulesOnNewDesktopFile
            ? "已开启：桌面新增匹配文件将自动归类"
            : "已关闭：仅在手动点击整理时生效";
    }

    private void RuleEnabledCheck_Click(object sender, RoutedEventArgs e)
    {
        SaveAndNotify();
    }

    private void LoadPresets_Click(object sender, RoutedEventArgs e)
    {
        var presets = DesktopRuleService.CreateDefaultPresetRules();
        int added = 0;
        foreach (var p in presets)
        {
            if (!_config.ClassificationRules.Any(r =>
                string.Equals(r.Name, p.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.TargetFolder, p.TargetFolder, StringComparison.OrdinalIgnoreCase)))
            {
                _config.ClassificationRules.Add(p);
                added++;
            }
        }
        SaveAndNotify();
        RefreshList();
        RuleStatusText.Text = added > 0 ? $"已载入 {added} 条推荐分类预设规则" : "推荐预设已全部存在";
    }

    private void BrowseTarget_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择该分类规则的目标文件夹",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            RuleTargetBox.Text = dlg.SelectedPath;
        }
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        string name = RuleNameBox.Text.Trim();
        string exts = RuleExtBox.Text.Trim();
        string kws = RuleKwBox.Text.Trim();
        string target = RuleTargetBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            RuleStatusText.Text = "请输入规则名称";
            return;
        }
        if (string.IsNullOrWhiteSpace(exts) && string.IsNullOrWhiteSpace(kws))
        {
            RuleStatusText.Text = "请至少填写「扩展名」或「关键词」之一";
            return;
        }
        if (string.IsNullOrWhiteSpace(target))
        {
            RuleStatusText.Text = "请填写目标目录名或完整路径";
            return;
        }

        _config.ClassificationRules.Add(new DesktopRule
        {
            Name = name,
            Enabled = true,
            Extensions = exts,
            Keywords = kws,
            TargetFolder = target
        });
        RuleNameBox.Clear();
        RuleExtBox.Clear();
        RuleKwBox.Clear();
        SaveAndNotify();
        RefreshList();
        RuleStatusText.Text = $"已添加规则「{name}」";
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is DesktopRule rule)
        {
            _config.ClassificationRules.Remove(rule);
            SaveAndNotify();
            RefreshList();
            RuleStatusText.Text = $"已删除规则「{rule.Name}」";
        }
    }

    private void PinTargetAsDrawer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is DesktopRule rule)
        {
            string dir = DesktopRuleService.ResolveTargetDirectory(rule.TargetFolder);
            if (string.IsNullOrWhiteSpace(dir)) return;
            try { Directory.CreateDirectory(dir); } catch { }
            _onPinFolderAsDrawer(dir);
            RuleStatusText.Text = $"已将「{Path.GetFileName(dir)}」钉为桌面抽屉";
        }
    }

    private void PreviewApply_Click(object sender, RoutedEventArgs e)
    {
        var (count, perRule, _) = DesktopRuleService.ApplyRulesToDesktop(_config.ClassificationRules, dryRun: true);
        if (count == 0)
        {
            RuleStatusText.Text = "预览结果：当前桌面没有匹配已启用规则的文件";
            return;
        }
        string detail = string.Join(" · ", perRule.Select(kv => $"{kv.Key} {kv.Value}"));
        RuleStatusText.Text = $"预览：将整理 {count} 个文件（{detail}）";
    }

    private void ApplyNow_Click(object sender, RoutedEventArgs e)
    {
        var (count, perRule, _) = DesktopRuleService.ApplyRulesToDesktop(_config.ClassificationRules, dryRun: false);
        if (count == 0)
        {
            RuleStatusText.Text = "未发现需要整理的桌面文件（已跳过快捷方式与文件夹）";
            return;
        }
        string detail = string.Join(" · ", perRule.Select(kv => $"{kv.Key} {kv.Value}"));
        RuleStatusText.Text = $"整理完成：已归类 {count} 个文件（{detail}）";
        _onDesktopOrganized();
    }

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
