using System.IO;
using DeskWorkbench.Models;

namespace DeskWorkbench.Services;

public class FileAggregatorService : IDisposable
{
    private enum FileBucket
    {
        None = 0,
        Recent = 1,
        Desktop = 2,
        Downloads = 3
    }

    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly System.Threading.Timer _recentDebounceTimer;
    private readonly System.Threading.Timer _desktopDebounceTimer;
    private readonly System.Threading.Timer _downloadsDebounceTimer;
    private readonly System.Threading.Timer _shortcutsDebounceTimer;

    private readonly string _desktopDir;
    private readonly string _publicDesktopDir;
    private readonly string _downloadsDir;
    private readonly string _recentDir;
    private readonly string _officeRecentDir;
    private readonly string? _wxWorkCacheRoot;

    private static readonly string[] GameKeywords =
    {
        "fortnite", "epic games", "grand theft auto", "gta", "rockstar", "cities",
        "skylines", "paradox", "steam", "wegame", "ubisoft", "xbox", "battle.net"
    };

    private static readonly string[] RecentNoisePrefixes =
    {
        "ms-gamingoverlay", "ms-xbox", "ms-settings", "ms-photos", "ms-windows-store",
        "microsoft.windows.", "http_", "https_", "mailto_"
    };

    public string? WxWorkCacheRoot => _wxWorkCacheRoot;
    public int LastRecentNoiseSkipped { get; private set; }
    public string ActiveWxWorkAccountLabel => AppConfigService.ExtractWxWorkAccountLabel(_wxWorkCacheRoot);

    public event Action? RecentChanged;
    public event Action? DesktopChanged;
    public event Action<string>? DesktopFileCreated;
    public event Action? DownloadsChanged;
    public event Action? ShortcutsChanged;

