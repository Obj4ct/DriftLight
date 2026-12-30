using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using DriftLight.Models;
using DriftLight.Services;

namespace DriftLight.Views;

public partial class DynamicIslandWindow : Window
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _notifDismissTimer;
    private readonly Storyboard _albumSpinStoryboard;
    private readonly Queue<IslandNotificationItem> _notifQueue = new();
    private readonly List<SplitNotificationSlot> _splitSlots = [];
    private IslandNotificationItem? _activeNotification;
    private bool _isShowingCenterNotification;
    private bool _centerNotifPeeking;
    private DispatcherTimer? _centerPeekTimer;
    private bool _isBeamAnimating;
    private bool _isBeamDismissing;
    private int _beamAnimGeneration;
    private Storyboard? _activeBeamStoryboard;
    private bool _isNotifHovered;
    private bool _notifTimerPaused;
    private bool _spinStarted;
    private string _lastPrimary = string.Empty;
    private LyricLine? _activeLine;
    private List<System.Windows.Documents.Run>? _wordRuns;
    private bool _isPlaying;
    private DateTime _lastPlaybackStateUtc = DateTime.MinValue;
    private bool _isCursorOver;
    private bool _isCtrlHeld;
    private bool _isVisuallyHidden;
    private bool _isHandlingSlotHover;
    private bool _mitosisLoopActive;
    private bool _hoverCandidate;
    private long _hoverCandidateSince;
    private long _hoverExpandedTicks;
    private IslandThemePalette _theme = ThemeHelper.ResolveIslandTheme("System");
    private System.Windows.Media.Brush _currentBgBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xEB, 0x0A, 0x0B, 0x0E));
    private System.Windows.Media.Brush _currentBorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
    private System.Windows.Media.Brush _primaryTextBrush = System.Windows.Media.Brushes.White;
    private System.Windows.Media.Brush _secondaryTextBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
    private System.Windows.Media.Brush _subtleTextBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));

    private sealed class SplitNotificationSlot
    {
        public string GroupKey { get; init; } = string.Empty;
        public List<IslandNotificationItem> Items { get; } = [];
        public int ActiveIndex { get; set; }
        public bool IsLeftSide { get; set; }
        public bool IsHovered { get; set; }
        public bool IsPeeking { get; set; }
        public required System.Windows.Controls.Grid OuterContainer { get; init; }
        public required System.Windows.Shapes.Path LeftFillet { get; init; }
        public required System.Windows.Shapes.Path RightFillet { get; init; }
        public required System.Windows.Controls.Border RootBorder { get; init; }
        public required TranslateTransform SlideTransform { get; init; }
        public required ScaleTransform ScaleTransform { get; init; }
        public required System.Windows.Controls.ContentControl ContentHost { get; init; }
        public required DispatcherTimer DismissTimer { get; init; }
        public DispatcherTimer? PeekTimer { get; set; }
        public DispatcherTimer? LeaveGraceTimer { get; set; }
        public DispatcherTimer? CollapseTimer { get; set; }
        public SplitSlotPhase Phase { get; set; } = SplitSlotPhase.Idle;
        public bool IsClosing { get; set; }
        public bool DrainQueueOnClose { get; set; }
        public bool IsAnimatingMitosis { get; set; }
        public bool IsExpandedVisual { get; set; }
        public long AnimStartTicks { get; set; }
        public double AnimDurationMs { get; set; }
        public double StartOffsetX { get; set; }

        // 同壳体常驻节点（阶段 A 圆泡 ↔ 阶段 B 短胶囊 复用同一棵视觉树，严禁重建/换图）
        public System.Windows.Controls.Grid? CompactGrid { get; set; }
        public System.Windows.Controls.Border? CompactIconBox { get; set; }
        public System.Windows.Controls.Image? CompactIconImage { get; set; }
        public System.Windows.Controls.TextBlock? CompactText { get; set; }
        public TranslateTransform? CompactTextTransform { get; set; }
        public System.Windows.Controls.ContentControl? CompactBadgeHost { get; set; }

        public IslandNotificationItem CurrentItem => Items[Math.Clamp(ActiveIndex, 0, Items.Count - 1)];
    }

    /// <summary>临时图层调试开关：设置环境变量 DRIFTLIGHT_DEBUG_LAYERS=1 可高亮主胶囊(绿)/通知壳(青)/粘连桥(品红)。</summary>
    private static readonly bool DebugLayerBorders =
        string.Equals(Environment.GetEnvironmentVariable("DRIFTLIGHT_DEBUG_LAYERS"), "1", StringComparison.Ordinal);

    /// <summary>临时粘连桥开关：设置环境变量 DRIFTLIGHT_DISABLE_BRIDGE=1 可完全关闭液态粘连桥用于排查残影。</summary>
    private static readonly bool DebugDisableBridge =
        string.Equals(Environment.GetEnvironmentVariable("DRIFTLIGHT_DISABLE_BRIDGE"), "1", StringComparison.Ordinal);

    public event Action? PlayPauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action? FullscreenRequested;
    public event Action? SettingsChanged;

    public DynamicIslandWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();

        _hoverTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(90)
        };
        _hoverTimer.Tick += HoverTimer_Tick;

        _notifDismissTimer = new DispatcherTimer();
        _notifDismissTimer.Tick += NotifDismissTimer_Tick;

        _albumSpinStoryboard = CreateAlbumSpinStoryboard();

        SourceInitialized += (_, _) =>
        {
            Win32Helper.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(WindowPosHook);
            ApplySettings();
            _hoverTimer.Start();
        };

        SizeChanged += (_, a) => { IslandTrace.Log($"SizeChanged {a.PreviousSize.Width:F0}x{a.PreviousSize.Height:F0} -> {a.NewSize.Width:F0}x{a.NewSize.Height:F0} left={Left:F1}"); ScheduleReposition(); TraceCapsulePos("sizechanged"); };
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        Closed += (_, _) =>
        {
            StopMitosisLoop();
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
            _hoverTimer.Stop();
            _notifDismissTimer.Stop();
            foreach (var slot in _splitSlots)
            {
                slot.DismissTimer.Stop();
                slot.PeekTimer?.Stop();
                slot.LeaveGraceTimer?.Stop();
            }
            _albumSpinStoryboard.Stop(this);
        };
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General &&
            string.Equals(_settings.IslandTheme, "System", StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.BeginInvoke(ApplySettings);
        }
    }

    private Storyboard CreateAlbumSpinStoryboard()
    {
        var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(12))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        var sb = new Storyboard();
        sb.Children.Add(anim);
        Storyboard.SetTarget(anim, AlbumImage);
        Storyboard.SetTargetProperty(anim, new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
        return sb;
    }

    private void UpdateAlbumSpinState()
    {
        bool lyricsVisible = _settings.EnableLyrics && !_isShowingCenterNotification;
        bool shouldSpin = lyricsVisible && _isPlaying && !_isVisuallyHidden && _settings.IslandShowAlbumArt && AlbumImage.Source is not null;
        if (shouldSpin)
        {
            if (!_spinStarted)
            {
                _albumSpinStoryboard.Begin(this, isControllable: true);
                _spinStarted = true;
            }
            else
            {
                _albumSpinStoryboard.Resume(this);
            }
        }
        else if (_spinStarted)
        {
            _albumSpinStoryboard.Pause(this);
        }
    }

    public void ApplySettings()
    {
        double scale = Math.Clamp(_settings.IslandScale, 0.7, 1.8);
        CapsuleScale.ScaleX = scale;
        CapsuleScale.ScaleY = scale;

        Capsule.MaxWidth = Math.Clamp(_settings.IslandMaxWidth, 220, 900);

        double fontSize = Math.Clamp(_settings.IslandFontSize, 10, 26);
        PrimaryText.FontSize = fontSize;
        TranslationText.FontSize = Math.Max(9, Math.Round(fontSize * 0.8, 1));
        NotifCompactText.FontSize = fontSize;

        _theme = ThemeHelper.ResolveIslandTheme(_settings.IslandTheme);
        byte alpha = (byte)Math.Round(Math.Clamp(_settings.IslandBackgroundOpacity, 0.2, 1.0) * 255);
        var bgBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, _theme.BackgroundRgb.R, _theme.BackgroundRgb.G, _theme.BackgroundRgb.B));
        bgBrush.Freeze();
        _currentBgBrush = bgBrush;

        var borderBrush = new SolidColorBrush(_theme.BorderColor);
        borderBrush.Freeze();
        _currentBorderBrush = borderBrush;

        var primaryBrush = new SolidColorBrush(_theme.PrimaryText);
        primaryBrush.Freeze();
        _primaryTextBrush = primaryBrush;

        var secondaryBrush = new SolidColorBrush(_theme.SecondaryText);
        secondaryBrush.Freeze();
        _secondaryTextBrush = secondaryBrush;

        var subtleBrush = new SolidColorBrush(_theme.SubtleText);
        subtleBrush.Freeze();
        _subtleTextBrush = subtleBrush;

        Capsule.Background = bgBrush;
        LeftFillet.Fill = bgBrush;
        RightFillet.Fill = bgBrush;
        PrimaryText.Foreground = primaryBrush;
        TranslationText.Foreground = subtleBrush;
        if (_wordRuns is not null && _activeLine?.Words is { Count: > 0 })
        {
            _wordRuns = WordHighlightRenderer.BindWords(PrimaryText, _activeLine.Words, _theme.IsLight);
        }
        NotifAppNameText.Foreground = subtleBrush;
        NotifTitleText.Foreground = primaryBrush;
        NotifBodyText.Foreground = secondaryBrush;
        NotifCompactText.Foreground = primaryBrush;
        NotifQueueText.Foreground = primaryBrush;
        NotifCompactQueueText.Foreground = primaryBrush;

        var actionBg = new SolidColorBrush(_theme.ActionBg);
        actionBg.Freeze();
        BtnNotifCopy.Background = actionBg;
        BtnNotifCopy.Foreground = primaryBrush;
        BtnNotifNext.Background = actionBg;
        BtnNotifNext.Foreground = primaryBrush;
        BtnNotifDismiss.Background = actionBg;
        BtnNotifDismiss.Foreground = primaryBrush;

        AlbumContainer.Visibility = _settings.IslandShowAlbumArt ? Visibility.Visible : Visibility.Collapsed;

        if (_isShowingCenterNotification && _activeNotification is not null)
        {
            ApplyCenterNotificationContent(_activeNotification);
        }

        RefreshAllSplitSlots();
        ApplyCapsuleChrome();

        if (_settings.IslandHideOnHover)
        {
            ControlsPanel.Visibility = Visibility.Collapsed;
        }

        RepositionCentered();
        ScheduleReposition();
        UpdateVisibilityState();
        UpdateAlbumSpinState();
    }

    private bool HasAnyNotification => _isShowingCenterNotification || _splitSlots.Count > 0;

    private CapsuleTimelineConfig CurrentTimeline => CapsuleTimelineConfig.FromSettings(_settings);

    private static bool TransitionSlotPhase(SplitNotificationSlot slot, SplitSlotPhase target)
    {
        if (!CapsuleStateMachine.CanTransition(slot.Phase, target))
            return false;
        slot.Phase = target;
        return true;
    }

    private bool ShouldSplitIncomingNotification() =>
        CapsuleStateMachine.ResolveIncomingMode(_settings, _isPlaying) == CapsuleHostMode.AttachedSplit;

    private bool IsCenterNotificationExpanded()
    {
        if (string.Equals(_settings.NotificationStyle, "Card", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(_settings.NotificationStyle, "Compact", StringComparison.OrdinalIgnoreCase))
            return false;
        return _isNotifHovered;
    }

    private bool IsCenterNotificationBubbleOnly()
    {
        if (!_isShowingCenterNotification || IsCenterNotificationExpanded())
            return false;
        if (string.Equals(_settings.NotificationSplitStyle, "Pill", StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.Equals(_settings.NotificationSplitStyle, "PeekThenBubble", StringComparison.OrdinalIgnoreCase))
            return !_centerNotifPeeking;
        return true; // Bubble
    }

    private void ApplyCapsuleChrome()
    {
        bool dropMode = _settings.IslandTopDropMode;
        bool notifExpanded = _isShowingCenterNotification && IsCenterNotificationExpanded();
        bool isCenterCardNotif = _isShowingCenterNotification && notifExpanded;
        bool isCenterBubble = IsCenterNotificationBubbleOnly();

        bool hasPrimary = CapsuleStateMachine.HasPrimaryCapsule(_settings, _isPlaying);
        bool showIdleLyrics = _settings.EnableLyrics && !_settings.IslandHideWhenPaused && _splitSlots.Count == 0 && !_isShowingCenterNotification;
        bool showMainGroup = _isShowingCenterNotification || hasPrimary || showIdleLyrics;
        MainIslandGroup.Visibility = showMainGroup ? Visibility.Visible : Visibility.Collapsed;

        if (isCenterCardNotif)
        {
            Capsule.MinWidth = 300;
            Capsule.MaxWidth = Math.Max(360, Math.Clamp(_settings.IslandMaxWidth, 220, 900));
        }
        else if (isCenterBubble)
        {
            Capsule.MinWidth = 38;
            Capsule.MaxWidth = 90;
        }
        else
        {
            Capsule.MinWidth = 160;
            Capsule.MaxWidth = Math.Clamp(_settings.IslandMaxWidth, 220, 900);
        }

        if (dropMode)
        {
            LeftFillet.Visibility = Visibility.Visible;
            RightFillet.Visibility = Visibility.Visible;
            Capsule.Margin = new Thickness(0);
            Capsule.CornerRadius = isCenterCardNotif
                ? new CornerRadius(0, 0, 26, 26)
                : (isCenterBubble ? new CornerRadius(0, 0, 19, 19) : new CornerRadius(0, 0, 22, 22));
            Capsule.Padding = isCenterCardNotif
                ? new Thickness(16, 10, 16, 14)
                : (isCenterBubble ? new Thickness(7, 5, 7, 7) : new Thickness(14, 5, 14, 8));
        }
        else
        {
            LeftFillet.Visibility = Visibility.Collapsed;
            RightFillet.Visibility = Visibility.Collapsed;
            Capsule.Margin = new Thickness(2);
            Capsule.CornerRadius = isCenterCardNotif
                ? new CornerRadius(24)
                : (isCenterBubble ? new CornerRadius(19) : new CornerRadius(20));
            Capsule.Padding = isCenterCardNotif
                ? new Thickness(14, 12, 16, 12)
                : (isCenterBubble ? new Thickness(6) : new Thickness(12, 6, 12, 6));
        }

        // Pin lyrics capsule in place: cap LeftSplitHost / RightSplitHost to available screen space on each side
        var (spaceLeft, spaceRight) = GetAvailableSideSpace();
        double scale = double.IsFinite(CapsuleScale.ScaleX) && CapsuleScale.ScaleX > 0 ? CapsuleScale.ScaleX : 1.0;
        LeftSplitHost.MaxWidth = Math.Max(0, spaceLeft / scale);
        RightSplitHost.MaxWidth = Math.Max(0, spaceRight / scale);

        // Only unlocked mode shows green border; Ctrl-hold does NOT highlight border
        if (!_settings.IslandLocked)
        {
            var dragBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xCC, 0x1D, 0xB9, 0x54));
            Capsule.BorderBrush = dragBrush;
            Capsule.BorderThickness = dropMode ? new Thickness(1.5, 0, 1.5, 1.5) : new Thickness(1.5);
            Cursor = System.Windows.Input.Cursors.SizeAll;
        }
        else
        {
            Capsule.BorderBrush = dropMode ? System.Windows.Media.Brushes.Transparent : _currentBorderBrush;
            Capsule.BorderThickness = dropMode ? new Thickness(0) : new Thickness(1);
            Cursor = _isCtrlHeld
                ? System.Windows.Input.Cursors.SizeAll
                : (_isShowingCenterNotification && _settings.NotificationClickToOpen
                    ? System.Windows.Input.Cursors.Hand
                    : System.Windows.Input.Cursors.Arrow);
        }
    }

    public void EnqueueNotification(IslandNotificationItem item)
    {
        if (!_settings.EnableNotifications && !item.IsDemo) return;

        bool hasPrimary = CapsuleStateMachine.HasPrimaryCapsule(_settings, _isPlaying);
        bool mainVisible = MainIslandGroup.Visibility == Visibility.Visible;
        bool hasActiveMainCapsule = hasPrimary && mainVisible;
        var mode = CapsuleStateMachine.ResolveIncomingMode(_settings, _isPlaying);
        string route = mode == CapsuleHostMode.AttachedSplit ? "SplitChain" : "Standalone";
        string playbackTs = _lastPlaybackStateUtc == DateTime.MinValue
            ? "never"
            : _lastPlaybackStateUtc.ToString("HH:mm:ss.fff");
        double ageMs = _lastPlaybackStateUtc == DateTime.MinValue
            ? -1
            : (DateTime.UtcNow - _lastPlaybackStateUtc).TotalMilliseconds;

        IslandTrace.Log(
            $"NOTIF_ROUTE route={route} isPlaying={_isPlaying} enableLyrics={_settings.EnableLyrics} " +
            $"hasActiveMainCapsule={hasActiveMainCapsule} mainVisible={mainVisible} " +
            $"lastPlaybackUtc={playbackTs} ageMs={ageMs:F0} " +
            $"splitSlots={_splitSlots.Count} centerNotif={_isShowingCenterNotification} app={item.AppName}");

        // 严格分流：无主胶囊（未播放音乐）走独立通知系统，绝不误唤起主胶囊再分裂
        if (mode != CapsuleHostMode.AttachedSplit)
        {
            if (_isShowingCenterNotification && _settings.NotificationQueueMode)
            {
                _notifQueue.Enqueue(item);
                UpdateQueueBadges();
                return;
            }
            ShowCenterNotificationInternal(item);
            return;
        }

        AddOrGroupSplitNotification(item);
    }

    private void ShowCenterNotificationInternal(IslandNotificationItem item)
    {
        StopAndResetBeamAnimation(clearClip: true);

        _activeNotification = item;
        _isShowingCenterNotification = true;
        _isNotifHovered = false;
        _notifTimerPaused = false;
        _centerPeekTimer?.Stop();
        bool shouldPeek = !UseBeamSplitAnimation &&
                          !IsCenterNotificationExpanded() &&
                          string.Equals(_settings.NotificationSplitStyle, "PeekThenBubble", StringComparison.OrdinalIgnoreCase);
        _centerNotifPeeking = shouldPeek;
        BtnNotifCopy.Content = "复制内容";

        ApplyCenterNotificationContent(item);
        ApplyCapsuleChrome();
        UpdateQueueBadges();

        if (shouldPeek)
        {
            _centerPeekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CurrentTimeline.PeekHoldMs) };
            _centerPeekTimer.Tick += (_, _) =>
            {
                _centerPeekTimer?.Stop();
                if (!_isShowingCenterNotification || _isNotifHovered || _activeNotification is null) return;
                _centerNotifPeeking = false;
                ApplyCenterNotificationContent(_activeNotification);
                ApplyCapsuleChrome();
                ScheduleReposition();
            };
            _centerPeekTimer.Start();
        }

        if (UseBeamSplitAnimation)
        {
            // 光束裂开模式：首帧完全隐藏主壳体与耳翼，避免先闪出整张卡片再盖住
            Capsule.Clip = new RectangleGeometry(new Rect(0, 0, 0, 0));
            Capsule.Opacity = 0;
            NotificationContentRoot.Opacity = 0;
            LeftFillet.Opacity = 0;
            RightFillet.Opacity = 0;
            ForceVisibleTopmost();
            RestartCenterNotificationTimer();
            UpdateAlbumSpinState();
            RepositionCentered();
            PlayBeamSplitIn();
            return;
        }

        ForceVisibleTopmost();

        var (amp, _, _, _) = GetJellyParams();
        var springSlide = new DoubleAnimation(_settings.IslandTopDropMode ? -24.0 : -16.0, 0.0, TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.28 + amp }
        };
        DropSlide.BeginAnimation(TranslateTransform.YProperty, springSlide);
        PlayJellySpring(CapsuleJellyScale, 1.0 - amp * 1.45, 1.0 - amp * 1.95, 1.05);

        RestartCenterNotificationTimer();
        UpdateAlbumSpinState();
        RepositionCentered();
    }

    private void ForceVisibleTopmost()
    {
        bool wasHidden = _isVisuallyHidden || DropRoot.Opacity < 0.99;
        _isVisuallyHidden = false;
        ControlsPanel.Visibility = Visibility.Collapsed;

        if (!wasHidden) return;

        Win32Helper.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
        Win32Helper.KeepTopmost(this);

        var fadeAnim = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        DropRoot.BeginAnimation(OpacityProperty, fadeAnim);
        DropSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180)));
    }

    private void ApplyCenterNotificationContent(IslandNotificationItem item)
    {
        bool expanded = IsCenterNotificationExpanded();
        var icon = item.AppIcon ?? ImageHelper.AppIconBitmap;

        LyricsContentGrid.Visibility = Visibility.Collapsed;
        CenterNotifSlot.Visibility = Visibility.Visible;

        NotificationCardPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        NotificationCompactPanel.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;

        if (!expanded)
        {
            NotifCompactIcon.Source = icon;
            bool bubbleOnly = IsCenterNotificationBubbleOnly();
            if (bubbleOnly)
            {
                NotificationCompactPanel.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                NotificationCompactPanel.ColumnDefinitions[1].Width = new GridLength(0);
                NotifCompactIconBox.Margin = new Thickness(0);
                NotifCompactIconBox.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                NotifCompactIconBox.CornerRadius = new CornerRadius(12);
                NotifCompactText.Visibility = Visibility.Collapsed;
            }
            else
            {
                NotificationCompactPanel.ColumnDefinitions[0].Width = GridLength.Auto;
                NotificationCompactPanel.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                NotifCompactIconBox.Margin = new Thickness(0, 0, 10, 0);
                NotifCompactIconBox.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                NotifCompactIconBox.CornerRadius = new CornerRadius(7);
                NotifCompactText.Visibility = Visibility.Visible;
                string summary = !string.IsNullOrWhiteSpace(item.Title) && !string.IsNullOrWhiteSpace(item.Body)
                    ? $"{item.Title} · {item.Body}"
                    : (!string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Body);
                NotifCompactText.Text = string.IsNullOrWhiteSpace(summary) ? item.AppName : summary;
            }
        }
        else
        {
            NotifCardIcon.Source = icon;
            NotifAppNameText.Text = string.IsNullOrWhiteSpace(item.AppName) ? "系统通知" : item.AppName;
            NotifTitleText.Text = string.IsNullOrWhiteSpace(item.Title) ? item.AppName : item.Title;
            if (string.IsNullOrWhiteSpace(item.Body))
            {
                NotifBodyText.Text = string.Empty;
                NotifBodyText.Visibility = Visibility.Collapsed;
            }
            else
            {
                NotifBodyText.Text = item.Body;
                NotifBodyText.Visibility = Visibility.Visible;
            }

            BtnNotifOpen.Visibility = item.IsDemo ? Visibility.Collapsed : Visibility.Visible;
            BtnNotifNext.Visibility = _notifQueue.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void AddOrGroupSplitNotification(IslandNotificationItem item)
    {
        string groupKey = !string.IsNullOrWhiteSpace(item.AppUserModelId)
            ? item.AppUserModelId
            : (!string.IsNullOrWhiteSpace(item.AppName) ? item.AppName : item.Id.ToString());

        if (_settings.GroupNotificationsByApp)
        {
            var existing = _splitSlots.FirstOrDefault(s => !s.IsClosing && string.Equals(s.GroupKey, groupKey, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.Items.Add(item);
                existing.ActiveIndex = existing.Items.Count - 1;
                if (string.Equals(_settings.NotificationSplitStyle, "PeekThenBubble", StringComparison.OrdinalIgnoreCase) && !existing.IsHovered)
                {
                    StartSlotPeekTimer(existing);
                }
                RenderSplitSlot(existing);
                RestartSlotDismissTimer(existing);
                ForceVisibleTopmost();
                var (amp, _, _, _) = GetJellyParams();
                existing.IsAnimatingMitosis = false;
                existing.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                PlayJellySpring(existing.ScaleTransform, 1.0 + amp * 1.35, 1.0 - amp * 1.05, 0.85);
                PlayMainCapsuleJellyReaction(0.40);
                ScheduleReposition();
                return;
            }
        }

        int maxSlots = Math.Clamp(_settings.MaxSplitNotifications, 1, 5);
        int activeCount = _splitSlots.Count(s => !s.IsClosing);
        if (activeCount >= maxSlots)
        {
            if (_settings.NotificationQueueMode)
            {
                if (_notifQueue.Count < 20)
                {
                    _notifQueue.Enqueue(item);
                    UpdateQueueBadges();
                }
                return;
            }

            var victim = _splitSlots.FirstOrDefault(s => !s.IsClosing && !s.IsHovered) ?? _splitSlots.FirstOrDefault(s => !s.IsClosing);
            if (victim is not null)
                FinalizeRemoveSplitSlot(victim, drainQueue: false);
        }

        bool onLeft = ResolveNewSplitSide();
        var slideTransform = new TranslateTransform();
        var scaleTransform = new ScaleTransform(1.0, 1.0);
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(scaleTransform);
        transformGroup.Children.Add(slideTransform);
        var contentHost = new System.Windows.Controls.ContentControl
        {
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        var border = new System.Windows.Controls.Border
        {
            VerticalAlignment = VerticalAlignment.Top,
            Background = _currentBgBrush,
            BorderBrush = _currentBorderBrush,
            BorderThickness = new Thickness(1),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Child = contentHost
        };

        var leftFillet = new System.Windows.Shapes.Path
        {
            Width = 12,
            Height = 12,
            VerticalAlignment = VerticalAlignment.Top,
            Fill = _currentBgBrush,
            Data = Geometry.Parse("M 0,0 L 12,0 L 12,12 C 12,5.37 6.63,0 0,0 Z"),
            Visibility = Visibility.Collapsed
        };
        var rightFillet = new System.Windows.Shapes.Path
        {
            Width = 12,
            Height = 12,
            VerticalAlignment = VerticalAlignment.Top,
            Fill = _currentBgBrush,
            Data = Geometry.Parse("M 0,0 L 12,0 C 5.37,0 0,5.37 0,12 Z"),
            Visibility = Visibility.Collapsed
        };

        var outer = new System.Windows.Controls.Grid
        {
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
            RenderTransform = transformGroup
        };
        outer.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        outer.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        outer.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        System.Windows.Controls.Grid.SetColumn(leftFillet, 0);
        System.Windows.Controls.Grid.SetColumn(border, 1);
        System.Windows.Controls.Grid.SetColumn(rightFillet, 2);
        outer.Children.Add(leftFillet);
        outer.Children.Add(border);
        outer.Children.Add(rightFillet);

        var dismissTimer = new DispatcherTimer();
        var slot = new SplitNotificationSlot
        {
            GroupKey = groupKey,
            IsLeftSide = onLeft,
            IsPeeking = false,
            OuterContainer = outer,
            LeftFillet = leftFillet,
            RightFillet = rightFillet,
            RootBorder = border,
            SlideTransform = slideTransform,
            ScaleTransform = scaleTransform,
            ContentHost = contentHost,
            DismissTimer = dismissTimer
        };
        slot.Items.Add(item);
        slot.ActiveIndex = 0;

        dismissTimer.Tick += (_, _) =>
        {
            dismissTimer.Stop();
            RemoveSplitSlot(slot, drainQueue: true);
        };

        outer.MouseEnter += (_, _) =>
        {
            slot.LeaveGraceTimer?.Stop();
            OnSplitSlotHoverChanged(slot, hovered: true);
        };
        outer.MouseLeave += (_, _) =>
        {
            slot.LeaveGraceTimer?.Stop();
            slot.LeaveGraceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            slot.LeaveGraceTimer.Tick += (_, _) =>
            {
                if (Win32Helper.IsCursorOverElement(outer, marginDip: 12.0))
                    return; // Still inside the card's screen area (immune to jelly scale/layout shift)

                slot.LeaveGraceTimer?.Stop();
                OnSplitSlotHoverChanged(slot, hovered: false);
            };
            slot.LeaveGraceTimer.Start();
        };
        outer.PreviewMouseWheel += (_, e) =>
        {
            if (slot.Items.Count <= 1) return;
            int delta = e.Delta < 0 ? 1 : -1;
            slot.ActiveIndex = (slot.ActiveIndex + delta + slot.Items.Count) % slot.Items.Count;
            RenderSplitSlot(slot);
            PlayMessageSwitchPulse(slot);
            e.Handled = true;
        };
        outer.MouseLeftButtonDown += (_, e) =>
        {
            if (TryHandleDragMove())
            {
                e.Handled = true;
                return;
            }
            if (!slot.IsHovered && _settings.NotificationClickToOpen && !slot.CurrentItem.IsDemo)
            {
                NotificationService.TryActivateSourceApp(slot.CurrentItem);
                RemoveSplitSlot(slot, drainQueue: true);
                e.Handled = true;
            }
        };
        outer.MouseRightButtonUp += (_, e) =>
        {
            RemoveSplitSlot(slot, drainQueue: true);
            e.Handled = true;
        };

        _splitSlots.Add(slot);
        if (onLeft)
        {
            // Pre-shift Left before WPF renders the widened LeftSplitHost so MainIslandGroup never jumps 1 frame
            double estSlotDip = (_settings.IslandTopDropMode ? 60.0 : 46.0) * Math.Max(0.7, CapsuleScale.ScaleX);
            Left = Math.Max(0, Left - estSlotDip);
            LeftSplitHost.Children.Insert(0, outer);
        }
        else
        {
            RightSplitHost.Children.Add(outer);
        }

        if (string.Equals(_settings.NotificationSplitStyle, "PeekThenBubble", StringComparison.OrdinalIgnoreCase))
            ScheduleSlotPeek(slot);

        // Re-render all slots so in Card mode only the newest/hovered slot stays expanded
        foreach (var s in _splitSlots)
        {
            if (!ReferenceEquals(s, slot) && !s.IsClosing)
                RenderSplitSlot(s);
        }
        RenderSplitSlot(slot);
        ApplyCapsuleChrome();
        RestartSlotDismissTimer(slot);
        ForceVisibleTopmost();
        ScheduleReposition();
        AnimateSlotSplitIn(slot);
        PlayMainCapsuleJellyReaction(0.70);
    }

    private void ScheduleReposition()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => RepositionCentered());
    }

    private (double SpaceLeft, double SpaceRight) GetAvailableSideSpace()
    {
        double screenWidth = SystemParameters.PrimaryScreenWidth;
        double scale = double.IsFinite(CapsuleScale.ScaleX) && CapsuleScale.ScaleX > 0 ? CapsuleScale.ScaleX : 1.0;
        double mainW = (double.IsFinite(MainIslandGroup.ActualWidth) && MainIslandGroup.ActualWidth > 0
            ? MainIslandGroup.ActualWidth
            : 200.0) * scale;
        double mainLeft = Math.Clamp((screenWidth - mainW) / 2.0 + _settings.IslandHorizontalOffset, 0, Math.Max(0, screenWidth - mainW));
        double spaceLeft = mainLeft;
        double spaceRight = Math.Max(0, screenWidth - (mainLeft + mainW));
        return (spaceLeft, spaceRight);
    }

    private bool ResolveNewSplitSide()
    {
        var (spaceLeft, spaceRight) = GetAvailableSideSpace();
        double scale = double.IsFinite(CapsuleScale.ScaleX) && CapsuleScale.ScaleX > 0 ? CapsuleScale.ScaleX : 1.0;
        double minComfortableSpace = 220.0 * scale;

        // 统一两侧交替弹出（左右哪边少就放哪边）
        bool preferLeft = RightSplitHost.Children.Count > LeftSplitHost.Children.Count;

        // Auto-flip to the opposite side if the preferred side doesn't have enough room on screen
        if (preferLeft && spaceLeft < minComfortableSpace && spaceRight > spaceLeft)
            return false;
        if (!preferLeft && spaceRight < minComfortableSpace && spaceLeft > spaceRight)
            return true;

        return preferLeft;
    }

    /// <summary>先以圆泡分裂出现，短暂停留后再平滑展开成提示药丸，最后收缩回圆泡（时长来自 Timeline/Settings）。</summary>
    private void ScheduleSlotPeek(SplitNotificationSlot slot)
    {
        var tl = CurrentTimeline;
        slot.IsPeeking = false;
        slot.PeekTimer?.Stop();
        slot.PeekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(tl.PeekDelayMs) };
        slot.PeekTimer.Tick += (_, _) =>
        {
            slot.PeekTimer?.Stop();
            if (slot.IsClosing || slot.IsHovered || !_splitSlots.Contains(slot)) return;
            TransitionSlotPhase(slot, SplitSlotPhase.Expanding);
            StartSlotPeekTimer(slot);
            RenderSplitSlot(slot);
            ScheduleReposition();
        };
        slot.PeekTimer.Start();
    }

    private void StartSlotPeekTimer(SplitNotificationSlot slot)
    {
        var tl = CurrentTimeline;
        slot.IsPeeking = true;
        slot.PeekTimer?.Stop();
        slot.PeekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(tl.PeekHoldMs) };
        slot.PeekTimer.Tick += (_, _) =>
        {
            slot.PeekTimer?.Stop();
            slot.IsPeeking = false;
            if (!slot.IsHovered && _splitSlots.Contains(slot))
            {
                TransitionSlotPhase(slot, SplitSlotPhase.Holding);
                RenderSplitSlot(slot);
                ScheduleReposition();
            }
        };
        slot.PeekTimer.Start();
    }

    private void RestartSlotDismissTimer(SplitNotificationSlot slot)
    {
        var tl = CurrentTimeline;
        slot.DismissTimer.Stop();
        if (tl.Persistent || slot.IsHovered) return;
        slot.DismissTimer.Interval = TimeSpan.FromMilliseconds(tl.HoldMs);
        slot.DismissTimer.Start();
    }

    private void OnSplitSlotHoverChanged(SplitNotificationSlot slot, bool hovered)
    {
        if (_isHandlingSlotHover || slot.IsHovered == hovered || !_splitSlots.Contains(slot)) return;
        _isHandlingSlotHover = true;
        try
        {
            slot.IsHovered = hovered;

            if (hovered)
            {
                slot.DismissTimer.Stop();
                slot.PeekTimer?.Stop();
            }
            else
            {
                RestartSlotDismissTimer(slot);
            }

            foreach (var other in _splitSlots)
            {
                if (!ReferenceEquals(other, slot) && !other.IsClosing)
                    RenderSplitSlot(other);
            }
            RenderSplitSlot(slot);
            ScheduleReposition();
            slot.IsAnimatingMitosis = false;
            var (amp, _, _, _) = GetJellyParams();
            if (hovered)
            {
                slot.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.0);
                // 外壳形变已由 ShellMorphDriver 在 RenderSplitSlot 里完成，这里不再叠加整体压扁（会与形变冲突）
                var fade = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                slot.ContentHost.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                // 移出：不再附加弹跳（之前会额外“缩一下”），内容收起本身即为反馈
                slot.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            }
        }
        finally
        {
            _isHandlingSlotHover = false;
        }
    }

    private (double Amp, int Oscillations, double Springiness, double BaseDurationMs) GetJellyParams() =>
        _settings.JellyBounceLevel?.ToLowerInvariant() switch
        {
            "soft" => (0.07, 1, 5.5, 360.0),
            "bouncy" => (0.21, 3, 2.8, 560.0),
            _ => (0.13, 2, 3.8, 460.0)
        };

    private void PlayJellySpring(ScaleTransform scale, double startScaleX, double startScaleY, double durationMultiplier = 1.0)
    {
        // 阻尼弹簧（保留速度的打断重入），按弹性档位选择阻尼；durationMultiplier<1 → 更硬更干脆
        double c = _settings.JellyBounceLevel?.ToLowerInvariant() switch
        {
            "soft" => 44.0,
            "bouncy" => 24.0,
            _ => 36.0
        };
        double k = IslandMotion.Contract.K / Math.Clamp(durationMultiplier, 0.5, 1.5);
        c *= Math.Sqrt(k / IslandMotion.Contract.K);
        ScaleSpringDriver.Play(scale, startScaleX, startScaleY, (1.0, k, c));
    }

    private void PlayMessageSwitchPulse(SplitNotificationSlot slot)
    {
        var (amp, _, _, _) = GetJellyParams();
        slot.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.0);
        PlayJellySpring(slot.ScaleTransform, 1.0 + amp * 0.50, 1.0 - amp * 0.35, 0.65);
    }

    private void PlayMainCapsuleJellyReaction(double factor = 0.70)
    {
        if (MainIslandGroup.Visibility != Visibility.Visible) return;
        var (amp, _, _, _) = GetJellyParams();
        PlayJellySpring(CapsuleJellyScale, 1.0 + amp * factor, 1.0 - amp * (factor * 0.68), 0.90);
    }

    private double GetLiquidSplitDurationMs() => CurrentTimeline.SplitMs;

    private void EnsureMitosisLoopRunning()
    {
        if (_mitosisLoopActive) return;
        _mitosisLoopActive = true;
        CompositionTarget.Rendering += OnMitosisRendering;
    }

    private void StopMitosisLoop()
    {
        if (!_mitosisLoopActive) return;
        _mitosisLoopActive = false;
        CompositionTarget.Rendering -= OnMitosisRendering;
        LiquidBridgeCanvas.Children.Clear();
    }

    private void AnimateSlotSplitIn(SplitNotificationSlot slot)
    {
        if (!_settings.EnableLiquidSplitAnimation)
        {
            slot.ScaleTransform.ScaleX = 1.0;
            slot.ScaleTransform.ScaleY = 1.0;
            var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            slot.OuterContainer.BeginAnimation(OpacityProperty, fade);

            var slide = new DoubleAnimation(slot.IsLeftSide ? 20.0 : -20.0, 0.0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 }
            };
            slot.SlideTransform.BeginAnimation(TranslateTransform.XProperty, slide);
            return;
        }

        // Clear any leftover WPF storyboard animations so 60fps physics owns the transforms cleanly
        slot.OuterContainer.BeginAnimation(OpacityProperty, null);
        slot.SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        slot.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        var tl = CurrentTimeline;
        double travel = slot.IsLeftSide ? tl.ExitOffsetDip : -tl.ExitOffsetDip;
        slot.IsClosing = false;
        slot.IsAnimatingMitosis = true;
        slot.AnimStartTicks = Stopwatch.GetTimestamp();
        slot.AnimDurationMs = tl.SplitMs;
        slot.StartOffsetX = travel;
        TransitionSlotPhase(slot, SplitSlotPhase.Splitting);

        slot.SlideTransform.X = travel;
        slot.ScaleTransform.ScaleX = 0.62;
        slot.ScaleTransform.ScaleY = 0.68;
        slot.OuterContainer.Opacity = 0.90;

        EnsureMitosisLoopRunning();
    }

    private void RemoveSplitSlot(SplitNotificationSlot slot, bool drainQueue)
    {
        slot.DismissTimer.Stop();
        slot.PeekTimer?.Stop();
        slot.CollapseTimer?.Stop();

        var tl = CurrentTimeline;
        if (!tl.LiquidEnabled || slot.IsClosing || slot.IsHovered)
        {
            FinalizeRemoveSplitSlot(slot, drainQueue);
            return;
        }

        // 阶段 D：若当前处于短胶囊展开态，先缩回圆形图标，再进入阶段 E 向主胶囊融合
        if (slot.IsPeeking)
        {
            slot.IsPeeking = false;
            slot.DrainQueueOnClose = drainQueue;
            TransitionSlotPhase(slot, SplitSlotPhase.Collapsing);
            RenderSplitSlot(slot);
            ScheduleReposition();
            slot.CollapseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(tl.CollapseMs) };
            slot.CollapseTimer.Tick += (_, _) =>
            {
                slot.CollapseTimer?.Stop();
                if (!_splitSlots.Contains(slot) || slot.IsClosing) return;
                BeginSlotMergeAnimation(slot, slot.DrainQueueOnClose);
            };
            slot.CollapseTimer.Start();
            return;
        }

        BeginSlotMergeAnimation(slot, drainQueue);
    }

    private void BeginSlotMergeAnimation(SplitNotificationSlot slot, bool drainQueue)
    {
        var tl = CurrentTimeline;
        // 阶段 E：反向液态融合（向主胶囊靠拢并形成粘连桥）
        slot.IsClosing = true;
        slot.DrainQueueOnClose = drainQueue;
        TransitionSlotPhase(slot, SplitSlotPhase.Merging);
        slot.OuterContainer.IsHitTestVisible = false;
        slot.OuterContainer.BeginAnimation(OpacityProperty, null);
        slot.SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        slot.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        slot.IsAnimatingMitosis = true;
        slot.AnimStartTicks = Stopwatch.GetTimestamp();
        slot.AnimDurationMs = tl.MergeMs;
        slot.StartOffsetX = slot.IsLeftSide ? tl.ExitOffsetDip : -tl.ExitOffsetDip;

        EnsureMitosisLoopRunning();
    }

    private void FinalizeRemoveSplitSlot(SplitNotificationSlot slot, bool drainQueue)
    {
        slot.DismissTimer.Stop();
        slot.PeekTimer?.Stop();
        slot.LeaveGraceTimer?.Stop();
        slot.CollapseTimer?.Stop();
        slot.IsAnimatingMitosis = false;
        slot.Phase = SplitSlotPhase.Closed;
        double removedLeftW = slot.IsLeftSide
            ? (double.IsFinite(slot.OuterContainer.ActualWidth) ? slot.OuterContainer.ActualWidth : 0) * Math.Max(0.7, CapsuleScale.ScaleX)
            : 0;
        _splitSlots.Remove(slot);
        LeftSplitHost.Children.Remove(slot.OuterContainer);
        RightSplitHost.Children.Remove(slot.OuterContainer);
        if (removedLeftW > 0)
        {
            Left = Math.Min(Math.Max(0, SystemParameters.PrimaryScreenWidth - ActualWidth), Left + removedLeftW);
            IslandTrace.Log($"FinalizeRemove manual Left shift +{removedLeftW:F1} -> {Left:F1}");
        }

        if (drainQueue && _notifQueue.Count > 0)
        {
            var next = _notifQueue.Dequeue();
            UpdateQueueBadges();
            AddOrGroupSplitNotification(next);
            return;
        }

        ApplyCapsuleChrome();
        ScheduleReposition();
        UpdateVisibilityState();
        UpdateAlbumSpinState();
        if (_settings.EnableLiquidSplitAnimation)
        {
            PlayMainCapsuleJellyReaction(0.45);
        }
    }

    private void OnMitosisRendering(object? sender, EventArgs e)
    {
        TraceCapsulePos("mitosis", onlyIfMoved: true);
        LiquidBridgeCanvas.Children.Clear();
        long now = Stopwatch.GetTimestamp();
        double ticksPerMs = Stopwatch.Frequency / 1000.0;
        bool anyActive = false;

        foreach (var slot in _splitSlots.ToList())
        {
            if (!slot.IsAnimatingMitosis) continue;

            double elapsedMs = (now - slot.AnimStartTicks) / ticksPerMs;
            double p = Math.Clamp(elapsedMs / Math.Max(1.0, slot.AnimDurationMs), 0.0, 1.0);

            if (!slot.IsClosing)
            {
                // Phase 1: Viscous extrusion + stretch -> snap -> jelly spring recoil
                double ease = 1.0 - Math.Pow(1.0 - p, 3.0);
                double overshoot = p > 0.55
                    ? Math.Sin((p - 0.55) / 0.45 * Math.PI) * 3.2 * (1.0 - p)
                    : 0.0;
                double x = slot.StartOffsetX * (1.0 - ease) + (slot.IsLeftSide ? -overshoot : overshoot);

                double sx, sy;
                if (p < 0.56)
                {
                    double u = p / 0.56;
                    double stretch = Math.Sin(u * Math.PI * 0.85);
                    sx = 0.65 + 0.35 * u + 0.16 * stretch;
                    sy = 0.72 + 0.28 * u - 0.12 * stretch;
                }
                else
                {
                    double u = (p - 0.56) / 0.44;
                    var (amp, osc, _, _) = GetJellyParams();
                    double wobble = Math.Exp(-3.6 * u) * Math.Cos(u * Math.PI * (1.5 + osc)) * amp;
                    sx = 1.0 + wobble;
                    sy = 1.0 - wobble * 0.85;
                }

                slot.SlideTransform.X = x;
                slot.ScaleTransform.ScaleX = sx;
                slot.ScaleTransform.ScaleY = sy;
                slot.OuterContainer.Opacity = Math.Min(1.0, 0.78 + p * 0.55);

                if (p < 0.68 && !slot.IsExpandedVisual)
                {
                    var parentEl = FindMitosisParentElement(slot);
                    if (parentEl is not null)
                    {
                        double neckStrength = Math.Pow(1.0 - p / 0.68, 1.15);
                        DrawLiquidBridge(parentEl, slot.RootBorder, slot.IsLeftSide, neckStrength);
                    }
                }

                if (p >= 1.0)
                {
                    slot.SlideTransform.X = 0.0;
                    slot.ScaleTransform.ScaleX = 1.0;
                    slot.ScaleTransform.ScaleY = 1.0;
                    slot.OuterContainer.Opacity = 1.0;
                    slot.IsAnimatingMitosis = false;
                    TransitionSlotPhase(slot, SplitSlotPhase.Holding);
                }
                else
                {
                    anyActive = true;
                }
            }
            else
            {
                // Reverse absorption: pull back -> re-bridge -> shrink & melt into parent
                double easeIn = p * p * (2.2 - 1.2 * p);
                double x = slot.StartOffsetX * easeIn;

                double sx, sy;
                if (p < 0.58)
                {
                    double u = p / 0.58;
                    double pull = Math.Sin(u * Math.PI);
                    sx = 1.0 + 0.16 * pull;
                    sy = 1.0 - 0.12 * pull;
                }
                else
                {
                    double u = (p - 0.58) / 0.42;
                    double shrink = 1.0 - 0.45 * u;
                    sx = shrink;
                    sy = shrink * 0.92;
                }

                slot.SlideTransform.X = x;
                slot.ScaleTransform.ScaleX = sx;
                slot.ScaleTransform.ScaleY = sy;
                slot.OuterContainer.Opacity = p < 0.62 ? 1.0 : Math.Max(0.0, 1.0 - (p - 0.62) / 0.38);

                if (p > 0.14 && p < 0.82 && !slot.IsExpandedVisual)
                {
                    var parentEl = FindMitosisParentElement(slot);
                    if (parentEl is not null)
                    {
                        // 合体收口：中段柔和显现、临近接触前先变细再断开，绝不在合体帧撑成粗黑块
                        double u = (p - 0.14) / 0.68;
                        double neckStrength = Math.Sin(u * Math.PI) * 0.62;
                        DrawLiquidBridge(parentEl, slot.RootBorder, slot.IsLeftSide, neckStrength);
                    }
                }

                if (p >= 1.0)
                {
                    FinalizeRemoveSplitSlot(slot, slot.DrainQueueOnClose);
                }
                else
                {
                    anyActive = true;
                }
            }
        }

        if (!anyActive)
        {
            StopMitosisLoop();
        }
    }

    private FrameworkElement? FindMitosisParentElement(SplitNotificationSlot slot)
    {
        if (slot.IsLeftSide)
        {
            int idx = LeftSplitHost.Children.IndexOf(slot.OuterContainer);
            if (idx >= 0 && idx + 1 < LeftSplitHost.Children.Count)
            {
                var neighbor = _splitSlots.FirstOrDefault(s => ReferenceEquals(s.OuterContainer, LeftSplitHost.Children[idx + 1]));
                if (neighbor is not null) return neighbor.RootBorder;
            }
            return MainIslandGroup.Visibility == Visibility.Visible ? Capsule : null;
        }
        else
        {
            int idx = RightSplitHost.Children.IndexOf(slot.OuterContainer);
            if (idx > 0)
            {
                var neighbor = _splitSlots.FirstOrDefault(s => ReferenceEquals(s.OuterContainer, RightSplitHost.Children[idx - 1]));
                if (neighbor is not null) return neighbor.RootBorder;
            }
            return MainIslandGroup.Visibility == Visibility.Visible ? Capsule : null;
        }
    }

    private void DrawLiquidBridge(FrameworkElement parentEl, FrameworkElement childEl, bool childOnLeft, double neckStrength)
    {
        if (DebugDisableBridge || neckStrength <= 0.02) return;
        if (parentEl.ActualWidth <= 0 || parentEl.ActualHeight <= 0 ||
            childEl.ActualWidth <= 0 || childEl.ActualHeight <= 0)
            return;

        try
        {
            var pOrigin = parentEl.TransformToVisual(DropRoot).Transform(new System.Windows.Point(0, 0));
            var pEnd = parentEl.TransformToVisual(DropRoot).Transform(new System.Windows.Point(parentEl.ActualWidth, parentEl.ActualHeight));
            var cOrigin = childEl.TransformToVisual(DropRoot).Transform(new System.Windows.Point(0, 0));
            var cEnd = childEl.TransformToVisual(DropRoot).Transform(new System.Windows.Point(childEl.ActualWidth, childEl.ActualHeight));

            double px1 = Math.Min(pOrigin.X, pEnd.X), px2 = Math.Max(pOrigin.X, pEnd.X);
            double py1 = Math.Min(pOrigin.Y, pEnd.Y), py2 = Math.Max(pOrigin.Y, pEnd.Y);
            double cx1 = Math.Min(cOrigin.X, cEnd.X), cx2 = Math.Max(cOrigin.X, cEnd.X);
            double cy1 = Math.Min(cOrigin.Y, cEnd.Y), cy2 = Math.Max(cOrigin.Y, cEnd.Y);

            double parentH = py2 - py1;
            double childH = cy2 - cy1;
            // 仅在两个高度相近的胶囊/圆泡之间绘制液态桥，避免高卡片交界处产生黑色蝶翼残影
            if (Math.Abs(parentH - childH) > 18.0) return;
            double overlapTop = Math.Max(py1, cy1);
            double overlapBot = Math.Min(py2, cy2);
            if (overlapBot - overlapTop < 12.0) return;

            double gap = childOnLeft ? (px1 - cx2) : (cx1 - px2);
            const double maxBridgeGap = 18.0;
            // 当两胶囊已经紧密接触/重叠（gap <= -2）时不再画桥，避免合体帧堆出粗黑块
            if (gap > maxBridgeGap || gap <= -2.0) return;

            double r = Math.Min(parentH, childH) * 0.5;
            double t = Math.Clamp(gap / maxBridgeGap, 0.0, 1.0);
            double inset = Math.Clamp(6.5 * (1.0 - 0.35 * t), 2.0, Math.Max(2.0, r * 0.65));

            double xA, xB;
            if (childOnLeft)
            {
                xA = cx2 - inset;
                xB = px1 + inset;
            }
            else
            {
                xA = px2 - inset;
                xB = cx1 + inset;
            }

            if (xB <= xA + 1.0) return;
            double xMid = (xA + xB) * 0.5;

            // 数学上限：在距离圆角边缘 inset 处，半圆轮廓的垂直半弦长 = sqrt(r^2 - (r - inset)^2)
            double chordHalf = Math.Sqrt(Math.Max(0.0, r * r - (r - inset) * (r - inset)));

            var fig = new PathFigure { IsClosed = true, IsFilled = true };
            double cy = (overlapTop + overlapBot) * 0.5;
            double topCtrlY = 0, botCtrlY = 0, endTopY = 0, endBotY = 0;

            if (_settings.IslandTopDropMode)
            {
                double h = Math.Min(parentH, childH);
                double hEnd = Math.Min(h * (0.86 - 0.24 * t), r + chordHalf * 0.82) * (0.55 + 0.45 * neckStrength);
                double hMid = Math.Max(0.5, hEnd * Math.Pow(1.0 - t, 1.55) * 0.55 * neckStrength);
                fig.StartPoint = new System.Windows.Point(xA, 0);
                fig.Segments.Add(new LineSegment(new System.Windows.Point(xB, 0), false));
                fig.Segments.Add(new LineSegment(new System.Windows.Point(xB, hEnd), false));
                fig.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, hMid), new System.Windows.Point(xA, hEnd), false));
            }
            else
            {
                double hEnd = Math.Min(r * (0.80 - 0.28 * t), chordHalf * 0.82) * (0.55 + 0.45 * neckStrength);
                double hMid = Math.Max(0.35, hEnd * (0.42 * neckStrength) * Math.Pow(1.0 - t, 1.35));
                endTopY = cy - hEnd;
                endBotY = cy + hEnd;
                topCtrlY = cy - hMid;
                botCtrlY = cy + hMid;

                fig.StartPoint = new System.Windows.Point(xA, endTopY);
                fig.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, topCtrlY), new System.Windows.Point(xB, endTopY), false));
                fig.Segments.Add(new LineSegment(new System.Windows.Point(xB, endBotY), false));
                fig.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, botCtrlY), new System.Windows.Point(xA, endBotY), false));
            }

            Geometry bridgeGeom = new PathGeometry([fig]);

            // 关键：从桥接几何中精确抠除主胶囊与子圆泡的圆角矩形，彻底杜绝半透明背景双层叠加变死黑
            double pRad = parentEl is System.Windows.Controls.Border pb ? pb.CornerRadius.BottomLeft : r;
            double cRad = childEl is System.Windows.Controls.Border cb ? cb.CornerRadius.BottomLeft : r;
            var parentClip = new RectangleGeometry(new Rect(px1, py1, px2 - px1, py2 - py1), pRad, pRad);
            var childClip = new RectangleGeometry(new Rect(cx1, cy1, cx2 - cx1, cy2 - cy1), cRad, cRad);

            bridgeGeom = Geometry.Combine(bridgeGeom, parentClip, GeometryCombineMode.Exclude, null);
            bridgeGeom = Geometry.Combine(bridgeGeom, childClip, GeometryCombineMode.Exclude, null);
            bridgeGeom.Freeze();

            var path = new System.Windows.Shapes.Path
            {
                Fill = DebugLayerBorders
                    ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, 0xFF, 0x00, 0xFF))
                    : _currentBgBrush,
                Opacity = Math.Clamp(neckStrength * 1.15, 0.0, 1.0),
                Data = bridgeGeom,
                IsHitTestVisible = false
            };
            LiquidBridgeCanvas.Children.Add(path);

            // 悬浮态下给桥接上下凹弧补一条同色极细边线，使主胶囊与圆泡的轮廓连续衔接
            if (!_settings.IslandTopDropMode && !DebugLayerBorders)
            {
                var rimFig1 = new PathFigure { StartPoint = new System.Windows.Point(xA, endTopY), IsClosed = false, IsFilled = false };
                rimFig1.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, topCtrlY), new System.Windows.Point(xB, endTopY), true));
                var rimFig2 = new PathFigure { StartPoint = new System.Windows.Point(xA, endBotY), IsClosed = false, IsFilled = false };
                rimFig2.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, botCtrlY), new System.Windows.Point(xB, endBotY), true));

                var rimGeom = new PathGeometry([rimFig1, rimFig2]);
                rimGeom.Freeze();
                var rimPath = new System.Windows.Shapes.Path
                {
                    Stroke = _currentBorderBrush,
                    StrokeThickness = 1,
                    Opacity = Math.Clamp(neckStrength * 0.85, 0.0, 1.0),
                    Data = rimGeom,
                    Clip = bridgeGeom,
                    IsHitTestVisible = false
                };
                LiquidBridgeCanvas.Children.Add(rimPath);
            }
        }
        catch { }
    }

    private void RefreshAllSplitSlots()
    {
        int maxSlots = Math.Clamp(_settings.MaxSplitNotifications, 1, 5);
        while (_splitSlots.Count > maxSlots)
        {
            var victim = _splitSlots[0];
            victim.DismissTimer.Stop();
            victim.PeekTimer?.Stop();
            _splitSlots.RemoveAt(0);
            LeftSplitHost.Children.Remove(victim.OuterContainer);
            RightSplitHost.Children.Remove(victim.OuterContainer);
        }

        string side = _settings.NotificationSide ?? "Right";
        bool isPeekMode = string.Equals(_settings.NotificationSplitStyle, "PeekThenBubble", StringComparison.OrdinalIgnoreCase);
        var (spaceLeft, spaceRight) = GetAvailableSideSpace();
        double scale = double.IsFinite(CapsuleScale.ScaleX) && CapsuleScale.ScaleX > 0 ? CapsuleScale.ScaleX : 1.0;
        double minComfortableSpace = 220.0 * scale;

        LeftSplitHost.Children.Clear();
        RightSplitHost.Children.Clear();

        for (int i = 0; i < _splitSlots.Count; i++)
        {
            var slot = _splitSlots[i];
            bool preferLeft = side.Equals("Left", StringComparison.OrdinalIgnoreCase)
                ? true
                : (side.Equals("Both", StringComparison.OrdinalIgnoreCase) ? (i % 2 == 1) : false);

            bool onLeft = preferLeft;
            if (preferLeft && spaceLeft < minComfortableSpace && spaceRight > spaceLeft)
                onLeft = false;
            else if (!preferLeft && spaceRight < minComfortableSpace && spaceLeft > spaceRight)
                onLeft = true;

            slot.IsLeftSide = onLeft;

            if (onLeft)
                LeftSplitHost.Children.Insert(0, slot.OuterContainer);
            else
                RightSplitHost.Children.Add(slot.OuterContainer);

            if (!isPeekMode)
            {
                slot.PeekTimer?.Stop();
                slot.IsPeeking = false;
            }

            slot.RootBorder.Background = _currentBgBrush;
            RenderSplitSlot(slot);
            RestartSlotDismissTimer(slot);
        }
    }

    private void RenderSplitSlot(SplitNotificationSlot slot)
    {
        var item = slot.CurrentItem;
        var icon = item.AppIcon ?? ImageHelper.AppIconBitmap;
        bool dropMode = _settings.IslandTopDropMode;
        // 形变起点：重绘前的外壳几何（若上一段形变未结束，取当前实际尺寸以保持连续）
        double fromW = slot.RootBorder.ActualWidth, fromH = slot.RootBorder.ActualHeight;
        double fromR = slot.RootBorder.CornerRadius.BottomLeft;
        ShellMorphDriver.Cancel(slot.RootBorder);
        ShellCollapseDriver.Cancel(slot.RootBorder);

        slot.LeftFillet.Fill = _currentBgBrush;
        slot.RightFillet.Fill = _currentBgBrush;
        slot.LeftFillet.Visibility = dropMode ? Visibility.Visible : Visibility.Collapsed;
        slot.RightFillet.Visibility = dropMode ? Visibility.Visible : Visibility.Collapsed;

        slot.OuterContainer.Margin = dropMode
            ? new Thickness(0)
            : (slot.IsLeftSide ? new Thickness(2, 2, 8, 2) : new Thickness(8, 2, 2, 2));
        slot.OuterContainer.Cursor = _isCtrlHeld ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Hand;

        slot.RootBorder.Margin = new Thickness(0);
        slot.RootBorder.Background = _currentBgBrush;
        if (DebugLayerBorders)
        {
            slot.RootBorder.BorderBrush = System.Windows.Media.Brushes.Cyan;
            slot.RootBorder.BorderThickness = new Thickness(1.5);
            Capsule.BorderBrush = System.Windows.Media.Brushes.Lime;
            Capsule.BorderThickness = new Thickness(1.5);
        }
        else
        {
            slot.RootBorder.BorderBrush = dropMode ? System.Windows.Media.Brushes.Transparent : _currentBorderBrush;
            slot.RootBorder.BorderThickness = dropMode ? new Thickness(0) : new Thickness(1);
        }

        bool anySlotHovered = _splitSlots.Any(s => !s.IsClosing && s.IsHovered);
        var newestSlot = _splitSlots.LastOrDefault(s => !s.IsClosing);
        bool cardMode = string.Equals(_settings.NotificationStyle, "Card", StringComparison.OrdinalIgnoreCase);
        // Never expand multiple giant cards side-by-side (would push lyrics capsule off-screen):
        // expand only the hovered slot, or in Card mode only the newest slot when none is hovered.
        bool expanded = slot.IsHovered || (cardMode && !anySlotHovered && ReferenceEquals(slot, newestSlot));
        slot.IsExpandedVisual = expanded;
        if (expanded)
        {
            // 展开卡片不再使用圆形液态桥，立即清理避免残留黑块
            LiquidBridgeCanvas.Children.Clear();
            // Clamp expanded card width so it always fits inside its side without shifting the lyrics capsule
            var (spaceLeft, spaceRight) = GetAvailableSideSpace();
            double scale = double.IsFinite(CapsuleScale.ScaleX) && CapsuleScale.ScaleX > 0 ? CapsuleScale.ScaleX : 1.0;
            double sideAvail = (slot.IsLeftSide ? spaceLeft : spaceRight) / scale;
            int siblingCount = Math.Max(0, _splitSlots.Count(s => !s.IsClosing && s.IsLeftSide == slot.IsLeftSide) - 1);
            double reservedForSiblings = siblingCount * 48.0;
            double maxCardW = Math.Clamp(sideAvail - reservedForSiblings - 16.0, 210.0, 360.0);

            slot.RootBorder.Width = double.NaN;
            slot.RootBorder.Height = double.NaN;
            slot.RootBorder.MinWidth = Math.Min(260, maxCardW);
            slot.RootBorder.MaxWidth = maxCardW;
            slot.RootBorder.CornerRadius = dropMode ? new CornerRadius(0, 0, 22, 22) : new CornerRadius(20);
            slot.RootBorder.Padding = dropMode ? new Thickness(14, 8, 14, 12) : new Thickness(14, 12, 14, 12);
            var card = BuildSplitExpandedCard(slot, item, icon);
            slot.ContentHost.Content = card;

            // 外壳连续形变（展开：Clip 弹簧；收起：真实尺寸弹簧）
            if (MorphShell(slot, fromW, fromH, fromR, dropMode))
            {
                double tScale = 1.0 / GetHoverSpeedScale();
                if (card.Children[0] is System.Windows.Controls.Grid header && header.Children.Count >= 2)
                {
                    StaggerIn((FrameworkElement)header.Children[0], (int)Math.Round(60 * tScale), 6, (int)Math.Round(220 * tScale));
                    StaggerIn((FrameworkElement)header.Children[1], (int)Math.Round(110 * tScale), 8, (int)Math.Round(220 * tScale));
                }
                if (card.Children.Count > 1)
                    StaggerIn((FrameworkElement)card.Children[1], (int)Math.Round(200 * tScale), 6, (int)Math.Round(220 * tScale));
            }
            return;
        }

        bool pillMode = slot.IsPeeking ||
                        string.Equals(_settings.NotificationSplitStyle, "Pill", StringComparison.OrdinalIgnoreCase);

        EnsureCompactShell(slot, icon);
        string summary = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Body;
        slot.CompactText!.Text = string.IsNullOrWhiteSpace(summary) ? item.AppName : summary;
        slot.CompactText.Foreground = _primaryTextBrush;
        slot.CompactText.FontFamily = PrimaryText.FontFamily;
        slot.CompactText.FontSize = Math.Clamp(_settings.IslandFontSize, 10, 15);
        if (slot.CompactIconImage is not null && !ReferenceEquals(slot.CompactIconImage.Source, icon))
            slot.CompactIconImage.Source = icon;

        if (!ReferenceEquals(slot.ContentHost.Content, slot.CompactGrid))
            slot.ContentHost.Content = slot.CompactGrid;

        var anchor = slot.IsLeftSide ? MorphAnchor.Right : MorphAnchor.Left;
        double morphTimeScale = 1.0 / GetHoverSpeedScale();

        if (pillMode)
        {
            // 阶段 B：同壳体向左锚定、右侧边缘平推展开为短胶囊（图标常驻不重建）
            slot.RootBorder.Width = double.NaN;
            slot.RootBorder.Height = double.NaN;
            slot.RootBorder.MinWidth = 120;
            slot.RootBorder.MaxWidth = 240;
            slot.RootBorder.CornerRadius = dropMode ? new CornerRadius(0, 0, 18, 18) : new CornerRadius(18);
            slot.RootBorder.Padding = dropMode ? new Thickness(10, 5, 12, 8) : new Thickness(10, 6, 12, 6);

            slot.CompactGrid!.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            slot.CompactGrid.VerticalAlignment = VerticalAlignment.Stretch;
            slot.CompactGrid.ColumnDefinitions[0].Width = GridLength.Auto;
            slot.CompactGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            slot.CompactGrid.ColumnDefinitions[2].Width = GridLength.Auto;
            System.Windows.Controls.Grid.SetColumn(slot.CompactIconBox!, 0);
            System.Windows.Controls.Grid.SetColumnSpan(slot.CompactIconBox!, 1);
            System.Windows.Controls.Grid.SetColumn(slot.CompactBadgeHost!, 2);
            System.Windows.Controls.Grid.SetColumnSpan(slot.CompactBadgeHost!, 1);
            slot.CompactBadgeHost!.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            slot.CompactBadgeHost.VerticalAlignment = VerticalAlignment.Center;
            slot.CompactIconBox!.Margin = new Thickness(0, 0, 8, 0);
            slot.CompactIconBox.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            slot.CompactText.Visibility = Visibility.Visible;
            if (slot.Items.Count > 1)
            {
                var badge = CreateCountBadge(slot.Items.Count);
                badge.Margin = new Thickness(6, 0, 0, 0);
                slot.CompactBadgeHost!.Content = badge;
                slot.CompactBadgeHost.Visibility = Visibility.Visible;
            }
            else
            {
                slot.CompactBadgeHost!.Content = null;
                slot.CompactBadgeHost.Visibility = Visibility.Collapsed;
            }

            if (MorphShell(slot, fromW, fromH, fromR, dropMode, anchor, keepContentVisible: true))
            {
                var tx = slot.CompactTextTransform!;
                tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(Math.Round(180 * morphTimeScale)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
                slot.CompactText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Round(160 * morphTimeScale)))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
            else
            {
                slot.CompactText.BeginAnimation(OpacityProperty, null);
                slot.CompactText.Opacity = 1.0;
                slot.CompactTextTransform!.BeginAnimation(TranslateTransform.XProperty, null);
                slot.CompactTextTransform.X = 0;
            }
        }
        else
        {
            // 阶段 A / D：同壳体收回到 36×36 圆形图标（图标常驻且 Opacity 始终为 1，不闪烁/不换图）
            slot.RootBorder.Width = 36;
            slot.RootBorder.Height = dropMode ? 34 : 36;
            slot.RootBorder.MinWidth = 36;
            slot.RootBorder.MaxWidth = 36;
            slot.RootBorder.CornerRadius = dropMode ? new CornerRadius(0, 0, 18, 18) : new CornerRadius(18);
            slot.RootBorder.Padding = dropMode ? new Thickness(0, 1, 0, 3) : new Thickness(0);

            slot.CompactGrid!.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            slot.CompactGrid.VerticalAlignment = VerticalAlignment.Stretch;
            // 关键：WPF Grid 只有 Star(*) 列才会铺满容器宽度；若全为 Auto/0 则内容会缩在左侧
            slot.CompactGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            slot.CompactGrid.ColumnDefinitions[1].Width = new GridLength(0);
            slot.CompactGrid.ColumnDefinitions[2].Width = new GridLength(0);
            System.Windows.Controls.Grid.SetColumn(slot.CompactIconBox!, 0);
            System.Windows.Controls.Grid.SetColumnSpan(slot.CompactIconBox!, 1);
            System.Windows.Controls.Grid.SetColumn(slot.CompactBadgeHost!, 0);
            System.Windows.Controls.Grid.SetColumnSpan(slot.CompactBadgeHost!, 1);
            slot.CompactBadgeHost!.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            slot.CompactBadgeHost.VerticalAlignment = VerticalAlignment.Top;
            slot.CompactIconBox!.Margin = new Thickness(0);
            slot.CompactIconBox.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            slot.CompactIconBox.VerticalAlignment = VerticalAlignment.Center;
            slot.CompactText.BeginAnimation(OpacityProperty, null);
            slot.CompactText.Opacity = 0;
            slot.CompactText.Visibility = Visibility.Collapsed;
            if (slot.Items.Count > 1)
            {
                var badge = CreateCountBadge(slot.Items.Count);
                badge.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                badge.VerticalAlignment = VerticalAlignment.Top;
                badge.Margin = new Thickness(0, -2, -2, 0);
                slot.CompactBadgeHost!.Content = badge;
                slot.CompactBadgeHost.Visibility = Visibility.Visible;
            }
            else
            {
                slot.CompactBadgeHost!.Content = null;
                slot.CompactBadgeHost.Visibility = Visibility.Collapsed;
            }

            slot.ContentHost.BeginAnimation(OpacityProperty, null);
            slot.ContentHost.Opacity = 1.0;
            MorphShell(slot, fromW, fromH, fromR, dropMode, anchor, keepContentVisible: true);
        }
    }

    private void EnsureCompactShell(SplitNotificationSlot slot, BitmapImage? icon)
    {
        if (slot.CompactGrid is not null) return;

        var grid = new System.Windows.Controls.Grid { ClipToBounds = true };
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

        var img = new System.Windows.Controls.Image
        {
            Source = icon,
            Width = 22,
            Height = 22,
            Stretch = Stretch.UniformToFill
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        var iconBox = new System.Windows.Controls.Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
            ClipToBounds = true,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true,
            Child = img,
            VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Controls.Grid.SetColumn(iconBox, 0);
        grid.Children.Add(iconBox);

        var txtTransform = new TranslateTransform(0, 0);
        var txt = new System.Windows.Controls.TextBlock
        {
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            RenderTransform = txtTransform
        };
        System.Windows.Controls.Grid.SetColumn(txt, 1);
        grid.Children.Add(txt);

        var badgeHost = new System.Windows.Controls.ContentControl
        {
            VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Controls.Grid.SetColumn(badgeHost, 2);
        grid.Children.Add(badgeHost);

        slot.CompactGrid = grid;
        slot.CompactIconBox = iconBox;
        slot.CompactIconImage = img;
        slot.CompactText = txt;
        slot.CompactTextTransform = txtTransform;
        slot.CompactBadgeHost = badgeHost;
    }

    private double GetHoverSpeedScale() => _settings.HoverExpandSpeed?.ToLowerInvariant() switch
    {
        "fast" => 1.45,
        "slow" => 0.65,
        _ => 1.0
    };

    /// <summary>按用户选择的悬停展开/缩放速度缩放弹簧（等比保持阻尼比 ζ，不改变过冲手感）。</summary>
    private (double M, double K, double C) GetHoverMorphSpring((double M, double K, double C) baseParams)
    {
        double s = GetHoverSpeedScale();
        return (baseParams.M, baseParams.K * s * s, baseParams.C * s);
    }

    /// <summary>外壳形变分派：变大→Clip 展开（窗口一次到位）；任一维度变小→真实尺寸弹簧收起。</summary>
    private bool MorphShell(SplitNotificationSlot slot, double fromW, double fromH, double fromR, bool dropMode,
        MorphAnchor anchor = MorphAnchor.Center, bool keepContentVisible = false)
    {
        var b = slot.RootBorder;
        b.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var want = b.DesiredSize;
        double toR = b.CornerRadius.BottomLeft;
        bool shrink = want.Width < fromW - 2 || want.Height < fromH - 2;
        if (shrink)
        {
            if (!ShellCollapseDriver.Play(b, fromW, fromH, fromR, want.Width, want.Height, toR, GetHoverMorphSpring(IslandMotion.Contract))) return false;
            IslandTrace.Log($"shell collapse {fromW:F0}x{fromH:F0}/r{fromR:F0} -> {want.Width:F0}x{want.Height:F0}/r{toR:F0} speed={_settings.HoverExpandSpeed}");
            if (!keepContentVisible)
            {
                double tScale = 1.0 / GetHoverSpeedScale();
                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Math.Round(150 * tScale)))
                {
                    BeginTime = TimeSpan.FromMilliseconds(Math.Round(70 * tScale)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                slot.ContentHost.Opacity = 0;
                fadeIn.Completed += (_, _) => { slot.ContentHost.BeginAnimation(OpacityProperty, null); slot.ContentHost.Opacity = 1; };
                slot.ContentHost.BeginAnimation(OpacityProperty, fadeIn);
            }
            return false;
        }
        if (ShellMorphDriver.Play(b, fromW, fromH, fromR, want.Width, want.Height, toR, dropMode, GetHoverMorphSpring(IslandMotion.Expand), anchor))
        {
            IslandTrace.Log($"shell morph {fromW:F0}x{fromH:F0}/r{fromR:F0} -> {want.Width:F0}x{want.Height:F0}/r{toR:F0} anchor={anchor} speed={_settings.HoverExpandSpeed}");
            return true;
        }
        return false;
    }

    /// <summary>单元素错落入场：opacity 0→1 + 向上平移 dy→0（仅 RenderTransform/Opacity，不触发布局）。</summary>
    private static void StaggerIn(FrameworkElement el, int delayMs, double dy, int durationMs = 220)
    {
        if (IslandMotion.Quality >= MotionQuality.Critical) return;
        var tt = new TranslateTransform(0, dy);
        el.RenderTransform = tt;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var dur = TimeSpan.FromMilliseconds(durationMs);
        // FillBehavior.Stop：结束后回到本地值（Opacity=1、Y=0）；延迟期间用 HoldEnd 的起始帧保持不可见
        var fade = new DoubleAnimation(0, 1, dur) { BeginTime = begin, EasingFunction = ease };
        var rise = new DoubleAnimation(dy, 0, dur) { BeginTime = begin, EasingFunction = ease };
        el.Opacity = 0;
        fade.Completed += (_, _) => { el.BeginAnimation(OpacityProperty, null); el.Opacity = 1; };
        el.BeginAnimation(OpacityProperty, fade);
        tt.BeginAnimation(TranslateTransform.YProperty, rise);
    }

    private System.Windows.Controls.Grid BuildSplitExpandedCard(SplitNotificationSlot slot, IslandNotificationItem item, BitmapImage? icon)
    {
        var root = new System.Windows.Controls.Grid();
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });

        var header = new System.Windows.Controls.Grid();
        header.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBox = CreateRoundedIcon(icon, 36, 9);
        iconBox.Margin = new Thickness(0, 0, 10, 0);
        iconBox.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Controls.Grid.SetColumn(iconBox, 0);
        header.Children.Add(iconBox);

        var textStack = new System.Windows.Controls.StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var topRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 2) };
        topRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

        var appName = new System.Windows.Controls.TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.AppName) ? "系统通知" : item.AppName,
            Foreground = _subtleTextBrush,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        System.Windows.Controls.Grid.SetColumn(appName, 0);
        topRow.Children.Add(appName);

        if (slot.Items.Count > 1)
        {
            var idxLabel = new System.Windows.Controls.TextBlock
            {
                Text = $"{slot.ActiveIndex + 1}/{slot.Items.Count}",
                Foreground = _subtleTextBrush,
                FontSize = 10.5,
                Margin = new Thickness(8, 0, 0, 0)
            };
            System.Windows.Controls.Grid.SetColumn(idxLabel, 1);
            topRow.Children.Add(idxLabel);
        }
        textStack.Children.Add(topRow);

        textStack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Title) ? item.AppName : item.Title,
            Foreground = _primaryTextBrush,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        });

        if (!string.IsNullOrWhiteSpace(item.Body))
        {
            textStack.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = item.Body,
                Foreground = _secondaryTextBrush,
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0),
                MaxHeight = 52,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        System.Windows.Controls.Grid.SetColumn(textStack, 1);
        header.Children.Add(textStack);
        System.Windows.Controls.Grid.SetRow(header, 0);
        root.Children.Add(header);

        // Action Bar
        var actions = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        if (!item.IsDemo)
        {
            var openBtn = new System.Windows.Controls.Button
            {
                Content = "打开应用",
                Style = (Style)FindResource("NotifPrimaryActionButton"),
                Margin = new Thickness(0, 0, 6, 0)
            };
            openBtn.Click += (_, e) =>
            {
                e.Handled = true;
                NotificationService.TryActivateSourceApp(item);
                RemoveSplitSlot(slot, drainQueue: true);
            };
            actions.Children.Add(openBtn);
        }

        var actionBg = new SolidColorBrush(_theme.ActionBg);
        actionBg.Freeze();

        var copyBtn = new System.Windows.Controls.Button
        {
            Content = "复制内容",
            Style = (Style)FindResource("NotifActionButton"),
            Background = actionBg,
            Foreground = _primaryTextBrush,
            Margin = new Thickness(0, 0, 6, 0)
        };
        copyBtn.Click += (_, e) =>
        {
            e.Handled = true;
            CopyNotificationText(item, copyBtn);
        };
        actions.Children.Add(copyBtn);

        if (slot.Items.Count > 1)
        {
            var prevBtn = new System.Windows.Controls.Button
            {
                Content = "‹",
                ToolTip = "上一条",
                Style = (Style)FindResource("NotifActionButton"),
                Background = actionBg,
                Foreground = _primaryTextBrush,
                Margin = new Thickness(0, 0, 4, 0)
            };
            prevBtn.Click += (_, e) =>
            {
                e.Handled = true;
                slot.ActiveIndex = (slot.ActiveIndex - 1 + slot.Items.Count) % slot.Items.Count;
                RenderSplitSlot(slot);
                PlayMessageSwitchPulse(slot);
            };
            actions.Children.Add(prevBtn);

            var nextBtn = new System.Windows.Controls.Button
            {
                Content = "›",
                ToolTip = "下一条",
                Style = (Style)FindResource("NotifActionButton"),
                Background = actionBg,
                Foreground = _primaryTextBrush,
                Margin = new Thickness(0, 0, 6, 0)
            };
            nextBtn.Click += (_, e) =>
            {
                e.Handled = true;
                slot.ActiveIndex = (slot.ActiveIndex + 1) % slot.Items.Count;
                RenderSplitSlot(slot);
                PlayMessageSwitchPulse(slot);
            };
            actions.Children.Add(nextBtn);
        }

        var closeBtn = new System.Windows.Controls.Button
        {
            Content = "关闭",
            Style = (Style)FindResource("NotifActionButton"),
            Background = actionBg,
            Foreground = _primaryTextBrush
        };
        closeBtn.Click += (_, e) =>
        {
            e.Handled = true;
            RemoveSplitSlot(slot, drainQueue: true);
        };
        actions.Children.Add(closeBtn);

        System.Windows.Controls.Grid.SetRow(actions, 1);
        root.Children.Add(actions);
        return root;
    }

    private static System.Windows.Controls.Border CreateRoundedIcon(BitmapImage? icon, double size, double radius)
    {
        var img = new System.Windows.Controls.Image
        {
            Source = icon,
            Width = size,
            Height = size,
            Stretch = Stretch.UniformToFill
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return new System.Windows.Controls.Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
            ClipToBounds = true,
            Child = img
        };
    }

    private static System.Windows.Controls.Border CreateCountBadge(int count) => new()
    {
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1D, 0xB9, 0x54)),
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(4, 0, 4, 0),
        MinWidth = 14,
        Height = 14,
        Child = new System.Windows.Controls.TextBlock
        {
            Text = count > 9 ? "9+" : count.ToString(),
            Foreground = System.Windows.Media.Brushes.Black,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private static void CopyNotificationText(IslandNotificationItem item, System.Windows.Controls.Button btn)
    {
        try
        {
            string text = !string.IsNullOrWhiteSpace(item.Title) && !string.IsNullOrWhiteSpace(item.Body)
                ? $"{item.Title}\r\n{item.Body}"
                : (!string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Body);
            if (!string.IsNullOrWhiteSpace(text))
            {
                System.Windows.Clipboard.SetText(text);
                btn.Content = "已复制 ✓";
            }
        }
        catch { }
    }

    private void UpdateQueueBadges()
    {
        int count = _notifQueue.Count;
        bool show = _isShowingCenterNotification && count > 0;
        string text = $"+{count}";
        NotifQueueBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NotifQueueText.Text = text;
        NotifCompactQueueBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NotifCompactQueueText.Text = text;
        BtnNotifNext.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RestartCenterNotificationTimer()
    {
        _notifDismissTimer.Stop();
        if (_settings.NotificationPersistent) return;
        double seconds = Math.Clamp(_settings.NotificationDurationSeconds, 2.0, 15.0);
        _notifDismissTimer.Interval = TimeSpan.FromSeconds(seconds);
        _notifDismissTimer.Start();
    }

    private void NotifDismissTimer_Tick(object? sender, EventArgs e)
    {
        _notifDismissTimer.Stop();
        DismissCenterNotification();
    }

    private bool UseBeamSplitAnimation =>
        string.Equals(_settings.StandaloneNotificationAnimation, "BeamSplit", StringComparison.OrdinalIgnoreCase);

    private void StopAndResetBeamAnimation(bool clearClip = true)
    {
        _beamAnimGeneration++;
        if (_activeBeamStoryboard is not null)
        {
            _activeBeamStoryboard.Stop(this);
            _activeBeamStoryboard = null;
        }

        _isBeamAnimating = false;
        _isBeamDismissing = false;

        // 默认消失回弹动画的残留状态一并复位
        MainIslandGroup.BeginAnimation(OpacityProperty, null);
        MainIslandGroup.Opacity = 1;
        CapsuleJellyScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CapsuleJellyScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CapsuleJellyScale.ScaleX = 1;
        CapsuleJellyScale.ScaleY = 1;
        DropSlide.BeginAnimation(TranslateTransform.YProperty, null);
        DropSlide.Y = 0;

        BeamOverlayHost.Visibility = Visibility.Collapsed;
        BeamCenterLine.BeginAnimation(OpacityProperty, null);
        BeamCenterLine.Opacity = 0;
        BeamCenterScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        BeamCenterScale.ScaleX = 0;

        BeamLineLeft.BeginAnimation(OpacityProperty, null);
        BeamLineLeft.Opacity = 0;
        BeamLeftTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        BeamLeftTranslate.X = 0;

        BeamLineRight.BeginAnimation(OpacityProperty, null);
        BeamLineRight.Opacity = 0;
        BeamRightTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        BeamRightTranslate.X = 0;

        LeftFillet.BeginAnimation(OpacityProperty, null);
        RightFillet.BeginAnimation(OpacityProperty, null);
        Capsule.BeginAnimation(OpacityProperty, null);
        Capsule.Opacity = 1;
        NotificationContentRoot.BeginAnimation(OpacityProperty, null);
        NotificationContentRoot.Opacity = 1;
        if (NotifCompactIconBox.RenderTransform is TranslateTransform it1)
        {
            it1.BeginAnimation(TranslateTransform.XProperty, null);
            it1.X = 0;
        }
        if (NotifCompactText.RenderTransform is TranslateTransform tt1)
        {
            tt1.BeginAnimation(TranslateTransform.XProperty, null);
            tt1.X = 0;
        }
        NotifCompactText.BeginAnimation(OpacityProperty, null);
        NotifCompactText.Opacity = 1;
        if (clearClip)
        {
            if (Capsule.Clip is RectangleGeometry rg)
            {
                rg.BeginAnimation(RectangleGeometry.RectProperty, null);
            }
            Capsule.Clip = null;
            LeftFillet.Opacity = 1;
            RightFillet.Opacity = 1;
        }
    }

    private void PlayBeamSplitIn()
    {
        int gen = ++_beamAnimGeneration;
        _isBeamAnimating = true;
        _isBeamDismissing = false;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (gen != _beamAnimGeneration || !_isShowingCenterNotification) return;

            Capsule.UpdateLayout();
            double fullW = Capsule.ActualWidth > 1 ? Capsule.ActualWidth : 220;
            double fullH = Capsule.ActualHeight > 1 ? Capsule.ActualHeight : 44;
            double halfW = fullW / 2.0;

            double totalMs = Math.Clamp(GetLiquidSplitDurationMs(), 240, 900);
            double linePhaseMs = Math.Round(totalMs * 0.28);
            double splitPhaseMs = Math.Round(totalMs * 0.72);

            var clipRect = new RectangleGeometry(new Rect(halfW, 0, 0, fullH));
            Capsule.Clip = clipRect;
            Capsule.Opacity = 0;
            NotificationContentRoot.Opacity = 0;
            LeftFillet.Opacity = 0;
            RightFillet.Opacity = 0;

            var iconSlide = new TranslateTransform(-12, 0);
            var textSlide = new TranslateTransform(-20, 0);
            NotifCompactIconBox.RenderTransform = iconSlide;
            NotifCompactText.RenderTransform = textSlide;
            NotifCompactText.Opacity = 0;

            BeamOverlayHost.Visibility = Visibility.Visible;
            BeamCenterScale.ScaleX = 0;
            BeamCenterLine.Opacity = 0;
            BeamLeftTranslate.X = 0;
            BeamRightTranslate.X = 0;
            BeamLineLeft.Opacity = 0;
            BeamLineRight.Opacity = 0;

            var sb = new Storyboard();

            // 1. 中心细长高亮光束线水平展开
            var centerScaleIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(linePhaseMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(centerScaleIn, BeamCenterScale);
            Storyboard.SetTargetProperty(centerScaleIn, new PropertyPath(ScaleTransform.ScaleXProperty));
            sb.Children.Add(centerScaleIn);

            var centerOpacityIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(80, linePhaseMs * 0.6)));
            Storyboard.SetTarget(centerOpacityIn, BeamCenterLine);
            Storyboard.SetTargetProperty(centerOpacityIn, new PropertyPath(OpacityProperty));
            sb.Children.Add(centerOpacityIn);

            // 2. 中心光束淡出，左右光束裂开推开
            var centerOpacityOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(Math.Max(100, splitPhaseMs * 0.45)))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs)
            };
            Storyboard.SetTarget(centerOpacityOut, BeamCenterLine);
            Storyboard.SetTargetProperty(centerOpacityOut, new PropertyPath(OpacityProperty));
            sb.Children.Add(centerOpacityOut);

            var splitEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var leftX = new DoubleAnimation(0, -halfW, TimeSpan.FromMilliseconds(splitPhaseMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs),
                EasingFunction = splitEase
            };
            Storyboard.SetTarget(leftX, BeamLeftTranslate);
            Storyboard.SetTargetProperty(leftX, new PropertyPath(TranslateTransform.XProperty));
            sb.Children.Add(leftX);

            var rightX = new DoubleAnimation(0, halfW, TimeSpan.FromMilliseconds(splitPhaseMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs),
                EasingFunction = splitEase
            };
            Storyboard.SetTarget(rightX, BeamRightTranslate);
            Storyboard.SetTargetProperty(rightX, new PropertyPath(TranslateTransform.XProperty));
            sb.Children.Add(rightX);

            var sideAlpha = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs)
            };
            sideAlpha.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            sideAlpha.KeyFrames.Add(new LinearDoubleKeyFrame(0.85, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(splitPhaseMs * 0.65))));
            sideAlpha.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(splitPhaseMs))));
            Storyboard.SetTarget(sideAlpha, BeamLineLeft);
            Storyboard.SetTargetProperty(sideAlpha, new PropertyPath(OpacityProperty));
            sb.Children.Add(sideAlpha);

            var sideAlphaR = sideAlpha.Clone();
            Storyboard.SetTarget(sideAlphaR, BeamLineRight);
            Storyboard.SetTargetProperty(sideAlphaR, new PropertyPath(OpacityProperty));
            sb.Children.Add(sideAlphaR);

            // 3. 壳体在裂开瞬间才可见，并中心对称向外推开裁剪（不压扁文字）
            var capsuleShow = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs)
            };
            capsuleShow.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            Storyboard.SetTarget(capsuleShow, Capsule);
            Storyboard.SetTargetProperty(capsuleShow, new PropertyPath(OpacityProperty));
            sb.Children.Add(capsuleShow);

            var contentFadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(100, splitPhaseMs * 0.65)))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs + splitPhaseMs * 0.12),
                EasingFunction = splitEase
            };
            Storyboard.SetTarget(contentFadeIn, NotificationContentRoot);
            Storyboard.SetTargetProperty(contentFadeIn, new PropertyPath(OpacityProperty));
            sb.Children.Add(contentFadeIn);

            var iconPush = new DoubleAnimation(-12.0, 0.0, TimeSpan.FromMilliseconds(splitPhaseMs * 0.85))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs),
                EasingFunction = splitEase
            };
            Storyboard.SetTarget(iconPush, iconSlide);
            Storyboard.SetTargetProperty(iconPush, new PropertyPath(TranslateTransform.XProperty));
            sb.Children.Add(iconPush);

            var textPush = new DoubleAnimation(-20.0, 0.0, TimeSpan.FromMilliseconds(splitPhaseMs * 0.9))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs + splitPhaseMs * 0.08),
                EasingFunction = splitEase
            };
            Storyboard.SetTarget(textPush, textSlide);
            Storyboard.SetTargetProperty(textPush, new PropertyPath(TranslateTransform.XProperty));
            sb.Children.Add(textPush);

            var textFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(90, splitPhaseMs * 0.6)))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs + splitPhaseMs * 0.16),
                EasingFunction = splitEase
            };
            Storyboard.SetTarget(textFade, NotifCompactText);
            Storyboard.SetTargetProperty(textFade, new PropertyPath(OpacityProperty));
            sb.Children.Add(textFade);

            var clipAnim = new RectAnimation(
                new Rect(halfW, 0, 0, fullH),
                new Rect(0, 0, fullW, fullH),
                TimeSpan.FromMilliseconds(splitPhaseMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs),
                EasingFunction = splitEase
            };
            Storyboard.SetTarget(clipAnim, clipRect);
            Storyboard.SetTargetProperty(clipAnim, new PropertyPath(RectangleGeometry.RectProperty));
            sb.Children.Add(clipAnim);

            // 4. 顶部耳翼后半段淡入
            var filletInL = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(90, splitPhaseMs * 0.45)))
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs + splitPhaseMs * 0.55)
            };
            Storyboard.SetTarget(filletInL, LeftFillet);
            Storyboard.SetTargetProperty(filletInL, new PropertyPath(OpacityProperty));
            sb.Children.Add(filletInL);

            var filletInR = filletInL.Clone();
            Storyboard.SetTarget(filletInR, RightFillet);
            Storyboard.SetTargetProperty(filletInR, new PropertyPath(OpacityProperty));
            sb.Children.Add(filletInR);

            // 5. 展开尾段保留轻微果冻起步回弹感（复用通用果冻弹性）
            var (amp, _, _, _) = GetJellyParams();
            var jellyX = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs)
            };
            jellyX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 - amp * 0.45, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            jellyX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 + amp * 0.35, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(splitPhaseMs * 0.72)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            jellyX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(splitPhaseMs)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            Storyboard.SetTarget(jellyX, CapsuleJellyScale);
            Storyboard.SetTargetProperty(jellyX, new PropertyPath(ScaleTransform.ScaleXProperty));
            sb.Children.Add(jellyX);

            var jellyY = new DoubleAnimationUsingKeyFrames
            {
                BeginTime = TimeSpan.FromMilliseconds(linePhaseMs)
            };
            jellyY.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 - amp * 0.35, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            jellyY.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 + amp * 0.25, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(splitPhaseMs * 0.72)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            jellyY.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(splitPhaseMs)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
            Storyboard.SetTarget(jellyY, CapsuleJellyScale);
            Storyboard.SetTargetProperty(jellyY, new PropertyPath(ScaleTransform.ScaleYProperty));
            sb.Children.Add(jellyY);

            sb.Completed += (_, _) =>
            {
                if (gen != _beamAnimGeneration) return;
                StopAndResetBeamAnimation(clearClip: true);
            };

            _activeBeamStoryboard = sb;
            sb.Begin(this, true);
        });
    }

    private void PlayBeamSplitOut()
    {
        StopAndResetBeamAnimation(clearClip: false);
        int gen = ++_beamAnimGeneration;
        _isBeamAnimating = true;
        _isBeamDismissing = true;

        Capsule.UpdateLayout();
        double fullW = Capsule.ActualWidth > 1 ? Capsule.ActualWidth : 220;
        double fullH = Capsule.ActualHeight > 1 ? Capsule.ActualHeight : 44;
        double halfW = fullW / 2.0;

        double totalMs = Math.Clamp(GetLiquidSplitDurationMs(), 240, 900);
        double closePhaseMs = Math.Round(totalMs * 0.65);
        double fadePhaseMs = Math.Round(totalMs * 0.35);

        var clipRect = new RectangleGeometry(new Rect(0, 0, fullW, fullH));
        Capsule.Clip = clipRect;
        BeamOverlayHost.Visibility = Visibility.Visible;
        BeamCenterLine.Opacity = 0;
        BeamCenterScale.ScaleX = 1.0;
        BeamLeftTranslate.X = -halfW;
        BeamRightTranslate.X = halfW;
        BeamLineLeft.Opacity = 0;
        BeamLineRight.Opacity = 0;

        var iconSlideOut = new TranslateTransform(0, 0);
        var textSlideOut = new TranslateTransform(0, 0);
        NotifCompactIconBox.RenderTransform = iconSlideOut;
        NotifCompactText.RenderTransform = textSlideOut;

        var sb = new Storyboard();
        var closeEase = new CubicEase { EasingMode = EasingMode.EaseIn };

        // 0. 右侧文本先向内平推并淡出，左侧图标随后向中心靠拢（同壳体不切模板）
        var textRetract = new DoubleAnimation(0.0, -18.0, TimeSpan.FromMilliseconds(Math.Max(90, closePhaseMs * 0.65)))
        {
            EasingFunction = closeEase
        };
        Storyboard.SetTarget(textRetract, textSlideOut);
        Storyboard.SetTargetProperty(textRetract, new PropertyPath(TranslateTransform.XProperty));
        sb.Children.Add(textRetract);

        var textFadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(Math.Max(80, closePhaseMs * 0.55)));
        Storyboard.SetTarget(textFadeOut, NotifCompactText);
        Storyboard.SetTargetProperty(textFadeOut, new PropertyPath(OpacityProperty));
        sb.Children.Add(textFadeOut);

        var iconRetract = new DoubleAnimation(0.0, 10.0, TimeSpan.FromMilliseconds(closePhaseMs))
        {
            EasingFunction = closeEase
        };
        Storyboard.SetTarget(iconRetract, iconSlideOut);
        Storyboard.SetTargetProperty(iconRetract, new PropertyPath(TranslateTransform.XProperty));
        sb.Children.Add(iconRetract);

        var contentFadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(Math.Max(80, closePhaseMs * 0.45)))
        {
            BeginTime = TimeSpan.FromMilliseconds(closePhaseMs * 0.55)
        };
        Storyboard.SetTarget(contentFadeOut, NotificationContentRoot);
        Storyboard.SetTargetProperty(contentFadeOut, new PropertyPath(OpacityProperty));
        sb.Children.Add(contentFadeOut);

        // 1. 顶部耳翼先淡出
        var filletOutL = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(Math.Max(80, closePhaseMs * 0.4)));
        Storyboard.SetTarget(filletOutL, LeftFillet);
        Storyboard.SetTargetProperty(filletOutL, new PropertyPath(OpacityProperty));
        sb.Children.Add(filletOutL);

        var filletOutR = filletOutL.Clone();
        Storyboard.SetTarget(filletOutR, RightFillet);
        Storyboard.SetTargetProperty(filletOutR, new PropertyPath(OpacityProperty));
        sb.Children.Add(filletOutR);

        // 2. 胶囊与内容向中心裁剪收缩
        var clipClose = new RectAnimation(
            new Rect(0, 0, fullW, fullH),
            new Rect(halfW, 0, 0, fullH),
            TimeSpan.FromMilliseconds(closePhaseMs))
        {
            EasingFunction = closeEase
        };
        Storyboard.SetTarget(clipClose, clipRect);
        Storyboard.SetTargetProperty(clipClose, new PropertyPath(RectangleGeometry.RectProperty));
        sb.Children.Add(clipClose);

        // 3. 左右光束向中心靠拢
        var leftIn = new DoubleAnimation(-halfW, 0, TimeSpan.FromMilliseconds(closePhaseMs))
        {
            EasingFunction = closeEase
        };
        Storyboard.SetTarget(leftIn, BeamLeftTranslate);
        Storyboard.SetTargetProperty(leftIn, new PropertyPath(TranslateTransform.XProperty));
        sb.Children.Add(leftIn);

        var rightIn = new DoubleAnimation(halfW, 0, TimeSpan.FromMilliseconds(closePhaseMs))
        {
            EasingFunction = closeEase
        };
        Storyboard.SetTarget(rightIn, BeamRightTranslate);
        Storyboard.SetTargetProperty(rightIn, new PropertyPath(TranslateTransform.XProperty));
        sb.Children.Add(rightIn);

        var sideAlphaL = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(Math.Max(80, closePhaseMs * 0.5)));
        Storyboard.SetTarget(sideAlphaL, BeamLineLeft);
        Storyboard.SetTargetProperty(sideAlphaL, new PropertyPath(OpacityProperty));
        sb.Children.Add(sideAlphaL);

        var sideAlphaR = sideAlphaL.Clone();
        Storyboard.SetTarget(sideAlphaR, BeamLineRight);
        Storyboard.SetTargetProperty(sideAlphaR, new PropertyPath(OpacityProperty));
        sb.Children.Add(sideAlphaR);

        // 4. 回归成中心细长光束线并收束衰减消散
        var sideHideL = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(50))
        {
            BeginTime = TimeSpan.FromMilliseconds(closePhaseMs)
        };
        Storyboard.SetTarget(sideHideL, BeamLineLeft);
        Storyboard.SetTargetProperty(sideHideL, new PropertyPath(OpacityProperty));
        sb.Children.Add(sideHideL);

        var sideHideR = sideHideL.Clone();
        Storyboard.SetTarget(sideHideR, BeamLineRight);
        Storyboard.SetTargetProperty(sideHideR, new PropertyPath(OpacityProperty));
        sb.Children.Add(sideHideR);

        var centerShow = new DoubleAnimationUsingKeyFrames
        {
            BeginTime = TimeSpan.FromMilliseconds(closePhaseMs)
        };
        centerShow.KeyFrames.Add(new DiscreteDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        centerShow.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(fadePhaseMs))));
        Storyboard.SetTarget(centerShow, BeamCenterLine);
        Storyboard.SetTargetProperty(centerShow, new PropertyPath(OpacityProperty));
        sb.Children.Add(centerShow);

        var centerShrink = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(fadePhaseMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(closePhaseMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(centerShrink, BeamCenterScale);
        Storyboard.SetTargetProperty(centerShrink, new PropertyPath(ScaleTransform.ScaleXProperty));
        sb.Children.Add(centerShrink);

        sb.Completed += (_, _) =>
        {
            if (gen != _beamAnimGeneration) return;
            StopAndResetBeamAnimation(clearClip: true);
            FinalizeDismissCenterNotification();
        };

        _activeBeamStoryboard = sb;
        sb.Begin(this, true);
    }

    private void DismissCenterNotification()
    {
        _notifDismissTimer.Stop();
        _centerPeekTimer?.Stop();
        _centerNotifPeeking = false;
        _notifTimerPaused = false;

        if (_notifQueue.Count > 0)
        {
            var next = _notifQueue.Dequeue();
            ShowCenterNotificationInternal(next);
            return;
        }

        if (_isShowingCenterNotification && !_isBeamDismissing)
        {
            if (UseBeamSplitAnimation)
            {
                PlayBeamSplitOut();
                return;
            }
            if (MainIslandGroup.Visibility == Visibility.Visible)
            {
                PlayDefaultDismissBounce();
                return;
            }
        }

        FinalizeDismissCenterNotification();
    }

    /// <summary>默认弹出模式的收回动画：左右两侧向中间收拢成一点/细线后消失，带轻微果冻回弹。</summary>
    private void PlayDefaultDismissBounce()
    {
        StopAndResetBeamAnimation(clearClip: true);
        int gen = ++_beamAnimGeneration;
        _isBeamAnimating = true;
        _isBeamDismissing = true;

        Capsule.UpdateLayout();
        double fullW = Capsule.ActualWidth > 1 ? Capsule.ActualWidth : 220;
        double fullH = Capsule.ActualHeight > 1 ? Capsule.ActualHeight : 44;
        double halfW = fullW / 2.0;

        var (amp, _, _, _) = GetJellyParams();
        double totalMs = Math.Clamp(GetLiquidSplitDurationMs(), 240, 900);
        double anticipateMs = Math.Round(totalMs * 0.18);
        double convergeMs = Math.Round(totalMs * 0.64);
        double vanishMs = Math.Max(60, totalMs - anticipateMs - convergeMs);

        var clipRect = new RectangleGeometry(new Rect(0, 0, fullW, fullH));
        Capsule.Clip = clipRect;

        var sb = new Storyboard();

        // 1. 顶部耳翼先淡出
        var filletOutL = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(Math.Max(70, totalMs * 0.28)));
        Storyboard.SetTarget(filletOutL, LeftFillet);
        Storyboard.SetTargetProperty(filletOutL, new PropertyPath(OpacityProperty));
        sb.Children.Add(filletOutL);

        var filletOutR = filletOutL.Clone();
        Storyboard.SetTarget(filletOutR, RightFillet);
        Storyboard.SetTargetProperty(filletOutR, new PropertyPath(OpacityProperty));
        sb.Children.Add(filletOutR);

        // 2. 胶囊左右两侧向中心对称收拢成一条极窄细线/一点（内容随壳体收进遮罩）
        var clipClose = new RectAnimation(
            new Rect(0, 0, fullW, fullH),
            new Rect(Math.Max(0, halfW - 1.5), 0, 3.0, fullH),
            TimeSpan.FromMilliseconds(convergeMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(anticipateMs),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseIn, Amplitude = 0.22 + amp * 0.9 }
        };
        Storyboard.SetTarget(clipClose, clipRect);
        Storyboard.SetTargetProperty(clipClose, new PropertyPath(RectangleGeometry.RectProperty));
        sb.Children.Add(clipClose);

        // 内容随收拢稍微淡出，避免文字被硬切太生硬
        var contentFade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(Math.Max(80, convergeMs * 0.72)))
        {
            BeginTime = TimeSpan.FromMilliseconds(anticipateMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(contentFade, NotificationContentRoot);
        Storyboard.SetTargetProperty(contentFade, new PropertyPath(OpacityProperty));
        sb.Children.Add(contentFade);

        // 3. 轻微果冻弹性：蓄力微扩 -> 向中间收紧 -> 中心点轻微回弹压扁后消失
        var sx = new DoubleAnimationUsingKeyFrames();
        sx.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        sx.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 + amp * 0.38, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(anticipateMs)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        sx.KeyFrames.Add(new EasingDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(anticipateMs + convergeMs)),
            new CubicEase { EasingMode = EasingMode.EaseIn }));
        sx.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(totalMs)),
            new CubicEase { EasingMode = EasingMode.EaseIn }));
        Storyboard.SetTarget(sx, CapsuleJellyScale);
        Storyboard.SetTargetProperty(sx, new PropertyPath(ScaleTransform.ScaleXProperty));
        sb.Children.Add(sx);

        var sy = new DoubleAnimationUsingKeyFrames();
        sy.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        sy.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 - amp * 0.32, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(anticipateMs)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        sy.KeyFrames.Add(new EasingDoubleKeyFrame(1.0 + amp * 0.25, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(anticipateMs + convergeMs * 0.85)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        sy.KeyFrames.Add(new EasingDoubleKeyFrame(0.2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(totalMs)),
            new CubicEase { EasingMode = EasingMode.EaseIn }));
        Storyboard.SetTarget(sy, CapsuleJellyScale);
        Storyboard.SetTargetProperty(sy, new PropertyPath(ScaleTransform.ScaleYProperty));
        sb.Children.Add(sy);

        // 4. 结尾淡出成 0，不留黑块或残影
        var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(vanishMs + 40))
        {
            BeginTime = TimeSpan.FromMilliseconds(Math.Max(0, anticipateMs + convergeMs - 40)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Storyboard.SetTarget(fade, MainIslandGroup);
        Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        sb.Children.Add(fade);

        sb.Completed += (_, _) =>
        {
            if (gen != _beamAnimGeneration) return;
            StopAndResetBeamAnimation(clearClip: true);
            FinalizeDismissCenterNotification();
        };

        _activeBeamStoryboard = sb;
        sb.Begin(this, true);
    }

    private void FinalizeDismissCenterNotification()
    {
        StopAndResetBeamAnimation(clearClip: true);
        _isShowingCenterNotification = false;
        _isNotifHovered = false;
        _activeNotification = null;
        CenterNotifSlot.Visibility = Visibility.Collapsed;
        NotificationCardPanel.Visibility = Visibility.Collapsed;
        NotificationCompactPanel.Visibility = Visibility.Collapsed;
        LyricsContentGrid.Visibility = Visibility.Visible;
        UpdateQueueBadges();
        ApplyCapsuleChrome();
        ScheduleReposition();
        UpdateVisibilityState();
        UpdateAlbumSpinState();
        if (_settings.EnableLiquidSplitAnimation && !UseBeamSplitAnimation)
        {
            PlayMainCapsuleJellyReaction(0.45);
        }
    }

    private void HoverTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible) return;

        bool ctrl = Win32Helper.IsCtrlKeyDown();
        if (ctrl != _isCtrlHeld)
        {
            _isCtrlHeld = ctrl;
            ApplyCapsuleChrome();
            RefreshAllSplitSlots();
            UpdateVisibilityState();
        }

        bool over = Win32Helper.IsCursorOverWindow(this, marginDip: 6.0);
        if (over != _isCursorOver)
        {
            _isCursorOver = over;

            if (_isShowingCenterNotification && (_settings.NotificationPauseOnHover || IsHoverExpandStyle()))
            {
                if (over)
                {
                    _notifDismissTimer.Stop();
                    _notifTimerPaused = true;
                }
                else if (_notifTimerPaused)
                {
                    _notifTimerPaused = false;
                    RestartCenterNotificationTimer();
                }
            }

            UpdateVisibilityState();
        }

        if (_isShowingCenterNotification && _activeNotification is not null)
        {
            bool rawOver = Capsule.IsMouseOver || (_isNotifHovered && over);
            long nowTicks = Environment.TickCount64;
            if (rawOver != _hoverCandidate)
            {
                IslandTrace.Log($"hover raw {_hoverCandidate} -> {rawOver} capsuleOver={Capsule.IsMouseOver} winOver={over} applied={_isNotifHovered}");
                _hoverCandidate = rawOver;
                _hoverCandidateSince = nowTicks;
            }
            // 防抖：移入需稳定 60ms，移出需稳定 250ms（且展开后至少驻留 150ms）
            int need = rawOver ? IslandMotion.HoverEnterDebounceMs : IslandMotion.HoverLeaveGraceMs;
            bool notifOver = _isNotifHovered;
            if (rawOver != _isNotifHovered && nowTicks - _hoverCandidateSince >= need &&
                (rawOver || nowTicks - _hoverExpandedTicks >= IslandMotion.MinExpandedDwellMs))
            {
                notifOver = rawOver;
                if (notifOver) _hoverExpandedTicks = nowTicks;
            }
            if (notifOver != _isNotifHovered)
            {
                IslandTrace.Log($"hover APPLIED {_isNotifHovered} -> {notifOver} style={_settings.NotificationStyle} capsule={Capsule.ActualWidth:F0}x{Capsule.ActualHeight:F0}");
                _isNotifHovered = notifOver;
                if (IsHoverExpandStyle())
                {
                    ApplyCenterNotificationContent(_activeNotification);
                    ApplyCapsuleChrome();
                    ScheduleReposition();
                    var (amp, _, _, _) = GetJellyParams();
                    if (notifOver)
                    {
                        PlayJellySpring(CapsuleJellyScale, 1.0 - amp * 1.15, 1.0 - amp * 2.0, 1.0);
                        var expandFade = new DoubleAnimation(0.4, 1.0, TimeSpan.FromMilliseconds(200))
                        {
                            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                        };
                        NotificationCardPanel.BeginAnimation(OpacityProperty, expandFade);
                    }
                    else
                    {
                        // 移出：不再弹跳
                        CapsuleJellyScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        CapsuleJellyScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    }
                }
            }
        }
    }

    private bool IsHoverExpandStyle() =>
        !string.Equals(_settings.NotificationStyle, "Card", StringComparison.OrdinalIgnoreCase);

    private void UpdateVisibilityState()
    {
        bool shouldHide;
        if (HasAnyNotification)
        {
            bool anySlotHovered = _splitSlots.Any(s => s.IsHovered);
            bool keepVisibleOnHover = _settings.NotificationPauseOnHover || IsHoverExpandStyle() || _splitSlots.Count > 0 || anySlotHovered;
            bool hideByHover = !_isCtrlHeld && _settings.IslandLocked &&
                               _settings.IslandHideOnHover && !keepVisibleOnHover &&
                               _isCursorOver;
            shouldHide = hideByHover;
        }
        else if (!_settings.EnableLyrics)
        {
            shouldHide = true;
        }
        else
        {
            bool hideByPause = _settings.IslandLocked && _settings.IslandHideWhenPaused && !_isPlaying;
            bool hideByHover = !_isCtrlHeld && _settings.IslandLocked && _settings.IslandHideOnHover && _isCursorOver;
            shouldHide = hideByPause || hideByHover;
        }

        if (_isVisuallyHidden == shouldHide) return;
        _isVisuallyHidden = shouldHide;

        Win32Helper.ApplyOverlayWindowStyles(this, clickThrough: shouldHide, noActivate: true);
        if (shouldHide)
        {
            ControlsPanel.Visibility = Visibility.Collapsed;
        }

        var duration = TimeSpan.FromMilliseconds(shouldHide ? 180 : 240);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var fadeAnim = new DoubleAnimation(shouldHide ? 0.0 : 1.0, duration)
        {
            EasingFunction = ease
        };
        DropRoot.BeginAnimation(OpacityProperty, fadeAnim);

        // Liquid drop retract/emerge slide animation when fused to top edge
        double targetY = (_settings.IslandTopDropMode && shouldHide) ? -18.0 : 0.0;
        var slideAnim = new DoubleAnimation(targetY, duration)
        {
            EasingFunction = ease
        };
        DropSlide.BeginAnimation(TranslateTransform.YProperty, slideAnim);
        UpdateAlbumSpinState();
    }

    private double _lastTraceCapsuleX = double.NaN, _lastTraceCapsuleY = double.NaN;

    /// <summary>记录主歌词胶囊的屏幕坐标（设备像素）与窗口位置/尺寸，用于排查“胶囊跳位”。</summary>
    private void TraceCapsulePos(string tag, bool onlyIfMoved = false)
    {
        try
        {
            if (!IsLoaded || MainIslandGroup.Visibility != Visibility.Visible) return;
            var tl = MainIslandGroup.PointToScreen(new System.Windows.Point(0, 0));
            if (onlyIfMoved && Math.Abs(tl.X - _lastTraceCapsuleX) < 0.5 && Math.Abs(tl.Y - _lastTraceCapsuleY) < 0.5) return;
            _lastTraceCapsuleX = tl.X; _lastTraceCapsuleY = tl.Y;
            IslandTrace.Log($"CAPSULE[{tag}] screen=({tl.X:F1},{tl.Y:F1}) mainW={MainIslandGroup.ActualWidth:F1} leftHostW={LeftSplitHost.ActualWidth:F1} rightHostW={RightSplitHost.ActualWidth:F1} win=({Left:F1},{Top:F1}) {ActualWidth:F0}x{ActualHeight:F0} slots={_splitSlots.Count} scale={CapsuleScale.ScaleX:F3} jelly=({CapsuleJellyScale.ScaleX:F3},{CapsuleJellyScale.ScaleY:F3}) center={_isShowingCenterNotification}");
        }
        catch { }
    }

    private const int WM_WINDOWPOSCHANGING = 0x0046;
    private const int SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy, flags;
    }

    private bool _isDragging;

    /// <summary>
    /// 原子化“改尺寸+改位置”：SizeToContent 缩放窗口时，在同一条 SetWindowPos 里直接改写 x，
    /// 避免窗口先变宽、下一帧才居中导致歌词胶囊短暂跳位（日志里见过 902→1467 的瞬态）。
    /// </summary>
    private IntPtr WindowPosHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_WINDOWPOSCHANGING || _isDragging) return IntPtr.Zero;
        try
        {
            var wp = System.Runtime.InteropServices.Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((wp.flags & SWP_NOSIZE) != 0 || wp.cx <= 0) return IntPtr.Zero;
            if (MainIslandGroup.Visibility != Visibility.Visible) return IntPtr.Zero;

            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double widthDip = wp.cx / dpi;
            double screenWidth = SystemParameters.PrimaryScreenWidth;
            double targetLeft;
            if (_splitSlots.Count > 0)
            {
                double scale = double.IsFinite(CapsuleScale.ScaleX) && CapsuleScale.ScaleX > 0 ? CapsuleScale.ScaleX : 1.0;
                double mainW = MainIslandGroup.DesiredSize.Width * scale;
                double leftW = LeftSplitHost.DesiredSize.Width * scale;
                targetLeft = (screenWidth - mainW) / 2.0 + _settings.IslandHorizontalOffset - leftW;
            }
            else
            {
                targetLeft = (screenWidth - widthDip) / 2.0 + _settings.IslandHorizontalOffset;
            }

            targetLeft = Math.Clamp(targetLeft, 0, Math.Max(0, screenWidth - widthDip));
            if (!double.IsFinite(targetLeft)) return IntPtr.Zero;

            int newX = (int)Math.Round(targetLeft * dpi);
            IslandTrace.Log($"WindowPosHook x {wp.x / dpi:F1} -> {newX / dpi:F1} (cx={widthDip:F0}, slots={_splitSlots.Count})");
            wp.x = newX;
            if ((wp.flags & SWP_NOMOVE) != 0)
            {
                // WPF 的 SizeToContent 调整尺寸时带 NOMOVE：取消它并补上当前 y，让位置与尺寸在同一次调用里生效
                wp.flags &= ~SWP_NOMOVE;
                wp.y = (int)Math.Round(Top * dpi);
            }
            System.Runtime.InteropServices.Marshal.StructureToPtr(wp, lParam, false);
        }
        catch { }
        return IntPtr.Zero;
    }

    public void RepositionCentered()
    {
        TraceCapsulePos("reposition-before");
        var screenWidth = SystemParameters.PrimaryScreenWidth;
        var screenHeight = SystemParameters.PrimaryScreenHeight;
        double actualW = double.IsFinite(ActualWidth) && ActualWidth > 0 ? ActualWidth : 0;
        double actualH = double.IsFinite(ActualHeight) && ActualHeight > 0 ? ActualHeight : 0;

        double targetLeft;
        if (_splitSlots.Count > 0 && MainIslandGroup.Visibility == Visibility.Visible)
        {
            double scale = double.IsFinite(CapsuleScale.ScaleX) && CapsuleScale.ScaleX > 0 ? CapsuleScale.ScaleX : 1.0;
            double mainW = (double.IsFinite(MainIslandGroup.ActualWidth) ? MainIslandGroup.ActualWidth : 0) * scale;
            double leftW = (double.IsFinite(LeftSplitHost.ActualWidth) ? LeftSplitHost.ActualWidth : 0) * scale;
            double mainLeft = (screenWidth - mainW) / 2.0 + _settings.IslandHorizontalOffset;
            targetLeft = mainLeft - leftW;
        }
        else
        {
            targetLeft = (screenWidth - actualW) / 2.0 + _settings.IslandHorizontalOffset;
        }

        double maxLeft = Math.Max(0, screenWidth - actualW);
        double maxTop = Math.Max(0, screenHeight - actualH);
        Left = Math.Clamp(double.IsFinite(targetLeft) ? targetLeft : 0, 0, maxLeft);
        Top = _settings.IslandTopDropMode
            ? 0.0
            : Math.Clamp(double.IsFinite(_settings.IslandTopOffset) ? _settings.IslandTopOffset : 0, 0, maxTop);
        IslandTrace.Log($"Reposition target={targetLeft:F1} -> Left={Left:F1} (actualW={actualW:F0})");
        TraceCapsulePos("reposition-after");
    }

    public void UpdateTrack(TrackInfo? track)
    {
        BitmapImage? bmp = ImageHelper.DecodeThumbnail(track?.ThumbnailBytes, 64);
        AlbumImage.Source = bmp;
        FallbackAppIcon.Visibility = bmp is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateAlbumSpinState();
    }

    public void UpdatePlaybackState(bool isPlaying)
    {
        bool prev = _isPlaying;
        _isPlaying = isPlaying;
        _lastPlaybackStateUtc = DateTime.UtcNow;
        PlayPauseBtn.Content = isPlaying ? "⏸" : "▶";

        if (prev == isPlaying)
            return;

        IslandTrace.Log(
            $"PLAYBACK_STATE isPlaying={prev}->{isPlaying} ts={_lastPlaybackStateUtc:HH:mm:ss.fff} " +
            $"splitSlots={_splitSlots.Count} centerNotif={_isShowingCenterNotification}");

        // 暂停瞬间若无音乐主胶囊，清空粘连桥避免残影，但让已有分裂槽位按自身生命周期自然收尾
        if (!isPlaying && _splitSlots.Count > 0)
        {
            LiquidBridgeCanvas.Children.Clear();
        }

        // 音乐开始播放时若独立通知光束动画正在进行，立即安全取消并清理，防止卡在半透明光线
        if (isPlaying && (_isBeamAnimating || _isBeamDismissing))
        {
            StopAndResetBeamAnimation(clearClip: true);
            if (_isShowingCenterNotification)
            {
                FinalizeDismissCenterNotification();
            }
        }

        ApplyCapsuleChrome();
        ScheduleReposition();
        UpdateVisibilityState();
        UpdateAlbumSpinState();
        if (isPlaying && _settings.EnableLiquidSplitAnimation)
        {
            PlayMainCapsuleJellyReaction(0.45);
        }
    }

    public void UpdateLyric(string primary, string? translation, LyricLine? line = null)
    {
        bool lineChanged = !ReferenceEquals(_activeLine, line) || !string.Equals(_lastPrimary, primary, StringComparison.Ordinal);
        if (lineChanged)
        {
            _activeLine = line;
            _lastPrimary = primary;
            _wordRuns = null;

            if (line?.Words is { Count: > 0 })
            {
                _wordRuns = WordHighlightRenderer.BindWords(PrimaryText, line.Words, _theme.IsLight);
            }
            else
            {
                PrimaryText.Inlines.Clear();
                PrimaryText.Text = string.IsNullOrWhiteSpace(primary) ? "♪" : primary;
            }

            var anim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            LyricPanel.BeginAnimation(OpacityProperty, anim);
        }

        if (_settings.ShowTranslation && !string.IsNullOrWhiteSpace(translation))
        {
            TranslationText.Text = translation;
            TranslationText.Visibility = Visibility.Visible;
        }
        else
        {
            TranslationText.Text = string.Empty;
            TranslationText.Visibility = Visibility.Collapsed;
        }
    }

    public void UpdateWordProgress(TimeSpan position)
    {
        if (_wordRuns is not null && _activeLine?.Words is { Count: > 0 })
        {
            WordHighlightRenderer.UpdateProgress(_wordRuns, _activeLine.Words, position, _theme.IsLight);
        }
    }

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isShowingCenterNotification && !_settings.IslandHideOnHover && _settings.IslandLocked && !_isVisuallyHidden)
        {
            ControlsPanel.Visibility = Visibility.Visible;
        }
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ControlsPanel.Visibility = Visibility.Collapsed;
    }

    private void Capsule_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TryHandleDragMove()) return;

        if (_isShowingCenterNotification)
        {
            ActivateAndDismissCenterNotification();
            return;
        }

        if (e.ClickCount == 2 && _settings.IslandLocked && !_settings.IslandHideOnHover)
        {
            FullscreenRequested?.Invoke();
        }
    }

    private bool TryHandleDragMove()
    {
        bool canDrag = !_settings.IslandLocked || Win32Helper.IsCtrlKeyDown();
        if (!canDrag) return false;

        try
        {
            _isDragging = true;
            try
            {
                DragMove();
            }
            finally
            {
                _isDragging = false;
            }
            var screenWidth = SystemParameters.PrimaryScreenWidth;
            if (_splitSlots.Count > 0 && MainIslandGroup.Visibility == Visibility.Visible)
            {
                double scale = CapsuleScale.ScaleX;
                double mainW = MainIslandGroup.ActualWidth * scale;
                double leftW = LeftSplitHost.ActualWidth * scale;
                double mainLeft = Left + leftW;
                _settings.IslandHorizontalOffset = mainLeft - (screenWidth - mainW) / 2.0;
            }
            else
            {
                _settings.IslandHorizontalOffset = Left - (screenWidth - ActualWidth) / 2.0;
            }

            if (_settings.IslandTopDropMode)
            {
                Top = 0.0;
            }
            else
            {
                _settings.IslandTopOffset = Math.Max(0, Top);
            }
            if (_splitSlots.Count > 0)
            {
                RefreshAllSplitSlots();
                ScheduleReposition();
            }
            SettingsChanged?.Invoke();
        }
        catch { }
        return true;
    }

    private void ActivateAndDismissCenterNotification()
    {
        var item = _activeNotification;
        if (item is not null && _settings.NotificationClickToOpen && !item.IsDemo)
        {
            NotificationService.TryActivateSourceApp(item);
        }
        DismissCenterNotification();
    }

    private void Capsule_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isShowingCenterNotification)
        {
            DismissCenterNotification();
            e.Handled = true;
        }
    }

    private void NotifOpen_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateAndDismissCenterNotification();
    }

    private void NotifCopy_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_activeNotification is null) return;
        CopyNotificationText(_activeNotification, BtnNotifCopy);
    }

    private void NotifNext_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissCenterNotification();
    }

    private void NotifDismiss_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        DismissCenterNotification();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke();
    private void Next_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke();
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();
}
