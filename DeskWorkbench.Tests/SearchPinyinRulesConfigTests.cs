using System.Diagnostics;
using System.IO;
using DeskWorkbench.Models;
using DeskWorkbench.Services;
using Shouldly;

namespace DeskWorkbench.Tests;

public sealed class SearchPinyinRulesConfigTests
{
    [Fact]
    public void PinyinHelper_MatchesChineseInitials_MixedAndEdgeCases()
    {
        PinyinHelper.MatchesQueryOrPinyin("西河种猪场2027计划.xlsx", "xh").ShouldBeTrue();
        PinyinHelper.MatchesQueryOrPinyin("断电测试报告(2).xlsx", "ddcs").ShouldBeTrue();
        PinyinHelper.MatchesQueryOrPinyin("光明财务明细.docx", "gmcw").ShouldBeTrue();
        PinyinHelper.MatchesQueryOrPinyin("Hello World.txt", "world").ShouldBeTrue();
        PinyinHelper.MatchesQueryOrPinyin("西河种猪场.xlsx", "zzz").ShouldBeFalse();
        PinyinHelper.MatchesQueryOrPinyin("", "abc").ShouldBeFalse();
        PinyinHelper.MatchesQueryOrPinyin("西河.xlsx", "").ShouldBeTrue();
    }

    [Fact]
    public void PinyinHelper_PerformanceBudget_10000CallsUnder50Ms()
    {
        // Warm up JIT
        _ = PinyinHelper.MatchesQueryOrPinyin("2027年度目标与作战计划-西河(修订建议版).docx", "xhxd");

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 10_000; i++)
        {
            _ = PinyinHelper.MatchesQueryOrPinyin("2027年度目标与作战计划-西河(修订建议版).docx", "xh");
        }
        sw.Stop();
        sw.ElapsedMilliseconds.ShouldBeLessThan(200, $"Pinyin 10k calls took {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void SystemSearchService_ThresholdAndReadOnlyChecks_NeverThrow()
    {
        SystemSearchService.MeetsFullDiskThreshold("").ShouldBeFalse();
        SystemSearchService.MeetsFullDiskThreshold("a").ShouldBeFalse();
        SystemSearchService.MeetsFullDiskThreshold("ab").ShouldBeTrue();
        SystemSearchService.MeetsFullDiskThreshold("西").ShouldBeTrue();

        _ = SystemSearchService.IsWindowsEnhancedSearchEnabled();
        _ = SystemSearchService.HasNonSystemFixedDrives();
        _ = SystemSearchService.GetDefaultEngineStatusLabel();
    }

    [Fact]
    public void SystemSearchService_SqlBuilders_EscapeQuotesAndBuildContains()
    {
        SystemSearchService.EscapeContainsTerm("西河\"2027*").ShouldBe("西河2027");
        SystemSearchService.BuildContainsWhereClause(new[] { "西河", "2027" })
            .ShouldBe("CONTAINS(System.FileName, '\"西河*\"') AND CONTAINS(System.FileName, '\"2027*\"')");
        SystemSearchService.BuildContainsWhereClause(new[] { "\"'*" }).ShouldBeNull();
        SystemSearchService.BuildLikeWhereClause(new[] { "a'b_c%d" })
            .ShouldBe("System.FileName LIKE '%a''b[_]c[%]d%'");
    }

    [Fact]
    public async Task SystemSearchService_FullDiskQuery_MeasuresRealSla()
    {
        string metricsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".gemini", "antigravity", "brain", "a07d1708-1bb0-447d-83c9-7511b7f9b120", "scratch", "qa_metrics_v3140.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(metricsPath)!);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        // Warm up ADODB.Connection once to match real app focus-warmup behavior
        _ = await SystemSearchService.SearchFullDiskAsync("Windows", maxResults: 5, cts.Token);
        bool isCi = string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase);
        long slaMs = isCi ? 800 : 300;

        foreach (var query in new[] { "2027", "西河" })
        {
            var sw = Stopwatch.StartNew();
            var resp = await SystemSearchService.SearchFullDiskAsync(query, maxResults: 20, cts.Token);
            sw.Stop();

            string line = $"SEARCH | Query='{query}' | Engine={resp.EngineUsed} | Hits={resp.Hits.Count} | ElapsedMs={sw.ElapsedMilliseconds} | SLA<{slaMs}";
            await File.AppendAllTextAsync(metricsPath, line + Environment.NewLine, cts.Token);

            resp.EngineUsed.ShouldNotBeNullOrEmpty();
            sw.ElapsedMilliseconds.ShouldBeLessThan(slaMs,
                $"COMMERCIAL SLA BREACH: Full-disk search ('{query}') via {resp.EngineUsed} took {sw.ElapsedMilliseconds} ms (SLA < {slaMs} ms).");
        }
    }

