using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>
/// 螣岚的灵引只读展示。按用户完整解析观察主动使用、首格变化及技能引爆。
/// 层数只能从结算推导。确定持有才显示标记，所有可能分配一致才显示数字。
/// 不修改真实HP/PP/强化或发送封包。
/// </summary>
public sealed class SpiritLureMechanics
{
    public const uint Species = 3277, Night = 3598, Ruin = 3599, Wither = 3600, Dragon = 3601, Snake = 3602;
    public const ushort Talent = 101;
    private const string MarkKey = "spirit_lure";
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed class Shadow { public int Hp, MaxHp; public bool Guard, PpsSettled; public int[] Stages = new int[8]; public byte[]? Pps; }
    // 同一方六个目标位共享六层。每个候选完整保存一次分配，转移时不拼接不同候选。
    private readonly record struct Allocation(int Slots, int Total)
    {
        internal int At(byte slot) => (Slots >> (3 * (slot - 1))) & 7;
        internal Allocation With(byte slot, int layers)
        {
            int shift = 3 * (slot - 1);
            return new((Slots & ~(7 << shift)) | (layers << shift), Total - At(slot) + layers);
        }
        internal Allocation Gain(byte slot, int amount) => With(slot, At(slot) + Math.Min(amount, 6 - Total));
        internal Allocation Gather(byte slot) => default(Allocation).With(slot, Total);
    }
    private static readonly HashSet<Allocation> EmptyTeam = [default(Allocation)];
    private readonly Dictionary<uint, HashSet<Allocation>> _allocations = new();
    private readonly Dictionary<Pet, Shadow> _before = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<Pet, uint> _left = new();
    private readonly Dictionary<Pet, (uint From, uint Until)> _entryWindows = new();
    private readonly Dictionary<Pet, uint> _nightGuardUntil = new();
    private readonly Dictionary<Pet, (uint Round, uint Skill)> _ownResets = new();
    private readonly Dictionary<Pet, uint> _stageTailRounds = new();
    private readonly Dictionary<(Pet Pet, uint Skill), (uint Start, uint Until)> _chains = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<(Pet Pet, uint Skill, Pet Target)> _effects = new();
    private readonly HashSet<(Pet Pet, uint Skill, Pet Target)> _activeEffects = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _heads = new(StringComparer.Ordinal);
    private readonly HashSet<string> _affects = new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _damaged = new();
    // 暗殒灭在灵引≥3层时让目标受到的威力伤害提高 25%+15%×(灵引-3)（最多40%），持续到原目标换下。
    private readonly Dictionary<Pet, int> _vulnerable = new();
    private readonly HashSet<(Pet Owner, uint Skill, Pet Attacker)> _sacrifices = new();
    private readonly record struct UseRequest(Pet Pet, uint Species, uint Round, uint Skill, int Entry);
    private readonly List<UseRequest> _requestedUses = new();
    private readonly HashSet<UseRequest> _acknowledgedUses = new(), _confirmedUses = new();
    private readonly HashSet<(Pet Pet, byte Slot, uint Skill, byte Pp)> _seenUseAcks = new();
    private readonly HashSet<(Pet Pet, uint Skill)> _type1Uses = new();
    private readonly Dictionary<Pet, int> _useEntries = new();
    private DateTime _useBattle;
    private uint _useOwner;
    private bool _useEvidenceOverflow;
    private uint _round;

