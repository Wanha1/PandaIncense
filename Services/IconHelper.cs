using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskWorkbench.Services;

public static class IconHelper
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_SYSICONINDEX = 0x000004000;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

    private const int SHIL_EXTRALARGE = 0x2; // 48x48
    private const int ILD_TRANSPARENT = 0x00000001;

    private const uint SHGSI_ICON = 0x000000100;
    private const uint SHGSI_LARGEICON = 0x000000000;
    private const uint SHGSI_SYSICONINDEX = 0x000004000;

    private const uint SIID_DESKTOPPC = 15;
    private const uint SIID_RECYCLER = 31;
    private const uint SIID_RECYCLERFULL = 32;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szPath;
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
        [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        [PreserveSig] int Draw(IntPtr pimldp);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, out IntPtr picon);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        out SHFILEINFO psfi,
        uint cbSizeFileInfo,
        uint uFlags);

    [DllImport("shell32.dll", EntryPoint = "#727")]
    private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref SHSTOCKICONINFO psii);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private const int MaxCacheEntries = 512;
    private static readonly object ShellIconLock = new();
    private static readonly ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? GetIcon(string fullPath, bool isDirectory, int targetSize = 24)
    {
        string ext = isDirectory ? "<DIR>" : (Path.GetExtension(fullPath) ?? "").ToLowerInvariant();
        bool perFile = !isDirectory && (ext is ".exe" or ".lnk" or ".url" or ".ico" or ".msi");
        string cacheKey = $"{targetSize}:{(perFile ? fullPath : (string.IsNullOrEmpty(ext) ? "<NOEXT>" : ext))}";

        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        if (Cache.Count >= MaxCacheEntries)
        {
            TrimPerFileCache();
        }

        ImageSource? extracted;
        lock (ShellIconLock)
        {
            if (Cache.TryGetValue(cacheKey, out cached))
            {
                return cached;
            }
            extracted = ExtractFileIcon(fullPath, isDirectory, ext, perFile, targetSize);
            if (extracted != null)
            {
                Cache[cacheKey] = extracted;
            }
        }
        return extracted;
    }

    public static void TrimPerFileCache()
    {
        int removed = 0;
        foreach (var key in Cache.Keys)
        {
            if (key.StartsWith("STOCK:", StringComparison.Ordinal)) continue;
            if (key.Contains(":\\", StringComparison.Ordinal) || key.Contains(":/", StringComparison.Ordinal))
            {
                if (Cache.TryRemove(key, out _))
                {
                    removed++;
                    if (Cache.Count <= MaxCacheEntries / 2) break;
                }
            }
        }
        if (removed == 0 && Cache.Count >= MaxCacheEntries)
        {
            Cache.Clear();
        }
    }

    public static ImageSource? GetStockIcon(bool isRecycleBin, bool recycleEmpty = true, int targetSize = 48)
    {
        uint siid = isRecycleBin ? (recycleEmpty ? SIID_RECYCLER : SIID_RECYCLERFULL) : SIID_DESKTOPPC;
        string key = $"STOCK:{siid}:{targetSize}";
        if (Cache.TryGetValue(key, out var cached)) return cached;
        lock (ShellIconLock)
        {
            if (Cache.TryGetValue(key, out cached)) return cached;
            var extracted = ExtractStockIcon(siid, targetSize);
            if (extracted != null) Cache[key] = extracted;
            return extracted;
        }
    }

    public static void InvalidatePath(string fullPath)
    {
        foreach (var k in Cache.Keys)
        {
            if (k.EndsWith(fullPath, StringComparison.OrdinalIgnoreCase))
            {
                Cache.TryRemove(k, out _);
            }
        }
    }

    private static ImageSource? ExtractFileIcon(string fullPath, bool isDirectory, string ext, bool perFile, int targetSize)
    {
        try
        {
            uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            string queryPath = fullPath;
            uint flags = SHGFI_SYSICONINDEX;

            if (!perFile)
            {
                flags |= SHGFI_USEFILEATTRIBUTES;
                queryPath = isDirectory ? "folder" : (string.IsNullOrEmpty(ext) ? "file" : ("file" + ext));
            }

            if (targetSize >= 32)
            {
                IntPtr res = SHGetFileInfo(queryPath, attrs, out SHFILEINFO shinfo, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
                if (res != IntPtr.Zero)
                {
                    var img = GetIconFromExtraLargeList(shinfo.iIcon, targetSize);
                    if (img != null) return img;
                }
            }

            // Fallback to standard SHGFI_ICON | SHGFI_LARGEICON
            uint fallbackFlags = SHGFI_ICON | SHGFI_LARGEICON | (perFile ? 0 : SHGFI_USEFILEATTRIBUTES);
            IntPtr res2 = SHGetFileInfo(queryPath, attrs, out SHFILEINFO shinfo2, (uint)Marshal.SizeOf<SHFILEINFO>(), fallbackFlags);
            if (res2 == IntPtr.Zero || shinfo2.hIcon == IntPtr.Zero) return null;

            return ConvertAndDestroyIcon(shinfo2.hIcon, targetSize);
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? ExtractStockIcon(uint siid, int targetSize)
    {
        try
        {
            var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
            if (targetSize >= 32 && SHGetStockIconInfo(siid, SHGSI_SYSICONINDEX, ref info) == 0)
            {
                var img = GetIconFromExtraLargeList(info.iSysImageIndex, targetSize);
                if (img != null) return img;
            }

            info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
            if (SHGetStockIconInfo(siid, SHGSI_ICON | SHGSI_LARGEICON, ref info) == 0 && info.hIcon != IntPtr.Zero)
            {
                return ConvertAndDestroyIcon(info.hIcon, targetSize);
            }
        }
        catch { }
        return null;
    }

    private static ImageSource? GetIconFromExtraLargeList(int iconIndex, int targetSize)
    {
        IImageList? iml = null;
        try
        {
            var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
            if (SHGetImageList(SHIL_EXTRALARGE, ref iid, out iml) == 0 && iml != null)
            {
                if (iml.GetIcon(iconIndex, ILD_TRANSPARENT, out IntPtr hIcon) == 0 && hIcon != IntPtr.Zero)
                {
                    return ConvertAndDestroyIcon(hIcon, targetSize);
                }
            }
        }
        catch { }
        finally
        {
            if (iml != null && Marshal.IsComObject(iml))
            {
                try { Marshal.ReleaseComObject(iml); } catch { }
            }
        }
        return null;
    }

    private static ImageSource? ConvertAndDestroyIcon(IntPtr hIcon, int targetSize)
    {
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(targetSize, targetSize));
            src.Freeze();
            return src;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
