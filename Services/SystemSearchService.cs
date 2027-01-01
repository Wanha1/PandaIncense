using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeskWorkbench.Services;

public sealed record SystemSearchHit(
    string Name,
    string FullPath,
    string DirectoryPath,
    bool IsDirectory,
    DateTime ModifiedTime,
    string EngineTag,
    long SizeBytes = 0);

public sealed record SystemSearchResponse(
    List<SystemSearchHit> Hits,
    string EngineUsed,
    bool HasMore);

public sealed record StartMenuAppHit(
    string DisplayName,
    string FullPath,
    string FolderLabel);

/// <summary>
/// Zero-dependency, zero-elevation, zero-idle-RAM free full-disk search engine:
/// 1) Start Menu installed apps scan (cached 5 min)
/// 2) Everything IPC bridge (pure Win32 WM_COPYDATA, instant across NTFS drives if user runs free Everything)
/// 3) Windows native Search Index fallback (ADODB SystemIndex via pure reflection, zero NuGet / zero extra EXE size)
/// </summary>
public static class SystemSearchService
{
    private const int WM_COPYDATA = 0x004A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint EVERYTHING_IPC_COPYDATAQUERYW = 2;
    private const uint EVERYTHING_IPC_FOLDER = 0x00000001;
    private const uint REPLY_COPYDATA_ID = 1;
    private const uint PM_REMOVE = 0x0001;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private static readonly object StartMenuLock = new();
    private static List<StartMenuAppHit>? _startMenuCache;
    private static DateTime _startMenuCacheUtc = DateTime.MinValue;

    private static readonly object WinIndexConnLock = new();
    private static object? _warmWinIndexConn;
    private static System.Threading.Timer? _winIndexIdleCloseTimer;
    private const int WinIndexIdleTimeoutMs = 15000;

    private static readonly string[] StartMenuNoiseKeywords =
    {
        "卸载", "uninstall", "readme", "help", "manual", "website",
        "帮助", "说明", "更新日志", "changelog", "release notes", "license"
    };

    private static readonly string[] SystemNoisePathFragments =
    {
        @"\$Recycle.Bin\",
        @"\Windows\WinSxS\",
        @"\Windows\servicing\",
        @"\AppData\Local\Temp\",
        @"\System Volume Information\"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint Msg,
        IntPtr wParam,
        ref COPYDATASTRUCT lParam,
        uint fuFlags,
        uint uTimeout,
        out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    public static bool MeetsFullDiskThreshold(string? query)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return false;
        if (q.Length >= 2) return true;
        char c = q[0];
        return c >= 0x4E00 && c <= 0x9FFF;
    }

    public static IntPtr FindEverythingIpcWindow()
    {
        IntPtr h = FindWindow("EVERYTHING_TASKBAR_NOTIFICATION", null);
        if (h != IntPtr.Zero) return h;
        return FindWindow("EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)", null);
    }

    private static readonly object EnhancedCheckLock = new();
    private static bool _enhancedSearchCached;
    private static long _enhancedSearchCheckedTick;

