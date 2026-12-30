using System.Windows;
using DriftLight.Models;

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
        LoadValues();
    }

    public void UpdateOffsetLabel(string text)
    {
        TxtOffsetLabel.Text = text;
    }

    public void UpdateNotificationStatus(string statusText, bool isListening, string? guidanceText = null)
    {
        TxtNotifStatus.Text = statusText;
        TxtNotifStatus.Foreground = isListening
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1D, 0xB9, 0x54))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xA8, 0x38));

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
            SelectComboTag(CmbNotifStyle, _settings.NotificationStyle);
            SelectComboTag(CmbNotifSplitStyle, _settings.NotificationSplitStyle);
            SelectComboTag(CmbNotifSide, _settings.NotificationSide);
            ChkLiquidSplit.IsChecked = _settings.EnableLiquidSplitAnimation;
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
            SldIslandTop.Value = Math.Clamp(_settings.IslandTopOffset, SldIslandTop.Minimum, SldIslandTop.Maximum);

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
        }
        finally
        {
            _loading = false;
        }
    }

    public void SyncIslandPositionFromModel()
    {
        _loading = true;
        try
        {
            SldIslandTop.Value = Math.Clamp(_settings.IslandTopOffset, SldIslandTop.Minimum, SldIslandTop.Maximum);
            ValIslandTop.Text = $"{Math.Round(_settings.IslandTopOffset):0} px";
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
        ValIslandTop.Text = $"{Math.Round(_settings.IslandTopOffset):0} px";

        ValFsFont.Text = $"{Math.Round(SldFsFont.Value):0} pt";
        ValFsBlur.Text = $"{Math.Round(SldFsBlur.Value):0}";
        ValFsOpacity.Text = $"{Math.Round(SldFsOpacity.Value * 100):0}%";
    }

    private void CommitChanges(object? sender = null)
    {
        if (_loading || !IsInitialized) return;

        _settings.EnableNotifications = ChkNotifEnabled.IsChecked == true;
        _settings.NotificationStyle = GetSelectedComboTag(CmbNotifStyle, "HoverExpand");
        _settings.NotificationSplitStyle = GetSelectedComboTag(CmbNotifSplitStyle, "Bubble");
        _settings.NotificationSide = GetSelectedComboTag(CmbNotifSide, "Right");
        _settings.EnableLiquidSplitAnimation = ChkLiquidSplit.IsChecked == true;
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
        if (ReferenceEquals(sender, SldIslandTop))
        {
            _settings.IslandTopOffset = Math.Round(SldIslandTop.Value);
        }

        _settings.FullscreenShowAlbumPanel = ChkFullscreenAlbum.IsChecked == true;
        _settings.FullscreenFontSize = Math.Round(SldFsFont.Value);
        _settings.FullscreenBgBlur = Math.Round(SldFsBlur.Value);
        _settings.FullscreenBgOpacity = Math.Round(SldFsOpacity.Value, 2);

        _settings.LyricsSource = GetSelectedLyricsSource();
        _settings.ShowTranslation = ChkTranslation.IsChecked == true;
        _settings.AutoExitWhenSpotifyCloses = ChkAutoExit.IsChecked == true;

        UpdateValueLabels();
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
        _settings.NotificationSide = defaults.NotificationSide;
        _settings.EnableLiquidSplitAnimation = defaults.EnableLiquidSplitAnimation;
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

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
