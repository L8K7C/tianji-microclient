namespace Tianji.Core.Behavior;

public enum RifeLoadProfile
{
    Economy,
    Balanced,
    Performance,
    Extreme
}

public enum GameFrameBackend
{
    Standard,
    NvidiaFlow,
    GpuBlocks,
    Lite
}

internal sealed class RifeRecovery
{
    private int _limit = 60;
    private long _retryAt;
    private long _last48FailureAt;
    private int _retry48Delay;
    private int _slowOutputSamples;

    public bool IsWaiting => _retryAt != 0;

    public void Suspend()
    {
        _limit = 24;
        _retryAt = 0;
        ResetOutputSamples();
    }

    public void Reset()
    {
        _limit = 60;
        _retryAt = 0;
        _last48FailureAt = 0;
        _retry48Delay = 0;
        ResetOutputSamples();
    }

    public int EffectiveRate(int requested, RifeLoadProfile load, long now)
    {
        if (_retryAt != 0 && now >= _retryAt)
        {
            _retryAt = 0;
            _limit = 48;
        }
        return Math.Min(requested, Math.Min(_limit, load == RifeLoadProfile.Economy ? 48 : 60));
    }

    public string OnSlow(int failedRate, long now)
    {
        ResetOutputSamples();
        _limit = 24;
        if (failedRate == 60)
        {
            _retryAt = now + 1200;
            return "暂用原画，稍后尝试 48 帧档";
        }
        _retry48Delay = _retry48Delay == 0 || now - _last48FailureAt > 30000
            ? 2000 : Math.Min(16000, _retry48Delay * 2);
        _last48FailureAt = now;
        _retryAt = now + _retry48Delay;
        return $"暂用原画，{_retry48Delay / 1000} 秒后自动重试 48 帧档";
    }

    public void ResetOutputSamples() => _slowOutputSamples = 0;

    public bool Observe60Output(double shownFps, double sourceFps)
    {
        // An idle source naturally presents fewer distinct frames. Only compare
        // with the 48 FPS path while the source is producing regular motion.
        if (_limit != 60 || sourceFps < 18 || shownFps >= 44)
        {
            ResetOutputSamples();
            return false;
        }
        if (++_slowOutputSamples < 3) return false;
        ResetOutputSamples();
        _limit = 48;
        return true;
    }
}
