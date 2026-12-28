using System.Runtime.InteropServices;
using DriftLight.Models;

namespace DriftLight.Services;

public static class ChineseConverter
{
    private const uint LCMAP_SIMPLIFIED_CHINESE = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int LCMapStringEx(
        string lpLocaleName,
        uint dwMapFlags,
        string lpSrcStr,
        int cchSrc,
        [Out] char[]? lpDestStr,
        int cchDest,
        IntPtr lpVersionInformation,
        IntPtr lpReserved,
        IntPtr sortHandle);

    public static bool ContainsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
        {
            if (c >= '\u4E00' && c <= '\u9FFF') return true;
        }
        return false;
    }

    public static bool ContainsJapaneseKana(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (char c in text)
        {
            if ((c >= '\u3040' && c <= '\u30FF') || (c >= '\u31F0' && c <= '\u31FF'))
                return true;
        }
        return false;
    }

    public static string ToSimplified(string text)
    {
        if (string.IsNullOrEmpty(text) || !ContainsCjk(text))
            return text;

        int required = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, text, text.Length, null, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (required <= 0) return text;

        var buffer = new char[required];
        int written = LCMapStringEx("zh-CN", LCMAP_SIMPLIFIED_CHINESE, text, text.Length, buffer, buffer.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return written > 0 ? new string(buffer, 0, written) : text;
    }

    public static void NormalizeToSimplified(LyricsDocument doc)
    {
        if (doc.Lines.Count == 0) return;

        // Check if the overall song lyrics are Japanese (contains hiragana/katakana) so we don't alter Japanese kanji
        bool isJapaneseSong = doc.Lines.Any(l => ContainsJapaneseKana(l.Text));

        foreach (var line in doc.Lines)
        {
            if (!isJapaneseSong && ContainsCjk(line.Text))
            {
                line.Text = ToSimplified(line.Text);
                if (line.Words is not null)
                {
                    foreach (var w in line.Words)
                    {
                        if (ContainsCjk(w.Text))
                            w.Text = ToSimplified(w.Text);
                    }
                }
            }

            if (!string.IsNullOrEmpty(line.Translation) && ContainsCjk(line.Translation))
            {
                line.Translation = ToSimplified(line.Translation);
            }
        }
    }
}
