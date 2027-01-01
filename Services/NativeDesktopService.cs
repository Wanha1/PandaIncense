using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeskWorkbench.Services;

/// <summary>
/// Manages reversible PecoFence-style hiding/restoring of native Windows desktop icons,
/// wallpaper setting, Recycle Bin queries, and Medium-integrity non-elevated relaunch.
/// </summary>
public static class NativeDesktopService
{
    private const uint WM_COMMAND = 0x0111;
    private static readonly IntPtr IDM_TOGGLE_DESKTOP_ICONS = new(0x7402);

    private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_BACKGROUND = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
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

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(out IntPtr phwnd);
        void ContextSensitiveHelp(bool fEnterMode);
        void TranslateAccelerator(IntPtr lpmsg);
        void EnableModeless(bool fEnable);
        void UIActivate(uint uState);
        void Refresh();
        void CreateViewWindow();
        void DestroyViewWindow();
        void GetCurrentInfo();
        void AddPropertySheetPages();
        void SaveViewState();
        void SelectItem();
        void GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string pvParam, uint fWinIni);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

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

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT_PT
    {
        public int X, Y;
    }

    private const uint GA_ROOT = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT_PT pt);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    [ThreadStatic]
    private static System.Text.StringBuilder? _clsBuf;

    private static readonly object _shellCacheLock = new();
    private static IntPtr _cachedHost;
    private static IntPtr _cachedDefView;
    private static IntPtr _cachedListView;
    private static long _desktopCacheTick;

    private static readonly string HiddenFlagPath = Path.Combine(AppConfigService.ConfigDir, "native_icons_hidden.flag");

    public static bool HiddenByUs { get; private set; }

    public static void InvalidateDesktopShellCache()
    {
        lock (_shellCacheLock)
        {
            _cachedHost = IntPtr.Zero;
            _cachedDefView = IntPtr.Zero;
            _cachedListView = IntPtr.Zero;
            _desktopCacheTick = 0;
        }
    }

    public static void TrimProcessWorkingSet()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(proc.Handle, new IntPtr(-1), new IntPtr(-1));
        }
        catch { }
    }

    private static bool HasHiddenFlag()
    {
        try { return File.Exists(HiddenFlagPath); }
        catch { return false; }
    }

    private static void SetHiddenFlag(bool hidden)
    {
        try
        {
            if (hidden)
            {
                Directory.CreateDirectory(AppConfigService.ConfigDir);
                File.WriteAllText(HiddenFlagPath, DateTime.UtcNow.ToString("O"));
            }
            else if (File.Exists(HiddenFlagPath))
            {
                File.Delete(HiddenFlagPath);
            }
        }
        catch { }
    }

    public static bool IsForegroundWindowFullscreen()
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || !IsWindowVisible(fg)) return false;

            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;

            var cls = _clsBuf ??= new System.Text.StringBuilder(64);
            cls.Clear();
            GetClassName(fg, cls, cls.Capacity);
            string clsName = cls.ToString();
            if (clsName is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return false;

            if (!GetWindowRect(fg, out var wr)) return false;
            IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero) return false;

            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref mi)) return false;

            int mw = mi.rcMonitor.Right - mi.rcMonitor.Left;
            int mh = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
            if (mw <= 0 || mh <= 0) return false;

            bool coversFullMonitor =
                wr.Left <= mi.rcMonitor.Left + 2 &&
                wr.Top <= mi.rcMonitor.Top + 2 &&
                wr.Right >= mi.rcMonitor.Right - 2 &&
                wr.Bottom >= mi.rcMonitor.Bottom - 2;
            return coversFullMonitor;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Returns true only when the screen pixel belongs to the Windows desktop wallpaper layer
    /// or to our own drawer window (so maximized Chrome/Edge/Word tabs never trigger hidden drawer unrolls behind them).
    /// </summary>
    public static bool IsPointOnDesktopOrWindow(int screenX, int screenY, IntPtr ownHwnd)
    {
        try
        {
            IntPtr hit = WindowFromPoint(new POINT_PT { X = screenX, Y = screenY });
            if (hit == IntPtr.Zero) return true;
            if (ownHwnd != IntPtr.Zero && (hit == ownHwnd || GetAncestor(hit, GA_ROOT) == ownHwnd))
                return true;

            var (host, defView, listView) = FindDesktopShellWindows();
            if (hit == listView || hit == defView || hit == host)
                return true;

            var cls = _clsBuf ??= new System.Text.StringBuilder(64);
            cls.Clear();
            GetClassName(hit, cls, cls.Capacity);
            string clsName = cls.ToString();
            return clsName is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32";
        }
        catch
        {
            return true;
        }
    }

    public static (IntPtr Host, IntPtr DefView, IntPtr ListView) FindDesktopShellWindows()
    {
        long now = Environment.TickCount64;
        lock (_shellCacheLock)
        {
            if (_cachedListView != IntPtr.Zero &&
                _cachedDefView != IntPtr.Zero &&
                (now - _desktopCacheTick) < 15_000 &&
                IsWindow(_cachedListView) &&
                IsWindow(_cachedDefView))
            {
                return (_cachedHost, _cachedDefView, _cachedListView);
            }
        }

        IntPtr progman = FindWindow("Progman", null);
        IntPtr defView = progman != IntPtr.Zero
            ? FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null)
            : IntPtr.Zero;

        IntPtr host = progman;
        if (defView == IntPtr.Zero)
        {
            IntPtr worker = IntPtr.Zero;
            while ((worker = FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
            {
                defView = FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero)
                {
                    host = worker;
                    break;
                }
            }
        }

        IntPtr listView = defView != IntPtr.Zero
            ? FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView")
            : IntPtr.Zero;

        lock (_shellCacheLock)
        {
            _cachedHost = host;
            _cachedDefView = defView;
            _cachedListView = listView;
            _desktopCacheTick = now;
        }

        return (host, defView, listView);
    }

    public static bool IsNativeIconsVisible()
    {
        var (_, _, lv) = FindDesktopShellWindows();
        return lv != IntPtr.Zero && IsWindowVisible(lv);
    }

    public static bool HideNativeIcons()
    {
        try
        {
            var (_, defView, lv) = FindDesktopShellWindows();
            if (defView == IntPtr.Zero || lv == IntPtr.Zero) return false;
            if (IsWindowVisible(lv))
            {
                SendMessage(defView, WM_COMMAND, IDM_TOGGLE_DESKTOP_ICONS, IntPtr.Zero);
            }
            // Always claim ownership when Takeover hides (or inherits already-hidden desktop from a prior killed run)
            // so exiting DeskWorkbench reliably restores native desktop icons instead of leaving a blank desktop.
            if (!IsWindowVisible(lv))
            {
                HiddenByUs = true;
                SetHiddenFlag(true);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool RestoreNativeIcons(bool force = false)
    {
        try
        {
            if (!force && !HiddenByUs && !HasHiddenFlag()) return true;
            var (_, defView, lv) = FindDesktopShellWindows();
            if (defView == IntPtr.Zero || lv == IntPtr.Zero)
            {
                HiddenByUs = false;
                SetHiddenFlag(false);
                return false;
            }
            if (!IsWindowVisible(lv))
            {
                SendMessage(defView, WM_COMMAND, IDM_TOGGLE_DESKTOP_ICONS, IntPtr.Zero);
                if (!IsWindowVisible(lv))
                {
                    System.Threading.Thread.Sleep(60);
                    if (!IsWindowVisible(lv))
                    {
                        SendMessage(defView, WM_COMMAND, IDM_TOGGLE_DESKTOP_ICONS, IntPtr.Zero);
                    }
                }
            }
            HiddenByUs = false;
            SetHiddenFlag(false);
            return IsWindowVisible(lv);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetDesktopWallpaper(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true);
            if (key != null)
            {
                key.SetValue("WallpaperStyle", "10");
                key.SetValue("TileWallpaper", "0");
            }
        }
        catch { }

        return SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, imagePath, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
    }

    public static string? GetCurrentDesktopWallpaper()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", false);
            return key?.GetValue("WallPaper") as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsBingWallpaperAppRunning()
    {
        try
        {
            return Process.GetProcesses().Any(p =>
            {
                try { return p.ProcessName.Contains("BingWallpaper", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
        }
        catch
        {
            return false;
        }
    }

    public static bool LaunchNonElevatedViaExplorer(string exePath, string arguments = "")
    {
        try
        {
            var swType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
            if (swType == null) return false;
            var sw = (IShellWindows)Activator.CreateInstance(swType)!;
            object loc = 0, root = Type.Missing;
            var disp = sw.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
            if (disp == null) return false;

            var sp = (IServiceProvider)disp;
            var sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iidSb = new Guid("000214E2-0000-0000-C000-000000000046");
            sp.QueryService(ref sid, ref iidSb, out var sbObj);
            ((IShellBrowser)sbObj).QueryActiveShellView(out var svObj);

            var iidDisp = new Guid("00020400-0000-0000-C000-000000000046");
            ((IShellView)svObj).GetItemObject(SVGIO_BACKGROUND, ref iidDisp, out var folderViewDual);
            var shellApp = folderViewDual.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, folderViewDual, null);
            if (shellApp == null) return false;

            var workDir = Path.GetDirectoryName(exePath) ?? "";
            shellApp.GetType().InvokeMember(
                "ShellExecute",
                BindingFlags.InvokeMethod,
                null,
                shellApp,
                new object[] { exePath, arguments, workDir, "open", 1 });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRecycleBinEmpty()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0)
            {
                return info.i64NumItems == 0;
            }
        }
        catch { }
        return true;
    }

    public static void EmptyRecycleBin(IntPtr ownerHwnd)
    {
        try { SHEmptyRecycleBin(ownerHwnd, null, 0); }
        catch { }
    }

    public static void OpenThisPC()
    {
        Process.Start(new ProcessStartInfo("explorer.exe", "shell:MyComputerFolder") { UseShellExecute = true });
    }

    public static void OpenRecycleBin()
    {
        Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true });
    }

    public static void LaunchAsAdmin(string path)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
            Verb = "runas"
        });
    }

    public static void ShowProperties(string path, IntPtr ownerHwnd)
    {
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_INVOKEIDLIST,
            hwnd = ownerHwnd,
            lpVerb = "properties",
            lpFile = path,
            nShow = 5
        };
        ShellExecuteEx(ref info);
    }

    public static string? FindQuickLookExecutable()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "QuickLook", "QuickLook.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskWorkbench", "Plugins", "QuickLook", "QuickLook.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "QuickLook.exe"),
            @"C:\Program Files\QuickLook\QuickLook.exe",
            @"C:\Program Files (x86)\QuickLook\QuickLook.exe"
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }
}
