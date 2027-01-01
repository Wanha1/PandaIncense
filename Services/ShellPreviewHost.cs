using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace DeskWorkbench.Services;

/// <summary>
/// Hosts a Windows native Shell IPreviewHandler (e.g. Adobe / Foxit / Edge / Office PDF previewers)
/// directly inside WPF via HwndHost with a read-only IStream so previewed files are never locked.
/// </summary>
public sealed class ShellPreviewHost : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private static readonly Guid PreviewHandlerCategoryGuid = new("8895b1c6-b41f-4c1c-a562-0d564250836f");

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

    private readonly string _filePath;
    private readonly Guid _handlerClsid;
    private IntPtr _hostHwnd;
    private IPreviewHandler? _handler;
    private IStream? _stream;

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
        string ext = extension.StartsWith('.') ? extension : "." + extension;
        string cat = "{" + PreviewHandlerCategoryGuid.ToString("D").ToUpperInvariant() + "}";

        Guid? ReadFrom(RegistryKey root, string keyPath)
        {
            try
            {
                using var k = root.OpenSubKey(keyPath, false);
                if (k?.GetValue(null) is string val && Guid.TryParse(val, out var g)) return g;
            }
            catch { }
            return null;
        }

        // Direct extension mapping
        var g1 = ReadFrom(Registry.ClassesRoot, $@"{ext}\shellex\{cat}");
        if (g1.HasValue) return g1;

        // ProgID mapping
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

        // UserChoice fallback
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

        return null;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _hostHwnd = CreateWindowEx(
            0, "static", string.Empty,
            WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
            0, 0, Math.Max(100, (int)ActualWidth), Math.Max(100, (int)ActualHeight),
            hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        try
        {
            var comType = Type.GetTypeFromCLSID(_handlerClsid);
            if (comType != null)
            {
                var obj = Activator.CreateInstance(comType);
                if (obj is IPreviewHandler ph)
                {
                    bool initialized = false;
                    if (obj is IInitializeWithStream iws)
                    {
                        const uint STGM_READ = 0x00000000;
                        const uint STGM_SHARE_DENY_NONE = 0x00000040;
                        if (SHCreateStreamOnFileEx(_filePath, STGM_READ | STGM_SHARE_DENY_NONE, 0, false, null, out var stm) == 0 && stm != null)
                        {
                            _stream = stm;
                            iws.Initialize(stm, STGM_READ);
                            initialized = true;
                        }
                    }
                    else if (obj is IInitializeWithFile iwf)
                    {
                        iwf.Initialize(_filePath, 0);
                        initialized = true;
                    }

                    if (initialized)
                    {
                        _handler = ph;
                        var rect = GetCurrentRect();
                        ph.SetWindow(_hostHwnd, ref rect);
                        ph.DoPreview();
                        LoadSucceeded = true;
                    }
                    else
                    {
                        try { Marshal.FinalReleaseComObject(obj); } catch { }
                    }
                }
            }
        }
        catch
        {
            CleanupHandler();
        }

        if (!LoadSucceeded)
        {
            var cb = OnLoadFailed;
            if (cb != null) Dispatcher.BeginInvoke(cb);
        }

        return new HandleRef(this, _hostHwnd);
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

        return new RECT
        {
            Left = 0,
            Top = 0,
            Right = Math.Max(10, (int)Math.Round(ActualWidth * sx)),
            Bottom = Math.Max(10, (int)Math.Round(ActualHeight * sy))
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
    }
}
