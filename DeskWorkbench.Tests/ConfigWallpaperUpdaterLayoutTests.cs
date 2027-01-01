using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Windows;
using DeskWorkbench.Models;
using DeskWorkbench.Services;
using Shouldly;

namespace DeskWorkbench.Tests;

public sealed class ConfigWallpaperUpdaterLayoutTests
{
    [Fact]
    public void AppConfig_CorruptJson_RecoversAutomaticallyFromBak()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"PandaIncense_CfgQA_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string cfgPath = Path.Combine(dir, "config.json");
            string bakPath = Path.Combine(dir, "config.json.bak");

            var original = new WorkbenchConfig
            {
                ThemeMode = "Light",
                GlassOpacity = 0.62,
                ConfigSchemaVersion = 3140,
                PreferFastOfficePreview = false,
                LayoutPreset = "RightTwoCol",
                CustomWallpaperFolders = new List<string> { @"D:\Wallpapers" }
            };
            File.WriteAllText(cfgPath, "{ this is corrupt json !!!");
            File.WriteAllText(bakPath, JsonSerializer.Serialize(original));

            var loaded = AppConfigService.LoadFromPaths(cfgPath, bakPath, allowSave: false, detectWxWork: false);
            loaded.IsFirstLaunch.ShouldBeFalse();
            loaded.ThemeMode.ShouldBe("Light");
            loaded.GlassOpacity.ShouldBe(0.62, 0.001);
            loaded.PreferFastOfficePreview.ShouldBeFalse();
            loaded.LayoutPreset.ShouldBe("RightTwoCol");
            loaded.CustomWallpaperFolders.ShouldContain(@"D:\Wallpapers");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void AppConfig_SchemaMigration3140_ClampBounds_AndDedup()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"PandaIncense_CfgMig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string cfgPath = Path.Combine(dir, "config.json");
            string bakPath = Path.Combine(dir, "config.json.bak");

            var old = new WorkbenchConfig
            {
                ConfigSchemaVersion = 3100,
                PreferBuiltInPreview = false,
                PreferFastOfficePreview = false,
                GlassOpacity = 9.99,
                FontSizeBase = 2.0,
                ArchiveStaleDays = 9999,
                WindowWidth = 50,
                FavoriteWallpaperPaths = new List<string> { @"C:\a.jpg", @"C:\a.jpg", "" },
                LeftShortcutOrder = new List<string> { "微信", "微信", "Chrome", "  " }
            };
            File.WriteAllText(cfgPath, JsonSerializer.Serialize(old));

