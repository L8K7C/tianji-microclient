namespace Tianji.Core.Combat;

// 选招按钮只属于本机。记录本轮实收的控制结算，并区分先挨冻和出完招才挨冻。
internal sealed class ControlledContinuationEvidence(CombatModel model)
{
    private readonly HashSet<(uint Owner, byte Slot, byte Status)> _opening = [];
    private readonly HashSet<(uint Owner, byte Slot, byte Status)> _ticks = [];
    private readonly HashSet<(uint Owner, byte Slot, byte Status)> _addedHard = [];
    private readonly HashSet<(uint Owner, byte Slot, byte Status)> _hardTicks = [];
    private readonly HashSet<AttackResInfo> _afterHardTick = [];
    private readonly Dictionary<(uint Owner, byte Slot, byte Status), uint> _lastSeen = [];
    private readonly Dictionary<(uint Owner, byte Slot), uint> _possibleInductionUntil = [];
    private uint _round;
    private bool _partial;

    internal void Reset()
    {
        _round = 0;
        _partial = false;
        _opening.Clear();
        _ticks.Clear();
        _addedHard.Clear();
        _hardTicks.Clear();
        _afterHardTick.Clear();
        _lastSeen.Clear();
        _possibleInductionUntil.Clear();
    }

    internal void Observe(FightResult frame)
    {
        if (frame.Round == 0 || frame.Round < _round) return;
        if (_round != frame.Round)
        {
            _round = frame.Round;
            _partial = false;
            _opening.Clear();
            _ticks.Clear();
            if (model.Round + 1 == _round && model.Result is { Finished: 0 } previous)
            {
                if (!model.Bar.CanAttack && !CombatBar.From(previous.CanCombat).CanAttack)
                    Remember(model.MyUin, model.MyActive);
                Remember(model.RivalUin, model.RivalActive);
            }
        }
        // 分包接续；完整回合或重复送达的施加块，从其实际位置重新计算先后。
        if (!_partial)
        {
            _addedHard.Clear();
            _hardTicks.Clear();
        }
        else if (_addedHard.Count != 0)
        {
            foreach (var head in frame.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            foreach (var effect in head.AttackAffects)
            foreach (var buff in effect.BuffVars)
                if (buff.BuffType == 1 && _addedHard.Remove((effect.Id, effect.Index, buff.Id)))
                    _hardTicks.Remove((effect.Id, effect.Index, buff.Id));
        }
        _partial = frame.CombatResInfo is null;
        _afterHardTick.Clear();
        foreach (var block in frame.Blocks)
        {
            if (block.Value is BuffAffect b)
            {
                var key = (b.Id, b.Index, b.BuffId);
                if (b.IsRemove != 0) Forget(key);
                else if (IsControl(b.BuffId))
                {
                    _lastSeen[key] = _round;
                    _ticks.Add(key);
                    if (_addedHard.Contains(key)) _hardTicks.Add(key);
                }
                continue;
            }
            if (block.Value is not AttackResInfo action) continue;
            if (action.SkillType == 2) Leave(action.OffenseId);
            if (_hardTicks.Count != 0 && action.SkillType == 1
                && (action.OffenseId == model.MyUin || action.OffenseId == model.RivalUin && IsMazeFollowupHit(action, hardControl: true))
                && _hardTicks.Any(k => k.Owner == action.OffenseId && k.Slot == action.OffenseIndex))
                _afterHardTick.Add(action);
            foreach (var effect in action.AttackAffects)
            foreach (var buff in effect.BuffVars)
            {
                if (!IsControl(buff.Id)) continue;
                var key = (effect.Id, effect.Index, buff.Id);
                if (buff.BuffType == 2) Forget(key);
                else if (buff.BuffType == 1)
                {
                    _lastSeen[key] = _round;
                    if (effect.Id == model.MyUin && effect.Id != action.OffenseId && buff.Id is 1 or 4 or 8
                        || effect.Id == model.RivalUin && action.OffenseId == model.MyUin && buff.Id == 8)
                        _addedHard.Add(key);
                }
            }
            // 即使诱导的起点没有读全，也不把强迫重复出招认作普通连段。
            if (action is { SkillType: 1, SkillId: 1757 or TimedEffectBroadcastPolicy.KaliArgument or TimedEffectBroadcastPolicy.Coercion })
            {
                var target = (action.DefenseId, action.DefenseIndex);
                _possibleInductionUntil[target] = Math.Max(_possibleInductionUntil.GetValueOrDefault(target),
                    _round + (action.SkillId == TimedEffectBroadcastPolicy.KaliArgument ? 1u : 2u));
            }
        }
    }

    private static bool IsControl(byte status) => status is 1 or 2 or 4 or 8 or 11;

    private void Forget((uint Owner, byte Slot, byte Status) key)
    {
        _opening.Remove(key);
        _ticks.Remove(key);
        _addedHard.Remove(key);
        _hardTicks.Remove(key);
        _lastSeen.Remove(key);
    }

    internal void Leave(uint owner)
    {
        foreach (var key in _lastSeen.Keys.Where(k => k.Owner == owner).ToArray()) Forget(key);
    }

    private void Remember(uint owner, SpiritState? pet)
    {
        if (pet is not { Died: false }) return;
        foreach (var buff in pet.Buffs)
        {
            var key = (owner, (byte)pet.Index, buff.Id);
            if (_lastSeen.TryGetValue(key, out uint seen) && seen + 1 == _round) _opening.Add(key);
        }
    }

    internal bool BlocksSelection(AttackResInfo action)
    {
        if (action.SkillType != 1) return false;
        var owner = action.OffenseId;
        var slot = action.OffenseIndex;
        if (_possibleInductionUntil.GetValueOrDefault((owner, slot)) >= _round) return false;
        if (owner == model.MyUin && model.ContinuationActions.HasSelection(_round, slot, action.SkillId)) return false;
        if (_afterHardTick.Contains(action)) return true;
        foreach (var tick in _ticks)
        {
            if (tick.Owner != owner || tick.Slot != slot || !_opening.Contains(tick)) continue;
            if (owner == model.MyUin) return true;
            if (action.SkillId == CraneResonanceMechanics.Wave && tick.Status is 1 or 4 or 8
                && action.AttackAffects.Any(f => f.Id == owner && f.Index == slot && f.IsPp)
                && !action.AttackAffects.Any(f => f.Id == action.DefenseId && f.IsPp)) return true;
            if (IsMazeFollowupHit(action, hardControl: tick.Status is 1 or 4 or 8)) return true;
        }
        return false;
    }

    // 迷境离合首回合返 PP 并追加固伤。213011、115313 的对手先中恐惧，随后只打出续段的一次威力伤害。
    private static bool IsMazeFollowupHit(AttackResInfo action, bool hardControl) =>
        action.SkillId == 3700 && action.AttackAffects is [var hit] && hit.Id == action.DefenseId
        && hit.Index == action.DefenseIndex && !hit.IsPp && hit.HpVar.HitTimes > 0
        && (hit.HpVar.HpV < 0 || hit.HpVar.HpV == 0 && hardControl);

    internal bool IsFrostRecovery(AttackResInfo action) => action is { SkillId: 1583, SkillType: 1, IsMiss: false }
        && action.AttackAffects.Any(f => f.Id == action.OffenseId && f.Index == action.OffenseIndex && f.HpVar.HpV == 150)
        && action.AttackAffects.All(f => !f.IsPp && f.HpVar.HpV > 0 && f.BuffVars.Count == 0 && f.ImmunityVars.Count == 0
            && f.ProVars is (0, 0, 0, 0, 0, 0, 0, 0)) && BlocksSelection(action);
}
