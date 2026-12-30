using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DriftLight.Models;
using DriftLight.Services;
using WpfColor = System.Windows.Media.Color;

namespace DriftLight.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private bool _loading = true;
    private int _guideStep;

    public event Action? SettingsUpdated;
    public event Action? FullscreenRequested;
    public event Action? PreviewNotificationRequested;
    public event Action? NotificationPermissionRequested;
    public event Action<int>? OffsetDeltaRequested;
    public event Action? OffsetResetRequested;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyTheme();
        LoadValues();
    }

    /// <summary>同步设置页所有语义色板与 Win11 原生标题栏/外边框颜色，严格跟随当前 IslandTheme。</summary>
    public void ApplyTheme()
    {
        var p = ThemeHelper.ResolveIslandTheme(_settings.IslandTheme);
        var accent = p.AccentColor;

        void SetBrush(string key, WpfColor c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            Resources[key] = b;
        }

        WpfColor captionColor;
        WpfColor winBorderColor;

        if (p.IsLight)
        {
            var winBg = WpfColor.FromRgb(0xF5, 0xF6, 0xFA);
            var sideBg = WpfColor.FromRgb(0xED, 0xF0, 0xF5);
            var cardBg = WpfColor.FromRgb(0xFF, 0xFF, 0xFF);
            captionColor = sideBg;
            winBorderColor = WpfColor.FromRgb(0xD8, 0xDD, 0xE6);

            SetBrush("ThemeWindowBg", winBg);
            SetBrush("ThemeSidebarBg", sideBg);
            SetBrush("ThemeCardBg", cardBg);
            SetBrush("ThemeCardBorder", WpfColor.FromArgb(0x16, 0x00, 0x00, 0x00));
            SetBrush("ThemeDivider", WpfColor.FromArgb(0x14, 0x00, 0x00, 0x00));
            SetBrush("ThemeTextPrimary", WpfColor.FromRgb(0x16, 0x18, 0x1E));
            SetBrush("ThemeTextSecondary", WpfColor.FromRgb(0x4A, 0x50, 0x5E));
            SetBrush("ThemeTextSubtle", WpfColor.FromRgb(0x6B, 0x72, 0x80));
            SetBrush("ThemeControlBg", WpfColor.FromRgb(0xF0, 0xF2, 0xF7));
            SetBrush("ThemeControlHoverBg", WpfColor.FromRgb(0xE5, 0xE9, 0xF2));
            SetBrush("ThemeControlBorder", WpfColor.FromArgb(0x1E, 0x00, 0x00, 0x00));
            SetBrush("ThemeControlHoverBorder", WpfColor.FromArgb(0x36, 0x00, 0x00, 0x00));
            SetBrush("ThemeNavHoverBg", WpfColor.FromArgb(0x0E, 0x00, 0x00, 0x00));
            SetBrush("ThemeNavActiveBg", WpfColor.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush("ThemeAccent", accent);
            SetBrush("ThemeAccentSoftBg", WpfColor.FromArgb(0x1A, accent.R, accent.G, accent.B));
            SetBrush("ThemeAccentSoftFg", WpfColor.FromRgb(0x11, 0x7A, 0x37));
            SetBrush("ThemeAccentButtonFg", WpfColor.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush("ThemePopupBg", WpfColor.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush("ThemePopupBorder", WpfColor.FromArgb(0x20, 0x00, 0x00, 0x00));
            SetBrush("ThemeWarningBg", WpfColor.FromArgb(0x18, 0xD9, 0x77, 0x06));
            SetBrush("ThemeWarningBorder", WpfColor.FromArgb(0x38, 0xD9, 0x77, 0x06));
            SetBrush("ThemeWarningFg", WpfColor.FromRgb(0xB4, 0x53, 0x09));
            SetBrush("ThemeOverlayScrim", WpfColor.FromArgb(0x72, 0x0F, 0x17, 0x2A));
            SetBrush("ThemeScrollThumb", WpfColor.FromArgb(0x2A, 0x00, 0x00, 0x00));
            SetBrush("ThemeSliderTrack", WpfColor.FromArgb(0x20, 0x00, 0x00, 0x00));
        }
        else
        {
            static byte Lift(byte v, int d) => (byte)Math.Clamp(v + d, 0, 255);
            var bg = p.BackgroundRgb;
            var winBg = WpfColor.FromRgb(Lift(bg.R, 6), Lift(bg.G, 7), Lift(bg.B, 9));
            var sideBg = WpfColor.FromRgb(Lift(bg.R, 11), Lift(bg.G, 12), Lift(bg.B, 16));
            var cardBg = WpfColor.FromRgb(Lift(bg.R, 16), Lift(bg.G, 18), Lift(bg.B, 23));
            var ctrlBg = WpfColor.FromRgb(Lift(bg.R, 24), Lift(bg.G, 27), Lift(bg.B, 34));
            var ctrlHover = WpfColor.FromRgb(Lift(bg.R, 34), Lift(bg.G, 38), Lift(bg.B, 48));
            captionColor = sideBg;
            winBorderColor = WpfColor.FromRgb(Lift(bg.R, 24), Lift(bg.G, 26), Lift(bg.B, 34));

            SetBrush("ThemeWindowBg", winBg);
            SetBrush("ThemeSidebarBg", sideBg);
            SetBrush("ThemeCardBg", cardBg);
            SetBrush("ThemeCardBorder", WpfColor.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            SetBrush("ThemeDivider", WpfColor.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            SetBrush("ThemeTextPrimary", p.PrimaryText);
            SetBrush("ThemeTextSecondary", p.SecondaryText);
            SetBrush("ThemeTextSubtle", p.SubtleText);
            SetBrush("ThemeControlBg", ctrlBg);
            SetBrush("ThemeControlHoverBg", ctrlHover);
            SetBrush("ThemeControlBorder", WpfColor.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            SetBrush("ThemeControlHoverBorder", WpfColor.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            SetBrush("ThemeNavHoverBg", WpfColor.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            SetBrush("ThemeNavActiveBg", ctrlBg);
            SetBrush("ThemeAccent", accent);
            SetBrush("ThemeAccentSoftBg", WpfColor.FromArgb(0x22, accent.R, accent.G, accent.B));
            SetBrush("ThemeAccentSoftFg", WpfColor.FromRgb(Lift(accent.R, 56), Lift(accent.G, 56), Lift(accent.B, 56)));
            SetBrush("ThemeAccentButtonFg", WpfColor.FromRgb(0x09, 0x10, 0x0C));
            SetBrush("ThemePopupBg", sideBg);
            SetBrush("ThemePopupBorder", WpfColor.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
            SetBrush("ThemeWarningBg", WpfColor.FromArgb(0x18, 0xE8, 0xA8, 0x38));
            SetBrush("ThemeWarningBorder", WpfColor.FromArgb(0x3C, 0xE8, 0xA8, 0x38));
            SetBrush("ThemeWarningFg", WpfColor.FromRgb(0xF2, 0xC2, 0x65));
            SetBrush("ThemeOverlayScrim", WpfColor.FromArgb(0xB8, 0x08, 0x0A, 0x0E));
            SetBrush("ThemeScrollThumb", WpfColor.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
            SetBrush("ThemeSliderTrack", WpfColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ThemeHelper.ApplyWindowTheme(hwnd, p, captionColor, winBorderColor);
        }
    }

    public void UpdateOffsetLabel(string text)
    {
        TxtOffsetLabel.Text = text;
    }

    public void UpdateNotificationStatus(string statusText, bool isListening, string? guidanceText = null)
    {
        TxtNotifStatus.Text = statusText;
        TxtNotifStatus.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            isListening ? "ThemeAccentSoftFg" : "ThemeWarningFg");

        if (!isListening && !string.IsNullOrWhiteSpace(guidanceText))
        {
            TxtNotifGuidance.Text = guidanceText;
            NotifGuidancePanel.Visibility = Visibility.Visible;
        }
        else
        {
            NotifGuidancePanel.Visibility = Visibility.Collapsed;
        }
    }

    public void LoadValues()
    {
        _loading = true;
        try
        {
            // Notifications
            ChkNotifEnabled.IsChecked = _settings.EnableNotifications;
            SelectComboTag(CmbNotifDisplayMode, ToDisplayModeTag(_settings.NotificationStyle, _settings.NotificationSplitStyle));
            ChkLiquidSplit.IsChecked = _settings.EnableLiquidSplitAnimation;
            SelectComboTag(CmbStandaloneNotifAnim, _settings.StandaloneNotificationAnimation);
            SelectComboTag(CmbHoverExpandSpeed, _settings.HoverExpandSpeed);
            SelectComboTag(CmbLiquidSplitSpeed, _settings.LiquidSplitSpeed);
            SelectComboTag(CmbJellyBounce, _settings.JellyBounceLevel);
            SldMaxSplitNotifs.Value = Math.Clamp(_settings.MaxSplitNotifications, SldMaxSplitNotifs.Minimum, SldMaxSplitNotifs.Maximum);
            SldNotifDuration.Value = Math.Clamp(_settings.NotificationDurationSeconds, SldNotifDuration.Minimum, SldNotifDuration.Maximum);
            ChkGroupByApp.IsChecked = _settings.GroupNotificationsByApp;
            ChkNotifPersistent.IsChecked = _settings.NotificationPersistent;
            ChkNotifQueue.IsChecked = _settings.NotificationQueueMode;
            ChkNotifClickOpen.IsChecked = _settings.NotificationClickToOpen;
            ChkNotifPauseHover.IsChecked = _settings.NotificationPauseOnHover;
            ChkSuppressBanners.IsChecked = _settings.SuppressSystemNotifBanners;
            ChkWeChatAdapter.IsChecked = _settings.EnableWeChatNotificationAdapter;

            // Dynamic Island
            SelectComboTag(CmbIslandTheme, _settings.IslandTheme);
            ChkIslandEnabled.IsChecked = _settings.ShowDynamicIsland;
            ChkLyricsEnabled.IsChecked = _settings.EnableLyrics;
            ChkIslandTopDrop.IsChecked = _settings.IslandTopDropMode;
            ChkIslandHideOnHover.IsChecked = _settings.IslandHideOnHover;
            ChkIslandHideWhenPaused.IsChecked = _settings.IslandHideWhenPaused;
            ChkIslandShowArt.IsChecked = _settings.IslandShowAlbumArt;
            ChkIslandLocked.IsChecked = _settings.IslandLocked;
            SldIslandScale.Value = Math.Clamp(_settings.IslandScale, SldIslandScale.Minimum, SldIslandScale.Maximum);
            SldIslandWidth.Value = Math.Clamp(_settings.IslandMaxWidth, SldIslandWidth.Minimum, SldIslandWidth.Maximum);
            SldIslandFont.Value = Math.Clamp(_settings.IslandFontSize, SldIslandFont.Minimum, SldIslandFont.Maximum);
            SldIslandOpacity.Value = Math.Clamp(_settings.IslandBackgroundOpacity, SldIslandOpacity.Minimum, SldIslandOpacity.Maximum);

            // Fullscreen
            ChkFullscreenAlbum.IsChecked = _settings.FullscreenShowAlbumPanel;
            SldFsFont.Value = Math.Clamp(_settings.FullscreenFontSize, SldFsFont.Minimum, SldFsFont.Maximum);
            SldFsBlur.Value = Math.Clamp(_settings.FullscreenBgBlur, SldFsBlur.Minimum, SldFsBlur.Maximum);
            SldFsOpacity.Value = Math.Clamp(_settings.FullscreenBgOpacity, SldFsOpacity.Minimum, SldFsOpacity.Maximum);

            // General
            SelectLyricsSource(_settings.LyricsSource);
            ChkTranslation.IsChecked = _settings.ShowTranslation;
            ChkAutoStart.IsChecked = AutoStartHelper.IsEnabled();
            ChkAutoExit.IsChecked = _settings.AutoExitWhenSpotifyCloses;

            UpdateValueLabels();
            ApplyTheme();
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateValueLabels()
    {
        ValMaxSplitNotifs.Text = $"{(int)Math.Round(SldMaxSplitNotifs.Value)} 个";
        ValNotifDuration.Text = $"{SldNotifDuration.Value:0.0} 秒";

        ValIslandScale.Text = $"{SldIslandScale.Value:0.00}x";
        ValIslandWidth.Text = $"{Math.Round(SldIslandWidth.Value):0} px";
        ValIslandFont.Text = $"{SldIslandFont.Value:0.0} pt";
        ValIslandOpacity.Text = $"{Math.Round(SldIslandOpacity.Value * 100):0}%";

        ValFsFont.Text = $"{Math.Round(SldFsFont.Value):0} pt";
        ValFsBlur.Text = $"{Math.Round(SldFsBlur.Value):0}";
        ValFsOpacity.Text = $"{Math.Round(SldFsOpacity.Value * 100):0}%";
    }

    private void CommitChanges(object? sender = null)
    {
        if (_loading || !IsInitialized) return;

        _settings.EnableNotifications = ChkNotifEnabled.IsChecked == true;
        var (notifStyle, splitStyle) = FromDisplayModeTag(GetSelectedComboTag(CmbNotifDisplayMode, "Hover_Bubble"));
        _settings.NotificationStyle = notifStyle;
        _settings.NotificationSplitStyle = splitStyle;
        _settings.EnableLiquidSplitAnimation = ChkLiquidSplit.IsChecked == true;
        _settings.StandaloneNotificationAnimation = GetSelectedComboTag(CmbStandaloneNotifAnim, "Default");
        _settings.HoverExpandSpeed = GetSelectedComboTag(CmbHoverExpandSpeed, "Smooth");
        _settings.LiquidSplitSpeed = GetSelectedComboTag(CmbLiquidSplitSpeed, "Smooth");
        _settings.JellyBounceLevel = GetSelectedComboTag(CmbJellyBounce, "Standard");
        _settings.MaxSplitNotifications = (int)Math.Round(SldMaxSplitNotifs.Value);
        _settings.NotificationDurationSeconds = Math.Round(SldNotifDuration.Value, 1);
        _settings.GroupNotificationsByApp = ChkGroupByApp.IsChecked == true;
        _settings.NotificationPersistent = ChkNotifPersistent.IsChecked == true;
        _settings.NotificationQueueMode = ChkNotifQueue.IsChecked == true;
        _settings.NotificationClickToOpen = ChkNotifClickOpen.IsChecked == true;
        _settings.NotificationPauseOnHover = ChkNotifPauseHover.IsChecked == true;
        _settings.SuppressSystemNotifBanners = ChkSuppressBanners.IsChecked == true;
        _settings.EnableWeChatNotificationAdapter = ChkWeChatAdapter.IsChecked == true;

        _settings.IslandTheme = GetSelectedComboTag(CmbIslandTheme, "System");
        _settings.ShowDynamicIsland = ChkIslandEnabled.IsChecked == true;
        _settings.EnableLyrics = ChkLyricsEnabled.IsChecked == true;
        _settings.IslandTopDropMode = ChkIslandTopDrop.IsChecked == true;
        _settings.IslandHideOnHover = ChkIslandHideOnHover.IsChecked == true;
        _settings.IslandHideWhenPaused = ChkIslandHideWhenPaused.IsChecked == true;
        _settings.IslandShowAlbumArt = ChkIslandShowArt.IsChecked == true;
        _settings.IslandLocked = ChkIslandLocked.IsChecked == true;
        _settings.IslandScale = Math.Round(SldIslandScale.Value, 2);
        _settings.IslandMaxWidth = Math.Round(SldIslandWidth.Value);
        _settings.IslandFontSize = Math.Round(SldIslandFont.Value, 1);
        _settings.IslandBackgroundOpacity = Math.Round(SldIslandOpacity.Value, 2);

        _settings.FullscreenShowAlbumPanel = ChkFullscreenAlbum.IsChecked == true;
        _settings.FullscreenFontSize = Math.Round(SldFsFont.Value);
        _settings.FullscreenBgBlur = Math.Round(SldFsBlur.Value);
        _settings.FullscreenBgOpacity = Math.Round(SldFsOpacity.Value, 2);

        _settings.LyricsSource = GetSelectedLyricsSource();
        _settings.ShowTranslation = ChkTranslation.IsChecked == true;
        _settings.AutoExitWhenSpotifyCloses = ChkAutoExit.IsChecked == true;

        UpdateValueLabels();
        ApplyTheme();
        SettingsUpdated?.Invoke();
    }

    private void SelectLyricsSource(string source) => SelectComboTag(CmbLyricsSource, source);

    private string GetSelectedLyricsSource() => GetSelectedComboTag(CmbLyricsSource, "Auto");

    private static void SelectComboTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is System.Windows.Controls.ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private static string GetSelectedComboTag(System.Windows.Controls.ComboBox combo, string fallback)
    {
        if (combo.SelectedItem is System.Windows.Controls.ComboBoxItem item &&
            item.Tag is string tag)
        {
            return tag;
        }
        return fallback;
    }

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PageNotifications is null) return;
        PageNotifications.Visibility = ReferenceEquals(sender, NavNotifications) ? Visibility.Visible : Visibility.Collapsed;
        PageAppearance.Visibility = ReferenceEquals(sender, NavAppearance) ? Visibility.Visible : Visibility.Collapsed;
        PageLyrics.Visibility = ReferenceEquals(sender, NavLyrics) ? Visibility.Visible : Visibility.Collapsed;
        PageFullscreen.Visibility = ReferenceEquals(sender, NavFullscreen) ? Visibility.Visible : Visibility.Collapsed;
        PageGeneral.Visibility = ReferenceEquals(sender, NavGeneral) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e) => CommitChanges(sender);

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => CommitChanges(sender);

    private void OnComboChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => CommitChanges(sender);

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AutoStartHelper.SetEnabled(ChkAutoStart.IsChecked == true);
        SettingsUpdated?.Invoke();
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        _settings.ShowDynamicIsland = defaults.ShowDynamicIsland;
        _settings.EnableLyrics = defaults.EnableLyrics;
        _settings.EnableNotifications = defaults.EnableNotifications;
        _settings.ShowTranslation = defaults.ShowTranslation;
        _settings.LyricsSource = defaults.LyricsSource;
        _settings.AutoExitWhenSpotifyCloses = defaults.AutoExitWhenSpotifyCloses;

        _settings.NotificationStyle = defaults.NotificationStyle;
        _settings.NotificationSplitStyle = defaults.NotificationSplitStyle;
        _settings.EnableLiquidSplitAnimation = defaults.EnableLiquidSplitAnimation;
        _settings.StandaloneNotificationAnimation = defaults.StandaloneNotificationAnimation;
        _settings.HoverExpandSpeed = defaults.HoverExpandSpeed;
        _settings.LiquidSplitSpeed = defaults.LiquidSplitSpeed;
        _settings.JellyBounceLevel = defaults.JellyBounceLevel;
        _settings.MaxSplitNotifications = defaults.MaxSplitNotifications;
        _settings.GroupNotificationsByApp = defaults.GroupNotificationsByApp;
        _settings.NotificationPersistent = defaults.NotificationPersistent;
        _settings.NotificationDurationSeconds = defaults.NotificationDurationSeconds;
        _settings.NotificationQueueMode = defaults.NotificationQueueMode;
        _settings.NotificationClickToOpen = defaults.NotificationClickToOpen;
        _settings.NotificationPauseOnHover = defaults.NotificationPauseOnHover;
        _settings.SuppressSystemNotifBanners = defaults.SuppressSystemNotifBanners;
        _settings.EnableWeChatNotificationAdapter = defaults.EnableWeChatNotificationAdapter;

        _settings.IslandTheme = defaults.IslandTheme;
        _settings.IslandLocked = defaults.IslandLocked;
        _settings.IslandTopDropMode = defaults.IslandTopDropMode;
        _settings.IslandHideOnHover = defaults.IslandHideOnHover;
        _settings.IslandHideWhenPaused = defaults.IslandHideWhenPaused;
        _settings.IslandShowAlbumArt = defaults.IslandShowAlbumArt;
        _settings.IslandScale = defaults.IslandScale;
        _settings.IslandMaxWidth = defaults.IslandMaxWidth;
        _settings.IslandFontSize = defaults.IslandFontSize;
        _settings.IslandBackgroundOpacity = defaults.IslandBackgroundOpacity;
        _settings.IslandTopOffset = defaults.IslandTopOffset;
        _settings.IslandHorizontalOffset = defaults.IslandHorizontalOffset;

        _settings.FullscreenFontSize = defaults.FullscreenFontSize;
        _settings.FullscreenBgOpacity = defaults.FullscreenBgOpacity;
        _settings.FullscreenBgBlur = defaults.FullscreenBgBlur;
        _settings.FullscreenShowAlbumPanel = defaults.FullscreenShowAlbumPanel;

        LoadValues();
        SettingsUpdated?.Invoke();
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        DriftLight.Services.LyricsProvider.ClearCache();
        ClearCacheBtn.Content = "已清空缓存";
    }

    private void PreviewNotification_Click(object sender, RoutedEventArgs e) => PreviewNotificationRequested?.Invoke();

    private void NotifPermission_Click(object sender, RoutedEventArgs e) => NotificationPermissionRequested?.Invoke();

    private void OpenPrivacyNotif_Click(object sender, RoutedEventArgs e) => DriftLight.Services.NotificationService.OpenSystemNotificationSettings();

    private void OpenSystemNotif_Click(object sender, RoutedEventArgs e) => DriftLight.Services.NotificationService.OpenGeneralNotificationSettings();

    private void OpenErrorLog_Click(object sender, RoutedEventArgs e) => DriftLight.Services.NotificationService.OpenErrorLog();

    private void OffsetMinus500_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(-500);
    private void OffsetMinus100_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(-100);
    private void OffsetReset_Click(object sender, RoutedEventArgs e) => OffsetResetRequested?.Invoke();
    private void OffsetPlus100_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(100);
    private void OffsetPlus500_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(500);

    private void OpenFullscreen_Click(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();

    private void OpenOnboarding_Click(object sender, RoutedEventArgs e)
    {
        _guideStep = 0;
        RenderOnboardingStep();
        OnboardingOverlay.Visibility = Visibility.Visible;
    }

    private void CloseOnboarding_Click(object sender, RoutedEventArgs e)
    {
        OnboardingOverlay.Visibility = Visibility.Collapsed;
    }

    private void GuidePrev_Click(object sender, RoutedEventArgs e)
    {
        if (_guideStep > 0)
        {
            _guideStep--;
            RenderOnboardingStep();
        }
    }

    private void GuideNext_Click(object sender, RoutedEventArgs e)
    {
        if (_guideStep < 3)
        {
            _guideStep++;
            RenderOnboardingStep();
        }
        else
        {
            OnboardingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void GuideAction1_Click(object sender, RoutedEventArgs e)
    {
        switch (_guideStep)
        {
            case 0:
            case 2:
                PreviewNotificationRequested?.Invoke();
                break;
            case 1:
                NavAppearance.IsChecked = true;
                OnboardingOverlay.Visibility = Visibility.Collapsed;
                break;
            case 3:
                DriftLight.Services.NotificationService.OpenSystemNotificationSettings();
                break;
        }
    }

    private void GuideAction2_Click(object sender, RoutedEventArgs e)
    {
        if (_guideStep == 3)
        {
            DriftLight.Services.NotificationService.OpenGeneralNotificationSettings();
        }
    }

    private void RenderOnboardingStep()
    {
        TxtGuideStepBadge.Text = $"新手引导 · 第 {_guideStep + 1} / 4 步";
        BtnGuidePrev.Visibility = _guideStep > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnGuideNext.Content = _guideStep < 3 ? "下一步" : "开始使用";
        BtnGuideAction2.Visibility = Visibility.Collapsed;

        switch (_guideStep)
        {
            case 0:
                TxtGuideIcon.Text = "✨";
                TxtGuideTitle.Text = "欢迎使用 浮光 (DriftLight)";
                TxtGuideBody.Text =
                    "浮光是一款轻盈的 Windows 灵动岛桌面组件，同时支持「全局系统通知灵动岛」与「逐字歌词 / 全屏歌词」。\n\n" +
                    "• 没有播放音乐时，通知会在屏幕顶部居中 Q 弹弹出。\n" +
                    "• 播放音乐时，通知会从歌词胶囊旁以雨滴/细胞分裂效果弹出，完全不遮挡歌词。";
                BtnGuideAction1.Content = "立即预览通知效果";
                BtnGuideAction1.Visibility = Visibility.Visible;
                break;

            case 1:
                TxtGuideIcon.Text = "🖱";
                TxtGuideTitle.Text = "按住 Ctrl 键，随时拖动灵动岛";
                TxtGuideBody.Text =
                    "默认情况下灵动岛处于锁定状态且支持「鼠标悬浮自动隐藏并穿透」，不会挡住浏览器标签页。\n\n" +
                    "• 想调整位置时，无需解锁：只要按住键盘 Ctrl 键 + 鼠标左键，即可随时自由拖动灵动岛！\n" +
                    "• 在「外观与主题」中还可切换 6 种胶囊配色主题与顶部雨滴融合模式。";
                BtnGuideAction1.Content = "前往外观与主题设置";
                BtnGuideAction1.Visibility = Visibility.Visible;
                break;

            case 2:
                TxtGuideIcon.Text = "💧";
                TxtGuideTitle.Text = "多通知细胞分裂 & 悬停展开操作";
                TxtGuideBody.Text =
                    "连续收到多条通知时，灵动岛会自动链式分裂出多个圆形图标气泡（同应用合并显示数字角标）。\n\n" +
                    "• 鼠标悬停到任意气泡上，卡片会 Q 弹展开显示完整内容，支持「打开应用 / 复制内容 / 关闭」。\n" +
                    "• 带数字角标的气泡展开后，直接滚动鼠标滚轮或点 ‹ / › 即可切换多条消息；右键气泡可快速关闭。";
                BtnGuideAction1.Content = "连续点我测试多通知分裂";
                BtnGuideAction1.Visibility = Visibility.Visible;
                break;

            case 3:
                TxtGuideIcon.Text = "🔔";
                TxtGuideTitle.Text = "检查 Windows 系统通知权限";
                TxtGuideBody.Text =
                    "如果真实系统通知没有弹出，请确认以下两项：\n\n" +
                    "1. 在 Windows「通知隐私权限」中开启「通知访问权限」。\n" +
                    "2. 在 Windows「系统通知设置」中开启通知总开关，并确认未处于勿扰模式。\n\n" +
                    "遇到任何异常，也可随时在「通知灵动岛」页的排查引导卡片中一键检测或查看日志。";
                BtnGuideAction1.Content = "打开通知隐私权限";
                BtnGuideAction1.Visibility = Visibility.Visible;
                BtnGuideAction2.Content = "打开系统通知设置";
                BtnGuideAction2.Visibility = Visibility.Visible;
                break;
        }
    }

    private static string ToDisplayModeTag(string? notifStyle, string? splitStyle)
    {
        bool isCard = string.Equals(notifStyle, "Card", StringComparison.OrdinalIgnoreCase);
        bool isPill = string.Equals(splitStyle, "Pill", StringComparison.OrdinalIgnoreCase);
        bool isPeek = string.Equals(splitStyle, "PeekThenBubble", StringComparison.OrdinalIgnoreCase);

        if (isCard)
            return isPill ? "Card_Pill" : "Card_Bubble";

        if (isPeek) return "Hover_PeekThenBubble";
        if (isPill) return "Hover_Pill";
        return "Hover_Bubble";
    }

    private static (string NotificationStyle, string NotificationSplitStyle) FromDisplayModeTag(string tag)
    {
        return tag switch
        {
            "Hover_PeekThenBubble" => ("HoverExpand", "PeekThenBubble"),
            "Hover_Pill" => ("HoverExpand", "Pill"),
            "Card_Bubble" => ("Card", "Bubble"),
            "Card_Pill" => ("Card", "Pill"),
            _ => ("HoverExpand", "Bubble")
        };
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
