using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace DeskWorkbench.Services;

/// <summary>
/// Pins WPF windows cleanly onto the Win11 26H2 desktop wallpaper layer (surviving Win+D / Show Desktop),
/// excludes them from Alt+Tab/Taskbar, listens to Explorer restarts (TaskbarCreated) for self-healing,
/// and supports global Peek hotkey summoning + optional blank-desktop double-click clean-screen toggle.
/// </summary>
public class DesktopWindowHelper : IDisposable
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private const int WM_HOTKEY = 0x0312;
    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int HOTKEY_ID = 0x5742; // "WB"
    private const int REORDER_HOTKEY_ID = 0x5743; // "WC"
    private const int SEARCH_HOTKEY_ID = 0x5744; // "WS"

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_OEM_3 = 0xC0; // ~ / `
    private const uint VK_SPACE = 0x20;
    private const uint VK_D = 0x44;
    private const uint VK_F = 0x46;
    private const uint VK_R = 0x52;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOOWNERZORDER = 0x0200;

    private const int WH_MOUSE_LL = 14;
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const uint VK_LCONTROL = 0xA2;
    private const uint VK_RCONTROL = 0xA3;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int VK_LBUTTON = 0x01;

    private static readonly IntPtr HWND_BOTTOM = new(1);
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    private static readonly uint PeekBroadcastMsg = RegisterWindowMessage("DeskWorkbench_TogglePeek_Message_v2");
    private static readonly uint GracefulExitBroadcastMsg = RegisterWindowMessage("DeskWorkbench_GracefulExit_Message_v3");
    private static readonly uint TaskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
    private static readonly uint BlankDesktopDblClickMsg = RegisterWindowMessage("DeskWorkbench_BlankDesktopDblClick_v2");
    private static readonly uint DoubleCtrlQuickSearchMsg = RegisterWindowMessage("DeskWorkbench_DoubleCtrlQuickSearch_v1");

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT pt);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private readonly Window _window;
    private readonly bool _registerHotkey;
    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _hotkeyRegistered;
    private bool _reorderHotkeyRegistered;
    private bool _searchHotkeyRegistered;
    private bool _searchHotkeyEnabled = true;

    private bool _blankDblClickEnabled;
    private bool _isSessionLocked;
    private IntPtr _foregroundEventHook;
    private WinEventDelegate? _winEventProc;
    private IntPtr _mouseHook;
    private LowLevelMouseProc? _mouseProc;
    private bool _doubleCtrlEnabled;
    private IntPtr _kbHook;
    private LowLevelKeyboardProc? _kbProc;
    private bool _ctrlHeld;
    private bool _ctrlDownAlone;
    private long _ctrlDownTick;
    private long _lastPureCtrlTapTick;
    private uint _lastDesktopClickTime;
    private POINT _lastDesktopClickPt;
    private readonly StringBuilder _clsBuf = new(64);
    private IntPtr _cachedDesktopHost;
    private IntPtr _cachedDesktopDefView;
    private IntPtr _cachedDesktopListView;
    private long _lastDesktopCacheTick;

    public IntPtr Handle => _hwnd;
    public bool IsPeeking { get; private set; }
    public string ActiveHotkeyLabel { get; private set; } = "Alt + ~";
    public string ReorderHotkeyLabel { get; private set; } = "Ctrl + Alt + R";
    public string SearchHotkeyLabel { get; private set; } = "Alt + Space";

    public event Action? PeekToggleRequested;
    public event Action? ReorderDesktopRequested;
    public event Action? QuickSearchRequested;
    public event Action? GracefulExitRequested;
    public event Action? ExplorerRestarted;
    public event Action<int, int>? BlankDesktopDoubleClicked;

    public DesktopWindowHelper(Window window, bool registerHotkey = true)
    {
        _window = window;
        _registerHotkey = registerHotkey;
    }

    public static void BroadcastPeekMessage()
    {
        if (PeekBroadcastMsg != 0)
        {
            PostMessage(HWND_BROADCAST, PeekBroadcastMsg, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public static void BroadcastGracefulExitMessage()
    {
        if (GracefulExitBroadcastMsg != 0)
        {
            PostMessage(HWND_BROADCAST, GracefulExitBroadcastMsg, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Attach(bool showOnAttach = true, bool enableSearchHotkey = true)
    {
        _searchHotkeyEnabled = enableSearchHotkey;
        var helper = new WindowInteropHelper(_window);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        var style = GetWindowLongPtr64(_hwnd, GWL_STYLE).ToInt64();
        style &= ~(WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        SetWindowLongPtr64(_hwnd, GWL_STYLE, new IntPtr(style));

        var exStyle = GetWindowLongPtr64(_hwnd, GWL_EXSTYLE).ToInt64();
        exStyle = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr64(_hwnd, GWL_EXSTYLE, new IntPtr(exStyle));

        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        if (_registerHotkey)
        {
            if (RegisterHotKey(_hwnd, HOTKEY_ID, MOD_ALT | MOD_NOREPEAT, VK_OEM_3))
            {
                _hotkeyRegistered = true;
                ActiveHotkeyLabel = "Alt + ~";
            }
            else if (RegisterHotKey(_hwnd, HOTKEY_ID, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_D))
            {
                _hotkeyRegistered = true;
                ActiveHotkeyLabel = "Ctrl+Alt+D";
            }
            else
            {
                ActiveHotkeyLabel = "托盘呼出";
            }

            if (RegisterHotKey(_hwnd, REORDER_HOTKEY_ID, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_R))
            {
                _reorderHotkeyRegistered = true;
                ReorderHotkeyLabel = "Ctrl + Alt + R";
            }
            else if (RegisterHotKey(_hwnd, REORDER_HOTKEY_ID, MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, VK_R))
            {
                _reorderHotkeyRegistered = true;
                ReorderHotkeyLabel = "Alt + Shift + R";
            }
            else
            {
                ReorderHotkeyLabel = "托盘菜单";
            }

            ApplyQuickSearchHotkeyState();
        }

        if (showOnAttach)
        {
            SetDesktopLayerMode(showWindow: true);
        }
        RefreshDesktopShellCache();
    }

    public void SetQuickSearchHotkeyEnabled(bool enable)
    {
        _searchHotkeyEnabled = enable;
        ApplyQuickSearchHotkeyState();
    }

    public void SetDoubleCtrlQuickSearchEnabled(bool enable)
    {
        _doubleCtrlEnabled = enable;
        if (enable && _registerHotkey && _hwnd != IntPtr.Zero)
        {
            if (_kbHook == IntPtr.Zero)
            {
                _kbProc = LowLevelKeyboardCallback;
                _kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, _kbProc, GetModuleHandle(null), 0);
            }
        }
        else
        {
            DetachKeyboardHook();
        }
    }

    private void DetachKeyboardHook()
    {
        _ctrlHeld = false;
        _ctrlDownAlone = false;
        _lastPureCtrlTapTick = 0;
        if (_kbHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_kbHook);
            _kbHook = IntPtr.Zero;
        }
        _kbProc = null;
    }

    private IntPtr LowLevelKeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _doubleCtrlEnabled && !_isSessionLocked)
        {
            try
            {
                int msg = wParam.ToInt32();
                uint vk = (uint)Marshal.ReadInt32(lParam);
                bool isCtrl = vk is VK_LCONTROL or VK_RCONTROL;
                bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool isUp = msg is WM_KEYUP or WM_SYSKEYUP;

                if (isCtrl && isDown)
                {
                    if (!_ctrlHeld)
                    {
                        _ctrlHeld = true;
                        _ctrlDownAlone = true;
                        _ctrlDownTick = Environment.TickCount64;
                    }
                }
                else if (isCtrl && isUp)
                {
                    long now = Environment.TickCount64;
                    if (_ctrlHeld && _ctrlDownAlone && (now - _ctrlDownTick) <= 280)
                    {
                        if (_lastPureCtrlTapTick != 0 && (now - _lastPureCtrlTapTick) <= 360)
                        {
                            _lastPureCtrlTapTick = 0;
                            if (_hwnd != IntPtr.Zero && DoubleCtrlQuickSearchMsg != 0)
                            {
                                PostMessage(_hwnd, DoubleCtrlQuickSearchMsg, IntPtr.Zero, IntPtr.Zero);
                            }
                        }
                        else
                        {
                            _lastPureCtrlTapTick = now;
                        }
                    }
                    else
                    {
                        _lastPureCtrlTapTick = 0;
                    }
                    _ctrlHeld = false;
                    _ctrlDownAlone = false;
                }
                else if (isDown)
                {
                    // Any other key pressed (e.g. Ctrl+C/V/S) invalidates pure Ctrl tap
                    _ctrlDownAlone = false;
                    _lastPureCtrlTapTick = 0;
                }
            }
            catch { }
        }
        return CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private void ApplyQuickSearchHotkeyState()
    {
        if (!_registerHotkey || _hwnd == IntPtr.Zero) return;

        if (_searchHotkeyRegistered)
        {
            UnregisterHotKey(_hwnd, SEARCH_HOTKEY_ID);
            _searchHotkeyRegistered = false;
        }

        if (!_searchHotkeyEnabled)
        {
            SearchHotkeyLabel = "仅托盘呼出";
            return;
        }

        if (RegisterHotKey(_hwnd, SEARCH_HOTKEY_ID, MOD_ALT | MOD_NOREPEAT, VK_SPACE))
        {
            _searchHotkeyRegistered = true;
            SearchHotkeyLabel = "Alt + Space";
        }
        else if (RegisterHotKey(_hwnd, SEARCH_HOTKEY_ID, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_F))
        {
            _searchHotkeyRegistered = true;
            SearchHotkeyLabel = "Ctrl + Alt + F";
        }
        else
        {
            SearchHotkeyLabel = "仅托盘呼出";
        }
    }

    public void RefreshDesktopShellCache()
    {
        var (host, defView, listView) = NativeDesktopService.FindDesktopShellWindows();
        _cachedDesktopHost = host;
        _cachedDesktopDefView = defView;
        _cachedDesktopListView = listView;
        _lastDesktopCacheTick = Environment.TickCount64;
    }

    public void SetBlankDesktopDoubleClickEnabled(bool enable)
    {
        _blankDblClickEnabled = enable;
        if (enable && _hwnd != IntPtr.Zero)
        {
            if (_foregroundEventHook == IntPtr.Zero)
            {
                _winEventProc = ForegroundChangedCallback;
                _foregroundEventHook = SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND,
                    EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _winEventProc,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            }

            if (!_isSessionLocked && IsRealDesktopHit(GetForegroundWindow()))
            {
                AttachMouseHook();
            }
            else
            {
                DetachMouseHook();
            }
        }
        else
        {
            DetachMouseHook();
            if (_foregroundEventHook != IntPtr.Zero)
            {
                UnhookWinEvent(_foregroundEventHook);
                _foregroundEventHook = IntPtr.Zero;
            }
            _winEventProc = null;
        }
    }

    public void SetSessionLocked(bool locked)
    {
        _isSessionLocked = locked;
        if (locked)
        {
            DetachMouseHook();
        }
        else if (_blankDblClickEnabled && IsRealDesktopHit(GetForegroundWindow()))
        {
            AttachMouseHook();
        }
    }

    private void AttachMouseHook()
    {
        if (_mouseHook != IntPtr.Zero || _hwnd == IntPtr.Zero || _isSessionLocked) return;
        _mouseProc ??= MouseHookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = GetModuleHandle(curModule?.ModuleName);
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
    }

    private void DetachMouseHook()
    {
        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _mouseProc = null;
        _lastDesktopClickTime = 0;
    }

    private void ForegroundChangedCallback(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (!_blankDblClickEnabled || _isSessionLocked)
        {
            DetachMouseHook();
            return;
        }

        try
        {
            if (IsRealDesktopHit(hwnd))
            {
                AttachMouseHook();
                // Seed click-1 when user just clicked exposed blank desktop from another app window
                if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 && GetCursorPos(out var pt))
                {
                    IntPtr hit = WindowFromPoint(pt);
                    if (hit != IntPtr.Zero && IsRealDesktopHit(hit))
                    {
                        _lastDesktopClickTime = (uint)Environment.TickCount;
                        _lastDesktopClickPt = pt;
                    }
                }
            }
            else
            {
                DetachMouseHook();
            }
        }
        catch { }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam.ToInt32() == WM_LBUTTONDOWN)
        {
            try
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                IntPtr hit = WindowFromPoint(info.pt);
                if (hit != IntPtr.Zero && IsRealDesktopHit(hit))
                {
                    uint now = info.time;
                    uint maxDbl = Math.Clamp(GetDoubleClickTime(), 200u, 700u);
                    int dx = Math.Abs(info.pt.X - _lastDesktopClickPt.X);
                    int dy = Math.Abs(info.pt.Y - _lastDesktopClickPt.Y);

                    if (_lastDesktopClickTime != 0 && (now - _lastDesktopClickTime) <= maxDbl && dx <= 6 && dy <= 6)
                    {
                        _lastDesktopClickTime = 0;
                        if (_hwnd != IntPtr.Zero && BlankDesktopDblClickMsg != 0)
                        {
                            PostMessage(_hwnd, BlankDesktopDblClickMsg, new IntPtr(info.pt.X), new IntPtr(info.pt.Y));
                        }
                    }
                    else
                    {
                        _lastDesktopClickTime = now;
                        _lastDesktopClickPt = info.pt;
                    }
                }
                else
                {
                    _lastDesktopClickTime = 0;
                }
            }
            catch { }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private bool IsRealDesktopHit(IntPtr hit)
    {
        if (_cachedDesktopListView == IntPtr.Zero ||
            !IsWindow(_cachedDesktopListView) ||
            (Environment.TickCount64 - _lastDesktopCacheTick) > 30_000)
        {
            RefreshDesktopShellCache();
        }

        if (hit == _cachedDesktopListView || hit == _cachedDesktopDefView || hit == _cachedDesktopHost)
        {
            return true;
        }

        _clsBuf.Clear();
        GetClassName(hit, _clsBuf, _clsBuf.Capacity);
        string cls = _clsBuf.ToString();
        return cls == "Progman";
    }

    public void SetDesktopLayerMode(bool showWindow = false)
    {
        IsPeeking = false;
        if (_hwnd == IntPtr.Zero) return;

        _window.Topmost = false;
        var (desktopHost, _, _) = NativeDesktopService.FindDesktopShellWindows();
        if (desktopHost != IntPtr.Zero)
        {
            SetWindowLongPtr64(_hwnd, GWLP_HWNDPARENT, desktopHost);
        }

        uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
        if (showWindow && _window.IsVisible)
        {
            flags |= SWP_SHOWWINDOW;
        }
        SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, flags);
    }

    public void ResetPeekFlagWithoutShow()
    {
        IsPeeking = false;
        if (_hwnd == IntPtr.Zero) return;
        _window.Topmost = false;
        var (desktopHost, _, _) = NativeDesktopService.FindDesktopShellWindows();
        if (desktopHost != IntPtr.Zero)
        {
            SetWindowLongPtr64(_hwnd, GWLP_HWNDPARENT, desktopHost);
        }
    }

    /// <summary>
    /// Temporarily floats an edge-docked drawer above normal apps (browser/chat/editor) when hovered,
    /// without stealing keyboard focus from the user's active window.
    /// </summary>
    public void SetHoverTopmostMode()
    {
        IsPeeking = true;
        if (_hwnd == IntPtr.Zero) return;

        SetWindowLongPtr64(_hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        _window.Topmost = false;
        _window.Topmost = true;
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_FRAMECHANGED);
    }

    public void EnsureTopmostIfPeeking()
    {
        if (!IsPeeking || _hwnd == IntPtr.Zero) return;
        SetWindowLongPtr64(_hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    public void SetPeekTopmostMode()
    {
        IsPeeking = true;
        if (_hwnd == IntPtr.Zero) return;

        SetWindowLongPtr64(_hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        _window.Topmost = true;
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        SetForegroundWindow(_hwnd);
        _window.Activate();
    }

    public void EnsureDesktopBottom()
    {
        if (!IsPeeking && _hwnd != IntPtr.Zero)
        {
            SetWindowPos(_hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_registerHotkey && msg == WM_HOTKEY)
        {
            int hkId = wParam.ToInt32();
            if (hkId == HOTKEY_ID)
            {
                PeekToggleRequested?.Invoke();
                handled = true;
                return IntPtr.Zero;
            }
            if (hkId == REORDER_HOTKEY_ID)
            {
                ReorderDesktopRequested?.Invoke();
                handled = true;
                return IntPtr.Zero;
            }
            if (hkId == SEARCH_HOTKEY_ID)
            {
                QuickSearchRequested?.Invoke();
                handled = true;
                return IntPtr.Zero;
            }
        }

        if (_registerHotkey && PeekBroadcastMsg != 0 && (uint)msg == PeekBroadcastMsg)
        {
            PeekToggleRequested?.Invoke();
            handled = true;
            return IntPtr.Zero;
        }

        if (_registerHotkey && GracefulExitBroadcastMsg != 0 && (uint)msg == GracefulExitBroadcastMsg)
        {
            GracefulExitRequested?.Invoke();
            handled = true;
            return IntPtr.Zero;
        }

        if (TaskbarCreatedMsg != 0 && (uint)msg == TaskbarCreatedMsg)
        {
            NativeDesktopService.InvalidateDesktopShellCache();
            RefreshDesktopShellCache();
            ExplorerRestarted?.Invoke();
            return IntPtr.Zero;
        }

        if (BlankDesktopDblClickMsg != 0 && (uint)msg == BlankDesktopDblClickMsg)
        {
            BlankDesktopDoubleClicked?.Invoke(wParam.ToInt32(), lParam.ToInt32());
            handled = true;
            return IntPtr.Zero;
        }

        if (_registerHotkey && DoubleCtrlQuickSearchMsg != 0 && (uint)msg == DoubleCtrlQuickSearchMsg)
        {
            QuickSearchRequested?.Invoke();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_WINDOWPOSCHANGING && !IsPeeking)
        {
            var wp = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            wp.hwndInsertAfter = HWND_BOTTOM;
            Marshal.StructureToPtr(wp, lParam, false);
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        SetBlankDesktopDoubleClickEnabled(false);
        DetachKeyboardHook();
        if (_hotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, HOTKEY_ID);
            _hotkeyRegistered = false;
        }
        if (_reorderHotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, REORDER_HOTKEY_ID);
            _reorderHotkeyRegistered = false;
        }
        if (_searchHotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, SEARCH_HOTKEY_ID);
            _searchHotkeyRegistered = false;
        }
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