    public static bool HasNonSystemFixedDrives()
    {
        try
        {
            return DriveInfo.GetDrives().Any(d =>
                d.IsReady &&
                d.DriveType == DriveType.Fixed &&
                !string.Equals(d.Name, @"C:\", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    /// <summary>
    /// Zero-UAC read-only check for Windows 10/11 Enhanced Search indexing coverage (cached 60s).
    /// Returns true if CrawlScopeManager includes a full drive root (not just C:\Users\ or Start Menu).
    /// </summary>
    public static bool IsWindowsEnhancedSearchEnabled()
    {
        lock (EnhancedCheckLock)
        {
            long now = Environment.TickCount64;
            if (_enhancedSearchCheckedTick != 0 && (now - _enhancedSearchCheckedTick) < 60_000)
            {
                return _enhancedSearchCached;
            }
        }

        bool enhanced = false;
        try
        {
            using var rules = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows Search\CrawlScopeManager\Windows\SystemIndex\WorkingSetRules", false);
            if (rules != null)
            {
                foreach (var name in rules.GetSubKeyNames())
                {
                    using var sub = rules.OpenSubKey(name, false);
                    if (sub == null) continue;
                    int include = 0;
                    if (sub.GetValue("Include") is int iv) include = iv;
                    if (include != 1) continue;

                    string url = (sub.GetValue("URL") as string ?? string.Empty).Trim();
                    if (!url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) continue;

                    // Matches full drive roots like file:///C:\[guid]\ or file:///D:\[guid]\ or file:///D:\
                    bool isFullDriveRoot = Regex.IsMatch(url, @"^file:///[A-Za-z]:\\(\[[^\]]+\]\\)?$", RegexOptions.IgnoreCase);
                    bool isNonCDrive = Regex.IsMatch(url, @"^file:///[D-Zd-z]:\\", RegexOptions.IgnoreCase);
                    if (isFullDriveRoot || isNonCDrive)
                    {
                        enhanced = true;
                        break;
                    }
                }
            }
        }
        catch { }

        lock (EnhancedCheckLock)
        {
            _enhancedSearchCached = enhanced;
            _enhancedSearchCheckedTick = Environment.TickCount64;
        }
        return enhanced;
    }

    public static void OpenWindowsSearchSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:cortana-windowssearch") { UseShellExecute = true });
        }
        catch { }
    }

    public static bool IsEverythingRunning() => FindEverythingIpcWindow() != IntPtr.Zero;

    public static string GetDefaultEngineStatusLabel()
        => IsEverythingRunning() ? "⚡ Everything 全盘已联动" : "🔍 Windows 系统全盘索引";

    /// <summary>
    /// Opens a reusable Windows Search Index connection in the background when the search box gains focus.
    /// Automatically closes and releases COM handles after 15s of inactivity (zero idle RAM).
    /// </summary>
    public static void WarmUpWindowsIndexAsync()
    {
        if (IsEverythingRunning()) return;
        _ = Task.Run(() =>
        {
            lock (WinIndexConnLock)
            {
                try
                {
                    EnsureWarmConnectionLocked();
                    ResetIdleCloseTimerLocked();
                }
                catch { }
            }
        });
    }

    private static object? EnsureWarmConnectionLocked()
    {
        if (_warmWinIndexConn != null) return _warmWinIndexConn;
        var connType = Type.GetTypeFromProgID("ADODB.Connection");
        if (connType == null) return null;
        var conn = Activator.CreateInstance(connType);
        if (conn == null) return null;
        const string connStr = "Provider=Search.CollatorDSO;Extended Properties=\"Application=Windows\";";
        InvokeMethod(conn, "Open", connStr);
        try { SetProperty(conn, "CommandTimeout", 2); } catch { }
        _warmWinIndexConn = conn;
        return conn;
    }

    private static void ResetIdleCloseTimerLocked()
    {
        if (_winIndexIdleCloseTimer == null)
        {
            _winIndexIdleCloseTimer = new System.Threading.Timer(_ =>
            {
                lock (WinIndexConnLock)
                {
                    CloseWarmConnectionLocked();
                }
            }, null, WinIndexIdleTimeoutMs, Timeout.Infinite);
        }
        else
        {
            _winIndexIdleCloseTimer.Change(WinIndexIdleTimeoutMs, Timeout.Infinite);
        }
    }

    private static void CloseWarmConnectionLocked()
    {
        if (_warmWinIndexConn != null)
        {
            try { InvokeMethod(_warmWinIndexConn, "Close"); } catch { }
            try { Marshal.FinalReleaseComObject(_warmWinIndexConn); } catch { }
            _warmWinIndexConn = null;
        }
    }

    public static List<StartMenuAppHit> GetStartMenuApps(bool forceRefresh = false)
    {
        lock (StartMenuLock)
        {
            if (!forceRefresh && _startMenuCache != null && (DateTime.UtcNow - _startMenuCacheUtc) < TimeSpan.FromMinutes(5))
            {
                return _startMenuCache;
            }
        }

        var results = new List<StartMenuAppHit>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string[] roots =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "Start Menu", "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs")
        };

        void ScanDir(string dir, int depth, string folderLabel)
        {
            if (depth > 4 || !Directory.Exists(dir)) return;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.lnk"); }
            catch { files = Array.Empty<string>(); }

            foreach (var file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file).Trim();
                if (string.IsNullOrWhiteSpace(name) || IsStartMenuNoise(name)) continue;
                if (!seenNames.Add(name)) continue;
                results.Add(new StartMenuAppHit(name, file, folderLabel));
            }

            if (depth >= 4) return;
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(dir); }
            catch { subDirs = Array.Empty<string>(); }

