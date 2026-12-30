using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskWorkbench.Models;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public sealed class QuickSearchResultItem
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string BadgeText { get; init; } = string.Empty;
    public System.Windows.Media.Brush BadgeBg { get; init; } = System.Windows.Media.Brushes.Transparent;
    public System.Windows.Media.Brush BadgeFg { get; init; } = System.Windows.Media.Brushes.White;
    public ImageSource? Icon { get; init; }
    public string Scope { get; init; } = "Recent"; // App | Recent | Desktop | Downloads | Folder
    public string FilePath { get; init; } = string.Empty;
    public FileEntry? FileEntry { get; init; }
    public AppShortcutEntry? AppEntry { get; init; }
    public DateTime SortTime { get; init; }
    public int Score { get; set; }

    public Visibility PreviewBtnVisibility => FileEntry != null ? Visibility.Visible : Visibility.Collapsed;
    public string TooltipText => string.IsNullOrWhiteSpace(FilePath) ? Title : $"{Title}\n{FilePath}";
}

public partial class QuickSearchWindow : Window
{
    private readonly List<QuickSearchResultItem> _corpus;
    private readonly bool _darkTheme;
    private readonly Action<FileEntry> _onPreviewFile;
    private readonly Action<FileEntry> _onOpenFile;
    private readonly Action<AppShortcutEntry> _onLaunchApp;

    private string _activeScope = "ALL";
    private System.Windows.Point _dragStartPoint;
    private bool _isDraggingOut;
    private bool _isClosing;