            var loaded = AppConfigService.LoadFromPaths(cfgPath, bakPath, allowSave: false, detectWxWork: false);
            loaded.ConfigSchemaVersion.ShouldBe(3140);
            loaded.PreferBuiltInPreview.ShouldBeTrue();
            loaded.PreferFastOfficePreview.ShouldBeTrue();
            loaded.GlassOpacity.ShouldBe(0.90, 0.001);
            loaded.FontSizeBase.ShouldBe(11.0, 0.001);
            loaded.ArchiveStaleDays.ShouldBe(60);
            loaded.WindowWidth.ShouldBe(436);
            loaded.FavoriteWallpaperPaths.Count.ShouldBe(1);
            loaded.LeftShortcutOrder.ShouldBe(new[] { "微信", "Chrome" });
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Theory]
    [InlineData(1920, 1032)] // 1080p desktop minus taskbar
    [InlineData(2560, 1392)] // 2K desktop minus taskbar
    [InlineData(1280, 672)]  // 1080p laptop @ 150% DPI scaling
    public void LayoutPresets_NoOffscreenOrOverlapAcrossResolutions(double w, double h)
    {
        var wa = new Rect(0, 0, w, h);

        foreach (string preset in new[] { "TopRollup", "RightVertical", "RightTwoCol" })
        {
            var boxes = AppConfigService.CreateDefaultTopRollupBoxes(wa, showDesktopBox: true, hasWxWork: true);
            if (preset == "TopRollup") AppConfigService.ApplyTopRollupPreset(boxes, wa, showDesktopBox: true);
            else if (preset == "RightVertical") AppConfigService.ApplyRightVerticalPreset(boxes, wa, showDesktopBox: true);
            else AppConfigService.ApplyRightTwoColPreset(boxes, wa, showDesktopBox: true);

            var visible = boxes.Where(b => b.IsVisible).ToList();
            visible.Count.ShouldBeGreaterThanOrEqualTo(2);

            for (int i = 0; i < visible.Count; i++)
            {
                var b = visible[i];
                b.Width.ShouldBeGreaterThan(200);
                b.Height.ShouldBeGreaterThan(150);
                b.Left.ShouldBeGreaterThanOrEqualTo(wa.Left - 1);
                b.Top.ShouldBeGreaterThanOrEqualTo(wa.Top - 1);
                (b.Left + b.Width).ShouldBeLessThanOrEqualTo(wa.Right + 1, $"{preset} @ {w}x{h} box {b.Id} exceeded right");
                (b.Top + b.Height).ShouldBeLessThanOrEqualTo(wa.Bottom + 1, $"{preset} @ {w}x{h} box {b.Id} exceeded bottom");

                var ri = new Rect(b.Left, b.Top, b.Width, b.Height);
                for (int j = i + 1; j < visible.Count; j++)
                {
                    var o = visible[j];
                    var rj = new Rect(o.Left, o.Top, o.Width, o.Height);
                    ri.IntersectsWith(rj).ShouldBeFalse($"{preset} @ {w}x{h}: {b.Id} overlaps {o.Id}");
                }
            }
        }
    }

    [Fact]
    public void WallpaperService_CanonicalKey_Dedup_PruneProtection_And_DarkAnalysis()
    {
        string root = Path.Combine(Path.GetTempPath(), $"PandaIncense_WpQA_{Guid.NewGuid():N}");
        try
        {
            var svc = new WallpaperService(root);

            WallpaperService.ExtractCanonicalBingKey("20261231_OHR.GwaliorTemple_UHD.jpg")
                .ShouldBe("ohr.gwaliortemple");
            WallpaperService.ExtractCanonicalBingKey("20270101_OHR.GwaliorTemple_UHD_bing.jpg")
                .ShouldBe("ohr.gwaliortemple");

            // Create duplicate API + _bing.jpg pair (API file must win)
            string apiFile = Path.Combine(svc.BingDir, "20261231_OHR.TestLake_UHD.jpg");
            string bingAppFile = Path.Combine(svc.BingDir, "20270101_OHR.TestLake_UHD_bing.jpg");
            File.WriteAllBytes(apiFile, new byte[25_000]);
            File.WriteAllBytes(bingAppFile, new byte[30_000]);

            int removed = svc.DeduplicateBingDirectory(bingAppFile, out string? replacement);
            removed.ShouldBe(1);
            File.Exists(apiFile).ShouldBeTrue();
            File.Exists(bingAppFile).ShouldBeFalse();
            replacement.ShouldBe(apiFile);

            // Create 5 dated files, prune to maxKeep=2 while protecting favorite + current older files
            string oldestFav = Path.Combine(svc.BingDir, "20260101_OHR.OldFav_UHD.jpg");
            string oldCur = Path.Combine(svc.BingDir, "20260102_OHR.OldCur_UHD.jpg");
            string oldDrop = Path.Combine(svc.BingDir, "20260103_OHR.OldDrop_UHD.jpg");
            string newest1 = Path.Combine(svc.BingDir, "20261229_OHR.New1_UHD.jpg");
            string newest2 = Path.Combine(svc.BingDir, "20261230_OHR.New2_UHD.jpg");
            foreach (var p in new[] { oldestFav, oldCur, oldDrop, newest1, newest2 })
            {
                if (!File.Exists(p)) File.WriteAllBytes(p, new byte[20_000]);
            }

            svc.PruneOldBingWallpapers(maxKeep: 2, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { oldestFav, oldCur });
            File.Exists(oldestFav).ShouldBeTrue("Favorite wallpaper must survive pruning");
            File.Exists(oldCur).ShouldBeTrue("Current wallpaper must survive pruning");
            File.Exists(oldDrop).ShouldBeFalse("Unprotected old wallpaper should be pruned");

            // Rotation rules
            var cfg = new WorkbenchConfig { WallpaperFeatureEnabled = true, WallpaperAutoMode = "Hourly", LastWallpaperSwitchUtc = DateTime.UtcNow.AddMinutes(-65) };
            svc.ShouldAutoRotate(cfg).ShouldBeTrue();
            cfg.LastWallpaperSwitchUtc = DateTime.UtcNow.AddMinutes(-10);
            svc.ShouldAutoRotate(cfg).ShouldBeFalse();
            cfg.WallpaperAutoMode = "Manual";
            svc.ShouldAutoRotate(cfg).ShouldBeFalse();

            // Dark vs light wallpaper detection
            string darkImg = Path.Combine(root, "dark.png");
            string lightImg = Path.Combine(root, "light.png");
            CreateSolidImage(darkImg, Color.FromArgb(15, 20, 35));
            CreateSolidImage(lightImg, Color.FromArgb(240, 244, 248));
            WallpaperService.AnalyzeIsDarkWallpaper(darkImg).ShouldBe(true);
            WallpaperService.AnalyzeIsDarkWallpaper(lightImg).ShouldBe(false);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void UpdateService_SemVer_PreReleaseUpgrade_AssetPick_And_Sha256Parse()
    {
        // v3.14.0-rc1 -> v3.14.0 stable MUST notify upgrade!
        UpdateService.IsNewerVersion("v3.14.0", new Version(3, 14, 0, 0), currentIsPreRelease: true).ShouldBeTrue();
        // v3.14.0 stable MUST NOT downgrade or re-prompt for v3.14.0-rc1
        UpdateService.IsNewerVersion("v3.14.0-rc1", new Version(3, 14, 0, 0), currentIsPreRelease: false).ShouldBeFalse();
        // Same stable version -> false
        UpdateService.IsNewerVersion("v3.14.0", new Version(3, 14, 0, 0), currentIsPreRelease: false).ShouldBeFalse();
        // Higher minor -> true
        UpdateService.IsNewerVersion("v3.15.0", new Version(3, 14, 0, 0), currentIsPreRelease: false).ShouldBeTrue();

        // Asset selection for lightweight vs standalone
        using var doc = JsonDocument.Parse("""
            [
              {"name":"PandaIncense-win-x64.exe","browser_download_url":"https://example.com/lite.exe"},
              {"name":"PandaIncense-win-x64-standalone.exe","browser_download_url":"https://example.com/standalone.exe"},
              {"name":"SHA256SUMS.txt","browser_download_url":"https://example.com/SHA256SUMS.txt"}
            ]
            """);
        UpdateService.PickBestGitHubAsset(doc.RootElement, preferStandalone: false, out var liteUrl, out var liteName, out var shaUrl);
        liteName.ShouldBe("PandaIncense-win-x64.exe");
        liteUrl.ShouldBe("https://example.com/lite.exe");
        shaUrl.ShouldBe("https://example.com/SHA256SUMS.txt");

        UpdateService.PickBestGitHubAsset(doc.RootElement, preferStandalone: true, out var stUrl, out var stName, out _);
        stName.ShouldBe("PandaIncense-win-x64-standalone.exe");
        stUrl.ShouldBe("https://example.com/standalone.exe");

        // SHA-256 sums parsing
        string validHash = new('a', 64);
        string sums = $"{validHash}  PandaIncense-win-x64.exe\n{new string('b', 64)} *PandaIncense-win-x64-standalone.exe\n";
        UpdateService.ParseExpectedSha256FromText(sums, "PandaIncense-win-x64.exe").ShouldBe(validHash);
        UpdateService.ParseExpectedSha256FromText(sums, "PandaIncense-win-x64-standalone.exe").ShouldBe(new string('b', 64));
        UpdateService.ParseExpectedSha256FromText(sums, "missing.exe").ShouldBeNull();
        UpdateService.ParseExpectedSha256FromText("short  PandaIncense-win-x64.exe", "PandaIncense-win-x64.exe").ShouldBeNull();
    }

    private static void CreateSolidImage(string path, Color color)
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp)) g.Clear(color);
        bmp.Save(path, ImageFormat.Png);
    }
}
