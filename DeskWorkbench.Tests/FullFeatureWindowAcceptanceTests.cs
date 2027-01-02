#pragma warning disable VSTHRD001 // Intentional WPF STA Dispatcher acceptance harness
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using DeskWorkbench.Models;
using DeskWorkbench.Services;
using Shouldly;

namespace DeskWorkbench.Tests;

[Collection("WpfUi")]
[Trait("Category", "UI")]
public sealed class FullFeatureWindowAcceptanceTests
{
    private static readonly string MetricsOutputPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini", "antigravity", "brain", "a07d1708-1bb0-447d-83c9-7511b7f9b120", "scratch", "qa_metrics_v3140_rc2.txt");

    private static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MetricsOutputPath)!);
            File.AppendAllText(MetricsOutputPath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    private static void Pump(Dispatcher disp, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var frame = new DispatcherFrame();
            _ = disp.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (sw.ElapsedMilliseconds < ms) Thread.SpinWait(300);
        }
    }

    private static string DetectView(QuickPreviewWindow win)
    {
        if (win.ShellHostContainer.Visibility == Visibility.Visible) return "ShellHost";
        if (win.WebPreview.Visibility == Visibility.Visible) return "WebView2";
        if (win.ImagePreview.Visibility == Visibility.Visible) return "Image";
        if (win.WordFlowPreview.Visibility == Visibility.Visible) return "WordFlow";
        if (win.ExcelPreviewPanel.Visibility == Visibility.Visible) return "ExcelGrid";
        if (win.TextPreview.Visibility == Visibility.Visible) return "Text";
        if (win.MetaPreview.Visibility == Visibility.Visible) return "MetaCard";
        return "NONE";
    }

    [Fact]
    public void AllAuxiliaryWindows_OpenLayoutAndCloseCleanly_InDarkAndLight()
    {
        Log($"\n=== Auxiliary Windows Full Acceptance ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

        WpfStaTestHost.Invoke(disp =>
        {
            foreach (bool dark in new[] { true, false })
            {
                // 1. AboutWindow
                var about = new AboutWindow(
                    "版本：v3.14.0-rc2\n引擎：WebView2 + Office COM 预热池\n状态：全链路验收",
                    () => { },
                    () => Task.FromResult(new UpdateCheckResult(false, "UpToDate", "v3.14.0-rc2", "v3.14.0-rc2", "已是最新")),
                    (_, _) => Task.FromResult((true, "OK")));
                try
                {
                    about.Show();
                    Pump(disp, 40);
                    about.ActualWidth.ShouldBeGreaterThan(300);
                    about.ActualHeight.ShouldBeGreaterThan(200);
                }
                finally { about.Close(); }

                // 2. OnboardingWindow
                var onboarding = new OnboardingWindow();
                try
                {
                    onboarding.Show();
                    Pump(disp, 40);
                    onboarding.ActualWidth.ShouldBeGreaterThan(300);
                    onboarding.ActualHeight.ShouldBeGreaterThan(200);
                }
                finally { onboarding.Close(); }

                // 3. RulesManagerWindow (isolated in-memory config, never writes disk)
                var memCfg = new WorkbenchConfig { ClassificationRules = DesktopRuleService.CreateDefaultPresetRules() };
                var rules = new RulesManagerWindow(memCfg, dark, () => { }, _ => { }, () => { });
                try
                {
                    rules.Show();
                    Pump(disp, 40);
                    rules.ActualWidth.ShouldBeGreaterThan(350);
                    rules.ActualHeight.ShouldBeGreaterThan(250);
                }
                finally { rules.Close(); }

                // 4. LeftAppsWindow
                var left = new LeftAppsWindow(_ => { }, () => { }, () => { }, _ => { }, () => { });
                try
                {
                    left.Show();
                    Pump(disp, 40);
                    left.ActualWidth.ShouldBeGreaterThan(80);
                    left.ActualHeight.ShouldBeGreaterThan(200);
                }
                finally
                {
                    left.CleanDispose();
                    left.Close();
                }
            }
            Log("AUX_WINDOWS | About + Onboarding + RulesManager + LeftApps (Dark & Light) = PASS");
        });
    }

    [Fact]
    public void CoreServices_ReadOnlyHealth_IconEngine_LinkResolver_Aggregator_NativeDesktop()
    {
        Log($"\n=== Core Services Read-Only Health ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

        // 1. PandaIncenseIconEngine renders animated tray icon frames cleanly without throwing or leaking
        using (var iconEngine = new PandaIncenseIconEngine())
        {
            var f1 = iconEngine.AdvanceFrame(animationEnabled: true);
            f1.ShouldNotBeNull();
            iconEngine.TriggerReorderBurst(ticks: 4);
            var f2 = iconEngine.AdvanceFrame(animationEnabled: true);
            f2.ShouldNotBeNull();
            iconEngine.SetIconsHidden(true);
            var f3 = iconEngine.AdvanceFrame(animationEnabled: false);
            f3.ShouldNotBeNull();
        }

        // 2. NativeDesktopService locates Win11 shell windows cleanly
        var (host, defView, listView) = NativeDesktopService.FindDesktopShellWindows();
        Log($"SHELL_WINDOWS | Host=0x{host:X} | DefView=0x{defView:X} | ListView=0x{listView:X}");

        // 3. ShellLinkResolver resolves Start Menu shortcuts in batch cleanly without crashing
        var startApps = SystemSearchService.GetStartMenuApps();
        startApps.Count.ShouldBeGreaterThan(0);
        var resolvedMap = ShellLinkResolver.ResolveBatch(startApps.Take(5).Select(a => a.FullPath));
        Log($"START_APPS | Count={startApps.Count} | Sample='{startApps[0].DisplayName}' | ResolvedCount={resolvedMap.Count}");

        // 4. FileAggregatorService read-only scan health check (watchers disabled for zero side effects)
        using var agg = new FileAggregatorService(wxWorkCacheRoot: null, enableWatchers: false);
        var emptyPins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recent = agg.LoadRecentEntries(emptyPins, maxCount: 15);
        var desktop = agg.LoadDesktopEntries(emptyPins);
        var downloads = agg.LoadDownloadsAndWxWorkEntries(emptyPins, maxCount: 15);
        recent.ShouldNotBeNull();
        desktop.ShouldNotBeNull();
        downloads.ShouldNotBeNull();
        Log($"AGGREGATOR | Recent={recent.Count} | Desktop={desktop.Count} | Downloads={downloads.Count} | PASS");
    }

    [Fact]
    public void RealWorldLargeFiles_DualTrack_BenchmarkAndVerification()
    {
        string desk = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        if (!Directory.Exists(desk)) return;

        Log($"\n=== Real Desktop Large-File Dual-Track Benchmark v3.14.0-rc2 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

        string xlSmall = Path.Combine(desk, "西河种猪场人员名单.xlsx");
        string xlBig = Path.Combine(desk, "种猪标准成本与回收价-2027-西河(1).xlsx");
        string wordNormal = Path.Combine(desk, "责任书附件：2027年度目标与作战计划-西河.docx");
        string word9Mb = Path.Combine(desk, "西河场重要事宜沟通2026.4.19.docx");
        string word94Mb = Path.Combine(desk, "西河周工作汇报.docx");
        string wordQuirky = Path.Combine(desk, "西河种猪场断电事故汇报（终稿v11）.docx");
        string ppt1Mb = Path.Combine(desk, "附件1：2026年干部述职报告（XX部门-XXX）.pptx");
        string ppt12Mb = Path.Combine(desk, "规模化养猪场异常猪只识别培训手册.pptx");
        string ppt46MbOle = Path.Combine(desk, "异常猪识别及采样标准（1.1版）(1)(1).pptx");
        string pdf39Mb = Path.Combine(desk, "猪病学（第12版）.pdf");

        var failures = new List<string>();
        try
        {
            // Fast pure-backend parser verification on huge real-world files first (strictly read-only!)
            if (File.Exists(xlBig))
            {
                var sw = Stopwatch.StartNew();
                var wb = DocumentPreviewParser.ParseExcelWorkbook(xlBig);
                sw.Stop();
                Log($"STREAM_EXCEL | {new FileInfo(xlBig).Length / 1048576.0:F2} MB | sheets={wb.Sheets.Count} | elapsed={sw.ElapsedMilliseconds} ms");
                wb.Sheets.Count.ShouldBeGreaterThan(0);
            }

            if (File.Exists(word94Mb))
            {
                var sw = Stopwatch.StartNew();
                var wm = DocumentPreviewParser.ParseWordPreviewModel(word94Mb);
                sw.Stop();
                Log($"STREAM_WORD  | {new FileInfo(word94Mb).Length / 1048576.0:F2} MB | blocks={wm.Blocks.Count} | truncated={wm.Truncated} | elapsed={sw.ElapsedMilliseconds} ms");
                wm.Blocks.Count.ShouldBeGreaterThan(0);
                sw.ElapsedMilliseconds.ShouldBeLessThan(6000);
            }

            if (File.Exists(ppt12Mb) && DocumentPreviewParser.DetectFileContainerKind(ppt12Mb) == "ZIP")
            {
                var sw = Stopwatch.StartNew();
                var pm = DocumentPreviewParser.ParsePowerPointPreviewModel(ppt12Mb);
                sw.Stop();
                Log($"STREAM_PPT   | {new FileInfo(ppt12Mb).Length / 1048576.0:F2} MB | totalSlides={pm.TotalSlides} | extracted={pm.Slides.Count} | images={pm.ImagesCount} | elapsed={sw.ElapsedMilliseconds} ms");
                pm.ImagesCount.ShouldBeGreaterThan(0, "Image-heavy real training PPT must extract embedded slide pictures");
                sw.ElapsedMilliseconds.ShouldBeLessThan(8000);
            }
            if (File.Exists(ppt46MbOle))
            {
                string kind = DocumentPreviewParser.DetectFileContainerKind(ppt46MbOle);
                Log($"DETECT_PPT46 | {new FileInfo(ppt46MbOle).Length / 1048576.0:F2} MB | kind={kind}");
            }

            WpfStaTestHost.Invoke(disp =>
            {
                var win = new QuickPreviewWindow(darkTheme: true) { AllowPermanentClose = false };
                try
                {
                    (long Ms, string View) MeasureFile(string path, bool fastMode, int timeoutMs = 8000)
                    {
                        var fe = new FileEntry
                        {
                            FullPath = path,
                            Name = Path.GetFileName(path),
                            DirectoryPath = Path.GetDirectoryName(path) ?? string.Empty,
                            Extension = Path.GetExtension(path),
                            SizeBytes = new FileInfo(path).Length,
                            SourceTag = "桌面实测"
                        };
                        var sw = Stopwatch.StartNew();
                        win.ShowFile(fe, preferFastOfficePreview: fastMode);
                        string view = "NONE";
                        while (sw.ElapsedMilliseconds < timeoutMs)
                        {
                            Pump(disp, 12);
                            bool loadingDone = win.LoadingOverlay.Visibility != Visibility.Visible;
                            view = DetectView(win);
                            if (loadingDone && view != "NONE") break;
                        }
                        sw.Stop();
                        win.HideForReuse();
                        Pump(disp, 15);
                        return (sw.ElapsedMilliseconds, view);
                    }

                    // Track A: 100% Native Original Format with ShellPreviewAnchorPool warmup!
                    void RunNativePair(string label, string path, long warmLimitMs)
                    {
                        if (!File.Exists(path)) return;
                        var (coldMs, coldView) = MeasureFile(path, fastMode: false, timeoutMs: 8000);
                        var (warmMs, warmView) = MeasureFile(path, fastMode: false, timeoutMs: 8000);
                        double mb = new FileInfo(path).Length / 1048576.0;
                        Log($"NATIVE | {label,-14} | {mb,5:F2} MB | cold={coldMs,4}ms ({coldView,-9}) | warm={warmMs,4}ms ({warmView,-9})");
                        if (warmView != "ShellHost") failures.Add($"{label}: expected ShellHost, got {warmView}");
                        if (warmMs > warmLimitMs) failures.Add($"{label}: warm {warmMs}ms > {warmLimitMs}ms");
                    }

                    RunNativePair("xl_53KB", xlSmall, 800);
                    RunNativePair("xl_3.8MB", xlBig, 1200);
                    RunNativePair("word_normal", wordNormal, 900);
                    RunNativePair("word_9.4MB", word9Mb, 1200);
                    RunNativePair("ppt_1.5MB", ppt1Mb, 900);

                    // Quirky Word file that Office COM rejects with E_NOTIMPL must fall back cleanly to WordFlow (no blank screen!)
                    if (File.Exists(wordQuirky))
                    {
                        var (qMs, qView) = MeasureFile(wordQuirky, fastMode: false, timeoutMs: 6000);
                        Log($"FALLBK | word_quirky    | {new FileInfo(wordQuirky).Length / 1024.0,5:F1} KB | time={qMs,4}ms ({qView,-9})");
                        if (qView != "WordFlow") failures.Add($"word_quirky: expected fallback WordFlow, got {qView}");
                    }

                    // Huge 39 MB real PDF via WebView2
                    if (File.Exists(pdf39Mb))
                    {
                        var (cMs, cView) = MeasureFile(pdf39Mb, fastMode: false, timeoutMs: 10000);
                        var (wMs, wView) = MeasureFile(pdf39Mb, fastMode: false, timeoutMs: 8000);
                        Log($"WEB PDF| pdf_39MB       | {new FileInfo(pdf39Mb).Length / 1048576.0,5:F2} MB | cold={cMs,4}ms ({cView,-9}) | warm={wMs,4}ms ({wView,-9})");
                        if (wView != "WebView2") failures.Add($"pdf_39MB: expected WebView2, got {wView}");
                    }

                    // Track B: Zero-Install Built-in Engine on huge real files
                    if (File.Exists(word94Mb))
                    {
                        var (ms, view) = MeasureFile(word94Mb, fastMode: true, timeoutMs: 8000);
                        Log($"FAST   | word_94.4MB    | {new FileInfo(word94Mb).Length / 1048576.0,5:F2} MB | time={ms,4}ms ({view,-9})");
                        if (view != "WordFlow") failures.Add($"word_94.4MB fast: expected WordFlow, got {view}");
                    }
                    if (File.Exists(xlBig))
                    {
                        var (ms, view) = MeasureFile(xlBig, fastMode: true, timeoutMs: 6000);
                        Log($"FAST   | xl_3.8MB       | {new FileInfo(xlBig).Length / 1048576.0,5:F2} MB | time={ms,4}ms ({view,-9})");
                        if (view != "ExcelGrid") failures.Add($"xl_3.8MB fast: expected ExcelGrid, got {view}");
                    }
                    if (File.Exists(ppt12Mb))
                    {
                        var (ms, view) = MeasureFile(ppt12Mb, fastMode: true, timeoutMs: 10000);
                        Log($"FAST   | ppt_12.3MB     | {new FileInfo(ppt12Mb).Length / 1048576.0,5:F2} MB | time={ms,4}ms ({view,-9})");
                        if (view != "WordFlow") failures.Add($"ppt_12.3MB fast: expected WordFlow, got {view}");
                    }
                    if (File.Exists(ppt46MbOle))
                    {
                        var (ms, view) = MeasureFile(ppt46MbOle, fastMode: true, timeoutMs: 10000);
                        Log($"DIRTY  | ppt_45.5MB_OLE | {new FileInfo(ppt46MbOle).Length / 1048576.0,5:F2} MB | time={ms,4}ms ({view,-9})");
                        if (view == "NONE") failures.Add("ppt_45.5MB_OLE: returned NONE (blank screen)");
                    }
                }
                finally
                {
                    win.AllowPermanentClose = true;
                    win.Close();
                }
            }, timeoutSeconds: 120);
        }
        finally
        {
            ShellPreviewAnchorPool.ReleaseAll();
        }

        failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
    }
}
