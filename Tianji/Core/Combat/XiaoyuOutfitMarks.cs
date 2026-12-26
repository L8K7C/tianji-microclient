namespace Tianji.Core.Combat;

/// <summary>帽兜小玉的服饰属于被搭配的宠物，双方换位时都保留。</summary>
internal sealed class XiaoyuOutfitMarks(CombatModel model)
{
    internal const uint Species = 3431, HatSkill = 3984, CoatSkill = 3985, ShoesSkill = 3986;
    internal const string Hat = "xiaoyu_hat", Coat = "xiaoyu_coat", Shoes = "xiaoyu_shoes";
    private static readonly (string Key, string Name, string Effect)[] Pieces =
    [
        (Hat, "帽子", "场上戴帽宠的精力回复减少 20%。"),
        (Coat, "衣裳", "场上穿衣宠新获得的正面强化减半。"),
        (Shoes, "鞋子", "场上穿鞋宠的技能先手值降低 1 点。")
    ];

    // 保存首段的实际目标。后续两次结算即使对准了另一只宠物，也不会替它戴帽。
    private readonly record struct Caster(uint Owner, byte Slot);
    private sealed record HatOpening(uint Round, SpiritState Target);
    private readonly Dictionary<Caster, HatOpening> _hats = new();
    private readonly Dictionary<uint, (SpiritState Target, bool HadEarlierUnknown)> _pendingFirst = new();
    private readonly Dictionary<Caster, uint> _possibleHatThrough = new();
    private readonly HashSet<Caster> _possibleStarts = new();
    private readonly HashSet<uint> _unresolved = new();
    private readonly HashSet<uint> _acted = new();
    private readonly HashSet<SpiritState> _dressed = new();
    private readonly MarkRoundReceipts _receipts = new();
    private uint _round, _uncertainHatThrough;
    private bool _enabled;

    internal static bool IsPiece(string? key) => key is Hat or Coat or Shoes;

    internal void Begin() => _enabled = model.MySpirits.Any(p => p.Id == Species)
        || model.RivalSpirits.Any(p => p.Id == Species);

    internal void Reset()
    {
        foreach (var target in _dressed)
            foreach (var piece in Pieces) target.TalentDisplayMarks.Remove(piece.Key);
        _dressed.Clear();
        _hats.Clear();
        _pendingFirst.Clear();
        _possibleHatThrough.Clear();
        _possibleStarts.Clear();
        _unresolved.Clear();
        _acted.Clear();
        _receipts.Reset();
        _round = _uncertainHatThrough = 0;
        _enabled = false;
    }

