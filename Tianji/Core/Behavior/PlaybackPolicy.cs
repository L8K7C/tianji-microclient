namespace Tianji.Core.Behavior;

/// <summary>渲染策略落到宿主的预设：定时器精度 / 重绘节流 / 是否抬进程优先级。</summary>
public readonly record struct PlaybackPreset(string Name, int Quality, int TimerMs, int RepaintMs, bool BoostPriority);

/// <summary>渲染策略控制地图动画与宿主重绘。战斗动作倍率和插帧输出各自处理。</summary>
public static class PlaybackPolicy
{
    public static int SceneFrameRate(int frameRateMode) => frameRateMode switch { 1 => 42, 2 => 60, _ => 24 };

    public static int EffectivePresentationRate(int requestedRate, bool componentAvailable) =>
        componentAvailable && requestedRate is 48 or 60 ? requestedRate : 24;

    /// <summary>实战招式按所选倍率播放。回放保留快进和默认倍率下的画面档预设。</summary>
    public static decimal BattleSpeedForRate(int rate, decimal configuredSpeed = 1m, bool replaying = false, bool fastReplay = false)
    {
        if (replaying && fastReplay) return 4m;
        if (!replaying || configuredSpeed != 1m) return Math.Clamp(configuredSpeed, 1m, 4m);
        return rate switch { 48 => 1.10m, 60 => 1.20m, _ => 1m };
    }

    public static PlaybackPreset Resolve(int frameRateMode, int defaultQuality)
    {
        var quality = TheaterPolicy.FlashQuality(defaultQuality);
        return frameRateMode switch
        {
            1 => new PlaybackPreset("丝滑", quality, TimerMs: 1, RepaintMs: 16, BoostPriority: true),
            2 => new PlaybackPreset("极限", quality, TimerMs: 1, RepaintMs: 0, BoostPriority: true),
            _ => new PlaybackPreset("标准", quality, TimerMs: 0, RepaintMs: 33, BoostPriority: false),
        };
    }

    /// <summary>状态栏/诊断用的一行描述。</summary>
    public static string Describe(PlaybackPreset p) =>
        $"{p.Name}：画质 {TheaterPolicy.QualityName(p.Quality)} · 定时器 {(p.TimerMs == 0 ? "系统默认" : p.TimerMs + "ms")}" +
        $" · 重绘 {(p.RepaintMs == 0 ? "立即" : p.RepaintMs + "ms")}" +
        (p.BoostPriority ? " · 优先级 AboveNormal" : "");
}
