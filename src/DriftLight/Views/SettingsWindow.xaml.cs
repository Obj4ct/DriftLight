using System.Windows;
using DriftLight.Models;

namespace DriftLight.Views;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private bool _loading = true;

    public event Action? SettingsUpdated;
    public event Action? FullscreenRequested;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        LoadValues();
    }

    public void LoadValues()
    {
        _loading = true;
        try
        {
            // Dynamic Island
            ChkIslandEnabled.IsChecked = _settings.ShowDynamicIsland;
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

    private void UpdateValueLabels()
    {
        ValIslandScale.Text = $"{SldIslandScale.Value:0.00}x";
        ValIslandWidth.Text = $"{Math.Round(SldIslandWidth.Value):0} px";
        ValIslandFont.Text = $"{SldIslandFont.Value:0.0} pt";
        ValIslandOpacity.Text = $"{Math.Round(SldIslandOpacity.Value * 100):0}%";
        ValIslandTop.Text = $"{Math.Round(SldIslandTop.Value):0} px";

        ValFsFont.Text = $"{Math.Round(SldFsFont.Value):0} pt";
        ValFsBlur.Text = $"{Math.Round(SldFsBlur.Value):0}";
        ValFsOpacity.Text = $"{Math.Round(SldFsOpacity.Value * 100):0}%";
    }

    private void CommitChanges()
    {
        if (_loading || !IsInitialized) return;

        _settings.ShowDynamicIsland = ChkIslandEnabled.IsChecked == true;
        _settings.IslandTopDropMode = ChkIslandTopDrop.IsChecked == true;
        _settings.IslandHideOnHover = ChkIslandHideOnHover.IsChecked == true;
        _settings.IslandHideWhenPaused = ChkIslandHideWhenPaused.IsChecked == true;
        _settings.IslandShowAlbumArt = ChkIslandShowArt.IsChecked == true;
        _settings.IslandLocked = ChkIslandLocked.IsChecked == true;
        _settings.IslandScale = Math.Round(SldIslandScale.Value, 2);
        _settings.IslandMaxWidth = Math.Round(SldIslandWidth.Value);
        _settings.IslandFontSize = Math.Round(SldIslandFont.Value, 1);
        _settings.IslandBackgroundOpacity = Math.Round(SldIslandOpacity.Value, 2);
        _settings.IslandTopOffset = Math.Round(SldIslandTop.Value);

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

    private void SelectLyricsSource(string source)
    {
        for (int i = 0; i < CmbLyricsSource.Items.Count; i++)
        {
            if (CmbLyricsSource.Items[i] is System.Windows.Controls.ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), source, StringComparison.OrdinalIgnoreCase))
            {
                CmbLyricsSource.SelectedIndex = i;
                return;
            }
        }
        CmbLyricsSource.SelectedIndex = 0;
    }

    private string GetSelectedLyricsSource()
    {
        if (CmbLyricsSource.SelectedItem is System.Windows.Controls.ComboBoxItem item &&
            item.Tag is string tag)
        {
            return tag;
        }
        return "Auto";
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e) => CommitChanges();

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => CommitChanges();

    private void OnComboChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => CommitChanges();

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
        _settings.ShowTranslation = defaults.ShowTranslation;
        _settings.LyricsSource = defaults.LyricsSource;
        _settings.AutoExitWhenSpotifyCloses = defaults.AutoExitWhenSpotifyCloses;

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

    private void OpenFullscreen_Click(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
