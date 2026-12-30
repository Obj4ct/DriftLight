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
    private bool _isNotifHovered;
    private bool _notifTimerPaused;
    private bool _spinStarted;
    private string _lastPrimary = string.Empty;
    private LyricLine? _activeLine;
    private List<System.Windows.Documents.Run>? _wordRuns;
    private bool _isPlaying;
    private bool _isCursorOver;
    private bool _isCtrlHeld;
    private bool _isVisuallyHidden;
    private bool _isHandlingSlotHover;
    private bool _mitosisLoopActive;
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
        public bool IsClosing { get; set; }
        public bool DrainQueueOnClose { get; set; }
        public bool IsAnimatingMitosis { get; set; }
        public long AnimStartTicks { get; set; }
        public double AnimDurationMs { get; set; }
        public double StartOffsetX { get; set; }

        public IslandNotificationItem CurrentItem => Items[Math.Clamp(ActiveIndex, 0, Items.Count - 1)];
    }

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
            ApplySettings();
            _hoverTimer.Start();
        };

        SizeChanged += (_, _) => RepositionCentered();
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

    private bool ShouldSplitIncomingNotification()
    {
        if (_settings.EnableLyrics && _isPlaying) return true;
        return _isShowingCenterNotification || _splitSlots.Count > 0;
    }

    private bool IsCenterNotificationExpanded()
    {
        if (string.Equals(_settings.NotificationStyle, "Card", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(_settings.NotificationStyle, "Compact", StringComparison.OrdinalIgnoreCase))
            return false;
        return _isNotifHovered;
    }

    private void ApplyCapsuleChrome()
    {
        bool dropMode = _settings.IslandTopDropMode;
        bool notifExpanded = _isShowingCenterNotification && IsCenterNotificationExpanded();
        bool isCenterCardNotif = _isShowingCenterNotification && notifExpanded;

        bool showMainGroup = _isShowingCenterNotification || (_settings.EnableLyrics && _isPlaying) || _splitSlots.Count == 0;
        MainIslandGroup.Visibility = showMainGroup ? Visibility.Visible : Visibility.Collapsed;

        if (isCenterCardNotif)
        {
            Capsule.MinWidth = 300;
            Capsule.MaxWidth = Math.Max(360, Math.Clamp(_settings.IslandMaxWidth, 220, 900));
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
            Capsule.CornerRadius = isCenterCardNotif ? new CornerRadius(0, 0, 26, 26) : new CornerRadius(0, 0, 22, 22);
            Capsule.Padding = isCenterCardNotif ? new Thickness(16, 10, 16, 14) : new Thickness(14, 5, 14, 8);
        }
        else
        {
            LeftFillet.Visibility = Visibility.Collapsed;
            RightFillet.Visibility = Visibility.Collapsed;
            Capsule.Margin = new Thickness(2);
            Capsule.CornerRadius = isCenterCardNotif ? new CornerRadius(24) : new CornerRadius(20);
            Capsule.Padding = isCenterCardNotif ? new Thickness(14, 12, 16, 12) : new Thickness(12, 6, 12, 6);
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

        if (!ShouldSplitIncomingNotification())
        {
            ShowCenterNotificationInternal(item);
            return;
        }

        AddOrGroupSplitNotification(item);
    }

    private void ShowCenterNotificationInternal(IslandNotificationItem item)
    {
        _activeNotification = item;
        _isShowingCenterNotification = true;
        _isNotifHovered = false;
        _notifTimerPaused = false;
        BtnNotifCopy.Content = "复制内容";

        ApplyCenterNotificationContent(item);
        ApplyCapsuleChrome();
        UpdateQueueBadges();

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
            string summary = !string.IsNullOrWhiteSpace(item.Title) && !string.IsNullOrWhiteSpace(item.Body)
                ? $"{item.Title} · {item.Body}"
                : (!string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Body);
            NotifCompactText.Text = string.IsNullOrWhiteSpace(summary) ? item.AppName : summary;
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
        var contentHost = new System.Windows.Controls.ContentControl();
        var border = new System.Windows.Controls.Border
        {
            VerticalAlignment = VerticalAlignment.Top,
            Background = _currentBgBrush,
            BorderBrush = _currentBorderBrush,
            BorderThickness = new Thickness(1),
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
            IsPeeking = string.Equals(_settings.NotificationSplitStyle, "PeekThenBubble", StringComparison.OrdinalIgnoreCase),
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

        if (slot.IsPeeking)
            StartSlotPeekTimer(slot);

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

        bool preferLeft;
        if (string.Equals(_settings.NotificationSide, "Left", StringComparison.OrdinalIgnoreCase))
            preferLeft = true;
        else if (string.Equals(_settings.NotificationSide, "Both", StringComparison.OrdinalIgnoreCase))
            preferLeft = RightSplitHost.Children.Count > LeftSplitHost.Children.Count;
        else
            preferLeft = false;

        // Auto-flip to the opposite side if the preferred side doesn't have enough room on screen
        if (preferLeft && spaceLeft < minComfortableSpace && spaceRight > spaceLeft)
            return false;
        if (!preferLeft && spaceRight < minComfortableSpace && spaceLeft > spaceRight)
            return true;

        return preferLeft;
    }

    private void StartSlotPeekTimer(SplitNotificationSlot slot)
    {
        slot.IsPeeking = true;
        slot.PeekTimer?.Stop();
        slot.PeekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        slot.PeekTimer.Tick += (_, _) =>
        {
            slot.PeekTimer?.Stop();
            slot.IsPeeking = false;
            if (!slot.IsHovered && _splitSlots.Contains(slot))
            {
                RenderSplitSlot(slot);
                RepositionCentered();
            }
        };
        slot.PeekTimer.Start();
    }

    private void RestartSlotDismissTimer(SplitNotificationSlot slot)
    {
        slot.DismissTimer.Stop();
        if (_settings.NotificationPersistent || slot.IsHovered) return;
        double seconds = Math.Clamp(_settings.NotificationDurationSeconds, 2.0, 15.0);
        slot.DismissTimer.Interval = TimeSpan.FromSeconds(seconds);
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
                PlayJellySpring(slot.ScaleTransform, 1.0 - amp * 1.25, 1.0 - amp * 2.15, 1.0);
                var fade = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                slot.ContentHost.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                slot.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                PlayJellySpring(slot.ScaleTransform, 1.0 + amp * 1.05, 1.0 + amp * 0.72, 0.85);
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
        var (_, osc, springiness, baseMs) = GetJellyParams();
        var dur = TimeSpan.FromMilliseconds(Math.Clamp(baseMs * durationMultiplier, 220, 750));
        var ease = new ElasticEase
        {
            EasingMode = EasingMode.EaseOut,
            Oscillations = osc,
            Springiness = springiness
        };

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(startScaleX, 1.0, dur) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(startScaleY, 1.0, dur) { EasingFunction = ease });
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

    private double GetLiquidSplitDurationMs() => _settings.LiquidSplitSpeed?.ToLowerInvariant() switch
    {
        "fast" => 280.0,
        "slow" => 650.0,
        _ => 450.0
    };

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

        double travel = slot.IsLeftSide ? 36.0 : -36.0;
        slot.IsClosing = false;
        slot.IsAnimatingMitosis = true;
        slot.AnimStartTicks = Stopwatch.GetTimestamp();
        slot.AnimDurationMs = GetLiquidSplitDurationMs();
        slot.StartOffsetX = travel;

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

        if (!_settings.EnableLiquidSplitAnimation || slot.IsClosing || slot.IsHovered)
        {
            FinalizeRemoveSplitSlot(slot, drainQueue);
            return;
        }

        // Reverse liquid mitosis: pull back, re-form viscous bridge, absorb into parent
        slot.IsClosing = true;
        slot.DrainQueueOnClose = drainQueue;
        slot.OuterContainer.IsHitTestVisible = false;
        slot.OuterContainer.BeginAnimation(OpacityProperty, null);
        slot.SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        slot.ScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        slot.OuterContainer.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        slot.IsAnimatingMitosis = true;
        slot.AnimStartTicks = Stopwatch.GetTimestamp();
        slot.AnimDurationMs = GetLiquidSplitDurationMs() * 0.78;
        slot.StartOffsetX = slot.IsLeftSide ? 36.0 : -36.0;

        EnsureMitosisLoopRunning();
    }

    private void FinalizeRemoveSplitSlot(SplitNotificationSlot slot, bool drainQueue)
    {
        slot.DismissTimer.Stop();
        slot.PeekTimer?.Stop();
        slot.LeaveGraceTimer?.Stop();
        slot.IsAnimatingMitosis = false;
        double removedLeftW = slot.IsLeftSide
            ? (double.IsFinite(slot.OuterContainer.ActualWidth) ? slot.OuterContainer.ActualWidth : 0) * Math.Max(0.7, CapsuleScale.ScaleX)
            : 0;
        _splitSlots.Remove(slot);
        LeftSplitHost.Children.Remove(slot.OuterContainer);
        RightSplitHost.Children.Remove(slot.OuterContainer);
        if (removedLeftW > 0)
        {
            Left = Math.Min(Math.Max(0, SystemParameters.PrimaryScreenWidth - ActualWidth), Left + removedLeftW);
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

                if (p < 0.68)
                {
                    var parentEl = FindMitosisParentElement(slot);
                    if (parentEl is not null)
                        DrawLiquidBridge(parentEl, slot.RootBorder, slot.IsLeftSide);
                }

                if (p >= 1.0)
                {
                    slot.SlideTransform.X = 0.0;
                    slot.ScaleTransform.ScaleX = 1.0;
                    slot.ScaleTransform.ScaleY = 1.0;
                    slot.OuterContainer.Opacity = 1.0;
                    slot.IsAnimatingMitosis = false;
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

                if (p > 0.14 && p < 0.90)
                {
                    var parentEl = FindMitosisParentElement(slot);
                    if (parentEl is not null)
                        DrawLiquidBridge(parentEl, slot.RootBorder, slot.IsLeftSide);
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

    private void DrawLiquidBridge(FrameworkElement parentEl, FrameworkElement childEl, bool childOnLeft)
    {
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

            double gap = childOnLeft ? (px1 - cx2) : (cx1 - px2);
            const double maxBridgeGap = 18.0;
            if (gap > maxBridgeGap || gap < -26.0) return;

            double t = Math.Clamp((gap + 8.0) / (maxBridgeGap + 8.0), 0.0, 1.0);
            double inset = 8.0 * (1.0 - 0.35 * t);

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

            var fig = new PathFigure { IsClosed = true, IsFilled = true };
            if (_settings.IslandTopDropMode)
            {
                // Flush top ceiling + viscous concave liquid neck along bottom
                double h = Math.Min(py2 - py1, cy2 - cy1);
                double hEnd = h * (0.94 - 0.22 * t);
                double hMid = Math.Max(0.5, h * Math.Pow(1.0 - t, 1.55));
                fig.StartPoint = new System.Windows.Point(xA, 0);
                fig.Segments.Add(new LineSegment(new System.Windows.Point(xB, 0), false));
                fig.Segments.Add(new LineSegment(new System.Windows.Point(xB, hEnd), false));
                fig.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, hMid), new System.Windows.Point(xA, hEnd), false));
            }
            else
            {
                // Symmetrical floating waterdrop / cell mitosis concave neck
                double cy = (Math.Max(py1, cy1) + Math.Min(py2, cy2)) * 0.5;
                double r = Math.Min(py2 - py1, cy2 - cy1) * 0.5;
                double hEnd = r * (0.92 - 0.30 * t);
                double hMid = Math.Max(0.4, r * Math.Pow(1.0 - t, 1.65));

                fig.StartPoint = new System.Windows.Point(xA, cy - hEnd);
                fig.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, cy - hMid), new System.Windows.Point(xB, cy - hEnd), false));
                fig.Segments.Add(new LineSegment(new System.Windows.Point(xB, cy + hEnd), false));
                fig.Segments.Add(new QuadraticBezierSegment(new System.Windows.Point(xMid, cy + hMid), new System.Windows.Point(xA, cy + hEnd), false));
            }

            var geom = new PathGeometry([fig]);
            geom.Freeze();
            var path = new System.Windows.Shapes.Path
            {
                Fill = _currentBgBrush,
                Data = geom,
                IsHitTestVisible = false
            };
            LiquidBridgeCanvas.Children.Add(path);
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
        slot.RootBorder.BorderBrush = dropMode ? System.Windows.Media.Brushes.Transparent : _currentBorderBrush;
        slot.RootBorder.BorderThickness = dropMode ? new Thickness(0) : new Thickness(1);

        bool anySlotHovered = _splitSlots.Any(s => !s.IsClosing && s.IsHovered);
        var newestSlot = _splitSlots.LastOrDefault(s => !s.IsClosing);
        bool cardMode = string.Equals(_settings.NotificationStyle, "Card", StringComparison.OrdinalIgnoreCase);
        // Never expand multiple giant cards side-by-side (would push lyrics capsule off-screen):
        // expand only the hovered slot, or in Card mode only the newest slot when none is hovered.
        bool expanded = slot.IsHovered || (cardMode && !anySlotHovered && ReferenceEquals(slot, newestSlot));
        if (expanded)
        {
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
            slot.ContentHost.Content = BuildSplitExpandedCard(slot, item, icon);
            return;
        }

        bool pillMode = slot.IsPeeking ||
                        string.Equals(_settings.NotificationSplitStyle, "Pill", StringComparison.OrdinalIgnoreCase);

        if (pillMode)
        {
            // Compact short pill matching music capsule height (~36px)
            slot.RootBorder.Width = double.NaN;
            slot.RootBorder.Height = double.NaN;
            slot.RootBorder.MinWidth = 120;
            slot.RootBorder.MaxWidth = 240;
            slot.RootBorder.CornerRadius = dropMode ? new CornerRadius(0, 0, 18, 18) : new CornerRadius(18);
            slot.RootBorder.Padding = dropMode ? new Thickness(10, 5, 12, 8) : new Thickness(10, 6, 12, 6);

            var grid = new System.Windows.Controls.Grid();
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

            var iconBox = CreateRoundedIcon(icon, 22, 6);
            iconBox.Margin = new Thickness(0, 0, 8, 0);
            System.Windows.Controls.Grid.SetColumn(iconBox, 0);
            grid.Children.Add(iconBox);

            string summary = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : item.Body;
            var txt = new System.Windows.Controls.TextBlock
            {
                Text = string.IsNullOrWhiteSpace(summary) ? item.AppName : summary,
                Foreground = _primaryTextBrush,
                FontFamily = PrimaryText.FontFamily,
                FontSize = Math.Clamp(_settings.IslandFontSize, 10, 15),
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            };
            System.Windows.Controls.Grid.SetColumn(txt, 1);
            grid.Children.Add(txt);

            if (slot.Items.Count > 1)
            {
                var badge = CreateCountBadge(slot.Items.Count);
                badge.Margin = new Thickness(6, 0, 0, 0);
                System.Windows.Controls.Grid.SetColumn(badge, 2);
                grid.Children.Add(badge);
            }

            slot.ContentHost.Content = grid;
        }
        else
        {
            // Apple Dynamic Island circular mini icon bubble (or top-fused waterdrop in dropMode)
            slot.RootBorder.Width = 36;
            slot.RootBorder.Height = dropMode ? 34 : 36;
            slot.RootBorder.MinWidth = 36;
            slot.RootBorder.MaxWidth = 36;
            slot.RootBorder.CornerRadius = dropMode ? new CornerRadius(0, 0, 18, 18) : new CornerRadius(18);
            slot.RootBorder.Padding = dropMode ? new Thickness(0, 1, 0, 3) : new Thickness(0);

            var grid = new System.Windows.Controls.Grid { Width = 34, Height = 34 };
            var iconBox = CreateRoundedIcon(icon, 22, 11);
            iconBox.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            iconBox.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(iconBox);

            if (slot.Items.Count > 1)
            {
                var badge = CreateCountBadge(slot.Items.Count);
                badge.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                badge.VerticalAlignment = VerticalAlignment.Top;
                badge.Margin = new Thickness(0, -2, -2, 0);
                grid.Children.Add(badge);
            }

            slot.ContentHost.Content = grid;
        }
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

    private void DismissCenterNotification()
    {
        _notifDismissTimer.Stop();
        _notifTimerPaused = false;

        if (_notifQueue.Count > 0)
        {
            var next = _notifQueue.Dequeue();
            ShowCenterNotificationInternal(next);
            return;
        }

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
        if (_settings.EnableLiquidSplitAnimation)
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
            bool notifOver = Capsule.IsMouseOver || (_isNotifHovered && over);
            if (notifOver != _isNotifHovered)
            {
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
                        PlayJellySpring(CapsuleJellyScale, 1.0 + amp * 0.9, 1.0 + amp * 0.65, 0.85);
                    }
                }
            }
        }
    }

    private bool IsHoverExpandStyle() =>
        !string.Equals(_settings.NotificationStyle, "Card", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(_settings.NotificationStyle, "Compact", StringComparison.OrdinalIgnoreCase);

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

    public void RepositionCentered()
    {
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
        _isPlaying = isPlaying;
        PlayPauseBtn.Content = isPlaying ? "⏸" : "▶";
        ApplyCapsuleChrome();
        ScheduleReposition();
        UpdateVisibilityState();
        UpdateAlbumSpinState();
        if (_settings.EnableLiquidSplitAnimation)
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
                _wordRuns = WordHighlightRenderer.BindWords(PrimaryText, line.Words);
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
            WordHighlightRenderer.UpdateProgress(_wordRuns, _activeLine.Words, position);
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
            DragMove();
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
