using System.Globalization;

namespace Tianji.Core.Behavior;

/// <summary>官方后台sign2成功后的只读结果；不含URL/Cookie，不可作为其他账号的凭证。</summary>
public readonly record struct FlashSessionRenewal(string Epoch, uint Account, string Key, uint Revision, int AgeMs)
{
    internal const int FreshWindowMs = 1_200_000;

    public bool FreshFor(uint account) => Account == account && account != 0 && Revision > 0 && AgeMs is >= 0 and < FreshWindowMs;

    public static bool TryParse(string? text, out FlashSessionRenewal state)
    {
        state = default;
        if (text is null || text.Length > 160) return false;
        var fields = text.Split('|');
        if (fields.Length != 5 || fields[0].Length > 24) return false;
        var epoch = fields[0].Split('-');
        if (epoch.Length != 2 || !uint.TryParse(epoch[0], NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !uint.TryParse(epoch[1], NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            !uint.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out uint account) ||
            account == 0 || fields[2].Length is not (40 or 64) || !fields[2].All(char.IsAsciiHexDigit) ||
            !uint.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out uint revision) || revision == 0 ||
            !int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out int age)) return false;
        state = new(fields[0], account, fields[2], revision, age);
        return true;
    }

    // 防止调试/字符串插值意外输出真实票据。
    public override string ToString() => $"FlashSessionRenewal(Revision={Revision}, AgeMs={AgeMs})";
}

/// <summary>同一游戏实例及登录会话内去重和复用。手动续签成功后不再复用旧Flash结果。</summary>
public sealed class FlashSessionRenewalTracker
{
    private string? _epoch;
    private uint _revision;
    private (FlashSessionRenewal State, long SucceededAt)? _candidate;
    private bool _canReuse;
    private long _manualSuccessAt = long.MinValue;
    private long _startedAt;
    private (uint Account, string Key)? _windowRenewal;
    private long _nextIdleCheck;
    private bool _idleRejected;

    public void Reset(long now = 0)
    {
        _epoch = null; _revision = 0; _candidate = null; _canReuse = false;
        _manualSuccessAt = long.MinValue; _startedAt = now; _windowRenewal = null;
        _nextIdleCheck = 0; _idleRejected = false;
    }
    public void ManualSucceeded(long now, uint account = 0, string? key = null)
    {
        _manualSuccessAt = now; _candidate = null; _canReuse = false; _idleRejected = false;
        _windowRenewal = account != 0 && key is not null ? (account, key) : null;
    }

    // Flash明确返回空/无效状态后，必须等它再次确认这张票据才允许复用。
    public void SuspendReuse() => _canReuse = false;

    // 仅供向官方申请续签。历史上确认过的更新不等于现在仍可拿它操作宠物。
    public string KeyForRenewal(uint account, string windowKey)
    {
        if (_candidate is { } last && last.State.Account == account) return last.State.Key;
        return _windowRenewal is { } renewed && renewed.Account == account ? renewed.Key : windowKey;
    }

    public string? FreshWindowKey(uint account, long now) =>
        _windowRenewal is { } renewed && renewed.Account == account && now >= _manualSuccessAt &&
        now - _manualSuccessAt < FlashSessionRenewal.FreshWindowMs ? renewed.Key : null;

    public bool NeedsConfirmation(uint account, long now)
    {
        if (account == 0 || _windowRenewal is { } renewed && renewed.Account != account) return true;
        if (_candidate is not null) return !TryUseLatest(account, now, out _);
        return now - Math.Max(_startedAt, _manualSuccessAt) >= FlashSessionRenewal.FreshWindowMs;
    }

    // 先留一分钟给游戏自己的定时续签。连接故障后至多每个正常周期再试一次。
    public bool TryStartIdleCheck(long now)
    {
        long latest = _candidate?.SucceededAt ?? Math.Max(_startedAt, _manualSuccessAt);
        if (_idleRejected || now < _nextIdleCheck || now - latest < FlashSessionRenewal.FreshWindowMs + 60_000L)
            return false;
        _nextIdleCheck = now + FlashSessionRenewal.FreshWindowMs;
        return true;
    }

    public void IdleRejected() => _idleRejected = true;

    public bool TryUseLatest(uint account, long now, out FlashSessionRenewal state)
    {
        state = default;
        if (!_canReuse || _candidate is not { } latest || !latest.State.FreshFor(account)) return false;
        long age = now - latest.SucceededAt;
        if (age is < 0 or >= FlashSessionRenewal.FreshWindowMs) return false;
        state = latest.State with { AgeMs = (int)age };
        return true;
    }

    public bool Observe(FlashSessionRenewal state, long readStartedAt, out bool newlyAccepted)
    {
        newlyAccepted = false;
        _canReuse = false;
        if (state.Account == 0 || state.Revision == 0 || state.AgeMs < 0) return false;
        if (_epoch != state.Epoch) { _epoch = state.Epoch; _revision = 0; _candidate = null; }
        if (state.Revision < _revision) return false;
        if (state.Revision > _revision)
        {
            _revision = state.Revision;
            // 使用读之前的时间，COM耗时只会让判断更保守，不能把旧成功误当新成功。
            long succeededAt = readStartedAt - state.AgeMs;
            if (succeededAt <= _manualSuccessAt) { _candidate = null; return false; }
            _candidate = (state, succeededAt);
            _windowRenewal = null;
            _idleRejected = false;
            _canReuse = true;
            newlyAccepted = true;
            return true;
        }
        if (_candidate is not { } before || before.State.Account != state.Account || before.State.Key != state.Key)
            return false;
        _candidate = (state, Math.Min(before.SucceededAt, readStartedAt - state.AgeMs));
        _canReuse = true;
        return true;
    }
}
