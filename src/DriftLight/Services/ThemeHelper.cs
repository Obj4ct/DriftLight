using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using WpfColor = System.Windows.Media.Color;

namespace DriftLight.Services;

public sealed record IslandThemePalette(
    WpfColor BackgroundRgb,
    WpfColor BorderColor,
    WpfColor PrimaryText,
    WpfColor SecondaryText,
    WpfColor SubtleText,
    WpfColor SurfaceTint,
    WpfColor ActionBg,
    WpfColor ActionHoverBg,
    WpfColor AccentColor,
    bool IsLight);

public static class ThemeHelper
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            if (key?.GetValue("AppsUseLightTheme") is int val)
                return val != 0;
        }
        catch { }
        return false;
    }

    public static void ApplyWin11RoundedCorners(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { }
    }

    public static IslandThemePalette ResolveIslandTheme(string? themeName)
    {
        string key = string.IsNullOrWhiteSpace(themeName) ? "System" : themeName;
        if (string.Equals(key, "System", StringComparison.OrdinalIgnoreCase))
        {
            key = IsSystemLightTheme() ? "Light" : "Dark";
        }

        return key.ToLowerInvariant() switch
        {
            "light" => new IslandThemePalette(
                BackgroundRgb: WpfColor.FromRgb(0xF6, 0xF7, 0xFB),
                BorderColor: WpfColor.FromArgb(0x30, 0x00, 0x00, 0x00),
                PrimaryText: WpfColor.FromArgb(0xF2, 0x14, 0x16, 0x1C),
                SecondaryText: WpfColor.FromArgb(0xB8, 0x26, 0x2A, 0x34),
                SubtleText: WpfColor.FromArgb(0x8A, 0x42, 0x48, 0x56),
                SurfaceTint: WpfColor.FromArgb(0x14, 0x00, 0x00, 0x00),
                ActionBg: WpfColor.FromArgb(0x16, 0x00, 0x00, 0x00),
                ActionHoverBg: WpfColor.FromArgb(0x28, 0x00, 0x00, 0x00),
                AccentColor: WpfColor.FromRgb(0x16, 0x9C, 0x46),
                IsLight: true),

            "midnight" => new IslandThemePalette(
                BackgroundRgb: WpfColor.FromRgb(0x10, 0x18, 0x29),
                BorderColor: WpfColor.FromArgb(0x3D, 0x60, 0xA5, 0xFA),
                PrimaryText: WpfColor.FromArgb(0xF5, 0xF1, 0xF5, 0xFF),
                SecondaryText: WpfColor.FromArgb(0xCC, 0xCB, 0xD8, 0xF5),
                SubtleText: WpfColor.FromArgb(0x96, 0x94, 0xAF, 0xD8),
                SurfaceTint: WpfColor.FromArgb(0x22, 0x60, 0xA5, 0xFA),
                ActionBg: WpfColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
                ActionHoverBg: WpfColor.FromArgb(0x3C, 0xFF, 0xFF, 0xFF),
                AccentColor: WpfColor.FromRgb(0x38, 0xBD, 0xF8),
                IsLight: false),

            "emerald" => new IslandThemePalette(
                BackgroundRgb: WpfColor.FromRgb(0x0B, 0x1B, 0x16),
                BorderColor: WpfColor.FromArgb(0x40, 0x1D, 0xB9, 0x54),
                PrimaryText: WpfColor.FromArgb(0xF5, 0xEC, 0xFD, 0xF5),
                SecondaryText: WpfColor.FromArgb(0xCC, 0xBA, 0xE6, 0xD2),
                SubtleText: WpfColor.FromArgb(0x96, 0x82, 0xB8, 0x9E),
                SurfaceTint: WpfColor.FromArgb(0x22, 0x1D, 0xB9, 0x54),
                ActionBg: WpfColor.FromArgb(0x22, 0xFF, 0xFF, 0xFF),
                ActionHoverBg: WpfColor.FromArgb(0x38, 0xFF, 0xFF, 0xFF),
                AccentColor: WpfColor.FromRgb(0x1D, 0xB9, 0x54),
                IsLight: false),

            "aurora" => new IslandThemePalette(
                BackgroundRgb: WpfColor.FromRgb(0x18, 0x12, 0x26),
                BorderColor: WpfColor.FromArgb(0x42, 0xA7, 0x8B, 0xFA),
                PrimaryText: WpfColor.FromArgb(0xF5, 0xF5, 0xF0, 0xFF),
                SecondaryText: WpfColor.FromArgb(0xCC, 0xD8, 0xCC, 0xF2),
                SubtleText: WpfColor.FromArgb(0x96, 0xA6, 0x96, 0xCA),
                SurfaceTint: WpfColor.FromArgb(0x22, 0xA7, 0x8B, 0xFA),
                ActionBg: WpfColor.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
                ActionHoverBg: WpfColor.FromArgb(0x3C, 0xFF, 0xFF, 0xFF),
                AccentColor: WpfColor.FromRgb(0xA7, 0x8B, 0xFA),
                IsLight: false),

            _ => new IslandThemePalette(
                BackgroundRgb: WpfColor.FromRgb(0x0A, 0x0B, 0x0E),
                BorderColor: WpfColor.FromArgb(0x2A, 0xFF, 0xFF, 0xFF),
                PrimaryText: WpfColor.FromArgb(0xF5, 0xFF, 0xFF, 0xFF),
                SecondaryText: WpfColor.FromArgb(0xCC, 0xFF, 0xFF, 0xFF),
                SubtleText: WpfColor.FromArgb(0x8C, 0xFF, 0xFF, 0xFF),
                SurfaceTint: WpfColor.FromArgb(0x20, 0xFF, 0xFF, 0xFF),
                ActionBg: WpfColor.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
                ActionHoverBg: WpfColor.FromArgb(0x36, 0xFF, 0xFF, 0xFF),
                AccentColor: WpfColor.FromRgb(0x1D, 0xB9, 0x54),
                IsLight: false)
        };
    }
}

