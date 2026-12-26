using Tianji.Core.Combat;
using static Tianji.Core.Diag.ClientDiagnostics;

namespace Tianji.Core.Diag;

internal readonly record struct BattlePlaybackObservation(int Match, uint Round, long SettledAt,
    long? MovieEndAt, long? ReadyAt);

[Flags]
internal enum BattleOpeningStep : byte { ResourceSent = 1, ResourceAck = 2, MovieEndSent = 4, FirstReady = 8 }

/// <summary>Numeric support evidence for a recent live match, independent of the replay recorder.</summary>
internal sealed class BattleSupportEvents
{
    private const long SlowPlaybackMs = 15_000; // 仅用于诊断采样，不参与播放控制。
    private static int _nextMatch;
    private int _match;
    private int _combatType;
    private long _startedAt;
    private uint _playbackRound;
    private long? _settledAt;
    private long? _movieEndAt;
    private BattlePlaybackObservation? _lastSlowPlayback;
    private BattleOpeningStep _openingSeen;
    private bool _hasRound;
    private bool _roundFailureRecorded;
    private long _resourceSentAt;

    public bool Active => _match != 0 && ClientDiagnostics.Enabled;
    internal int ActiveMatch => Active ? _match : 0;
    public long ResourceSentAt => Interlocked.Read(ref _resourceSentAt);

    public void Start(CombatModel model, StartResponse start, bool relay = false, bool resist = false,
        bool autoContinue = false, int animBlock = 0, bool replay = false)
    {
        _settledAt = _movieEndAt = null;
        _lastSlowPlayback = null;
        _openingSeen = 0;
        _hasRound = false;
        _roundFailureRecorded = false;
        Interlocked.Exchange(ref _resourceSentAt, 0);
        if (!ClientDiagnostics.Enabled) return;
        try
        {
            _match = Interlocked.Increment(ref _nextMatch);
            _startedAt = Environment.TickCount64;
            _combatType = start.CombatType;
            Record("battle_start", Fields(("match", _match), ("combatType", start.CombatType),
                ("mine", Team(model.MySpirits)), ("rival", Team(model.RivalSpirits)),
                ("mineVisual", VisualSettings(start.MyInfo)), ("rivalVisual", VisualSettings(start.RivalInfo)),
                ("environment", new { relay, resist, autoContinue, animBlock, replay })));
        }
        catch { }
    }

    public static void Refused(int code, string? message = null, bool inBattle = false)
    {
        if (!ClientDiagnostics.Enabled) return;
        try
        {
            Record("battle_start_refused", Fields(("code", code), ("inBattle", inBattle),
                ("message", string.IsNullOrWhiteSpace(message) ? null : (message.Length > 120 ? message[..120] : message))));
        }
        catch { }
    }

    /// <summary>本次运行中客户端实际发出的开战/匹配请求；用于判断拒绝回包对应哪次请求。</summary>
    public void Outgoing(uint cmd, bool inBattle)
    {
        if (!ClientDiagnostics.Enabled) return;
        try
        {
            Record("battle_outgoing", Fields(("cmd", "0x" + cmd.ToString("X6")), ("inBattle", inBattle),
                ("match", _match), ("elapsedMs", _match == 0 ? null : ElapsedMs)));
        }
        catch { }
    }

    public static void EmptyStartAck(bool inBattle, int bodyLength)
    {
        if (ClientDiagnostics.Enabled)
            Record("battle_start_empty_ack", Fields(("inBattle", inBattle), ("bodyLength", bodyLength)));
    }

    public void Skill(CombatModel model, byte index, uint skill, long? actionObservedAt = null)
    {
        if (!Active || skill is 0 or > ushort.MaxValue) return;
        try
        {
            var spirit = model.MySpirits.FirstOrDefault(s => s.Index == (index == 0 ? model.MyActiveIndex : index));
            Record("battle_skill", Fields(("match", _match), ("elapsedMs", ElapsedMs),
                ("round", model.Round), ("index", index), ("skill", skill),
                ("localActionMs", Environment.TickCount64 - actionObservedAt),
                ("pp", spirit is null ? null : CopyPp(spirit.Pps))));
        }
        catch { }
    }

    /// <summary>仅本机人工应急诊断；调用者只传受控门限/编号，不写账号、帧体或凭据。</summary>
    public void Emergency(CombatModel model, Dictionary<string, object?> fields)
    {
        if (!ClientDiagnostics.Enabled) return;
        try
        {
            fields["match"] = _match;
            fields["round"] = model.Round;
            fields["elapsedMs"] = _match == 0 ? null : ElapsedMs;
            Record("battle_emergency", fields);
        }
        catch { }
    }

