using System.IO;
using System.Windows.Threading;
using DriftLight.Models;
using Windows.Media.Control;

namespace DriftLight.Services;

public sealed class SmtcService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private readonly DispatcherTimer _tickTimer;

    private TimeSpan _basePosition = TimeSpan.Zero;
    private DateTimeOffset _lastUpdatedUtc = DateTimeOffset.UtcNow;
    private TimeSpan _duration = TimeSpan.Zero;
    private bool _isPlaying;
    private TrackInfo? _currentTrack;
    private int _mediaReadVersion;

    public event Action<TrackInfo?>? TrackChanged;
    public event Action<bool>? PlaybackStateChanged;
    public event Action<TimeSpan, TimeSpan>? PositionChanged;
    public event Action<bool>? SessionAvailabilityChanged;

    public TrackInfo? CurrentTrack => _currentTrack;
    public bool IsPlaying => _isPlaying;
    public TimeSpan CurrentPosition => ComputeCurrentPosition();
    public TimeSpan Duration => _duration;

    public SmtcService()
    {
        _tickTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _tickTimer.Tick += OnTick;
    }

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.SessionsChanged += Manager_SessionsChanged;
            _manager.CurrentSessionChanged += Manager_SessionsChanged;
            AttachBestSession();
        }
        catch
        {
            SessionAvailabilityChanged?.Invoke(false);
        }
    }

    private void Manager_SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args)
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(AttachBestSession);
    }

    private static bool IsSupportedPlayerAumid(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return false;
        return aumid.Contains("spotify", StringComparison.OrdinalIgnoreCase) ||
               aumid.Contains("qqmusic", StringComparison.OrdinalIgnoreCase) ||
               aumid.Contains("cloudmusic", StringComparison.OrdinalIgnoreCase) ||
               aumid.Contains("netease", StringComparison.OrdinalIgnoreCase);
    }

    private void AttachBestSession()
    {
        if (_manager is null) return;

        var sessions = _manager.GetSessions();
        var supported = new List<GlobalSystemMediaTransportControlsSession>();

        foreach (var s in sessions)
        {
            if (IsSupportedPlayerAumid(s.SourceAppUserModelId))
            {
                supported.Add(s);
            }
        }

        GlobalSystemMediaTransportControlsSession? target = null;

        // 1. Prefer whichever supported player is actively playing
        foreach (var s in supported)
        {
            try
            {
                if (s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    target = s;
                    break;
                }
            }
            catch { }
        }

        // 2. Otherwise prefer Windows' current session if it is one of our supported players
        if (target is null)
        {
            var current = _manager.GetCurrentSession();
            if (current is not null && IsSupportedPlayerAumid(current.SourceAppUserModelId))
            {
                target = current;
            }
        }

        // 3. Fallback to first available supported player session
        target ??= supported.FirstOrDefault();

        if (ReferenceEquals(_session, target))
        {
            if (_session is not null)
                _ = RefreshAllAsync(_session);
            return;
        }

        DetachSession();
        _session = target;

        if (_session is null)
        {
            _isPlaying = false;
            _tickTimer.Stop();
            _currentTrack = null;
            SessionAvailabilityChanged?.Invoke(false);
            PlaybackStateChanged?.Invoke(false);
            TrackChanged?.Invoke(null);
            return;
        }

        _session.MediaPropertiesChanged += Session_MediaPropertiesChanged;
        _session.PlaybackInfoChanged += Session_PlaybackInfoChanged;
        _session.TimelinePropertiesChanged += Session_TimelinePropertiesChanged;

        SessionAvailabilityChanged?.Invoke(true);
        _ = RefreshAllAsync(_session);
    }

    private void DetachSession()
    {
        if (_session is null) return;
        try
        {
            _session.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
            _session.PlaybackInfoChanged -= Session_PlaybackInfoChanged;
            _session.TimelinePropertiesChanged -= Session_TimelinePropertiesChanged;
        }
        catch { }
        _session = null;
    }

    private void Session_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        _ = ReadMediaPropertiesAsync(sender);
    }

    private void Session_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        ReadPlaybackInfo(sender);
        ReadTimeline(sender);
    }

    private void Session_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        ReadTimeline(sender);
    }

    private async Task RefreshAllAsync(GlobalSystemMediaTransportControlsSession session)
    {
        ReadPlaybackInfo(session);
        ReadTimeline(session);
        await ReadMediaPropertiesAsync(session);
    }

    private async Task ReadMediaPropertiesAsync(GlobalSystemMediaTransportControlsSession session)
    {
        int version = Interlocked.Increment(ref _mediaReadVersion);
        try
        {
            var props = await session.TryGetMediaPropertiesAsync();
            if (version != _mediaReadVersion || props is null) return;

            byte[]? thumbBytes = null;
            if (props.Thumbnail is not null)
            {
                try
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    if (stream.Size > 0 && stream.Size < 10 * 1024 * 1024)
                    {
                        using var netStream = stream.AsStreamForRead();
                        using var ms = new MemoryStream((int)stream.Size);
                        await netStream.CopyToAsync(ms);
                        thumbBytes = ms.ToArray();
                    }
                }
                catch { }
            }

            if (version != _mediaReadVersion) return;

            ReadTimeline(session);

            var info = new TrackInfo
            {
                Title = props.Title?.Trim() ?? string.Empty,
                Artist = props.Artist?.Trim() ?? string.Empty,
                Album = props.AlbumTitle?.Trim() ?? string.Empty,
                Duration = _duration,
                ThumbnailBytes = thumbBytes
            };

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                bool same = info.IsSameTrack(_currentTrack);
                // Even if same track, update thumbnail if it arrived later
                if (!same || (_currentTrack?.ThumbnailBytes is null && info.ThumbnailBytes is not null))
                {
                    _currentTrack = info;
                    TrackChanged?.Invoke(info);
                }
            });
        }
        catch { }
    }

    private void ReadPlaybackInfo(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var info = session.GetPlaybackInfo();
            bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_isPlaying != playing)
                {
                    _isPlaying = playing;
                    if (_isPlaying) _tickTimer.Start();
                    else _tickTimer.Stop();
                    PlaybackStateChanged?.Invoke(_isPlaying);
                }
                else if (_isPlaying && !_tickTimer.IsEnabled)
                {
                    _tickTimer.Start();
                }
            });
        }
        catch { }
    }

    private void ReadTimeline(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var tl = session.GetTimelineProperties();
            if (tl is null) return;

            var pos = tl.Position;
            var end = tl.EndTime;
            var updated = tl.LastUpdatedTime;
            if (updated == DateTimeOffset.MinValue)
                updated = DateTimeOffset.UtcNow;

            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                _basePosition = pos;
                _duration = end > TimeSpan.Zero ? end : _duration;
                _lastUpdatedUtc = updated.ToUniversalTime();
                PositionChanged?.Invoke(ComputeCurrentPosition(), _duration);
            });
        }
        catch { }
    }

    private TimeSpan ComputeCurrentPosition()
    {
        if (!_isPlaying) return _basePosition;

        var elapsed = DateTimeOffset.UtcNow - _lastUpdatedUtc;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        // Clamp runaway drift if SMTC stops updating
        var pos = _basePosition + elapsed;
        if (_duration > TimeSpan.Zero && pos > _duration)
            pos = _duration;
        return pos;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        PositionChanged?.Invoke(ComputeCurrentPosition(), _duration);
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_session is null) return;
        try { await _session.TryTogglePlayPauseAsync(); } catch { }
    }

    public async Task NextAsync()
    {
        if (_session is null) return;
        try { await _session.TrySkipNextAsync(); } catch { }
    }

    public async Task PreviousAsync()
    {
        if (_session is null) return;
        try { await _session.TrySkipPreviousAsync(); } catch { }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        if (_session is null) return;
        try { await _session.TryChangePlaybackPositionAsync(position.Ticks); } catch { }
    }

    public void Dispose()
    {
        _tickTimer.Stop();
        DetachSession();
        if (_manager is not null)
        {
            try
            {
                _manager.SessionsChanged -= Manager_SessionsChanged;
                _manager.CurrentSessionChanged -= Manager_SessionsChanged;
            }
            catch { }
            _manager = null;
        }
    }
}
