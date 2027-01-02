using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using DeskWorkbench.Models;
using Microsoft.Win32;

namespace DeskWorkbench.Services;

public class WorkbenchConfig
{
    public List<string> PinnedPaths { get; set; } = new();
    public List<string> LeftShortcutOrder { get; set; } = new();

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 436;
    public double? WindowHeight { get; set; }
    public bool IsCollapsed { get; set; }

    public bool TakeoverNativeDesktop { get; set; } = false;
    public bool NativeSplitDesktop { get; set; } = true;
    public bool ShowDesktopBox { get; set; } = false;
    public int ConfigSchemaVersion { get; set; } = 0;
    public bool GroupLeftShortcuts { get; set; } = true;
    public string ThemeMode { get; set; } = "Auto"; // Auto | Light | Dark
    public bool AutoThemeByWallpaper { get; set; } = true;

    // P1 customization
    public double GlassOpacity { get; set; } = 0.48; // 0.10 .. 0.90 (default: balanced 48% glass)
    public double FontSizeBase { get; set; } = 12.5; // 11.5 | 12.5 | 13.5
    public int ArchiveStaleDays { get; set; } = 60;  // 30 | 60 | 90
    public bool EdgeAutoHide { get; set; } = false;
    public bool DoubleClickDesktopToggle { get; set; } = true;

    // WXWork active cache
    public string? WxWorkFileCacheRoot { get; set; }
    public bool WxWorkCachePinned { get; set; }

    // 2-source Wallpaper engine (Bing Daily + Windows Insider Official + Custom Local Folders)
    public bool WallpaperFeatureEnabled { get; set; } = true;
    public string WallpaperSourceMode { get; set; } = "Fusion"; // Fusion | Bing | Insider | Local | Favorites
    public string WallpaperAutoMode { get; set; } = "Manual";   // Manual | Daily | Every6Hours | Hourly
    public string? CurrentWallpaperPath { get; set; }
    public DateTime? LastWallpaperSwitchUtc { get; set; }
    public string? LastBingSyncDate { get; set; }
    public List<string> FavoriteWallpaperPaths { get; set; } = new();
    public List<string> CustomWallpaperFolders { get; set; } = new();

    // v3.7.0 自动分类规则引擎（默认关闭自动移动，避免擅自移动用户文件）
    public List<DesktopRule> ClassificationRules { get; set; } = new();
    public bool AutoApplyRulesOnNewDesktopFile { get; set; } = false;

    // v3.0 Multi-Box Desktop Mode (Fences-style roll-up, multi-edge dock, custom folder boxes)
    public bool MultiBoxMode { get; set; } = true;
    public string LayoutPreset { get; set; } = "TopRollup"; // TopRollup | RightVertical | RightTwoCol | SingleWindow
    public bool LockAllBoxes { get; set; } = false;
    public List<DeskBoxConfig> Boxes { get; set; } = new();

    // v3.4 熊猫烧香 · 现代国潮扁平版
    public bool TrayAnimationEnabled { get; set; } = true;
    public string? UpdateFeedUrl { get; set; }

    // v3.5.1 友好友善版：首次入殿引导 + 顶边/侧边微光感应线
    public bool HasCompletedOnboarding { get; set; } = false;
    public bool ShowEdgeHintGlow { get; set; } = true;

    // v3.6.0 GitHub 在线更新提醒
    public bool AutoCheckUpdates { get; set; } = true;
    public string? LastUpdateCheckDate { get; set; }
    public string? LastUpdateNotifiedVersion { get; set; }

    // v3.8.0 免费全盘搜索快捷键开关（方便 Listary/PowerToys 付费用户关闭防冲突）
    public bool EnableQuickSearchHotkey { get; set; } = true;
    // v3.11.0 双击 Ctrl 键呼出全局搜索（兼容 Listary 习惯，默认关闭防冲突）
    public bool EnableDoubleCtrlQuickSearch { get; set; } = false;

