using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriftLight.Models;
using DriftLight.Services;

namespace DriftLight.Views;

public partial class DynamicIslandWindow : Window
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _hoverTimer;
    private readonly Storyboard _albumSpinStoryboard;
    private bool _spinStarted;
    private string _lastPrimary = string.Empty;
    private LyricLine? _activeLine;
    private List<System.Windows.Documents.Run>? _wordRuns;
    private bool _isPlaying;
    private bool _isCursorOver;
    private bool _isVisuallyHidden;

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

        _albumSpinStoryboard = CreateAlbumSpinStoryboard();

        SourceInitialized += (_, _) =>
        {
            Win32Helper.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
            ApplySettings();
            _hoverTimer.Start();
        };

        SizeChanged += (_, _) => RepositionCentered();
        Closed += (_, _) =>
        {
            _hoverTimer.Stop();
            _albumSpinStoryboard.Stop(this);
        };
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
        bool shouldSpin = _isPlaying && !_isVisuallyHidden && _settings.IslandShowAlbumArt && AlbumImage.Source is not null;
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

        byte alpha = (byte)Math.Round(Math.Clamp(_settings.IslandBackgroundOpacity, 0.2, 1.0) * 255);
        var bgBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 0x0A, 0x0B, 0x0E));
        bgBrush.Freeze();
        Capsule.Background = bgBrush;
        LeftFillet.Fill = bgBrush;
        RightFillet.Fill = bgBrush;

        AlbumContainer.Visibility = _settings.IslandShowAlbumArt ? Visibility.Visible : Visibility.Collapsed;

        bool dropMode = _settings.IslandTopDropMode;
        if (dropMode)
        {
            LeftFillet.Visibility = Visibility.Visible;
            RightFillet.Visibility = Visibility.Visible;
            Capsule.Margin = new Thickness(0);
            Capsule.CornerRadius = new CornerRadius(0, 0, 22, 22);
            Capsule.Padding = new Thickness(14, 5, 14, 8);
        }
        else
        {
            LeftFillet.Visibility = Visibility.Collapsed;
            RightFillet.Visibility = Visibility.Collapsed;
            Capsule.Margin = new Thickness(2);
            Capsule.CornerRadius = new CornerRadius(20);
            Capsule.Padding = new Thickness(12, 6, 12, 6);
        }

        if (!_settings.IslandLocked)
        {
            Capsule.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xCC, 0x1D, 0xB9, 0x54));
            Capsule.BorderThickness = dropMode ? new Thickness(1.5, 0, 1.5, 1.5) : new Thickness(1.5);
            Cursor = System.Windows.Input.Cursors.SizeAll;
        }
        else
        {
            Capsule.BorderBrush = dropMode
                ? System.Windows.Media.Brushes.Transparent
                : new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
            Capsule.BorderThickness = dropMode ? new Thickness(0) : new Thickness(1);
            Cursor = System.Windows.Input.Cursors.Arrow;
        }

        if (_settings.IslandHideOnHover)
        {
            ControlsPanel.Visibility = Visibility.Collapsed;
        }

        RepositionCentered();
        UpdateVisibilityState();
        UpdateAlbumSpinState();
    }

    private void HoverTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible) return;

        bool over = _settings.IslandHideOnHover && _settings.IslandLocked &&
                    Win32Helper.IsCursorOverWindow(this, marginDip: 6.0);
        if (over != _isCursorOver)
        {
            _isCursorOver = over;
            UpdateVisibilityState();
        }
    }

    private void UpdateVisibilityState()
    {
        bool hideByPause = _settings.IslandLocked && _settings.IslandHideWhenPaused && !_isPlaying;
        bool hideByHover = _settings.IslandLocked && _settings.IslandHideOnHover && _isCursorOver;
        bool shouldHide = hideByPause || hideByHover;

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
        double targetLeft = (screenWidth - ActualWidth) / 2.0 + _settings.IslandHorizontalOffset;
        Left = Math.Clamp(targetLeft, 0, Math.Max(0, screenWidth - ActualWidth));
        Top = _settings.IslandTopDropMode ? 0.0 : Math.Max(0, _settings.IslandTopOffset);
    }

    public void UpdateTrack(TrackInfo? track)
    {
        BitmapImage? bmp = ImageHelper.DecodeThumbnail(track?.ThumbnailBytes, 64);
        AlbumImage.Source = bmp;
        FallbackNote.Visibility = bmp is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateAlbumSpinState();
    }

    public void UpdatePlaybackState(bool isPlaying)
    {
        _isPlaying = isPlaying;
        PlayPauseBtn.Content = isPlaying ? "⏸" : "▶";
        UpdateVisibilityState();
        UpdateAlbumSpinState();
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
        if (!_settings.IslandHideOnHover && _settings.IslandLocked && !_isVisuallyHidden)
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
        if (e.ClickCount == 2 && _settings.IslandLocked && !_settings.IslandHideOnHover)
        {
            FullscreenRequested?.Invoke();
            return;
        }

        if (_settings.IslandLocked) return;

        try
        {
            DragMove();
            var screenWidth = SystemParameters.PrimaryScreenWidth;
            _settings.IslandHorizontalOffset = Left - (screenWidth - ActualWidth) / 2.0;
            if (_settings.IslandTopDropMode)
            {
                Top = 0.0;
            }
            else
            {
                _settings.IslandTopOffset = Math.Max(0, Top);
            }
            SettingsChanged?.Invoke();
        }
        catch { }
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke();
    private void Next_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke();
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();
}