    public QuickSearchWindow(
        List<QuickSearchResultItem> corpus,
        bool darkTheme,
        Action<FileEntry> onPreviewFile,
        Action<FileEntry> onOpenFile,
        Action<AppShortcutEntry> onLaunchApp)
    {
        InitializeComponent();
        _corpus = corpus;
        _darkTheme = darkTheme;
        _onPreviewFile = onPreviewFile;
        _onOpenFile = onOpenFile;
        _onLaunchApp = onLaunchApp;

        var wa = SystemParameters.WorkArea;
        Left = wa.Left + Math.Max(20, (wa.Width - Width) / 2.0);
        Top = wa.Top + Math.Max(48, wa.Height * 0.16);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        BackdropHelper.ApplyWin11Acrylic(this, _darkTheme);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshResults();
        Activate();
        SearchInputBox.Focus();
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!_isDraggingOut && !_isClosing)
        {
            SafeClose();
        }
    }

    private void SafeClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        try { Close(); } catch { }
    }

    private void Scope_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _activeScope = ScopeApps.IsChecked == true ? "App"
            : ScopeRecent.IsChecked == true ? "Recent"
            : ScopeDesktop.IsChecked == true ? "Desktop"
            : ScopeDownloads.IsChecked == true ? "Downloads"
            : "ALL";
        RefreshResults();
        SearchInputBox.Focus();
    }

    private void CycleScope()
    {
        if (ScopeAll.IsChecked == true) ScopeApps.IsChecked = true;
        else if (ScopeApps.IsChecked == true) ScopeRecent.IsChecked = true;
        else if (ScopeRecent.IsChecked == true) ScopeDesktop.IsChecked = true;
        else if (ScopeDesktop.IsChecked == true) ScopeDownloads.IsChecked = true;
        else ScopeAll.IsChecked = true;
    }

    private void SearchInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHintText.Visibility = string.IsNullOrEmpty(SearchInputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshResults();
    }

    private void RefreshResults()
    {
        string query = SearchInputBox?.Text?.Trim() ?? string.Empty;
        IEnumerable<QuickSearchResultItem> pool = _activeScope == "ALL"
            ? _corpus
            : _corpus.Where(x => string.Equals(x.Scope, _activeScope, StringComparison.OrdinalIgnoreCase));

        List<QuickSearchResultItem> ranked;
        if (string.IsNullOrEmpty(query))
        {
            ranked = pool
                .OrderByDescending(x => x.Scope == "App" && _activeScope == "App" ? 1 : 0)
                .ThenByDescending(x => x.FileEntry?.IsPinned == true ? 1 : 0)
                .ThenByDescending(x => x.SortTime)
                .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                .Take(_activeScope == "ALL" ? 14 : 30)
                .ToList();
        }
        else
        {
            var matched = new List<QuickSearchResultItem>();
            foreach (var item in pool)
            {
                int score = 0;
                if (item.Title.Equals(query, StringComparison.OrdinalIgnoreCase)) score = 140;
                else if (item.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) score = 110;
                else if (item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)) score = 75;
                else if (item.BadgeText.Contains(query, StringComparison.OrdinalIgnoreCase)) score = 40;
                else if (item.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         item.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase)) score = 30;

                if (score > 0)
                {
                    if (item.FileEntry?.IsPinned == true) score += 12;
                    if (item.Scope == "App") score += 6;
                    item.Score = score;
                    matched.Add(item);
                }
            }
            ranked = matched
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.SortTime)
                .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                .Take(40)
                .ToList();
        }

        ResultsListBox.ItemsSource = ranked;
        ResultCountBadge.Text = ranked.Count.ToString();
        if (ranked.Count > 0)
        {
            ResultsListBox.SelectedIndex = 0;
            ResultsListBox.ScrollIntoView(ranked[0]);
        }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab)
        {
            CycleScope();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Down)
        {
            if (ResultsListBox.Items.Count > 0)
            {
                int next = Math.Min(ResultsListBox.Items.Count - 1, ResultsListBox.SelectedIndex + 1);
                ResultsListBox.SelectedIndex = next;
                ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up)
        {
            if (ResultsListBox.Items.Count > 0)
            {
                int prev = Math.Max(0, ResultsListBox.SelectedIndex - 1);
                ResultsListBox.SelectedIndex = prev;
                ResultsListBox.ScrollIntoView(ResultsListBox.SelectedItem);
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (ResultsListBox.SelectedItem is QuickSearchResultItem item && item.FileEntry != null)
            {
                _isClosing = true;
                var fe = item.FileEntry;
                Close();
                _onPreviewFile(fe);
                e.Handled = true;
            }
            return;
        }
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && SearchInputBox.SelectionLength == 0)
        {
            if (ResultsListBox.SelectedItem is QuickSearchResultItem item &&
                !string.IsNullOrWhiteSpace(item.FilePath) &&
                (File.Exists(item.FilePath) || Directory.Exists(item.FilePath)))
            {
                try
                {
                    var sc = new StringCollection { item.FilePath };
                    System.Windows.Clipboard.SetFileDropList(sc);
                    ResultCountBadge.Text = "已复制";
                }
                catch { }
                e.Handled = true;
            }
        }
    }

    private void ExecuteSelected()
    {
        if (ResultsListBox.SelectedItem is not QuickSearchResultItem item) return;
        SafeClose();
        if (item.AppEntry != null)
        {
            _onLaunchApp(item.AppEntry);
        }
        else if (item.FileEntry != null)
        {
            _onOpenFile(item.FileEntry);
        }
        else if (!string.IsNullOrWhiteSpace(item.FilePath))
        {
            try { Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true }); }
            catch { }
        }
    }

    private void ResultsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ExecuteSelected();
    }

    private void ItemPreviewBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is QuickSearchResultItem item && item.FileEntry != null)
        {
            var fe = item.FileEntry;
            SafeClose();
            _onPreviewFile(fe);
        }
    }

    private void ResultsListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _isDraggingOut = false;
    }

    private void ResultsListBox_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDraggingOut) return;
        var diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        if (ResultsListBox.SelectedItem is QuickSearchResultItem item &&
            !string.IsNullOrWhiteSpace(item.FilePath) &&
            (File.Exists(item.FilePath) || Directory.Exists(item.FilePath)))
        {
            _isDraggingOut = true;
            try
            {
                var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { item.FilePath });
                DragDrop.DoDragDrop(ResultsListBox, data, System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Link);
            }
            catch { }
            finally
            {
                _isDraggingOut = false;
            }
        }
    }
}
