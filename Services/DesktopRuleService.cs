using System.IO;
using DeskWorkbench.Models;

namespace DeskWorkbench.Services;

/// <summary>
/// Safe, opt-in desktop auto-classification rules engine (Fences Folder Rules style).
/// Never touches shortcuts (.lnk/.url), hidden files, directories, or in-progress downloads.
/// </summary>
public static class DesktopRuleService
{
    private static readonly HashSet<string> ProtectedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".appref-ms", ".website", ".ini", ".tmp", ".crdownload", ".part", ".download", ".partial"
    };

    public static List<DesktopRule> CreateDefaultPresetRules()
    {
        return new List<DesktopRule>
        {
            new()
            {
                Id = "preset_docs",
                Name = "文档与表格",
                Enabled = true,
                Extensions = ".doc;.docx;.xls;.xlsx;.csv;.ppt;.pptx;.pdf;.txt;.md",
                Keywords = "",
                TargetFolder = "01_文档表格"
            },
            new()
            {
                Id = "preset_images",
                Name = "图片与设计素材",
                Enabled = true,
                Extensions = ".png;.jpg;.jpeg;.webp;.gif;.bmp;.svg;.psd;.ai",
                Keywords = "",
                TargetFolder = "02_图片素材"
            },
            new()
            {
                Id = "preset_archives",
                Name = "压缩包与安装包",
                Enabled = true,
                Extensions = ".zip;.rar;.7z;.tar;.gz;.exe;.msi;.dmg",
                Keywords = "",
                TargetFolder = "03_压缩与安装包"
            }
        };
    }

    public static string ResolveTargetDirectory(string targetFolder)
    {
        if (string.IsNullOrWhiteSpace(targetFolder)) return string.Empty;
        string trimmed = targetFolder.Trim();
        if (Path.IsPathRooted(trimmed)) return trimmed;
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        return Path.Combine(desktop, trimmed);
    }

    public static bool IsEligibleDesktopFile(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath)) return false;
        try
        {
            var fi = new FileInfo(fullPath);
            if ((fi.Attributes & FileAttributes.Hidden) != 0) return false;
            string name = fi.Name;
            if (name.StartsWith("~$", StringComparison.Ordinal) ||
                name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase))
                return false;

            string ext = fi.Extension;
            if (!string.IsNullOrEmpty(ext) && ProtectedExtensions.Contains(ext)) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static DesktopRule? MatchRule(string filePath, IEnumerable<DesktopRule> rules)
    {
        if (!IsEligibleDesktopFile(filePath)) return null;
        string fileName = Path.GetFileName(filePath);
        string ext = Path.GetExtension(filePath);

        foreach (var rule in rules)
        {
            if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.TargetFolder)) continue;

            bool hasExtFilter = !string.IsNullOrWhiteSpace(rule.Extensions);
            bool hasKwFilter = !string.IsNullOrWhiteSpace(rule.Keywords);
            if (!hasExtFilter && !hasKwFilter) continue;

            bool extMatch = false;
            if (hasExtFilter && !string.IsNullOrEmpty(ext))
            {
                var exts = rule.Extensions.Split(new[] { ';', ',', '，', '；', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in exts)
                {
                    string norm = raw.Trim();
                    if (!norm.StartsWith('.')) norm = "." + norm;
                    if (ext.Equals(norm, StringComparison.OrdinalIgnoreCase))
                    {
                        extMatch = true;
                        break;
                    }
                }
            }

            bool kwMatch = false;
            if (hasKwFilter)
            {
                var kws = rule.Keywords.Split(new[] { ';', ',', '，', '；' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in kws)
                {
                    string kw = raw.Trim();
                    if (kw.Length > 0 && fileName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        kwMatch = true;
                        break;
                    }
                }
            }

            if (extMatch || kwMatch)
            {
                return rule;
            }
        }
        return null;
    }

    public static (int Count, Dictionary<string, int> PerRule, List<string> TargetDirs) ApplyRulesToDesktop(
        IEnumerable<DesktopRule> rules,
        bool dryRun = false)
    {
        var ruleList = rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.TargetFolder)).ToList();
        var perRule = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var targetDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;

        if (ruleList.Count == 0)
            return (0, perRule, new List<string>());

        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!Directory.Exists(desktopDir))
            return (0, perRule, new List<string>());

        foreach (var fp in Directory.EnumerateFiles(desktopDir).ToList())
        {
            var matched = MatchRule(fp, ruleList);
            if (matched == null) continue;

            string destDir = ResolveTargetDirectory(matched.TargetFolder);
            if (string.IsNullOrWhiteSpace(destDir)) continue;
            if (string.Equals(Path.GetFullPath(destDir).TrimEnd('\\'), Path.GetFullPath(desktopDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                continue;

            if (dryRun)
            {
                count++;
                perRule[matched.Name] = perRule.GetValueOrDefault(matched.Name) + 1;
                targetDirs.Add(destDir);
                continue;
            }

            if (MoveFileSafely(fp, destDir))
            {
                count++;
                perRule[matched.Name] = perRule.GetValueOrDefault(matched.Name) + 1;
                targetDirs.Add(destDir);
            }
        }

        return (count, perRule, targetDirs.ToList());
    }

    public static (bool Moved, string RuleName, string DestDir) ApplyRulesToSingleFile(
        string filePath,
        IEnumerable<DesktopRule> rules)
    {
        var matched = MatchRule(filePath, rules);
        if (matched == null) return (false, string.Empty, string.Empty);

        string destDir = ResolveTargetDirectory(matched.TargetFolder);
        if (string.IsNullOrWhiteSpace(destDir)) return (false, string.Empty, string.Empty);

        bool moved = MoveFileSafely(filePath, destDir);
        return (moved, matched.Name, destDir);
    }

    private static bool MoveFileSafely(string srcPath, string destDir)
    {
        try
        {
            Directory.CreateDirectory(destDir);
            string fileName = Path.GetFileName(srcPath);
            string destPath = Path.Combine(destDir, fileName);
            if (string.Equals(Path.GetFullPath(srcPath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                return false;

            if (File.Exists(destPath))
            {
                string stem = Path.GetFileNameWithoutExtension(fileName);
                string ext = Path.GetExtension(fileName);
                destPath = Path.Combine(destDir, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
                int seq = 1;
                while (File.Exists(destPath) && seq < 50)
                {
                    destPath = Path.Combine(destDir, $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss}_{seq}{ext}");
                    seq++;
                }
            }

            File.Move(srcPath, destPath);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
