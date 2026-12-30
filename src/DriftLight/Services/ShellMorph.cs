using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DriftLight.Services;

/// <summary>外壳形变锚点方向：决定 Clip 展开时哪一条边保持固定、哪一条边向外平推。</summary>
public enum MorphAnchor { Center, Left, Right }

/// <summary>
/// 外壳连续形变（单容器）：容器按最终尺寸布局（窗口只缩放一次，不会逐帧 SizeToContent），
/// 用一个圆角矩形 Clip 从旧尺寸弹簧展开到新尺寸；圆角半径随尺寸插值，
/// 因此不存在缩放导致的圆角畸变，内容随 Clip 被“揭开”形成裁切过渡。
/// 打断重入时保留当前尺寸与速度。
/// </summary>
public sealed class ShellMorphDriver
{
    private static readonly ConditionalWeakTable<Border, ShellMorphDriver> Drivers = new();

    /// <summary>中断当前形变并清除 Clip（重绘前调用）。</summary>
    public static void Cancel(Border b)
    {
        if (Drivers.TryGetValue(b, out var d)) { d.Stop(); b.Clip = null; }
    }

    private readonly Border _target;
    private readonly RectangleGeometry _clip = new();
    private Spring _w, _h, _r;
    private double _toW, _toH;
    private bool _topFused;
    private MorphAnchor _anchor;
    private bool _running;
    private long _lastTicks;

    private ShellMorphDriver(Border b) => _target = b;

    /// <returns>是否启动了形变动画</returns>
    public static bool Play(Border b, double fromW, double fromH, double fromR,
        double toW, double toH, double toR, bool topFused, (double M, double K, double C) p,
        MorphAnchor anchor = MorphAnchor.Center)
    {
        if (IslandMotion.Quality == MotionQuality.Minimal) return false;
        if (fromW <= 0 || fromH <= 0 || toW <= 0 || toH <= 0) return false;
        if (Math.Abs(fromW - toW) < 2 && Math.Abs(fromH - toH) < 2) return false;

        var d = Drivers.GetValue(b, k => new ShellMorphDriver(k));
        d.Start(fromW, fromH, fromR, toW, toH, toR, topFused, anchor, IslandMotion.Adapt(p));
        return true;
    }

    private void Start(double fw, double fh, double fr, double tw, double th, double tr, bool topFused,
        MorphAnchor anchor, (double M, double K, double C) p)
    {
        // 打断重入：运行中则从当前几何继续，保留速度
        double cw = _running ? _w.X : fw, ch = _running ? _h.X : fh, cr = _running ? _r.X : fr;
        double vw = _running ? _w.V : 0, vh = _running ? _h.V : 0, vr = _running ? _r.V : 0;

        _w = new Spring(cw, tw, p.M, p.K, p.C) { V = vw };
        // 高度晚于宽度：先横向后纵向（用略软的弹簧模拟 ~40ms 滞后）
        _h = new Spring(ch, th, p.M, p.K * 0.9, p.C * 0.95) { V = vh };
        _r = new Spring(cr, tr, p.M, p.K, p.C * 1.1) { V = vr };
        _toW = tw; _toH = th; _topFused = topFused; _anchor = anchor;

        Apply();
        _target.Clip = _clip;

        if (_running) return;
        _running = true;
        _lastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? s, EventArgs e)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = (now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        _lastTicks = now;
        IslandMotion.ReportFrame(dt * 1000.0);

        _w.Step(dt); _h.Step(dt); _r.Step(dt);
        Apply();

        if (_w.Settled(0.3, 4) && _h.Settled(0.3, 4) && _r.Settled(0.3, 4))
        {
            _target.Clip = null;
            IslandTrace.Log("shell morph settled");
            Stop();
        }
    }