    public void ActionAck(CombatModel model, int code, FightAck? ack, bool applied)
    {
        if (!Active || (code == 0 && ack?.ReqType != CombatSession.SkillTypeSkill)) return;
        try
        {
            Record("battle_action_ack", Fields(("match", _match), ("elapsedMs", ElapsedMs),
                ("round", model.Round), ("code", code), ("index", ack?.SpiritIndex),
                ("skillSlot", ack?.SkillIndex), ("ppLeft", ack?.PpLeft), ("applied", applied)));
        }
        catch { }
    }

    public void Swap(CombatModel model, ReplaceSpirit swap)
    {
        if (!Active) return;
        try
        {
            int side = Side(model, swap.Id);
            var team = side == 1 ? model.MySpirits : model.RivalSpirits;
            Record("battle_swap", Fields(("match", _match), ("elapsedMs", ElapsedMs),
                ("round", model.Round), ("side", side), ("from", swap.OldIndex), ("to", swap.NewIndex),
                ("spirit", side == 0 ? null : team.Where(s => s.Index == swap.NewIndex).Select(Spirit).FirstOrDefault())));
        }
        catch { }
    }

    public void MovieEndObserved(long now)
    {
        if (_settledAt is not null) _movieEndAt ??= now;
    }

    public void Opening(BattleOpeningStep step, long now, long? code = null)
    {
        if (!Active || _hasRound || (_openingSeen & step) != 0) return;
        _openingSeen |= step;
        if (step == BattleOpeningStep.ResourceSent) Interlocked.Exchange(ref _resourceSentAt, now);
        try
        {
            Record("battle_opening", Fields(("match", _match), ("elapsedMs", now - _startedAt),
                ("step", step.ToString()), ("code", code)));
        }
        catch { }
    }

    public BattlePlaybackObservation? SlowPlayback(long now)
    {
        if (_settledAt is { } settledAt && now - settledAt >= SlowPlaybackMs)
            return new(_match, _playbackRound, settledAt, _movieEndAt, null);
        if (_lastSlowPlayback is { ReadyAt: long readyAt } && now - readyAt <= 60_000)
            return _lastSlowPlayback;
        return null;
    }

    public void PlaybackReady(long now)
    {
        if (_settledAt is not { } settledAt) return;
        _settledAt = null;
        long? movieEndAt = _movieEndAt;
        _movieEndAt = null;
        long readyAfterMs = now - settledAt;
        if (readyAfterMs < SlowPlaybackMs || !Active) return;
        _lastSlowPlayback = new(_match, _playbackRound, settledAt, movieEndAt, now);

        try
        {
            Record("battle_playback_delay", Fields(("match", _match), ("round", _playbackRound),
                ("elapsedMs", now - _startedAt), ("readyAfterMs", readyAfterMs),
                ("movieEndObservedAfterMs", movieEndAt - settledAt)));
        }
        catch { }
    }