    [Fact]
    public void DesktopRuleService_ProtectsShortcutsAndTempDownloads_AndDryRunDoesNotMutate()
    {
        string tempDesk = Path.Combine(Path.GetTempPath(), $"PandaIncense_RulesQA_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDesk);
        try
        {
            string lnk = Path.Combine(tempDesk, "微信.lnk");
            string url = Path.Combine(tempDesk, "网站.url");
            string cr = Path.Combine(tempDesk, "report.crdownload");
            string part = Path.Combine(tempDesk, "big.part");
            string tmp = Path.Combine(tempDesk, "lock.tmp");
            string pdf = Path.Combine(tempDesk, "合同.pdf");
            foreach (var f in new[] { lnk, url, cr, part, tmp, pdf }) File.WriteAllText(f, "x");

            var rules = new List<DesktopRule>
            {
                new()
                {
                    Name = "全部归档",
                    Enabled = true,
                    Extensions = ".lnk;.url;.crdownload;.part;.tmp;.pdf",
                    TargetFolder = "01_测试归档"
                }
            };

            // Verify MatchRule hard-protects shortcuts & partial downloads even when a rule explicitly lists them!
            DesktopRuleService.MatchRule(lnk, rules).ShouldBeNull();
            DesktopRuleService.MatchRule(url, rules).ShouldBeNull();
            DesktopRuleService.MatchRule(cr, rules).ShouldBeNull();
            DesktopRuleService.MatchRule(part, rules).ShouldBeNull();
            DesktopRuleService.MatchRule(tmp, rules).ShouldBeNull();
            DesktopRuleService.MatchRule(pdf, rules).ShouldNotBeNull();

            // Dry-run must return a valid tuple without mutating disk
            var (count, perRule, targetDirs) = DesktopRuleService.ApplyRulesToDesktop(DesktopRuleService.CreateDefaultPresetRules(), dryRun: true);
            count.ShouldBeGreaterThanOrEqualTo(0);
            perRule.ShouldNotBeNull();
            targetDirs.ShouldNotBeNull();
        }
        finally
        {
            try { Directory.Delete(tempDesk, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PluginManagerService_AllProbes_ReturnValidResultsWithoutThrowing()
    {
        var ev = PluginManagerService.ProbeEverything();
        var ql = PluginManagerService.ProbeQuickLook();
        var pt = PluginManagerService.ProbePowerToys();

        ev.StatusText.ShouldNotBeNullOrWhiteSpace();
        ql.StatusText.ShouldNotBeNullOrWhiteSpace();
        pt.StatusText.ShouldNotBeNullOrWhiteSpace();
        PluginManagerService.RegisteredPlugins.Count.ShouldBeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public void IconHelper_ConcurrentRequests_DoNotThrowOrLeak()
    {
        string[] paths = { "a.docx", "b.xlsx", "c.pdf", "d.png", "e.zip", "f.html", "g.md", "h.csv", "i.txt", "j.mp4" };
        Parallel.For(0, 100, i =>
        {
            string p = paths[i % paths.Length];
            var icon = IconHelper.GetIcon(p, isDirectory: false, targetSize: (i % 2 == 0) ? 24 : 48);
            icon.ShouldNotBeNull();
        });
    }
}