    public FileAggregatorService(string? wxWorkCacheRoot, bool enableWatchers = true)
    {
        _desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        _publicDesktopDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        _downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        _recentDir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        _officeRecentDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Office", "Recent");
        _wxWorkCacheRoot = !string.IsNullOrWhiteSpace(wxWorkCacheRoot) && Directory.Exists(wxWorkCacheRoot)
            ? wxWorkCacheRoot
            : AppConfigService.DetectWxWorkCacheRoot();

        _recentDebounceTimer = new System.Threading.Timer(_ => RecentChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
        _desktopDebounceTimer = new System.Threading.Timer(_ => DesktopChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
        _downloadsDebounceTimer = new System.Threading.Timer(_ => DownloadsChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);
        _shortcutsDebounceTimer = new System.Threading.Timer(_ => ShortcutsChanged?.Invoke(), null, Timeout.Infinite, Timeout.Infinite);

        if (enableWatchers)
        {
            SetupWatchers();
        }
    }

    private void SetupWatchers()
    {
        WatchDirectory(_desktopDir, includeSubdirs: false, affectsShortcuts: true, bucket: FileBucket.Desktop);
        WatchDirectory(_publicDesktopDir, includeSubdirs: false, affectsShortcuts: true, bucket: FileBucket.None);
        WatchDirectory(_downloadsDir, includeSubdirs: false, affectsShortcuts: false, bucket: FileBucket.Downloads);
        WatchDirectory(_recentDir, includeSubdirs: false, affectsShortcuts: false, bucket: FileBucket.Recent);
        WatchDirectory(_officeRecentDir, includeSubdirs: false, affectsShortcuts: false, bucket: FileBucket.Recent);

        if (!string.IsNullOrWhiteSpace(_wxWorkCacheRoot) && Directory.Exists(_wxWorkCacheRoot))
        {
            WatchDirectory(_wxWorkCacheRoot, includeSubdirs: true, affectsShortcuts: false, bucket: FileBucket.Downloads);
        }
    }

    private void WatchDirectory(string path, bool includeSubdirs, bool affectsShortcuts, FileBucket bucket)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            var fsw = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = includeSubdirs,
                InternalBufferSize = 32768,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };

            void OnEvent(string? fullPath)
            {
                if (affectsShortcuts)
                {
                    var ext = Path.GetExtension(fullPath ?? "").ToLowerInvariant();
                    if (string.IsNullOrEmpty(ext) || ext is ".lnk" or ".url")
                    {
                        _shortcutsDebounceTimer.Change(400, Timeout.Infinite);
                    }
                }
                switch (bucket)
                {
                    case FileBucket.Recent:
                        _recentDebounceTimer.Change(500, Timeout.Infinite);
                        break;
                    case FileBucket.Desktop:
                        _desktopDebounceTimer.Change(450, Timeout.Infinite);
                        break;
                    case FileBucket.Downloads:
                        _downloadsDebounceTimer.Change(500, Timeout.Infinite);
                        break;
                }
            }

            fsw.Created += (_, e) =>
            {
                OnEvent(e.FullPath);
                if (bucket == FileBucket.Desktop && !string.IsNullOrWhiteSpace(e.FullPath) && !ShouldIgnoreFileName(Path.GetFileName(e.FullPath)))
                {
                    DesktopFileCreated?.Invoke(e.FullPath);
                }
            };
            fsw.Changed += (_, e) => OnEvent(e.FullPath);
            fsw.Deleted += (_, e) => OnEvent(e.FullPath);
            fsw.Renamed += (_, e) =>
            {
                OnEvent(e.OldFullPath);
                OnEvent(e.FullPath);
                // Browser downloads finalize via temp suffix -> final filename rename
                if (bucket == FileBucket.Desktop &&
                    !string.IsNullOrWhiteSpace(e.FullPath) &&
                    IsTransientDownloadTemp(e.OldFullPath) &&
                    !IsTransientDownloadTemp(e.FullPath))
                {
                    DesktopFileCreated?.Invoke(e.FullPath);
                }
            };
            fsw.Error += (_, _) =>
            {
                OnEvent(null);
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

    public List<AppShortcutEntry> LoadDesktopShortcuts(bool groupByCategory = true, IReadOnlyList<string>? customOrder = null)
    {
        var items = new List<AppShortcutEntry>();

        items.Add(new AppShortcutEntry
        {
            DisplayName = "此电脑",
            SystemKind = SystemShortcutKind.ThisPC,
            Category = "系统",
            Icon = IconHelper.GetStockIcon(isRecycleBin: false, targetSize: 48)
        });

        bool rbEmpty = NativeDesktopService.IsRecycleBinEmpty();
        items.Add(new AppShortcutEntry
        {
            DisplayName = "回收站",
            SystemKind = SystemShortcutKind.RecycleBin,
            Category = "系统",
            Icon = IconHelper.GetStockIcon(isRecycleBin: true, recycleEmpty: rbEmpty, targetSize: 48)
        });

        var rawShortcuts = new List<(string FullPath, bool IsPublic)>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void CollectFrom(string dir, bool isPublic)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            try
            {
                foreach (var fp in Directory.EnumerateFiles(dir))
                {
                    var ext = Path.GetExtension(fp).ToLowerInvariant();
                    if (ext is not (".lnk" or ".url")) continue;
                    var fi = new FileInfo(fp);
                    if ((fi.Attributes & FileAttributes.Hidden) != 0) continue;
                    var display = Path.GetFileNameWithoutExtension(fp);
                    if (seenNames.Add(display))
                    {
                        rawShortcuts.Add((fp, isPublic));
                    }
                }
            }
            catch { }
        }

        CollectFrom(_desktopDir, isPublic: false);
        CollectFrom(_publicDesktopDir, isPublic: true);

        var lnkTargets = ShellLinkResolver.ResolveBatch(
            rawShortcuts.Where(x => x.FullPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).Select(x => x.FullPath));

        var appEntries = new List<AppShortcutEntry>();
        foreach (var (fp, isPublic) in rawShortcuts)
        {
            var display = Path.GetFileNameWithoutExtension(fp);
            string target = fp.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                ? (lnkTargets.TryGetValue(fp, out var t) ? t : "")
                : (ShellLinkResolver.ResolveUrlTarget(fp) ?? "");

            bool isGame = IsGameShortcut(display, target, fp);
            appEntries.Add(new AppShortcutEntry
            {
                DisplayName = display,
                FullPath = fp,
                TargetPath = target,
                IsPublic = isPublic,
                Category = isGame ? "游戏" : "常用",
                Icon = IconHelper.GetIcon(fp, isDirectory: false, targetSize: 48)
            });
        }

        if (groupByCategory)
        {
            items.AddRange(appEntries
                .OrderBy(a => a.Category == "游戏" ? 1 : 0)
                .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase));
        }
        else
        {
            items.AddRange(appEntries.OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase));
        }