    public void Round(CombatModel model, FightResult result, long settledAt, long? decodeMs = null,
        long? receiveProcessMs = null, string? afterBattleGate = null)
    {
        if (!Active) return;
        _hasRound = true;
        bool finished = result.CombatResInfo is { Finished: not 0 };
        _playbackRound = result.Round;
        _settledAt = finished ? null : settledAt;
        _movieEndAt = null;
        try
        {
            int affectsLeft = 96;
            var attacks = result.Blocks.Select(b => b.Value).OfType<AttackResInfo>().Take(12).Select(a =>
            {
                var affected = a.AttackAffects
                    .Take(affectsLeft).Select(f =>
                    {
                        affectsLeft--;
                        return Fields(("side", Side(model, f.Id)), ("index", f.Index),
                            ("pp", f.IsPp ? CopyPp(f.PpVar) : null), ("stages", Stages(f.ProVars)),
                            ("buffs", f.BuffVars.Take(12).Select(b => (int)b.Id).ToArray()),
                            ("isPp", f.IsPp), ("hits", f.HpVar.HitTimes), ("hpDelta", f.HpVar.HpV), ("hpLeft", f.HpVar.HpLeft),
                            ("allHp", f.HasAllHp ? f.AllSpiritsHp.Take(6).ToArray() : null), ("restrain", f.RestrainType));
                    }).ToArray();
                uint skill = a.SkillType is (CombatSession.SkillTypeSkill or 5) && a.SkillId <= ushort.MaxValue
                    ? a.SkillId : 0;
                return Fields(("side", Side(model, a.OffenseId)), ("index", a.OffenseIndex), ("type", a.SkillType),
                    ("skill", skill), ("extraPp", a.MyUsePp != 0), ("weather", a.Weather),
                    ("skillBgFlag", a.SkillBgFlag), ("miss", a.IsMiss), ("affected", affected),
                    ("affectCount", a.AttackAffects.Count), ("affectsTruncated", affected.Length < a.AttackAffects.Count),
                    ("targetSide", Side(model, a.DefenseId)), ("targetIndex", a.DefenseIndex),
                    ("myHealingRate", a.MyDetreat), ("otherHealingRate", a.OtherDetreat),
                    ("myShield", a.MyProxy), ("otherShield", a.OtherProxy),
                    ("swapTo", a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6 ? a.SkillId : 0));
            }).ToArray();
            var buffs = result.Blocks.Select(b => b.Value).OfType<BuffAffect>().Take(12).Select(f =>
                Fields(("side", Side(model, f.Id)), ("index", f.Index), ("id", f.BuffId),
                    ("removed", f.IsRemove != 0), ("stages", Stages(f.ProVars)),
                    ("hits", f.HpVar.HitTimes), ("hpDelta", f.HpVar.HpV), ("hpLeft", f.HpVar.HpLeft),
                    ("otherHp", f.Other is { } other ? Fields(("side", Side(model, other.Id)), ("index", other.Index),
                        ("hits", other.HpVar.HitTimes), ("hpDelta", other.HpVar.HpV), ("hpLeft", other.HpVar.HpLeft)) : null))).ToArray();
            Record("battle_round", Fields(("match", _match), ("elapsedMs", ElapsedMs), ("round", result.Round),
                ("decodeMs", decodeMs), ("receiveProcessMs", receiveProcessMs),
                ("finished", finished), ("afterBattleGate", afterBattleGate),
                ("mineActive", model.MyActiveIndex), ("rivalActive", model.RivalActiveIndex),
                ("attacks", attacks), ("buffs", buffs),
                ("attackCount", result.Blocks.Count(b => b.Value is AttackResInfo)), ("buffCount", result.Blocks.Count(b => b.Value is BuffAffect)),
                ("mine", Team(model.MySpirits)), ("rival", Team(model.RivalSpirits))));
        }
        catch { }
        finally
        {
            if (finished)
            {
                try { ArchiveBattlePerformance(_match, _combatType, _startedAt, result.Round, false); }
                catch { }
                _match = 0;
            }
        }
    }

    public void Interrupted(uint round)
    {
        try
        {
            if (Active) Record("battle_interrupted", Fields(("match", _match), ("elapsedMs", ElapsedMs), ("round", round)));
        }
        catch { }
        finally
        {
            try { ArchiveBattlePerformance(_match, _combatType, _startedAt, round, true); }
            catch { }
            _match = 0;
            _settledAt = _movieEndAt = null;
        }
    }

    public void DecodeFailed(uint cmd, Exception error)
    {
        if (!ClientDiagnostics.Enabled || cmd is not (0x0B0001 or 0x0B0002 or 0x0B0003 or 0x0B0004 or 0x0B0007 or 0x0B0008))
            return;
        try
        {
            Record("battle_decode_failed", Fields(("match", _match), ("cmd", cmd)));
            if (cmd == 0x0B0004 && Active && !_roundFailureRecorded)
            {
                _roundFailureRecorded = true;
                RecordException(error, "battle_round_apply", fatal: false);
            }
        }
        catch { }
    }

    private long ElapsedMs => Environment.TickCount64 - _startedAt;

    private static int Side(CombatModel model, uint id) =>
        id == 0 ? 0 : id == model.MyUin ? 1 : id == model.RivalUin ? 2 : 0;

    private static object[] Team(IEnumerable<SpiritState> team) => team.Take(6).Select(Spirit).ToArray();

    private static object? VisualSettings(ObjCombatInfo? side) => side is null ? null :
        Fields(("petMode", side.CombatSpType), ("effectMode", side.CombatEfType), ("skins", side.Skins.Take(6).ToArray()));

    private static object Spirit(SpiritState s) =>
        Fields(("index", s.Index), ("species", s.Id <= ushort.MaxValue ? s.Id : 0), ("skills", s.SkillIds.ToArray()),
            ("pp", CopyPp(s.Pps)), ("ppKnown", s.PpKnown), ("stages", s.Stages.ToArray()), ("talent", s.TalentId),
            ("buffs", s.Buffs.Take(12).Select(b => Fields(("id", b.Id), ("type", b.BuffType),
                ("cause", b.Cause), ("source", (int)b.Source))).ToArray()),
            ("intensifyLock", s.IntensifyLock), ("immuneStatus", s.ImmuneStatus), ("immuneDebuff", s.ImmuneDebuff),
            ("extraPp", s.ExtraPp), ("immuneExpel", s.ImmuneExpel), ("shield", s.Shield),
            ("hp", s.Hp), ("maxHp", s.MaxHp), ("healingRate", s.HealingRate));

    private static int[] CopyPp(byte[] values) => values.Take(4).Select(p => (int)p).ToArray();

    private static short[] Stages(SpiritProps p) => [p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp, p.Crit];

}
