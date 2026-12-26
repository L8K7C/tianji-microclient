namespace Tianji.Core.Combat;

/// <summary>禁锢在本轮行动后生效，一个来源保留两次已观察自然轮的结算。</summary>
internal sealed class SealMechanics(CombatModel model)
{
    internal const uint EvilWail = 2399, Coercion = 3228, SandTomb = 1654;
    private static bool IsSealSkill(uint skill) => skill is EvilWail or Coercion or SandTomb;
    private const int SettlementCount = 2;
    private const int ControlMask = (1 << 0) | (1 << 3) | (1 << 7); // 睡眠、冰冻、恐惧

    private sealed class Window(uint skill, byte source, uint targetOwner, byte target, uint applied)
    {
        internal readonly uint Skill = skill;
        internal readonly byte Source = source;
        internal readonly uint TargetOwner = targetOwner;
        internal byte Target = target;
        internal readonly uint Applied = applied;
        internal int Remaining = SettlementCount;
        internal bool SourceDefeated;
        internal uint CancelFrom;
    }

    internal readonly record struct Status(uint Owner, byte Index, bool Applied, int Remaining);
    internal sealed record Closure(List<ContinuationEffectNotice> Settlements, List<Status> Statuses);

    private readonly Dictionary<uint, Window> _windows = new();
    private readonly Dictionary<uint, Window> _applications = new();
    private uint _round, _closed;
    private bool _observed;
    private (int Mine, int Rival) _activeAtEnd;

    internal void Reset()
    {
        _windows.Clear();
        _applications.Clear();
        _round = _closed = 0;
        _observed = false;
        _activeAtEnd = default;
    }

    private SpiritState? Find(uint owner, int slot) =>
        model.State.SideOf(owner) is { } team ? BattleState.Find(team, slot) : null;

    private int EndingSlot(uint owner) => owner == model.MyUin ? _activeAtEnd.Mine : _activeAtEnd.Rival;

    private void Clear(uint owner, Window effect)
    {
        if (Find(effect.TargetOwner, effect.Target) is { } target && target.SealSourceSkill == effect.Skill
            && target.SealSourceUin == owner && target.SealSourceIndex == effect.Source)
            CombatModel.ClearSeal(target);
    }

    private static void Apply(uint owner, Window effect, SpiritState target, uint round)
    {
        target.SealTurns = effect.Remaining;
        target.SealStartRound = round;
        target.SealSourceUin = owner;
        target.SealSourceIndex = effect.Source;
        target.SealSourceSkill = effect.Skill;
        target.SealManagedByRules = true;
    }

    internal void OnReplace(ReplaceSpirit change)
    {
        if (change.OldIndex == change.NewIndex || Find(change.Id, change.OldIndex) is not { Died: true }) return;
        if (_windows.TryGetValue(change.Id, out var window) && window.Source == change.OldIndex)
            window.SourceDefeated = true;
        if (_applications.TryGetValue(change.Id, out var application) && application.Source == change.OldIndex)
            application.SourceDefeated = true;
    }

    internal void ObserveRound(FightResult result)
    {
        if (result.Round <= _closed || result.CombatResInfo is { Finished: not 0 }) return;
        if (_windows.Count == 0 && _applications.Count == 0 && !result.Blocks.Any(block =>
            block.Value is AttackResInfo { SkillType: 1 } attack && IsSealSkill(attack.SkillId))) return;
        if (result.Round != _round)
        {
            _round = result.Round;
            _applications.Clear();
            _observed = false;
        }
        _activeAtEnd = (model.MyActiveIndex, model.RivalActiveIndex);
        int order = 0;
        var activeSwaps = new HashSet<(uint Owner, byte Slot)>();
        foreach (var block in result.Blocks)
        {
            if (block.Value is not AttackResInfo attack) continue;
            order++;
            // type2 的出招位等于换入位才是主动换宠；离场位的头表示被动换位。
            if (attack.SkillType == CombatSession.SkillTypeChangeSpirit && attack.SkillId == attack.OffenseIndex
                && attack.SkillId is >= 1 and <= 6)
                activeSwaps.Add((attack.OffenseId, attack.OffenseIndex));
            if (attack is not { SkillType: 1, IsMiss: false } || !IsSealSkill(attack.SkillId) ||
                attack.OffenseId != model.MyUin && attack.OffenseId != model.RivalUin ||
                attack.DefenseId != (attack.OffenseId == model.MyUin ? model.RivalUin : model.MyUin) ||
                Find(attack.OffenseId, attack.OffenseIndex) is not { Id: > 0 } ||
                Find(attack.DefenseId, attack.DefenseIndex) is not { Id: > 0 } target ||
                result.ReportCutoff?.AllowsCast(order, attack.OffenseId, attack.OffenseIndex, attack.SkillId) == false) continue;

            // 胁天重施转入诱导分支时，原技能规则会清除当前目标上的同源禁锢。
            if (attack.CoercionSealApplied == false && _windows.TryGetValue(attack.OffenseId, out var prior)
                && prior.Skill == Coercion && prior.Source == attack.OffenseIndex && prior.Target == attack.DefenseIndex)
                prior.CancelFrom = result.Round;

            if (!ConfirmsSeal(attack)) continue;
            _applications.TryAdd(attack.OffenseId,
                new(attack.SkillId, attack.OffenseIndex, attack.DefenseId, attack.DefenseIndex, result.Round));
            if (attack.SkillId == Coercion && target.SealSourceSkill == Coercion)
                target.SealManagedByRules = true;
        }
        _observed |= result.CombatResInfo is { Finished: 0 } || order > 0
            || result.Blocks.Any(block => block.Value is BuffAffect);

        foreach (var (owner, effect) in _windows.Concat(_applications))
        {
            effect.SourceDefeated |= Find(owner, effect.Source) is { Died: true }
                || result.ReportCutoff?.Defeats.Any(d => d.Uin == owner && d.Index == effect.Source) == true;
            int slot = EndingSlot(owner);
            if (effect.SourceDefeated || slot == effect.Source || !activeSwaps.Contains((owner, (byte)slot))) continue;
            effect.CancelFrom = result.Round;
            Clear(owner, effect);
        }
    }

