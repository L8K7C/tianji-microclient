namespace Tianji.Core.Combat;

/// <summary>
/// 生息99、采撷100与辛西娅技能的花蕾展示推断，按目标侧/位号保存。
/// 只更新展示读数，不改真实HP/PP，不发送帧。
/// </summary>
public sealed class BudMechanics
{
    private readonly CombatModel _model;
    public BudMechanics(CombatModel model) => _model = model;
    private readonly Dictionary<(bool, int), BudState> _buds = new();
    private readonly HashSet<(bool, int)> _given = new();
    private const int SproutSegments = 3;
    private readonly Dictionary<(bool, int), int> _sprouts = new();
    private int _mine, _rival;
    private uint _round;
    private readonly MarkRoundReceipts _receipts = new();
    private readonly HashSet<uint> _acted = new();
    private readonly HashSet<(bool, int)> _finished = new();

    public BudState Of(bool mine, int index) => _buds.GetValueOrDefault((mine, index));
    public void Reset() { _receipts.Reset(); _acted.Clear(); _finished.Clear(); _buds.Clear(); _given.Clear(); _sprouts.Clear(); _mine = _rival = 0; _round = 0; }
    private List<SpiritState> Team(bool mine) => mine ? _model.MySpirits : _model.RivalSpirits;
    private SpiritState? Find(bool mine, int index) => BattleState.Find(Team(mine), index);
    private static bool HasBlood(SpiritState? sp) => BloodRules.HasAwakenedTalent(sp, 99)
        || BloodRules.HasAwakenedTalent(sp, 100);

    public void SyncActive() => Sync(_model.MyActiveIndex, _model.RivalActiveIndex);
    private void Sync(int mine, int rival)
    {
        foreach (var (side, index) in new[] { (true, mine), (false, rival) })
        {
            var sp = Find(side, index);
            if (sp is null || sp.Died || !HasBlood(sp) || !_given.Add((side, index))) continue;
            foreach (var target in Team(!side))
            {
                if (target.Id == 0) continue;
                var bud = Of(!side, target.Index);
                bud.Present = true; // 全体各1朵花蕾，不等于已经滋养1次，也不重置已滋养/采撷
                _buds[(!side, target.Index)] = bud;
            }
        }
        if (_mine != mine) _sprouts.Remove((true, _mine));
        if (_rival != rival) _sprouts.Remove((false, _rival));
        _mine = mine; _rival = rival;
    }