    public SpiritLureMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private uint Enemy(uint uid) => uid == _model.MyUin ? _model.RivalUin : _model.MyUin;
    private SpiritState? Find(Pet p) => p.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, p.Index)
        : p.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, p.Index) : null;
    private int Blood(Pet p) => Find(p) is { } sp && BloodRules.HasAwakenedTalent(sp, Talent) ? 2
        : p.Uin == _model.RivalUin && Find(p) is { Id: Species, TalentId: 0 } ? 1 : 0;
    private HashSet<Allocation> Team(uint uid) => _allocations.GetValueOrDefault(uid, EmptyTeam);
    private bool Pending(Pet p, uint skill) => _chains.TryGetValue((p, skill), out var c) && c.Start < _round && c.Until >= _round;
    private bool Retired(AttackResInfo a) => a.SkillType != 2 && _left.ContainsKey(new(a.OffenseId, a.OffenseIndex))
        && _field.GetValueOrDefault(a.OffenseId) != a.OffenseIndex;
    private static bool Execution(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(af => af.HasAllHp || af.HpVar.HitTimes > 0
        || !af.IsPp && (af.HpVar.HpV != 0 || af.BuffVars.Count > 0
            || af.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0)));

    public void Reset()
    {
        // 暗殒灭的威力易伤只持续到原目标换下，不能跨局保留；旧摘要/候选读数一起清掉。
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith("spirit_lure", StringComparison.Ordinal)).ToArray())
                sp.TalentDisplayMarks.Remove(key);
        _vulnerable.Clear();
        _allocations.Clear(); _before.Clear(); _field.Clear(); _left.Clear(); _entryWindows.Clear(); _nightGuardUntil.Clear(); _ownResets.Clear(); _stageTailRounds.Clear(); _chains.Clear();
        _choices.Clear(); _actors.Clear(); _effects.Clear(); _activeEffects.Clear(); _blocks.Clear(); _heads.Clear(); _affects.Clear(); _damaged.Clear(); _sacrifices.Clear(); _round = 0;
        ClearUseEvidence(); _useEntries.Clear(); _type1Uses.Clear();
    }

    private void ClearUseEvidence()
    {
        _requestedUses.Clear(); _acknowledgedUses.Clear(); _confirmedUses.Clear(); _seenUseAcks.Clear();
        _useBattle = _model.StartedAt; _useOwner = _model.MyUin; _useEvidenceOverflow = false;
    }

    private void EnsureUseEvidenceBattle()
    {
        if (_useBattle != _model.StartedAt || _useOwner != _model.MyUin) ClearUseEvidence();
    }

    /// <summary>只记录本方实际上行请求的预期结算轮；本地乐观扣PP本身不构成主动重施证据。</summary>
    public void NoteRequestedUse(byte index, uint skill)
    {
        EnsureUseEvidenceBattle();
        var pet = new Pet(_model.MyUin, index);
        if (_useEvidenceOverflow || _useBattle == default || skill is not (Ruin or Wither)
            || Find(pet) is not { Id: Species } sp || !sp.SkillIds.Contains((ushort)skill)) return;
        var request = new UseRequest(pet, sp.Id, _model.Round + 1, skill, _useEntries.GetValueOrDefault(pet));
        if (_requestedUses.Contains(request)) return;
        // 保留旧未配对请求作迟到回执的歧义边界；不淘汰后把旧ACK误配给新轮。
        if (_requestedUses.Count >= 128) { _useEvidenceOverflow = true; return; }
        _requestedUses.Add(request);
    }

    /// <summary>仅在code=0且本方技能ACK已解码应用后调用。无请求、多候选、旧入场或已处理动作均不回溯造精确值。</summary>
    public bool NoteConfirmedUse(byte index, byte skillSlot, byte ppLeft)
    {
        EnsureUseEvidenceBattle();
        var pet = new Pet(_model.MyUin, index);
        if (_useEvidenceOverflow || _useBattle == default || skillSlot is < 1 or > 4 || Find(pet) is not { Id: Species } sp) return false;
        uint skill = sp.SkillIds[skillSlot - 1];
        if (skill is not (Ruin or Wither) || _seenUseAcks.Contains((pet, skillSlot, skill, ppLeft))) return false;
        var candidates = _requestedUses.Where(r => r.Pet == pet && r.Skill == skill && !_acknowledgedUses.Contains(r)).ToArray();
        if (candidates.Length != 1) return false;
        var request = candidates[0];
        _acknowledgedUses.Add(request); _seenUseAcks.Add((pet, skillSlot, skill, ppLeft));
        if (request.Species != sp.Id || request.Entry != _useEntries.GetValueOrDefault(pet)
            || request.Round < Math.Max(_round, _model.Round)
            || request.Round == _round && _type1Uses.Contains((pet, skill))) return false;
        return _confirmedUses.Add(request);
    }

    private bool ConfirmedUse(Pet pet, AttackResInfo action) => action.SkillType == 1
        && !_type1Uses.Contains((pet, action.SkillId)) && Find(pet) is { } sp
        && _confirmedUses.Contains(new(pet, sp.Id, _round, action.SkillId, _useEntries.GetValueOrDefault(pet)));
    public void Begin()
    {
        Enter(_model.MyUin, (byte)_model.MyActiveIndex);
        Enter(_model.RivalUin, (byte)_model.RivalActiveIndex);
        Seed(); Publish();
    }
    private void Seed()
    {
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team)
            {
                var p = new Pet(uid, (byte)sp.Index);
                if (!_before.TryGetValue(p, out var old)) _before[p] = old = new();
                old.Hp = sp.Hp; old.MaxHp = sp.MaxHp; old.Guard = sp.Guard.Active;
                if (!_ownResets.ContainsKey(p)) old.Stages = (int[])sp.Stages.Clone();
                // 已结算PP单独保留，不能被本地出招/ACK提前扣减覆盖。
                if (old.Pps is null && sp.PpKnown) { old.Pps = (byte[])sp.Pps.Clone(); old.PpsSettled = true; }
            }
    }
    private void Enter(uint uid, byte index)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == index) return;
        if (old > 0)
        {
            var leaving = new Pet(uid, old);
            _useEntries[leaving] = _useEntries.GetValueOrDefault(leaving) + 1;
        }
        var entering = new Pet(uid, index);
        _useEntries[entering] = _useEntries.GetValueOrDefault(entering) + 1;
        _field[uid] = index;
        if (old > 0) _nightGuardUntil.Remove(new(uid, old));
        if (old > 0 && _round > 0)
            foreach (var p in new[] { new Pet(uid, old), new Pet(uid, index) })
                if (!_entryWindows.TryGetValue(p, out var window) || window.Until < _round)
                    _entryWindows[p] = (_round, _round);
        foreach (var key in _chains.Keys.Where(k => k.Pet == new Pet(uid, old)).ToArray()) _chains.Remove(key);
        // 灵引全局有效；但暗殒灭的易伤只持续到原目标换下。
        if (old > 0) _vulnerable.Remove(new Pet(uid, old));
    }
    private void ExplicitEnter(uint uid, byte oldIndex, byte next)
    {
        if (!Known(uid) || next is < 1 or > 6 || Find(new(uid, next)) is not { Id: > 0 }) return;
        if (oldIndex != next)
        {
            uint now = Math.Max(_round, _model.Round);
            _left[new(uid, oldIndex)] = now + 1;
            _entryWindows[new(uid, oldIndex)] = _entryWindows[new(uid, next)] = (Math.Max(1, now), now + 1);
        }
        _left.Remove(new(uid, next)); Enter(uid, next);
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!_field.ContainsKey(change.Id)) _field[change.Id] = change.OldIndex;
        ExplicitEnter(change.Id, change.OldIndex, change.NewIndex); Publish();
    }

    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (_field.Count == 0) Begin();
        if (_round != result.Round)
        {
            _round = result.Round; _choices.Clear(); _actors.Clear(); _effects.Clear(); _activeEffects.Clear(); _blocks.Clear(); _heads.Clear(); _affects.Clear(); _damaged.Clear(); _sacrifices.Clear();
            _type1Uses.Clear();
            foreach (var p in _left.Where(x => x.Value < result.Round).Select(x => x.Key).ToArray()) _left.Remove(p);
            Seed();
        }
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
        {
            if (!Known(a.OffenseId) || Retired(a) || a.SkillType is < 1 or > 4) continue;
            if (a.SkillType == 1 && !Execution(a)) continue;
            if (a.SkillType == 1 && Pending(new(a.OffenseId, a.OffenseIndex), a.SkillId)) continue;
            _choices.TryAdd(a.OffenseId, a);
        }
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff) { ObserveHp(buff.Id, buff.Index, buff.HpVar); if (buff.Other is { } other) ObserveHp(other.Id, other.Index, other.HpVar); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            if (a.SkillType != 5 && _heads.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex })))
            {
                if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6) ExplicitEnter(a.OffenseId, a.OffenseIndex, (byte)a.SkillId);
                else if (!_left.ContainsKey(new(a.OffenseId, a.OffenseIndex))) Enter(a.OffenseId, a.OffenseIndex);
                if (!_left.ContainsKey(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            var caster = new Pet(a.OffenseId, a.OffenseIndex);
            bool enemyTarget = a.DefenseId == Enemy(caster.Uin) && a.DefenseIndex is >= 1 and <= 6;
            var target = enemyTarget ? new Pet(a.DefenseId, a.DefenseIndex)
                : new Pet(Enemy(caster.Uin), _field.GetValueOrDefault(Enemy(caster.Uin)));
            // 按顺序更新后的可信自身绝对PP下降也能证明主动使用，无需伤害/命中记录。
            // 不在预扫描里抢占主动位，避免把此前对手删PP误当本招消耗；type5不走此入口。
            bool ownPpUse = a.SkillType == 1 && OwnPpSpent(caster, a);
            bool confirmedUse = ConfirmedUse(caster, a);
            bool actual = !Retired(a) && a.SkillType is 1 or 5 && (Execution(a) || ownPpUse || confirmedUse)
                && Known(target.Uin) && target.Index is >= 1 and <= 6 && (enemyTarget || Blood(caster) != 0);
            if (actual)
            {
                bool pending = Pending(caster, a.SkillId);
                // 已处理过的type1不能因后到PP/ACK在变更后的集合上再次Use；type5先到不占这条边界。
                bool proof = (ownPpUse || confirmedUse) && !_type1Uses.Contains((caster, a.SkillId));
                bool chosen = _choices.TryGetValue(a.OffenseId, out var choice) && choice.SkillType == a.SkillType
                    && choice.OffenseIndex == a.OffenseIndex && choice.SkillId == a.SkillId;
                // 首个type1已分支计算过，补帧不得因窗口起点变成本轮而重新当成主动。
                // type5先到不占type1名额，随后有独立证明的正式动作仍可正常进入。
                bool fresh = a.SkillType == 1 && !_type1Uses.Contains((caster, a.SkillId))
                    && !_actors.Contains(caster.Uin) && (chosen || proof || pending && !_choices.ContainsKey(caster.Uin));
                bool continued = a.SkillType == 5 || !fresh || pending && !proof;
                var effect = (caster, a.SkillId, target);
                if (_effects.Add(effect) || fresh && !continued && !_activeEffects.Contains(effect))
                {
                    if (a.SkillType == 1) _type1Uses.Add((caster, a.SkillId));
                    if (fresh && !continued) { _actors.Add(caster.Uin); _activeEffects.Add(effect); }
                    Use(caster, target, a, cat, fresh, continued, enemyTarget);
                    if (fresh && !continued && Blood(caster) == 2 && Find(caster) is { } source
                        && source.SkillIds[0] == a.SkillId && (a.SkillId is Ruin or Wither || cat?.Skill(a.SkillId)?.DamageType == 3))
                        _ownResets[caster] = (_round, a.SkillId);
                    if (fresh && !continued) NoteConfirmedUsePps(caster, a);
                    if (fresh && a.SkillId == Ruin) _chains[(caster, a.SkillId)] = (_round, _round + 2);
                    if (fresh && a.SkillId == Wither && Read(target.Uin, target.Index) is { Max: >= 3 }) _chains[(caster, a.SkillId)] = (_round, _round + 1);
                }
            }
            else if (!Retired(a) && a.SkillType is >= 1 and <= 4 && a.SkillType != 1) _actors.Add(caster.Uin);
            ObservePossibleSacrifice(a, cat);
            ObserveAffects(a);
        }
        if (result.CombatResInfo is not null && result.Spirit0Uid != result.Spirit1Uid
            && result.Blocks.Any(b => b.Kind is FightBlockKind.Attack or FightBlockKind.Buff))
        { SyncStageTail(result.Spirit0Uid, result.Spirit0Base); SyncStageTail(result.Spirit1Uid, result.Spirit1Base); }
        Publish(); trace?.Invoke($"spirit-lure round={_round} teams={_allocations.Count}");
    }

    private bool OwnPpSpent(Pet pet, AttackResInfo a)
    {
        if (!_before.TryGetValue(pet, out var before) || !before.PpsSettled || before.Pps is null || Find(pet) is not { } sp) return false;
        int slot = Array.IndexOf(sp.SkillIds, (ushort)a.SkillId);
        var after = a.AttackAffects.LastOrDefault(af => af.Id == pet.Uin && af.Index == pet.Index && af.IsPp)?.PpVar;
        return slot >= 0 && slot < before.Pps.Length && after is not null && slot < after.Length && after[slot] < before.Pps[slot];
    }
    private void NoteConfirmedUsePps(Pet pet, AttackResInfo a)
    {
        if (!_before.TryGetValue(pet, out var before) || before.Pps is null
            || a.AttackAffects.Any(af => af.Id == pet.Uin && af.Index == pet.Index && af.IsPp)) return;
        before.PpsSettled = false; // 模型PP含本地乐观扣减，不能冒充独立ACK证据。
    }
    private HashSet<int> TalentBase(Pet caster, AttackResInfo a, CombatCatalog? cat, bool enemyTarget)
    {
        int blood = Blood(caster);
        if (blood == 0 || !enemyTarget) return new() { 0 };
        // 目标敌方的主动使用即触发，不以命中为前提；真正自动续段不是主动。
        var basic = new HashSet<int> { 1 };
        bool targetKnown = a.SkillId is >= Night and <= Snake || cat?.Skill(a.SkillId) is { PowerValue: > 0, DamageType: 1 or 2 };
        if (blood != 2 || !targetKnown) basic.Add(0); // 未映射的继承技能不能仅凭通用对手头断言作用目标。
        return basic;
    }
    private HashSet<int> FirstSlotExtra(Pet caster, AttackResInfo a, CombatCatalog? cat)
    {
        int blood = Blood(caster);
        if (blood == 0 || Find(caster) is not { } sp) return new() { 0 };
        bool? change = a.SkillId is Ruin or Wither ? true : a.SkillId is Night or Dragon or Snake ? false
            : cat?.Skill(a.SkillId) is { } skill ? skill.DamageType == 3 : null;
        if (change == false || sp.SkillIds[0] != a.SkillId && sp.SkillIds.Contains((ushort)a.SkillId)) return new() { 0 };
        HashSet<int> extra;
        if (change == true && sp.SkillIds[0] == a.SkillId && _before.TryGetValue(caster, out var own)
            && a.SkillId is Ruin or Wither)
        {
            var stages = (int[])own.Stages.Clone();
            // 凋零术自己的未受伤物攻+1先结算，再由首格血脉重置，负强化同样计绝对值。
            if (!a.IsMiss && a.SkillId == Wither && !_damaged.Contains(caster)) stages[0] = Math.Clamp(stages[0] + 1, -6, 6);
            extra = new() { Math.Min(6, 1 + stages.Sum(v => Math.Abs(v))) };
        }
        else extra = Enumerable.Range(1, 6).ToHashSet(); // 未公开技能格或其他技能的中间强化状态，不伪造数字。
        if (blood != 2 || change is null || sp.SkillIds[0] != a.SkillId) extra.Add(0);
        return extra;
    }
    private void Use(Pet caster, Pet target, AttackResInfo a, CombatCatalog? cat, bool fresh, bool continued, bool enemyTarget)
    {
        if (!fresh || Blood(caster) == 0 && a.SkillId is not (Ruin or Wither or Dragon or Snake)) return;
        bool hit = !a.IsMiss && enemyTarget;
        if (hit && !continued && a.SkillId == Night) _nightGuardUntil[caster] = _round + 5;
        var basic = TalentBase(caster, a, cat, enemyTarget);
        var extraAfter = FirstSlotExtra(caster, a, cat);
        HashSet<int> snake = hit && a.SkillId == Snake ? SnakeExtra(caster, target, a) : [0];
        int stages = _before.TryGetValue(target, out var shadow) ? shadow.Stages.Sum(x => Math.Max(0, x)) : 0;
        var before = Team(target.Uin);
        var after = continued ? new HashSet<Allocation>(before) : new HashSet<Allocation>();
        byte slot = target.Index;
        // 用户2026-11-22口径：摘要只写唯一读数。候选分配里只要有一支不足3层，或≥3层的候选算出不同百分比，
        // 就不写/不覆盖威力易伤；已确认的旧读数保留到目标换下。
        bool vulnerableAllAtLeast3 = true;
        HashSet<int> vulnerablePercents = [];
        foreach (var distribution in before)
        foreach (int gain in basic)
        {
            int initialLayers = distribution.At(slot);
            var next = hit && a.SkillId == Dragon ? distribution.With(slot, initialLayers / 2) : distribution;
            // 2026-11-22 用户更正：暗殒灭先按技能结算（消耗/聚集），血脉那一层在结算之后再加。
            // 原来先加血脉再结算，清场时会被「至少消耗一层」吃回去，少算一层。
            bool bloodAfterSettle = hit && a.SkillId == Ruin;
            if (!bloodAfterSettle) next = next.Gain(slot, gain);
            // 暗殒灭只看出手前场上目标的层数。本次血脉从两层加到三层时不触发消耗。
            if (hit && a.SkillId == Ruin)
            {
                if (initialLayers < 3) vulnerableAllAtLeast3 = false;
                else vulnerablePercents.Add(Math.Min(70, 25 + 15 * (initialLayers - 3)));
            }
            if (hit && a.SkillId == Ruin && initialLayers >= 3)
                next = next.With(slot, Math.Min(Math.Max(0, next.At(slot) - 1), (int)Math.Ceiling(1.5 * stages)));
            if (hit && a.SkillId is Ruin or Wither) next = next.Gather(slot);
            if (bloodAfterSettle) next = next.Gain(slot, gain);
            foreach (int conditional in snake)
            foreach (int extra in extraAfter)
                after.Add(next.Gain(slot, conditional + extra));
        }
        if (hit && a.SkillId == Ruin && vulnerableAllAtLeast3 && vulnerablePercents.Count == 1)
            _vulnerable[target] = vulnerablePercents.First();
        if (after.Count > 1 && !continued && hit && Blood(caster) == 2
            && ReadLayerHeal(caster, target, a) is int layers && after.Any(team => team.At(slot) == layers))
            after.RemoveWhere(team => team.At(slot) != layers);
        _allocations[target.Uin] = after;
    }

    // 链灵引的提示性回复在主动招的技能效果之后，数额等于该目标结算后的层数。
    private static int? ReadLayerHeal(Pet caster, Pet target, AttackResInfo a)
    {
        if (a.SkillId is < Night or > Snake) return null;
        var tail = a.AttackAffects.LastOrDefault(f => f.HasHpReceipt());
        if (tail is not { IsPp: false, RestrainType: 0, HpVar: { HitTimes: 1, HpV: >= 1 and <= 6, HpLeft: > 0 } }
            || tail.Id != caster.Uin || tail.Index != caster.Index) return null;
        if (!a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index
            && f.HpVar is { HitTimes: > 0, HpV: < 0 })) return null;

        // 103441 R2 暗殒灭先有技能吸取，R3 永夜生先有自身扣血；两种都不能把普通小额回血认作提示。
        if (a.SkillId is Night or Snake && !a.AttackAffects.Any(f => f.Id == caster.Uin && f.Index == caster.Index
            && f.HpVar is { HitTimes: > 0, HpV: < 0 })) return null;
        if (a.SkillId == Ruin && !a.AttackAffects.Any(f => !ReferenceEquals(f, tail)
            && f.Id == caster.Uin && f.Index == caster.Index && f.HpVar is { HitTimes: > 0, HpV: > 0 })) return null;
        return tail.HpVar.HpV;
    }

    private HashSet<int> SnakeExtra(Pet caster, Pet target, AttackResInfo a)
    {
        var result = new HashSet<int>();
        if (!_before.TryGetValue(caster, out var own) || !_before.TryGetValue(target, out var foe) || own.MaxHp <= 0 || foe.MaxHp <= 0)
            return new() { 0, 1 };
        int mine = own.Hp, enemy = foe.Hp;
        result.Add(mine <= enemy ? 1 : 0);
        // 魔法血脉自耗、威力伤害、技能100点回血和最后提示回血可能使条件多次翻转。
        // 没有命名的条件结算阶段字段时不能只看首尾并漏掉中间满足的状态。
        foreach (var af in a.AttackAffects)
        {
            bool hp = af.HasHpReceipt();
            if (af.Id == caster.Uin)
            {
                if (af.Index == caster.Index && hp) mine = af.HpVar.HpLeft;
                if (af.HasAllHp && af.AllSpiritsHp.Count >= caster.Index) mine = af.AllSpiritsHp[caster.Index - 1];
            }
            if (af.Id == target.Uin)
            {
                if (af.Index == target.Index && hp) enemy = af.HpVar.HpLeft;
                if (af.HasAllHp && af.AllSpiritsHp.Count >= target.Index) enemy = af.AllSpiritsHp[target.Index - 1];
            }
            result.Add(mine <= enemy ? 1 : 0);
        }
        return result;
    }
    private static int LastHp(Pet pet, AttackResInfo a, int current)
    {
        foreach (var af in a.AttackAffects.Where(x => x.Id == pet.Uin))
        {
            if (af.Index == pet.Index && (af.HasHpReceipt())) current = af.HpVar.HpLeft;
            if (af.HasAllHp && pet.Index > 0 && af.AllSpiritsHp.Count >= pet.Index) current = af.AllSpiritsHp[pet.Index - 1];
        }
        return current;
    }
    private void ObservePossibleSacrifice(AttackResInfo a, CombatCatalog? cat)
    {
        var owner = new Pet(a.DefenseId, a.DefenseIndex);
        if (Retired(a) || a.IsMiss || a.SkillType is not (1 or 5) || a.AttackAffects.Count == 0 || !Known(owner.Uin)
            || a.OffenseId != Enemy(owner.Uin) || _field.GetValueOrDefault(owner.Uin) != owner.Index || Blood(owner) == 0
            || !_before.TryGetValue(owner, out var own) || LastHp(owner, a, own.Hp) <= 0
            || own.Guard || _nightGuardUntil.GetValueOrDefault(owner) >= _round
            || _entryWindows.TryGetValue(owner, out var window) && _round >= window.From && _round <= window.Until) return;
        bool? status = a.SkillId is Ruin or Wither or Dragon or Snake ? true : cat?.Skill(a.SkillId)?.Description is { } text
            ? Regex.IsMatch(text, @"(?:恐惧|冰冻|诅咒|混乱|迷惑|束缚|麻醉|睡眠|寄生|烧伤)对手|使对手(?:进入)?(?:剧毒|中毒)") : null;
        if (status == false) return;
        var mates = new[] { owner.Index - 1, owner.Index + 1 }.Where(i => i is >= 1 and <= 6)
            .Select(i => new Pet(owner.Uin, (byte)i)).Where(p => _before.TryGetValue(p, out var m) && m.Hp > 0).ToArray();
        if (mates.Length == 0) return;
        bool death = mates.Any(p => LastHp(p, a, _before[p].Hp) == 0);
        var hp = _before.ToDictionary(p => p.Key, p => p.Value.Hp);
        foreach (var af in a.AttackAffects)
        {
            var p = new Pet(af.Id, af.Index);
            if (mates.Contains(p) && (af.HasHpReceipt())
                && hp.GetValueOrDefault(p) > 0 && hp.GetValueOrDefault(owner) > 0
                && af.HpVar.HpLeft == 0 && _before[p].MaxHp >= 2 && af.HpVar.HpV < 0 && af.HpVar.HpV == -(_before[p].MaxHp / 2)
                && hp[p] == mates.Max(m => hp.GetValueOrDefault(m)))
            death = true;
            if (af.HasHpReceipt()) hp[p] = af.HpVar.HpLeft;
            if (af.HasAllHp) for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++) hp[new(af.Id, (byte)(i + 1))] = af.AllSpiritsHp[i];
        }
        if (!death) return;
        var target = new Pet(a.OffenseId, _field.GetValueOrDefault(a.OffenseId));
        if (target.Index is < 1 or > 6 || !_sacrifices.Add((owner, a.SkillId, target))) return;
        // 数值签名也不能证明原因：暗殒的场下引爆可能恰好造成同额伤害。
        // 未解码代偿来源字段，不把任何相邻死亡直接当成已经确认的+2。
        var before = Team(target.Uin);
        _allocations[target.Uin] = before.Concat(before.Select(team => team.Gain(target.Index, 2))).ToHashSet();
    }
    private void ObserveHp(uint uid, byte index, HpVar hp)
    {
        var p = new Pet(uid, index);
        if (_before.TryGetValue(p, out var s) && (hp.HitTimes > 0 || hp.HpV != 0))
        { if (hp.HpLeft < s.Hp) _damaged.Add(p); s.Hp = hp.HpLeft; }
    }
    private void ObserveAffects(AttackResInfo a)
    {
        foreach (var af in a.AttackAffects)
        {
            if (!Known(af.Id) || !_before.TryGetValue(new(af.Id, af.Index), out var s)) continue;
            if (af.IsPp) { s.Pps = (byte[])af.PpVar.Clone(); s.PpsSettled = true; }
            if (!_affects.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, af.Id, af.Index, af.IsPp, af.HpVar, af.ProVars, af.HasAllHp, af.AllSpiritsHp }))) continue;
            if (af.HasHpReceipt())
            { if (af.HpVar.HpLeft < s.Hp) _damaged.Add(new(af.Id, af.Index)); s.Hp = af.HpVar.HpLeft; }
            int[] changes = { af.ProVars.Pa, af.ProVars.Pd, af.ProVars.Ma, af.ProVars.Md, af.ProVars.Ve, af.ProVars.Sp, af.ProVars.Dp, af.ProVars.Crit };
            for (int i = 0; i < changes.Length; i++) s.Stages[i] = Math.Clamp(s.Stages[i] + changes[i], -6, 6);
            if (a.SkillId == 1750 && a.MyIntensify == byte.MaxValue && a.OtherIntensify == byte.MaxValue && af.ProVars.Crit == 2) s.Stages[7] = 0;
            if (af.HasAllHp) for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++)
                if (_before.TryGetValue(new(af.Id, (byte)(i + 1)), out var mate))
                { if (af.AllSpiritsHp[i] < mate.Hp) _damaged.Add(new(af.Id, (byte)(i + 1))); mate.Hp = af.AllSpiritsHp[i]; }
        }
        var caster = new Pet(a.OffenseId, a.OffenseIndex);
        if (_ownResets.TryGetValue(caster, out var reset) && reset.Round == _round && reset.Skill == a.SkillId
            && _stageTailRounds.GetValueOrDefault(caster) != _round && _before.TryGetValue(caster, out var own))
            Array.Clear(own.Stages); // 只校正展示影子；PP补块仍属于同次已知首格重置，不再累计旧等级。
    }
    private void SyncStageTail(uint uid, SpiritProps8 props)
    {
        var pet = new Pet(uid, _field.GetValueOrDefault(uid));
        if (!_before.TryGetValue(pet, out var own)) return;
        own.Stages = new[] { (int)props.Pa, props.Pd, props.Ma, props.Md, props.Ve, props.Sp, props.Dp, props.Crit > 1 ? 2 : 0 };
        for (int i = 0; i < own.Stages.Length; i++) own.Stages[i] = Math.Clamp(own.Stages[i], -6, 6);
        _stageTailRounds[pet] = _round; // 服务端绝对尾部优先于任何本地重置推断。
    }
    private void Publish()
    {
        foreach (var (uid, team) in new[] { (_model.MyUin, _model.MySpirits), (_model.RivalUin, _model.RivalSpirits) })
            foreach (var sp in team)
            {
                if (Read(uid, (byte)sp.Index) is not { Min: > 0 } layers)
                {
                    // 没有灵引就不显示易伤；同时摘掉上一局遗留的易伤图标。
                    sp.TalentDisplayMarks.Remove(MarkKey);
                    sp.TalentDisplayMarks.Remove("spirit_lure/vulnerable");
                    continue;
                }
                string? count = layers.Min == layers.Max ? layers.Min.ToString() : null;
                string text = count is null ? "灵引" : "灵引 " + count + "层";
                sp.TalentDisplayMarks[MarkKey] = new(MarkKey, text, count, HoverOnly: false, Summary: text)
            { ResourceLayers = layers.Min == layers.Max ? layers.Min : null };
                if (_vulnerable.TryGetValue(new Pet(uid, (byte)sp.Index), out int powerPercent))
                    sp.TalentDisplayMarks["spirit_lure/vulnerable"] = new("time_departure",
                        $"暗殒灭 · 威力易伤（目标换下清除）\n对手灵引≥3层时，令其受到的威力伤害提升"
                        + $"{powerPercent}%（25%+15%×（灵引层数-3），灵引6层时最高70%）。",
                        HoverOnly: false, Summary: $"威力易伤{powerPercent}%");
                else sp.TalentDisplayMarks.Remove("spirit_lure/vulnerable");
            }
    }
    internal (int Min, int Max)? Read(uint uid, byte index)
    {
        if (index is < 1 or > 6 || !_allocations.TryGetValue(uid, out var team)) return null;
        int min = 6, max = 0;
        foreach (var distribution in team)
        {
            int layers = distribution.At(index);
            min = Math.Min(min, layers);
            max = Math.Max(max, layers);
        }
        return max == 0 ? null : (min, max);
    }
}