    internal void ObserveRound(FightResult frame, Func<AttackResInfo, int, bool> isCarry)
    {
        if (frame.Round < _round || frame.Round < model.Round) return;
        if (!_enabled)
        {
            if (model.MyActive?.Id != Species && model.RivalActive?.Id != Species) return;
            _enabled = true;
        }
        if (frame.Round != _round)
        {
            // 缺轮时，接下来两轮见到的同名结算可能来自漏掉的首段。
            if (frame.Round - _round > 1) _uncertainHatThrough = frame.Round + 1;
            foreach (var caster in _possibleStarts)
                if (!_acted.Contains(caster.Owner)) _possibleHatThrough[caster] = _round + 2;
            _round = frame.Round;
            _acted.Clear();
            _possibleStarts.Clear();
            _pendingFirst.Clear();
            _unresolved.Clear();
        }
        foreach (var (block, order) in _receipts.Read(frame))
        {
            if (block.Value is not AttackResInfo a || model.State.SideOf(a.OffenseId) is not { } side) continue;
            uint opponent = a.OffenseId == model.MyUin ? model.RivalUin : model.MyUin;
            if (a.SkillType == CombatSession.SkillTypeUseItem
                || a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6 && a.OffenseIndex == a.SkillId)
            {
                RecordTurn(a.OffenseId, opponent);
                continue;
            }
            if (a.SkillType is not (1 or 5) || a.SkillId == 0
                || frame.ReportCutoff?.AllowsCast(order, a.OffenseId, a.OffenseIndex, a.SkillId) == false) continue;

            bool own = a.OffenseId == model.MyUin;
            bool chosen = own && model.ContinuationActions.Matches(_round, a.OffenseIndex, a.SkillId);
            bool otherChoice = own && model.ContinuationActions.ConfirmedOtherSkill(_round, a.OffenseIndex, a.SkillId);
            bool carry = a.SkillType == 5 || isCarry(a, order) || otherChoice || _acted.Contains(a.OffenseId);
            var source = BattleState.Find(side, a.OffenseIndex);
            bool xiaoyu = source?.Id == Species;
            bool hat = xiaoyu && a.SkillId == HatSkill;
            var target = xiaoyu && a.DefenseId == opponent && model.State.SideOf(opponent) is { } targets
                ? BattleState.Find(targets, a.DefenseIndex) : null;
            var caster = new Caster(a.OffenseId, a.OffenseIndex);
            _hats.TryGetValue(caster, out var previous);
            bool withinHat = hat && previous is not null && _round > previous.Round && _round - previous.Round <= 2;
            bool uncertainHat = _round <= Math.Max(_uncertainHatThrough, _possibleHatThrough.GetValueOrDefault(caster));
            if (carry)
            {
                if (withinHat && !uncertainHat && !a.IsMiss && TargetHit(a)) Equip(previous!.Target, Hat);
                continue;
            }
            // 单独一段掉血、回血在首段和续段都有。重施还可由本轮选招、冰冻、
            // 削弱目标强化或首次搭配的吸 PP 识别。
            bool newOutfitPp = hat && source is not null && target is not null && FirstOutfitPp(a, source, target);
            if (hat && (withinHat || uncertainHat) && !chosen && !newOutfitPp
                && !a.AttackAffects.Any(f => f.Id == opponent && f.Index == a.DefenseIndex && HatOpeningEffect(f)))
            {
                if (!_acted.Contains(opponent) && !a.IsMiss && TargetHit(a)) _possibleStarts.Add(caster);
                _unresolved.Add(a.OffenseId);
                continue;
            }
            if (!GuardFormulaObserver.Execution(a) && !newOutfitPp
                && !(chosen && a.IsHurt && a.AttackAffects.Count > 0 && !CombatModel.IsPpOnlySupplement(a)))
            {
                _unresolved.Add(a.OffenseId);
                continue;
            }
            bool later = _acted.Contains(opponent);
            RecordTurn(a.OffenseId, opponent);
            if (target is not { Id: > 0 } || a.SkillId is not (HatSkill or CoatSkill or ShoesSkill)
                || a.IsMiss || !(TargetHit(a) || newOutfitPp)) continue;

            if (a.SkillId == CoatSkill) Equip(target, Coat);
            else if (a.SkillId == ShoesSkill)
            {
                if (later || a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.ProVars.Ma > 0))
                    Equip(target, Shoes);
            }
            else if (!later)
            {
                _hats[caster] = new(_round, target);
                _pendingFirst[a.OffenseId] = (target, _unresolved.Contains(opponent));
                if (newOutfitPp) Equip(target, Hat);
            }
        }
        if (frame.CombatResInfo is not null)
            foreach (var first in _pendingFirst.Values)
                if (!first.HadEarlierUnknown) Equip(first.Target, Hat);
    }

    private void RecordTurn(uint owner, uint opponent)
    {
        if (_acted.Add(owner) && _pendingFirst.Remove(opponent, out var first)) Equip(first.Target, Hat);
    }

    // 携带时尚搭配、双方都有 PP 回执，并且目标每个有余量的技能恰好少 1 PP。
    // 单独一张绝对 PP 快照不能说明已经换装。
    private static bool FirstOutfitPp(AttackResInfo a, SpiritState source, SpiritState target)
    {
        if (source.PanelSkillSlot(3983) < 0 || !target.PpKnown || !target.Pps.Any(pp => pp > 0)
            || !a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.IsPp)) return false;
        return a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.IsPp
            && f.PpVar.Length == target.Pps.Length && target.Pps.Select(pp => (byte)Math.Max(0, pp - 1)).SequenceEqual(f.PpVar));
    }
    private static bool TargetHit(AttackResInfo a) => a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex
        && (f.HasHpReceipt() || f.ProVars.Md < 0
            || a.SkillId == HatSkill && HatOpeningEffect(f)));
    private static bool HatOpeningEffect(AttackAffect f)
    {
        var p = f.ProVars;
        return f.BuffVars.Any(b => b is { Id: 4, BuffType: 1 }) || f.ImmunityVars.Any(i => i is { ImmunityType: 2, TypeId: 4 })
            || p.Pa < 0 || p.Pd < 0 || p.Ma < 0 || p.Md < 0 || p.Ve < 0 || p.Sp < 0 || p.Dp < 0 || p.Crit < 0;
    }

    private void Equip(SpiritState target, string key)
    {
        var marks = target.TalentDisplayMarks;
        if (marks.ContainsKey(key)) return;
        _dressed.Add(target);
        var worn = Pieces.Where(p => p.Key == key || marks.ContainsKey(p.Key)).ToArray();
        string summary = "搭配[" + string.Join("、", worn.Select(p => p.Name)) + "]";
        foreach (var piece in worn)
            marks[piece.Key] = new(piece.Key, piece.Name + " · 帽兜小玉\n「时尚搭配」期间，" + piece.Effect,
                HoverOnly: false, Summary: summary) { Origin = MarkOrigin.Enemy };
    }
}
