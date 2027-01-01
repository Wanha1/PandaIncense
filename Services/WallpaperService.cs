using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskWorkbench.Models;

namespace DeskWorkbench.Services;

public record OfficialInsiderPack(
    string Id,
    string Year,
    string Title,
    string Description,
    string CategoryTag,
    string FileName,
    string Url,
    bool IsZip);

/// <summary>
/// Dual-source wallpaper engine (v3.4.0):
/// 1) Bing Daily UHD Wallpapers — canonical OHR-ID deduplication prevents duplicates across API & Bing Wallpaper app cache
/// 2) Windows Insider & Microsoft Design Official Wallpapers — on-demand dynamic catalog discovery & streaming download
/// </summary>
public class WallpaperService
{
    public const string MicrosoftWallpapersGalleryUrl = "https://microsoft.design/wallpapers/";

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
    private static readonly Regex UploadLinkRegex = new(
        @"https://microsoft\.design/wp-content/uploads/(?<year>20\d{2})/\d{2}/(?<file>[^""'<>\s]+?\.(?:zip|png|jpe?g|webp))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Curated built-in official Microsoft / Windows Insider wallpaper packs (always available even offline).
    /// Additional recent years' packs (2022-2026) are discovered dynamically from microsoft.design/wallpapers/ on demand.
    /// </summary>
    public static readonly OfficialInsiderPack[] BuiltInInsiderPacks =
    {
        new("wip12", "2026", "WIP 12周年官方纪念包", "Windows Insider 12周年深/浅多配色 4K 合集 (10张)", "周年纪念",
            "wip12-wallpaper.zip", "https://microsoft.design/wp-content/uploads/2026/10/wip12-wallpaper.zip", true),
        new("wip7_dark", "2021", "WIP 7周年纪念 · 深色 4K", "Windows Insider 7周年官方深色版", "周年纪念",
            "WIP_7th_Anniversary_Dark.jpg", "https://aka.ms/7thWallpaperD", false),
        new("wip7_light", "2021", "WIP 7周年纪念 · 浅色 4K", "Windows Insider 7周年官方浅色版", "周年纪念",
            "WIP_7th_Anniversary_Light.jpg", "https://aka.ms/7thWallpaperL", false),
        new("wip5", "2019", "WIP 5周年官方纪念原图", "Windows Insider 5周年经典邮件纪念壁纸", "周年纪念",
            "WIP_5th_Anniversary.png", "https://download.microsoft.com/download/1/d/5/1d5d69ef-b025-44f2-9d24-02680132bd26/Microsoft_WindowsInsiderProgram_Wallpaper.png", false)
    };

    public string WallpapersRootDir { get; }
    public string BingDir { get; }
    public string InsiderDir { get; }
    private readonly string _bingMetaPath;
    private readonly string _catalogCachePath;

    private Dictionary<string, BingMetaRecord> _bingMeta = new(StringComparer.OrdinalIgnoreCase);

    private sealed class BingMetaRecord
    {
        public string FileName { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Copyright { get; set; } = string.Empty;
        public string StartDate { get; set; } = string.Empty;
    }

    private sealed class CachedCatalog
    {
        public DateTime FetchedUtc { get; set; }
        public List<OfficialInsiderPack> Packs { get; set; } = new();
    }

    public WallpaperService()
        : this(Path.Combine(AppConfigService.ConfigDir, "Wallpapers"))
    {
    }

    internal WallpaperService(string customRootDir)
    {
        WallpapersRootDir = customRootDir;
        BingDir = Path.Combine(WallpapersRootDir, "Bing");
        InsiderDir = Path.Combine(WallpapersRootDir, "Insider");
        _bingMetaPath = Path.Combine(BingDir, "bing_meta.json");
        _catalogCachePath = Path.Combine(InsiderDir, "catalog_cache.json");

        Directory.CreateDirectory(BingDir);
        Directory.CreateDirectory(InsiderDir);
        LoadBingMeta();
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,application/json,image/avif,image/webp,*/*;q=0.8");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        return client;
    }

    private void LoadBingMeta()
    {
        try
        {
            if (File.Exists(_bingMetaPath))
            {
                var json = File.ReadAllText(_bingMetaPath);
                var dict = JsonSerializer.Deserialize<Dictionary<string, BingMetaRecord>>(json);
                if (dict != null) _bingMeta = new Dictionary<string, BingMetaRecord>(dict, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveBingMeta()
    {
        try
        {
            Directory.CreateDirectory(BingDir);
            var json = JsonSerializer.Serialize(_bingMeta, new JsonSerializerOptions { WriteIndented = true });
            string tmp = _bingMetaPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _bingMetaPath, overwrite: true);
        }
        catch { }
    }

    /// <summary>
    /// Extracts a date-independent canonical Bing photo key (e.g. "OHR.GwaliorTemple")
    /// so API downloads (YYYYMMDD_OHR.X_UHD.jpg) and local Bing App copies (YYYYMMDD+1_OHR.X_UHD_bing.jpg) deduplicate cleanly.
    /// </summary>
    public static string ExtractCanonicalBingKey(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        int ohr = name.IndexOf("OHR.", StringComparison.OrdinalIgnoreCase);
        if (ohr >= 0)
        {
            string after = name.Substring(ohr);
            int under = after.IndexOf('_');
            return under > 0 ? after.Substring(0, under).ToLowerInvariant() : after.ToLowerInvariant();
        }

        if (name.Length > 9 && name[8] == '_' && name.Take(8).All(char.IsDigit))
        {
            name = name.Substring(9);
        }
        if (name.EndsWith("_bing", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
        if (name.EndsWith("_UHD", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.ToLowerInvariant();
    }

    /// <summary>
    /// Removes duplicate Bing images sharing the same canonical OHR key (keeping the API UHD file with Chinese metadata),
    /// and cleans up leftover already-extracted ZIP archives in InsiderDir.
    /// </summary>
    public int DeduplicateBingDirectory(string? currentWallpaperPath, out string? replacementPath)
    {
        replacementPath = null;
        int removed = 0;

        try
        {
            if (Directory.Exists(BingDir))
            {
                var groups = Directory.EnumerateFiles(BingDir)
                    .Where(IsImageFile)
                    .Select(p => new FileInfo(p))
                    .GroupBy(fi => ExtractCanonicalBingKey(fi.Name), StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Count() > 1)
                    .ToList();

                bool metaChanged = false;
                foreach (var g in groups)
                {
                    var ranked = g.OrderByDescending(fi =>
                    {
                        int score = 0;
                        if (!fi.Name.EndsWith("_bing.jpg", StringComparison.OrdinalIgnoreCase)) score += 4;
                        if (_bingMeta.TryGetValue(fi.Name, out var m) && !string.IsNullOrWhiteSpace(m.Title)) score += 3;
                        return score;
                    })
                    .ThenByDescending(fi => fi.Length)
                    .ThenBy(fi => fi.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                    var winner = ranked[0];
                    for (int i = 1; i < ranked.Count; i++)
                    {
                        var loser = ranked[i];
                        if (!_bingMeta.ContainsKey(winner.Name) && _bingMeta.TryGetValue(loser.Name, out var loserMeta))
                        {
                            _bingMeta[winner.Name] = new BingMetaRecord
                            {
                                FileName = winner.Name,
                                Title = loserMeta.Title,
                                Copyright = loserMeta.Copyright,
                                StartDate = loserMeta.StartDate
                            };
                            metaChanged = true;
                        }
                        if (!string.IsNullOrWhiteSpace(currentWallpaperPath) && IsSameWallpaper(loser.FullName, currentWallpaperPath))
                        {
                            replacementPath = winner.FullName;
                        }
                        try
                        {
                            loser.Delete();
                            _bingMeta.Remove(loser.Name);
                            metaChanged = true;
                            removed++;
                        }
                        catch { }
                    }
                }
                if (metaChanged) SaveBingMeta();
            }

            // Clean up leftover extracted ZIP files in InsiderDir (saves 80MB+ of redundant space)
            if (Directory.Exists(InsiderDir))
            {
                foreach (var zip in Directory.EnumerateFiles(InsiderDir, "*.zip").ToList())
                {
                    try
                    {
                        ExtractZipImagesToInsiderDir(zip, deleteZipAfter: true);
                    }
                    catch { }
                }
            }
        }
        catch { }

        return removed;
    }

    public async Task<(int Downloaded, int LocalMirrored, int Deduplicated, string Summary, string? ReplacementWallpaperPath)> SyncBingDailyAsync(
        int count = 8,
        CancellationToken ct = default,
        string? currentWallpaperPath = null,
        IEnumerable<string>? protectedPaths = null)
    {
        int downloaded = 0;
        int deduped = DeduplicateBingDirectory(currentWallpaperPath, out string? replacementPath);
        string? effectiveCurrent = replacementPath ?? currentWallpaperPath;
        var protectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (protectedPaths != null)
        {
            foreach (var p in protectedPaths)
            {
                if (!string.IsNullOrWhiteSpace(p)) protectedSet.Add(p);
            }
        }
        if (!string.IsNullOrWhiteSpace(effectiveCurrent)) protectedSet.Add(effectiveCurrent);

        try
        {
            string apiUrl = $"https://www.bing.com/HPImageArchive.aspx?format=js&idx=0&n={Math.Clamp(count, 1, 8)}&mkt=zh-CN";
            using var resp = await Http.GetAsync(apiUrl, ct);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("images", out var images))
            {
                int mFallback = MirrorLocalBingAppCache();
                return (0, mFallback, deduped, "Bing 接口未返回壁纸列表", replacementPath);
            }

            var existingByKey = BuildBingKeyIndex();

            foreach (var img in images.EnumerateArray())
            {
                string startDate = img.TryGetProperty("startdate", out var sd) ? (sd.GetString() ?? "") : "";
                string title = img.TryGetProperty("title", out var tl) ? (tl.GetString() ?? "") : "";
                string copyright = img.TryGetProperty("copyright", out var cp) ? (cp.GetString() ?? "") : "";
                string urlBase = img.TryGetProperty("urlbase", out var ub) ? (ub.GetString() ?? "") : "";
                string fallbackUrl = img.TryGetProperty("url", out var fu) ? (fu.GetString() ?? "") : "";

                if (string.IsNullOrWhiteSpace(urlBase)) continue;

                string safeId = ExtractBingId(urlBase);
                string fileName = $"{startDate}_{safeId}_UHD.jpg";
                string destPath = Path.Combine(BingDir, fileName);
                string canonicalKey = ExtractCanonicalBingKey(fileName);

                var metaRec = new BingMetaRecord
                {
                    FileName = fileName,
                    Title = string.IsNullOrWhiteSpace(title) ? FormatBingFallbackTitle(fileName) : title,
                    Copyright = copyright,
                    StartDate = startDate
                };

                // If an existing non-_bing file already holds this canonical photo, reuse it cleanly
                if (existingByKey.TryGetValue(canonicalKey, out var existingFiles))
                {
                    var existingApiFile = existingFiles.FirstOrDefault(p => !p.EndsWith("_bing.jpg", StringComparison.OrdinalIgnoreCase));
                    if (existingApiFile != null && File.Exists(existingApiFile) && new FileInfo(existingApiFile).Length >= 20_000)
                    {
                        string exName = Path.GetFileName(existingApiFile);
                        metaRec.FileName = exName;
                        _bingMeta[exName] = metaRec;
                        continue;
                    }
                }

                _bingMeta[fileName] = metaRec;

                if (!File.Exists(destPath) || new FileInfo(destPath).Length < 20_000)
                {
                    string uhdUrl = $"https://www.bing.com{urlBase}_UHD.jpg";
                    bool ok = await DownloadFileAsync(uhdUrl, destPath, ct);
                    if (!ok && !string.IsNullOrWhiteSpace(fallbackUrl))
                    {
                        string fUrl = fallbackUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                            ? fallbackUrl
                            : "https://www.bing.com" + fallbackUrl;
                        ok = await DownloadFileAsync(fUrl, destPath, ct);
                    }
                    if (ok)
                    {
                        downloaded++;
                        // Remove any inferior _bing.jpg copy of the same image
                        if (existingByKey.TryGetValue(canonicalKey, out var dupList))
                        {
                            foreach (var dup in dupList.Where(p => p.EndsWith("_bing.jpg", StringComparison.OrdinalIgnoreCase)))
                            {
                                if (!string.IsNullOrWhiteSpace(effectiveCurrent) && IsSameWallpaper(dup, effectiveCurrent))
                                {
                                    replacementPath = destPath;
                                    effectiveCurrent = destPath;
                                }
                                try { File.Delete(dup); _bingMeta.Remove(Path.GetFileName(dup)); deduped++; } catch { }
                            }
                        }
                    }
                }
            }

            // Mirror any older Bing Wallpaper app photos whose canonical key isn't already present
            int mirrored = MirrorLocalBingAppCache();
            deduped += DeduplicateBingDirectory(effectiveCurrent, out var repl2);
            if (!string.IsNullOrWhiteSpace(repl2))
            {
                replacementPath = repl2;
                protectedSet.Add(repl2);
            }
            PruneOldBingWallpapers(maxKeep: 30, protectedSet);
            SaveBingMeta();

            string summary = $"Bing 同步完成：新增 {downloaded} 张";
            if (mirrored > 0) summary += $"，补充缓存 {mirrored} 张";
            if (deduped > 0) summary += $"，已去重 {deduped} 张";
            return (downloaded, mirrored, deduped, summary, replacementPath);
        }
        catch (Exception ex)
        {
            int mirrored = MirrorLocalBingAppCache();
            deduped += DeduplicateBingDirectory(effectiveCurrent, out var repl3);
            if (!string.IsNullOrWhiteSpace(repl3)) replacementPath = repl3;
            SaveBingMeta();
            return (downloaded, mirrored, deduped, $"Bing 拉取受限（已保留本地壁纸）：{ex.Message}", replacementPath);
        }
    }

    private Dictionary<string, List<string>> BuildBingKeyIndex()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(BingDir)) return map;
        foreach (var fp in Directory.EnumerateFiles(BingDir).Where(IsImageFile))
        {
            string key = ExtractCanonicalBingKey(Path.GetFileName(fp));
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<string>();
                map[key] = list;
            }
            list.Add(fp);
        }
        return map;
    }

    public int MirrorLocalBingAppCache()
    {
        int copied = 0;
        try
        {
            string pkgRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (!Directory.Exists(pkgRoot)) return 0;

            var existingKeys = new HashSet<string>(BuildBingKeyIndex().Keys, StringComparer.OrdinalIgnoreCase);

            foreach (var pkg in Directory.EnumerateDirectories(pkgRoot, "*BingWallpaper*"))
            {
                string bingImgDir = Path.Combine(pkg, "LocalState", "images", "bing");
                if (!Directory.Exists(bingImgDir)) continue;

                foreach (var fp in Directory.EnumerateFiles(bingImgDir, "*_UHD_bing.jpg"))
                {
                    try
                    {
                        var fi = new FileInfo(fp);
                        if (fi.Length < 40_000) continue;

                        string key = ExtractCanonicalBingKey(fi.Name);
                        if (existingKeys.Contains(key)) continue;

                        string dest = Path.Combine(BingDir, fi.Name);
                        if (!File.Exists(dest))
                        {
                            File.Copy(fp, dest, overwrite: false);
                            existingKeys.Add(key);
                            copied++;
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return copied;
    }

    /// <summary>
    /// Scans ONLY local Insider ZIPs / Downloads / Windows Themes (zero unsolicited huge background downloads).
    /// Online packs are strictly downloaded on-demand via DownloadInsiderPackAsync.
    /// </summary>
    public int SyncLocalInsiderOnly()
    {
        int added = 0;

        foreach (var zip in Directory.EnumerateFiles(InsiderDir, "*.zip").ToList())
        {
            added += ExtractZipImagesToInsiderDir(zip, deleteZipAfter: true);
        }

        try
        {
            string dlDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(dlDir))
            {
                foreach (var zip in Directory.EnumerateFiles(dlDir, "*.zip"))
                {
                    var name = Path.GetFileName(zip);
                    if (name.Contains("wip", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("insider", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("wallpaper", StringComparison.OrdinalIgnoreCase))
                    {
                        added += ExtractZipImagesToInsiderDir(zip, deleteZipAfter: false);
                    }
                }
            }
        }
        catch { }

        added += ImportLocalWindowsInsiderThemes();
        return added;
    }

    /// <summary>
    /// Discovers recent years' official Windows Insider & Microsoft Design wallpaper packs on demand
    /// from microsoft.design/wallpapers/ + WP REST media endpoint, merged with verified built-in packs.
    /// </summary>
    public async Task<List<OfficialInsiderPackItem>> DiscoverOfficialInsiderPacksAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        var packsByUrl = new Dictionary<string, OfficialInsiderPack>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in BuiltInInsiderPacks)
        {
            packsByUrl[p.Url] = p;
        }

        bool loadedFromCache = false;
        if (!forceRefresh && File.Exists(_catalogCachePath))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<CachedCatalog>(File.ReadAllText(_catalogCachePath));
                if (cached != null && (DateTime.UtcNow - cached.FetchedUtc) < TimeSpan.FromHours(24) && cached.Packs.Count > 0)
                {
                    foreach (var p in cached.Packs)
                    {
                        if (!p.IsZip && !BuiltInInsiderPacks.Any(b => b.Url.Equals(p.Url, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        if (!packsByUrl.ContainsKey(p.Url)) packsByUrl[p.Url] = p;
                    }
                    loadedFromCache = true;
                }
            }
            catch { }
        }

        if (!loadedFromCache)
        {
            var discovered = new List<OfficialInsiderPack>();
            try
            {
                // 1) Scrape official microsoft.design/wallpapers/ gallery HTML for direct .zip / 4K image packs
                using var resp = await Http.GetAsync(MicrosoftWallpapersGalleryUrl, ct);
                if (resp.IsSuccessStatusCode)
                {
                    string html = await resp.Content.ReadAsStringAsync(ct);
                    ParseMicrosoftDesignLinks(html, discovered);
                }
            }
            catch { }

            try
            {
                // 2) Query WP REST media API for recent Insider / Windows / Bloom / Anniversary ZIP packs
                string[] queries =
                {
                    "https://microsoft.design/wp-json/wp/v2/media?per_page=60&search=wallpaper",
                    "https://microsoft.design/wp-json/wp/v2/media?per_page=40&search=wip"
                };
                foreach (var q in queries)
                {
                    try
                    {
                        using var mResp = await Http.GetAsync(q, ct);
                        if (!mResp.IsSuccessStatusCode) continue;
                        string mJson = await mResp.Content.ReadAsStringAsync(ct);
                        using var doc = JsonDocument.Parse(mJson);
                        if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;

                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            string url = item.TryGetProperty("source_url", out var su) ? (su.GetString() ?? "") : "";
                            if (string.IsNullOrWhiteSpace(url)) continue;
                            bool isZip = url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                            if (!isZip) continue; // Focus on full wallpaper ZIP packs to avoid tiny page icons

                            string fileName = Path.GetFileName(new Uri(url).AbsolutePath);
                            string year = ExtractYearFromUrl(url);
                            string rawTitle = item.TryGetProperty("title", out var tl) && tl.TryGetProperty("rendered", out var rd)
                                ? (rd.GetString() ?? fileName)
                                : fileName;

                            discovered.Add(BuildPackRecord(url, fileName, year, CleanHtmlTitle(rawTitle), isZip: true));
                        }
                    }
                    catch { }
                }
            }
            catch { }

            foreach (var p in discovered)
            {
                if (!packsByUrl.ContainsKey(p.Url))
                {
                    packsByUrl[p.Url] = p;
                }
            }

            try
            {
                var cacheObj = new CachedCatalog
                {
                    FetchedUtc = DateTime.UtcNow,
                    Packs = packsByUrl.Values.ToList()
                };
                File.WriteAllText(_catalogCachePath, JsonSerializer.Serialize(cacheObj, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        return packsByUrl.Values
            .OrderByDescending(p => int.TryParse(p.Year, out int y) ? y : 2020)
            .ThenByDescending(p => p.IsZip)
            .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .Select(BuildPackItem)
            .ToList();
    }

    private static void ParseMicrosoftDesignLinks(string html, List<OfficialInsiderPack> output)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in UploadLinkRegex.Matches(html))
        {
            string url = m.Value;
            if (!seen.Add(url)) continue;

            string year = m.Groups["year"].Value;
            string file = Uri.UnescapeDataString(m.Groups["file"].Value);
            bool isZip = file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

            // Only catalog complete official ZIP wallpaper packs (skip loose page preview images)
            if (!isZip) continue;

            output.Add(BuildPackRecord(url, file, year, Path.GetFileNameWithoutExtension(file), isZip: true));
        }
    }

    private static OfficialInsiderPack BuildPackRecord(string url, string fileName, string year, string rawName, bool isZip)
    {
        string id = "msd_" + Regex.Replace(Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        if (id.Length > 42) id = id[..42];

        string friendly = FormatFriendlyPackTitle(rawName, year);
        bool isInsider = rawName.Contains("wip", StringComparison.OrdinalIgnoreCase) ||
                         rawName.Contains("insider", StringComparison.OrdinalIgnoreCase) ||
                         rawName.Contains("windows", StringComparison.OrdinalIgnoreCase);
        string cat = isInsider ? "Win 内测" : "微软设计";
        string desc = isZip
            ? $"微软官方 {year} 高清壁纸压缩包（按需下载后自动解压）"
            : $"微软官方 {year} 4K 单图壁纸（按需下载）";

        return new OfficialInsiderPack(id, year, friendly, desc, cat, fileName, url, isZip);
    }

    private OfficialInsiderPackItem BuildPackItem(OfficialInsiderPack pack)
    {
        bool downloaded = IsPackDownloaded(pack);
        return new OfficialInsiderPackItem
        {
            Id = pack.Id,
            Year = pack.Year,
            Title = pack.Title,
            Description = pack.Description,
            CategoryTag = pack.CategoryTag,
            FileName = pack.FileName,
            Url = pack.Url,
            IsZip = pack.IsZip,
            IsDownloaded = downloaded,
            StatusText = downloaded ? "已收录到本地内测壁纸库" : pack.Description
        };
    }

    private bool IsPackDownloaded(OfficialInsiderPack pack)
    {
        if (pack.IsZip)
        {
            string marker = Path.Combine(InsiderDir, $".{pack.Id}.done");
            if (File.Exists(marker)) return true;

            string prefix = Path.GetFileNameWithoutExtension(pack.FileName);
            if (Directory.Exists(InsiderDir) &&
                Directory.EnumerateFiles(InsiderDir).Any(f =>
                    IsImageFile(f) && Path.GetFileName(f).Contains(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            return false;
        }

        string dest = Path.Combine(InsiderDir, pack.FileName);
        return File.Exists(dest) && new FileInfo(dest).Length > 20_000;
    }

    /// <summary>
    /// On-demand streaming download of a single selected official pack with live progress reporting.
    /// Automatically extracts ZIP images and deletes the temporary ZIP afterwards.
    /// </summary>
    public async Task<(bool Ok, int AddedCount, bool BlockedByWaf, string Message)> DownloadInsiderPackAsync(
        OfficialInsiderPackItem pack,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        try
        {
            string tempPath = Path.Combine(InsiderDir, pack.FileName + ".dl");
            using var resp = await Http.GetAsync(pack.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                bool waf = (int)resp.StatusCode is 403 or 429 or 503;
                return (false, 0, waf, waf ? "官网触发验证，请点「浏览器下」后导入" : $"下载失败 (HTTP {(int)resp.StatusCode})");
            }

            var contentType = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                return (false, 0, true, "官网返回网页验证，请点「浏览器下」");
            }

            long? totalBytes = resp.Content.Headers.ContentLength;
            long readBytes = 0;
            long lastReportMs = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            await using (var netStream = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = File.Create(tempPath))
            {
                var buffer = new byte[65536];
                int n;
                while ((n = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                    readBytes += n;
                    if (sw.ElapsedMilliseconds - lastReportMs >= 180)
                    {
                        lastReportMs = sw.ElapsedMilliseconds;
                        if (totalBytes.HasValue && totalBytes.Value > 0)
                        {
                            int pct = (int)Math.Clamp(readBytes * 100L / totalBytes.Value, 0, 100);
                            onProgress?.Invoke($"下载中 {pct}% ({readBytes / 1048576.0:F1} / {totalBytes.Value / 1048576.0:F1} MB)");
                        }
                        else
                        {
                            onProgress?.Invoke($"下载中 {readBytes / 1048576.0:F1} MB...");
                        }
                    }
                }
            }

            if (new FileInfo(tempPath).Length < 10_000)
            {
                try { File.Delete(tempPath); } catch { }
                return (false, 0, true, "下载内容过小，可能需要浏览器验证");
            }

            if (pack.IsZip)
            {
                onProgress?.Invoke("正在解压高清壁纸...");
                string zipPath = Path.Combine(InsiderDir, pack.FileName);
                File.Move(tempPath, zipPath, overwrite: true);
                int extracted = ExtractZipImagesToInsiderDir(zipPath, deleteZipAfter: true);
                string marker = Path.Combine(InsiderDir, $".{pack.Id}.done");
                File.WriteAllText(marker, DateTime.Now.ToString("O"));
                return (true, extracted, false, extracted > 0 ? $"已收录 {extracted} 张壁纸" : "压缩包壁纸均已存在");
            }
            else
            {
                string dest = Path.Combine(InsiderDir, pack.FileName);
                File.Move(tempPath, dest, overwrite: true);
                return (true, 1, false, "已收录 1 张 4K 壁纸");
            }
        }
        catch (Exception ex)
        {
            try
            {
                string orphan = Path.Combine(InsiderDir, pack.FileName + ".dl");
                if (File.Exists(orphan)) File.Delete(orphan);
            }
            catch { }
            return (false, 0, false, $"下载异常：{ex.Message}");
        }
    }

    public int ImportLocalWindowsInsiderThemes()
    {
        int copied = 0;
        try
        {
            string themesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Themes");
            if (!Directory.Exists(themesRoot)) return 0;

            foreach (var dir in Directory.EnumerateDirectories(themesRoot))
            {
                var name = Path.GetFileName(dir);
                if (!name.Contains("Insider", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("Horizon", StringComparison.OrdinalIgnoreCase))
                    continue;

                string bgDir = Path.Combine(dir, "DesktopBackground");
                if (!Directory.Exists(bgDir)) continue;

                foreach (var fp in Directory.EnumerateFiles(bgDir))
                {
                    if (!IsImageFile(fp)) continue;
                    string dest = Path.Combine(InsiderDir, $"{name}_{Path.GetFileName(fp)}");
                    if (!File.Exists(dest))
                    {
                        File.Copy(fp, dest, overwrite: false);
                        copied++;
                    }
                }
            }
        }
        catch { }
        return copied;
    }

    public int ImportInsiderFiles(IEnumerable<string> filePaths)
    {
        int added = 0;
        foreach (var path in filePaths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                if (Directory.Exists(path))
                {
                    foreach (var f in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories))
                    {
                        if (IsImageFile(f) && CopyIntoInsiderDir(f)) added++;
                    }
                }
                else if (File.Exists(path))
                {
                    if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        added += ExtractZipImagesToInsiderDir(path, deleteZipAfter: false);
                    }
                    else if (IsImageFile(path) && CopyIntoInsiderDir(path))
                    {
                        added++;
                    }
                }
            }
            catch { }
        }
        return added;
    }

    private bool CopyIntoInsiderDir(string srcPath)
    {
        try
        {
            var fi = new FileInfo(srcPath);
            if (fi.Length < 10_000) return false;
            string dest = Path.Combine(InsiderDir, fi.Name);
            if (File.Exists(dest) && new FileInfo(dest).Length == fi.Length) return false;
            File.Copy(srcPath, dest, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private int ExtractZipImagesToInsiderDir(string zipPath, bool deleteZipAfter)
    {
        int extracted = 0;
        try
        {
            string prefix = Path.GetFileNameWithoutExtension(zipPath);
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    if (entry.FullName.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.Name.StartsWith("._", StringComparison.Ordinal)) continue;
                    if (!IsImageFile(entry.Name)) continue;
                    if (entry.Length < 30_000) continue;

                    string safeName = entry.Name.StartsWith("WIP", StringComparison.OrdinalIgnoreCase)
                        ? entry.Name
                        : $"{prefix}_{entry.Name}";
                    string dest = Path.Combine(InsiderDir, safeName);
                    if (!File.Exists(dest))
                    {
                        entry.ExtractToFile(dest, overwrite: false);
                        extracted++;
                    }
                }
            }
            if (deleteZipAfter)
            {
                try { File.Delete(zipPath); } catch { }
            }
        }
        catch { }
        return extracted;
    }

    public List<WallpaperEntry> LoadAllWallpapers(
        string? currentWallpaperPath,
        HashSet<string>? favoritePaths = null,
        IEnumerable<string>? customFolders = null)
    {
        var list = new List<WallpaperEntry>();
        string curNorm = currentWallpaperPath ?? NativeDesktopService.GetCurrentDesktopWallpaper() ?? "";

        bool IsFav(string path)
        {
            if (favoritePaths == null || favoritePaths.Count == 0) return false;
            if (favoritePaths.Contains(path)) return true;
            string fn = Path.GetFileName(path);
            return favoritePaths.Any(f => string.Equals(Path.GetFileName(f), fn, StringComparison.OrdinalIgnoreCase));
        }

        if (Directory.Exists(BingDir))
        {
            // Deduplicate in-memory by canonical OHR key (preferring API UHD with Chinese metadata)
            var bingFiles = Directory.EnumerateFiles(BingDir)
                .Where(IsImageFile)
                .Select(fp => new FileInfo(fp))
                .Where(fi => fi.Length >= 10_000)
                .OrderByDescending(fi => !fi.Name.EndsWith("_bing.jpg", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(fi => _bingMeta.ContainsKey(fi.Name) ? 1 : 0)
                .ThenByDescending(fi => fi.Length)
                .ToList();

            var seenBingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var fi in bingFiles)
            {
                string key = ExtractCanonicalBingKey(fi.Name);
                if (!seenBingKeys.Add(key)) continue;

                string fileName = fi.Name;
                string title = FormatBingFallbackTitle(fileName);
                string subtitle = "Bing 每日高清壁纸 (UHD)";
                string dateLabel = fi.LastWriteTime.ToString("yyyy-MM-dd");
                DateTime sortTime = fi.LastWriteTime;

                if (_bingMeta.TryGetValue(fileName, out var meta))
                {
                    if (!string.IsNullOrWhiteSpace(meta.Title)) title = meta.Title;
                    if (!string.IsNullOrWhiteSpace(meta.Copyright)) subtitle = meta.Copyright;
                    if (meta.StartDate.Length == 8 &&
                        DateTime.TryParseExact(meta.StartDate, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt))
                    {
                        dateLabel = dt.ToString("yyyy-MM-dd");
                        sortTime = dt.AddHours(12);
                    }
                }
                else if (fileName.Length >= 8 &&
                         DateTime.TryParseExact(fileName.Substring(0, 8), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var fdt))
                {
                    dateLabel = fdt.ToString("yyyy-MM-dd");
                    sortTime = fdt.AddHours(12);
                }

                list.Add(new WallpaperEntry
                {
                    Id = "bing:" + fileName,
                    FullPath = fi.FullName,
                    Title = title,
                    Subtitle = subtitle,
                    DateLabel = dateLabel,
                    Source = WallpaperSourceKind.Bing,
                    SortTime = sortTime,
                    IsCurrent = IsSameWallpaper(fi.FullName, curNorm),
                    IsFavorite = IsFav(fi.FullName)
                });
            }
        }

        if (Directory.Exists(InsiderDir))
        {
            foreach (var fp in Directory.EnumerateFiles(InsiderDir))
            {
                if (!IsImageFile(fp)) continue;
                var fi = new FileInfo(fp);
                if (fi.Length < 10_000) continue;

                string baseName = Path.GetFileNameWithoutExtension(fp);
                list.Add(new WallpaperEntry
                {
                    Id = "insider:" + fi.Name,
                    FullPath = fp,
                    Title = FormatInsiderTitle(baseName),
                    Subtitle = "Windows Insider / 微软官方纪念壁纸",
                    DateLabel = fi.LastWriteTime.ToString("yyyy-MM-dd"),
                    Source = WallpaperSourceKind.WindowsInsider,
                    SortTime = fi.LastWriteTime,
                    IsCurrent = IsSameWallpaper(fp, curNorm),
                    IsFavorite = IsFav(fp)
                });
            }
        }

        if (customFolders != null)
        {
            var seenLocal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int localCount = 0;
            const int maxLocalTotal = 250;

            foreach (var rawDir in customFolders)
            {
                if (localCount >= maxLocalTotal) break;
                if (string.IsNullOrWhiteSpace(rawDir) || !Directory.Exists(rawDir)) continue;

                string folderLabel = Path.GetFileName(rawDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(folderLabel)) folderLabel = rawDir;

                var dirsToScan = new List<string> { rawDir };
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(rawDir).Take(20))
                    {
                        dirsToScan.Add(sub);
                    }
                }
                catch { }

                foreach (var d in dirsToScan)
                {
                    if (localCount >= maxLocalTotal) break;
                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(d); }
                    catch { continue; }

                    foreach (var fp in files)
                    {
                        if (localCount >= maxLocalTotal) break;
                        if (!IsImageFile(fp) || !seenLocal.Add(fp)) continue;
                        try
                        {
                            var fi = new FileInfo(fp);
                            if (fi.Length < 10_000) continue;

                            list.Add(new WallpaperEntry
                            {
                                Id = "local:" + fp,
                                FullPath = fp,
                                Title = Path.GetFileNameWithoutExtension(fp),
                                Subtitle = $"本地目录 · {folderLabel}",
                                DateLabel = fi.LastWriteTime.ToString("yyyy-MM-dd"),
                                Source = WallpaperSourceKind.LocalFolder,
                                SortTime = fi.LastWriteTime,
                                IsCurrent = IsSameWallpaper(fp, curNorm),
                                IsFavorite = IsFav(fp)
                            });
                            localCount++;
                        }
                        catch { }
                    }
                }
            }
        }

        return list.OrderByDescending(w => w.SortTime).ThenBy(w => w.Title).ToList();
    }

    public List<WallpaperEntry> FilterBySourceMode(List<WallpaperEntry> all, string sourceMode)
    {
        return sourceMode switch
        {
            "Bing" => all.Where(w => w.Source == WallpaperSourceKind.Bing).ToList(),
            "Insider" => all.Where(w => w.Source == WallpaperSourceKind.WindowsInsider).ToList(),
            "Local" => all.Where(w => w.Source == WallpaperSourceKind.LocalFolder).ToList(),
            "Favorites" => all.Where(w => w.IsFavorite).ToList(),
            _ => all
        };
    }

    public bool DeleteWallpaper(WallpaperEntry entry)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.FullPath)) return false;
        try
        {
            if (File.Exists(entry.FullPath))
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    entry.FullPath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            string fileName = Path.GetFileName(entry.FullPath);
            if (_bingMeta.Remove(fileName))
            {
                SaveBingMeta();
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public WallpaperEntry? PickNextWallpaper(List<WallpaperEntry> all, string sourceMode, string? currentPath)
    {
        var pool = FilterBySourceMode(all, sourceMode);
        if (pool.Count == 0) pool = all;
        if (pool.Count == 0) return null;

        int idx = pool.FindIndex(w => IsSameWallpaper(w.FullPath, currentPath ?? ""));
        if (idx < 0) return pool[0];
        return pool[(idx + 1) % pool.Count];
    }

    public bool ShouldAutoRotate(WorkbenchConfig cfg)
    {
        if (!cfg.WallpaperFeatureEnabled) return false;
        if (cfg.WallpaperAutoMode == "Manual") return false;
        if (cfg.LastWallpaperSwitchUtc == null) return false;

        var elapsed = DateTime.UtcNow - cfg.LastWallpaperSwitchUtc.Value;
        return cfg.WallpaperAutoMode switch
        {
            "Hourly" => elapsed >= TimeSpan.FromHours(1),
            "Every6Hours" => elapsed >= TimeSpan.FromHours(6),
            "Daily" => cfg.LastWallpaperSwitchUtc.Value.ToLocalTime().Date < DateTime.Now.Date,
            _ => false
        };
    }

    private static async Task<bool> DownloadFileAsync(string url, string destPath, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return false;

            var contentType = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase)) return false;

            string tmp = destPath + ".dl";
            await using (var fs = File.Create(tmp))
            {
                await resp.Content.CopyToAsync(fs, ct);
            }

            if (new FileInfo(tmp).Length < 10_000)
            {
                File.Delete(tmp);
                return false;
            }

            File.Move(tmp, destPath, overwrite: true);
            return true;
        }
        catch
        {
            try
            {
                string tmp = destPath + ".dl";
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch { }
            return false;
        }
    }

    internal void PruneOldBingWallpapers(int maxKeep, HashSet<string>? protectedPaths = null)
    {
        try
        {
            bool IsProtected(FileInfo fi)
            {
                if (protectedPaths == null || protectedPaths.Count == 0) return false;
                if (protectedPaths.Contains(fi.FullName)) return true;
                return protectedPaths.Any(p => string.Equals(Path.GetFileName(p), fi.Name, StringComparison.OrdinalIgnoreCase));
            }

            var files = Directory.EnumerateFiles(BingDir)
                .Where(IsImageFile)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.Name)
                .ToList();

            var toDelete = files.Skip(maxKeep).Where(f => !IsProtected(f)).ToList();
            foreach (var f in toDelete)
            {
                try
                {
                    f.Delete();
                    _bingMeta.Remove(f.Name);
                }
                catch { }
            }

            // Remove stale metadata entries whose image files no longer exist on disk
            var existingNames = new HashSet<string>(
                Directory.EnumerateFiles(BingDir).Where(IsImageFile).Select(Path.GetFileName)!,
                StringComparer.OrdinalIgnoreCase);
            var staleKeys = _bingMeta.Keys.Where(k => !existingNames.Contains(k)).ToList();
            foreach (var k in staleKeys)
            {
                _bingMeta.Remove(k);
            }
        }
        catch { }
    }

    private static string ExtractBingId(string urlBase)
    {
        int idx = urlBase.IndexOf("id=", StringComparison.OrdinalIgnoreCase);
        string raw = idx >= 0 ? urlBase.Substring(idx + 3) : Path.GetFileName(urlBase);
        foreach (var ch in Path.GetInvalidFileNameChars()) raw = raw.Replace(ch, '_');
        return string.IsNullOrWhiteSpace(raw) ? "BingImage" : raw;
    }

    private static string ExtractYearFromUrl(string url)
    {
        var m = Regex.Match(url, @"/uploads/(20\d{2})/");
        return m.Success ? m.Groups[1].Value : DateTime.Now.Year.ToString();
    }

    private static string CleanHtmlTitle(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "微软官方壁纸包";
        return Regex.Replace(s, "<.*?>", "").Replace("&amp;", "&").Replace("&#8211;", "-").Trim();
    }

    private static string FormatFriendlyPackTitle(string raw, string year)
    {
        string s = raw.Replace("_", " ").Replace("-", " ").Trim();
        s = Regex.Replace(s, @"\s+", " ");
        if (s.Contains("wip12", StringComparison.OrdinalIgnoreCase)) return "WIP 12周年官方纪念包";
        if (s.Contains("wip11", StringComparison.OrdinalIgnoreCase)) return "WIP 11周年官方纪念包";
        if (s.Contains("wip10", StringComparison.OrdinalIgnoreCase) || s.Contains("10th", StringComparison.OrdinalIgnoreCase)) return "WIP 10周年官方纪念包";
        if (s.Contains("wip9", StringComparison.OrdinalIgnoreCase) || s.Contains("9th", StringComparison.OrdinalIgnoreCase)) return "WIP 9周年官方纪念包";
        if (s.Contains("50th", StringComparison.OrdinalIgnoreCase)) return $"微软 50周年纪念壁纸 ({year})";
        if (s.Contains("pride", StringComparison.OrdinalIgnoreCase)) return $"微软 Pride 官方艺术壁纸 ({year})";
        if (s.Contains("bloom", StringComparison.OrdinalIgnoreCase)) return $"Windows 11 Bloom 官方壁纸 ({year})";
        return s.Length > 40 ? s[..40] + "…" : s;
    }

    private static string FormatBingFallbackTitle(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        int ohr = name.IndexOf("OHR.", StringComparison.OrdinalIgnoreCase);
        if (ohr >= 0)
        {
            name = name.Substring(ohr + 4);
            int under = name.IndexOf('_');
            if (under > 0) name = name.Substring(0, under);
        }
        return name;
    }

    private static string FormatInsiderTitle(string baseName)
    {
        return baseName
            .Replace("wip12-wallpaper_", "WIP 12周年 · ")
            .Replace("WP12-DM", "深色")
            .Replace("WP12-LM", "浅色")
            .Replace("_", " ")
            .Replace("-", " ")
            .Replace("WIP12", "WIP 12周年")
            .Replace("WIP 5th Anniversary", "WIP 5周年官方纪念")
            .Replace("WIP 7th Anniversary Light", "WIP 7周年 · 浅色 4K")
            .Replace("WIP 7th Anniversary Dark", "WIP 7周年 · 深色 4K")
            .Trim();
    }

    private static bool IsImageFile(string path)
    {
        var ext = Path.GetExtension(path);
        return ImageExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSameWallpaper(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
    }

    public static bool? AnalyzeIsDarkWallpaper(string? preferredPath = null)
    {
        try
        {
            string? path = preferredPath;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                path = NativeDesktopService.GetCurrentDesktopWallpaper();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                var transcoded = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
                if (File.Exists(transcoded)) path = transcoded;
            }
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var img = System.Drawing.Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);
            const int sw = 48, sh = 27;
            using var bmp = new System.Drawing.Bitmap(sw, sh, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Low;
                g.DrawImage(img, 0, 0, sw, sh);
            }

            double topSum = 0;
            int topCount = 0;
            double allSum = 0;
            int allCount = 0;
            int topRows = Math.Max(1, (int)Math.Round(sh * 0.35));

            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    var px = bmp.GetPixel(x, y);
                    double luma = 0.2126 * px.R + 0.7152 * px.G + 0.0722 * px.B;
                    allSum += luma;
                    allCount++;
                    if (y < topRows)
                    {
                        topSum += luma;
                        topCount++;
                    }
                }
            }

            if (allCount == 0 || topCount == 0) return null;
            double weightedLuma = (topSum / topCount) * 0.65 + (allSum / allCount) * 0.35;
            return weightedLuma < 128.0;
        }
        catch
        {
            return null;
        }
    }
}