    private static bool ConfirmsSeal(AttackResInfo attack) => attack.SkillId switch
    {
        Coercion => attack.CoercionSealApplied == true,
        SandTomb => attack.IsHurt || attack.AttackAffects.Count > 0,
        EvilWail => (attack.OtherImbuff & 0x8000) == 0 && (attack.OtherImbuff & ControlMask) != ControlMask
            && attack.AttackAffects.Any(affect => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex
                && (affect.HpVar.HitTimes > 0 || !affect.IsPp && affect.HpVar.HpV < 0)),
        _ => false,
    };

    internal bool HasPendingRound(uint round) => round == _round && round > _closed && _observed
        && (_windows.Count > 0 || _applications.Count > 0);

    internal Closure? FinishRound(uint round)
    {
        if (!HasPendingRound(round)) return null;
        _closed = round;
        var closed = new Closure([], []);
        foreach (var (owner, effect) in _windows.ToArray())
        {
            if (round <= effect.Applied) continue;
            int slot = EndingSlot(effect.TargetOwner);
            bool replaced = slot != effect.Target;
            if (effect.CancelFrom != 0 && effect.CancelFrom <= round
                || replaced && Find(effect.TargetOwner, effect.Target) is not { Died: true })
            {
                Clear(owner, effect);
                _windows.Remove(owner);
                continue;
            }

            // 同一施加者成功重施同名技能时，旧结算由本轮的新禁锢替换。
            if (_applications.TryGetValue(owner, out var refreshed) && refreshed.CancelFrom == 0
                && refreshed.Source == effect.Source && refreshed.Skill == effect.Skill) continue;

            int remaining = --effect.Remaining;
            closed.Settlements.Add(new(round, 0, owner, effect.Source, effect.Skill, SettlementCount - remaining)
                { SettlesAfterKnockout = true });
            if (replaced)
            {
                Clear(owner, effect);
                effect.Target = (byte)slot;
            }
            var target = Find(effect.TargetOwner, effect.Target);
            if (target is { Id: > 0, Died: false })
            {
                if (!replaced || remaining > 0)
                    closed.Statuses.Add(new(effect.TargetOwner, effect.Target, replaced, remaining));
                if (remaining > 0 && effect.CancelFrom == 0) Apply(owner, effect, target, round);
            }
            if (remaining == 0)
            {
                Clear(owner, effect);
                _windows.Remove(owner);
            }
        }

        // 结算未被重施替换的旧窗口后，再挂本轮确认的新禁锢。新禁锢从下轮开始结算。
        foreach (var (owner, effect) in _applications)
        {
            if (effect.CancelFrom != 0 && effect.CancelFrom <= round) continue;
            if (_windows.TryGetValue(owner, out var previous)) Clear(owner, previous);
            _windows[owner] = effect;
            int endingSlot = EndingSlot(effect.TargetOwner);
            var target = Find(effect.TargetOwner, effect.Target);
            if (target is not { Id: > 0, Died: false }) continue;
            // 首轮双方行动结束时才挂禁锢。对手当轮换宠，状态跟到回合末在场的宠物。
            if (endingSlot != effect.Target)
            {
                if (Find(effect.TargetOwner, endingSlot) is not { Id: > 0, Died: false } incoming) continue;
                Clear(owner, effect);
                effect.Target = (byte)endingSlot;
                target = incoming;
            }
            // 同一目标本轮有新禁锢时，回合末只显示新挂上的状态。
            closed.Statuses.RemoveAll(status => status.Owner == effect.TargetOwner && status.Index == effect.Target);
            closed.Statuses.Add(new(effect.TargetOwner, effect.Target, true, effect.Remaining));
            if (effect.CancelFrom == 0) Apply(owner, effect, target, round);
        }
        _applications.Clear();
        return closed;
    }
}
