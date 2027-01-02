#pragma warning disable VSTHRD001 // Intentional WPF STA Dispatcher test harness pumping
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskWorkbench.Models;
using DeskWorkbench.Services;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Shouldly;

namespace DeskWorkbench.Tests;

[CollectionDefinition("WpfUi", DisableParallelization = true)]
public sealed class WpfUiCollection : ICollectionFixture<TestCorpusFactory> { }

/// <summary>
/// Single persistent WPF STA thread inside testhost.exe so Application.Current is initialized
/// exactly once with DeskWorkbench App.xaml resources (without calling App.OnStartup or touching user data).
/// </summary>
internal static class WpfStaTestHost
{
    private static readonly object InitLock = new();
    private static Dispatcher? _dispatcher;

    public static Dispatcher EnsureStarted()
    {
        lock (InitLock)
        {
            if (_dispatcher != null && !_dispatcher.HasShutdownStarted) return _dispatcher;
            var ready = new ManualResetEventSlim(false);
            Exception? initErr = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (System.Windows.Application.Current == null)
                    {
                        var app = new System.Windows.Application
                        {
                            ShutdownMode = ShutdownMode.OnExplicitShutdown
                        };
                        string appXamlPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "App.xaml"));
                        string xml = File.ReadAllText(appXamlPath, Encoding.UTF8);
                        int resStart = xml.IndexOf("<Application.Resources>", StringComparison.Ordinal);
                        int resEnd = xml.IndexOf("</Application.Resources>", StringComparison.Ordinal);
                        string inner = xml[(resStart + "<Application.Resources>".Length)..resEnd];
                        string dictXml = "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" + inner + "</ResourceDictionary>";
                        var dict = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(dictXml);
                        app.Resources.MergedDictionaries.Add(dict);
                        app.DispatcherUnhandledException += (_, args) =>
                        {
                            FlaUiLiveWindowAndSoakTests.LogDiag($"APP_EX: {args.Exception.GetType().Name}: {args.Exception.Message}");
                            args.Handled = true;
                        };
                    }
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    initErr = ex;
                    ready.Set();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(15)).ShouldBeTrue("WPF STA host failed to start");
            if (initErr != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(initErr).Throw();
            return _dispatcher!;
        }
    }

    public static void Invoke(Action<Dispatcher> action, int timeoutSeconds = 120)
    {
        var disp = EnsureStarted();
        Exception? err = null;
        var done = new ManualResetEventSlim(false);
        _ = disp.BeginInvoke(() =>
        {
            try { action(disp); }
            catch (Exception ex) { err = ex; }
            finally { done.Set(); }
        });
        done.Wait(TimeSpan.FromSeconds(timeoutSeconds)).ShouldBeTrue($"WPF STA test exceeded {timeoutSeconds}s timeout");
        if (err != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(err).Throw();
    }
}

[Collection("WpfUi")]
[Trait("Category", "UI")]
public sealed class FlaUiLiveWindowAndSoakTests
{
    private const uint GR_GDIOBJECTS = 0;
    private const uint GR_USEROBJECTS = 1;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008L;
    private const uint GW_HWNDNEXT = 2;

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    private readonly TestCorpusFactory _corpus;
    private static readonly string MetricsOutputPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini", "antigravity", "brain", "a07d1708-1bb0-447d-83c9-7511b7f9b120", "scratch", "qa_metrics_v3140_rc2.txt");

    public FlaUiLiveWindowAndSoakTests(TestCorpusFactory corpus)
    {
        _corpus = corpus;
    }

