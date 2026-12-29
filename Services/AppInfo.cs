using System.Reflection;

namespace DeskWorkbench.Services;

/// <summary>
/// Single source of truth for application identity, branding copy, and assembly version.
/// </summary>
public static class AppInfo
{
    public const string AppName = "熊猫烧香";
    public const string AppEnglishName = "PandaSanqing";
    public const string AppSubtitle = "赛博三清 · Win11 桌面整理与融合壁纸工作台";
    public const string Tagline = "玉清软件 · 上清文件 · 太清壁纸 · 165Hz 隐身抽屉";
    public const string SanqingMotto = "敬奉三清 · 桌面无尘 · 纯绿零遥测";
    public const string GreenPledge = "纯绿色本地工具 · 零遥测零捆绑 · 退出自动还原原生桌面";
    public const string AuthorLine = "绾海 · wenfeng.xyz";
    public const string GitHubRepo = "Wanha1/PandaSanqing";
    public const string GitHubRepoUrl = "https://github.com/Wanha1/PandaSanqing";
    public const string GitHubReleasesUrl = "https://github.com/Wanha1/PandaSanqing/releases/latest";
    public const string DefaultUpdateFeedUrl = "https://api.github.com/repos/Wanha1/PandaSanqing/releases/latest";

    public static Version RawVersion { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(3, 6, 0, 0);
    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        var v = RawVersion ?? new Version(3, 6, 0, 0);
        return $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    /// <summary>
    /// WinForms NotifyIcon.Text throws ArgumentOutOfRangeException when length exceeds 63 characters.
    /// </summary>
    public static string SafeTrayText(string text)
    {
        if (string.IsNullOrEmpty(text)) return $"{AppName} {Version}";
        return text.Length <= 63 ? text : text[..62] + "…";
    }
}
