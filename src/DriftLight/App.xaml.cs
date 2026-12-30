using System.Diagnostics;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using DriftLight.Models;
using DriftLight.Services;
using DriftLight.Views;

namespace DriftLight;

public partial class App : System.Windows.Application
{
    private const string MainMutexName = "Local\\DriftLight_MainApp_Mutex";
    private const string ShutdownEventName = "Local\\DriftLight_Shutdown_Event";
    private const string DaemonExitEventName = "Local\\DriftLight_DaemonExit_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _shutdownEvent;
    private CancellationTokenSource? _shutdownListenCts;

    private AppSettings _settings = new();
    private SmtcService? _smtc;
    private NotificationService? _notificationService;
    private WeChatNotificationWatcher? _weChatWatcher;
    private bool _notifEnabledSnapshot;
    private LyricsProvider? _lyricsProvider;
    private CancellationTokenSource? _lyricsFetchCts;

    private DynamicIslandWindow? _islandWindow;
    private FullscreenLyricsWindow? _fullscreenWindow;
    private SettingsWindow? _settingsWindow;

    private NotifyIcon? _trayIcon;
    private ModernTrayMenuRenderer? _trayMenuRenderer;
    private ToolStripMenuItem? _menuIsland;
    private ToolStripMenuItem? _menuNotifications;
    private ToolStripMenuItem? _menuLyrics;
    private ToolStripMenuItem? _menuFullscreen;

    private TrackInfo? _currentTrack;
    private LyricsDocument? _currentLyrics;
    private int _currentLineIndex = -1;
    private string _currentStatusText = "等待 Spotify 播放...";
    private string _activeLyricsSource = "Auto";

    private DispatcherTimer? _spotifyWatchTimer;
    private int _spotifyMissingTicks;
    private bool _launchedFromDaemon;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogAppCrash("DispatcherUnhandledException", exArgs.Exception);
            exArgs.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            LogAppCrash("AppDomain.UnhandledException", exArgs.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, exArgs) =>
        {
            LogAppCrash("TaskScheduler.UnobservedTaskException", exArgs.Exception);
            exArgs.SetObserved();
        };

