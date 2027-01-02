using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace DeskWorkbench.Services;

/// <summary>
/// Keeps lightweight uninitialized Office/Shell IPreviewHandler COM server anchors warm on a dedicated
/// background STA thread (zero user files opened -> zero file locks), cutting Excel/PPT/Word native
/// preview cold-start from ~1,400ms down to ~150-230ms without blocking WPF's UI thread.
/// Anchors auto-release after 90 seconds of inactivity so idle RAM returns to zero.
/// </summary>
internal static class ShellPreviewAnchorPool
{
    private const int IdleTimeoutMs = 90_000;
    private static readonly object PoolLock = new();
    private static readonly Dictionary<Guid, (object Anchor, long LastUsedTick)> Anchors = new();
    private static readonly HashSet<Guid> InFlightWarmups = new();
    private static BlockingCollection<Action>? _staQueue;
    private static Thread? _staThread;
    private static System.Threading.Timer? _idleTimer;

    private static void EnsureStaWorkerLocked()
    {
        if (_staThread != null && _staThread.IsAlive && _staQueue != null) return;
        _staQueue = new BlockingCollection<Action>();
        var q = _staQueue;
        _staThread = new Thread(() =>
        {
            foreach (var work in q.GetConsumingEnumerable())
            {
                try { work(); } catch { }
            }
        })
        {
            IsBackground = true,
            Name = "PandaIncense.ComAnchorPool"
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
    }

    private static void ResetIdleTimerLocked()
    {
        if (_idleTimer == null)
        {
            _idleTimer = new System.Threading.Timer(_ => ReleaseExpired(), null, IdleTimeoutMs, IdleTimeoutMs);
        }
        else
        {
            _idleTimer.Change(IdleTimeoutMs, IdleTimeoutMs);
        }
    }

    public static bool HasWarmAnchor(Guid clsid)
    {
        lock (PoolLock)
        {
            return Anchors.ContainsKey(clsid);
        }
    }

    public static void Touch(Guid clsid)
    {
        lock (PoolLock)
        {
            if (Anchors.TryGetValue(clsid, out var entry))
            {
                Anchors[clsid] = (entry.Anchor, Environment.TickCount64);
                ResetIdleTimerLocked();
            }
        }
    }

    public static Task WarmUpServerAsync(Guid clsid)
    {
        TaskCompletionSource tcs;
        lock (PoolLock)
        {
            if (Anchors.TryGetValue(clsid, out var existing))
            {
                Anchors[clsid] = (existing.Anchor, Environment.TickCount64);
                ResetIdleTimerLocked();
                return Task.CompletedTask;
            }
            if (!InFlightWarmups.Add(clsid))
            {
                return Task.Run(async () =>
                {
                    for (int i = 0; i < 60; i++)
                    {
                        lock (PoolLock)
                        {
                            if (!InFlightWarmups.Contains(clsid)) return;
                        }
                        await Task.Delay(25).ConfigureAwait(false);
                    }
                });
            }
            EnsureStaWorkerLocked();
            tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _staQueue!.Add(() =>
            {
                object? created = null;
                try
                {
                    var comType = Type.GetTypeFromCLSID(clsid);
                    if (comType != null)
                    {
                        created = Activator.CreateInstance(comType);
                    }
                }
                catch { }
                finally
                {
                    lock (PoolLock)
                    {
                        InFlightWarmups.Remove(clsid);
                        if (created != null)
                        {
                            Anchors[clsid] = (created, Environment.TickCount64);
                            ResetIdleTimerLocked();
                        }
                    }
                    tcs.TrySetResult();
                }
            });
        }
        return tcs.Task;
    }

    private static void ReleaseExpired()
    {
        long now = Environment.TickCount64;
        var toRelease = new List<object>();
        BlockingCollection<Action>? queueCopy;
        lock (PoolLock)
        {
            if (Anchors.Count == 0)
            {
                _idleTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            var expiredKeys = Anchors
                .Where(kv => (now - kv.Value.LastUsedTick) >= IdleTimeoutMs)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in expiredKeys)
            {
                toRelease.Add(Anchors[k].Anchor);
                Anchors.Remove(k);
            }
            queueCopy = _staQueue;
            if (Anchors.Count == 0)
            {
                _idleTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
        if (toRelease.Count > 0 && queueCopy != null)
        {
            queueCopy.Add(() =>
            {
                foreach (var obj in toRelease)
                {
                    try { Marshal.FinalReleaseComObject(obj); } catch { }
                }
            });
        }
    }

    public static void ReleaseAll()
    {
        var toRelease = new List<object>();
        BlockingCollection<Action>? queueCopy;
        lock (PoolLock)
        {
            _idleTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            foreach (var kv in Anchors) toRelease.Add(kv.Value.Anchor);
            Anchors.Clear();
            queueCopy = _staQueue;
        }
        if (toRelease.Count == 0 || queueCopy == null) return;
        var done = new ManualResetEventSlim(false);
        try
        {
            queueCopy.Add(() =>
            {
                try
                {
                    foreach (var obj in toRelease)
                    {
                        try { Marshal.FinalReleaseComObject(obj); } catch { }
                    }
                }
                finally
                {
                    done.Set();
                }
            });
            done.Wait(TimeSpan.FromSeconds(3));
        }
        catch { }
    }
}

/// <summary>
/// Hosts a Windows native Shell IPreviewHandler (Word / Excel / PowerPoint / PDF / CAD / Markdown / SVG)
/// inside WPF via HwndHost.
/// v3.10.0 fixes 150% DPI mispositioned white-box overlays by creating the child HWND at 1x1 and
/// only invoking SetWindow + DoPreview once OnWindowPositionChanged delivers the real GetClientRect pixels.
/// </summary>
public sealed class ShellPreviewHost : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private static readonly Guid PreviewHandlerCategoryGuid = new("8895b1c6-b41f-4c1c-a562-0d564250836f");
    private static readonly Guid ShellItemGuid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid LegacyTxtPreviewHandlerClsid = new("1531d583-8375-4d3f-b5fb-d23bbd169f22");

    private static readonly HashSet<string> PreferFileInitExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".doc", ".docm", ".dotx", ".dotm", ".rtf",
        ".xlsx", ".xlsm", ".xls", ".xlsb", ".xltx", ".xltm",
        ".pptx", ".ppt", ".pptm", ".potx", ".potm"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("8895b1c6-b41f-4c1c-a562-0d564250836f")]
    private interface IPreviewHandler
    {
        void SetWindow(IntPtr hwnd, ref RECT rect);
        void SetRect(ref RECT rect);
        void DoPreview();
        void Unload();
        void SetFocus();
        void QueryFocus(out IntPtr phwnd);
        [PreserveSig] uint TranslateAccelerator(ref MSG pmsg);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
    private interface IInitializeWithStream
    {
        void Initialize(IStream pstream, uint grfMode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("b7d14566-0509-4cce-a71f-0a554233bd9b")]
    private interface IInitializeWithFile
    {
        void Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841")]
    private interface IInitializeWithItem
    {
        void Initialize(IShellItem psi, uint grfMode);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    private interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName();
        void GetAttributes();
        void Compare();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(
        string pszFile, uint grfMode, uint dwAttributes, bool fCreate, IStream? pstmTemplate, out IStream ppstm);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

    private readonly string _filePath;
    private readonly string _ext;
    private readonly Guid _handlerClsid;
    private IntPtr _hostHwnd;
    private IPreviewHandler? _handler;
    private IStream? _stream;
    private IShellItem? _shellItem;
    private bool _didPreview;
    private bool _failedNotified;
    private bool _isDestroyed;

    public bool LoadSucceeded { get; private set; }
    public Action? OnLoadSucceeded { get; set; }
    public Action? OnLoadFailed { get; set; }

    public ShellPreviewHost(string filePath, Guid handlerClsid)
    {
        _filePath = filePath;
        _ext = (Path.GetExtension(filePath) ?? string.Empty).ToLowerInvariant();
        _handlerClsid = handlerClsid;
    }

    public static Guid? FindPreviewHandlerClsid(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return null;
        string ext = (extension.StartsWith('.') ? extension : "." + extension).ToLowerInvariant();

        var direct = LookupSingleExtension(ext);
        if (direct.HasValue) return direct;

        // Do NOT fall back .wps / .et / .dps to Microsoft Office CLSIDs because Office previewers reject WPS binary files.
        if (ext is ".wps" or ".et" or ".dps") return null;

        string? fallbackExt = ext switch
        {
            ".xlsm" or ".xlsb" or ".xls" or ".xltx" or ".xltm" => ".xlsx",
            ".docm" or ".doc" or ".rtf" or ".dotx" or ".dotm" => ".docx",
            ".pptm" or ".ppt" or ".potx" or ".potm" => ".pptx",
            _ => null
        };
        if (fallbackExt != null)
        {
            var fb = LookupSingleExtension(fallbackExt);
            if (fb.HasValue) return fb;
        }
        return null;
    }

    private static Guid? LookupSingleExtension(string ext)
    {
        string cat = "{" + PreviewHandlerCategoryGuid.ToString("D").ToUpperInvariant() + "}";

        Guid? ReadFrom(RegistryKey root, string keyPath)
        {
            try
            {
                using var k = root.OpenSubKey(keyPath, false);
                if (k?.GetValue(null) is string val && Guid.TryParse(val, out var g))
                {
                    if (g == LegacyTxtPreviewHandlerClsid) return null;
                    return g;
                }
            }
            catch { }
            return null;
        }

        var g1 = ReadFrom(Registry.ClassesRoot, $@"{ext}\shellex\{cat}");
        if (g1.HasValue) return g1;

        try
        {
            using var ek = Registry.ClassesRoot.OpenSubKey(ext, false);
            if (ek?.GetValue(null) is string progId && !string.IsNullOrWhiteSpace(progId))
            {
                var g2 = ReadFrom(Registry.ClassesRoot, $@"{progId}\shellex\{cat}");
                if (g2.HasValue) return g2;
            }
        }
        catch { }

        try
        {
            using var uk = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice", false);
            if (uk?.GetValue("ProgId") is string progId && !string.IsNullOrWhiteSpace(progId))
            {
                var g3 = ReadFrom(Registry.ClassesRoot, $@"{progId}\shellex\{cat}");
                if (g3.HasValue) return g3;
            }
        }
        catch { }

        var g4 = ReadFrom(Registry.ClassesRoot, $@"SystemFileAssociations\{ext}\shellex\{cat}");
        if (g4.HasValue) return g4;

        return null;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // Create at 1x1 and defer COM RPC off BuildWindowCore so WPF's suspended Dispatcher
        // NEVER throws InvalidOperationException ("调度程序处理已暂停，但仍在处理消息").
        _hostHwnd = CreateWindowEx(
            0, "static", string.Empty,
            WS_CHILD | WS_CLIPCHILDREN,
            0, 0, 1, 1,
            hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, InitializeComAndPreview);
        return new HandleRef(this, _hostHwnd);
    }

    private void InitializeComAndPreview()
    {
        if (_isDestroyed || _hostHwnd == IntPtr.Zero) return;

        object? obj = null;
        try
        {
            var comType = Type.GetTypeFromCLSID(_handlerClsid);
            if (comType != null)
            {
                obj = Activator.CreateInstance(comType);
                if (_isDestroyed || _hostHwnd == IntPtr.Zero) return;

                if (obj is IPreviewHandler ph && TryInitializeHandler(obj))
                {
                    if (_isDestroyed || _hostHwnd == IntPtr.Zero)
                    {
                        try { ph.Unload(); } catch { }
                        return;
                    }
                    _handler = ph;
                    obj = null; // owned by _handler now
                }
            }
        }
        catch
        {
            CleanupHandler();
        }
        finally
        {
            if (obj != null)
            {
                try { Marshal.FinalReleaseComObject(obj); } catch { }
            }
        }

        if (_isDestroyed) return;
        if (_handler == null)
        {
            NotifyFailedOnce();
        }
        else
        {
            TryStartOrResizePreview();
        }
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        if (!_didPreview && _hostHwnd != IntPtr.Zero)
        {
            ShowWindow(_hostHwnd, SW_HIDE);
        }
        TryStartOrResizePreview();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        TryStartOrResizePreview();
    }

    private void TryStartOrResizePreview()
    {
        if (_handler == null || _hostHwnd == IntPtr.Zero) return;
        if (!GetClientRect(_hostHwnd, out var cr)) return;
        if (cr.Right < 40 || cr.Bottom < 40) return;

        try
        {
            if (!_didPreview)
            {
                _didPreview = true;
                _handler.SetWindow(_hostHwnd, ref cr);
                _handler.DoPreview();
                ShowWindow(_hostHwnd, SW_SHOW);
                LoadSucceeded = true;
                var okCb = OnLoadSucceeded;
                if (okCb != null) Dispatcher.BeginInvoke(okCb);
            }
            else
            {
                _handler.SetRect(ref cr);
            }
        }
        catch
        {
            CleanupHandler();
            NotifyFailedOnce();
        }
    }

    private void NotifyFailedOnce()
    {
        if (_failedNotified) return;
        _failedNotified = true;
        var cb = OnLoadFailed;
        if (cb != null) Dispatcher.BeginInvoke(cb);
    }

    private bool TryInitializeHandler(object obj)
    {
        const uint STGM_READ = 0x00000000;
        const uint STGM_SHARE_DENY_NONE = 0x00000040;

        bool TryStream()
        {
            if (obj is not IInitializeWithStream iws) return false;
            try
            {
                if (SHCreateStreamOnFileEx(_filePath, STGM_READ | STGM_SHARE_DENY_NONE, 0, false, null, out var stm) == 0 && stm != null)
                {
                    _stream = stm;
                    iws.Initialize(stm, STGM_READ);
                    return true;
                }
            }
            catch
            {
                if (_stream != null)
                {
                    try { Marshal.FinalReleaseComObject(_stream); } catch { }
                    _stream = null;
                }
            }
            return false;
        }

        bool TryFile()
        {
            if (obj is not IInitializeWithFile iwf) return false;
            try
            {
                iwf.Initialize(_filePath, STGM_READ);
                return true;
            }
            catch { return false; }
        }

        bool TryItem()
        {
            if (obj is not IInitializeWithItem iwi) return false;
            try
            {
                Guid iid = ShellItemGuid;
                if (SHCreateItemFromParsingName(_filePath, IntPtr.Zero, ref iid, out var si) == 0 && si != null)
                {
                    _shellItem = si;
                    iwi.Initialize(si, STGM_READ);
                    return true;
                }
            }
            catch
            {
                if (_shellItem != null)
                {
                    try { Marshal.FinalReleaseComObject(_shellItem); } catch { }
                    _shellItem = null;
                }
            }
            return false;
        }

        // Excel previewer often renders a blank white surface with IStream on certain Office builds; prefer file init first
        if (PreferFileInitExts.Contains(_ext))
        {
            return TryFile() || TryStream() || TryItem();
        }
        return TryStream() || TryFile() || TryItem();
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _isDestroyed = true;
        CleanupHandler();
        if (_hostHwnd != IntPtr.Zero)
        {
            try { DestroyWindow(_hostHwnd); } catch { }
            _hostHwnd = IntPtr.Zero;
        }
    }

    private void CleanupHandler()
    {
        if (_handler != null)
        {
            try { _handler.Unload(); } catch { }
            try { Marshal.FinalReleaseComObject(_handler); } catch { }
            _handler = null;
        }
        if (_stream != null)
        {
            try { Marshal.FinalReleaseComObject(_stream); } catch { }
            _stream = null;
        }
        if (_shellItem != null)
        {
            try { Marshal.FinalReleaseComObject(_shellItem); } catch { }
            _shellItem = null;
        }
    }
}
