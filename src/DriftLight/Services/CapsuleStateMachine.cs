using DriftLight.Models;

namespace DriftLight.Services;

/// <summary>通知宿主路由模式：决定通知走“独立通知胶囊”还是“依附主胶囊的分裂-融合链路”。</summary>
public enum CapsuleHostMode
{
    /// <summary>无主胶囊且无通知。</summary>
    Idle,

    /// <summary>无音乐播放：独立通知胶囊直接弹出/收起，严禁唤起主胶囊再分裂。</summary>
    Standalone,

    /// <summary>存在主胶囊（音乐播放中）：走雨滴分裂 → 推开 → 驻留 → 缩回 → 融合链路。</summary>
    AttachedSplit
}

/// <summary>分裂槽位的生命周期阶段（阶段 A ~ E）。</summary>
public enum SplitSlotPhase
{
    Idle,
    /// <summary>阶段 A：从主胶囊边缘雨滴式分裂出圆形图标。</summary>
    Splitting,
    /// <summary>阶段 B：圆形图标向外推开并 Morph 为短胶囊/详情卡片。</summary>
    Expanding,
    /// <summary>阶段 C：按 Settings.NotificationDurationSeconds 驻留（支持悬停暂停）。</summary>
    Holding,
    /// <summary>阶段 D：从胶囊/卡片先缩回为圆形图标。</summary>
    Collapsing,
    /// <summary>阶段 E：圆形图标向主胶囊靠拢并融合，恢复主胶囊完整态。</summary>
    Merging,
    /// <summary>已关闭并清理。</summary>
    Closed
}

/// <summary>
/// 统一时间轴参数表：全部从 <see cref="AppSettings"/> 派生，避免在动效代码中散落魔法数字。
/// </summary>
public readonly record struct CapsuleTimelineConfig(
    double SplitMs,
    double ExpandMs,
    double HoldMs,
    double CollapseMs,
    double MergeMs,
    double PeekDelayMs,
    double PeekHoldMs,
    double ExitOffsetDip,
    bool LiquidEnabled,
    bool Persistent,
    bool PauseOnHover,
    bool QueueMode,
    bool GroupByApp,
    int MaxSplitCount)
{
    public static CapsuleTimelineConfig FromSettings(AppSettings settings)
    {
        double splitMs = settings.LiquidSplitSpeed?.ToLowerInvariant() switch
        {
            "fast" => 280.0,
            "slow" => 650.0,
            _ => 450.0
        };

        double hoverScale = settings.HoverExpandSpeed?.ToLowerInvariant() switch
        {
            "fast" => 1.55,
            "slow" => 0.72,
            _ => 1.0
        };

        double expandMs = Math.Round(240.0 / hoverScale);
        double collapseMs = Math.Round(190.0 / hoverScale);
        double mergeMs = Math.Round(splitMs * 0.78);
        double holdMs = Math.Clamp(settings.NotificationDurationSeconds, 2.0, 15.0) * 1000.0;

        // PeekThenBubble：分裂接近尾声后展开提示，提示时长随驻留时长缩放但有安全上下界
        double peekDelayMs = Math.Round(splitMs * 0.72);
        double peekHoldMs = Math.Clamp(holdMs * 0.40, 1200.0, 2600.0);

        return new CapsuleTimelineConfig(
            SplitMs: splitMs,
            ExpandMs: expandMs,
            HoldMs: holdMs,
            CollapseMs: collapseMs,
            MergeMs: mergeMs,
            PeekDelayMs: peekDelayMs,
            PeekHoldMs: peekHoldMs,
            ExitOffsetDip: 36.0,
            LiquidEnabled: settings.EnableLiquidSplitAnimation,
            Persistent: settings.NotificationPersistent,
            PauseOnHover: settings.NotificationPauseOnHover,
            QueueMode: settings.NotificationQueueMode,
            GroupByApp: settings.GroupNotificationsByApp,
            MaxSplitCount: Math.Clamp(settings.MaxSplitNotifications, 1, 5));
    }
}

/// <summary>纯逻辑状态路由与阶段校验器（无 UI 依赖，便于单元测试与调试复现）。</summary>
public static class CapsuleStateMachine
{
    public static bool HasPrimaryCapsule(AppSettings settings, bool isPlaying) =>
        settings.EnableLyrics && isPlaying;

    /// <summary>
    /// 决定新到达通知的宿主模式：
    /// - 有主胶囊（音乐播放中）：AttachedSplit（依附分裂-融合）
    /// - 无主胶囊：严格走 Standalone（独立通知胶囊），绝不误唤起主胶囊再分裂
    /// </summary>
    public static CapsuleHostMode ResolveIncomingMode(
        AppSettings settings,
        bool isPlaying,
        bool allowDemoSplit = false)
    {
        if (HasPrimaryCapsule(settings, isPlaying) || allowDemoSplit)
            return CapsuleHostMode.AttachedSplit;

        return CapsuleHostMode.Standalone;
    }

    /// <summary>判断阶段转换是否合法，防止异步定时器或打断导致非法回退/卡死。</summary>
    public static bool CanTransition(SplitSlotPhase from, SplitSlotPhase to)
    {
        if (to == SplitSlotPhase.Closed) return true;
        if (from == SplitSlotPhase.Closed) return false;

        return (from, to) switch
        {
            (SplitSlotPhase.Idle, SplitSlotPhase.Splitting) => true,
            (SplitSlotPhase.Splitting, SplitSlotPhase.Expanding) => true,
            (SplitSlotPhase.Splitting, SplitSlotPhase.Holding) => true,
            (SplitSlotPhase.Splitting, SplitSlotPhase.Collapsing) => true,
            (SplitSlotPhase.Splitting, SplitSlotPhase.Merging) => true,
            (SplitSlotPhase.Expanding, SplitSlotPhase.Holding) => true,
            (SplitSlotPhase.Expanding, SplitSlotPhase.Collapsing) => true,
            (SplitSlotPhase.Holding, SplitSlotPhase.Expanding) => true,
            (SplitSlotPhase.Holding, SplitSlotPhase.Collapsing) => true,
            (SplitSlotPhase.Holding, SplitSlotPhase.Merging) => true,
            (SplitSlotPhase.Collapsing, SplitSlotPhase.Merging) => true,
            (SplitSlotPhase.Collapsing, SplitSlotPhase.Expanding) => true, // 悬停打断收起
            (SplitSlotPhase.Merging, SplitSlotPhase.Closed) => true,
            _ => false
        };
    }
}
