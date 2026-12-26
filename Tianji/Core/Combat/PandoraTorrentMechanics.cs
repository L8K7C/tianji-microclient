using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>湮沦暗涌的目标定额减疗，以及从首段下一回合开始的三次播报。</summary>
public sealed class PandoraTorrentMechanics
{
    public const uint Skill = 3911;
    // 通用healing_down会在协议百分比已知时被界面隐藏；定额减疗独立显示，使用现有文字chip兜底。
    public const string TargetMark = "pandora_healing_flat";
    internal const string SettledMark = "pandora_healing_flat_settled";
    internal const string Prefix = "pandora-torrent/healing/";
    private readonly CombatModel _model;
    private readonly ContinuationMechanics _continuations;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Head(Pet Source, byte Type, uint Skill, Pet Target);
    private readonly record struct Chain(uint Round, int Phase);
    private sealed record Effect(Pet Target, uint Started, uint Until, int Version, bool Settled = false);
    private sealed class Observation
    {
        public Chain Before;
        public int SourceVersion, TargetVersion;
        public bool Primary, ValidTarget, Execution, Cost, EnemyHeal, EnemyDamage, CasterHeal, EndEvasion, Miss;
        public readonly Dictionary<Pet, int> Hp = new();
        public readonly HashSet<string> Affects = new(StringComparer.Ordinal);
    }
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, int> _versions = new(), _hp = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly Dictionary<(uint Uin, byte From, byte To), uint> _notices = new();
    private readonly Dictionary<Pet, Chain> _chains = new();
    private readonly Dictionary<Pet, Effect> _effects = new();
    private readonly Dictionary<Head, Observation> _observations = new();
    private readonly Dictionary<uint, Head> _first = new();
    private readonly HashSet<Head> _entries = new();
    private readonly HashSet<uint> _settled = new();
    private readonly HashSet<(string Body, bool ConfirmedOpening)> _blocks = new();
    private readonly List<ContinuationEffectNotice> _effectNotices = new();
    private uint _round, _decision;
    private ContinuationCutoff? _cutoff;