    /// <summary>同轮补包可补另一方和续段，原块重发不重算。</summary>
    public void ObserveRound(FightResult result, CombatCatalog? catalog, Func<AttackResInfo, int, bool>? isCarry = null)
    {
        if (result.Round < _round) return;
        if (result.Round != _round)
        {
            _acted.Clear();
            _finished.Clear();
            _round = result.Round;
        }
        SyncActive();
        if (_given.Count == 0 && !_model.MySpirits.Any(HasBlood) && !_model.RivalSpirits.Any(HasBlood)) return;
        var hp = new Dictionary<(bool, int), int>();
        foreach (bool side in new[] { true, false })
            foreach (var sp in Team(side)) hp[(side, sp.Index)] = sp.Hp;
        void ObserveHp(uint uid, int index, HpVar change)
        {
            if (change.HitTimes == 0 && change.HpV == 0) return;
            if (uid == _model.MyUin) hp[(true, index)] = change.HpLeft;
            else if (uid == _model.RivalUin) hp[(false, index)] = change.HpLeft;
        }
        foreach (var (block, order) in _receipts.Read(result))
        {
            if (block.Value is BuffAffect buff)
            {
                ObserveHp(buff.Id, buff.Index, buff.HpVar);
                if (buff.Other is { } other) ObserveHp(other.Id, other.Index, other.HpVar);
                continue;
            }
            if (block.Value is not AttackResInfo a) continue;
            bool mine = a.OffenseId == _model.MyUin;
            bool known = mine || a.OffenseId == _model.RivalUin;
            if (known)
            {
                Sync(_model.AttackActiveIndex(a, _model.MyUin, _mine),
                    _model.AttackActiveIndex(a, _model.RivalUin, _rival));
                // 1121/215323 R9：翠芽末段可能是本侧唯一技能。芬芳6轮只在末段召唤。
                bool final = a is { SkillType: 1, SkillId: BudPolicy.SproutSkill, Weather: 16,
                    SkillBgFlag: 6, IsHurt: true, IsMiss: false } && a.AttackAffects.Any(f =>
                        f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HasHpReceipt());
                bool supplement = a.SkillType == 1 && !a.IsMiss && CombatModel.IsPpOnlySupplement(a);
                // 101228 R1/R2 连开星临。首段回复施放者，持续段只回复场下队友。
                // 同名旧窗口不能吞掉这次主动采撷，也不能让第二个动作头再采一次。
                bool starOpening = a is { SkillType: 1, SkillId: BudPolicy.StarSkill, IsMiss: false, IsHurt: true }
                    && a.AttackAffects.Any(f => !f.IsPp && f.Id == a.OffenseId && f.Index == a.OffenseIndex
                        && f.HpVar is { HitTimes: > 0, HpV: > 0 });
                bool primary = !supplement && !final && a.SkillType is >= 1 and <= 4
                    && (a.SkillType != 1 || starOpening || isCarry?.Invoke(a, order) != true) && _acted.Add(a.OffenseId);
                if (!supplement && a.SkillType == CombatSession.SkillTypeSkill && a.SkillId != 0 &&
                    a.DefenseId == (mine ? _model.RivalUin : _model.MyUin) &&
                    Find(!mine, a.DefenseIndex) is { Id: > 0 } && HasBlood(Find(mine, a.OffenseIndex)))
                    ObserveSkill(mine, a, primary, final, catalog, hp);
            }
            foreach (var affect in a.AttackAffects)
            {
                ObserveHp(affect.Id, affect.Index, affect.HpVar);
                if (!affect.HasAllHp || (affect.Id != _model.MyUin && affect.Id != _model.RivalUin)) continue;
                for (int i = 0; i < affect.AllSpiritsHp.Count; i++)
                    hp[(affect.Id == _model.MyUin, i + 1)] = affect.AllSpiritsHp[i];
            }
        }
    }

    private void ObserveSkill(bool mine, AttackResInfo attack, bool primary, bool final,
        CombatCatalog? catalog, Dictionary<(bool, int), int> hp)
    {
        bool targetSide = !mine;
        int targetIndex = attack.DefenseIndex;
        var key = (targetSide, targetIndex);
        var bud = Of(targetSide, targetIndex);
        var owner = (mine, (int)attack.OffenseIndex);
        bool sprout = attack.SkillId == BudPolicy.SproutSkill;

        if (!primary)
        {
            int count = _sprouts.GetValueOrDefault(owner);
            if (sprout && !_finished.Contains(owner) && (final || count < SproutSegments))
            {
                _sprouts[owner] = count = final ? SproutSegments : count + 1;
                if (count == SproutSegments)
                {
                    _finished.Add(owner);
                    if (bud.Nourish < BudPolicy.MaxNourish && !bud.Harvested)
                        _buds[key] = BudPolicy.Nourish(bud);
                }
            }
            return;
        }

        bool star = attack.SkillId == BudPolicy.StarSkill;
        if (!star && catalog?.Skill(attack.SkillId) is not { DamageType: < 3 }) return;
        if (sprout) _sprouts[owner] = 1;
        int harvested = 0;
        if (!bud.Harvested)
        {
            if (star && bud.Nourish == 0) _buds[key] = BudPolicy.Nourish(bud);
            if (!star && bud.Nourish == BudPolicy.MaxNourish)
            {
                _buds[key] = BudPolicy.Harvest(bud);
                harvested++;
            }
        }
        foreach (var foe in Team(targetSide))
        {
            if (foe.Index == targetIndex || foe.Id == 0) continue;
            var benchKey = (targetSide, foe.Index);
            var benchBud = Of(targetSide, foe.Index);
            if (benchBud.Harvested) continue;
            if (hp.GetValueOrDefault(benchKey) > 0)
                _buds[benchKey] = BudPolicy.Nourish(benchBud);
            else if (star && benchBud.Nourish > 0)
            {
                benchBud.Harvested = true;
                _buds[benchKey] = benchBud;
                harvested++;
            }
        }
        if (harvested > 0)
        {
            var caster = Of(mine, attack.OffenseIndex);
            caster.Harvests += harvested;
            _buds[owner] = caster;
        }
    }
}
