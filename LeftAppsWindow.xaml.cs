using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskWorkbench.Models;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class LeftAppsWindow : Window
{
    private const string InternalDragFormat = "DeskWorkbench_LeftShortcutDrag";

    private readonly DesktopWindowHelper _windowHelper;
    private readonly Action<string> _statusCallback;
    private readonly Action _refreshShortcutsCallback;
    private readonly Action _toggleGroupingCallback;
    private readonly Action<List<string>> _orderChangedCallback;
    private readonly Action _resetOrderCallback;

    private readonly ObservableCollection<AppShortcutEntry> _shortcuts = new();
    private readonly DispatcherTimer _recycleWatchTimer;
    private bool _lastRecycleEmpty = true;

    private System.Windows.Point _dragStartPoint;
    private AppShortcutEntry? _dragCandidate;
    private bool _isDraggingInternal;

    public LeftAppsWindow(
        Action<string> statusCallback,
        Action refreshShortcutsCallback,
        Action toggleGroupingCallback,
        Action<List<string>> orderChangedCallback,
        Action resetOrderCallback)
    {
        InitializeComponent();
        _statusCallback = statusCallback;
        _refreshShortcutsCallback = refreshShortcutsCallback;
        _toggleGroupingCallback = toggleGroupingCallback;
        _orderChangedCallback = orderChangedCallback;
        _resetOrderCallback = resetOrderCallback;

        AppsListBox.ItemsSource = _shortcuts;
        _windowHelper = new DesktopWindowHelper(this, registerHotkey: false);
        BuildContextMenu();
        PositionOnLeftEdge(22);

        _lastRecycleEmpty = NativeDesktopService.IsRecycleBinEmpty();
        _recycleWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _recycleWatchTimer.Tick += (_, _) => CheckRecycleBinState();
        _recycleWatchTimer.Start();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _windowHelper.Attach();
    }

    public void Reanchor()
    {
        PositionOnLeftEdge(Math.Max(_shortcuts.Count, 10));
        _windowHelper.SetDesktopLayerMode();
    }

    public void UpdateShortcuts(List<AppShortcutEntry> shortcuts)
    {
        _shortcuts.Clear();
        foreach (var s in shortcuts) _shortcuts.Add(s);
        _lastRecycleEmpty = NativeDesktopService.IsRecycleBinEmpty();
        PositionOnLeftEdge(_shortcuts.Count);
        _windowHelper.EnsureDesktopBottom();
    }

    private void CheckRecycleBinState()
    {
        if (!IsVisible) return;
        bool nowEmpty = NativeDesktopService.IsRecycleBinEmpty();
        if (nowEmpty == _lastRecycleEmpty) return;
        _lastRecycleEmpty = nowEmpty;

        var rb = _shortcuts.FirstOrDefault(s => s.SystemKind == SystemShortcutKind.RecycleBin);
        if (rb != null)
        {
            rb.Icon = IconHelper.GetStockIcon(isRecycleBin: true, recycleEmpty: nowEmpty, targetSize: 48);
        }
    }

    private void PositionOnLeftEdge(int itemCount)
    {
        var wa = GetCurrentWorkAreaDips();
        const double topMargin = 10.0;
        const double bottomMargin = 10.0;
        const double stepH = 85.0;
        const double stepW = 88.0;

        double availH = Math.Max(300, wa.Height - topMargin - bottomMargin);
        int rowsPerCol = Math.Max(1, (int)Math.Floor(availH / stepH));
        int colsNeeded = Math.Clamp((int)Math.Ceiling(itemCount / (double)rowsPerCol), 1, 4);

        Left = wa.Left + 8;
        Top = wa.Top + topMargin;
        Height = availH;
        Width = colsNeeded * stepW + 4;
    }

    private Rect GetCurrentWorkAreaDips()
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var screen = _windowHelper.Handle != IntPtr.Zero
                ? System.Windows.Forms.Screen.FromHandle(_windowHelper.Handle)
                : System.Windows.Forms.Screen.PrimaryScreen;
            if (screen != null && dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
            {
                var b = screen.WorkingArea;
                return new Rect(b.Left / dpi.DpiScaleX, b.Top / dpi.DpiScaleY, b.Width / dpi.DpiScaleX, b.Height / dpi.DpiScaleY);
            }
        }
        catch { }
        return SystemParameters.WorkArea;
    }

    private void BuildContextMenu()
    {
        var cm = new ContextMenu();

        var mOpen = new MenuItem { Header = "打开" };
        mOpen.Click += (_, _) => { if (AppsListBox.SelectedItem is AppShortcutEntry app) LaunchEntry(app); };

        var mAdmin = new MenuItem { Header = "以管理员身份运行", Name = "MenuAdmin" };
        mAdmin.Click += (_, _) =>
        {
            if (AppsListBox.SelectedItem is AppShortcutEntry app && !app.IsSystem)
            {
                try
                {
                    NativeDesktopService.LaunchAsAdmin(app.FullPath);
                    _statusCallback("已以管理员启动：" + app.DisplayName);
                }
                catch (Exception ex)
                {
                    _statusCallback("管理员启动取消或失败：" + ex.Message);
                }
            }
        };

        var mRename = new MenuItem { Header = "重命名 (F2)", Name = "MenuRename" };
        mRename.Click += (_, _) => { if (AppsListBox.SelectedItem is AppShortcutEntry app && !app.IsSystem) PromptRenameShortcut(app); };

        var mReveal = new MenuItem { Header = "打开目标所在位置", Name = "MenuReveal" };
        mReveal.Click += (_, _) =>
        {
            if (AppsListBox.SelectedItem is AppShortcutEntry app && !app.IsSystem)
            {
                string pathToReveal = (!string.IsNullOrWhiteSpace(app.TargetPath) && File.Exists(app.TargetPath))
                    ? app.TargetPath
                    : app.FullPath;
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{pathToReveal}\"") { UseShellExecute = true });
                }
                catch { }
            }
        };

        var mEmptyRb = new MenuItem { Header = "清空回收站", Name = "MenuEmptyRb" };
        mEmptyRb.Click += (_, _) =>
        {
            NativeDesktopService.EmptyRecycleBin(_windowHelper.Handle);
            CheckRecycleBinState();
            _refreshShortcutsCallback();
        };

        var mProps = new MenuItem { Header = "属性", Name = "MenuProps" };
        mProps.Click += (_, _) =>
        {
            if (AppsListBox.SelectedItem is AppShortcutEntry app && !app.IsSystem)
            {
                NativeDesktopService.ShowProperties(app.FullPath, _windowHelper.Handle);
            }
        };

        var mGroupToggle = new MenuItem { Header = "切换默认排序（常用/游戏分组 ↔ 字母排序）" };
        mGroupToggle.Click += (_, _) => _toggleGroupingCallback();

        var mResetOrder = new MenuItem { Header = "恢复默认排列（清除手动拖排）" };
        mResetOrder.Click += (_, _) => _resetOrderCallback();

        var mDelete = new MenuItem { Header = "删除快捷方式（移至回收站）", Name = "MenuDelete" };
        mDelete.Click += (_, _) =>
        {
            if (AppsListBox.SelectedItem is AppShortcutEntry app && !app.IsSystem)
            {
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                        app.FullPath,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    _statusCallback("已删除快捷方式：" + app.DisplayName);
                    _refreshShortcutsCallback();
                }
                catch (Exception ex)
                {
                    _statusCallback("删除失败（公共桌面快捷方式可能需要管理员权限）：" + ex.Message);
                }
            }
        };

        cm.Items.Add(mOpen);
        cm.Items.Add(mAdmin);
        cm.Items.Add(mRename);
        cm.Items.Add(mReveal);
        cm.Items.Add(mEmptyRb);
        cm.Items.Add(new Separator());
        cm.Items.Add(mProps);
        cm.Items.Add(mGroupToggle);
        cm.Items.Add(mResetOrder);
        cm.Items.Add(new Separator());
        cm.Items.Add(mDelete);

        AppsListBox.ContextMenu = cm;
    }

    private void AppsListBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (AppsListBox.SelectedItem is not AppShortcutEntry app)
        {
            e.Handled = true;
            return;
        }

        if (AppsListBox.ContextMenu != null)
        {
            foreach (var obj in AppsListBox.ContextMenu.Items)
            {
                if (obj is MenuItem mi)
                {
                    if (mi.Name is "MenuAdmin" or "MenuRename" or "MenuReveal" or "MenuProps" or "MenuDelete")
                        mi.Visibility = app.IsSystem ? Visibility.Collapsed : Visibility.Visible;
                    else if (mi.Name == "MenuEmptyRb")
                        mi.Visibility = app.SystemKind == SystemShortcutKind.RecycleBin ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }
    }

    private void PromptRenameShortcut(AppShortcutEntry app)
    {
        if (app.IsSystem || string.IsNullOrWhiteSpace(app.FullPath) || !File.Exists(app.FullPath)) return;

        var res = System.Windows.Application.Current.Resources;
        var dlg = new Window
        {
            Title = "重命名快捷方式",
            Width = 344,
            Height = 156,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            ShowInTaskbar = false,
            Background = res["DrawerBgBrush"] as System.Windows.Media.Brush ?? new SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 20, 34)),
            Foreground = res["TextPrimaryBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White
        };

        var panel = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        panel.Children.Add(new TextBlock
        {
            Text = "输入新名称：",
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 8),
            Foreground = res["TextPrimaryBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White
        });

        var tb = new System.Windows.Controls.TextBox
        {
            Text = app.DisplayName,
            FontSize = 13,
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(0, 0, 0, 12),
            Background = res["InputBgBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent,
            Foreground = res["TextPrimaryBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White,
            BorderBrush = res["InputBorderBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray,
            CaretBrush = res["AccentBrush"] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Cyan
        };
        panel.Children.Add(tb);

        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var okBtn = new System.Windows.Controls.Button { Content = "确定", Width = 68, Padding = new Thickness(0, 4, 0, 4), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancelBtn = new System.Windows.Controls.Button { Content = "取消", Width = 68, Padding = new Thickness(0, 4, 0, 4), IsCancel = true };
        okBtn.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        btns.Children.Add(okBtn);
        btns.Children.Add(cancelBtn);
        panel.Children.Add(btns);

        dlg.Content = panel;
        dlg.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };

        if (dlg.ShowDialog() != true) return;

        string newName = tb.Text.Trim();
        if (string.IsNullOrWhiteSpace(newName) || newName.Equals(app.DisplayName, StringComparison.Ordinal)) return;
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            _statusCallback("重命名失败：文件名包含非法字符");
            return;
        }

        try
        {
            string dir = Path.GetDirectoryName(app.FullPath)!;
            string ext = Path.GetExtension(app.FullPath);
            string dest = Path.Combine(dir, newName + ext);
            if (File.Exists(dest))
            {
                _statusCallback("重命名失败：同名快捷方式已存在");
                return;
            }
            File.Move(app.FullPath, dest);
            app.FullPath = dest;
            app.DisplayName = newName;
            _orderChangedCallback(_shortcuts.Select(s => s.OrderKey).ToList());
            _statusCallback("已重命名为：" + newName);
        }
        catch (Exception ex)
        {
            _statusCallback("重命名失败（公共桌面图标可能需要管理员权限）：" + ex.Message);
        }
    }

    private void LaunchEntry(AppShortcutEntry app)
    {
        try
        {
            if (app.SystemKind == SystemShortcutKind.ThisPC) { NativeDesktopService.OpenThisPC(); return; }
            if (app.SystemKind == SystemShortcutKind.RecycleBin) { NativeDesktopService.OpenRecycleBin(); return; }

            Process.Start(new ProcessStartInfo { FileName = app.FullPath, UseShellExecute = true });
            _statusCallback("已启动：" + app.DisplayName);
        }
        catch (Exception ex)
        {
            _statusCallback("启动失败：" + ex.Message);
        }
    }

    private void AppsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (AppsListBox.SelectedItem is AppShortcutEntry app) LaunchEntry(app);
    }

    private void AppsListBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (AppsListBox.SelectedItem is not AppShortcutEntry app) return;

        if (e.Key == Key.Enter)
        {
            LaunchEntry(app);
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && !app.IsSystem)
        {
            PromptRenameShortcut(app);
            e.Handled = true;
        }
    }

    private static AppShortcutEntry? FindEntryUnderSource(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ListBoxItem lbi && lbi.DataContext is AppShortcutEntry entry)
                return entry;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void AppsListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _dragCandidate = FindEntryUnderSource(e.OriginalSource as DependencyObject);
        _isDraggingInternal = false;
    }

    private void AppsListBox_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDraggingInternal || _dragCandidate == null) return;

        var diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance + 2 &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance + 2)
        {
            return;
        }

        _isDraggingInternal = true;
        try
        {
            var data = new System.Windows.DataObject(InternalDragFormat, _dragCandidate);
            DragDrop.DoDragDrop(AppsListBox, data, System.Windows.DragDropEffects.Move);
        }
        catch { }
        finally
        {
            _isDraggingInternal = false;
            _dragCandidate = null;
        }
    }

    private void AppsListBox_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(InternalDragFormat))
        {
            e.Effects = System.Windows.DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            var entry = FindEntryUnderSource(e.OriginalSource as DependencyObject);
            if (entry != null && (entry.SystemKind == SystemShortcutKind.RecycleBin || (!entry.IsSystem && !string.IsNullOrWhiteSpace(entry.TargetPath))))
            {
                e.Effects = entry.SystemKind == SystemShortcutKind.RecycleBin
                    ? System.Windows.DragDropEffects.Move
                    : System.Windows.DragDropEffects.Copy;
                e.Handled = true;
                return;
            }
        }
        e.Effects = System.Windows.DragDropEffects.None;
    }

    private void AppsListBox_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(InternalDragFormat))
        {
            if (e.Data.GetData(InternalDragFormat) is not AppShortcutEntry dragged) return;
            var target = FindEntryUnderSource(e.OriginalSource as DependencyObject);
            int oldIdx = _shortcuts.IndexOf(dragged);
            if (oldIdx < 0) return;

            int newIdx = target != null ? _shortcuts.IndexOf(target) : _shortcuts.Count - 1;
            if (newIdx < 0 || newIdx == oldIdx) return;

            _shortcuts.Move(oldIdx, newIdx);
            AppsListBox.SelectedItem = dragged;
            _orderChangedCallback(_shortcuts.Select(s => s.OrderKey).ToList());
            _statusCallback($"已调整图标顺序：{dragged.DisplayName}");
            e.Handled = true;
            return;
        }

        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        var entry = FindEntryUnderSource(e.OriginalSource as DependencyObject);
        if (entry == null) return;

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] droppedFiles || droppedFiles.Length == 0)
            return;

        if (entry.SystemKind == SystemShortcutKind.RecycleBin)
        {
            int count = 0;
            foreach (var f in droppedFiles)
            {
                try
                {
                    if (Directory.Exists(f))
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else if (File.Exists(f))
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    count++;
                }
                catch { }
            }
            if (count > 0)
            {
                _statusCallback($"已移入回收站 {count} 项");
                CheckRecycleBinState();
                _refreshShortcutsCallback();
            }
        }
        else if (!entry.IsSystem && !string.IsNullOrWhiteSpace(entry.TargetPath) && File.Exists(entry.TargetPath))
        {
            try
            {
                string args = string.Join(" ", droppedFiles.Select(f => $"\"{f}\""));
                Process.Start(new ProcessStartInfo
                {
                    FileName = entry.TargetPath,
                    Arguments = args,
                    UseShellExecute = true
                });
                _statusCallback($"已使用 {entry.DisplayName} 打开 {droppedFiles.Length} 个文件");
            }
            catch (Exception ex)
            {
                _statusCallback("拖放打开失败：" + ex.Message);
            }
        }
    }

    public void CleanDispose()
    {
        _recycleWatchTimer.Stop();
        _windowHelper.Dispose();
    }
}