    public PandoraTorrentMechanics(CombatModel model, ContinuationMechanics continuations)
        => (_model, _continuations) = (model, continuations);
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet p) => p.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, p.Index)
        : p.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, p.Index) : null;
    private int Version(Pet p) => _versions.GetValueOrDefault(p);
    private bool Alive(Pet p) => Find(p) is { Id: > 0 } && _hp.GetValueOrDefault(p) > 0;
    private bool Retired(Pet p) => _left.TryGetValue(p, out uint until) && until >= _round;
    private static Head Key(AttackResInfo a) => new(new(a.OffenseId, a.OffenseIndex), a.SkillType, a.SkillId,
        new(a.DefenseId, a.DefenseIndex));
    private static bool RealHp(AttackAffect a) => a.HasHpReceipt();
    private static bool RealEffect(AttackAffect a) => RealHp(a) || a.HasAllHp || a.BuffVars.Count > 0
        || a.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0);
    private static bool Pending(Chain c, uint round) => c.Phase is 1 or 2 && c.Round + 1 == round;

    public void Reset()
    {
        _field.Clear(); _versions.Clear(); _hp.Clear(); _left.Clear(); _notices.Clear(); _chains.Clear();
        _effects.Clear(); _observations.Clear(); _first.Clear(); _entries.Clear(); _settled.Clear(); _blocks.Clear();
        _effectNotices.Clear();
        _round = _decision = 0;
        _cutoff = null;
        Publish();
    }
    public void Begin()
    {
        foreach (var sp in _model.MySpirits) _hp[new(_model.MyUin, (byte)sp.Index)] = sp.Hp;
        foreach (var sp in _model.RivalSpirits) _hp[new(_model.RivalUin, (byte)sp.Index)] = sp.Hp;
        _field[_model.MyUin] = (byte)_model.MyActiveIndex;
        _field[_model.RivalUin] = (byte)_model.RivalActiveIndex;
    }
    private void Enter(uint uid, byte index)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == index) return;
        if (old > 0)
        {
            var leaving = new Pet(uid, old);
            _versions[leaving] = Version(leaving) + 1;
            _chains.Remove(leaving);
            _effects.Remove(leaving); // 11-15用户实测：施放者换下也立即解除目标减疗。
            RemoveTarget(leaving);
        }
        _field[uid] = index;
    }
    private void Replace(uint uid, byte from, byte to)
    {
        if (!Known(uid) || to is < 1 or > 6 || Find(new(uid, to)) is not { Id: > 0 }) return;
        // 084531实录R2的type2头已经是新槽位2，不能用from==to认定没有换宠。
        byte leaving = _field.GetValueOrDefault(uid, from);
        if (leaving == to) return;
        if (leaving > 0) _left[new(uid, leaving)] = Math.Max(_round, _model.Round) + 1;
        _left.Remove(new(uid, to));
        Enter(uid, to);
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (cs.OldIndex != cs.NewIndex && Known(cs.Id))
        {
            _notices[(cs.Id, cs.OldIndex, cs.NewIndex)] = Math.Max(_round, _model.Round) + 1;
            _notices[(cs.Id, cs.NewIndex, cs.NewIndex)] = Math.Max(_round, _model.Round) + 1;
        }
        Replace(cs.Id, cs.OldIndex, cs.NewIndex);
        Publish();
    }
    public bool BeginDecision(uint round)
    {
        _decision = Math.Max(_decision, round);
        return Publish();
    }
    private void RemoveTarget(Pet target)
    {
        foreach (var source in _effects.Where(p => p.Value.Target == target).Select(p => p.Key).ToArray())
            _effects.Remove(source);
    }
    private void Hp(Pet pet, int hp, object receipt, bool team = false)
    {
        if (!Known(pet.Uin) || pet.Index is < 1 or > 6) return;
        if (hp == 0 && _cutoff?.Recovered(receipt, pet.Index, team) == true) return;
        if (hp == 0 && _hp.GetValueOrDefault(pet) > 0)
        {
            _versions[pet] = Version(pet) + 1;
            _chains.Remove(pet);
            RemoveTarget(pet);
        }
        _hp[pet] = hp;
    }
    private void Apply(AttackAffect a)
    {
        if (RealHp(a)) Hp(new(a.Id, a.Index), a.HpVar.HpLeft, a);
        if (a.HasAllHp)
            for (int i = 0; i < Math.Min(6, a.AllSpiritsHp.Count); i++) Hp(new(a.Id, (byte)(i + 1)), a.AllSpiritsHp[i], a, team: true);
    }
    private void Buff(BuffAffect a)
    {
        if (a.HasHpReceipt()) Hp(new(a.Id, a.Index), a.HpVar.HpLeft, a);
        if (a.Other is { } other) Buff(other);
    }

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        _effectNotices.Clear();
        if (result.Round < _round || result.Round < _model.Round) return;
        if (_field.Count == 0) Begin();
        if (result.Round > _round)
        {
            if (_cutoff?.Interrupted == true && result.Round == _round + 1)
                foreach (var (source, chain) in _chains.ToArray())
                    if (Pending(chain, _round))
                        _chains[source] = chain with { Round = _round };
            _round = result.Round; _observations.Clear(); _first.Clear(); _entries.Clear(); _settled.Clear(); _blocks.Clear();
            foreach (var p in _left.Where(p => p.Value < _round).Select(p => p.Key).ToArray()) _left.Remove(p);
            foreach (var p in _notices.Where(p => p.Value < _round).Select(p => p.Key).ToArray()) _notices.Remove(p);
        }
        _cutoff = result.ReportCutoff;
        int actionOrder = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is AttackResInfo) actionOrder++;
            // 185951：无相邻队友时首段可以完全没有精力明细。完整回合也可能在空头之后才确认主动。
            bool confirmedOpening = block.Value is AttackResInfo { SkillId: Skill, SkillType: 1, IsMiss: false } opening
                && (opening.AttackAffects.Count == 0 || CombatModel.IsPpOnlySupplement(opening))
                && _continuations.IsConfirmedOpening(opening, actionOrder);
            if (!_blocks.Add((JsonSerializer.Serialize(block.Value), confirmedOpening))) continue;
            if (block.Value is BuffAffect buff) { Buff(buff); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId)) continue;
            Head head = Key(a);
            bool retired = Retired(head.Source) && _field.GetValueOrDefault(a.OffenseId) != a.OffenseIndex;
            bool real = a.AttackAffects.Any(RealEffect);
            // 纯PP/空通知不能把旧宠带回场；相同动作补帧也不能重做换宠边界。
            if (a.SkillType is >= 1 and <= 4 && _entries.Add(head))
            {
                if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6)
                {
                    if (!_notices.TryGetValue((a.OffenseId, a.OffenseIndex, (byte)a.SkillId), out uint until) || until < _round)
                        Replace(a.OffenseId, a.OffenseIndex, (byte)a.SkillId);
                }
                else if (real && !retired) Enter(a.OffenseId, a.OffenseIndex);
                if (real && !Retired(head.Target)) Enter(a.DefenseId, a.DefenseIndex);
            }
            if (!retired && a.SkillType is >= 1 and <= 4) _first.TryAdd(a.OffenseId, head);
            // 用户224709实测：首段当场生效，后两轮续段仍减疗；第四轮施放方行动后才解除。
            // 同招主动重开只刷新目标减疗。真正的第2、3段可以同时带出本轮减疗结算。
            ContinuationEffectNotice? finalNotice = null;
            if (!retired && a.SkillType is >= 1 and <= 4 && (a.SkillType != 1 || real || a.IsMiss || confirmedOpening)
                && _settled.Add(a.OffenseId))
                foreach (var (source, effect) in _effects.Where(p => p.Key.Uin == a.OffenseId).ToArray())
                {
                    if (effect.Until <= _round) _effects.Remove(source);
                    if (source != head.Source || a.SkillType is not (1 or 3) || _round <= effect.Started
                        || _round > effect.Until || a.SkillType == 1 && a.SkillId == Skill) continue;
                    var notice = new ContinuationEffectNotice(_round, actionOrder, source.Uin, source.Index, Skill, (int)(_round - effect.Started))
                        { CutoffCause = a, CutoffTarget = (effect.Target.Uin, effect.Target.Index) };
                    if (_round < effect.Until) _effectNotices.Add(notice);
                    else if (_cutoff?.AllowsNotice(notice) != false)
                    {
                        _effects[source] = effect with { Settled = true };
                        finalNotice = notice;
                    }
                }
            if (a.SkillId != Skill || a.SkillType is not (1 or 5))
            {
                foreach (var af in a.AttackAffects) Apply(af);
                // 主动招可能刚好击败首段目标。先处理血量，再决定是否播最后一次。
                if (finalNotice is not null && _effects.ContainsKey(head.Source)) _effectNotices.Add(finalNotice);
                continue;
            }
            if (!_observations.TryGetValue(head, out var o))
            {
                o = new Observation { Before = _chains.GetValueOrDefault(head.Source),
                    SourceVersion = Version(head.Source), TargetVersion = Version(head.Target),
                    Primary = !retired && a.SkillType == 1 && _first.GetValueOrDefault(a.OffenseId) == head,
                    ValidTarget = Known(a.DefenseId) && a.DefenseId != a.OffenseId
                        && _field.GetValueOrDefault(a.DefenseId) == a.DefenseIndex };
                foreach (var hp in _hp) o.Hp[hp.Key] = hp.Value;
                _observations.Add(head, o);
            }
            o.Miss |= a.IsMiss;
            o.Execution |= confirmedOpening;
            foreach (var af in a.AttackAffects)
            {
                if (!o.Affects.Add(JsonSerializer.Serialize(af))) continue;
                o.Execution |= RealEffect(af);
                if (RealHp(af))
                {
                    var pet = new Pet(af.Id, af.Index);
                    int before = o.Hp.GetValueOrDefault(pet), after = af.HpVar.HpLeft;
                    if (pet == head.Target)
                    { o.EnemyHeal |= af.HpVar.HpV > 0; o.EnemyDamage |= af.HpVar.HpV < 0 || after < before; }
                    if (pet == head.Source) o.CasterHeal |= af.HpVar.HpV > 0;
                    if (pet.Uin == head.Source.Uin && Math.Abs(pet.Index - head.Source.Index) == 1)
                        o.Cost |= after > 0 && (before - after is > 0 and <= 40 || af.HpVar.HpV is >= -40 and < 0);
                    o.Hp[pet] = after;
                }
                if (af.Id == head.Source.Uin && Math.Abs(af.Index - head.Source.Index) == 1 && af.ProVars.Dp < 0)
                    o.EndEvasion = true;
                if (af.HasAllHp)
                    for (int i = 0; i < Math.Min(6, af.AllSpiritsHp.Count); i++)
                    {
                        var pet = new Pet(af.Id, (byte)(i + 1));
                        int after = af.AllSpiritsHp[i];
                        if (af.Id == head.Source.Uin && Math.Abs(pet.Index - head.Source.Index) == 1)
                            o.Cost |= after > 0 && o.Hp.GetValueOrDefault(pet) - after is > 0 and <= 40;
                        o.Hp[pet] = after;
                    }
                Apply(af);
            }
            if (retired || !Alive(head.Source) || Version(head.Source) != o.SourceVersion) continue;
            bool pending = Pending(o.Before, _round);
            // 续段伤害块可能同时带出对手被动回血；不能把同块的任意正HP当新首段。
            bool start = o.Cost || o.EnemyHeal && !o.EnemyDamage;
            bool continued = o.EnemyDamage && o.CasterHeal || o.Before.Phase == 2 && o.EndEvasion;
            // 尚未确认的空头只登记候选链，后续的伤害回血不反推首段。
            if (!o.Execution)
            {
                if (o.Primary && !pending) _chains[head.Source] = new(_round, 1);
                continue;
            }
            if (o.Miss && _effects.TryGetValue(head.Source, out var failed) && failed.Started == _round)
                _effects.Remove(head.Source);
            // 同侧首type1也可能是续段。证据不足的半块先等补帧，不提前发布/刷新。
            if (confirmedOpening || o.Primary && (start || !pending && !continued))
            {
                _chains[head.Source] = new(_round, 1);
                if (!o.Miss && o.ValidTarget && Alive(head.Target) && Version(head.Target) == o.TargetVersion
                    && _field.GetValueOrDefault(head.Target.Uin) == head.Target.Index)
                    _effects[head.Source] = new(head.Target, _round, _round + 3, o.TargetVersion);
            }
            else if (pending && (continued || !o.Primary))
            {
                _chains[head.Source] = new(_round, o.Before.Phase + 1);
                if (_effects.TryGetValue(head.Source, out var ongoing) && ongoing.Target == head.Target
                    && ongoing.Started < _round && _round < ongoing.Until && !_effectNotices.Any(n => n.OwnerUin == head.Source.Uin
                        && n.SourceIndex == head.Source.Index))
                    _effectNotices.Add(new(_round, actionOrder, head.Source.Uin, head.Source.Index, Skill, (int)(_round - ongoing.Started)));
            }
        }
        Publish();
        trace?.Invoke($"pandora-torrent round={_round} targets={_effects.Count}");
    }

    internal IEnumerable<ContinuationEffectNotice> EffectNotices(uint round) => _effectNotices.Where(n => n.Round == round);

    private bool Publish()
    {
        uint current = Math.Max(_round, _decision);
        foreach (var p in _effects.Where(p => !Alive(p.Value.Target)
            || Version(p.Value.Target) != p.Value.Version || p.Value.Settled && current > p.Value.Until)
            .Select(p => p.Key).ToArray()) _effects.Remove(p);
        bool changed = false;
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
        {
            uint uid = _model.MySpirits.Contains(sp) ? _model.MyUin : _model.RivalUin;
            var pet = new Pet(uid, (byte)sp.Index);
            var desired = new Dictionary<string, TalentDisplayMark>(StringComparer.Ordinal);
            foreach (var p in _effects.Where(p => p.Value.Target == pet))
            {
                string key = Prefix + p.Key.Uin + "/" + p.Key.Index;
                if (p.Value.Settled)
                {
                    // 仅展示本轮结算；回血反校等机制不再读取这次减疗。
                    desired[key] = new(SettledMark, "湮沦暗涌：本回合定额减疗已结算", "1", HoverOnly: false, Summary: "回复-60点·1回合");
                    continue;
                }
                uint turns = p.Value.Until > _round ? p.Value.Until - _round : 1;
                string duration = p.Value.Until > current ? $"剩余{turns}回合" : "本回合施放方行动后解除";
                string tip = $"定额减疗：每次回复精力降低60点（最低1点）\n{duration}\n施放方或目标换下后失效\n来源：湮沦暗涌·{(p.Key.Uin == _model.MyUin ? "我方" : "对方")}第{p.Key.Index}位（按首段动作推断）";
                desired[key] = new(TargetMark, tip, turns.ToString(), HoverOnly: false,
                    Summary: $"回复-60点·{turns}回合")
                { FlatHealingReduction = true, HealingSourceUin = p.Key.Uin, HealingSourceIndex = p.Key.Index,
                    HealingExpiresAfterSourceAction = p.Value.Until };
            }
            foreach (string key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal) && !desired.ContainsKey(k)).ToArray())
                changed |= sp.TalentDisplayMarks.Remove(key);
            foreach (var p in desired)
                if (!sp.TalentDisplayMarks.TryGetValue(p.Key, out var old) || old != p.Value)
                { sp.TalentDisplayMarks[p.Key] = p.Value; changed = true; }
        }
        return changed;
    }
}