            foreach (var sub in subDirs)
            {
                string subName = Path.GetFileName(sub);
                string nextLabel = string.IsNullOrWhiteSpace(folderLabel) ? subName : folderLabel;
                ScanDir(sub, depth + 1, nextLabel);
            }
        }

        foreach (var root in roots)
        {
            ScanDir(root, 0, string.Empty);
        }

        results.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));

        lock (StartMenuLock)
        {
            _startMenuCache = results;
            _startMenuCacheUtc = DateTime.UtcNow;
        }
        return results;
    }

    private static bool IsStartMenuNoise(string displayName)
    {
        foreach (var kw in StartMenuNoiseKeywords)
        {
            if (displayName.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool IsNoisySystemPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;
        // Must be a local drive path (X:\...) or UNC share (\\server\...)
        bool looksFileSystem = (fullPath.Length >= 3 && char.IsLetter(fullPath[0]) && fullPath[1] == ':' && fullPath[2] == '\\')
                               || fullPath.StartsWith(@"\\", StringComparison.Ordinal);
        if (!looksFileSystem) return true;

        foreach (var frag in SystemNoisePathFragments)
        {
            if (fullPath.Contains(frag, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static async Task<SystemSearchResponse> SearchFullDiskAsync(
        string query,
        int maxResults = 35,
        CancellationToken ct = default)
    {
        string q = (query ?? string.Empty).Trim();
        if (!MeetsFullDiskThreshold(q) || ct.IsCancellationRequested)
        {
            return new SystemSearchResponse(new List<SystemSearchHit>(), "None", false);
        }

        maxResults = Math.Clamp(maxResults, 5, 80);

        return await Task.Run(() =>
        {
            if (ct.IsCancellationRequested)
                return new SystemSearchResponse(new List<SystemSearchHit>(), "None", false);

            var everythingHwnd = FindEverythingIpcWindow();
            if (everythingHwnd != IntPtr.Zero)
            {
                var (ok, evHits, evHasMore) = TryQueryEverything(everythingHwnd, q, maxResults, ct);
                if (ok && evHits.Count > 0)
                {
                    return new SystemSearchResponse(evHits, "Everything", evHasMore);
                }
            }

            if (ct.IsCancellationRequested)
                return new SystemSearchResponse(new List<SystemSearchHit>(), "None", false);

            var (winHits, winHasMore) = QueryWindowsSearchIndex(q, maxResults, ct);
            return new SystemSearchResponse(winHits, "WindowsIndex", winHasMore);
        }, ct).ConfigureAwait(false);
    }

    private sealed class IpcReplyWindow : NativeWindow, IDisposable
    {
        public byte[]? Payload { get; private set; }
        public bool Received { get; private set; }

        public IpcReplyWindow()
        {
            CreateHandle(new CreateParams
            {
                Caption = string.Empty,
                Parent = HWND_MESSAGE
            });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_COPYDATA && m.LParam != IntPtr.Zero)
            {
                try
                {
                    var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(m.LParam);
                    if ((uint)cds.dwData.ToInt64() == REPLY_COPYDATA_ID && cds.cbData >= 28 && cds.lpData != IntPtr.Zero)
                    {
                        var buf = new byte[cds.cbData];
                        Marshal.Copy(cds.lpData, buf, 0, cds.cbData);
                        Payload = buf;
                        Received = true;
                        m.Result = new IntPtr(1);
                        return;
                    }
                }
                catch { }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            try
            {
                if (Handle != IntPtr.Zero) DestroyHandle();
            }
            catch { }
        }
    }

    public static (bool Success, List<SystemSearchHit> Hits, bool HasMore) TryQueryEverything(
        IntPtr everythingHwnd,
        string query,
        int maxResults,
        CancellationToken ct)
    {
        bool ok = false;
        var hits = new List<SystemSearchHit>();
        bool hasMore = false;

        try
        {
            var thread = new Thread(() =>
            {
                try
                {
                    using var replyWin = new IpcReplyWindow();
                    IntPtr replyHwnd = replyWin.Handle;
                    if (replyHwnd == IntPtr.Zero) return;

                    byte[] queryBytes = Encoding.Unicode.GetBytes(query + "\0");
                    int headerSize = 20; // 5 * uint32 (reply_hwnd, reply_copydata_message, search_flags, offset, max_results)
                    byte[] payload = new byte[headerSize + queryBytes.Length];

                    uint fetchMax = (uint)(maxResults + 15);
                    Buffer.BlockCopy(BitConverter.GetBytes((uint)replyHwnd.ToInt64()), 0, payload, 0, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(REPLY_COPYDATA_ID), 0, payload, 4, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(0u), 0, payload, 8, 4); // search_flags
                    Buffer.BlockCopy(BitConverter.GetBytes(0u), 0, payload, 12, 4); // offset
                    Buffer.BlockCopy(BitConverter.GetBytes(fetchMax), 0, payload, 16, 4);
                    Buffer.BlockCopy(queryBytes, 0, payload, headerSize, queryBytes.Length);

                    IntPtr ptr = Marshal.AllocHGlobal(payload.Length);
                    try
                    {
                        Marshal.Copy(payload, 0, ptr, payload.Length);
                        var cds = new COPYDATASTRUCT
                        {
                            dwData = new IntPtr(EVERYTHING_IPC_COPYDATAQUERYW),
                            cbData = payload.Length,
                            lpData = ptr
                        };

                        IntPtr sent = SendMessageTimeout(
                            everythingHwnd,
                            WM_COPYDATA,
                            replyHwnd,
                            ref cds,
                            SMTO_ABORTIFHUNG,
                            500,
                            out _);
                        if (sent == IntPtr.Zero) return;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }

                    long deadline = Environment.TickCount64 + 700;
                    while (!replyWin.Received && !ct.IsCancellationRequested && Environment.TickCount64 < deadline)
                    {
                        bool pumped = false;
                        while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
                        {
                            pumped = true;
                            TranslateMessage(ref msg);
                            DispatchMessage(ref msg);
                            if (replyWin.Received) break;
                        }
                        if (!replyWin.Received && !pumped)
                        {
                            Thread.Sleep(5);
                        }
                    }

                    if (!replyWin.Received || replyWin.Payload == null) return;
                    ParseEverythingListW(replyWin.Payload, maxResults, hits, out hasMore);
                    ok = true;
                }
                catch { }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(1200);
        }
        catch { }

        return (ok, hits, hasMore);
    }

    private static void ParseEverythingListW(byte[] data, int maxResults, List<SystemSearchHit> hits, out bool hasMore)
    {
        hasMore = false;
        if (data.Length < 28) return;

        // EVERYTHING_IPC_LISTW header: totfolders, totfiles, totitems, numfolders, numfiles, numitems, offset
        uint totItems = BitConverter.ToUInt32(data, 8);
        uint numItems = BitConverter.ToUInt32(data, 20);
        if (totItems > maxResults) hasMore = true;

        long maxPossible = (data.Length - 28) / 12;
        int count = (int)Math.Min(numItems, maxPossible);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < count && hits.Count < maxResults; i++)
        {
            int itemPos = 28 + i * 12;
            uint flags = BitConverter.ToUInt32(data, itemPos);
            uint fileNameOffset = BitConverter.ToUInt32(data, itemPos + 4);
            uint pathOffset = BitConverter.ToUInt32(data, itemPos + 8);

            string? name = ReadNullTerminatedUtf16(data, fileNameOffset);
            string? dir = ReadNullTerminatedUtf16(data, pathOffset);
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir)) continue;

            string fullPath;
            try { fullPath = Path.Combine(dir, name); }
            catch { continue; }

            if (IsNoisySystemPath(fullPath) || !seen.Add(fullPath)) continue;

            bool isDir = (flags & EVERYTHING_IPC_FOLDER) != 0;
            DateTime modTime = DateTime.MinValue;
            long sizeBytes = 0;
            try
            {
                if (isDir)
                {
                    modTime = Directory.GetLastWriteTime(fullPath);
                }
                else
                {
                    var fi = new FileInfo(fullPath);
                    if (fi.Exists)
                    {
                        modTime = fi.LastWriteTime;
                        sizeBytes = fi.Length;
                    }
                }
            }
            catch { }

            hits.Add(new SystemSearchHit(name, fullPath, dir, isDir, modTime, "Everything", sizeBytes));
        }
    }

    private static string? ReadNullTerminatedUtf16(byte[] data, uint offset)
    {
        if (offset < 28 || offset >= data.Length - 2) return null;
        int start = (int)offset;
        int pos = start;
        while (pos + 1 < data.Length)
        {
            if (data[pos] == 0 && data[pos + 1] == 0) break;
            pos += 2;
        }
        int byteLen = pos - start;
        if (byteLen <= 0) return null;
        return Encoding.Unicode.GetString(data, start, byteLen);
    }

    private static (List<SystemSearchHit> Hits, bool HasMore) QueryWindowsSearchIndex(
        string query,
        int maxResults,
        CancellationToken ct)
    {
        var hits = new List<SystemSearchHit>();
        bool hasMore = false;

        var tokens = query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(4)
            .ToList();
        if (tokens.Count == 0) return (hits, false);

        int fetchTop = maxResults + 15;
        string? containsWhere = BuildContainsWhereClause(tokens);
        string likeWhere = BuildLikeWhereClause(tokens);
        string selectPrefix = $"SELECT TOP {fetchTop} System.ItemNameDisplay, System.ItemUrl, System.ItemPathDisplay, System.Size, System.DateModified, System.ItemType FROM SystemIndex WHERE ";
        const string orderSuffix = " ORDER BY System.DateModified DESC";

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (ct.IsCancellationRequested) return (hits, false);
            bool failed = false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            lock (WinIndexConnLock)
            {
                try
                {
                    var conn = EnsureWarmConnectionLocked();
                    if (conn == null) return (hits, false);
                    ResetIdleCloseTimerLocked();

                    long stage1Ms = 0;
                    if (!string.IsNullOrEmpty(containsWhere) && !ct.IsCancellationRequested)
                    {
                        var sw1 = Stopwatch.StartNew();
                        ExecuteSystemIndexSqlLocked(conn, selectPrefix + containsWhere + orderSuffix, maxResults, seen, hits, ref hasMore, ct);
                        sw1.Stop();
                        stage1Ms = sw1.ElapsedMilliseconds;
                    }

                    // Stage 2 bounded fallback: only run LIKE when CONTAINS yielded fewer than 8 hits and finished quickly.
                    if (!ct.IsCancellationRequested && hits.Count < 8 && stage1Ms < 400 && !string.IsNullOrEmpty(likeWhere))
                    {
                        ExecuteSystemIndexSqlLocked(conn, selectPrefix + likeWhere + orderSuffix, maxResults, seen, hits, ref hasMore, ct);
                    }
                }
                catch
                {
                    failed = true;
                    CloseWarmConnectionLocked();
                }
                finally
                {
                    ResetIdleCloseTimerLocked();
                }
            }

            if (!failed) break;
            hits.Clear();
            hasMore = false;
        }

        return (hits, hasMore);
    }

    private static void ExecuteSystemIndexSqlLocked(
        object conn,
        string sql,
        int maxResults,
        HashSet<string> seen,
        List<SystemSearchHit> hits,
        ref bool hasMore,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        object? rs = null;
        try
        {
            rs = InvokeMethod(conn, "Execute", sql);
            if (rs == null) return;

            while (!ct.IsCancellationRequested)
            {
                object? eofObj = GetProperty(rs, "EOF");
                if (eofObj is true) break;

                object? fields = GetProperty(rs, "Fields");
                if (fields == null) break;

                string? name = ReadFieldString(fields, "System.ItemNameDisplay");
                string? itemUrl = ReadFieldString(fields, "System.ItemUrl");
                string? displayPath = ReadFieldString(fields, "System.ItemPathDisplay");
                string fullPath = NormalizeSystemIndexPath(itemUrl, displayPath);
                long sizeBytes = ReadFieldLong(fields, "System.Size");
                DateTime modTime = ReadFieldDateTime(fields, "System.DateModified");
                if (modTime > DateTime.MinValue)
                {
                    modTime = modTime.Kind == DateTimeKind.Local
                        ? modTime
                        : DateTime.SpecifyKind(modTime, DateTimeKind.Utc).ToLocalTime();
                }
                string? itemType = ReadFieldString(fields, "System.ItemType");

                if (!string.IsNullOrWhiteSpace(fullPath) && !IsNoisySystemPath(fullPath) && seen.Add(fullPath))
                {
                    if (hits.Count >= maxResults)
                    {
                        hasMore = true;
                        break;
                    }
                    bool isDir = string.Equals(itemType, "Directory", StringComparison.OrdinalIgnoreCase);
                    if (!isDir && sizeBytes <= 0)
                    {
                        try { var fi = new FileInfo(fullPath); if (fi.Exists) sizeBytes = fi.Length; } catch { }
                    }
                    string displayName = !string.IsNullOrWhiteSpace(name) ? name : Path.GetFileName(fullPath);
                    string dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
                    hits.Add(new SystemSearchHit(displayName, fullPath, dir, isDir, modTime, "WindowsIndex", sizeBytes));
                }

                InvokeMethod(rs, "MoveNext");
            }
        }
        finally
        {
            if (rs != null)
            {
                try { InvokeMethod(rs, "Close"); } catch { }
                try { Marshal.FinalReleaseComObject(rs); } catch { }
            }
        }
    }

    internal static string EscapeContainsTerm(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return string.Empty;
        return token
            .Replace("\"", string.Empty, StringComparison.Ordinal)
            .Replace("'", string.Empty, StringComparison.Ordinal)
            .Replace("*", string.Empty, StringComparison.Ordinal)
            .Trim();
    }

    internal static string? BuildContainsWhereClause(IReadOnlyList<string> tokens)
    {
        var clauses = new List<string>(tokens.Count);
        foreach (var tok in tokens)
        {
            string escaped = EscapeContainsTerm(tok);
            if (escaped.Length == 0) continue;
            clauses.Add($"CONTAINS(System.FileName, '\"{escaped}*\"')");
        }
        return clauses.Count == 0 ? null : string.Join(" AND ", clauses);
    }

    internal static string BuildLikeWhereClause(IReadOnlyList<string> tokens)
    {
        var clauses = new List<string>(tokens.Count);
        foreach (var tok in tokens)
        {
            string escaped = EscapeSqlLikeLiteral(tok);
            if (escaped.Length == 0) continue;
            clauses.Add($"System.FileName LIKE '%{escaped}%'");
        }
        return string.Join(" AND ", clauses);
    }

    private static string EscapeSqlLikeLiteral(string token)
    {
        return token
            .Replace("'", "''", StringComparison.Ordinal)
            .Replace("[", "[[]", StringComparison.Ordinal)
            .Replace("%", "[%]", StringComparison.Ordinal)
            .Replace("_", "[_]", StringComparison.Ordinal);
    }

    private static object? InvokeMethod(object target, string name, params object[] args)
        => target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args);

    private static object? GetProperty(object target, string name)
        => target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);

    private static void SetProperty(object target, string name, object value)
        => target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new[] { value });

    private static object? ReadFieldValue(object fields, string fieldName)
    {
        try
        {
            object? field = fields.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, fields, new object[] { fieldName });
            if (field == null) return null;
            return GetProperty(field, "Value");
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadFieldString(object fields, string fieldName)
    {
        var val = ReadFieldValue(fields, fieldName);
        return val is DBNull or null ? null : Convert.ToString(val);
    }

    private static string NormalizeSystemIndexPath(string? itemUrl, string? displayPath)
    {
        if (!string.IsNullOrWhiteSpace(itemUrl))
        {
            string raw = itemUrl.Trim();
            if (raw.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                string body = raw[5..];
                if (body.StartsWith("//", StringComparison.Ordinal) && !body.StartsWith("///", StringComparison.Ordinal))
                {
                    // UNC path: file://server/share/...
                    return body.Replace('/', '\\');
                }
                body = body.TrimStart('/');
                try { body = Uri.UnescapeDataString(body); } catch { }
                return body.Replace('/', '\\');
            }
        }
        return displayPath?.Trim() ?? string.Empty;
    }

    private static long ReadFieldLong(object fields, string fieldName)
    {
        var val = ReadFieldValue(fields, fieldName);
        if (val is long l) return l;
        if (val is int i) return i;
        if (val is ulong ul) return (long)Math.Min(ul, (ulong)long.MaxValue);
        if (val is uint ui) return ui;
        if (val is decimal dec) return (long)Math.Max(0, dec);
        if (val is double d && d >= 0) return (long)d;
        if (val != null && val is not DBNull && long.TryParse(Convert.ToString(val), out var parsed) && parsed >= 0) return parsed;
        return 0;
    }

    private static DateTime ReadFieldDateTime(object fields, string fieldName)
    {
        var val = ReadFieldValue(fields, fieldName);
        if (val is DateTime dt) return dt;
        if (val != null && val is not DBNull && DateTime.TryParse(Convert.ToString(val), out var parsed)) return parsed;
        return DateTime.MinValue;
    }
}
