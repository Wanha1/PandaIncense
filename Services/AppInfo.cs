using System.Reflection;

namespace DeskWorkbench.Services;

/// <summary>
/// Single source of truth for application identity, branding copy, and assembly version.
/// </summary>
public static class AppInfo
{
    public const string AppName = "熊猫烧香";
    public const string AppEnglishName = "PandaIncense";
    public const string AppSubtitle = "Win11 原生桌面整理、隐身抽屉与融合壁纸工作台";
    public const string Tagline = "左软件右文件 · 165Hz 隐身抽屉 · 融合壁纸中心";
    public const string SanqingMotto = "敬奉三清 · 桌面无尘 · 纯绿零遥测";
    public const string GreenPledge = "纯绿色本地工具 · 零遥测零捆绑 · 退出自动还原原生桌面";
    public const string AuthorLine = "绾海 · wenfeng.xyz";
    public const string GitHubRepo = "Wanha1/PandaIncense";
    public const string GitHubRepoUrl = "https://github.com/Wanha1/PandaIncense";
    public const string GitHubReleasesUrl = "https://github.com/Wanha1/PandaIncense/releases/latest";
    public const string DefaultUpdateFeedUrl = "https://api.github.com/repos/Wanha1/PandaIncense/releases/latest";

    public static Version RawVersion { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(3, 14, 0, 0);
    public static string InformationalVersion { get; } = ResolveInformationalVersion();
    public static bool IsPreRelease { get; } = InformationalVersion.Contains('-', StringComparison.Ordinal);
    public static string Version { get; } = ResolveVersion();

    private static string ResolveInformationalVersion()
    {
        var attr = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        string? info = attr?.InformationalVersion?.Trim();
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plusIdx = info.IndexOf('+');
            if (plusIdx > 0) info = info[..plusIdx];
            return info;
        }
        var v = RawVersion ?? new Version(3, 14, 0, 0);
        return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    private static string ResolveVersion()
    {
        string info = InformationalVersion;
        if (info.Contains('-', StringComparison.Ordinal))
        {
            return info.StartsWith('v') || info.StartsWith('V') ? $"v{info[1..]}" : $"v{info}";
        }
        var v = RawVersion ?? new Version(3, 14, 0, 0);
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
