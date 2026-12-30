using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DriftLight.Models;

namespace DriftLight.Services;

public static class WordHighlightRenderer
{
    private const int Steps = 16;
    private static readonly SolidColorBrush[] DarkRamp = CreateRamp(0xFF, 0xFF, 0xFF, 0x58, 0xFF);
    private static readonly SolidColorBrush[] LightRamp = CreateRamp(0x14, 0x16, 0x1C, 0x58, 0xF2);

    private static SolidColorBrush[] CreateRamp(byte r, byte g, byte b, byte minAlpha, byte maxAlpha)
    {
        var brushes = new SolidColorBrush[Steps + 1];
        for (int i = 0; i <= Steps; i++)
        {
            double t = (double)i / Steps;
            byte a = (byte)Math.Round(minAlpha + (maxAlpha - minAlpha) * t);
            var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, r, g, b));
            brush.Freeze();
            brushes[i] = brush;
        }
        return brushes;
    }

    public static List<Run> BindWords(TextBlock target, List<LyricWord> words, bool isLight = false)
    {
        var ramp = isLight ? LightRamp : DarkRamp;
        target.Inlines.Clear();
        var runs = new List<Run>(words.Count);
        foreach (var w in words)
        {
            var run = new Run(w.Text) { Foreground = ramp[0] };
            target.Inlines.Add(run);
            runs.Add(run);
        }
        return runs;
    }

    public static void UpdateProgress(List<Run> runs, List<LyricWord> words, TimeSpan position, bool isLight = false)
    {
        var ramp = isLight ? LightRamp : DarkRamp;
        int count = Math.Min(runs.Count, words.Count);
        for (int i = 0; i < count; i++)
        {
            var w = words[i];
            int idx;
            if (position <= w.Start)
            {
                idx = 0;
            }
            else if (w.Duration.TotalMilliseconds <= 1 || position >= w.Start + w.Duration)
            {
                idx = Steps;
            }
            else
            {
                double t = (position - w.Start).TotalMilliseconds / w.Duration.TotalMilliseconds;
                idx = Math.Clamp((int)Math.Round(t * Steps), 0, Steps);
            }

            var brush = ramp[idx];
            if (!ReferenceEquals(runs[i].Foreground, brush))
            {
                runs[i].Foreground = brush;
            }
        }
    }
}
