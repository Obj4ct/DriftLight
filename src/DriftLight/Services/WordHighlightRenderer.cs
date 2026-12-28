using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DriftLight.Models;

namespace DriftLight.Services;

public static class WordHighlightRenderer
{
    private const int Steps = 16;
    private static readonly SolidColorBrush[] Ramp = CreateRamp();

    private static SolidColorBrush[] CreateRamp()
    {
        var brushes = new SolidColorBrush[Steps + 1];
        const byte minAlpha = 0x58;
        const byte maxAlpha = 0xFF;

        for (int i = 0; i <= Steps; i++)
        {
            double t = (double)i / Steps;
            byte a = (byte)Math.Round(minAlpha + (maxAlpha - minAlpha) * t);
            var b = new SolidColorBrush(System.Windows.Media.Color.FromArgb(a, 0xFF, 0xFF, 0xFF));
            b.Freeze();
            brushes[i] = b;
        }
        return brushes;
    }

    public static List<Run> BindWords(TextBlock target, List<LyricWord> words)
    {
        target.Inlines.Clear();
        var runs = new List<Run>(words.Count);
        foreach (var w in words)
        {
            var run = new Run(w.Text) { Foreground = Ramp[0] };
            target.Inlines.Add(run);
            runs.Add(run);
        }
        return runs;
    }

    public static void UpdateProgress(List<Run> runs, List<LyricWord> words, TimeSpan position)
    {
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

            var brush = Ramp[idx];
            if (!ReferenceEquals(runs[i].Foreground, brush))
            {
                runs[i].Foreground = brush;
            }
        }
    }
}