        _singleInstanceMutex = new Mutex(true, MainMutexName, out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _launchedFromDaemon = e.Args.Any(a => a.Equals("--from-daemon", StringComparison.OrdinalIgnoreCase));
        _settings = SettingsStore.Load();
        _activeLyricsSource = _settings.LyricsSource;
        _notifEnabledSnapshot = _settings.EnableNotifications;

        StartShutdownSignalListener();
        InitTrayIcon();

        _lyricsProvider = new LyricsProvider();
        _smtc = new SmtcService();
        _smtc.TrackChanged += OnTrackChanged;
        _smtc.PlaybackStateChanged += OnPlaybackStateChanged;
        _smtc.PositionChanged += OnPositionChanged;

        _notificationService = new NotificationService();
        _notificationService.NotificationReceived += OnNotificationReceived;
        _notificationService.StatusChanged += OnNotificationStatusChanged;

        _weChatWatcher = new WeChatNotificationWatcher();
        _weChatWatcher.NotificationReceived += OnNotificationReceived;

        ApplyWindowStates();
        await _smtc.InitializeAsync();
        if (_settings.EnableNotifications)
        {
            await _notificationService.InitializeAsync(_settings.SuppressSystemNotifBanners);
            if (_settings.EnableWeChatNotificationAdapter)
                _weChatWatcher.Start();
        }

        if (!_settings.HasShownCtrlDragTip && _settings.ShowDynamicIsland)
        {
            _settings.HasShownCtrlDragTip = true;
            SaveSettings();
            _ = Task.Delay(2200).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
            {
                if (!_settings.ShowFullscreenLyrics && _settings.ShowDynamicIsland)
                {
                    EnsureIslandWindow();
                    _islandWindow?.EnqueueNotification(NotificationService.CreateCtrlDragTipNotification());
                }
            }));
        }

        _spotifyWatchTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _spotifyWatchTimer.Tick += SpotifyWatchTimer_Tick;
        _spotifyWatchTimer.Start();

        Win32Helper.TrimMemory();
    }

    private void StartShutdownSignalListener()
    {
        _shutdownEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShutdownEventName);
        _shutdownListenCts = new CancellationTokenSource();
        var ct = _shutdownListenCts.Token;

        Task.Run(() =>
        {
            var handles = new WaitHandle[] { _shutdownEvent, ct.WaitHandle };
            int signaled = WaitHandle.WaitAny(handles);
            if (signaled == 0 && !ct.IsCancellationRequested)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!_settings.EnableNotifications)
                        Shutdown();
                });
            }
        }, ct);
    }

    private void ExitAppAndDaemon()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(DaemonExitEventName, out var evt))
            {
                using (evt)
                {
                    evt.Set();
                }
            }
        }
        catch { }

        Shutdown();
    }

    private static void LogAppCrash(string source, Exception? ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DriftLight");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\r\n");
        }
        catch { }
    }

    private void SpotifyWatchTimer_Tick(object? sender, EventArgs e)
    {
        if (_settings.EnableNotifications) return;
        if (!_settings.AutoExitWhenSpotifyCloses && !_launchedFromDaemon) return;

        bool spotifyRunning = IsSpotifyRunning();
        if (!spotifyRunning)
        {
            _spotifyMissingTicks++;
            if (_spotifyMissingTicks >= 2)
            {
                Shutdown();
            }
        }
        else
        {
            _spotifyMissingTicks = 0;
        }
    }

    private static bool IsSpotifyRunning()
    {
        string[] names = ["Spotify", "QQMusic", "cloudmusic"];
        foreach (var name in names)
        {
            var procs = Process.GetProcessesByName(name);
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (any) return true;
        }
        return false;
    }

    private void InitTrayIcon()
    {
        _trayMenuRenderer = new ModernTrayMenuRenderer();
        var menu = new ContextMenuStrip
        {
            Renderer = _trayMenuRenderer
        };

        _menuIsland = new ToolStripMenuItem("显示灵动岛", null, (_, _) => ToggleIsland()) { Checked = _settings.ShowDynamicIsland };
        _menuFullscreen = new ToolStripMenuItem("打开歌词", null, (_, _) => ToggleFullscreen()) { Checked = _settings.ShowFullscreenLyrics };

        _menuNotifications = new ToolStripMenuItem("全局通知", null, (_, _) => ToggleNotifications()) { Checked = _settings.EnableNotifications };
        _menuLyrics = new ToolStripMenuItem("音乐歌词", null, (_, _) => ToggleLyrics()) { Checked = _settings.EnableLyrics };

        menu.Items.Add(_menuIsland);
        menu.Items.Add(_menuFullscreen);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_menuNotifications);
        menu.Items.Add(_menuLyrics);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置", null, (_, _) => Dispatcher.BeginInvoke(OpenSettingsWindow));
        menu.Items.Add("退出", null, (_, _) => ExitAppAndDaemon());

        _trayMenuRenderer.ApplyToMenu(menu, ThemeHelper.ResolveIslandTheme(_settings.IslandTheme));
        menu.Opening += (_, _) =>
        {
            _trayMenuRenderer.ApplyToMenu(menu, ThemeHelper.ResolveIslandTheme(_settings.IslandTheme));
            ThemeHelper.ApplyWin11RoundedCorners(menu.Handle);
        };

        _trayIcon = new NotifyIcon
        {
            Icon = TrayIconFactory.CreateAppIcon(),
            Text = "浮光 (DriftLight) — 灵动岛通知 & 歌词",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ToggleFullscreen);
    }

    private void ApplyWindowStates()
    {
        if (_settings.ShowFullscreenLyrics)
        {
            CloseIslandWindow();
            EnsureFullscreenWindow();
        }
        else
        {
            CloseFullscreenWindow();
            if (_settings.ShowDynamicIsland && (_settings.EnableLyrics || _settings.EnableNotifications))
                EnsureIslandWindow();
            else
                CloseIslandWindow();
        }

        SyncMenuChecks();
        RefreshAllViews();
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.LoadValues();
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings);
        _settingsWindow.SettingsUpdated += OnSettingsUpdatedFromDialog;
        _settingsWindow.FullscreenRequested += ToggleFullscreen;
        _settingsWindow.PreviewNotificationRequested += TriggerPreviewNotification;
        _settingsWindow.NotificationPermissionRequested += HandleNotificationPermissionRequest;
        _settingsWindow.OffsetDeltaRequested += AdjustOffset;
        _settingsWindow.OffsetResetRequested += ResetOffset;
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            Win32Helper.TrimMemory();
        };
        SyncNotificationStatusToSettings();
        _settingsWindow.UpdateOffsetLabel(FormatOffsetLabel());
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OnNotificationReceived(IslandNotificationItem item)
    {
        if (!_settings.EnableNotifications || !_settings.ShowDynamicIsland || _settings.ShowFullscreenLyrics)
            return;

        // 若原生 Windows Toast 已捕获微信通知，通知 WeChatWatcher 抑制 2.5s 内的重复兜底提醒
        if (item.Id < 0x7000_0000 &&
            (item.AppName.Contains("微信", StringComparison.OrdinalIgnoreCase) ||
             item.AppName.Contains("WeChat", StringComparison.OrdinalIgnoreCase) ||
             item.AppName.Contains("Weixin", StringComparison.OrdinalIgnoreCase) ||
             item.AppUserModelId.Contains("WeChat", StringComparison.OrdinalIgnoreCase) ||
             item.AppUserModelId.Contains("Weixin", StringComparison.OrdinalIgnoreCase)))
        {
            _weChatWatcher?.NotifyNativeWeChatToastSeen();
        }

        Dispatcher.BeginInvoke(() =>
        {
            EnsureIslandWindow();
            _islandWindow?.EnqueueNotification(item);
        });
    }

    private void OnNotificationStatusChanged()
    {
        Dispatcher.BeginInvoke(SyncNotificationStatusToSettings);
    }

    private void SyncNotificationStatusToSettings()
    {
        if (_settingsWindow is null) return;
        if (!_settings.EnableNotifications)
        {
            _settingsWindow.UpdateNotificationStatus("已关闭通知监听", isListening: false, guidanceText: "当前已关闭全局系统通知，勾选上方「启用全局系统通知灵动岛」后即可接收通知。");
            return;
        }
        if (!_settings.ShowDynamicIsland)
        {
            _settingsWindow.UpdateNotificationStatus("灵动岛窗口已关闭", isListening: false, guidanceText: "当前在「外观与主题」中关闭了「启用灵动岛窗口」，请重新勾选后再试。");
            return;
        }
        bool listening = _notificationService?.IsListening ?? false;
        string text = _notificationService?.StatusText ?? "未初始化";
        string guidance = _notificationService?.GuidanceText ?? string.Empty;
        _settingsWindow.UpdateNotificationStatus(text, listening, guidance);
    }

    private void TriggerPreviewNotification()
    {
        if (_settings.ShowFullscreenLyrics)
        {
            _settings.ShowFullscreenLyrics = false;
            SaveSettings();
            ApplyWindowStates();
        }

        if (!_settings.ShowDynamicIsland)
        {
            _settings.ShowDynamicIsland = true;
            SaveSettings();
            ApplyWindowStates();
        }

        EnsureIslandWindow();
        _islandWindow?.EnqueueNotification(NotificationService.CreatePreviewNotification(_settings.NotificationStyle));
    }

    private async void HandleNotificationPermissionRequest()
    {
        if (_notificationService is not null)
        {
            await _notificationService.InitializeAsync(_settings.SuppressSystemNotifBanners);
            SyncNotificationStatusToSettings();
            if (_notificationService.IsListening) return;
        }

        NotificationService.OpenSystemNotificationSettings();
    }

    private async void OnSettingsUpdatedFromDialog()
    {
        bool sourceChanged = !string.Equals(_activeLyricsSource, _settings.LyricsSource, StringComparison.OrdinalIgnoreCase);
        _activeLyricsSource = _settings.LyricsSource;

        SaveSettings();
        ApplyWindowStates();
        _islandWindow?.ApplySettings();
        _fullscreenWindow?.ApplySettings();

        bool notifJustEnabled = !_notifEnabledSnapshot && _settings.EnableNotifications;
        _notifEnabledSnapshot = _settings.EnableNotifications;

        if (_notificationService is not null)
        {
            if (_settings.EnableNotifications)
            {
                if (notifJustEnabled && !_notificationService.IsListening)
                    await _notificationService.InitializeAsync(_settings.SuppressSystemNotifBanners);
                else
                    _notificationService.ApplyBannerSuppression(_settings.SuppressSystemNotifBanners);
            }
            else
            {
                _notificationService.ApplyBannerSuppression(false);
            }
        }

        if (_weChatWatcher is not null)
        {
            if (_settings.EnableNotifications && _settings.EnableWeChatNotificationAdapter)
                _weChatWatcher.Start();
            else
                _weChatWatcher.Stop();
        }
        SyncNotificationStatusToSettings();

        _settingsWindow?.UpdateOffsetLabel(FormatOffsetLabel());
        if (sourceChanged)
        {
            _ = ReloadCurrentTrackLyricsAsync();
        }
        else if (_smtc is not null)
        {
            OnPositionChanged(_smtc.CurrentPosition, _smtc.Duration);
        }
    }

    private void SetLyricsSource(string source)
    {
        if (string.Equals(_settings.LyricsSource, source, StringComparison.OrdinalIgnoreCase)) return;
        _settings.LyricsSource = source;
        _activeLyricsSource = source;
        SaveSettings();
        SyncMenuChecks();
        _settingsWindow?.LoadValues();
        _ = ReloadCurrentTrackLyricsAsync();
    }

    private void EnsureIslandWindow()
    {
        if (_islandWindow is not null) return;
        _islandWindow = new DynamicIslandWindow(_settings);
        _islandWindow.PlayPauseRequested += () => _ = _smtc?.TogglePlayPauseAsync();
        _islandWindow.NextRequested += () => _ = _smtc?.NextAsync();
        _islandWindow.PreviousRequested += () => _ = _smtc?.PreviousAsync();
        _islandWindow.FullscreenRequested += ToggleFullscreen;
        _islandWindow.SettingsChanged += () =>
        {
            SaveSettings();
        };
        _islandWindow.Show();
    }

    private void CloseIslandWindow()
    {
        if (_islandWindow is null) return;
        _islandWindow.Close();
        _islandWindow = null;
        Win32Helper.TrimMemory();
    }

    private void EnsureFullscreenWindow()
    {
        if (_fullscreenWindow is not null)
        {
            _fullscreenWindow.Activate();
            return;
        }

        _fullscreenWindow = new FullscreenLyricsWindow(_settings);
        _fullscreenWindow.PlayPauseRequested += () => _ = _smtc?.TogglePlayPauseAsync();
        _fullscreenWindow.NextRequested += () => _ = _smtc?.NextAsync();
        _fullscreenWindow.PreviousRequested += () => _ = _smtc?.PreviousAsync();
        _fullscreenWindow.SeekRequested += pos => _ = _smtc?.SeekAsync(pos);
        _fullscreenWindow.OffsetDeltaRequested += AdjustOffset;
        _fullscreenWindow.OffsetResetRequested += ResetOffset;
        _fullscreenWindow.UpdateOffsetDisplay(_settings.GetTrackOffsetMs(_currentTrack?.CacheKey));
        _fullscreenWindow.Closed += (_, _) =>
        {
            _fullscreenWindow = null;
            _settings.ShowFullscreenLyrics = false;
            SaveSettings();
            ApplyWindowStates();
            Win32Helper.TrimMemory();
        };
        _fullscreenWindow.Show();
        _fullscreenWindow.Activate();
    }

    private void CloseFullscreenWindow()
    {
        if (_fullscreenWindow is null) return;
        var win = _fullscreenWindow;
        _fullscreenWindow = null;
        win.Close();
        Win32Helper.TrimMemory();
    }

    private void ToggleIsland()
    {
        _settings.ShowDynamicIsland = !_settings.ShowDynamicIsland;
        SaveSettings();
        ApplyWindowStates();
        _settingsWindow?.LoadValues();
    }

    private async void ToggleNotifications()
    {
        _settings.EnableNotifications = !_settings.EnableNotifications;
        SaveSettings();
        ApplyWindowStates();
        _islandWindow?.ApplySettings();
        if (_notificationService is not null)
        {
            if (_settings.EnableNotifications && !_notificationService.IsListening)
                await _notificationService.InitializeAsync(_settings.SuppressSystemNotifBanners);
            else if (!_settings.EnableNotifications)
                _notificationService.ApplyBannerSuppression(false);
        }
        _settingsWindow?.LoadValues();
        SyncNotificationStatusToSettings();
    }

    private void ToggleLyrics()
    {
        _settings.EnableLyrics = !_settings.EnableLyrics;
        SaveSettings();
        ApplyWindowStates();
        _islandWindow?.ApplySettings();
        _settingsWindow?.LoadValues();
    }

    private void ToggleFullscreen()
    {
        _settings.ShowFullscreenLyrics = !_settings.ShowFullscreenLyrics;
        SaveSettings();
        ApplyWindowStates();
    }

    private void ToggleTranslation()
    {
        _settings.ShowTranslation = !_settings.ShowTranslation;
        SaveSettings();
        SyncMenuChecks();
        if (_fullscreenWindow is not null)
        {
            _fullscreenWindow.SetLyrics(_currentLyrics, _currentStatusText);
            _fullscreenWindow.SetActiveLine(_currentLineIndex);
        }
        PushCurrentLineToIsland();
    }

    private void ToggleIslandLock()
    {
        _settings.IslandLocked = !_settings.IslandLocked;
        SaveSettings();
        SyncMenuChecks();
        _islandWindow?.ApplySettings();
    }

    private void AdjustOffset(int deltaMs)
    {
        if (_currentTrack is null || string.IsNullOrWhiteSpace(_currentTrack.Title)) return;
        int current = _settings.GetTrackOffsetMs(_currentTrack.CacheKey);
        _settings.SetTrackOffsetMs(_currentTrack.CacheKey, current + deltaMs);
        SaveSettings();
        int updated = _settings.GetTrackOffsetMs(_currentTrack.CacheKey);
        _settingsWindow?.UpdateOffsetLabel(FormatOffsetLabel());
        _fullscreenWindow?.UpdateOffsetDisplay(updated);
        if (_smtc is not null) OnPositionChanged(_smtc.CurrentPosition, _smtc.Duration);
    }

    private void ResetOffset()
    {
        if (_currentTrack is null || string.IsNullOrWhiteSpace(_currentTrack.Title)) return;
        _settings.SetTrackOffsetMs(_currentTrack.CacheKey, 0);
        SaveSettings();
        _settingsWindow?.UpdateOffsetLabel(FormatOffsetLabel());
        _fullscreenWindow?.UpdateOffsetDisplay(0);
        if (_smtc is not null) OnPositionChanged(_smtc.CurrentPosition, _smtc.Duration);
    }

    private void SyncMenuChecks()
    {
        if (_menuIsland is not null) _menuIsland.Checked = _settings.ShowDynamicIsland;
        if (_menuNotifications is not null) _menuNotifications.Checked = _settings.EnableNotifications;
        if (_menuLyrics is not null) _menuLyrics.Checked = _settings.EnableLyrics;
        if (_menuFullscreen is not null) _menuFullscreen.Checked = _settings.ShowFullscreenLyrics;
    }

    private string FormatOffsetLabel()
    {
        if (_currentTrack is null || string.IsNullOrWhiteSpace(_currentTrack.Title))
            return "当前歌曲偏移 (未播放)";
        int ms = _settings.GetTrackOffsetMs(_currentTrack.CacheKey);
        return $"当前歌曲偏移 ({(ms >= 0 ? "+" : "")}{ms}ms)";
    }

    private void SaveSettings() => SettingsStore.Save(_settings);

    private async void OnTrackChanged(TrackInfo? track)
    {
        bool trackSwitched = !(_currentTrack?.IsSameTrack(track) ?? track is null);
        _currentTrack = track;

        _islandWindow?.UpdateTrack(track);
        _fullscreenWindow?.UpdateTrack(track);

        if (!trackSwitched) return;

        _settingsWindow?.UpdateOffsetLabel(FormatOffsetLabel());
        _fullscreenWindow?.UpdateOffsetDisplay(_settings.GetTrackOffsetMs(track?.CacheKey));

        await ReloadCurrentTrackLyricsAsync();
    }

    private async Task ReloadCurrentTrackLyricsAsync()
    {
        var track = _currentTrack;

        _lyricsFetchCts?.Cancel();
        _lyricsFetchCts?.Dispose();
        _lyricsFetchCts = null;

        _currentLyrics = null;
        _currentLineIndex = -1;

        if (track is null || string.IsNullOrWhiteSpace(track.Title))
        {
            _currentStatusText = "等待 Spotify 播放...";
            RefreshLyricsAcrossViews();
            return;
        }

        _currentStatusText = $"{track.Title} - {track.Artist}";
        RefreshLyricsAcrossViews();

        var cts = new CancellationTokenSource();
        _lyricsFetchCts = cts;

        try
        {
            var doc = await _lyricsProvider!.GetLyricsAsync(track, _settings.LyricsSource, cts.Token);
            if (cts.IsCancellationRequested) return;

            _currentLyrics = doc;
            if (doc is null || doc.Lines.Count == 0)
            {
                _currentStatusText = $"{track.Title} - {track.Artist} (暂无歌词)";
            }

            RefreshLyricsAcrossViews();
            if (_smtc is not null)
            {
                OnPositionChanged(_smtc.CurrentPosition, _smtc.Duration);
            }

            // Backfill missing translations asynchronously via Google / Microsoft free translators
            if (_settings.ShowTranslation && doc is not null && doc.Lines.Count > 0)
            {
                bool filled = await _lyricsProvider.FillMissingTranslationsAsync(track, _settings.LyricsSource, doc, cts.Token);
                if (filled && !cts.IsCancellationRequested && ReferenceEquals(_currentLyrics, doc))
                {
                    RefreshLyricsAcrossViews();
                    if (_smtc is not null)
                    {
                        OnPositionChanged(_smtc.CurrentPosition, _smtc.Duration);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void OnPlaybackStateChanged(bool isPlaying)
    {
        _islandWindow?.UpdatePlaybackState(isPlaying);
        _fullscreenWindow?.UpdatePlaybackState(isPlaying);
    }

    private void OnPositionChanged(TimeSpan position, TimeSpan duration)
    {
        _fullscreenWindow?.UpdateProgress(position, duration);

        if (_currentLyrics is null || !_currentLyrics.IsSynced || _currentLyrics.Lines.Count == 0)
            return;

        int offsetMs = _settings.GetTrackOffsetMs(_currentTrack?.CacheKey);
        var adjusted = position + TimeSpan.FromMilliseconds(offsetMs);
        int idx = _currentLyrics.FindActiveIndex(adjusted);
        if (idx != _currentLineIndex)
        {
            _currentLineIndex = idx;
            PushCurrentLineToIsland();
            _fullscreenWindow?.SetActiveLine(idx);
        }

        _islandWindow?.UpdateWordProgress(adjusted);
        _fullscreenWindow?.UpdateWordProgress(adjusted);
    }

    private void RefreshAllViews()
    {
        _islandWindow?.UpdateTrack(_currentTrack);
        _islandWindow?.UpdatePlaybackState(_smtc?.IsPlaying ?? false);

        _fullscreenWindow?.UpdateTrack(_currentTrack);
        _fullscreenWindow?.UpdatePlaybackState(_smtc?.IsPlaying ?? false);
        if (_smtc is not null)
            _fullscreenWindow?.UpdateProgress(_smtc.CurrentPosition, _smtc.Duration);

        RefreshLyricsAcrossViews();
    }

    private void RefreshLyricsAcrossViews()
    {
        _fullscreenWindow?.SetLyrics(_currentLyrics, _currentStatusText);
        _fullscreenWindow?.SetActiveLine(_currentLineIndex);
        PushCurrentLineToIsland();
    }

    private void PushCurrentLineToIsland()
    {
        string primary;
        string? translation = null;
        LyricLine? activeLine = null;

        if (_currentLyrics is not null && _currentLyrics.Lines.Count > 0)
        {
            if (_currentLyrics.IsSynced && _currentLineIndex >= 0 && _currentLineIndex < _currentLyrics.Lines.Count)
            {
                activeLine = _currentLyrics.Lines[_currentLineIndex];
                primary = activeLine.Text;
                translation = activeLine.Translation;
            }
            else if (!_currentLyrics.IsSynced)
            {
                primary = _currentLyrics.Lines[0].Text;
            }
            else
            {
                primary = _currentStatusText;
            }
        }
        else
        {
            primary = _currentStatusText;
        }

        _islandWindow?.UpdateLyric(primary, translation, activeLine);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _spotifyWatchTimer?.Stop();
        _lyricsFetchCts?.Cancel();
        _lyricsFetchCts?.Dispose();
        _shutdownListenCts?.Cancel();
        _shutdownListenCts?.Dispose();
        _shutdownEvent?.Dispose();

        _smtc?.Dispose();
        _weChatWatcher?.Dispose();
        _notificationService?.Dispose();
        _lyricsProvider?.Dispose();

        _islandWindow?.Close();
        _fullscreenWindow?.Close();
        _settingsWindow?.Close();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }
}
