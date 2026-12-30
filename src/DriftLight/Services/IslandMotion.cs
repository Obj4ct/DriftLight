using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace DriftLight.Services;

/// <summary>阻尼弹簧：半隐式欧拉 + 固定子步，帧率无关。retarget 时保留位置与速度。</summary>
public struct Spring
{
    public double X, V, Target;
    public double Mass, Stiffness, Damping;

    public Spring(double x, double target, double mass, double stiffness, double damping)
    {
        X = x; V = 0; Target = target;
        Mass = mass; Stiffness = stiffness; Damping = damping;
    }

    public readonly double DampingRatio => Damping / (2.0 * Math.Sqrt(Stiffness * Mass));
    public readonly bool Settled(double eps = 0.002, double velEps = 0.02) =>
        Math.Abs(X - Target) < eps && Math.Abs(V) < velEps;

    public void Step(double dtSeconds)
    {
        dtSeconds = Math.Min(dtSeconds, 1.0 / 30.0);
        const double h = 1.0 / 240.0;
        for (double t = 0; t < dtSeconds; t += h)
        {
            double a = (-Stiffness * (X - Target) - Damping * V) / Mass;
            V += a * h;
            X += V * h;
        }
    }
}

/// <summary>动效质量档位（低帧率降级 / 系统减弱动画）。</summary>
public enum MotionQuality { Full = 0, NoDecor = 1, Critical = 2, Minimal = 3 }

public static class IslandMotion
{
    // 预设（mass / stiffness / damping），ζ = c / (2√(k·m))
    public static readonly (double M, double K, double C) Expand = (1, 380, 28);   // ζ≈0.72 过冲≈3.9%
    public static readonly (double M, double K, double C) Contract = (1, 520, 36); // ζ≈0.79 过冲≈1.8%
    public static readonly (double M, double K, double C) Press = (1, 600, 30);
    public static readonly (double M, double K, double C) Hover = (1, 450, 38);
    public static readonly (double M, double K, double C) Drag = (1, 400, 30);

    // 悬停防抖
    public const int HoverEnterDebounceMs = 60;
    public const int HoverLeaveGraceMs = 250;
    public const int MinExpandedDwellMs = 150;

    private static MotionQuality _quality = MotionQuality.Full;
    private static int _slowFrames, _goodFrames;
    private static long _qualityChangedTicks;

    public static MotionQuality Quality => ReducedMotion ? MotionQuality.Minimal : _quality;

    /// <summary>系统“显示动画”关闭（SPI_GETCLIENTAREAANIMATION）时为 true。</summary>
    public static bool ReducedMotion => !SystemParameters.ClientAreaAnimation;

    /// <summary>按当前质量档位调整弹簧：Critical 及以上禁用过冲（ζ=1）。</summary>
    public static (double M, double K, double C) Adapt((double M, double K, double C) p)
    {
        if (Quality >= MotionQuality.Critical)
            return (p.M, p.K, 2.0 * Math.Sqrt(p.K * p.M));
        return p;
    }

    /// <summary>由帧驱动器喂入帧间隔，滑窗判断是否降级/恢复（带 2s 迟滞）。</summary>
    internal static void ReportFrame(double dtMs)
    {
        long now = Environment.TickCount64;
        if (dtMs > 28) { _slowFrames++; _goodFrames = 0; }
        else if (dtMs < 20) { _goodFrames++; _slowFrames = Math.Max(0, _slowFrames - 1); }

        if (_slowFrames >= 12 && _quality < MotionQuality.Minimal)
        {
            _quality++; _slowFrames = 0; _qualityChangedTicks = now;
        }
        else if (_goodFrames >= 120 && _quality > MotionQuality.Full && now - _qualityChangedTicks > 2000)
        {
            _quality--; _goodFrames = 0; _qualityChangedTicks = now;
        }
    }
}

/// <summary>
/// 对 ScaleTransform 驱动弹簧（单订阅 CompositionTarget.Rendering，静止后自动退订）。
/// 重复触发时保留当前速度，实现无跳变的打断重入。
/// </summary>
public sealed class ScaleSpringDriver
{
    private static readonly ConditionalWeakTable<ScaleTransform, ScaleSpringDriver> Drivers = new();

    private readonly ScaleTransform _target;
    private Spring _sx, _sy;
    private bool _running;
    private long _lastTicks;

    private ScaleSpringDriver(ScaleTransform t) => _target = t;

    public static void Play(ScaleTransform t, double fromX, double fromY,
        (double M, double K, double C) p, double toX = 1.0, double toY = 1.0)
    {
        var d = Drivers.GetValue(t, k => new ScaleSpringDriver(k));
        d.Start(fromX, fromY, IslandMotion.Adapt(p), toX, toY);
    }

    private void Start(double fx, double fy, (double M, double K, double C) p, double tx, double ty)
    {
        // 清除可能存在的 BeginAnimation，避免覆盖手动赋值
        IslandTrace.Log($"spring Play from=({fx:F2},{fy:F2}) to=({tx:F2},{ty:F2}) k={p.K:F0} c={p.C:F0} running={_running} q={IslandMotion.Quality}");
        _target.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _target.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        if (IslandMotion.Quality == MotionQuality.Minimal)
        {
            _target.ScaleX = tx; _target.ScaleY = ty;
            Stop();
            return;
        }

        // 平滑起步：不瞬间跳到起始缩放（会产生“弹出/闪烁”），而是从当前值出发并注入初速度；
        // 只允许向内挤压（≤1.0），避免超出窗口边界被透明窗口裁切。
        double curX = _running ? _sx.X : _target.ScaleX, curY = _running ? _sy.X : _target.ScaleY;
        double wn = Math.Sqrt(p.K / p.M);
        double dx = Math.Min(fx, 1.0) - tx, dy = Math.Min(fy, 1.0) - ty;
        double vx = (_running ? _sx.V : 0) + dx * wn * 1.6;
        double vy = (_running ? _sy.V : 0) + dy * wn * 1.6;
        _sx = new Spring(curX, tx, p.M, p.K, p.C) { V = vx };
        _sy = new Spring(curY, ty, p.M, p.K, p.C) { V = vy };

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

        _sx.Step(dt); _sy.Step(dt);
        _target.ScaleX = Math.Min(_sx.X, 1.0);
        _target.ScaleY = Math.Min(_sy.X, 1.0);

        if (_sx.Settled() && _sy.Settled())
        {
            _target.ScaleX = _sx.Target;
            _target.ScaleY = _sy.Target;
            IslandTrace.Log("spring settled");
            Stop();
        }
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }
}
