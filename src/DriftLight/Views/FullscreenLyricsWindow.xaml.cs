using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using DriftLight.Models;
using DriftLight.Services;

namespace DriftLight.Views;

public partial class FullscreenLyricsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly List<Border> _lineContainers = [];
    private readonly List<TextBlock> _primaryTexts = [];
    private readonly List<TextBlock?> _translationTexts = [];
    private LyricsDocument? _doc;
    private int _activeIndex = -1;
    private List<System.Windows.Documents.Run>? _activeWordRuns;
    private TimeSpan _duration = TimeSpan.Zero;
    private bool _isTrueFullscreen;
    private Rect _savedNormalBounds;
    private WindowState _savedWindowState = WindowState.Normal;

    public event Action? PlayPauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action<TimeSpan>? SeekRequested;
    public event Action<int>? OffsetDeltaRequested;
    public event Action? OffsetResetRequested;

    public FullscreenLyricsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            ThemeHelper.ApplyWin11RoundedCorners(hwnd);
        };
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        StateChanged += (_, _) => UpdateWindowStateUi();
        ApplySettings();
    }

    private void UpdateWindowStateUi()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaxRestoreBtn.Content = maximized ? "❐" : "☐";
        TrueFullscreenBtn.Foreground = _isTrueFullscreen
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1D, 0xB9, 0x54))
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
        TrueFullscreenBtn.ToolTip = _isTrueFullscreen ? "退出全屏 (F11 / Esc)" : "真正全屏（覆盖任务栏 · F11）";
        MainContentGrid.Margin = (maximized || _isTrueFullscreen)
            ? new Thickness(72, 58, 72, 48)
            : (ActualWidth < 720 ? new Thickness(24, 52, 24, 24) : new Thickness(48, 54, 48, 36));
    }

    private void UpdateResponsiveLayout()
    {
        bool showAlbum = _settings.FullscreenShowAlbumPanel && ActualWidth >= 700;
        if (showAlbum)
        {
            LeftColumn.Width = new GridLength(42, GridUnitType.Star);
            AlbumPanel.Visibility = Visibility.Visible;
            double artSize = Math.Clamp(Math.Min(ActualWidth * 0.28, ActualHeight * 0.44), 180, 330);
            AlbumArtBorder.Width = artSize;
            AlbumArtBorder.Height = artSize;
            LyricsScroll.Margin = new Thickness(ActualWidth < 920 ? 24 : 48, 0, 12, 0);
        }
        else
        {
            LeftColumn.Width = new GridLength(0);
            AlbumPanel.Visibility = Visibility.Collapsed;
            double sidePad = ActualWidth >= 960 ? 120 : (ActualWidth >= 700 ? 48 : 16);
            LyricsScroll.Margin = new Thickness(sidePad, 0, sidePad, 0);
        }
        UpdateWindowStateUi();
        ApplyLyricTextSizes();
    }

    public void ApplySettings()
    {
        BgImage.Opacity = Math.Clamp(_settings.FullscreenBgOpacity, 0.1, 0.9);
        BgBlurEffect.Radius = Math.Clamp(_settings.FullscreenBgBlur, 10, 150);
        UpdateResponsiveLayout();
    }

    private void ApplyLyricTextSizes()
    {
        double baseSize = Math.Clamp(_settings.FullscreenFontSize, 16, 46);
        double activeSize = Math.Round(baseSize * 1.28, 1);
        double transSize = Math.Max(12, Math.Round(baseSize * 0.68, 1));
        double activeTransSize = Math.Max(14, Math.Round(baseSize * 0.78, 1));
        var textAlign = (AlbumPanel.Visibility == Visibility.Visible) ? TextAlignment.Left : TextAlignment.Center;

        for (int i = 0; i < _primaryTexts.Count; i++)
        {
            bool isActive = i == _activeIndex;
            _primaryTexts[i].FontSize = isActive ? activeSize : baseSize;
            _primaryTexts[i].TextAlignment = textAlign;
            if (_translationTexts[i] is { } tb)
            {
                tb.FontSize = isActive ? activeTransSize : transSize;
                tb.TextAlignment = textAlign;
            }
        }
    }

    public void UpdateTrack(TrackInfo? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.Title))
        {
            TitleText.Text = "未播放";
            ArtistText.Text = "等待 Spotify...";
            AlbumArt.Source = null;
            BgImage.Source = null;
            FallbackArt.Visibility = Visibility.Visible;
            return;
        }

        TitleText.Text = track.Title;
        ArtistText.Text = string.IsNullOrWhiteSpace(track.Album)
            ? track.Artist
            : $"{track.Artist} · {track.Album}";

        BitmapImage? cover = ImageHelper.DecodeThumbnail(track.ThumbnailBytes, 400);
        BitmapImage? bg = ImageHelper.DecodeThumbnail(track.ThumbnailBytes, 160);
        AlbumArt.Source = cover;
        BgImage.Source = bg;
        FallbackArt.Visibility = cover is null ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdatePlaybackState(bool isPlaying)
    {
        PlayPauseBtn.Content = isPlaying ? "⏸" : "▶";
    }

    public void UpdateProgress(TimeSpan position, TimeSpan duration)
    {
        _duration = duration;
        ElapsedText.Text = FormatTime(position);
        DurationText.Text = FormatTime(duration);

        if (duration > TimeSpan.Zero && ProgressTrack.ActualWidth > 0)
        {
            double ratio = Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1);
            ProgressFill.Width = ProgressTrack.ActualWidth * ratio;
        }
        else
        {
            ProgressFill.Width = 0;
        }
    }

    public void SetLyrics(LyricsDocument? doc, string? statusMessage = null)
    {
        _doc = doc;
        _activeIndex = -1;
        _activeWordRuns = null;
        LyricsPanel.Children.Clear();
        _lineContainers.Clear();
        _primaryTexts.Clear();
        _translationTexts.Clear();

        if (doc is null || doc.Lines.Count == 0)
        {
            var emptyText = new TextBlock
            {
                Text = statusMessage ?? "暂无歌词",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI"),
                FontSize = 26,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 20, 0, 20)
            };
            LyricsPanel.Children.Add(emptyText);
            return;
        }

        var fontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");
        var normalBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
        var transBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF));

        for (int i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var stack = new StackPanel();

            var mainTb = new TextBlock
            {
                Text = line.Text,
                Foreground = normalBrush,
                FontFamily = fontFamily,
                FontSize = 24,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(mainTb);

            TextBlock? transTb = null;
            if (_settings.ShowTranslation && !string.IsNullOrWhiteSpace(line.Translation))
            {
                transTb = new TextBlock
                {
                    Text = line.Translation,
                    Foreground = transBrush,
                    FontFamily = fontFamily,
                    FontSize = 16,
                    FontWeight = FontWeights.Normal,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                stack.Children.Add(transTb);
            }

            var container = new Border
            {
                Child = stack,
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 6, 0, 6),
                CornerRadius = new CornerRadius(10),
                Background = System.Windows.Media.Brushes.Transparent,
                Cursor = doc.IsSynced ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow
            };

            if (doc.IsSynced)
            {
                var lineTime = line.Time;
                container.MouseLeftButtonUp += (_, _) => SeekRequested?.Invoke(lineTime);
                container.MouseEnter += (_, _) => container.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                container.MouseLeave += (_, _) => container.Background = System.Windows.Media.Brushes.Transparent;
            }

            LyricsPanel.Children.Add(container);
            _lineContainers.Add(container);
            _primaryTexts.Add(mainTb);
            _translationTexts.Add(transTb);
        }

        ApplyLyricTextSizes();
        LyricsScroll.ScrollToTop();
    }

    public void SetActiveLine(int index)
    {
        if (index == _activeIndex) return;

        var normalBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x62, 0xFF, 0xFF, 0xFF));
        var normalTransBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x4E, 0xFF, 0xFF, 0xFF));
        var activeBrush = System.Windows.Media.Brushes.White;
        var activeTransBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));

        if (_activeIndex >= 0 && _activeIndex < _primaryTexts.Count)
        {
            // Restore previous active line back to plain Text to keep memory minimal
            if (_doc is not null && _activeIndex < _doc.Lines.Count)
            {
                _primaryTexts[_activeIndex].Inlines.Clear();
                _primaryTexts[_activeIndex].Text = _doc.Lines[_activeIndex].Text;
            }
            _primaryTexts[_activeIndex].Foreground = normalBrush;
            _primaryTexts[_activeIndex].FontWeight = FontWeights.Medium;
            if (_translationTexts[_activeIndex] is { } oldTrans)
            {
                oldTrans.Foreground = normalTransBrush;
            }
        }

        _activeIndex = index;
        _activeWordRuns = null;

        if (_activeIndex >= 0 && _activeIndex < _primaryTexts.Count)
        {
            var tb = _primaryTexts[_activeIndex];
            tb.Foreground = activeBrush;
            tb.FontWeight = FontWeights.Bold;

            if (_doc is not null && _activeIndex < _doc.Lines.Count && _doc.Lines[_activeIndex].Words is { Count: > 0 } words)
            {
                _activeWordRuns = WordHighlightRenderer.BindWords(tb, words);
            }

            if (_translationTexts[_activeIndex] is { } newTrans)
            {
                newTrans.Foreground = activeTransBrush;
            }
        }

        ApplyLyricTextSizes();

        if (_activeIndex >= 0 && _activeIndex < _lineContainers.Count)
        {
            ScrollActiveLineIntoCenter(_activeIndex);
        }
    }

    private void LyricsScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (LyricsScroll.ViewportHeight > 100)
        {
            double pad = Math.Round(LyricsScroll.ViewportHeight * 0.48);
            LyricsPanel.Margin = new Thickness(0, pad, 0, pad);
            if (_activeIndex >= 0 && _activeIndex < _lineContainers.Count)
            {
                ScrollActiveLineIntoCenter(_activeIndex);
            }
        }
    }

    public void UpdateWordProgress(TimeSpan position)
    {
        if (_activeWordRuns is not null &&
            _doc is not null &&
            _activeIndex >= 0 &&
            _activeIndex < _doc.Lines.Count &&
            _doc.Lines[_activeIndex].Words is { Count: > 0 } words)
        {
            WordHighlightRenderer.UpdateProgress(_activeWordRuns, words, position);
        }
    }

    private void ScrollActiveLineIntoCenter(int index)
    {
        if (index < 0 || index >= _lineContainers.Count) return;

        var item = _lineContainers[index];
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                LyricsPanel.UpdateLayout();
                var pt = item.TransformToAncestor(LyricsPanel).Transform(new System.Windows.Point(0, 0));
                double itemCenterY = LyricsPanel.Margin.Top + pt.Y + (item.ActualHeight / 2.0);
                double targetOffset = itemCenterY - (LyricsScroll.ViewportHeight / 2.0);
                targetOffset = Math.Clamp(targetOffset, 0, LyricsScroll.ScrollableHeight);
                AnimateScroll(LyricsScroll.VerticalOffset, targetOffset);
            }
            catch { }
        }, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void AnimateScroll(double from, double to)
    {
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(360))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(SmoothScrollOffsetProperty, anim);
    }

    private static readonly DependencyProperty SmoothScrollOffsetProperty =
        DependencyProperty.Register(
            nameof(SmoothScrollOffset),
            typeof(double),
            typeof(FullscreenLyricsWindow),
            new PropertyMetadata(0.0, OnSmoothScrollOffsetChanged));

    private double SmoothScrollOffset
    {
        get => (double)GetValue(SmoothScrollOffsetProperty);
        set => SetValue(SmoothScrollOffsetProperty, value);
    }

    private static void OnSmoothScrollOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FullscreenLyricsWindow win)
        {
            win.LyricsScroll.ScrollToVerticalOffset((double)e.NewValue);
        }
    }

    private void ProgressBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_duration <= TimeSpan.Zero || ProgressTrack.ActualWidth <= 0) return;
        var pos = e.GetPosition(ProgressTrack);
        double ratio = Math.Clamp(pos.X / ProgressTrack.ActualWidth, 0, 1);
        SeekRequested?.Invoke(TimeSpan.FromSeconds(_duration.TotalSeconds * ratio));
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleTrueFullscreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_isTrueFullscreen)
                SetTrueFullscreen(false);
            else if (WindowState == WindowState.Maximized)
                WindowState = WindowState.Normal;
            else
                Close();
        }
        else if (e.Key == Key.Space)
        {
            PlayPauseRequested?.Invoke();
            e.Handled = true;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            if (_isTrueFullscreen) SetTrueFullscreen(false);
            else ToggleMaximize();
            return;
        }
        if (_isTrueFullscreen) return;
        try { DragMove(); } catch { }
    }

    private void ToggleMaximize()
    {
        if (_isTrueFullscreen) SetTrueFullscreen(false);
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void ToggleTrueFullscreen() => SetTrueFullscreen(!_isTrueFullscreen);

    private void SetTrueFullscreen(bool enable)
    {
        if (_isTrueFullscreen == enable) return;
        _isTrueFullscreen = enable;

        if (enable)
        {
            _savedWindowState = WindowState;
            _savedNormalBounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            var source = PresentationSource.FromVisual(this);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            Left = screen.Bounds.Left / scaleX;
            Top = screen.Bounds.Top / scaleY;
            Width = screen.Bounds.Width / scaleX;
            Height = screen.Bounds.Height / scaleY;
        }
        else
        {
            Topmost = false;
            ResizeMode = ResizeMode.CanResize;
            if (_savedNormalBounds.Width > 100 && _savedNormalBounds.Height > 100)
            {
                Left = _savedNormalBounds.Left;
                Top = _savedNormalBounds.Top;
                Width = _savedNormalBounds.Width;
                Height = _savedNormalBounds.Height;
            }
            WindowState = _savedWindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        }

        UpdateWindowStateUi();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        if (_isTrueFullscreen) SetTrueFullscreen(false);
        WindowState = WindowState.Minimized;
    }
    private void MaxRestore_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void TrueFullscreen_Click(object sender, RoutedEventArgs e) => ToggleTrueFullscreen();

    public void UpdateOffsetDisplay(int offsetMs)
    {
        OffsetValueBtn.Content = offsetMs == 0 ? "0ms" : $"{(offsetMs > 0 ? "+" : "")}{offsetMs}ms";
    }

    private void OffsetMinus500_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(-500);
    private void OffsetMinus100_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(-100);
    private void OffsetReset_Click(object sender, RoutedEventArgs e) => OffsetResetRequested?.Invoke();
    private void OffsetPlus100_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(100);
    private void OffsetPlus500_Click(object sender, RoutedEventArgs e) => OffsetDeltaRequested?.Invoke(500);

    private void Prev_Click(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();
    private void PlayPause_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke();
    private void Next_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private static string FormatTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? ts.ToString(@"h\:mm\:ss")
            : ts.ToString(@"m\:ss");
    }
}
