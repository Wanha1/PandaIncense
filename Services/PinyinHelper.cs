using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskWorkbench.Services;

/// <summary>
/// Zero-dependency Chinese Pinyin initials helper (covers all 3,755 GB2312 Level-1 Hanzi).
/// Lets users search "西河" by typing "xh" or "断电测试" by typing "ddcs" without switching IME.
/// </summary>
public static class PinyinHelper
{
    private const uint CP_GBK = 936;
    private const int MaxCacheCount = 2000;
    private static readonly ConcurrentDictionary<string, string> InitialsCache = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int WideCharToMultiByte(
        uint codePage, uint dwFlags, string lpWideCharStr, int cchWideChar,
        byte[]? lpMultiByteStr, int cbMultiByte, IntPtr lpDefaultChar, IntPtr lpUsedDefaultChar);

    private static readonly int[] SectionBounds =
    {
        45217, 45253, 45761, 46318, 46826, 47010, 47297, 47614, 48119,
        49062, 49324, 49896, 50371, 50614, 50622, 50906, 51387, 51446,
        52218, 52698, 52980, 53689, 54481, 55290
    };

    private static readonly char[] SectionLetters =
    {
        'a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'j',
        'k', 'l', 'm', 'n', 'o', 'p', 'q', 'r', 's',
        't', 'w', 'x', 'y', 'z'
    };

    public static string GetInitials(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (InitialsCache.TryGetValue(text, out var cached)) return cached;

        var sb = new StringBuilder(text.Length);
        var buf = new byte[4];
        foreach (char ch in text)
        {
            if (ch < 128)
            {
                if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
                continue;
            }

            if (ch >= 0x4E00 && ch <= 0x9FFF)
            {
                char py = GetSingleHanziInitial(ch, buf);
                if (py != '\0') sb.Append(py);
            }
        }

        string result = sb.ToString();
        if (InitialsCache.Count >= MaxCacheCount)
        {
            InitialsCache.Clear();
        }
        InitialsCache[text] = result;
        return result;
    }

    public static bool MatchesQueryOrPinyin(string text, string token)
    {
        if (string.IsNullOrEmpty(token)) return true;
        if (string.IsNullOrEmpty(text)) return false;

        if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;

        // Only run Pinyin initials match for pure ASCII letter tokens
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
        }

        string initials = GetInitials(text);
        return initials.Contains(token, StringComparison.OrdinalIgnoreCase);
    }

    private static char GetSingleHanziInitial(char ch, byte[] buf)
    {
        try
        {
            int bytes = WideCharToMultiByte(CP_GBK, 0, ch.ToString(), 1, buf, buf.Length, IntPtr.Zero, IntPtr.Zero);
            if (bytes != 2) return '\0';
            int code = (buf[0] << 8) | buf[1];
            if (code < 45217 || code > 55289) return '\0';

            for (int i = 0; i < SectionLetters.Length; i++)
            {
                if (code >= SectionBounds[i] && code < SectionBounds[i + 1])
                {
                    return SectionLetters[i];
                }
            }
        }
        catch { }
        return '\0';
    }
}