        if (customOrder != null && customOrder.Count > 0)
        {
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < customOrder.Count; i++)
            {
                if (!rank.ContainsKey(customOrder[i])) rank[customOrder[i]] = i;
            }
            items = items
                .Select((entry, idx) => (Entry: entry, Rank: rank.TryGetValue(entry.OrderKey, out int r) ? r : 100000 + idx))
                .OrderBy(x => x.Rank)
                .Select(x => x.Entry)
                .ToList();
        }

        return items;
    }

    private static bool IsGameShortcut(string name, string target, string fullPath)
    {
        if (fullPath.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) return true;
        string combined = (name + " " + target).ToLowerInvariant();
        foreach (var kw in GameKeywords)
        {
            if (combined.Contains(kw, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public List<FileEntry> LoadRecentEntries(HashSet<string> pinnedSet, int maxCount = 90)
    {
        var linkSources = new List<FileInfo>();
        int noiseSkipped = 0;

        CollectRecentLinks(_recentDir, linkSources, ref noiseSkipped, maxRaw: 600);
        CollectRecentLinks(_officeRecentDir, linkSources, ref noiseSkipped, maxRaw: 80);
        LastRecentNoiseSkipped = noiseSkipped;

        var orderedLinks = linkSources.OrderByDescending(f => f.LastWriteTime).ToList();
        var dedup = new Dictionary<string, (DateTime Opened, FileInfo Target)>(StringComparer.OrdinalIgnoreCase);

        const int chunkSize = 60;
        for (int i = 0; i < orderedLinks.Count && dedup.Count < maxCount; i += chunkSize)
        {
            var chunk = orderedLinks.Skip(i).Take(chunkSize).ToList();
            var resolvedMap = ShellLinkResolver.ResolveBatch(chunk.Select(f => f.FullName));

            foreach (var lnk in chunk)
            {
                if (!resolvedMap.TryGetValue(lnk.FullName, out var targetPath) || string.IsNullOrWhiteSpace(targetPath)) continue;
                if (!File.Exists(targetPath)) continue;

                var name = Path.GetFileName(targetPath);
                if (ShouldIgnoreFileName(name)) continue;

                var ext = Path.GetExtension(targetPath).ToLowerInvariant();
                if (ext is ".lnk" or ".url" or ".tmp" or ".ini") continue;

                if (!dedup.TryGetValue(targetPath, out var existing) || lnk.LastWriteTime > existing.Opened)
                {
                    try
                    {
                        var fi = new FileInfo(targetPath);
                        dedup[targetPath] = (lnk.LastWriteTime, fi);
                    }
                    catch { }
                }

                if (dedup.Count >= maxCount) break;
            }
        }

        var results = new List<FileEntry>(Math.Min(maxCount, dedup.Count));
        foreach (var kv in dedup.OrderByDescending(x => x.Value.Opened).Take(maxCount))
        {
            var opened = kv.Value.Opened;
            var fi = kv.Value.Target;
            var editStatus = ClassifyEditStatus(fi.CreationTime, fi.LastWriteTime, opened);

            results.Add(BuildFileEntry(fi, pinnedSet, showOpenedTime: true, openedTime: opened, editStatus: editStatus));
        }

        return results;
    }

    /// <summary>
    /// Accurate 3-state edit classification:
    /// - Freshly downloaded/copied files typically have (LastWriteTime - CreationTime) &lt;= 15s -> ViewOnly ("仅查看").
    /// - Files edited since creation/download (>15s delta):
    ///   - If LastWriteTime >= OpenedTime - 2min -> ModifiedThisOpen ("本次修改").
    ///   - Otherwise -> EditedPreviously ("曾修改").
    /// </summary>
    public static FileEditStatus ClassifyEditStatus(DateTime created, DateTime modified, DateTime opened)
    {
        double writeMinusCreateSec = (modified - created).TotalSeconds;
        if (writeMinusCreateSec <= 15.0)
        {
            return FileEditStatus.ViewOnly;
        }

        if (opened > DateTime.MinValue && modified >= opened.AddMinutes(-2))
        {
            return FileEditStatus.ModifiedThisOpen;
        }

        return FileEditStatus.EditedPreviously;
    }

    public List<FileEntry> LoadDesktopEntries(HashSet<string> pinnedSet)
    {
        var results = new List<FileEntry>();
        if (!Directory.Exists(_desktopDir)) return results;

        try
        {
            foreach (var dirPath in Directory.EnumerateDirectories(_desktopDir))
            {
                try
                {
                    var di = new DirectoryInfo(dirPath);
                    if ((di.Attributes & FileAttributes.Hidden) != 0) continue;
                    var effectiveTime = di.LastWriteTime > di.CreationTime ? di.LastWriteTime : di.CreationTime;
                    results.Add(new FileEntry
                    {
                        FullPath = di.FullName,
                        Name = di.Name,
                        DirectoryPath = _desktopDir,
                        Extension = "",
                        IsDirectory = true,
                        ModifiedTime = effectiveTime,
                        CreatedTime = di.CreationTime,
                        SourceTag = "桌面",
                        IsPinned = pinnedSet.Contains(di.FullName),
                        ShowOpenedTime = false,
                        Icon = IconHelper.GetIcon(di.FullName, isDirectory: true, targetSize: 24)
                    });
                }
                catch { }
            }

            foreach (var filePath in Directory.EnumerateFiles(_desktopDir))
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if ((fi.Attributes & FileAttributes.Hidden) != 0) continue;
                    var ext = fi.Extension.ToLowerInvariant();
                    if (ext is ".lnk" or ".url" or ".ini") continue;
                    if (ShouldIgnoreFileName(fi.Name)) continue;

                    results.Add(BuildFileEntry(fi, pinnedSet, showOpenedTime: false, openedTime: DateTime.MinValue, editStatus: FileEditStatus.ViewOnly));
                }
                catch { }
            }
        }
        catch { }

        return results
            .OrderByDescending(e => e.ModifiedTime > e.CreatedTime ? e.ModifiedTime : e.CreatedTime)
            .ToList();
    }

    public List<FileEntry> LoadCustomFolderEntries(string folderPath, HashSet<string> pinnedSet, int maxCount = 150)
    {
        var results = new List<FileEntry>();
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return results;

        string folderTag = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(folderTag)) folderTag = "目录";
        if (folderTag.Length > 6) folderTag = folderTag.Substring(0, 6);

        try
        {
            foreach (var dirPath in Directory.EnumerateDirectories(folderPath))
            {
                try
                {
                    var di = new DirectoryInfo(dirPath);
                    if ((di.Attributes & FileAttributes.Hidden) != 0) continue;
                    var effectiveTime = di.LastWriteTime > di.CreationTime ? di.LastWriteTime : di.CreationTime;
                    results.Add(new FileEntry
                    {
                        FullPath = di.FullName,
                        Name = di.Name,
                        DirectoryPath = folderPath,
                        Extension = "",
                        IsDirectory = true,
                        ModifiedTime = effectiveTime,
                        CreatedTime = di.CreationTime,
                        SourceTag = folderTag,
                        IsPinned = pinnedSet.Contains(di.FullName),
                        ShowOpenedTime = false,
                        Icon = IconHelper.GetIcon(di.FullName, isDirectory: true, targetSize: 24)
                    });
                }
                catch { }
            }

            foreach (var filePath in Directory.EnumerateFiles(folderPath))
            {
                try
                {
                    var fi = new FileInfo(filePath);
                    if ((fi.Attributes & FileAttributes.Hidden) != 0) continue;
                    if (ShouldIgnoreFileName(fi.Name)) continue;

                    var entry = BuildFileEntry(fi, pinnedSet, showOpenedTime: false, openedTime: DateTime.MinValue, editStatus: FileEditStatus.ViewOnly);
                    entry.SourceTag = folderTag;
                    results.Add(entry);
                }
                catch { }
            }
        }
        catch { }

        return results
            .OrderByDescending(e => e.ModifiedTime > e.CreatedTime ? e.ModifiedTime : e.CreatedTime)
            .Take(maxCount)
            .ToList();
    }

    public List<FileEntry> LoadDownloadsAndWxWorkEntries(HashSet<string> pinnedSet, int maxCount = 120)
    {
        var rawFiles = new List<FileInfo>();

        if (Directory.Exists(_downloadsDir))
        {
            try
            {
                foreach (var fp in Directory.EnumerateFiles(_downloadsDir))
                {
                    try
                    {
                        var fi = new FileInfo(fp);
                        if ((fi.Attributes & FileAttributes.Hidden) != 0) continue;
                        if (ShouldIgnoreFileName(fi.Name)) continue;
                        if (fi.Extension.Equals(".ini", StringComparison.OrdinalIgnoreCase)) continue;
                        rawFiles.Add(fi);
                    }
                    catch { }
                }
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(_wxWorkCacheRoot) && Directory.Exists(_wxWorkCacheRoot))
        {
            try
            {
                var monthDirs = Directory.EnumerateDirectories(_wxWorkCacheRoot)
                    .Select(d => new DirectoryInfo(d))
                    .Where(d => !d.Name.Equals("Temp", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(d => d.Name.Length == 7 && d.Name[4] == '-' && char.IsDigit(d.Name[0]) ? 1 : 0)
                    .ThenByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenByDescending(d => d.LastWriteTimeUtc)
                    .Take(2);

                foreach (var md in monthDirs)
                {
                    foreach (var fp in Directory.EnumerateFiles(md.FullName))
                    {
                        try
                        {
                            var fi = new FileInfo(fp);
                            if (ShouldIgnoreFileName(fi.Name)) continue;
                            rawFiles.Add(fi);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        return rawFiles
            .OrderByDescending(f => f.LastWriteTime > f.CreationTime ? f.LastWriteTime : f.CreationTime)
            .Take(maxCount)
            .Select(fi => BuildFileEntry(fi, pinnedSet, showOpenedTime: false, openedTime: DateTime.MinValue, editStatus: FileEditStatus.ViewOnly))
            .ToList();
    }

    public List<FileEntry> LoadPinnedEntries(IEnumerable<string> pinnedPaths)
    {
        var results = new List<FileEntry>();
        var pinnedSet = new HashSet<string>(pinnedPaths, StringComparer.OrdinalIgnoreCase);

        foreach (var path in pinnedPaths)
        {
            try
            {
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    results.Add(BuildFileEntry(fi, pinnedSet, showOpenedTime: false, openedTime: DateTime.MinValue, editStatus: FileEditStatus.ViewOnly));
                }
                else if (Directory.Exists(path))
                {
                    var di = new DirectoryInfo(path);
                    results.Add(new FileEntry
                    {
                        FullPath = di.FullName,
                        Name = di.Name,
                        DirectoryPath = di.Parent?.FullName ?? "",
                        IsDirectory = true,
                        ModifiedTime = di.LastWriteTime,
                        CreatedTime = di.CreationTime,
                        SourceTag = ClassifySourceTag(di.FullName),
                        IsPinned = true,
                        Icon = IconHelper.GetIcon(di.FullName, true, targetSize: 24)
                    });
                }
            }
            catch { }
        }

        return results;
    }

    public (int MovedCount, string ArchiveDir) ArchiveStaleDesktopFiles(int daysOld = 60)
    {
        string archiveRoot = Path.Combine(_desktopDir, "00_历史归档");
        var cutoff = DateTime.Now.AddDays(-daysOld);
        int moved = 0;

        foreach (var fp in Directory.EnumerateFiles(_desktopDir))
        {
            try
            {
                var fi = new FileInfo(fp);
                if ((fi.Attributes & FileAttributes.Hidden) != 0) continue;
                var ext = fi.Extension.ToLowerInvariant();
                if (ext is ".lnk" or ".url" or ".ini") continue;
                if (ShouldIgnoreFileName(fi.Name)) continue;

                var latest = fi.LastWriteTime > fi.CreationTime ? fi.LastWriteTime : fi.CreationTime;
                if (latest >= cutoff) continue;

                string sub = ext switch
                {
                    ".xlsx" or ".xls" or ".csv" => "表格",
                    ".doc" or ".docx" or ".ppt" or ".pptx" or ".pdf" or ".txt" or ".md" => "文档与PPT",
                    ".exe" or ".msi" or ".dmg" or ".zip" or ".rar" or ".7z" or ".gz" or ".tar" => "安装包与压缩包",
                    ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".html" or ".htm" => "图片与网页",
                    _ => "其他文件"
                };

                string targetDir = Path.Combine(archiveRoot, sub);
                Directory.CreateDirectory(targetDir);
                string destPath = Path.Combine(targetDir, fi.Name);
                if (File.Exists(destPath))
                {
                    string baseName = Path.GetFileNameWithoutExtension(fi.Name);
                    destPath = Path.Combine(targetDir, $"{baseName}_{fi.LastWriteTime:yyyyMMdd}{fi.Extension}");
                }

                File.Move(fi.FullName, destPath);
                moved++;
            }
            catch { }
        }

        return (moved, archiveRoot);
    }

    private FileEntry BuildFileEntry(FileInfo fi, HashSet<string> pinnedSet, bool showOpenedTime, DateTime openedTime, FileEditStatus editStatus)
    {
        return new FileEntry
        {
            FullPath = fi.FullName,
            Name = fi.Name,
            DirectoryPath = fi.DirectoryName ?? string.Empty,
            Extension = fi.Extension.ToLowerInvariant(),
            IsDirectory = false,
            OpenedTime = openedTime,
            ModifiedTime = fi.LastWriteTime,
            CreatedTime = fi.CreationTime,
            SizeBytes = fi.Length,
            SourceTag = ClassifySourceTag(fi.FullName),
            EditStatus = editStatus,
            ShowOpenedTime = showOpenedTime,
            IsPinned = pinnedSet.Contains(fi.FullName),
            Icon = IconHelper.GetIcon(fi.FullName, isDirectory: false, targetSize: 24)
        };
    }

    private string ClassifySourceTag(string fullPath)
    {
        if (fullPath.StartsWith(_desktopDir, StringComparison.OrdinalIgnoreCase))
            return "桌面";

        if (fullPath.Contains("WXWork", StringComparison.OrdinalIgnoreCase))
            return "企微";

        if (fullPath.StartsWith(_downloadsDir, StringComparison.OrdinalIgnoreCase))
            return "下载";

        if (fullPath.Contains("WeChat", StringComparison.OrdinalIgnoreCase) || fullPath.Contains("Weixin", StringComparison.OrdinalIgnoreCase))
            return "微信";

        if (fullPath.Contains("Documents", StringComparison.OrdinalIgnoreCase) || fullPath.Contains("OneDrive", StringComparison.OrdinalIgnoreCase))
            return "文档";

        return "其他";
    }

    private static void CollectRecentLinks(string dir, List<FileInfo> dest, ref int noiseSkipped, int maxRaw)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            var files = new DirectoryInfo(dir)
                .EnumerateFiles("*.lnk")
                .OrderByDescending(f => f.LastWriteTime);

            int added = 0;
            foreach (var f in files)
            {
                if (IsRecentNoiseLink(f.Name))
                {
                    noiseSkipped++;
                    continue;
                }
                dest.Add(f);
                added++;
                if (added >= maxRaw) break;
            }
        }
        catch { }
    }

    private static bool IsRecentNoiseLink(string lnkFileName)
    {
        foreach (var prefix in RecentNoisePrefixes)
        {
            if (lnkFileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsTransientDownloadTemp(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path);
        return ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".part", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".download", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".partial", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldIgnoreFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name.StartsWith("~$", StringComparison.Ordinal)) return true;
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public void Dispose()
    {
        _recentDebounceTimer.Dispose();
        _desktopDebounceTimer.Dispose();
        _downloadsDebounceTimer.Dispose();
        _shortcutsDebounceTimer.Dispose();
        foreach (var fsw in _watchers)
        {
            try { fsw.Dispose(); } catch { }
        }
        _watchers.Clear();
    }
}
