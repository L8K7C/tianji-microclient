using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>锁定/戮影是本局目标身份；在场新目标历史、限时减疗与身份独立。只写展示，不改变真实强化或系数。</summary>
public sealed class PermanentTargetMarkMechanics(CombatModel model)
{
    public const uint LockSkill = 2435, EarthSkill = 2436, ColorSkill = 2437, RhythmSkill = 2970;
    public const ushort HunterTalent = 45;
    public const string Prefix = "permanent-target/", LockIcon = "ileana_lock", ShadowIcon = "slaughter_shadow";
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed record Mark(bool Certain, uint Round);
    private sealed record Reduction(Pet Source, uint End, bool Certain = true);
    private readonly Dictionary<(Pet Source, Pet Target), Mark> _locked = new(), _shadows = new();
    private readonly Dictionary<Pet, HashSet<Pet>> _rhythmTargets = new();
    private readonly Dictionary<Pet, Reduction> _reductions = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly Dictionary<Pet, int> _hp = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly HashSet<uint> _formalActors = new();
    private readonly Dictionary<Pet, uint> _actionRounds = new();
    private uint _round, _decision;
    private CombatCatalog? _catalog;
    private bool Known(uint u) => u != 0 && (u == model.MyUin || u == model.RivalUin);
    private IEnumerable<SpiritState> Team(uint u) => u == model.MyUin ? model.MySpirits : u == model.RivalUin ? model.RivalSpirits : Array.Empty<SpiritState>();
    private SpiritState? Find(Pet p) => Team(p.Uin).FirstOrDefault(s => s.Index == p.Index);
    private bool Retired(Pet p) => _left.TryGetValue(p, out uint until) && until >= _round && _field.GetValueOrDefault(p.Uin) != p.Index;
    private static bool RealHp(AttackAffect f) => f.HasHpReceipt();
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => RealHp(f) || f.HasAllHp || f.BuffVars.Count > 0
        || f.ImmunityVars.Count > 0 || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
    public void Reset()
    {
        ClearPublished(); _locked.Clear(); _shadows.Clear(); _rhythmTargets.Clear(); _reductions.Clear();
        _field.Clear(); _left.Clear(); _hp.Clear(); _seen.Clear(); _formalActors.Clear(); _actionRounds.Clear(); _round = _decision = 0; _catalog = null;
    }
    public void Begin()
    {
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (uint u in new[] { model.MyUin, model.RivalUin }) foreach (var sp in Team(u)) _hp[new(u, (byte)sp.Index)] = sp.Hp;
    }
    private void Enter(uint uid, byte next, bool explicitChange = false)
    {
        if (!Known(uid) || Find(new(uid, next)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid); if (old == next) return;
        var leaving = new Pet(uid, old); _left[leaving] = Math.Max(_round, model.Round) + 1;
        if (explicitChange) _left.Remove(new(uid, next));
        _field[uid] = next;
        // 只重置本次在场的“新目标”历史；不能用它删除双方换下仍保留的戮影/锁定。
        _rhythmTargets.Remove(leaving);
        foreach (var p in _reductions.Keys.ToArray()) if (p == leaving || _reductions[p].Source == leaving) _reductions[p] = _reductions[p] with { Certain = false };
    }
    public void OnReplace(ReplaceSpirit c) { if (_field.Count == 0) Begin(); Enter(c.Id, c.NewIndex, true); Publish(); }
    public bool BeginDecision(uint round) { _decision = Math.Max(_decision, round); return Publish(); }
    private void Lock(Pet source, Pet target, AttackResInfo a)
    {
        var effects = a.AttackAffects.Where(f => f.Id == target.Uin && f.Index == target.Index).ToArray();
        var key = (source, target);
        bool success = effects.Any(f => f.BuffVars.Any(b => b.Id == 13 && b.BuffType == 1));
        if (success)
        {
            // 同动作后到的成功证据撤销该动作候选；不能清除前面已确定的永久身份。
            if (_locked.TryGetValue(key, out var candidate) && !candidate.Certain && candidate.Round == _round) _locked.Remove(key);
            return;
        }
        // 135947 R2：NPC省略逐项失败明细，但本招必中束缚，目标头已给全异常/束缚免疫。
        // 仅采用本次已执行烬灭头的目标字段；不能拿NPC身份或回合末其他技能的掩码代替。
        bool failed = effects.Any(f => f.ImmunityVars.Any(i => i.ImmunityType == 2 && i.TypeId == 13))
            || (a.OtherImbuff & (0x8000 | (1 << 12))) != 0;
        if (_locked.TryGetValue(key, out var old) && old.Certain) return;
        _locked[key] = new(failed, _round);
    }
    private bool ConfirmedLock(Pet target) => _locked.Any(p => p.Key.Target == target && p.Value.Certain);
    internal RecoverySource? ReadReduction(uint owner, int index)
    {
        var target = new Pet(owner, (byte)index);
        if (!_reductions.TryGetValue(target, out var r) || !r.Certain || _hp.GetValueOrDefault(target) <= 0) return null;
        uint now = Math.Max(_round, _decision);
        return new(r.Source.Uin, r.Source.Index, EarthSkill, r.End > now ? r.End - now : 1u, percentDelta: -35);
    }
    private int EndHp(Pet p, AttackResInfo a)
    {
        int hp = _hp.GetValueOrDefault(p);
        foreach (var f in a.AttackAffects.Where(f => f.Id == p.Uin))
        { if (f.Index == p.Index && RealHp(f)) hp = f.HpVar.HpLeft; if (f.HasAllHp && f.AllSpiritsHp.Count >= p.Index) hp = f.AllSpiritsHp[p.Index - 1]; }
        return hp;
    }
    public void ObserveRound(FightResult frame, CombatCatalog? cat, Action<string>? trace = null,
        Func<AttackResInfo, int, bool>? observedImplicit = null)
    {
        if (frame.Round < _round || frame.Round < model.Round) return;
        if (_locked.Count == 0 && _shadows.Count == 0 && !model.MySpirits.Concat(model.RivalSpirits).Any(s => s.Id is 2810 or 3019)
            && !frame.Blocks.Any(b => b.Value is AttackResInfo { SkillId: LockSkill or EarthSkill or RhythmSkill })) return;
        if (_field.Count == 0) Begin(); _catalog = cat ?? _catalog;
        if (frame.Round != _round)
        {
            _round = frame.Round; _seen.Clear(); _formalActors.Clear();
            foreach (uint u in new[] { model.MyUin, model.RivalUin }) foreach (var sp in Team(u)) _hp[new(u, (byte)sp.Index)] = sp.Hp;
        }
        int attackOrder = 0;
        foreach (var b in frame.Blocks)
        {
            if (b.Value is BuffAffect buff) { ApplyBuff(buff); continue; }
            if (b.Value is not AttackResInfo a) continue;
            attackOrder++;
            if (!Known(a.OffenseId) || !_seen.Add(JsonSerializer.Serialize(a))) continue;
            var source = new Pet(a.OffenseId, a.OffenseIndex); var target = new Pet(a.DefenseId, a.DefenseIndex);
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) { _formalActors.Add(source.Uin); Enter(source.Uin, (byte)a.SkillId, true); Apply(a); continue; }
            if (Retired(source)) continue;
            bool executed = Executed(a) || observedImplicit?.Invoke(a, attackOrder) == true;
            bool formal = a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || executed);
            if (formal || a.SkillId == EarthSkill && a.SkillType == 5) _actionRounds[source] = _round;
            if (formal)
            {
                Enter(source.Uin, source.Index);
                if (Known(target.Uin) && target.Uin != source.Uin && !Retired(target)) Enter(target.Uin, target.Index);
            }
            bool primary = formal && _formalActors.Add(source.Uin) && a.SkillType == 1;
            bool validTarget = Known(target.Uin) && target.Uin != source.Uin && Find(target) is { Id: > 0 } && !Retired(target);
            if (validTarget && executed && a.SkillType is 1 or 5 && _hp.GetValueOrDefault(source) > 0)
            {
                // 烬灭的束缚/锁定属于必中前半段，不能被威力miss否掉。
                if (a.SkillId == LockSkill) Lock(source, target, a);
                // 戮影只按实际使用杀戮律动的本次在场新目标判定；标记不要求觉醒。
                if (a.SkillId == RhythmSkill && primary && _hp.GetValueOrDefault(target) > 0)
                {
                    if (!_rhythmTargets.TryGetValue(source, out var targets)) _rhythmTargets[source] = targets = new();
                    if (targets.Add(target)) _shadows.TryAdd((source, target), new(true, _round));
                }
                // NPC可能不发束缚失败明细；本招头的65%是减疗已生效的直接证据，不据此伪造永久锁定身份。
                if (a.SkillId == EarthSkill && primary && !a.IsMiss && (ConfirmedLock(target) || a.OtherDetreat == 65) && EndHp(target, a) > 0)
                    _reductions[target] = new(source, _round + 4);
            }
            Apply(a);
        }
        foreach (var p in _reductions.Keys.ToArray()) if (_hp.GetValueOrDefault(p) <= 0 || _hp.GetValueOrDefault(_reductions[p].Source) <= 0) _reductions[p] = _reductions[p] with { Certain = false };
        Publish(); trace?.Invoke($"permanent-target round={_round} lock={_locked.Count} shadow={_shadows.Count}");
    }
    private void Apply(AttackResInfo a)
    {
        foreach (var f in a.AttackAffects)
        {
            if (RealHp(f)) _hp[new(f.Id, f.Index)] = f.HpVar.HpLeft;
            if (f.HasAllHp) for (int i = 0; i < Math.Min(6, f.AllSpiritsHp.Count); i++) _hp[new(f.Id, (byte)(i + 1))] = f.AllSpiritsHp[i];
        }
    }
    private void ApplyBuff(BuffAffect b)
    { if (b.HasHpReceipt()) _hp[new(b.Id, b.Index)] = b.HpVar.HpLeft; if (b.Other is { } other) ApplyBuff(other); }
    private string Name(Pet p) => (p.Uin == model.MyUin ? "我方" : "对方") + "#" + p.Index + " " + (_catalog?.Spirit(Find(p)?.Id ?? 0)?.Name ?? "宠物");
    private string Hunter(Pet p)
    {
        var sp = Find(p);
        if (BloodRules.HasAwakenedTalent(sp, HunterTalent))
            return Name(p) + "：戮影猎手已觉醒；物攻<1级按隐藏1级，物攻≥1级保留原等级，不再额外加1级。";
        return Name(p) + (sp is { TalentId: 0 } ? "：觉醒未确认；以下血脉收益仅在已觉醒时成立。" : "：本局未觉醒戮影猎手，标记仍保留，隐藏物攻等血脉收益不启用。");
    }
    private void ClearPublished()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) foreach (var k in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(k);
    }
    private bool Publish()
    {
        string Published() => string.Join('|', model.MySpirits.Concat(model.RivalSpirits).SelectMany(s => s.TalentDisplayMarks.Where(p => p.Key.StartsWith(Prefix, StringComparison.Ordinal))).Select(p => p.Value.ToString()));
        string before = Published(); ClearPublished(); uint now = Math.Max(_round, _decision);
        foreach (var p in _reductions.Where(p => p.Value.End <= _actionRounds.GetValueOrDefault(p.Value.Source)).Select(p => p.Key).ToArray()) _reductions.Remove(p);
        foreach (var group in _locked.Where(p => p.Value.Certain).GroupBy(p => p.Key.Target))
        {
            if (Find(group.Key) is not { } target) continue;
            string tip = "锁定（烬灭响绝）\n本局永久；双方换下、阵亡均不抹去身份，新局清除。\n来源：" + string.Join("、", group.Select(p => Name(p.Key.Source)).Distinct());
            tip += "\n沉彩飞光攻击该目标时按隐藏1级物攻；与先手条件叠加时按2级，不改面板强化。";
            tip += "\n天动地坼命中该目标：35%持续减疗4回合；主动miss不触发，后手也能生效。";
            if (_reductions.TryGetValue(group.Key, out var r) && !r.Certain) tip += "\n天动减疗退场后的实际存续未确认。";
            target.TalentDisplayMarks[Prefix + "lock"] = new(LockIcon, tip, HoverOnly: false, Summary: "锁定");
        }
        foreach (var group in _shadows.GroupBy(p => p.Key.Target))
        {
            if (Find(group.Key) is not { } target) continue;
            string tip = "撕裂印记（戮影·杀戮律动）\n本局永久；双方换下、阵亡均不抹去身份，新局清除。\n" + string.Join("\n", group.Select(p => Hunter(p.Key.Source)));
            tip += "\n已觉醒戮影猎手：主动使用威力技能攻击该目标时，物攻低于1级则按1级计算并回复自身25点精力。";
            tip += "\n威力伤害提升随目标已损精力变化（上限40%）；目标≤半血时，主动威力技能必中。";
            target.TalentDisplayMarks[Prefix + "shadow"] = new(ShadowIcon, tip, HoverOnly: false, Summary: "撕裂");
        }
        foreach (var (p, r) in _reductions)
        {
            if (!r.Certain || _hp.GetValueOrDefault(p) <= 0 || Find(p) is not { } sp) continue;
            int remaining = Math.Max(1, (int)r.End - (int)now);
            sp.TalentDisplayMarks[Prefix + "earth-healing"] = new("healing_down", "天动地坼：回复效果降低35%\n剩余" + remaining + "回合" + (r.End <= now ? "（到施放方实际结算结束）" : "（含施放当回合）") + "\n隐式结算不刷新4回合起点\n来源：" + Name(r.Source), remaining.ToString(), false, "天动减疗" + remaining + "回合");
        }
        return before != Published();
    }
}
