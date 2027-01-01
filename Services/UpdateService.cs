using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeskWorkbench.Services;

public sealed record UpdateCheckResult(
    bool HasUpdate,
    string SourceKind,
    string CurrentVersion,
    string LatestVersion,
    string Summary,
    string? DownloadOrSourcePath = null,
    string? ReleaseNotes = null,
    string? ReleasePageUrl = null,
    string? ChecksumsUrl = null,
    string? AssetFileName = null);

/// <summary>
/// Dual-channel hardened updater for 熊猫烧香 (PandaSanqing):
/// 1) Local build channel: detects newer local Release/dist builds for 1-click hot-update.
/// 2) GitHub Releases channel:
///    - Separate short-timeout API client & 3-minute streaming download client
///    - 4-part version normalization (handles v3.6 / v3.6.0 / 3.6.0.0 seamlessly)
///    - Supports both direct single-file .exe assets (lightweight or standalone) and .zip archives
///    - Zero-rate-limit 302 redirect fallback via github.com/<repo>/releases/latest
///    - Optional SHA-256 verification against companion SHA256SUMS.txt
///    - UTF-8 WITH BOM hot-update PowerShell script so Chinese filenames (熊猫烧香.exe) never fail in PS 5.1
/// </summary>
public static class UpdateService
{
    private const long StandaloneSizeThresholdBytes = 25L * 1024 * 1024;
    private static readonly HttpClient ApiHttp = CreateApiClient();
    private static readonly HttpClient DownloadHttp = CreateDownloadClient();

