using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private readonly List<QuickSearchResultItem> _corpus;
    private readonly bool _darkTheme;
    private readonly Action<FileEntry> _onPreviewFile;
    private readonly Action<FileEntry> _onOpenFile;
    private readonly Action<AppShortcutEntry> _onLaunchApp;

    private string _activeScope = "ALL";
    private System.Windows.Point _dragStartPoint;
    private QuickSearchResultItem? _dragSourceItem;
    private bool _isDraggingOut;
    private bool _isClosing;

    private CancellationTokenSource? _diskSearchCts;
    private int _diskSearchSeq;
    private List<QuickSearchResultItem> _currentLocalResults = new();
    private List<QuickSearchResultItem> _currentDiskResults = new();
    private string _lastDiskQuery = string.Empty;
    private readonly SolidColorBrush _diskEvBg;
    private readonly SolidColorBrush _diskEvFg;
    private readonly SolidColorBrush _diskWinBg;
    private readonly SolidColorBrush _diskWinFg;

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

        static SolidColorBrush FreezeHex(string hex)
        {
            var b = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        _diskEvBg = FreezeHex(darkTheme ? "#33F59E0B" : "#22D97706");
        _diskEvFg = FreezeHex(darkTheme ? "#FCD34D" : "#B45309");
        _diskWinBg = FreezeHex(darkTheme ? "#338B5CF6" : "#1F7C3AED");
        _diskWinFg = FreezeHex(darkTheme ? "#C4B5FD" : "#6D28D9");

        PositionOnCursorMonitor();
    }

    private void PositionOnCursorMonitor()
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
            double waLeft = waPx.Left / sx;
            double waTop = waPx.Top / sy;
            double waW = waPx.Width / sx;
            double waH = waPx.Height / sy;
            Left = waLeft + Math.Max(20, (waW - Width) / 2.0);
            Top = waTop + Math.Max(48, waH * 0.16);
        }
        catch
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + Math.Max(20, (wa.Width - Width) / 2.0);
            Top = wa.Top + Math.Max(48, wa.Height * 0.16);
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        BackdropHelper.ApplyWin11Acrylic(this, _darkTheme);
        // Refine position using actual monitor DPI once handle exists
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
                Left = tl.X + Math.Max(20, ((br.X - tl.X) - Width) / 2.0);
                Top = tl.Y + Math.Max(48, (br.Y - tl.Y) * 0.16);
            }
        }
        catch { }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        SystemSearchService.WarmUpWindowsIndexAsync();
        EngineStatusText.Text = SystemSearchService.GetDefaultEngineStatusLabel();
        RefreshResults();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
        Activate();
        Keyboard.Focus(SearchInputBox);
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
        CancelDiskSearch();
        try { Close(); } catch { }
    }

    private void CancelDiskSearch()
    {
        try
        {
            _diskSearchCts?.Cancel();
            _diskSearchCts?.Dispose();
        }
        catch { }
        _diskSearchCts = null;
    }

    private void Scope_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _activeScope = ScopeApps.IsChecked == true ? "App"
            : ScopeRecent.IsChecked == true ? "Recent"
            : ScopeDesktop.IsChecked == true ? "Desktop"
            : ScopeDownloads.IsChecked == true ? "Downloads"
            : ScopeDisk.IsChecked == true ? "Disk"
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
        else if (ScopeDownloads.IsChecked == true) ScopeDisk.IsChecked = true;
        else ScopeAll.IsChecked = true;
    }

    private void SearchInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHintText.Visibility = string.IsNullOrEmpty(SearchInputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshResults();
    }

    private static bool MatchesAllTokens(string[] tokens, QuickSearchResultItem item, out int score)
    {
        score = 0;
        if (tokens.Length == 0) return true;

        string fullQuery = string.Join(" ", tokens);
        if (item.Title.Equals(fullQuery, StringComparison.OrdinalIgnoreCase)) score = 150;
        else if (item.Title.StartsWith(fullQuery, StringComparison.OrdinalIgnoreCase)) score = 115;

        foreach (var tok in tokens)
        {
            if (item.Title.Contains(tok, StringComparison.OrdinalIgnoreCase)) score += 45;
            else if (PinyinHelper.MatchesQueryOrPinyin(item.Title, tok)) score += 34;
            else if (item.BadgeText.Contains(tok, StringComparison.OrdinalIgnoreCase)) score += 22;
            else if (item.Subtitle.Contains(tok, StringComparison.OrdinalIgnoreCase) ||
                     item.FilePath.Contains(tok, StringComparison.OrdinalIgnoreCase)) score += 16;
            else
            {
                score = 0;
                return false;
            }
        }
        return score > 0;
    }

    private void RefreshResults()
    {
        string query = SearchInputBox?.Text?.Trim() ?? string.Empty;
        string[] tokens = query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        List<QuickSearchResultItem> localRanked;
        if (_activeScope == "Disk")
        {
            localRanked = new List<QuickSearchResultItem>();
        }
        else
        {
            IEnumerable<QuickSearchResultItem> pool = _activeScope == "ALL"
                ? _corpus
                : _corpus.Where(x => string.Equals(x.Scope, _activeScope, StringComparison.OrdinalIgnoreCase));

            if (tokens.Length == 0)
            {
                localRanked = pool
                    .OrderByDescending(x => x.Scope == "App" && _activeScope == "App" ? 1 : 0)
                    .ThenByDescending(x => x.FileEntry?.IsPinned == true ? 1 : 0)
                    .ThenByDescending(x => x.SortTime)
                    .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                    .Take(_activeScope == "ALL" ? 14 : 35)
                    .ToList();
            }
            else
            {
                var matched = new List<QuickSearchResultItem>();
                foreach (var item in pool)
                {
                    if (MatchesAllTokens(tokens, item, out int score))
                    {
                        if (item.FileEntry?.IsPinned == true) score += 12;
                        if (item.Scope == "App") score += 6;
                        item.Score = score;
                        matched.Add(item);
                    }
                }
                localRanked = matched
                    .OrderByDescending(x => x.Score)
                    .ThenByDescending(x => x.SortTime)
                    .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
                    .Take(35)
                    .ToList();
            }
        }

        _currentLocalResults = localRanked;

        bool canSearchDisk = (_activeScope is "ALL" or "Disk") && SystemSearchService.MeetsFullDiskThreshold(query);
        if (!canSearchDisk)
        {
            CancelDiskSearch();
            _currentDiskResults = new List<QuickSearchResultItem>();
            _lastDiskQuery = string.Empty;
            EngineStatusText.Text = _activeScope == "Disk" && string.IsNullOrEmpty(query)
                ? "输入 2 个字符或 1 个汉字搜全盘"
                : SystemSearchService.GetDefaultEngineStatusLabel();
            ApplyCombinedResults(preserveSelectionKey: null);
            return;
        }

        // Reuse already-fetched disk results if query didn't change (e.g. switched ALL <-> Disk)
        if (string.Equals(query, _lastDiskQuery, StringComparison.OrdinalIgnoreCase) && _currentDiskResults.Count > 0)
        {
            ApplyCombinedResults(preserveSelectionKey: (ResultsListBox.SelectedItem as QuickSearchResultItem)?.Key);
            return;
        }

        _currentDiskResults = new List<QuickSearchResultItem>();
        ApplyCombinedResults(preserveSelectionKey: null);
        ScheduleFullDiskSearch(query);
    }

    private void ScheduleFullDiskSearch(string query)
    {
        CancelDiskSearch();
        int seq = Interlocked.Increment(ref _diskSearchSeq);
        var cts = new CancellationTokenSource();
        _diskSearchCts = cts;
        EngineStatusText.Text = "正在搜全盘...";

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(45, cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested) return;

                var resp = await SystemSearchService.SearchFullDiskAsync(query, maxResults: 35, cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested) return;

                var converted = BuildDiskResultItems(resp.Hits);
                var disp = Dispatcher;
                if (disp == null || disp.HasShutdownStarted) return;

                _ = disp.BeginInvoke(() =>
                {
                    if (_isClosing || seq != _diskSearchSeq || cts.IsCancellationRequested) return;
                    _lastDiskQuery = query;
                    _currentDiskResults = converted;
                    string? keepKey = (ResultsListBox.SelectedItem as QuickSearchResultItem)?.Key;
                    int addedCount = ApplyCombinedResults(keepKey);

                    if (resp.EngineUsed == "Everything")
                        EngineStatusText.Text = $"⚡ Everything · +{addedCount} 项" + (resp.HasMore ? "+" : "");
                    else if (resp.EngineUsed == "WindowsIndex")
                        EngineStatusText.Text = $"🔍 系统索引 · +{addedCount} 项" + (resp.HasMore ? "+" : "");
                    else
                        EngineStatusText.Text = SystemSearchService.GetDefaultEngineStatusLabel();
                });
            }
            catch (OperationCanceledException) { }
            catch
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!_isClosing && seq == _diskSearchSeq)
                        EngineStatusText.Text = SystemSearchService.GetDefaultEngineStatusLabel();
                });
            }
        });
    }

    private List<QuickSearchResultItem> BuildDiskResultItems(List<SystemSearchHit> hits)
    {
        var list = new List<QuickSearchResultItem>(hits.Count);
        foreach (var h in hits)
        {
            bool isEv = string.Equals(h.EngineTag, "Everything", StringComparison.Ordinal);
            string ext = h.IsDirectory ? "" : (Path.GetExtension(h.FullPath) ?? "").ToLowerInvariant();
            string timeText = h.ModifiedTime > DateTime.MinValue ? FileEntry.FormatFriendlyTime(h.ModifiedTime) : "全盘索引";
            var fe = new FileEntry
            {
                FullPath = h.FullPath,
                Name = h.Name,
                DirectoryPath = h.DirectoryPath,
                Extension = ext,
                IsDirectory = h.IsDirectory,
                ModifiedTime = h.ModifiedTime,
                CreatedTime = h.ModifiedTime,
                SizeBytes = h.SizeBytes,
                SourceTag = isEv ? "全盘" : "索引",
                Icon = IconHelper.GetIcon(h.FullPath, h.IsDirectory, 24)
            };

            list.Add(new QuickSearchResultItem
            {
                Key = h.FullPath,
                Title = h.Name,
                Subtitle = $"{timeText}  ·  {h.DirectoryPath}",
                BadgeText = isEv ? "全盘" : "索引",
                BadgeBg = isEv ? _diskEvBg : _diskWinBg,
                BadgeFg = isEv ? _diskEvFg : _diskWinFg,
                Icon = fe.Icon,
                Scope = "Disk",
                FilePath = h.FullPath,
                FileEntry = fe,
                SortTime = h.ModifiedTime
            });
        }
        return list;
    }

    private int ApplyCombinedResults(string? preserveSelectionKey)
    {
        var combined = new List<QuickSearchResultItem>(_currentLocalResults.Count + _currentDiskResults.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in _currentLocalResults)
        {
            if (!string.IsNullOrWhiteSpace(item.FilePath)) seen.Add(item.FilePath);
            combined.Add(item);
        }

        int diskAdded = 0;
        foreach (var d in _currentDiskResults)
        {
            if (string.IsNullOrWhiteSpace(d.FilePath) || !seen.Add(d.FilePath)) continue;
            combined.Add(d);
            diskAdded++;
        }

        ResultsListBox.ItemsSource = combined;
        ResultCountBadge.Text = combined.Count.ToString();

        if (combined.Count > 0)
        {
            int targetIdx = 0;
            if (!string.IsNullOrWhiteSpace(preserveSelectionKey))
            {
                int found = combined.FindIndex(x => string.Equals(x.Key, preserveSelectionKey, StringComparison.OrdinalIgnoreCase));
                if (found >= 0) targetIdx = found;
            }
            ResultsListBox.SelectedIndex = targetIdx;
            if (targetIdx == 0) ResultsListBox.ScrollIntoView(combined[0]);
        }

        return diskAdded;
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
        if (e.Key == Key.Return || e.SystemKey == Key.Return)
        {
            if (Keyboard.Modifiers == ModifierKeys.Alt)
            {
                RevealSelectedInExplorer();
            }
            else
            {
                ExecuteSelected();
            }
            e.Handled = true;
            return;
        }
        // Alt+P, Ctrl+P, or F3 triggers preview (avoids Ctrl+Space conflict with Chinese IME)
        bool isPreviewKey = (e.Key == Key.F3 && Keyboard.Modifiers == ModifierKeys.None)
            || (e.SystemKey == Key.P && Keyboard.Modifiers == ModifierKeys.Alt)
            || (e.Key == Key.P && Keyboard.Modifiers == (ModifierKeys.Control));
        if (isPreviewKey)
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

    private void RevealSelectedInExplorer()
    {
        if (ResultsListBox.SelectedItem is not QuickSearchResultItem item) return;
        string path = item.FilePath;
        if (string.IsNullOrWhiteSpace(path)) return;
        SafeClose();
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
            }
        }
        catch { }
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

    private static ListBoxItem? FindListBoxItem(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ListBoxItem lbi) return lbi;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.Button) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void ResultsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi == null || lbi.DataContext is not QuickSearchResultItem) return;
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
        _dragSourceItem = null;

        var dep = e.OriginalSource as DependencyObject;
        if (IsInsideButton(dep)) return;
        var lbi = FindListBoxItem(dep);
        if (lbi?.DataContext is QuickSearchResultItem item)
        {
            _dragSourceItem = item;
        }
    }

    private void ResultsListBox_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDraggingOut || _dragSourceItem == null) return;
        var diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var item = _dragSourceItem;
        if (!string.IsNullOrWhiteSpace(item.FilePath) &&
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
                _dragSourceItem = null;
            }
        }
    }
}
