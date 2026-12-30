using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DeskWorkbench.Services;

public sealed class DesktopIconCoord
{
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class DesktopLayoutSnapshot
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public int ItemCount { get; set; }
    public Dictionary<string, DesktopIconCoord> Positions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string DisplayLabel => $"{Name} ({CreatedUtc.ToLocalTime():MM-dd HH:mm} · {ItemCount}项)";
}

public sealed class DesktopSnapshotStore
{
    public DesktopLayoutSnapshot? AutoPreReorder { get; set; }
    public List<DesktopLayoutSnapshot> ManualSnapshots { get; set; } = new();
}

/// <summary>
/// Intelligent Native Desktop Layout Engine (v3.3.0):
/// - Left side (System icons + .lnk/.url shortcuts): top-to-bottom, left-to-right (oldest at far left, newest toward center)
/// - Right side (Files + Folders): top-to-bottom, right-to-left (oldest at far right, newest toward center)
/// - Newly created items automatically append to the tail of their side without disturbing existing icons or filling deletion holes
/// - Manual "One-Click Reorder" compacts both sides cleanly
/// - Accurate hit-testing for blank desktop double-click hide/show
/// </summary>
public sealed class NativeDesktopLayoutService : IDisposable
{
    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_ALLVIEW = 2;
    private const uint SHGDN_FORPARSING = 0x8000;
    private const uint SVSI_POSITIONITEM = 0x00000004;
    private const uint FWF_AUTOARRANGE = 0x00000001;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint LVM_GETITEMCOUNT = 0x1004;

    private static readonly Guid ClsidShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidIShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IidIShellFolder = new("000214E6-0000-0000-C000-000000000046");

