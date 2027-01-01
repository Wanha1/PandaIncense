using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using DeskWorkbench.Models;
using DeskWorkbench.Services;

namespace DeskWorkbench;

public partial class App : System.Windows.Application
{
    private static Mutex? _singleInstanceMutex;
    private static bool _ownsSingleInstanceMutex;
    private static int _mutexOwnerThreadId;
    private static readonly object LogLock = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
        {
            DesktopWindowHelper.BroadcastGracefulExitMessage();
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)))
        {
            string? outPath = e.Args
                .FirstOrDefault(a => a.StartsWith("--selftest-out=", StringComparison.OrdinalIgnoreCase))
                ?.Substring("--selftest-out=".Length);
            RunSelfTest(outPath);
            Shutdown(0);
            return;
        }

        var waitArg = e.Args.FirstOrDefault(a => a.StartsWith("--wait-pid=", StringComparison.OrdinalIgnoreCase));
        if (waitArg != null && int.TryParse(waitArg.Substring("--wait-pid=".Length), out int oldPid))
        {
            try
            {
                using var oldProc = Process.GetProcessById(oldPid);
                oldProc.WaitForExit(4000);
            }
            catch { }
            Thread.Sleep(250);
        }

        DispatcherUnhandledException += (_, args) =>
        {
            LogError("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogError("UnhandledException", ex);
            NativeDesktopService.RestoreNativeIcons();
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogError("UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            NativeDesktopService.RestoreNativeIcons();
        };

        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, "Global\\DeskWorkbench_SingleInstance_Mutex_v2", out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            _singleInstanceMutex = new Mutex(true, "Local\\DeskWorkbench_SingleInstance_Mutex_v2", out createdNew);
        }
        _ownsSingleInstanceMutex = createdNew;
        _mutexOwnerThreadId = Environment.CurrentManagedThreadId;
        if (!createdNew)
        {
            DesktopWindowHelper.BroadcastPeekMessage();
            Shutdown();
            return;
        }

        base.OnStartup(e);
        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Start();
    }

    private static void RunSelfTest(string? customOutPath)
    {
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();

        bool isElevated = false;
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            isElevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { }

        var cfg = AppConfigService.Load();
        using var agg = new FileAggregatorService(cfg.WxWorkFileCacheRoot, enableWatchers: false);
        var wpSvc = new WallpaperService();
        var pinned = new HashSet<string>(cfg.PinnedPaths, StringComparer.OrdinalIgnoreCase);

        var t0 = sw.ElapsedMilliseconds;
        var recent = agg.LoadRecentEntries(pinned, 90);
        var tRecent = sw.ElapsedMilliseconds - t0;

        var desktop = agg.LoadDesktopEntries(pinned);
        var downloads = agg.LoadDownloadsAndWxWorkEntries(pinned, 120);
        var shortcuts = agg.LoadDesktopShortcuts(cfg.GroupLeftShortcuts, cfg.LeftShortcutOrder);
        var startMenuApps = SystemSearchService.GetStartMenuApps(forceRefresh: true);
        var diskSearchTest = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            return await SystemSearchService.SearchFullDiskAsync("pdf", 5, cts.Token).ConfigureAwait(false);
        }).GetAwaiter().GetResult();

        var (bingSync, localInsAdded, catalogCount) = Task.Run(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var b = await wpSvc.SyncBingDailyAsync(8, cts.Token).ConfigureAwait(false);
            int insLocal = wpSvc.SyncLocalInsiderOnly();
            var catalog = await wpSvc.DiscoverOfficialInsiderPacksAsync(forceRefresh: false, cts.Token).ConfigureAwait(false);
            return (b, insLocal, catalog.Count);
        }).GetAwaiter().GetResult();
        var allWps = wpSvc.LoadAllWallpapers(cfg.CurrentWallpaperPath, customFolders: cfg.CustomWallpaperFolders);
        int bingCount = allWps.Count(x => x.Source == WallpaperSourceKind.Bing);
        int insiderCount = allWps.Count(x => x.Source == WallpaperSourceKind.WindowsInsider);
        int localWpCount = allWps.Count(x => x.Source == WallpaperSourceKind.LocalFolder);
        using var layoutSvc = new NativeDesktopLayoutService();
        int presetDryRun = DesktopRuleService.ApplyRulesToDesktop(
            cfg.ClassificationRules.Count > 0 ? cfg.ClassificationRules : DesktopRuleService.CreateDefaultPresetRules(),
            dryRun: true).Count;

        var screen = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 2560, 1528);
        double scale = 1.5;
        try
        {
            using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            if (g.DpiX > 0) scale = g.DpiX / 96.0;
        }
        catch { }
        double waH = screen.Height / scale;
        double waW = screen.Width / scale;
        double availLeftH = Math.Max(300, waH - 20.0);
        int rowsPerCol = Math.Max(1, (int)Math.Floor(availLeftH / 85.0));
        int colsNeeded = Math.Clamp((int)Math.Ceiling(shortcuts.Count / (double)rowsPerCol), 1, 4);

        var cutoff = DateTime.Now.AddDays(-cfg.ArchiveStaleDays);
        int staleCount = desktop.Count(x => !x.IsDirectory && (x.ModifiedTime > x.CreatedTime ? x.ModifiedTime : x.CreatedTime) < cutoff);

        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        var proc = Process.GetCurrentProcess();

        sb.AppendLine($"=== {AppInfo.AppName} ({AppInfo.AppEnglishName}) {AppInfo.Version} SELFTEST ===");
        sb.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"IsElevated: {isElevated}");
        sb.AppendLine($"DPI Scale: {scale:F2} | Physical WorkArea: {screen.Width}x{screen.Height} | Logical: {waW:F1}x{waH:F1}");
        sb.AppendLine($"Memory: WS={proc.WorkingSet64 / 1048576.0:F1}MB | Private={proc.PrivateMemorySize64 / 1048576.0:F1}MB | ManagedHeap={GC.GetTotalMemory(false) / 1048576.0:F1}MB");
        sb.AppendLine($"Config: NativeSplit={cfg.NativeSplitDesktop} | ShowDesktopBox={cfg.ShowDesktopBox} | Takeover={cfg.TakeoverNativeDesktop} | MultiBoxMode={cfg.MultiBoxMode} | LayoutPreset={cfg.LayoutPreset} | TrayAnim={cfg.TrayAnimationEnabled} | WallpaperEnabled={cfg.WallpaperFeatureEnabled} | LockAllBoxes={cfg.LockAllBoxes} | Opacity={cfg.GlassOpacity:F2} | Font={cfg.FontSizeBase:F1} | DblClickToggle={cfg.DoubleClickDesktopToggle}");
        var previewBoxes = cfg.Boxes.Count > 0 ? cfg.Boxes : AppConfigService.CreateDefaultTopRollupBoxes(new Rect(0, 0, waW, waH), cfg.ShowDesktopBox);
        sb.AppendLine($"Boxes ({previewBoxes.Count}):");
        foreach (var b in previewBoxes)
        {
            sb.AppendLine($"  [{b.Kind}] {b.Title} | Pos=({b.Left:F0},{b.Top:F0}) Size={b.Width:F0}x{b.Height:F0} | RollUp={b.IsRolledUp}/Auto={b.AutoRollUpOnLeave} | EdgeDock={b.EdgeDockMode}");
        }
        var sampleCustom = agg.LoadCustomFolderEntries(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), pinned, 20);
        sb.AppendLine($"CustomFolderSample (Documents): Count={sampleCustom.Count}");
        sb.AppendLine($"WXWork Account: {agg.ActiveWxWorkAccountLabel} | Root={agg.WxWorkCacheRoot}");
        sb.AppendLine($"Recent: Count={recent.Count} | NoiseSkipped={agg.LastRecentNoiseSkipped} | LoadMs={tRecent}");
        sb.AppendLine($"Desktop: Count={desktop.Count} | Stale>{cfg.ArchiveStaleDays}d={staleCount}");
        sb.AppendLine($"Downloads+WXWork: Count={downloads.Count} (WXWork={downloads.Count(x => x.SourceTag == "企微")}, Downloads={downloads.Count(x => x.SourceTag == "下载")})");
        sb.AppendLine($"LeftApps: Count={shortcuts.Count} | RowsPerCol={rowsPerCol} | ColsNeeded={colsNeeded} | Width={colsNeeded * 88 + 4} DIP ({(colsNeeded * 88 + 4) * scale:F0} px)");
        sb.AppendLine($"StartMenuApps: Count={startMenuApps.Count}");
        var evP = PluginManagerService.ProbeEverything();
        var qlP = PluginManagerService.ProbeQuickLook();
        sb.AppendLine($"Plugins: Everything={evP.IsInstalled}/{evP.IsRunning} | QuickLook={qlP.IsInstalled}/{qlP.IsRunning} | Listary={PluginManagerService.IsListaryPresent()}");
        sb.AppendLine($"FullDiskSearch(pdf): Engine={diskSearchTest.EngineUsed} | Hits={diskSearchTest.Hits.Count} | HasMore={diskSearchTest.HasMore}");
        foreach (var h in diskSearchTest.Hits.Take(3))
        {
            sb.AppendLine($"  [{h.EngineTag}] {h.ModifiedTime:yyyy-MM-dd HH:mm} | {h.Name} -> {h.DirectoryPath}");
        }
        sb.AppendLine($"Wallpapers: Total={allWps.Count} (Bing={bingCount}, WinInsider={insiderCount}, Local={localWpCount}, Folders={cfg.CustomWallpaperFolders.Count}) | Enabled={cfg.WallpaperFeatureEnabled} | Mode={cfg.WallpaperSourceMode}/{cfg.WallpaperAutoMode}");
        sb.AppendLine($"Snapshots: HasUndo={layoutSvc.HasUndoSnapshot} | ManualCount={layoutSvc.GetManualSnapshots().Count} | RulesCount={cfg.ClassificationRules.Count} | AutoRule={cfg.AutoApplyRulesOnNewDesktopFile} | PresetDryRunMatches={presetDryRun}");
        sb.AppendLine($"  BingSync: {bingSync.Summary}");
        sb.AppendLine($"  InsiderLocalAdded: {localInsAdded} | OnDemandCatalogPacks: {catalogCount}");
        sb.AppendLine($"  BingWallpaperAppRunning: {NativeDesktopService.IsBingWallpaperAppRunning()}");

        sb.AppendLine("\n--- Wallpaper Pool Sample (Top 10) ---");
        foreach (var w in allWps.Take(10))
        {
            sb.AppendLine($"  [{w.SourceTag}] {w.DateLabel} | {w.Title} ({Path.GetFileName(w.FullPath)})");
        }

        string targetFile = !string.IsNullOrWhiteSpace(customOutPath)
            ? customOutPath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskWorkbench", "selftest.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
        File.WriteAllText(targetFile, sb.ToString(), new UTF8Encoding(false));
    }

    private static void LogError(string tag, Exception ex)
    {
        try
        {
            lock (LogLock)
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskWorkbench");
                Directory.CreateDirectory(dir);
                var logPath = Path.Combine(dir, "error.log");
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 512 * 1024)
                {
                    try { File.Move(logPath, logPath + ".old", overwrite: true); } catch { }
                }
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {tag}: {ex}\r\n");
            }
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsSingleInstanceMutex)
        {
            NativeDesktopService.RestoreNativeIcons();
            if (Environment.CurrentManagedThreadId == _mutexOwnerThreadId)
            {
                try { _singleInstanceMutex?.ReleaseMutex(); }
                catch (ApplicationException) { }
                catch { }
            }
            _ownsSingleInstanceMutex = false;
        }
        try { _singleInstanceMutex?.Dispose(); } catch { }
        _singleInstanceMutex = null;
        base.OnExit(e);
    }
}