    private static void PumpRender(Dispatcher disp)
    {
        var frame = new DispatcherFrame();
        _ = disp.BeginInvoke(DispatcherPriority.Render, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void PumpFrames(Dispatcher disp, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var frame = new DispatcherFrame();
            _ = disp.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (sw.ElapsedMilliseconds < ms) Thread.SpinWait(200);
        }
    }

    internal static void LogDiag(string line) => AppendMetric(line);

    private static void AppendMetric(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MetricsOutputPath)!);
            File.AppendAllText(MetricsOutputPath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    private static string DetectRenderedView(QuickPreviewWindow win)
    {
        if (win.ImagePreview.Visibility == Visibility.Visible) return "Image";
        if (win.TextPreview.Visibility == Visibility.Visible) return "Text";
        if (win.WordFlowPreview.Visibility == Visibility.Visible) return "WordFlow";
        if (win.ExcelPreviewPanel.Visibility == Visibility.Visible) return "ExcelGrid";
        if (win.WebPreview.Visibility == Visibility.Visible) return "WebView2";
        if (win.ShellHostContainer.Visibility == Visibility.Visible) return "ShellHost";
        if (win.MetaPreview.Visibility == Visibility.Visible) return "MetaCard";
        return "NONE";
    }

    private static bool IsAboveInZOrder(IntPtr upper, IntPtr lower)
    {
        IntPtr cur = upper;
        int guard = 0;
        while (cur != IntPtr.Zero && guard++ < 4096)
        {
            cur = GetWindow(cur, GW_HWNDNEXT);
            if (cur == lower) return true;
        }
        return false;
    }

    [Fact]
    public void QuickSearchWindow_FlaUI_ColdVsWarm_And_CalculatorE2E()
    {
        AppendMetric($"\n=== QuickSearchWindow FlaUI E2E v3.14.0-rc1 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

        WpfStaTestHost.Invoke(disp =>
        {
            var sampleFiles = new List<QuickSearchResultItem>
            {
                new()
                {
                    Key = _corpus.DocxPath,
                    Title = Path.GetFileName(_corpus.DocxPath),
                    Subtitle = "QA 测试文档",
                    BadgeText = "桌面",
                    Scope = "Desktop",
                    FilePath = _corpus.DocxPath,
                    FileEntry = new FileEntry { FullPath = _corpus.DocxPath, Name = Path.GetFileName(_corpus.DocxPath), SourceTag = "桌面" },
                    SortTime = DateTime.Now
                }
            };

            var swCold = Stopwatch.StartNew();
            var win = new QuickSearchWindow(
                sampleFiles,
                darkTheme: true,
                (_, _, _, _, _, _) => { },
                _ => { },
                _ => { });
            win.Show();
            PumpRender(disp);
            swCold.Stop();

            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            hwnd.ShouldNotBe(IntPtr.Zero);
            long exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
            (exStyle & WS_EX_TOPMOST).ShouldNotBe(0, "QuickSearchWindow must be WS_EX_TOPMOST");

            var warmCallTimes = new List<long>();
            var warmTimes = new List<long>();
            // One warmup hide/show so first-time DWM reactivation cost is excluded from steady-state warm average
            win.HideForReuse();
            PumpRender(disp);
            win.ShowAndFocus(sampleFiles, _ => 0);
            PumpRender(disp);

            for (int i = 0; i < 10; i++)
            {
                win.HideForReuse();
                PumpRender(disp);
                var sw = Stopwatch.StartNew();
                win.ShowAndFocus(sampleFiles, _ => 0);
                long callMs = sw.ElapsedMilliseconds;
                PumpRender(disp);
                sw.Stop();
                warmCallTimes.Add(callMs);
                warmTimes.Add(sw.ElapsedMilliseconds);
            }

            using var automation = new UIA3Automation();
            bool calcFound = false;
            Exception? uiaErr = null;
            var uiaTask = Task.Run(() =>
            {
                try
                {
                    var uiaWin = automation.FromHandle(hwnd).AsWindow();
                    uiaWin.ShouldNotBeNull();
                    var textBoxes = uiaWin.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit));
                    textBoxes.Length.ShouldBeGreaterThan(0, "SearchInputBox should be discoverable via UIA3");
                    textBoxes[0].AsTextBox().Text = "=125*38.5";
                    for (int retry = 0; retry < 10 && !calcFound; retry++)
                    {
                        Thread.Sleep(120);
                        var allText = uiaWin.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                            .Select(el => el.Name)
                            .ToList();
                        calcFound = allText.Any(t => t.Contains("4812.5", StringComparison.Ordinal));
                    }
                }
                catch (Exception ex) { uiaErr = ex; }
            });

            var swWait = Stopwatch.StartNew();
            while (!uiaTask.IsCompleted && swWait.ElapsedMilliseconds < 8000)
            {
                PumpFrames(disp, 12);
            }
            if (uiaErr != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(uiaErr).Throw();
            uiaTask.IsCompleted.ShouldBeTrue("FlaUI UIA3 query timed out");
            calcFound.ShouldBeTrue("Calculator should output 4812.5 in UIA tree");

            double warmCallAvg = warmCallTimes.Average();
            double warmAvg = warmTimes.Average();
            long warmMax = warmTimes.Max();
            AppendMetric($"QuickSearch ColdOpenMs={swCold.ElapsedMilliseconds} | WarmCallAvgMs={warmCallAvg:F1} | WarmRenderAvgMs={warmAvg:F1} | WarmMaxMs={warmMax} | CalcVerified=PASS");

            win.AllowPermanentClose = true;
            win.Close();
            warmCallAvg.ShouldBeLessThan(40, $"Warm singleton QuickSearch call average should be < 40ms, got {warmCallAvg:F1}ms");
            warmAvg.ShouldBeLessThan(45, $"Warm singleton QuickSearch render average should be < 45ms, got {warmAvg:F1}ms");
        });
    }

    [Fact]
    public void QuickPreviewWindow_Singleton_AllFormats_And_DirtyFiles_Sla()
    {
        AppendMetric($"\n=== QuickPreviewWindow Singleton Format Matrix v3.14.0-rc1 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

        var formats = new (string Label, string Path, string ExpectedView, long WarmSlaMs)[]
        {
            ("png_small",     _corpus.PngSmallPath,              "Image",     65),
            ("png_1080p",     _corpus.PngLarge1080pPath,         "Image",     150),
            ("txt",           _corpus.TxtPath,                   "Text",      70),
            ("rtf",           _corpus.RtfPath,                   "WordFlow",  100),
            ("odt",           _corpus.OdtPath,                   "Text",      150),
            ("csv_utf8",      _corpus.CsvUtf8Path,               "ExcelGrid", 150),
            ("docx",          _corpus.DocxPath,                  "WordFlow",  150),
            ("xlsx",          _corpus.XlsxPath,                  "ExcelGrid", 190),
            ("zip",           _corpus.ZipPath,                   "Text",      150),
            ("pages",         _corpus.PagesPath,                 "Image",     150),
            ("xmind",         _corpus.XMindThumbPath,            "Image",     150),
            ("eml",           _corpus.EmlPath,                   "Text",      150),
            ("md",            _corpus.MarkdownPath,              "WebView2",  280),
            ("html_120k",     _corpus.Html120KbPath,             "WebView2",  320),
            ("svg",           _corpus.SvgPath,                   "WebView2",  250),
            ("pdf",           _corpus.PdfPath,                   "WebView2",  250),
            ("dirty_enc_xls", _corpus.FakeOle2XlsxPath,          "MetaCard",  80),
            ("dirty_erp_xls", _corpus.ErpHtmlDisguisedXlsxPath,  "WebView2",  250),
            ("dirty_0b_xlsx", _corpus.EmptyXlsxPath,             "MetaCard",  80)
        };

        var failures = new List<string>();
        WpfStaTestHost.Invoke(disp =>
        {
            var win = new QuickPreviewWindow(darkTheme: true) { AllowPermanentClose = false };
            try
            {
                foreach (var (label, path, expectedView, warmSlaMs) in formats)
                {
                    var fe = new FileEntry
                    {
                        FullPath = path,
                        Name = Path.GetFileName(path),
                        DirectoryPath = Path.GetDirectoryName(path) ?? string.Empty,
                        Extension = Path.GetExtension(path),
                        SizeBytes = new FileInfo(path).Length,
                        SourceTag = "QA"
                    };

                    (long Ms, string RenderedView, bool PromoVisible) MeasureOpen()
                    {
                        var sw = Stopwatch.StartNew();
                        win.ShowFile(fe, preferFastOfficePreview: true);
                        string view = "NONE";
                        while (sw.ElapsedMilliseconds < 6000)
                        {
                            var frame = new DispatcherFrame();
                            _ = disp.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                            Dispatcher.PushFrame(frame);

                            bool loadingHidden = win.LoadingOverlay.Visibility != Visibility.Visible;
                            view = DetectRenderedView(win);
                            if (loadingHidden && view != "NONE") break;
                            Thread.SpinWait(500);
                        }
                        sw.Stop();
                        bool promoVis = win.PreviewPluginPromoPanel.Visibility == Visibility.Visible;
                        win.HideForReuse();
                        PumpRender(disp);
                        return (sw.ElapsedMilliseconds, view, promoVis);
                    }

                    var (coldMs, coldView, coldPromo) = MeasureOpen();
                    var (warmMs, warmView, warmPromo) = MeasureOpen();
                    AppendMetric($"{label,-14} | size={new FileInfo(path).Length / 1024.0,7:F1} KB | cold={coldMs,4} ms ({coldView,-9}) | warm={warmMs,4} ms ({warmView,-9}) | sla<{warmSlaMs}");

                    if (coldPromo || warmPromo) failures.Add($"{label}: plugin promo unexpectedly visible");
                    if (warmView != expectedView) failures.Add($"{label}: rendered as {warmView}, expected {expectedView}");
                    if (warmMs >= warmSlaMs) failures.Add($"{label}: warm {warmMs}ms >= SLA {warmSlaMs}ms");
                }
            }
            finally
            {
                win.AllowPermanentClose = true;
                win.Close();
                ShellPreviewAnchorPool.ReleaseAll();
            }
        }, timeoutSeconds: 120);
        failures.ShouldBeEmpty(string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void QuickPreviewWindow_ShimmerAnimation_ProgressesAndStopsToZeroCpu()
    {
        WpfStaTestHost.Invoke(disp =>
        {
            var win = new QuickPreviewWindow(darkTheme: true) { AllowPermanentClose = true };
            try
            {
                win.Show();
                PumpRender(disp);

                win.TriggerShowLoadingOverlayForTest("加载中...", "测试动画推进");
                PumpFrames(disp, 40);
                win.LoadingOverlay.Visibility.ShouldBe(Visibility.Visible);
                win.LoadingShimmerTransform.HasAnimatedProperties.ShouldBeTrue("Shimmer animation should attach active clock");
                double x0 = win.LoadingShimmerTransform.X;

                PumpFrames(disp, 220);
                double x1 = win.LoadingShimmerTransform.X;
                (x1 != x0).ShouldBeTrue($"Shimmer X should advance during animation (x0={x0:F1}, x1={x1:F1})");

                win.TriggerHideLoadingOverlayForTest();
                PumpRender(disp);
                win.LoadingOverlay.Visibility.ShouldBe(Visibility.Collapsed);
                win.LoadingShimmerTransform.HasAnimatedProperties.ShouldBeFalse("Shimmer animation must detach when hidden for 0% idle CPU");

                AppendMetric($"ANIMATION | ShimmerX: {x0:F1} -> {x1:F1} | StoppedToZeroCpu=PASS");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void DrawerZOrder_HoverTopmost_StaysAboveForegroundWindow_AndDropsBack()
    {
        WpfStaTestHost.Invoke(disp =>
        {
            var dummyApp = new System.Windows.Window
            {
                Title = "QA Dummy Foreground App",
                Width = 420,
                Height = 320,
                Left = 100,
                Top = 100,
                ShowActivated = true
            };
            var drawer = new System.Windows.Window
            {
                Title = "QA Hover Drawer",
                Width = 320,
                Height = 260,
                Left = 140,
                Top = 120,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false
            };
            DesktopWindowHelper? helper = null;
            try
            {
                dummyApp.Show();
                drawer.Show();
                PumpFrames(disp, 40);

                helper = new DesktopWindowHelper(drawer, registerHotkey: false);
                helper.Attach(showOnAttach: true, enableSearchHotkey: false);
                PumpFrames(disp, 30);

                IntPtr appHwnd = new WindowInteropHelper(dummyApp).Handle;
                IntPtr drawerHwnd = new WindowInteropHelper(drawer).Handle;
                (GetWindowLongPtr64(drawerHwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST).ShouldBe(0, "Desktop layer drawer must not be topmost");

                helper.SetHoverTopmostMode();
                PumpFrames(disp, 30);
                (GetWindowLongPtr64(drawerHwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST).ShouldNotBe(0, "Hover drawer must gain WS_EX_TOPMOST");
                IsAboveInZOrder(drawerHwnd, appHwnd).ShouldBeTrue("Hover drawer must sit above foreground normal window");

                // Re-assert topmost after another normal window activates
                dummyApp.Activate();
                helper.EnsureTopmostIfPeeking();
                PumpFrames(disp, 30);
                IsAboveInZOrder(drawerHwnd, appHwnd).ShouldBeTrue("EnsureTopmostIfPeeking must keep hover drawer on top");

                helper.SetDesktopLayerMode(showWindow: true);
                PumpFrames(disp, 30);
                (GetWindowLongPtr64(drawerHwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST).ShouldBe(0, "Desktop layer drawer must release WS_EX_TOPMOST");

                AppendMetric("ZORDER | DesktopLayer -> HoverTopmostAboveApp -> EnsureTopmost -> DropBack = PASS");
            }
            finally
            {
                helper?.Dispose();
                drawer.Close();
                dummyApp.Close();
            }
        });
    }

    [Fact]
    public void UiBoundsAndTheme_QuickSearchAndPreview_ValidInDarkAndLight()
    {
        WpfStaTestHost.Invoke(disp =>
        {
            var wa = SystemParameters.WorkArea;
            foreach (bool dark in new[] { true, false })
            {
                var qs = new QuickSearchWindow(new List<QuickSearchResultItem>(), dark, (_, _, _, _, _, _) => { }, _ => { }, _ => { })
                {
                    AllowPermanentClose = true
                };
                var qp = new QuickPreviewWindow(dark) { AllowPermanentClose = true };
                try
                {
                    qs.Show();
                    qp.ShowFile(new FileEntry { FullPath = _corpus.TxtPath, Name = "sample_note.txt", Extension = ".txt", SourceTag = "QA" });
                    PumpFrames(disp, 40);

                    qs.SearchInputBox.ActualWidth.ShouldBeGreaterThan(100);
                    qs.SearchInputBox.ActualHeight.ShouldBeGreaterThan(16);
                    qs.Left.ShouldBeGreaterThanOrEqualTo(wa.Left - 4);
                    qs.Top.ShouldBeGreaterThanOrEqualTo(wa.Top - 4);

                    qp.FileOpenBtn.ActualWidth.ShouldBeGreaterThan(40);
                    qp.RevealBtn.ActualWidth.ShouldBeGreaterThan(40);
                    qp.ActualWidth.ShouldBeGreaterThanOrEqualTo(qp.MinWidth - 1);
                    qp.ActualHeight.ShouldBeGreaterThanOrEqualTo(qp.MinHeight - 1);
                }
                finally
                {
                    qs.Close();
                    qp.Close();
                }
            }
            AppendMetric("THEME_UI | Dark & Light bounds/buttons = PASS");
        });
    }

    [Fact]
    public void Win32_GdiUserHandles_And_MemorySoak_40Iterations()
    {
        AppendMetric($"\n=== Win32 Singleton Handle & Memory Soak Test (40 cycles) v3.14.0-rc1 ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");

        WpfStaTestHost.Invoke(disp =>
        {
            var proc = Process.GetCurrentProcess();
            void Snapshot(string stage, out uint gdi, out uint user, out double wsMb, out double privMb, out int threads)
            {
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                proc.Refresh();
                gdi = GetGuiResources(proc.Handle, GR_GDIOBJECTS);
                user = GetGuiResources(proc.Handle, GR_USEROBJECTS);
                wsMb = proc.WorkingSet64 / 1048576.0;
                privMb = proc.PrivateMemorySize64 / 1048576.0;
                threads = proc.Threads.Count;
                AppendMetric($"{stage,-8} | GDI={gdi,4} | USER={user,4} | WS={wsMb,6:F1} MB | Private={privMb,6:F1} MB | Threads={threads,3}");
            }

            string[] cycleFiles = { _corpus.TxtPath, _corpus.RtfPath, _corpus.OdtPath, _corpus.CsvUtf8Path, _corpus.PngSmallPath, _corpus.DocxPath, _corpus.XlsxPath, _corpus.ZipPath, _corpus.PagesPath, _corpus.XMindThumbPath };
            var win = new QuickPreviewWindow(darkTheme: true) { AllowPermanentClose = false };
            try
            {
                // Warm up every format once before BEFORE baseline so one-time WPF template/JIT loads don't mask real leaks
                foreach (var p in cycleFiles)
                {
                    win.ShowFile(new FileEntry { FullPath = p, Name = Path.GetFileName(p), Extension = Path.GetExtension(p), SourceTag = "QA" }, preferFastOfficePreview: true);
                    PumpFrames(disp, 25);
                    win.HideForReuse();
                    PumpRender(disp);
                }

                Snapshot("BEFORE", out uint gdi0, out uint user0, out _, out double priv0, out int th0);

                uint peakGdi = gdi0, peakUser = user0;
                for (int i = 0; i < 40; i++)
                {
                    string path = cycleFiles[i % cycleFiles.Length];
                    var fe = new FileEntry { FullPath = path, Name = Path.GetFileName(path), Extension = Path.GetExtension(path), SourceTag = "QA" };
                    win.ShowFile(fe, preferFastOfficePreview: true);
                    PumpFrames(disp, 20);
                    win.HideForReuse();
                    PumpRender(disp);

                    if (i == 19)
                    {
                        Snapshot("MID_20", out _, out _, out _, out _, out _);
                    }
                    if (i % 10 == 9)
                    {
                        peakGdi = Math.Max(peakGdi, GetGuiResources(proc.Handle, GR_GDIOBJECTS));
                        peakUser = Math.Max(peakUser, GetGuiResources(proc.Handle, GR_USEROBJECTS));
                    }
                }
                win.DisposeWebViewIfIdle();

                Snapshot("AFTER", out uint gdi1, out uint user1, out _, out double priv1, out int th1);
                long gdiDelta = (long)gdi1 - gdi0;
                long userDelta = (long)user1 - user0;
                int thDelta = th1 - th0;
                double privDelta = priv1 - priv0;
                AppendMetric($"DELTA    | GDI={gdiDelta:+0;-0;0} (peak {peakGdi}) | USER={userDelta:+0;-0;0} (peak {peakUser}) | Threads={thDelta:+0;-0;0} | Private={privDelta:+0.0;-0.0;0.0} MB");

                Math.Abs(gdiDelta).ShouldBeLessThan(25, $"GDI handle leak detected: delta={gdiDelta}");
                Math.Abs(userDelta).ShouldBeLessThan(25, $"USER handle leak detected: delta={userDelta}");
                Math.Abs(thDelta).ShouldBeLessThanOrEqualTo(4, $"Thread leak detected: delta={thDelta}");
                privDelta.ShouldBeLessThan(25.0, $"Private memory growth exceeded 25 MB commercial soak gate: {privDelta:F1} MB");
            }
            finally
            {
                win.AllowPermanentClose = true;
                win.Close();
                ShellPreviewAnchorPool.ReleaseAll();
            }
        }, timeoutSeconds: 120);
    }
}
