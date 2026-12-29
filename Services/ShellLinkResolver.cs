using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace DeskWorkbench.Services;

/// <summary>
/// Resolves Windows .lnk shortcut targets directly via native COM IShellLinkW + IPersistFile
/// (no WScript.Shell / wshom.ocx reflection overhead) with LastWriteTime-keyed caching.
/// </summary>
public static class ShellLinkResolver
{
    private const int STGM_READ = 0;
    private const uint SLGP_RAWPATH = 0x0004;

    private readonly record struct CacheEntry(DateTime LnkWriteUtc, string TargetPath);
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    public static Dictionary<string, string> ResolveBatch(IEnumerable<string> lnkPaths)
    {
        var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toResolve = new List<(string Path, DateTime WriteUtc)>();

        foreach (var p in lnkPaths)
        {
            try
            {
                var writeUtc = File.GetLastWriteTimeUtc(p);
                if (Cache.TryGetValue(p, out var cached) && cached.LnkWriteUtc == writeUtc)
                {
                    if (!string.IsNullOrEmpty(cached.TargetPath)) results[p] = cached.TargetPath;
                }
                else
                {
                    toResolve.Add((p, writeUtc));
                }
            }
            catch { }
        }

        if (toResolve.Count == 0) return results;
        if (Cache.Count > 1000) Cache.Clear();

        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLinkCoClass();
            var persist = (IPersistFile)link;
            var sb = new StringBuilder(1024);

            foreach (var (path, writeUtc) in toResolve)
            {
                try
                {
                    persist.Load(path, STGM_READ);
                    sb.Clear();
                    link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                    string target = sb.ToString();
                    if (string.IsNullOrWhiteSpace(target))
                    {
                        sb.Clear();
                        link.GetPath(sb, sb.Capacity, IntPtr.Zero, SLGP_RAWPATH);
                        target = sb.ToString();
                        if (!string.IsNullOrWhiteSpace(target) && target.Contains('%'))
                        {
                            target = Environment.ExpandEnvironmentVariables(target);
                        }
                    }

                    Cache[path] = new CacheEntry(writeUtc, target);
                    if (!string.IsNullOrEmpty(target)) results[path] = target;
                }
                catch
                {
                    Cache[path] = new CacheEntry(writeUtc, string.Empty);
                }
            }
        }
        catch { }
        finally
        {
            if (link != null && Marshal.IsComObject(link))
            {
                try { Marshal.FinalReleaseComObject(link); } catch { }
            }
        }

        return results;
    }

    public static string? ResolveUrlTarget(string urlFilePath)
    {
        try
        {
            foreach (var line in File.ReadLines(urlFilePath))
            {
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                {
                    return line.Substring(4).Trim();
                }
            }
        }
        catch { }
        return null;
    }
}
