using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DriftLight.Models;

namespace DriftLight.Services;

public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"^\[(ti|ar|al|by|offset|re|ve):", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MetadataTagRegex();

    [GeneratedRegex(@"^\[(\d+),(\d+)\](.+)$", RegexOptions.Compiled)]
    private static partial Regex YrcLineRegex();

    [GeneratedRegex(@"\((\d+),(\d+),\d+\)([^\(]*)", RegexOptions.Compiled)]
    private static partial Regex YrcWordRegex();

    public static LyricsDocument ParseYrc(string? yrcText, string? translationLrc = null, string source = "NetEase-YRC")
    {
        if (string.IsNullOrWhiteSpace(yrcText))
            return new LyricsDocument { Source = source };

        var lines = new List<LyricLine>();
        var rawLines = yrcText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var raw in rawLines)
        {
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('{')) continue;

            var lineMatch = YrcLineRegex().Match(trimmed);
            if (!lineMatch.Success) continue;

            if (!long.TryParse(lineMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lineStartMs))
                continue;
            if (!long.TryParse(lineMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lineDurMs))
                continue;

            var body = lineMatch.Groups[3].Value;
            var wordMatches = YrcWordRegex().Matches(body);
            if (wordMatches.Count == 0) continue;

            var words = new List<LyricWord>(wordMatches.Count);
            var sb = new StringBuilder();

            foreach (Match wm in wordMatches)
            {
                if (!long.TryParse(wm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long wStart))
                    continue;
                if (!long.TryParse(wm.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long wDur))
                    continue;
                var wText = wm.Groups[3].Value;
                if (string.IsNullOrEmpty(wText)) continue;

                words.Add(new LyricWord
                {
                    Start = TimeSpan.FromMilliseconds(wStart),
                    Duration = TimeSpan.FromMilliseconds(Math.Max(wDur, 40)),
                    Text = wText
                });
                sb.Append(wText);
            }

            var fullText = sb.ToString().Trim();
            if (string.IsNullOrEmpty(fullText)) continue;

            // Skip credit lines at 0ms with 0 duration
            if (lineStartMs == 0 && lineDurMs == 0) continue;

            lines.Add(new LyricLine
            {
                Time = TimeSpan.FromMilliseconds(lineStartMs),
                EndTime = TimeSpan.FromMilliseconds(lineStartMs + Math.Max(lineDurMs, 500)),
                Text = fullText,
                Words = words
            });
        }

        if (lines.Count == 0)
            return new LyricsDocument { Source = source };

        lines.Sort((a, b) => a.Time.CompareTo(b.Time));

        if (!string.IsNullOrWhiteSpace(translationLrc))
        {
            var transLines = ParseLrcLines(translationLrc);
            MergeTranslations(lines, transLines);
        }

        return new LyricsDocument
        {
            Lines = lines,
            IsSynced = true,
            HasNativeWordTimings = true,
            Source = source
        };
    }

    public static LyricsDocument Parse(string? syncedLrc, string? translationLrc = null, string? plainLyrics = null, string source = "")
    {
        if (!string.IsNullOrWhiteSpace(syncedLrc))
        {
            var mainLines = ParseLrcLines(syncedLrc);
            if (mainLines.Count > 0)
            {
                if (!string.IsNullOrWhiteSpace(translationLrc))
                {
                    var transLines = ParseLrcLines(translationLrc);
                    MergeTranslations(mainLines, transLines);
                }

                PopulateEstimatedWordTimings(mainLines);

                return new LyricsDocument
                {
                    Lines = mainLines,
                    IsSynced = true,
                    HasNativeWordTimings = false,
                    Source = source
                };
            }
        }

        if (!string.IsNullOrWhiteSpace(plainLyrics))
        {
            var lines = plainLyrics
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrEmpty(l))
                .Select(l => new LyricLine { Time = TimeSpan.Zero, Text = l })
                .ToList();

            if (lines.Count > 0)
            {
                return new LyricsDocument
                {
                    Lines = lines,
                    IsSynced = false,
                    Source = source
                };
            }
        }

        return new LyricsDocument { Source = source };
    }

    public static void EnsureWordTimings(LyricsDocument doc)
    {
        if (!doc.IsSynced || doc.Lines.Count == 0) return;
        if (doc.Lines.All(l => l.Words is { Count: > 0 })) return;
        PopulateEstimatedWordTimings(doc.Lines);
    }

    private static void PopulateEstimatedWordTimings(List<LyricLine> lines)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Words is { Count: > 0 }) continue;

            var tokens = TokenizeLine(line.Text);
            if (tokens.Count == 0) continue;

            double gapSec = i + 1 < lines.Count
                ? (lines[i + 1].Time - line.Time).TotalSeconds
                : Math.Max(3.0, tokens.Count * 0.35);

            // Cap duration so long instrumental gaps don't stretch a short line unrealistically
            double naturalMax = Math.Max(2.2, tokens.Count * 0.45);
            double lineDurSec = Math.Clamp(gapSec * 0.92, 0.8, Math.Min(Math.Max(gapSec, 0.8), naturalMax));

            line.EndTime = line.Time + TimeSpan.FromSeconds(lineDurSec);

            double totalWeight = 0;
            var weights = new double[tokens.Count];
            for (int t = 0; t < tokens.Count; t++)
            {
                var tok = tokens[t];
                weights[t] = string.IsNullOrWhiteSpace(tok) ? 0.25 : Math.Max(0.8, tok.Trim().Length * 0.5 + 0.5);
                totalWeight += weights[t];
            }

            var words = new List<LyricWord>(tokens.Count);
            double cursorSec = 0;
            for (int t = 0; t < tokens.Count; t++)
            {
                double wDur = lineDurSec * (weights[t] / totalWeight);
                words.Add(new LyricWord
                {
                    Start = line.Time + TimeSpan.FromSeconds(cursorSec),
                    Duration = TimeSpan.FromSeconds(Math.Max(wDur, 0.06)),
                    Text = tokens[t]
                });
                cursorSec += wDur;
            }
            line.Words = words;
        }
    }

    private static List<string> TokenizeLine(string text)
    {
        var tokens = new List<string>();
        var asciiBuf = new StringBuilder();

        foreach (char c in text)
        {
            if (c <= 0x007F && !char.IsWhiteSpace(c))
            {
                asciiBuf.Append(c);
            }
            else if (char.IsWhiteSpace(c))
            {
                if (asciiBuf.Length > 0)
                {
                    asciiBuf.Append(c);
                    tokens.Add(asciiBuf.ToString());
                    asciiBuf.Clear();
                }
                else if (tokens.Count > 0)
                {
                    tokens[^1] += c;
                }
            }
            else
            {
                if (asciiBuf.Length > 0)
                {
                    tokens.Add(asciiBuf.ToString());
                    asciiBuf.Clear();
                }
                tokens.Add(c.ToString());
            }
        }

        if (asciiBuf.Length > 0)
        {
            tokens.Add(asciiBuf.ToString());
        }

        return tokens;
    }

    private static List<LyricLine> ParseLrcLines(string lrc)
    {
        var raw = new List<(TimeSpan Time, string Text)>();
        var rawLines = lrc.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in rawLines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || MetadataTagRegex().IsMatch(trimmed))
                continue;

            var matches = TimestampRegex().Matches(trimmed);
            if (matches.Count == 0) continue;

            var text = TimestampRegex().Replace(trimmed, string.Empty).Trim();
            if (string.IsNullOrEmpty(text)) continue;

            foreach (Match m in matches)
            {
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int min))
                    continue;
                if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sec))
                    continue;

                int ms = 0;
                if (m.Groups[3].Success)
                {
                    var frac = m.Groups[3].Value;
                    if (frac.Length == 1) ms = int.Parse(frac, CultureInfo.InvariantCulture) * 100;
                    else if (frac.Length == 2) ms = int.Parse(frac, CultureInfo.InvariantCulture) * 10;
                    else ms = int.Parse(frac[..3], CultureInfo.InvariantCulture);
                }

                var ts = new TimeSpan(0, 0, min, sec, ms);
                raw.Add((ts, text));
            }
        }

        raw.Sort((a, b) => a.Time.CompareTo(b.Time));

        var merged = new List<LyricLine>(raw.Count);
        foreach (var item in raw)
        {
            if (merged.Count > 0 && Math.Abs((item.Time - merged[^1].Time).TotalMilliseconds) < 30)
            {
                if (string.IsNullOrEmpty(merged[^1].Translation) && !string.Equals(merged[^1].Text, item.Text, StringComparison.Ordinal))
                {
                    merged[^1].Translation = item.Text;
                }
            }
            else
            {
                merged.Add(new LyricLine { Time = item.Time, Text = item.Text });
            }
        }

        return merged;
    }

    private static void MergeTranslations(List<LyricLine> mainLines, List<LyricLine> transLines)
    {
        if (transLines.Count == 0) return;

        int j = 0;
        foreach (var main in mainLines)
        {
            if (!string.IsNullOrEmpty(main.Translation)) continue;

            while (j < transLines.Count && (transLines[j].Time - main.Time).TotalMilliseconds < -250)
            {
                j++;
            }

            if (j < transLines.Count && Math.Abs((transLines[j].Time - main.Time).TotalMilliseconds) <= 250)
            {
                if (!string.Equals(main.Text, transLines[j].Text, StringComparison.OrdinalIgnoreCase))
                {
                    main.Translation = transLines[j].Text;
                }
                j++;
            }
        }
    }
}
