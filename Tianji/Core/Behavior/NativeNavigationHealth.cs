namespace Tianji.Core.Behavior;

/// <summary>主桥只读导航快照；没有角色/场景或返回格式未知时，不能推断已经脱战。</summary>
public readonly record struct NativeNavigationHealth(bool World, bool Mounted, int ReadyIcons, bool Battle)
{
    public bool Ready => World && Mounted && ReadyIcons == 4;

    public static bool TryParse(string? text, out NativeNavigationHealth health)
    {
        health = default;
        if (text is not { Length: 9 } || text[0] != '4' || text[1] != '|' || text[3] != '|'
            || text[5] != '|' || text[7] != '|' || text[2] is not ('0' or '1')
            || text[4] is not ('0' or '1') || text[6] is < '0' or > '4' || text[8] is not ('0' or '1')) return false;
        health = new(text[2] == '1', text[4] == '1', text[6] - '0', text[8] == '1');
        return true;
    }
}

public readonly record struct NativeNavigationIdentity(int LoadRequest, uint Account, long SceneRevision, long BattleStartedAt);

/// <summary>纯时间/身份闸门；不查询、重载、创建控件或发包。一次加载最多消耗一次恢复机会。</summary>
public sealed class NativeNavigationHealthGate
{
    public const int InitialGraceMilliseconds = 15_000;
    public const int RemountGraceMilliseconds = 5_000;
    public const int IdleConfirmationMilliseconds = 1_500;
    private readonly int _initialGrace, _remountGrace, _idleConfirmation;
    private NativeNavigationIdentity _identity;
    private bool _hasIdentity, _everReady, _attempted;
    private long? _missingSince, _idleSince;

    public NativeNavigationHealthGate(int initialGraceMilliseconds = InitialGraceMilliseconds,
        int remountGraceMilliseconds = RemountGraceMilliseconds,
        int idleConfirmationMilliseconds = IdleConfirmationMilliseconds)
    {
        _initialGrace = Math.Max(0, initialGraceMilliseconds);
        _remountGrace = Math.Max(0, remountGraceMilliseconds);
        _idleConfirmation = Math.Max(0, idleConfirmationMilliseconds);
    }

    public bool Attempted => _attempted;
    public bool FaultConfirmed { get; private set; }

    // 只复用已成功加载过的极限144v1入口；其它scene整数的官方版本编码没有独立证据。
    public static bool CanRestoreScene(int scene, int version, int? loadedSceneCode) =>
        scene == 144 && version == 1 && loadedSceneCode == 144;

    /// <summary>确认连续缺失和连续空闲；忙碌时仅记录，不消耗恢复机会。</summary>
    public bool Observe(NativeNavigationIdentity identity, NativeNavigationHealth? health, long now, bool idle)
    {
        if (!_hasIdentity || identity != _identity)
        {
            bool sameLoad = _hasIdentity && identity.LoadRequest == _identity.LoadRequest && identity.Account == _identity.Account;
            _attempted = sameLoad && _attempted;
            _identity = identity;
            _hasIdentity = true;
            _everReady = false;
            _missingSince = _idleSince = null;
            FaultConfirmed = false;
        }
        if (_attempted) return false;
        if (health is not NativeNavigationHealth current || !current.World || current.Battle)
        {
            // AS战斗中可能按设计收起导航；未知状态也不能被当成已脱战。
            _missingSince = _idleSince = null;
            FaultConfirmed = false;
            return false;
        }
        if (current.Ready)
        {
            _everReady = true;
            _missingSince = _idleSince = null;
            FaultConfirmed = false;
            return false;
        }
        _missingSince ??= now;
        if (idle) _idleSince ??= now;
        else _idleSince = null;
        int grace = _everReady ? _remountGrace : _initialGrace;
        FaultConfirmed = now - _missingSince.Value >= grace;
        return FaultConfirmed && _idleSince is long since && now - since >= _idleConfirmation;
    }

    /// <summary>只在最终换Movie前用新鲜快照调用；身份/忙碌变化不消耗机会。</summary>
    public bool TryBeginRecovery(NativeNavigationIdentity identity, NativeNavigationHealth? health, long now, bool idle)
    {
        if (!Observe(identity, health, now, idle)) return false;
        _attempted = true;
        return true;
    }
}