    private static HttpClient CreateApiClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"PandaIncense/{AppInfo.Version}");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    private static HttpClient CreateDownloadClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"PandaIncense/{AppInfo.Version}");
        return client;
    }

    private static bool IsCurrentBuildStandalone()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            return !string.IsNullOrWhiteSpace(exe) && File.Exists(exe) && new FileInfo(exe).Length > StandaloneSizeThresholdBytes;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(WorkbenchConfig cfg, bool allowLocalBuild = false, CancellationToken ct = default)
    {
        if (allowLocalBuild)
        {
            var localUpdate = DetectNewerLocalBuild();
            if (localUpdate != null) return localUpdate;
        }

        string feedUrl = !string.IsNullOrWhiteSpace(cfg.UpdateFeedUrl)
            ? cfg.UpdateFeedUrl.Trim()
            : AppInfo.DefaultUpdateFeedUrl;
        bool isDefaultGitHub = string.IsNullOrWhiteSpace(cfg.UpdateFeedUrl)
            || feedUrl.Contains("api.github.com/repos/" + AppInfo.GitHubRepo, StringComparison.OrdinalIgnoreCase);

        try
        {
            using var resp = await ApiHttp.GetAsync(feedUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (isDefaultGitHub && ((int)resp.StatusCode is 403 or 429 or 404))
                {
                    var fallback = await CheckGitHubRedirectFallbackAsync(ct);
                    if (fallback != null) return fallback;
                }
                return new UpdateCheckResult(
                    false,
                    "Error",
                    AppInfo.Version,
                    AppInfo.Version,
                    $"检查更新失败（HTTP {(int)resp.StatusCode}），可前往发布页手动查看",
                    ReleasePageUrl: AppInfo.GitHubReleasesUrl);
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string rawVer = TryGetString(root, "version")
                ?? TryGetString(root, "tag_name")
                ?? "";
            string notes = TryGetString(root, "notes")
                ?? TryGetString(root, "body")
                ?? "";
            string pageUrl = TryGetString(root, "pageUrl")
                ?? TryGetString(root, "html_url")
                ?? AppInfo.GitHubReleasesUrl;

            string? dlUrl = TryGetString(root, "downloadUrl");
            string? assetName = dlUrl != null ? TryExtractFileName(dlUrl) : null;
            string? checksumsUrl = TryGetString(root, "checksumsUrl");

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                PickBestGitHubAsset(assets, IsCurrentBuildStandalone(), out var pickedUrl, out var pickedName, out var shaUrl);
                if (!string.IsNullOrWhiteSpace(pickedUrl))
                {
                    dlUrl = pickedUrl;
                    assetName = pickedName;
                }
                if (!string.IsNullOrWhiteSpace(shaUrl))
                {
                    checksumsUrl = shaUrl;
                }
            }

            var parsedLatest = ParseVersion(rawVer);
            var currentNorm = NormalizeVersion(AppInfo.RawVersion);
            if (IsNewerVersion(rawVer, currentNorm, AppInfo.IsPreRelease) && parsedLatest != null)
            {
                string displayVer = FormatVersion(parsedLatest);
                return new UpdateCheckResult(
                    HasUpdate: true,
                    SourceKind: "RemoteFeed",
                    CurrentVersion: AppInfo.Version,
                    LatestVersion: displayVer,
                    Summary: $"发现新版本 {displayVer}（当前 {AppInfo.Version}）",
                    DownloadOrSourcePath: dlUrl,
                    ReleaseNotes: notes,
                    ReleasePageUrl: pageUrl,
                    ChecksumsUrl: checksumsUrl,
                    AssetFileName: assetName);
            }

            return new UpdateCheckResult(
                HasUpdate: false,
                SourceKind: "UpToDate",
                CurrentVersion: AppInfo.Version,
                LatestVersion: AppInfo.Version,
                Summary: $"当前已是最新版本 {AppInfo.Version}",
                ReleasePageUrl: pageUrl);
        }
        catch
        {
            if (isDefaultGitHub)
            {
                var fallback = await CheckGitHubRedirectFallbackAsync(ct);
                if (fallback != null) return fallback;
            }
            return new UpdateCheckResult(
                false,
                "Unreachable",
                AppInfo.Version,
                AppInfo.Version,
                $"暂无法连接 GitHub（当前 {AppInfo.Version}），可点击「发布页」手动查看",
                ReleasePageUrl: AppInfo.GitHubReleasesUrl);
        }
    }

    /// <summary>
    /// Zero-rate-limit fallback: follows the HTTP redirect on github.com/<repo>/releases/latest
    /// to read the latest tag directly without hitting api.github.com's 60 req/hr unauthenticated quota.
    /// </summary>
    private static async Task<UpdateCheckResult?> CheckGitHubRedirectFallbackAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, AppInfo.GitHubReleasesUrl);
            using var resp = await ApiHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            var finalUri = resp.RequestMessage?.RequestUri?.ToString() ?? "";
            const string marker = "/releases/tag/";
            int idx = finalUri.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;

            string tag = finalUri[(idx + marker.Length)..].Trim('/');
            int qIdx = tag.IndexOfAny(new[] { '?', '#' });
            if (qIdx >= 0) tag = tag[..qIdx];
            tag = Uri.UnescapeDataString(tag);

            var parsed = ParseVersion(tag);
            if (parsed == null) return null;

            var currentNorm = NormalizeVersion(AppInfo.RawVersion);
            if (!IsNewerVersion(tag, currentNorm, AppInfo.IsPreRelease))
            {
                return new UpdateCheckResult(
                    HasUpdate: false,
                    SourceKind: "UpToDate",
                    CurrentVersion: AppInfo.Version,
                    LatestVersion: AppInfo.Version,
                    Summary: $"当前已是最新版本 {AppInfo.Version}",
                    ReleasePageUrl: finalUri);
            }

            string preferredAsset = IsCurrentBuildStandalone()
                ? "PandaIncense-win-x64-standalone.exe"
                : "PandaIncense-win-x64.exe";
            string baseDl = $"https://github.com/{AppInfo.GitHubRepo}/releases/download/{Uri.EscapeDataString(tag)}";
            string dlUrl = $"{baseDl}/{Uri.EscapeDataString(preferredAsset)}";
            string checksumsUrl = $"{baseDl}/SHA256SUMS.txt";

            return new UpdateCheckResult(
                HasUpdate: true,
                SourceKind: "RemoteFeed",
                CurrentVersion: AppInfo.Version,
                LatestVersion: FormatVersion(parsed),
                Summary: $"发现新版本 {FormatVersion(parsed)}（当前 {AppInfo.Version}）",
                DownloadOrSourcePath: dlUrl,
                ReleaseNotes: "通过 GitHub 发布通道检测到新版本",
                ReleasePageUrl: finalUri,
                ChecksumsUrl: checksumsUrl,
                AssetFileName: preferredAsset);
        }
        catch
        {
            return null;
        }
    }

    internal static void PickBestGitHubAsset(
        JsonElement assets,
        bool preferStandalone,
        out string? pickedUrl,
        out string? pickedName,
        out string? checksumsUrl)
    {
        pickedUrl = null;
        pickedName = null;
        checksumsUrl = null;

        var candidates = new List<(string Name, string Url)>();
        foreach (var asset in assets.EnumerateArray())
        {
            string name = TryGetString(asset, "name") ?? "";
            string url = TryGetString(asset, "browser_download_url") ?? "";
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;

            if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                checksumsUrl = url;
                continue;
            }
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add((name, url));
            }
        }

        if (candidates.Count == 0) return;

        (string Name, string Url) best = default;
        if (preferStandalone)
        {
            best = candidates.FirstOrDefault(c => c.Name.Equals("PandaIncense-win-x64-standalone.exe", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(best.Url))
            {
                best = candidates.FirstOrDefault(c => c.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && c.Name.Contains("standalone", StringComparison.OrdinalIgnoreCase));
            }
        }
        else
        {
            best = candidates.FirstOrDefault(c => c.Name.Equals("PandaIncense-win-x64.exe", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(best.Url))
            {
                best = candidates.FirstOrDefault(c => c.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && !c.Name.Contains("standalone", StringComparison.OrdinalIgnoreCase)
                    && !c.Name.Equals("default.exe", StringComparison.OrdinalIgnoreCase));
            }
            if (string.IsNullOrEmpty(best.Url))
            {
                best = candidates.FirstOrDefault(c => c.Name.Equals("熊猫烧香.exe", StringComparison.OrdinalIgnoreCase));
            }
        }

        if (string.IsNullOrEmpty(best.Url))
        {
            best = candidates.FirstOrDefault(c => c.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        }
        if (string.IsNullOrEmpty(best.Url))
        {
            best = candidates.FirstOrDefault(c => c.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        }

        pickedName = string.IsNullOrEmpty(best.Name) ? null : best.Name;
        pickedUrl = string.IsNullOrEmpty(best.Url) ? null : best.Url;
    }

    private static UpdateCheckResult? DetectNewerLocalBuild()
    {
        try
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe)) return null;

            string appDir = Path.GetDirectoryName(currentExe)!;
            string parentDir = Directory.GetParent(appDir)?.FullName ?? "";

            string[] candidateExes =
            {
                Path.Combine(parentDir, "dist", "熊猫烧香.exe"),
                Path.Combine(parentDir, "bin", "Release", "net10.0-windows", "DeskWorkbench.exe"),
                Path.Combine(parentDir, "bin", "Release", "net8.0-windows", "DeskWorkbench.exe")
            };

            string? bestExe = null;
            DateTime bestWriteUtc = DateTime.MinValue;
            Version? bestVer = null;

            var curDll = Path.Combine(appDir, "DeskWorkbench.dll");
            var curInfo = File.Exists(curDll) ? new FileInfo(curDll) : new FileInfo(currentExe);
            var currentNorm = NormalizeVersion(AppInfo.RawVersion);

            foreach (var cand in candidateExes)
            {
                if (!File.Exists(cand)) continue;
                if (string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(cand), StringComparison.OrdinalIgnoreCase))
                    continue;

                var candDir = Path.GetDirectoryName(cand)!;
                var candDll = Path.Combine(candDir, "DeskWorkbench.dll");
                var candInfo = File.Exists(candDll) ? new FileInfo(candDll) : new FileInfo(cand);
                var fvi = FileVersionInfo.GetVersionInfo(cand);
                var ver = ParseVersion(fvi.ProductVersion ?? fvi.FileVersion ?? "");

                bool isNewer = (ver != null && ver > currentNorm)
                    || candInfo.LastWriteTimeUtc > curInfo.LastWriteTimeUtc.AddSeconds(5);
                if (isNewer && candInfo.LastWriteTimeUtc > bestWriteUtc)
                {
                    bestWriteUtc = candInfo.LastWriteTimeUtc;
                    bestExe = cand;
                    bestVer = ver;
                }
            }

            if (bestExe == null) return null;

            string verLabel = bestVer != null
                ? FormatVersion(bestVer)
                : $"{AppInfo.Version} ({bestWriteUtc.ToLocalTime():HH:mm:ss})";

            return new UpdateCheckResult(
                HasUpdate: true,
                SourceKind: "LocalBuild",
                CurrentVersion: AppInfo.Version,
                LatestVersion: verLabel,
                Summary: $"检测到本地新版本 {verLabel}，可一键热更新并重启",
                DownloadOrSourcePath: bestExe,
                ReleaseNotes: $"本地产物：{bestExe}",
                ReleasePageUrl: AppInfo.GitHubReleasesUrl);
        }
        catch { }

        return null;
    }

    public static async Task<(bool Ok, string Message)> PrepareAndLaunchHotUpdateAsync(
        UpdateCheckResult update,
        Action requestAppExit,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        string? tempRootToClean = null;
        try
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
            {
                return (false, "无法定位当前程序路径");
            }
            string targetDir = Path.GetDirectoryName(currentExe)!;
            string? singleExeSource = null;
            string? stageDir = null;

            if (update.SourceKind == "LocalBuild" && !string.IsNullOrWhiteSpace(update.DownloadOrSourcePath))
            {
                if (File.Exists(update.DownloadOrSourcePath))
                {
                    string srcDir = Path.GetDirectoryName(update.DownloadOrSourcePath)!;
                    bool hasSidecarDll = File.Exists(Path.Combine(srcDir, "DeskWorkbench.dll"));
                    if (hasSidecarDll) stageDir = srcDir;
                    else singleExeSource = update.DownloadOrSourcePath;
                }
                else if (Directory.Exists(update.DownloadOrSourcePath))
                {
                    stageDir = update.DownloadOrSourcePath;
                }
            }
            else if (update.SourceKind == "RemoteFeed" && !string.IsNullOrWhiteSpace(update.DownloadOrSourcePath))
            {
                tempRootToClean = Path.Combine(Path.GetTempPath(), $"PandaIncense_Update_{DateTime.Now:yyyyMMddHHmmss}");
                Directory.CreateDirectory(tempRootToClean);

                string assetName = update.AssetFileName ?? TryExtractFileName(update.DownloadOrSourcePath) ?? "update.bin";
                string downloadPath = Path.Combine(tempRootToClean, assetName);

                onProgress?.Invoke($"正在连接下载源（{update.LatestVersion}）...");
                using var resp = await DownloadHttp.GetAsync(update.DownloadOrSourcePath, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, $"下载更新包失败（HTTP {(int)resp.StatusCode}），可点击「发布页」手动下载");
                }

                long? totalBytes = resp.Content.Headers.ContentLength;
                long readBytes = 0;
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;

                await using (var netStream = await resp.Content.ReadAsStreamAsync(ct))
                await using (var fs = File.Create(downloadPath))
                {
                    var buffer = new byte[65536];
                    int n;
                    while ((n = await netStream.ReadAsync(buffer, ct)) > 0)
                    {
                        await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                        readBytes += n;
                        if (sw.ElapsedMilliseconds - lastReportMs >= 160)
                        {
                            lastReportMs = sw.ElapsedMilliseconds;
                            if (totalBytes.HasValue && totalBytes.Value > 0)
                            {
                                int pct = (int)Math.Clamp(readBytes * 100L / totalBytes.Value, 0, 100);
                                onProgress?.Invoke($"正在下载 {update.LatestVersion} ({pct}% · {readBytes / 1048576.0:F1}/{totalBytes.Value / 1048576.0:F1} MB)...");
                            }
                            else
                            {
                                onProgress?.Invoke($"正在下载 {update.LatestVersion} ({readBytes / 1048576.0:F1} MB)...");
                            }
                        }
                    }
                }

                // Optional SHA-256 verification against SHA256SUMS.txt
                if (!string.IsNullOrWhiteSpace(update.ChecksumsUrl))
                {
                    onProgress?.Invoke("正在校验 SHA-256 完整性...");
                    var expectedHash = await FetchExpectedSha256Async(update.ChecksumsUrl, assetName, ct);
                    if (!string.IsNullOrWhiteSpace(expectedHash))
                    {
                        string actualHash;
                        await using (var verifyStream = File.OpenRead(downloadPath))
                        {
                            actualHash = Convert.ToHexString(await SHA256.HashDataAsync(verifyStream, ct));
                        }
                        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                        {
                            try { Directory.Delete(tempRootToClean, true); } catch { }
                            return (false, "校验失败：下载文件 SHA-256 不匹配，已中止更新");
                        }
                    }
                }

                bool looksLikeExe = assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || IsPeExecutable(downloadPath);
                if (looksLikeExe)
                {
                    singleExeSource = downloadPath;
                }
                else
                {
                    onProgress?.Invoke("正在解压更新包...");
                    stageDir = Path.Combine(tempRootToClean, "extracted");
                    ZipFile.ExtractToDirectory(downloadPath, stageDir, overwriteFiles: true);
                    var foundExe = Directory.EnumerateFiles(stageDir, "*.exe", SearchOption.AllDirectories)
                        .FirstOrDefault(f => f.EndsWith("DeskWorkbench.exe", StringComparison.OrdinalIgnoreCase)
                                          || f.EndsWith("熊猫烧香.exe", StringComparison.OrdinalIgnoreCase)
                                          || Path.GetFileName(f).StartsWith("PandaIncense", StringComparison.OrdinalIgnoreCase));
                    if (foundExe == null)
                    {
                        return (false, "更新包中未找到可执行程序");
                    }
                    string foundDir = Path.GetDirectoryName(foundExe)!;
                    if (File.Exists(Path.Combine(foundDir, "DeskWorkbench.dll")))
                    {
                        stageDir = foundDir;
                    }
                    else
                    {
                        singleExeSource = foundExe;
                    }
                }
            }
            else
            {
                return (false, "当前更新项未提供可自动部署的包路径");
            }

            onProgress?.Invoke("校验通过，正在重启并应用更新...");
            string psPath = Path.Combine(Path.GetTempPath(), $"pandaincense_hotupdate_{Environment.ProcessId}.ps1");
            string copyCmd = singleExeSource != null
                ? $"  Copy-Item -Path '{EscapePs(singleExeSource)}' -Destination $exe -Force -ErrorAction Stop\r\n"
                : $"  Copy-Item -Path (Join-Path '{EscapePs(stageDir!)}' '*') -Destination $dst -Recurse -Force -ErrorAction Stop\r\n";

            string cleanupTempCmd = !string.IsNullOrWhiteSpace(tempRootToClean)
                ? $"Remove-Item -Path '{EscapePs(tempRootToClean)}' -Recurse -Force -ErrorAction SilentlyContinue\r\n"
                : "";

            string script =
                $"$targetPid = {Environment.ProcessId}\r\n" +
                $"$dst = '{EscapePs(targetDir)}'\r\n" +
                $"$exe = '{EscapePs(currentExe)}'\r\n" +
                "for ($i = 0; $i -lt 40; $i++) {\r\n" +
                "  if (-not (Get-Process -Id $targetPid -ErrorAction SilentlyContinue)) { break }\r\n" +
                "  Start-Sleep -Milliseconds 250\r\n" +
                "}\r\n" +
                "Start-Sleep -Milliseconds 350\r\n" +
                "$copied = $false\r\n" +
                "for ($r = 0; $r -lt 6; $r++) {\r\n" +
                "  try {\r\n" +
                copyCmd +
                "    $copied = $true\r\n" +
                "    break\r\n" +
                "  } catch {\r\n" +
                "    Start-Sleep -Milliseconds 400\r\n" +
                "  }\r\n" +
                "}\r\n" +
                cleanupTempCmd +
                "Start-Process -FilePath 'explorer.exe' -ArgumentList \"`\"$exe`\"\"\r\n" +
                "Remove-Item -Path $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue\r\n";

            // CRITICAL: UTF-8 WITH BOM so Windows PowerShell 5.1 reads Chinese filenames (熊猫烧香.exe) accurately!
            File.WriteAllText(psPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{psPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            requestAppExit();
            return (true, "正在热更新并重启熊猫烧香...");
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(tempRootToClean))
            {
                try { Directory.Delete(tempRootToClean, true); } catch { }
            }
            return (false, "热更新失败：" + ex.Message);
        }
    }

    private static async Task<string?> FetchExpectedSha256Async(string checksumsUrl, string assetName, CancellationToken ct)
    {
        try
        {
            using var resp = await ApiHttp.GetAsync(checksumsUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;
            string text = await resp.Content.ReadAsStringAsync(ct);
            return ParseExpectedSha256FromText(text, assetName);
        }
        catch { }
        return null;
    }

    internal static string? ParseExpectedSha256FromText(string checksumsText, string assetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(assetName)) return null;
        foreach (var rawLine in checksumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var parts = line.Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 64 &&
                parts[^1].Equals(assetName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0];
            }
        }
        return null;
    }

    private static bool IsPeExecutable(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return fs.ReadByte() == 'M' && fs.ReadByte() == 'Z';
        }
        catch
        {
            return false;
        }
    }

    private static string EscapePs(string s) => s.Replace("'", "''");

    private static string? TryExtractFileName(string url)
    {
        try
        {
            var uri = new Uri(url);
            string fn = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            return string.IsNullOrWhiteSpace(fn) ? null : fn;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetString(JsonElement el, string prop)
    {
        return el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;
    }

    internal static Version NormalizeVersion(Version v) =>
        new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    internal static string FormatVersion(Version v) =>
        $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

    internal static bool IsNewerVersion(string latestRaw, Version currentNorm, bool currentIsPreRelease)
    {
        var latestNorm = ParseVersion(latestRaw);
        if (latestNorm == null) return false;
        var normCur = NormalizeVersion(currentNorm);
        if (latestNorm > normCur) return true;
        if (latestNorm == normCur && currentIsPreRelease && !IsPreReleaseTag(latestRaw)) return true;
        return false;
    }

    internal static bool IsPreReleaseTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        int plus = s.IndexOf('+');
        if (plus > 0) s = s[..plus];
        return s.Contains('-', StringComparison.Ordinal);
    }

    internal static Version? ParseVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string cleaned = raw.Trim().TrimStart('v', 'V');
        int plus = cleaned.IndexOfAny(new[] { '+', '-' });
        if (plus > 0) cleaned = cleaned[..plus];
        if (Version.TryParse(cleaned, out var v))
        {
            return NormalizeVersion(v);
        }
        return null;
    }
}