    private void Apply()
    {
        // Clip 不能超出容器本身（超出部分无内容），过冲仅表现为“到顶”
        double w = Math.Clamp(_w.X, 1, _toW);
        double h = Math.Clamp(_h.X, 1, _toH);
        double r = Math.Clamp(_r.X, 0, Math.Min(w, h) / 2.0);
        double x = _anchor switch
        {
            MorphAnchor.Left => 0,
            MorphAnchor.Right => _toW - w,
            _ => (_toW - w) / 2.0
        };

        // 顶部与屏幕边缘融合时，把上边界外扩 r，使顶部圆角落在容器之外（只保留底部圆角）
        _clip.RadiusX = _clip.RadiusY = r;
        _clip.Rect = _topFused ? new Rect(x, -r, w, h + r) : new Rect(x, 0, w, h);
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }
}

/// <summary>
/// 收起形变：外壳真实 Width/Height/CornerRadius 逐帧弹簧插值（窗口随内容平滑缩小，
/// 位置由 WM_WINDOWPOSCHANGING 钩子在同一次调用中修正）。收起用更硬、阻尼更大的弹簧，
/// 带约 2% 的边缘微弹。结束后恢复调用方配置的 Width/Height/Min/Max。
/// </summary>
public sealed class ShellCollapseDriver
{
    private static readonly ConditionalWeakTable<Border, ShellCollapseDriver> Drivers = new();

    private readonly Border _target;
    private Spring _w, _h, _r;
    private double _savedW, _savedH, _savedMinW, _savedMaxW;
    private bool _running;
    private long _lastTicks;

    private ShellCollapseDriver(Border b) => _target = b;

    public static void Cancel(Border b)
    {
        if (Drivers.TryGetValue(b, out var d)) d.Stop();
    }

    public static bool Play(Border b, double fromW, double fromH, double fromR,
        double toW, double toH, double toR, (double M, double K, double C) p)
    {
        if (IslandMotion.Quality == MotionQuality.Minimal) return false;
        if (fromW <= 0 || fromH <= 0) return false;
        var d = Drivers.GetValue(b, k => new ShellCollapseDriver(k));
        d.Start(fromW, fromH, fromR, toW, toH, toR, IslandMotion.Adapt(p));
        return true;
    }

    private void Start(double fw, double fh, double fr, double tw, double th, double tr, (double M, double K, double C) p)
    {
        _savedW = _target.Width; _savedH = _target.Height;
        _savedMinW = _target.MinWidth; _savedMaxW = _target.MaxWidth;

        _w = new Spring(fw, tw, p.M, p.K, p.C);
        _h = new Spring(fh, th, p.M, p.K * 1.1, p.C * 1.05);   // 高度略快：先收高再收宽，更干脆
        _r = new Spring(fr, tr, p.M, p.K, p.C);
        Apply();

        _running = true;
        _lastTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        CompositionTarget.Rendering -= OnRendering;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? s, EventArgs e)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = (now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
        _lastTicks = now;
        IslandMotion.ReportFrame(dt * 1000.0);

        _w.Step(dt); _h.Step(dt); _r.Step(dt);
        if (_w.Settled(0.3, 4) && _h.Settled(0.3, 4) && _r.Settled(0.3, 4))
        {
            Restore();
            IslandTrace.Log("shell collapse settled");
            return;
        }
        Apply();
    }

    private void Apply()
    {
        double w = Math.Max(8, _w.X), h = Math.Max(8, _h.X);
        _target.MinWidth = 0;
        _target.MaxWidth = double.PositiveInfinity;
        _target.Width = w;
        _target.Height = h;
        var cr = _target.CornerRadius;
        double r = Math.Clamp(_r.X, 0, Math.Min(w, h) / 2.0);
        // 保持“仅底部圆角”之类的形态：沿用现有圆角分布，按比例替换
        _target.CornerRadius = new CornerRadius(
            cr.TopLeft > 0 ? r : 0, cr.TopRight > 0 ? r : 0,
            cr.BottomRight > 0 ? r : 0, cr.BottomLeft > 0 ? r : 0);
    }

    private void Restore()
    {
        Stop();
        _target.Width = _savedW; _target.Height = _savedH;
        _target.MinWidth = _savedMinW; _target.MaxWidth = _savedMaxW;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }
}
