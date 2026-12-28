namespace DriftLight.Models;

public sealed class TrackInfo
{
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string Album { get; init; } = string.Empty;
    public TimeSpan Duration { get; init; }
    public byte[]? ThumbnailBytes { get; init; }

    public string CacheKey => $"{Artist.Trim().ToLowerInvariant()}||{Title.Trim().ToLowerInvariant()}";

    public bool IsSameTrack(TrackInfo? other)
    {
        if (other is null) return false;
        return string.Equals(Title, other.Title, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Artist, other.Artist, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class LyricWord
{
    public TimeSpan Start { get; set; }
    public TimeSpan Duration { get; set; }
    public string Text { get; set; } = string.Empty;
}

public sealed class LyricLine
{
    public TimeSpan Time { get; set; }
    public TimeSpan EndTime { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? Translation { get; set; }
    public List<LyricWord>? Words { get; set; }
}

public sealed class LyricsDocument
{
    public List<LyricLine> Lines { get; set; } = [];
    public bool IsSynced { get; set; }
    public bool HasNativeWordTimings { get; set; }
    public string Source { get; set; } = string.Empty;

    public int FindActiveIndex(TimeSpan position)
    {
        if (Lines.Count == 0 || !IsSynced) return -1;

        int lo = 0, hi = Lines.Count - 1, ans = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (Lines[mid].Time <= position)
            {
                ans = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return ans;
    }
}
