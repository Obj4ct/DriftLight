using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DriftLight.Services;

public static class TrayIconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateMusicNoteIcon(bool active = true)
    {
        if (active && !string.IsNullOrEmpty(Environment.ProcessPath))
        {
            try
            {
                var associated = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                if (associated is not null) return associated;
            }
            catch { }
        }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        var bgColor = active ? Color.FromArgb(0x1D, 0xB9, 0x54) : Color.FromArgb(0x6E, 0x76, 0x81);
        using (var bgBrush = new SolidBrush(bgColor))
        {
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
        }

        using (var notePen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var noteBrush = new SolidBrush(Color.White))
        {
            // Minimal eighth note
            g.DrawLine(notePen, 16, 8, 16, 20);
            g.DrawLine(notePen, 16, 9, 23, 7.5f);
            g.FillEllipse(noteBrush, 10.5f, 18, 6.8f, 5.2f);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