    // v3.8.1 浮动弹窗（融合壁纸中心 / 设置）自定义记忆尺寸
    public double? FloatingDrawerWidth { get; set; }
    public double? FloatingDrawerHeight { get; set; }

    // v3.12.0 默认优先使用熊猫烧香统一内置预览器（WebView2 + 原版排版 + 双击空格定位）
    public bool PreferBuiltInPreview { get; set; } = true;
    // v3.14.0-rc2 默认 100% 原格式优先（配合 Office COM 预热池提速 6~8 倍；裸机/异常自动无感切内置引擎，顶栏一键切换并记住偏好）
    public bool PreferFastOfficePreview { get; set; } = false;
    public bool DismissEverythingHint { get; set; } = false;

    // v3.10.0 高频打开频次（用于搜索排序自动加权，上限 120 条防膨胀）
    public Dictionary<string, int> FileOpenCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsFirstLaunch { get; set; }
}

public static class AppConfigService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "DeskWorkbench";

    public static readonly string ConfigDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskWorkbench");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");
    private static readonly string ConfigBackupPath = Path.Combine(ConfigDir, "config.json.bak");
    private static readonly string ConfigTempPath = Path.Combine(ConfigDir, "config.json.tmp");

    public static WorkbenchConfig Load()
        => LoadFromPaths(ConfigPath, ConfigBackupPath, allowSave: true, detectWxWork: true);

    internal static WorkbenchConfig LoadFromPaths(string configPath, string backupPath, bool allowSave = true, bool detectWxWork = true)
    {
        bool existedBefore = File.Exists(configPath) || File.Exists(backupPath);
        WorkbenchConfig? cfg = TryDeserializeConfig(configPath) ?? TryDeserializeConfig(backupPath);

        cfg ??= new WorkbenchConfig();
        cfg.IsFirstLaunch = !existedBefore;
        cfg.PinnedPaths ??= new List<string>();
        cfg.LeftShortcutOrder ??= new List<string>();
        cfg.FavoriteWallpaperPaths ??= new List<string>();
        cfg.CustomWallpaperFolders ??= new List<string>();
        cfg.ClassificationRules ??= new List<DesktopRule>();
        cfg.Boxes ??= new List<DeskBoxConfig>();
        cfg.FileOpenCounts = cfg.FileOpenCounts != null
            ? new Dictionary<string, int>(cfg.FileOpenCounts, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(cfg.ThemeMode)) cfg.ThemeMode = "Auto";
        if (cfg.WindowWidth is < 340 or > 720) cfg.WindowWidth = 436;
        if (cfg.FloatingDrawerWidth.HasValue) cfg.FloatingDrawerWidth = Math.Clamp(cfg.FloatingDrawerWidth.Value, 420, 1200);
        if (cfg.FloatingDrawerHeight.HasValue) cfg.FloatingDrawerHeight = Math.Clamp(cfg.FloatingDrawerHeight.Value, 420, 1200);
        cfg.GlassOpacity = Math.Clamp(cfg.GlassOpacity, 0.10, 0.90);
        cfg.FontSizeBase = Math.Clamp(cfg.FontSizeBase, 11.0, 14.5);
        if (cfg.ArchiveStaleDays is < 7 or > 365) cfg.ArchiveStaleDays = 60;
        if (cfg.WallpaperSourceMode is not ("Fusion" or "Bing" or "Insider" or "Local" or "Favorites")) cfg.WallpaperSourceMode = "Fusion";
        if (cfg.WallpaperAutoMode is not ("Manual" or "Daily" or "Every6Hours" or "Hourly")) cfg.WallpaperAutoMode = "Manual";
        if (cfg.LayoutPreset is not ("TopRollup" or "RightVertical" or "RightTwoCol" or "SingleWindow"))
        {
            cfg.LayoutPreset = cfg.MultiBoxMode ? "TopRollup" : "SingleWindow";
        }
        if (existedBefore && cfg.ConfigSchemaVersion >= 320 && !cfg.HasCompletedOnboarding)
        {
            cfg.HasCompletedOnboarding = true;
        }

        bool needSave = false;

        if (cfg.ConfigSchemaVersion < 3142)
        {
            cfg.PreferBuiltInPreview = true;
            cfg.PreferFastOfficePreview = false;
            cfg.ConfigSchemaVersion = 3142;
            needSave = true;
        }

        // LTS config hygiene: deduplicate & prune dead paths inside self-owned cache / user profile
        var userProfilePrefix = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (cfg.FavoriteWallpaperPaths.Count > 0)
        {
            var cleanedFavs = new List<string>(cfg.FavoriteWallpaperPaths.Count);
            var seenFav = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in cfg.FavoriteWallpaperPaths)
            {
                if (string.IsNullOrWhiteSpace(p) || !seenFav.Add(p)) { needSave = true; continue; }
                bool isSelfCache = p.StartsWith(ConfigDir, StringComparison.OrdinalIgnoreCase);
                if (isSelfCache && !File.Exists(p)) { needSave = true; continue; }
                cleanedFavs.Add(p);
            }
            if (cleanedFavs.Count != cfg.FavoriteWallpaperPaths.Count) cfg.FavoriteWallpaperPaths = cleanedFavs;
        }
        if (cfg.PinnedPaths.Count > 0)
        {
            var cleanedPins = new List<string>(cfg.PinnedPaths.Count);
            var seenPin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in cfg.PinnedPaths)
            {
                if (string.IsNullOrWhiteSpace(p) || !seenPin.Add(p)) { needSave = true; continue; }
                bool isUserProfile = !string.IsNullOrWhiteSpace(userProfilePrefix) &&
                                     p.StartsWith(userProfilePrefix, StringComparison.OrdinalIgnoreCase);
                if (isUserProfile && !File.Exists(p) && !Directory.Exists(p)) { needSave = true; continue; }
                cleanedPins.Add(p);
            }
            if (cleanedPins.Count != cfg.PinnedPaths.Count) cfg.PinnedPaths = cleanedPins;
        }
        if (cfg.LeftShortcutOrder.Count > 0)
        {
            var cleanedOrder = cfg.LeftShortcutOrder
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(200)
                .ToList();
            if (cleanedOrder.Count != cfg.LeftShortcutOrder.Count)
            {
                cfg.LeftShortcutOrder = cleanedOrder;
                needSave = true;
            }
        }

        if (detectWxWork)
        {
            if (!cfg.WxWorkCachePinned)
            {
                var bestRoot = DetectWxWorkCacheRoot();
                if (!string.IsNullOrWhiteSpace(bestRoot) &&
                    !string.Equals(bestRoot, cfg.WxWorkFileCacheRoot, StringComparison.OrdinalIgnoreCase))
                {
                    cfg.WxWorkFileCacheRoot = bestRoot;
                    needSave = true;
                }
            }
            else if (string.IsNullOrWhiteSpace(cfg.WxWorkFileCacheRoot) || !Directory.Exists(cfg.WxWorkFileCacheRoot))
            {
                cfg.WxWorkFileCacheRoot = DetectWxWorkCacheRoot();
                needSave = true;
            }
        }

        if (allowSave && needSave && File.Exists(configPath))
        {
            Save(cfg);
        }

        return cfg;
    }

    public static List<DeskBoxConfig> CreateDefaultTopRollupBoxes(Rect wa, bool showDesktopBox = false, bool hasWxWork = true)
    {
        double expH = Math.Clamp(Math.Floor(wa.Height * 0.68), 460, 740);
        double topY = wa.Top + 4;
        string downloadsTitle = hasWxWork ? "下载 / 企微" : "下载中心";

        if (!showDesktopBox)
        {
            double boxW = Math.Clamp(Math.Floor(wa.Width * 0.25), 360, 440);
            double gap = 28;
            double totalW = boxW * 2 + gap;
            double baseLeft = Math.Max(wa.Left + 160, wa.Left + Math.Floor((wa.Width - totalW) / 2.0));

            return new List<DeskBoxConfig>
            {
                new()
                {
                    Id = "recent",
                    Title = "最近打开",
                    Kind = "Recent",
                    Left = baseLeft,
                    Top = topY,
                    Width = boxW,
                    Height = expH,
                    IsRolledUp = false,
                    AutoRollUpOnLeave = true,
                    AutoHideDelayMs = 0,
                    EdgeDockMode = "Top",
                    SubFilter = "ALL",
                    IsVisible = true
                },
                new()
                {
                    Id = "desktop",
                    Title = "桌面文件",
                    Kind = "Desktop",
                    Left = baseLeft + Math.Floor(boxW * 0.5),
                    Top = topY,
                    Width = boxW,
                    Height = expH,
                    IsRolledUp = false,
                    AutoRollUpOnLeave = true,
                    AutoHideDelayMs = 0,
                    EdgeDockMode = "Top",
                    SubFilter = "ALL",
                    IsVisible = false
                },
                new()
                {
                    Id = "downloads",
                    Title = downloadsTitle,
                    Kind = "Downloads",
                    Left = baseLeft + boxW + gap,
                    Top = topY,
                    Width = boxW,
                    Height = expH,
                    IsRolledUp = false,
                    AutoRollUpOnLeave = true,
                    AutoHideDelayMs = 0,
                    EdgeDockMode = "Top",
                    SubFilter = "ALL",
                    IsVisible = true
                }
            };
        }

        double startX = wa.Left + 216;
        double rightMargin = 16;
        double gap3 = 12;
        double availW = Math.Max(900, wa.Right - startX - rightMargin);
        double boxW3 = Math.Clamp(Math.Floor((availW - gap3 * 2) / 3.0), 300, 440);
        double totalW3 = boxW3 * 3 + gap3 * 2;
        double baseLeft3 = Math.Max(startX, wa.Right - rightMargin - totalW3);

        return new List<DeskBoxConfig>
        {
            new()
            {
                Id = "recent",
                Title = "最近打开",
                Kind = "Recent",
                Left = baseLeft3,
                Top = topY,
                Width = boxW3,
                Height = expH,
                IsRolledUp = false,
                AutoRollUpOnLeave = true,
                AutoHideDelayMs = 0,
                EdgeDockMode = "Top",
                SubFilter = "ALL",
                IsVisible = true
            },
            new()
            {
                Id = "desktop",
                Title = "桌面文件",
                Kind = "Desktop",
                Left = baseLeft3 + boxW3 + gap3,
                Top = topY,
                Width = boxW3,
                Height = expH,
                IsRolledUp = false,
                AutoRollUpOnLeave = true,
                AutoHideDelayMs = 0,
                EdgeDockMode = "Top",
                SubFilter = "ALL",
                IsVisible = true
            },
            new()
            {
                Id = "downloads",
                Title = downloadsTitle,
                Kind = "Downloads",
                Left = baseLeft3 + (boxW3 + gap3) * 2,
                Top = topY,
                Width = boxW3,
                Height = expH,
                IsRolledUp = false,
                AutoRollUpOnLeave = true,
                AutoHideDelayMs = 0,
                EdgeDockMode = "Top",
                SubFilter = "ALL",
                IsVisible = true
            }
        };
    }

    public static void ApplyTopRollupPreset(List<DeskBoxConfig> boxes, Rect wa, bool showDesktopBox = false)
    {
        var defaults = CreateDefaultTopRollupBoxes(wa, showDesktopBox);
        var map = defaults.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
        int extraIdx = 0;

        foreach (var b in boxes)
        {
            if (map.TryGetValue(b.Id, out var d))
            {
                b.Left = d.Left;
                b.Top = d.Top;
                b.Width = d.Width;
                b.Height = d.Height;
                b.IsRolledUp = d.IsRolledUp;
                b.AutoRollUpOnLeave = d.AutoRollUpOnLeave;
                b.EdgeDockMode = d.EdgeDockMode;
                b.IsVisible = d.IsVisible;
            }
            else
            {
                b.Width = Math.Clamp(b.Width, 320, 420);
                b.Height = Math.Clamp(b.Height, 440, 660);
                b.Left = wa.Left + 220 + (extraIdx % 3) * (b.Width + 12);
                b.Top = wa.Top + 54 + (extraIdx / 3) * 48;
                b.IsRolledUp = true;
                b.AutoRollUpOnLeave = true;
                b.EdgeDockMode = "None";
                b.IsVisible = true;
                extraIdx++;
            }
        }
    }

    public static void ApplyRightTwoColPreset(List<DeskBoxConfig> boxes, Rect wa, bool showDesktopBox = false)
    {
        double colW = Math.Clamp(Math.Floor((wa.Width - 240) * 0.27), 340, 430);
        double gap = 10;
        double rightX = wa.Right - colW - 10;
        double leftColX = rightX - colW - gap;
        double fullH = Math.Max(520, wa.Height - 20);
        double halfH = Math.Max(260, Math.Floor((fullH - gap) / 2.0));
        double topY = wa.Top + 10;

        int extraIdx = 0;
        foreach (var b in boxes)
        {
            b.EdgeDockMode = "None";
            b.AutoRollUpOnLeave = false;
            b.IsRolledUp = false;

            if (b.Id.Equals("recent", StringComparison.OrdinalIgnoreCase))
            {
                b.IsVisible = true;
                b.Left = leftColX;
                b.Top = topY;
                b.Width = colW;
                b.Height = fullH;
            }
            else if (b.Id.Equals("desktop", StringComparison.OrdinalIgnoreCase))
            {
                b.IsVisible = showDesktopBox;
                b.Left = rightX;
                b.Top = topY;
                b.Width = colW;
                b.Height = halfH;
            }
            else if (b.Id.Equals("downloads", StringComparison.OrdinalIgnoreCase))
            {
                b.IsVisible = true;
                b.Left = rightX;
                b.Top = showDesktopBox ? (topY + halfH + gap) : topY;
                b.Width = colW;
                b.Height = showDesktopBox ? (fullH - halfH - gap) : fullH;
            }
            else
            {
                b.IsVisible = true;
                b.Left = Math.Max(wa.Left + 210, leftColX - colW - gap - extraIdx * 24);
                b.Top = topY + extraIdx * 44;
                b.Width = colW;
                b.Height = halfH;
                extraIdx++;
            }
        }
    }

    /// <summary>
    /// Multi-window vertical stack preset on the right side of the workspace (多窗口竖排).
    /// </summary>
    public static void ApplyRightVerticalPreset(List<DeskBoxConfig> boxes, Rect wa, bool showDesktopBox = false)
    {
        double colW = Math.Clamp(Math.Floor(wa.Width * 0.25), 360, 440);
        double gap = 10;
        double rightX = wa.Right - colW - 10;
        double topY = wa.Top + 10;
        double availH = Math.Max(480, wa.Height - 20);

        var visibleBoxes = new List<DeskBoxConfig>();
        foreach (var b in boxes)
        {
            if (b.Id.Equals("desktop", StringComparison.OrdinalIgnoreCase))
            {
                b.IsVisible = showDesktopBox;
            }
            else
            {
                b.IsVisible = true;
            }

            if (b.IsVisible) visibleBoxes.Add(b);
        }

        if (visibleBoxes.Count == 0) return;

        double eachH = Math.Max(200, Math.Floor((availH - gap * (visibleBoxes.Count - 1)) / visibleBoxes.Count));
        for (int i = 0; i < visibleBoxes.Count; i++)
        {
            var b = visibleBoxes[i];
            b.Left = rightX;
            b.Top = topY + i * (eachH + gap);
            b.Width = colW;
            b.Height = (i == visibleBoxes.Count - 1)
                ? Math.Max(200, (topY + availH) - b.Top)
                : eachH;
            b.EdgeDockMode = "None";
            b.AutoRollUpOnLeave = false;
            b.IsRolledUp = false;
        }
    }

    private static WorkbenchConfig? TryDeserializeConfig(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<WorkbenchConfig>(json);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(WorkbenchConfig config)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigTempPath, json);
            if (File.Exists(ConfigPath))
            {
                try { File.Copy(ConfigPath, ConfigBackupPath, overwrite: true); } catch { }
            }
            File.Move(ConfigTempPath, ConfigPath, overwrite: true);
        }
        catch { }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            var val = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return;
            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(RunValueName, $"\"{exePath}\"");
                }
            }
            else
            {
                if (key.GetValue(RunValueName) != null)
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
        }
        catch { }
    }

    public static void SyncAutoStartPathIfEnabled()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;

            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return;
            var raw = key.GetValue(RunValueName) as string;
            if (string.IsNullOrWhiteSpace(raw)) return;

            string existing = raw.Trim().Trim('"');
            if (!string.Equals(existing, exePath, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(RunValueName, $"\"{exePath}\"");
            }
        }
        catch { }
    }

    public static string? DetectWxWorkCacheRoot()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new[]
        {
            Path.Combine(userProfile, "iCloudDrive", "WXWork"),
            Path.Combine(userProfile, "Documents", "WXWork"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WXWork")
        }
        .Where(p => !string.IsNullOrWhiteSpace(p))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

        string? bestPath = null;
        DateTime bestNewestUtc = DateTime.MinValue;
        int bestCount = -1;

        foreach (var root in candidates)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(root); }
            catch { continue; }

            foreach (var sub in subs)
            {
                var cacheFile = Path.Combine(sub, "Cache", "File");
                if (!Directory.Exists(cacheFile)) continue;

                var (newestUtc, fileCount) = ProbeCacheFreshness(cacheFile);
                if (newestUtc > bestNewestUtc || (newestUtc == bestNewestUtc && fileCount > bestCount))
                {
                    bestNewestUtc = newestUtc;
                    bestCount = fileCount;
                    bestPath = cacheFile;
                }
            }
        }

        return bestPath;
    }

    public static (DateTime NewestFileUtc, int RecentFileCount) ProbeCacheFreshness(string cacheFileRoot)
    {
        DateTime newestUtc = DateTime.MinValue;
        int count = 0;

        try
        {
            var monthDirs = Directory.EnumerateDirectories(cacheFileRoot)
                .Select(d => new DirectoryInfo(d))
                .Where(d => !d.Name.Equals("Temp", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.Name.Length == 7 && d.Name[4] == '-' && char.IsDigit(d.Name[0]) ? 1 : 0)
                .ThenByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(d => d.LastWriteTimeUtc)
                .Take(6);

            foreach (var md in monthDirs)
            {
                foreach (var fi in md.EnumerateFiles())
                {
                    count++;
                    var wt = fi.LastWriteTimeUtc;
                    if (wt > newestUtc) newestUtc = wt;
                }
                if (newestUtc > DateTime.MinValue && count > 0)
                {
                    break;
                }
            }
        }
        catch { }

        return (newestUtc, count);
    }

    public static string ExtractWxWorkAccountLabel(string? cacheRoot)
    {
        if (string.IsNullOrWhiteSpace(cacheRoot)) return "未检测到";
        try
        {
            var di = new DirectoryInfo(cacheRoot);
            return di.Parent?.Parent?.Name ?? di.Name;
        }
        catch
        {
            return "未知账号";
        }
    }
}
