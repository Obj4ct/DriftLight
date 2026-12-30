using System.Windows;
using DriftLight.Models;

namespace DriftLight.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private bool _loading = true;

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

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