    private static readonly HashSet<string> LeftExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".appref-ms", ".website"
    };

    private static readonly HashSet<string> TransientExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".crdownload", ".part", ".download", ".partial"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 264)]
    private struct STRRET
    {
        [FieldOffset(0)] public uint uType;
        [FieldOffset(8)] public IntPtr pOleStr;
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        object Item(object index);
        object _NewEnum();
        void Register(object pid, int hwnd, int swClass, out int plCookie);
        void RegisterPending(int lThreadId, ref object pvarloc, ref object pvarlocRoot, int swClass, out int plCookie);
        void Revoke(int lCookie);
        void OnNavigate(int lCookie, ref object pvarLoc);
        void OnActivated(int lCookie, bool fActive);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int phwnd, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB(); void SetStatusTextSB();
        void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject();
        void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object ppshv);
    }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        [PreserveSig] int SetCurrentViewMode(uint ViewMode);
        [PreserveSig] int GetFolder(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT ppt);
        [PreserveSig] int GetSpacing(ref POINT ppt);
        [PreserveSig] int GetDefaultSpacing(out POINT ppt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int iItem, uint dwFlags);
        [PreserveSig] int SelectAndPositionItems(
            uint cidl,
            [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
            [MarshalAs(UnmanagedType.LPArray)] POINT[] apt,
            uint dwFlags);
    }

    [ComImport, Guid("1af3a467-214f-4298-908e-06b03e0b39f9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        [PreserveSig] int SetCurrentViewMode(uint ViewMode);
        [PreserveSig] int GetFolder(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT ppt);
        [PreserveSig] int GetSpacing(ref POINT ppt);
        [PreserveSig] int GetDefaultSpacing(out POINT ppt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int iItem, uint dwFlags);
        [PreserveSig] int SelectAndPositionItems(
            uint cidl,
            [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
            [MarshalAs(UnmanagedType.LPArray)] POINT[] apt,
            uint dwFlags);
        [PreserveSig] int SetGroupBy(IntPtr key, bool fAscending);
        [PreserveSig] int GetGroupBy(IntPtr pkey, out bool pfAscending);
        [PreserveSig] int SetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr propvar);
        [PreserveSig] int GetViewProperty(IntPtr pidl, IntPtr propkey, IntPtr ppropvar);
        [PreserveSig] int SetTileViewProperties(IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszPropList);
        [PreserveSig] int SetExtendedTileViewProperties(IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszPropList);
        [PreserveSig] int SetText(int iType, [MarshalAs(UnmanagedType.LPWStr)] string pwszText);
        [PreserveSig] int SetCurrentFolderFlags(uint dwMask, uint dwFlags);
        [PreserveSig] int GetCurrentFolderFlags(out uint pdwFlags);
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName();
        void EnumObjects();
        void BindToObject();
        void BindToStorage();
        void CompareIDs();
        void CreateViewObject();
        void GetAttributesOf();
        void GetUIObjectOf();
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint uFlags, out STRRET pName);
        void SetNameOf();
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrRetToBuf(ref STRRET pstr, IntPtr pidl, StringBuilder pszBuf, int cchBuf);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private sealed class DesktopItemInfo
    {
        public IntPtr Pidl;
        public string ParsingName = string.Empty;
        public POINT Position;
        public bool IsLeftSide;
        public int SystemRank; // 0 = This PC, 1 = Recycle Bin, 2 = other system, 10 = normal
        public DateTime SortTimestamp;
    }

    private readonly struct GridMetrics
    {
        public int WorkLeft { get; init; }
        public int WorkTop { get; init; }
        public int WorkRight { get; init; }
        public int WorkBottom { get; init; }
        public int SpacingX { get; init; }
        public int SpacingY { get; init; }
        public int TotalCols { get; init; }
        public int RowsPerCol { get; init; }
        public int PadX { get; init; }
        public int PadY { get; init; }

        public POINT CellToPoint(int col, int row)
        {
            col = Math.Clamp(col, 0, Math.Max(0, TotalCols - 1));
            row = Math.Clamp(row, 0, Math.Max(0, RowsPerCol - 1));
            return new POINT
            {
                X = WorkLeft + PadX + col * SpacingX,
                Y = WorkTop + PadY + row * SpacingY
            };
        }

        public (int Col, int Row) PointToCell(POINT pt)
        {
            int col = (int)Math.Floor((pt.X - WorkLeft + SpacingX * 0.25) / SpacingX);
            int row = (int)Math.Floor((pt.Y - WorkTop + SpacingY * 0.25) / SpacingY);
            return (Math.Clamp(col, 0, Math.Max(0, TotalCols - 1)),
                    Math.Clamp(row, 0, Math.Max(0, RowsPerCol - 1)));
        }
    }

    private readonly object _knownLock = new();
    private readonly HashSet<string> _knownItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly string _snapshotsPath = Path.Combine(AppConfigService.ConfigDir, "desktop_snapshots.json");
    private readonly object _snapshotLock = new();
    private DesktopSnapshotStore _snapshotStore = new();
    private bool _snapshotInitialized;
    private int _lastObservedItemCount = -1;
    private DateTime _ignoreZeroCoordUntilUtc = DateTime.MinValue;

    public bool HasUndoSnapshot
    {
        get
        {
            lock (_snapshotLock)
                return _snapshotStore.AutoPreReorder != null && _snapshotStore.AutoPreReorder.Positions.Count > 0;
        }
    }

    public string UndoSnapshotDescription
    {
        get
        {
            lock (_snapshotLock)
            {
                var s = _snapshotStore.AutoPreReorder;
                if (s == null || s.Positions.Count == 0) return string.Empty;
                return $"{s.CreatedUtc.ToLocalTime():HH:mm} · {s.Positions.Count}图标";
            }
        }
    }

    public IReadOnlyList<DesktopLayoutSnapshot> GetManualSnapshots()
    {
        lock (_snapshotLock)
        {
            return _snapshotStore.ManualSnapshots.ToList();
        }
    }

    public void NotifyIconsRestored()
    {
        _ignoreZeroCoordUntilUtc = DateTime.UtcNow.AddMilliseconds(1200);
    }

    public bool IsEnabled { get; private set; }
    public event Action? NewItemDetected;

    public NativeDesktopLayoutService()
    {
        LoadSnapshotStore();
        WatchDesktopFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        WatchDesktopFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
    }

    private void LoadSnapshotStore()
    {
        try
        {
            if (!File.Exists(_snapshotsPath)) return;
            string json = File.ReadAllText(_snapshotsPath);
            if (string.IsNullOrWhiteSpace(json)) return;
            var loaded = JsonSerializer.Deserialize<DesktopSnapshotStore>(json);
            if (loaded != null)
            {
                loaded.ManualSnapshots ??= new List<DesktopLayoutSnapshot>();
                if (loaded.AutoPreReorder != null)
                {
                    loaded.AutoPreReorder.Positions = new Dictionary<string, DesktopIconCoord>(
                        loaded.AutoPreReorder.Positions ?? new(), StringComparer.OrdinalIgnoreCase);
                }
                foreach (var ms in loaded.ManualSnapshots)
                {
                    ms.Positions = new Dictionary<string, DesktopIconCoord>(
                        ms.Positions ?? new(), StringComparer.OrdinalIgnoreCase);
                }
                lock (_snapshotLock)
                {
                    _snapshotStore = loaded;
                }
            }
        }
        catch { }
    }

    private void SaveSnapshotStore()
    {
        try
        {
            Directory.CreateDirectory(AppConfigService.ConfigDir);
            string json;
            lock (_snapshotLock)
            {
                json = JsonSerializer.Serialize(_snapshotStore, new JsonSerializerOptions { WriteIndented = true });
            }
            string tmp = _snapshotsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _snapshotsPath, overwrite: true);
        }
        catch { }
    }

    private static DesktopLayoutSnapshot BuildSnapshotFromItems(string id, string name, List<DesktopItemInfo> items)
    {
        var map = new Dictionary<string, DesktopIconCoord>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in items)
        {
            if (string.IsNullOrWhiteSpace(it.ParsingName) || IsTransientPath(it.ParsingName)) continue;
            map[it.ParsingName] = new DesktopIconCoord { X = it.Position.X, Y = it.Position.Y };
        }
        return new DesktopLayoutSnapshot
        {
            Id = id,
            Name = name,
            CreatedUtc = DateTime.UtcNow,
            ItemCount = map.Count,
            Positions = map
        };
    }

    public (bool Success, string Message) SaveManualSnapshot(string? customName = null)
    {
        if (!NativeDesktopService.IsNativeIconsVisible())
            return (false, "桌面图标当前已隐藏，无法保存快照");
        if (!TryGetDesktopView(out _, out var fv, out _, out var sf))
            return (false, "未能连接到 Windows 原生桌面视图");

        List<DesktopItemInfo>? items = null;
        try
        {
            items = ReadDesktopItems(fv, sf);
            if (items.Count == 0)
                return (false, "桌面上当前没有可记录的图标");

            string label = string.IsNullOrWhiteSpace(customName)
                ? $"快照 {DateTime.Now:MM-dd HH:mm}"
                : customName.Trim();
            var snap = BuildSnapshotFromItems(Guid.NewGuid().ToString("N")[..8], label, items);
            lock (_snapshotLock)
            {
                _snapshotStore.ManualSnapshots.Insert(0, snap);
                if (_snapshotStore.ManualSnapshots.Count > 6)
                {
                    _snapshotStore.ManualSnapshots.RemoveRange(6, _snapshotStore.ManualSnapshots.Count - 6);
                }
            }
            SaveSnapshotStore();
            return (true, $"已保存桌面布局快照「{label}」（{snap.ItemCount} 个图标）");
        }
        catch (Exception ex)
        {
            return (false, "保存桌面快照失败: " + ex.Message);
        }
        finally
        {
            if (items != null) FreeItemPidls(items);
            ReleaseCom(sf);
            ReleaseCom(fv);
        }
    }

    public (bool Success, int RestoredCount, string Message) UndoLastReorder()
    {
        DesktopLayoutSnapshot? snap;
        lock (_snapshotLock)
        {
            snap = _snapshotStore.AutoPreReorder;
        }
        if (snap == null || snap.Positions.Count == 0)
            return (false, 0, "暂无可撤销的重排前桌面快照");
        return RestoreSnapshotInternal(snap, "撤销上次重排");
    }

    public (bool Success, int RestoredCount, string Message) RestoreManualSnapshot(string snapshotId)
    {
        DesktopLayoutSnapshot? snap;
        lock (_snapshotLock)
        {
            snap = _snapshotStore.ManualSnapshots.FirstOrDefault(s =>
                string.Equals(s.Id, snapshotId, StringComparison.OrdinalIgnoreCase));
        }
        if (snap == null || snap.Positions.Count == 0)
            return (false, 0, "未找到指定的桌面快照");
        return RestoreSnapshotInternal(snap, $"恢复「{snap.Name}」");
    }

    public bool DeleteManualSnapshot(string snapshotId)
    {
        bool removed;
        lock (_snapshotLock)
        {
            removed = _snapshotStore.ManualSnapshots.RemoveAll(s =>
                string.Equals(s.Id, snapshotId, StringComparison.OrdinalIgnoreCase)) > 0;
        }
        if (removed) SaveSnapshotStore();
        return removed;
    }

    public void ClearManualSnapshots()
    {
        lock (_snapshotLock)
        {
            _snapshotStore.ManualSnapshots.Clear();
        }
        SaveSnapshotStore();
    }

    private (bool Success, int RestoredCount, string Message) RestoreSnapshotInternal(DesktopLayoutSnapshot snap, string actionLabel)
    {
        if (!NativeDesktopService.IsNativeIconsVisible())
            return (false, 0, "桌面图标当前已隐藏，请先显示后再恢复快照");
        if (!TryGetDesktopView(out _, out var fv, out var fv2, out var sf))
            return (false, 0, "未能连接到 Windows 原生桌面视图");

        List<DesktopItemInfo>? items = null;
        try
        {
            EnsureAutoArrangeDisabled(fv2);
            items = ReadDesktopItems(fv, sf);
            if (items.Count == 0)
                return (false, 0, "桌面上当前没有图标");

            var pidls = new List<IntPtr>(items.Count);
            var points = new List<POINT>(items.Count);
            foreach (var it in items)
            {
                if (!string.IsNullOrWhiteSpace(it.ParsingName) && snap.Positions.TryGetValue(it.ParsingName, out var coord))
                {
                    pidls.Add(it.Pidl);
                    points.Add(new POINT { X = coord.X, Y = coord.Y });
                }
            }

            if (pidls.Count == 0)
                return (false, 0, "当前桌面图标与快照无匹配项");

            fv.SelectAndPositionItems((uint)pidls.Count, pidls.ToArray(), points.ToArray(), SVSI_POSITIONITEM);

            lock (_knownLock)
            {
                _knownItems.Clear();
                foreach (var it in items)
                {
                    if (!IsTransientPath(it.ParsingName))
                    {
                        _knownItems.Add(it.ParsingName);
                    }
                }
            }
            _lastObservedItemCount = items.Count;
            _snapshotInitialized = true;
            return (true, pidls.Count, $"已{actionLabel}：还原 {pidls.Count} 个图标位置");
        }
        catch (Exception ex)
        {
            return (false, 0, $"{actionLabel}失败: " + ex.Message);
        }
        finally
        {
            if (items != null) FreeItemPidls(items);
            ReleaseCom(sf);
            ReleaseCom(fv);
        }
    }

    private void WatchDesktopFolder(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            var fsw = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = false,
                InternalBufferSize = 32768,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };
            fsw.Created += (_, e) =>
            {
                if (!IsEnabled || IsTransientPath(e.FullPath)) return;
                NewItemDetected?.Invoke();
            };
            fsw.Renamed += (_, e) =>
            {
                if (!IsEnabled) return;
                // Preserve position on in-place rename (same side), while allowing temp->final downloads to auto-place
                if (!IsTransientPath(e.OldFullPath) && !IsTransientPath(e.FullPath))
                {
                    bool oldLeft = ClassifyIsLeftSide(e.OldFullPath);
                    bool newLeft = ClassifyIsLeftSide(e.FullPath);
                    bool renamedInPlace;
                    lock (_knownLock)
                    {
                        renamedInPlace = oldLeft == newLeft && _knownItems.Remove(e.OldFullPath);
                        if (renamedInPlace) _knownItems.Add(e.FullPath);
                    }
                    if (renamedInPlace)
                    {
                        return;
                    }
                }
                if (!IsTransientPath(e.FullPath))
                {
                    NewItemDetected?.Invoke();
                }
            };
            fsw.Deleted += (_, e) =>
            {
                lock (_knownLock)
                {
                    _knownItems.Remove(e.FullPath);
                }
            };
            fsw.Error += (_, _) =>
            {
                if (IsEnabled) NewItemDetected?.Invoke();
                try
                {
                    fsw.EnableRaisingEvents = false;
                    fsw.EnableRaisingEvents = true;
                }
                catch { }
            };
            _watchers.Add(fsw);
        }
        catch { }
    }

    public void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
        if (enabled && !_snapshotInitialized)
        {
            CaptureCurrentSnapshot();
        }
    }

    /// <summary>
    /// Records all currently visible desktop items without moving them.
    /// </summary>
    public void CaptureCurrentSnapshot()
    {
        if (!TryGetDesktopView(out var lv, out var fv, out _, out var sf)) return;
        var items = ReadDesktopItems(fv, sf);
        try
        {
            lock (_knownLock)
            {
                _knownItems.Clear();
                foreach (var it in items)
                {
                    if (!IsTransientPath(it.ParsingName))
                    {
                        _knownItems.Add(it.ParsingName);
                    }
                }
            }
            _lastObservedItemCount = items.Count;
            _snapshotInitialized = true;
        }
        finally
        {
            FreeItemPidls(items);
            ReleaseCom(sf);
            ReleaseCom(fv);
        }
    }

    /// <summary>
    /// Full compact reorder:
    /// - Disables Windows Auto-Arrange
    /// - Left side (System + .lnk/.url): top-to-bottom, left-to-right (oldest -> newest)
    /// - Right side (Files + Folders): top-to-bottom, right-to-left (oldest -> newest)
    /// </summary>
    public (bool Success, int LeftCount, int RightCount, string Message) ReorderAllIcons()
    {
        if (!NativeDesktopService.IsNativeIconsVisible())
        {
            return (false, 0, 0, "桌面图标当前已隐藏，请先显示后再重排");
        }

        if (!TryGetDesktopView(out var lv, out var fv, out var fv2, out var sf))
        {
            return (false, 0, 0, "未能连接到 Windows 原生桌面视图");
        }

        List<DesktopItemInfo>? items = null;
        try
        {
            EnsureAutoArrangeDisabled(fv2);
            var grid = ComputeGridMetrics(lv, fv);
            items = ReadDesktopItems(fv, sf);
            if (items.Count == 0)
            {
                lock (_knownLock) { _knownItems.Clear(); }
                _snapshotInitialized = true;
                _lastObservedItemCount = 0;
                return (true, 0, 0, "桌面上当前没有图标");
            }

            // Auto-save pre-reorder desktop layout snapshot so users can 1-click Undo anytime
            var preSnap = BuildSnapshotFromItems("__auto_pre_reorder__", "重排前自动快照", items);
            if (preSnap.Positions.Count > 0)
            {
                lock (_snapshotLock)
                {
                    _snapshotStore.AutoPreReorder = preSnap;
                }
                SaveSnapshotStore();
            }

            var leftItems = items
                .Where(x => x.IsLeftSide)
                .OrderBy(x => x.SystemRank)
                .ThenBy(x => x.SortTimestamp)
                .ThenBy(x => x.ParsingName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var rightItems = items
                .Where(x => !x.IsLeftSide)
                .OrderBy(x => x.SortTimestamp)
                .ThenBy(x => x.ParsingName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var occupied = new HashSet<(int Col, int Row)>();
            var pidls = new List<IntPtr>(items.Count);
            var points = new List<POINT>(items.Count);

            // Left side: top-to-bottom, left-to-right (col 0, 1, 2 ...)
            int leftSlot = 0;
            foreach (var it in leftItems)
            {
                var cell = AllocateSlot(grid, isLeft: true, ref leftSlot, occupied);
                occupied.Add(cell);
                pidls.Add(it.Pidl);
                points.Add(grid.CellToPoint(cell.Col, cell.Row));
            }

            // Right side: top-to-bottom, right-to-left (col totalCols-1, totalCols-2 ...)
            int rightSlot = 0;
            foreach (var it in rightItems)
            {
                var cell = AllocateSlot(grid, isLeft: false, ref rightSlot, occupied);
                occupied.Add(cell);
                pidls.Add(it.Pidl);
                points.Add(grid.CellToPoint(cell.Col, cell.Row));
            }

            fv.SelectAndPositionItems((uint)pidls.Count, pidls.ToArray(), points.ToArray(), SVSI_POSITIONITEM);

            lock (_knownLock)
            {
                _knownItems.Clear();
                foreach (var it in items)
                {
                    if (!IsTransientPath(it.ParsingName))
                    {
                        _knownItems.Add(it.ParsingName);
                    }
                }
            }
            _lastObservedItemCount = items.Count;
            _snapshotInitialized = true;

            return (true, leftItems.Count, rightItems.Count,
                $"三清归位完成：左软件 {leftItems.Count} · 右文件 {rightItems.Count}");
        }
        catch (Exception ex)
        {
            return (false, 0, 0, "重排桌面失败: " + ex.Message);
        }
        finally
        {
            if (items != null) FreeItemPidls(items);
            ReleaseCom(sf);
            ReleaseCom(fv);
        }
    }

    /// <summary>
    /// Ultra-lightweight periodic check via LVM_GETITEMCOUNT (zero COM instantiation, ~0% idle CPU).
    /// </summary>
    public bool HasItemCountChanged()
    {
        if (!IsEnabled) return false;
        var (_, _, lv) = NativeDesktopService.FindDesktopShellWindows();
        if (lv == IntPtr.Zero || !NativeDesktopService.IsNativeIconsVisible()) return false;

        int count = (int)SendMessage(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
        if (count < 0) return false;
        return count != _lastObservedItemCount;
    }

    /// <summary>
    /// Detects newly arrived desktop items and appends them strictly after the last item on their side
    /// (leaving deletion holes untouched to preserve muscle memory).
    /// </summary>
    public int ArrangeNewItemsIfAny()
    {
        if (!IsEnabled || !NativeDesktopService.IsNativeIconsVisible()) return 0;
        if (DateTime.UtcNow < _ignoreZeroCoordUntilUtc) return 0;
        if (!TryGetDesktopView(out var lv, out var fv, out var fv2, out var sf)) return 0;

        List<DesktopItemInfo>? items = null;
        try
        {
            items = ReadDesktopItems(fv, sf);
            _lastObservedItemCount = items.Count;

            if (items.Count > 2)
            {
                int zeroCount = items.Count(it => it.Position.X == 0 && it.Position.Y == 0);
                if (zeroCount >= items.Count / 2)
                {
                    return 0;
                }
            }

            if (!_snapshotInitialized)
            {
                lock (_knownLock)
                {
                    _knownItems.Clear();
                    foreach (var it in items)
                    {
                        if (!IsTransientPath(it.ParsingName))
                        {
                            _knownItems.Add(it.ParsingName);
                        }
                    }
                }
                _snapshotInitialized = true;
                return 0;
            }

            var currentNames = new HashSet<string>(items.Select(x => x.ParsingName), StringComparer.OrdinalIgnoreCase);
            HashSet<string> knownSnapshot;
            lock (_knownLock)
            {
                _knownItems.RemoveWhere(k => !currentNames.Contains(k));
                knownSnapshot = new HashSet<string>(_knownItems, StringComparer.OrdinalIgnoreCase);
            }

            var newItems = items
                .Where(x => !IsTransientPath(x.ParsingName) && !knownSnapshot.Contains(x.ParsingName))
                .OrderBy(x => x.SortTimestamp)
                .ThenBy(x => x.ParsingName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (newItems.Count == 0) return 0;

            EnsureAutoArrangeDisabled(fv2);
            var grid = ComputeGridMetrics(lv, fv);

            var occupied = new HashSet<(int Col, int Row)>();
            int maxLeftSlot = -1;
            int maxRightSlot = -1;
            int midCol = Math.Max(1, grid.TotalCols / 2);

            foreach (var it in items)
            {
                if (!knownSnapshot.Contains(it.ParsingName)) continue;
                var cell = grid.PointToCell(it.Position);
                occupied.Add(cell);

                if (it.IsLeftSide && cell.Col < midCol)
                {
                    int slot = cell.Col * grid.RowsPerCol + cell.Row;
                    if (slot > maxLeftSlot) maxLeftSlot = slot;
                }
                else if (!it.IsLeftSide && cell.Col >= midCol)
                {
                    int colFromRight = (grid.TotalCols - 1) - cell.Col;
                    int slot = colFromRight * grid.RowsPerCol + cell.Row;
                    if (slot > maxRightSlot) maxRightSlot = slot;
                }
            }

            int nextLeftSlot = maxLeftSlot + 1;
            int nextRightSlot = maxRightSlot + 1;

            var pidls = new List<IntPtr>(newItems.Count);
            var points = new List<POINT>(newItems.Count);

            foreach (var it in newItems)
            {
                var cell = it.IsLeftSide
                    ? AllocateSlot(grid, isLeft: true, ref nextLeftSlot, occupied)
                    : AllocateSlot(grid, isLeft: false, ref nextRightSlot, occupied);
                occupied.Add(cell);
                pidls.Add(it.Pidl);
                points.Add(grid.CellToPoint(cell.Col, cell.Row));
                lock (_knownLock)
                {
                    _knownItems.Add(it.ParsingName);
                }
            }

            fv.SelectAndPositionItems((uint)pidls.Count, pidls.ToArray(), points.ToArray(), SVSI_POSITIONITEM);
            return newItems.Count;
        }
        catch
        {
            return 0;
        }
        finally
        {
            if (items != null) FreeItemPidls(items);
            ReleaseCom(sf);
            ReleaseCom(fv);
        }
    }

    /// <summary>
    /// Checks whether a screen coordinate hits any currently visible native desktop icon cell.
    /// Uses official IFolderView COM coordinates (no cross-process memory injection).
    /// </summary>
    public static bool IsPointOnAnyDesktopIcon(int screenX, int screenY)
    {
        if (!NativeDesktopService.IsNativeIconsVisible()) return false;
        if (!TryGetDesktopView(out var lv, out var fv, out _, out var sf)) return false;

        try
        {
            var pt = new POINT { X = screenX, Y = screenY };
            if (!ScreenToClient(lv, ref pt)) return false;

            var sp = new POINT();
            fv.GetSpacing(ref sp);
            int sx = sp.X > 32 ? sp.X : 100;
            int sy = sp.Y > 32 ? sp.Y : 100;

            if (fv.ItemCount(SVGIO_ALLVIEW, out int count) != 0 || count <= 0) return false;

            // Explorer GetItemPosition returns top-left of icon area (typically inset ~16-24px from cell left).
            // Cover the full icon + multi-line label hitbox safely without spilling far into empty space.
            int hitLeftPad = Math.Min(26, sx / 4);
            int hitRightSpan = sx - hitLeftPad + 4;
            int hitTopPad = 6;
            int hitBottomSpan = sy - 2;

            for (int i = 0; i < count; i++)
            {
                if (fv.Item(i, out IntPtr pidl) != 0 || pidl == IntPtr.Zero) continue;
                try
                {
                    if (fv.GetItemPosition(pidl, out var iconPt) == 0)
                    {
                        if (pt.X >= iconPt.X - hitLeftPad && pt.X <= iconPt.X + hitRightSpan &&
                            pt.Y >= iconPt.Y - hitTopPad && pt.Y <= iconPt.Y + hitBottomSpan)
                        {
                            return true;
                        }
                    }
                }
                finally
                {
                    CoTaskMemFree(pidl);
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(sf);
            ReleaseCom(fv);
        }
    }

    private static (int Col, int Row) AllocateSlot(
        GridMetrics grid,
        bool isLeft,
        ref int slot,
        HashSet<(int Col, int Row)> occupied)
    {
        int maxSlots = Math.Max(1, grid.TotalCols * grid.RowsPerCol);
        for (int tries = 0; tries < maxSlots; tries++)
        {
            int colIdx = slot / grid.RowsPerCol;
            int row = slot % grid.RowsPerCol;
            int col = isLeft ? colIdx : (grid.TotalCols - 1 - colIdx);
            slot++;

            if (col < 0 || col >= grid.TotalCols)
            {
                // Wrap safely if desktop is completely packed
                col = Math.Clamp(col, 0, grid.TotalCols - 1);
            }

            if (!occupied.Contains((col, row)))
            {
                return (col, row);
            }
        }

        // Fallback: first free cell anywhere
        for (int c = 0; c < grid.TotalCols; c++)
        {
            int col = isLeft ? c : (grid.TotalCols - 1 - c);
            for (int r = 0; r < grid.RowsPerCol; r++)
            {
                if (!occupied.Contains((col, r))) return (col, r);
            }
        }
        return (isLeft ? 0 : Math.Max(0, grid.TotalCols - 1), 0);
    }

    private static GridMetrics ComputeGridMetrics(IntPtr lv, IFolderView fv)
    {
        var sp = new POINT();
        fv.GetSpacing(ref sp);
        int sx = sp.X > 32 ? sp.X : 100;
        int sy = sp.Y > 32 ? sp.Y : 100;

        int workLeft = 0, workTop = 0, workRight = 1920, workBottom = 1040;
        IntPtr mon = MonitorFromWindow(lv, MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            var tl = new POINT { X = mi.rcWork.Left, Y = mi.rcWork.Top };
            var br = new POINT { X = mi.rcWork.Right, Y = mi.rcWork.Bottom };
            if (ScreenToClient(lv, ref tl) && ScreenToClient(lv, ref br) && br.X > tl.X && br.Y > tl.Y)
            {
                workLeft = tl.X;
                workTop = tl.Y;
                workRight = br.X;
                workBottom = br.Y;
            }
        }
        else if (GetClientRect(lv, out var cr) && cr.Right > cr.Left && cr.Bottom > cr.Top)
        {
            workLeft = cr.Left;
            workTop = cr.Top;
            workRight = cr.Right;
            workBottom = cr.Bottom;
        }

        int usableW = Math.Max(sx * 2, workRight - workLeft);
        int usableH = Math.Max(sy, workBottom - workTop);
        int totalCols = Math.Max(2, usableW / sx);
        int rowsPerCol = Math.Max(1, (usableH - 4) / sy);

        // Center leftover horizontal slack symmetrically so leftmost & rightmost columns have balanced outer margins
        int slackX = Math.Max(0, usableW - totalCols * sx);
        int padX = Math.Min(21, Math.Max(4, slackX / 2));
        int padY = 4;

        return new GridMetrics
        {
            WorkLeft = workLeft,
            WorkTop = workTop,
            WorkRight = workRight,
            WorkBottom = workBottom,
            SpacingX = sx,
            SpacingY = sy,
            TotalCols = totalCols,
            RowsPerCol = rowsPerCol,
            PadX = padX,
            PadY = padY
        };
    }

    private static void EnsureAutoArrangeDisabled(IFolderView2? fv2)
    {
        if (fv2 == null) return;
        try
        {
            if (fv2.GetCurrentFolderFlags(out uint flags) == 0 && (flags & FWF_AUTOARRANGE) != 0)
            {
                fv2.SetCurrentFolderFlags(FWF_AUTOARRANGE, 0);
            }
        }
        catch { }
    }

    private static List<DesktopItemInfo> ReadDesktopItems(IFolderView fv, IShellFolder sf)
    {
        var list = new List<DesktopItemInfo>();
        if (fv.ItemCount(SVGIO_ALLVIEW, out int count) != 0 || count <= 0) return list;

        var buf = new StringBuilder(1024);
        for (int i = 0; i < count; i++)
        {
            if (fv.Item(i, out IntPtr pidl) != 0 || pidl == IntPtr.Zero) continue;

            buf.Clear();
            string parsingName = string.Empty;
            if (sf.GetDisplayNameOf(pidl, SHGDN_FORPARSING, out var sr) == 0)
            {
                StrRetToBuf(ref sr, pidl, buf, buf.Capacity);
                parsingName = buf.ToString();
            }

            fv.GetItemPosition(pidl, out var pos);
            int sysRank = GetSystemRank(parsingName);
            bool isLeft = sysRank < 10 || ClassifyIsLeftSide(parsingName);

            list.Add(new DesktopItemInfo
            {
                Pidl = pidl,
                ParsingName = parsingName,
                Position = pos,
                IsLeftSide = isLeft,
                SystemRank = sysRank,
                SortTimestamp = ResolveSortTimestamp(parsingName)
            });
        }
        return list;
    }

    private static int GetSystemRank(string parsingName)
    {
        if (string.IsNullOrWhiteSpace(parsingName)) return 10;
        if (!parsingName.StartsWith("::", StringComparison.Ordinal)) return 10;
        if (parsingName.Contains("20D04FE0-3AEA-1069-A2D8-08002B30309D", StringComparison.OrdinalIgnoreCase)) return 0; // This PC
        if (parsingName.Contains("645FF040-5081-101B-9F08-00AA002F954E", StringComparison.OrdinalIgnoreCase)) return 1; // Recycle Bin
        return 2; // Other shell namespace icons (User Files, Network, Control Panel)
    }

    public static bool ClassifyIsLeftSide(string parsingName)
    {
        if (string.IsNullOrWhiteSpace(parsingName)) return false;
        if (parsingName.StartsWith("::", StringComparison.Ordinal)) return true;
        string ext = Path.GetExtension(parsingName);
        return !string.IsNullOrEmpty(ext) && LeftExtensions.Contains(ext);
    }

    private static bool IsTransientPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string name = Path.GetFileName(path);
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("~$", StringComparison.Ordinal)) return true;
        string ext = Path.GetExtension(name);
        return !string.IsNullOrEmpty(ext) && TransientExtensions.Contains(ext);
    }

    private static DateTime ResolveSortTimestamp(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("::", StringComparison.Ordinal))
            return DateTime.MinValue;
        try
        {
            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                // Max(CreationTime, LastWriteTime): newly downloaded/copied files have fresh CreationTime,
                // newly edited files have fresh LastWriteTime, untouched old files remain oldest.
                return fi.CreationTime > fi.LastWriteTime ? fi.CreationTime : fi.LastWriteTime;
            }
            if (Directory.Exists(path))
            {
                var di = new DirectoryInfo(path);
                return di.CreationTime > di.LastWriteTime ? di.CreationTime : di.LastWriteTime;
            }
        }
        catch { }
        return DateTime.MinValue;
    }

    private static bool TryGetDesktopView(
        out IntPtr lv,
        out IFolderView fv,
        out IFolderView2? fv2,
        out IShellFolder sf)
    {
        lv = IntPtr.Zero;
        fv = null!;
        fv2 = null;
        sf = null!;

        try
        {
            var (_, _, listView) = NativeDesktopService.FindDesktopShellWindows();
            if (listView == IntPtr.Zero) return false;

            var swType = Type.GetTypeFromCLSID(ClsidShellWindows);
            if (swType == null) return false;
            var sw = (IShellWindows)Activator.CreateInstance(swType)!;
            try
            {
                object loc = 0, root = Type.Missing;
                var disp = sw.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
                if (disp == null) return false;
                try
                {
                    var sp = (IServiceProvider)disp;
                    var sid = SidSTopLevelBrowser;
                    var iidSb = IidIShellBrowser;
                    if (sp.QueryService(ref sid, ref iidSb, out var sbObj) != 0 || sbObj == null) return false;
                    try
                    {
                        ((IShellBrowser)sbObj).QueryActiveShellView(out var svObj);
                        if (svObj == null) return false;

                        var folderView = svObj as IFolderView;
                        if (folderView == null)
                        {
                            ReleaseCom(svObj);
                            return false;
                        }

                        var iidSf = IidIShellFolder;
                        if (folderView.GetFolder(ref iidSf, out var sfObj) != 0 || sfObj == null)
                        {
                            ReleaseCom(folderView);
                            return false;
                        }

                        lv = listView;
                        fv = folderView;
                        fv2 = svObj as IFolderView2;
                        sf = (IShellFolder)sfObj;
                        return true;
                    }
                    finally
                    {
                        ReleaseCom(sbObj);
                    }
                }
                finally
                {
                    ReleaseCom(disp);
                }
            }
            finally
            {
                ReleaseCom(sw);
            }
        }
        catch
        {
            return false;
        }
    }

    private static void FreeItemPidls(List<DesktopItemInfo> items)
    {
        foreach (var it in items)
        {
            if (it.Pidl != IntPtr.Zero)
            {
                CoTaskMemFree(it.Pidl);
                it.Pidl = IntPtr.Zero;
            }
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { }
        }
    }

    public void Dispose()
    {
        foreach (var w in _watchers)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.Dispose();
            }
            catch { }
        }
        _watchers.Clear();
    }
}
