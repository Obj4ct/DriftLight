using System.Net.Http;
using System.Text;
using System.Text.Json;
using DriftLight.Models;

namespace DriftLight.Services;

public sealed class LyricsTranslator : IDisposable
{
    private readonly HttpClient _http;
    private string? _msToken;
    private DateTimeOffset _msTokenExpiry = DateTimeOffset.MinValue;

    public LyricsTranslator()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
    }

    public async Task<bool> FillMissingTranslationsAsync(LyricsDocument doc, CancellationToken ct)
    {
        if (doc.Lines.Count == 0) return false;

        // Collect lines that need translation (non-Chinese lines without existing translation)
        var missingIndices = new List<int>();
        for (int i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (!string.IsNullOrWhiteSpace(line.Translation)) continue;
            if (NeedsTranslation(line.Text))
            {
                missingIndices.Add(i);
            }
        }

        if (missingIndices.Count == 0) return false;

        bool anyUpdated = false;
        const int batchSize = 25;

        for (int offset = 0; offset < missingIndices.Count; offset += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var batchIndices = missingIndices.Skip(offset).Take(batchSize).ToList();
            var texts = batchIndices.Select(idx => doc.Lines[idx].Text).ToList();

            var translated = await TranslateBatchAsync(texts, ct);
            if (translated is null || translated.Count != texts.Count) continue;

            for (int j = 0; j < batchIndices.Count; j++)
            {
                var tr = translated[j]?.Trim();
                if (string.IsNullOrEmpty(tr)) continue;
                tr = ChineseConverter.ToSimplified(tr);

                var original = doc.Lines[batchIndices[j]].Text.Trim();
                if (!string.Equals(tr, original, StringComparison.OrdinalIgnoreCase))
                {
                    doc.Lines[batchIndices[j]].Translation = tr;
                    anyUpdated = true;
                }
            }
        }

        return anyUpdated;
    }

    private static bool NeedsTranslation(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        // Skip metadata/credit lines like "作词 : ..."
        if (text.Contains("作词") || text.Contains("作曲") || text.Contains("编曲") || text.Contains("制作人"))
            return false;

        bool hasNonChineseScript = false;
        bool hasCjk = false;

        foreach (char c in text)
        {
            // Japanese Kana or Korean Hangul -> always needs translation
            if ((c >= '\u3040' && c <= '\u30FF') || (c >= '\uAC00' && c <= '\uD7AF'))
                return true;

            if (c >= '\u4E00' && c <= '\u9FFF')
                hasCjk = true;
            else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '\u0400' && c <= '\u04FF'))
                hasNonChineseScript = true;
        }

        // If line is mostly Chinese with a couple English words (e.g. "Baby 我爱你"), don't machine-translate
        if (hasCjk) return false;
        return hasNonChineseScript;
    }

    private async Task<List<string>?> TranslateBatchAsync(List<string> texts, CancellationToken ct)
    {
        // 1. Google clients5 batch POST (fast, exact 1:1 array mapping, rarely rate-limited)
        var res = await TryGoogleClients5Async(texts, ct);
        if (res is not null) return res;

        // 2. Microsoft Edge Translator fallback
        res = await TryMicrosoftEdgeAsync(texts, ct);
        if (res is not null) return res;

        // 3. Google gtx single fallback
        return await TryGoogleGtxAsync(texts, ct);
    }

    private async Task<List<string>?> TryGoogleClients5Async(List<string> texts, CancellationToken ct)
    {
        try
        {
            var sb = new StringBuilder();
            for (int i = 0; i < texts.Count; i++)
            {
                if (i > 0) sb.Append('&');
                sb.Append("q=").Append(Uri.EscapeDataString(texts[i]));
            }

            using var content = new StringContent(sb.ToString(), Encoding.UTF8, "application/x-www-form-urlencoded");
            using var resp = await _http.PostAsync(
                "https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl=zh-CN",
                content,
                ct);

            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = json.RootElement;

            if (root.ValueKind != JsonValueKind.Array) return null;

            var results = new List<string>(texts.Count);

            if (texts.Count == 1)
            {
                // Single item returns ["translated", "srcLang"] or [["translated", "srcLang"]]
                if (root.GetArrayLength() > 0)
                {
                    var first = root[0];
                    if (first.ValueKind == JsonValueKind.String)
                        results.Add(first.GetString() ?? string.Empty);
                    else if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0)
                        results.Add(first[0].GetString() ?? string.Empty);
                }
            }
            else
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0 && item[0].ValueKind == JsonValueKind.String)
                        results.Add(item[0].GetString() ?? string.Empty);
                    else if (item.ValueKind == JsonValueKind.String)
                        results.Add(item.GetString() ?? string.Empty);
                    else
                        results.Add(string.Empty);
                }
            }

            return results.Count == texts.Count ? results : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private async Task<List<string>?> TryMicrosoftEdgeAsync(List<string> texts, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrEmpty(_msToken) || DateTimeOffset.UtcNow >= _msTokenExpiry)
            {
                using var tokenResp = await _http.GetAsync("https://edge.microsoft.com/translate/auth", ct);
                if (!tokenResp.IsSuccessStatusCode) return null;
                _msToken = (await tokenResp.Content.ReadAsStringAsync(ct)).Trim();
                _msTokenExpiry = DateTimeOffset.UtcNow.AddMinutes(8);
            }

            var payload = texts.Select(t => new { Text = t }).ToArray();
            var body = JsonSerializer.Serialize(payload);

            using var req = new HttpRequestMessage(
                HttpMethod.Post,
                "https://api-edge.cognitive.microsofttranslator.com/translate?api-version=3.0&to=zh-Hans&includeSentenceLength=true");
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {_msToken}");
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return null;

            var results = new List<string>(texts.Count);
            foreach (var item in json.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("translations", out var trs) &&
                    trs.ValueKind == JsonValueKind.Array &&
                    trs.GetArrayLength() > 0 &&
                    trs[0].TryGetProperty("text", out var txt))
                {
                    results.Add(txt.GetString() ?? string.Empty);
                }
                else
                {
                    results.Add(string.Empty);
                }
            }

            return results.Count == texts.Count ? results : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private async Task<List<string>?> TryGoogleGtxAsync(List<string> texts, CancellationToken ct)
    {
        try
        {
            var joined = string.Join("\n", texts.Select(t => t.Replace('\n', ' ')));
            var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=zh-CN&dt=t&q={Uri.EscapeDataString(joined)}";

            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() == 0)
                return null;

            var sb = new StringBuilder();
            foreach (var seg in json.RootElement[0].EnumerateArray())
            {
                if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                    sb.Append(seg[0].GetString());
            }

            var split = sb.ToString().Split('\n');
            if (split.Length == texts.Count)
                return split.ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return null;
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
