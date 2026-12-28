using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DriftLight.Models;

namespace DriftLight.Services;

public sealed class LyricsProvider : IDisposable
{
    private readonly HttpClient _http;
    private readonly LyricsTranslator _translator = new();

    public LyricsProvider()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
    }

    public async Task<LyricsDocument?> GetLyricsAsync(TrackInfo track, string sourcePreference, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(track.Title))
            return null;

        string pref = string.IsNullOrWhiteSpace(sourcePreference) ? "Auto" : sourcePreference;

        // 1. Local disk cache (keyed per source preference so switching sources takes effect immediately)
        var cacheFile = GetCacheFilePath($"{pref}||{track.CacheKey}");
        var cached = await TryLoadCacheAsync(cacheFile, ct);
        if (cached is not null && cached.Lines.Count > 0)
        {
            LrcParser.EnsureWordTimings(cached);
            ChineseConverter.NormalizeToSimplified(cached);
            return cached;
        }

        LyricsDocument? doc = null;

        if (pref.Equals("QQMusic", StringComparison.OrdinalIgnoreCase))
        {
            doc = await TryFetchFromQQMusicAsync(track, ct);
        }
        else if (pref.Equals("NetEase", StringComparison.OrdinalIgnoreCase))
        {
            doc = await TryFetchFromNetEaseAsync(track, ct);
        }
        else if (pref.Equals("LRCLIB", StringComparison.OrdinalIgnoreCase))
        {
            doc = await TryFetchFromLrcLibAsync(track, ct);
        }
        else
        {
            bool looksChinese = (ChineseConverter.ContainsCjk(track.Title) || ChineseConverter.ContainsCjk(track.Artist)) &&
                                !ChineseConverter.ContainsJapaneseKana(track.Title) &&
                                !ChineseConverter.ContainsJapaneseKana(track.Artist);

            if (looksChinese)
            {
                // Chinese tracks: QQ Music + NetEase (prefer native YRC word-by-word when available), fallback LRCLIB
                doc = await TryFetchFromQQMusicAsync(track, ct);
                var netease = await TryFetchFromNetEaseAsync(track, ct);
                doc = PickBetter(doc, netease);
                if (!IsGoodSynced(doc))
                {
                    var lrclib = await TryFetchFromLrcLibAsync(track, ct);
                    doc = PickBetter(doc, lrclib);
                }
            }
            else
            {
                // International tracks: QQ Music -> NetEase (YRC/translation) -> LRCLIB
                doc = await TryFetchFromQQMusicAsync(track, ct);
                if (!HasSyncedWithTranslation(doc) || !(doc?.HasNativeWordTimings ?? false))
                {
                    var netease = await TryFetchFromNetEaseAsync(track, ct);
                    doc = PickBetter(doc, netease);
                }
                if (!IsGoodSynced(doc))
                {
                    var lrclib = await TryFetchFromLrcLibAsync(track, ct);
                    doc = PickBetter(doc, lrclib);
                }
            }
        }

        if (doc is not null && doc.Lines.Count > 0)
        {
            ChineseConverter.NormalizeToSimplified(doc);
            await SaveCacheAsync(cacheFile, doc, ct);
        }

        return doc;
    }

    public async Task<bool> FillMissingTranslationsAsync(TrackInfo track, string sourcePreference, LyricsDocument doc, CancellationToken ct)
    {
        bool updated = await _translator.FillMissingTranslationsAsync(doc, ct);
        if (updated)
        {
            string pref = string.IsNullOrWhiteSpace(sourcePreference) ? "Auto" : sourcePreference;
            var cacheFile = GetCacheFilePath($"{pref}||{track.CacheKey}");
            await SaveCacheAsync(cacheFile, doc, ct);
        }
        return updated;
    }

    private static bool IsGoodSynced(LyricsDocument? doc) =>
        doc is not null && doc.IsSynced && doc.Lines.Count >= 3;

    private static bool HasSyncedWithTranslation(LyricsDocument? doc) =>
        IsGoodSynced(doc) && doc!.Lines.Any(l => !string.IsNullOrEmpty(l.Translation));

    private static LyricsDocument? PickBetter(LyricsDocument? current, LyricsDocument? candidate)
    {
        if (candidate is null || candidate.Lines.Count == 0) return current;
        if (current is null || current.Lines.Count == 0) return candidate;

        if (!current.IsSynced && candidate.IsSynced) return candidate;
        if (current.IsSynced && !candidate.IsSynced) return current;

        // Prefer native word-by-word timing (e.g. NetEase YRC)
        if (!current.HasNativeWordTimings && candidate.HasNativeWordTimings) return candidate;
        if (current.HasNativeWordTimings && !candidate.HasNativeWordTimings) return current;

        bool curHasTrans = current.Lines.Any(l => !string.IsNullOrEmpty(l.Translation));
        bool candHasTrans = candidate.Lines.Any(l => !string.IsNullOrEmpty(l.Translation));
        if (!curHasTrans && candHasTrans) return candidate;

        return current;
    }

    private async Task<LyricsDocument?> TryFetchFromQQMusicAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            string cleanTitle = CleanTitle(track.Title);
            string primaryArtist = PrimaryArtist(track.Artist);
            string query = Uri.EscapeDataString($"{cleanTitle} {primaryArtist}".Trim());

            using var searchReq = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?key={query}");
            searchReq.Headers.Referrer = new Uri("https://y.qq.com/");

            using var searchResp = await _http.SendAsync(searchReq, ct);
            if (!searchResp.IsSuccessStatusCode) return null;

            await using var searchStream = await searchResp.Content.ReadAsStreamAsync(ct);
            using var searchJson = await JsonDocument.ParseAsync(searchStream, cancellationToken: ct);

            if (!searchJson.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("song", out var songObj) ||
                !songObj.TryGetProperty("itemlist", out var items) ||
                items.ValueKind != JsonValueKind.Array)
                return null;

            string? bestMid = null;
            int bestScore = int.MinValue;

            foreach (var item in items.EnumerateArray())
            {
                var mid = item.TryGetProperty("mid", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                if (string.IsNullOrWhiteSpace(mid)) continue;

                var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                var singer = item.TryGetProperty("singer", out var sg) && sg.ValueKind == JsonValueKind.String ? sg.GetString() ?? "" : "";

                int score = 0;
                if (string.Equals(name, cleanTitle, StringComparison.OrdinalIgnoreCase)) score += 100;
                else if (name.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase) || cleanTitle.Contains(name, StringComparison.OrdinalIgnoreCase)) score += 50;

                if (!string.IsNullOrEmpty(primaryArtist) &&
                    (singer.Contains(primaryArtist, StringComparison.OrdinalIgnoreCase) || primaryArtist.Contains(singer, StringComparison.OrdinalIgnoreCase)))
                {
                    score += 60;
                }

                if (bestMid is null || score > bestScore)
                {
                    bestMid = mid;
                    bestScore = score;
                }
            }

            if (string.IsNullOrWhiteSpace(bestMid)) return null;

            using var lyricReq = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid={Uri.EscapeDataString(bestMid)}&format=json&nobase64=1");
            lyricReq.Headers.Referrer = new Uri("https://y.qq.com/");

            using var lyricResp = await _http.SendAsync(lyricReq, ct);
            if (!lyricResp.IsSuccessStatusCode) return null;

            await using var lyricStream = await lyricResp.Content.ReadAsStreamAsync(ct);
            using var lyricJson = await JsonDocument.ParseAsync(lyricStream, cancellationToken: ct);

            string? lrc = lyricJson.RootElement.TryGetProperty("lyric", out var lrcEl) && lrcEl.ValueKind == JsonValueKind.String
                ? WebUtility.HtmlDecode(lrcEl.GetString())
                : null;
            string? trans = lyricJson.RootElement.TryGetProperty("trans", out var trEl) && trEl.ValueKind == JsonValueKind.String
                ? WebUtility.HtmlDecode(trEl.GetString())
                : null;

            var doc = LrcParser.Parse(lrc, trans, null, "QQMusic");
            return doc.Lines.Count > 0 ? doc : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* ignore network errors */ }

        return null;
    }

    private async Task<LyricsDocument?> TryFetchFromLrcLibAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            var title = Uri.EscapeDataString(CleanTitle(track.Title));
            var artist = Uri.EscapeDataString(PrimaryArtist(track.Artist));
            var album = Uri.EscapeDataString(track.Album ?? string.Empty);
            var durationSec = (int)Math.Round(track.Duration.TotalSeconds);

            var url = $"https://lrclib.net/api/get?track_name={title}&artist_name={artist}";
            if (!string.IsNullOrWhiteSpace(track.Album)) url += $"&album_name={album}";
            if (durationSec > 0) url += $"&duration={durationSec}";

            using var resp = await _http.GetAsync(url, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var doc = ParseLrcLibElement(json.RootElement);
                if (doc is not null && doc.Lines.Count > 0)
                    return doc;
            }

            var q = Uri.EscapeDataString($"{CleanTitle(track.Title)} {PrimaryArtist(track.Artist)}".Trim());
            using var searchResp = await _http.GetAsync($"https://lrclib.net/api/search?q={q}", ct);
            if (!searchResp.IsSuccessStatusCode) return null;

            await using var searchStream = await searchResp.Content.ReadAsStreamAsync(ct);
            using var searchJson = await JsonDocument.ParseAsync(searchStream, cancellationToken: ct);
            if (searchJson.RootElement.ValueKind != JsonValueKind.Array) return null;

            JsonElement? best = null;
            double bestDiff = double.MaxValue;
            foreach (var item in searchJson.RootElement.EnumerateArray())
            {
                var hasSynced = item.TryGetProperty("syncedLyrics", out var sl) &&
                                sl.ValueKind == JsonValueKind.String &&
                                !string.IsNullOrWhiteSpace(sl.GetString());
                if (!hasSynced && best is not null) continue;

                double diff = 0;
                if (durationSec > 0 && item.TryGetProperty("duration", out var d) && d.TryGetDouble(out var itemDur))
                {
                    diff = Math.Abs(itemDur - durationSec);
                }

                if (best is null || (hasSynced && diff < bestDiff))
                {
                    best = item;
                    bestDiff = diff;
                }
            }

            if (best.HasValue)
                return ParseLrcLibElement(best.Value);
        }
        catch (OperationCanceledException) { throw; }
        catch { /* ignore network errors */ }

        return null;
    }

    private static LyricsDocument? ParseLrcLibElement(JsonElement el)
    {
        var synced = el.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        var plain = el.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        var doc = LrcParser.Parse(synced, null, plain, "LRCLIB");
        return doc.Lines.Count > 0 ? doc : null;
    }

    private async Task<LyricsDocument?> TryFetchFromNetEaseAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            var query = Uri.EscapeDataString($"{CleanTitle(track.Title)} {PrimaryArtist(track.Artist)}".Trim());
            using var searchReq = new HttpRequestMessage(HttpMethod.Get, $"https://music.163.com/api/search/get?s={query}&type=1&limit=5");
            searchReq.Headers.Referrer = new Uri("https://music.163.com/");

            using var searchResp = await _http.SendAsync(searchReq, ct);
            if (!searchResp.IsSuccessStatusCode) return null;

            await using var searchStream = await searchResp.Content.ReadAsStreamAsync(ct);
            using var searchJson = await JsonDocument.ParseAsync(searchStream, cancellationToken: ct);

            if (!searchJson.RootElement.TryGetProperty("result", out var result) ||
                !result.TryGetProperty("songs", out var songs) ||
                songs.ValueKind != JsonValueKind.Array)
                return null;

            long bestId = 0;
            double bestScore = double.MaxValue;
            double targetMs = track.Duration.TotalMilliseconds;

            foreach (var song in songs.EnumerateArray())
            {
                if (!song.TryGetProperty("id", out var idProp) || !idProp.TryGetInt64(out var id))
                    continue;

                var name = song.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                double diff = 0;
                if (targetMs > 0 && song.TryGetProperty("duration", out var dur) && dur.TryGetDouble(out var songDur))
                {
                    diff = Math.Abs(songDur - targetMs);
                }

                if (!name.Contains(CleanTitle(track.Title), StringComparison.OrdinalIgnoreCase))
                {
                    diff += 15000;
                }

                if (bestId == 0 || diff < bestScore)
                {
                    bestId = id;
                    bestScore = diff;
                }
            }

            if (bestId == 0) return null;

            using var lyricReq = new HttpRequestMessage(HttpMethod.Get, $"https://music.163.com/api/song/lyric?os=pc&id={bestId}&lv=-1&tv=-1&yv=-1");
            lyricReq.Headers.Referrer = new Uri("https://music.163.com/");

            using var lyricResp = await _http.SendAsync(lyricReq, ct);
            if (!lyricResp.IsSuccessStatusCode) return null;

            await using var lyricStream = await lyricResp.Content.ReadAsStreamAsync(ct);
            using var lyricJson = await JsonDocument.ParseAsync(lyricStream, cancellationToken: ct);

            string? yrc = null;
            string? lrc = null;
            string? tlyric = null;
            if (lyricJson.RootElement.TryGetProperty("yrc", out var yrcObj) &&
                yrcObj.TryGetProperty("lyric", out var yrcText) &&
                yrcText.ValueKind == JsonValueKind.String)
            {
                yrc = yrcText.GetString();
            }

            if (lyricJson.RootElement.TryGetProperty("lrc", out var lrcObj) &&
                lrcObj.TryGetProperty("lyric", out var lrcText) &&
                lrcText.ValueKind == JsonValueKind.String)
            {
                lrc = lrcText.GetString();
            }

            if (lyricJson.RootElement.TryGetProperty("tlyric", out var tlObj) &&
                tlObj.TryGetProperty("lyric", out var tlText) &&
                tlText.ValueKind == JsonValueKind.String)
            {
                tlyric = tlText.GetString();
            }

            if (!string.IsNullOrWhiteSpace(yrc))
            {
                var yrcDoc = LrcParser.ParseYrc(yrc, tlyric, "NetEase-YRC");
                if (yrcDoc.Lines.Count > 0) return yrcDoc;
            }

            var doc = LrcParser.Parse(lrc, tlyric, null, "NetEase");
            return doc.Lines.Count > 0 ? doc : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* ignore network errors */ }

        return null;
    }

    public static void ClearCache()
    {
        try
        {
            var dir = SettingsStore.CacheDir;
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    private static string CleanTitle(string title)
    {
        int idx = title.IndexOf(" - ", StringComparison.Ordinal);
        if (idx > 2)
        {
            var suffix = title[(idx + 3)..];
            if (suffix.Contains("Remaster", StringComparison.OrdinalIgnoreCase) ||
                suffix.Contains("Live", StringComparison.OrdinalIgnoreCase) ||
                suffix.Contains("Version", StringComparison.OrdinalIgnoreCase))
            {
                return title[..idx].Trim();
            }
        }
        return title.Trim();
    }

    private static string PrimaryArtist(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
        var sep = artist.IndexOfAny([',', ';', '/', '&']);
        return sep > 0 ? artist[..sep].Trim() : artist.Trim();
    }

    private static string GetCacheFilePath(string cacheKey)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey)))[..24];
        return Path.Combine(SettingsStore.CacheDir, $"{hash}.json");
    }

    private static async Task<LyricsDocument?> TryLoadCacheAsync(string path, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path)) return null;
            await using var fs = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<LyricsDocument>(fs, cancellationToken: ct);
        }
        catch
        {
            return null;
        }
    }

    private static async Task SaveCacheAsync(string path, LyricsDocument doc, CancellationToken ct)
    {
        try
        {
            await using var fs = File.Create(path);
            await JsonSerializer.SerializeAsync(fs, doc, cancellationToken: ct);
        }
        catch
        {
            // Ignore cache write errors
        }
    }

    public void Dispose()
    {
        _translator.Dispose();
        _http.Dispose();
    }
}