public sealed class ModernTrayMenuRenderer : ToolStripProfessionalRenderer
{
    private bool _isLight;

    public ModernTrayMenuRenderer()
    {
        RoundedEdges = false;
        RefreshSystemTheme();
    }

    public void RefreshSystemTheme()
    {
        _isLight = ThemeHelper.IsSystemLightTheme();
    }

    private Color BgColor => _isLight ? Color.FromArgb(0xF9, 0xF9, 0xFB) : Color.FromArgb(0x24, 0x24, 0x26);
    private Color HoverColor => _isLight ? Color.FromArgb(0xE8, 0xE8, 0xEE) : Color.FromArgb(0x35, 0x35, 0x39);
    private Color BorderColor => _isLight ? Color.FromArgb(0xD8, 0xD8, 0xDF) : Color.FromArgb(0x3B, 0x3B, 0x40);
    private Color SeparatorColor => _isLight ? Color.FromArgb(0xE2, 0xE2, 0xE8) : Color.FromArgb(0x36, 0x36, 0x3B);
    private Color TextColor => _isLight ? Color.FromArgb(0x18, 0x18, 0x1C) : Color.FromArgb(0xF2, 0xF2, 0xF4);
    private Color CheckColor => _isLight ? Color.FromArgb(0x18, 0x18, 0x1C) : Color.FromArgb(0xEA, 0xEA, 0xEE);

    public void ApplyToMenu(ContextMenuStrip menu)
    {
        RefreshSystemTheme();
        menu.BackColor = BgColor;
        menu.ForeColor = TextColor;
        menu.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
        menu.ShowImageMargin = true;
        menu.ShowCheckMargin = false;
        menu.Padding = new Padding(4, 6, 4, 6);

        foreach (ToolStripItem item in menu.Items)
        {
            item.ForeColor = TextColor;
            if (item is ToolStripMenuItem mi)
            {
                mi.Padding = new Padding(2, 5, 14, 5);
            }
        }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(BgColor);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // Keep uniform modern background with no separate left gutter strip
        using var brush = new SolidBrush(BgColor);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var rect = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        using var pen = new Pen(BorderColor, 1f);
        e.Graphics.DrawRectangle(pen, rect);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        using var path = CreateRoundedRectPath(rect, 5);
        using var brush = new SolidBrush(HoverColor);
        g.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? TextColor : Color.Gray;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        // Clean thin Win11-style checkmark without any box
        int cx = e.ImageRectangle.Left + e.ImageRectangle.Width / 2 - 1;
        int cy = e.ImageRectangle.Top + e.ImageRectangle.Height / 2;
        using var pen = new Pen(CheckColor, 1.6f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(pen,
        [
            new PointF(cx - 4.2f, cy + 0.2f),
            new PointF(cx - 1.2f, cy + 3.2f),
            new PointF(cx + 4.5f, cy - 3.0f)
        ]);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(SeparatorColor, 1f);
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    private static GraphicsPath CreateRoundedRectPath(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
