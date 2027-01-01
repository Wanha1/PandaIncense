using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace DeskWorkbench.Services;

/// <summary>
/// Hosts a Windows native Shell IPreviewHandler (Microsoft Word / Excel / PowerPoint / PDF / CAD /
/// PowerToys Markdown &amp; SVG previewers, etc.) directly inside WPF via HwndHost.
/// Tries read-only IStream -> IInitializeWithFile -> IInitializeWithItem so files are never locked
/// and every family of preview handler initializes cleanly.
/// </summary>
public sealed class ShellPreviewHost : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private static readonly Guid PreviewHandlerCategoryGuid = new("8895b1c6-b41f-4c1c-a562-0d564250836f");
    private static readonly Guid ShellItemGuid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    // Skip legacy Windows plain-text white-background Notepad previewer so our themed TextPreview stays snappy
    private static readonly Guid LegacyTxtPreviewHandlerClsid = new("1531d583-8375-4d3f-b5fb-d23bbd169f22");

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

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(
        string pszFile, uint grfMode, uint dwAttributes, bool fCreate, IStream? pstmTemplate, out IStream ppstm);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

    private readonly string _filePath;
    private readonly Guid _handlerClsid;
    private IntPtr _hostHwnd;
    private IPreviewHandler? _handler;
    private IStream? _stream;
    private IShellItem? _shellItem;

    public bool LoadSucceeded { get; private set; }
    public Action? OnLoadFailed { get; set; }

    public ShellPreviewHost(string filePath, Guid handlerClsid)
    {
        _filePath = filePath;
        _handlerClsid = handlerClsid;
    }

    public static Guid? FindPreviewHandlerClsid(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension)) return null;
        string ext = (extension.StartsWith('.') ? extension : "." + extension).ToLowerInvariant();

        var direct = LookupSingleExtension(ext);
        if (direct.HasValue) return direct;

        // Family fallback so macro-enabled / legacy Office formats (.xlsm/.docm/.pptm) reuse installed Office previewers
        string? fallbackExt = ext switch
        {
            ".xlsm" or ".xlsb" or ".xls" => ".xlsx",
            ".docm" or ".doc" or ".rtf" => ".docx",
            ".pptm" or ".ppt" => ".pptx",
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

        // 1. Direct extension mapping
        var g1 = ReadFrom(Registry.ClassesRoot, $@"{ext}\shellex\{cat}");
        if (g1.HasValue) return g1;

        // 2. ProgID mapping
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

        // 3. UserChoice fallback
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

        // 4. SystemFileAssociations fallback
        var g4 = ReadFrom(Registry.ClassesRoot, $@"SystemFileAssociations\{ext}\shellex\{cat}");
        if (g4.HasValue) return g4;

        return null;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        var initRect = GetCurrentRect();
        _hostHwnd = CreateWindowEx(
            0, "static", string.Empty,
            WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
            0, 0, Math.Max(100, initRect.Right), Math.Max(100, initRect.Bottom),
            hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        object? obj = null;
        try
        {
            var comType = Type.GetTypeFromCLSID(_handlerClsid);
            if (comType != null)
            {
                obj = Activator.CreateInstance(comType);
                if (obj is IPreviewHandler ph)
                {
                    bool initialized = TryInitializeHandler(obj);
                    if (initialized)
                    {
                        _handler = ph;
                        var rect = GetCurrentRect();
                        ph.SetWindow(_hostHwnd, ref rect);
                        ph.DoPreview();
                        LoadSucceeded = true;
                        obj = null; // owned by _handler now
                    }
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

        if (!LoadSucceeded)
        {
            var cb = OnLoadFailed;
            if (cb != null) Dispatcher.BeginInvoke(cb);
        }

        return new HandleRef(this, _hostHwnd);
    }

    private bool TryInitializeHandler(object obj)
    {
        const uint STGM_READ = 0x00000000;
        const uint STGM_SHARE_DENY_NONE = 0x00000040;

        // 1. Read-only stream (preferred: never locks Office/PDF files)
        if (obj is IInitializeWithStream iws)
        {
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
        }

        // 2. File path fallback (needed by some CAD / PDF handlers)
        if (obj is IInitializeWithFile iwf)
        {
            try
            {
                iwf.Initialize(_filePath, STGM_READ);
                return true;
            }
            catch { }
        }

        // 3. IShellItem fallback (needed by certain Explorer/Office handlers)
        if (obj is IInitializeWithItem iwi)
        {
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
        }

        return false;
    }

    private RECT GetCurrentRect()
    {
        double sx = 1.0, sy = 1.0;
        try
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                sx = src.CompositionTarget.TransformToDevice.M11;
                sy = src.CompositionTarget.TransformToDevice.M22;
            }
        }
        catch { }

        double w = ActualWidth > 50 ? ActualWidth : 760.0;
        double h = ActualHeight > 50 ? ActualHeight : 480.0;

        return new RECT
        {
            Left = 0,
            Top = 0,
            Right = Math.Max(10, (int)Math.Round(w * sx)),
            Bottom = Math.Max(10, (int)Math.Round(h * sy))
        };
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_handler != null && _hostHwnd != IntPtr.Zero)
        {
            try
            {
                var r = GetCurrentRect();
                _handler.SetRect(ref r);
            }
            catch { }
        }
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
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
