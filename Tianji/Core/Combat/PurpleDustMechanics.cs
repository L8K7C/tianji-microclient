namespace Tianji.Core.Combat;

/// <summary>按已结算的幽鳞紫尘记录受术宠物；只写卡片和摘要共用的展示标记。</summary>
internal sealed class PurpleDustMechanics
{
    internal const ushort Skill = 1527;
    internal const string Key = "purple_dust";
    private const int Threshold = 3;

    private sealed class Target
    {
        internal SpiritState? Pet;
        internal int? Layers;
        internal uint? LastHitRound;

        internal void SetLayers(int? layers)
        {
            Layers = layers;
            if (Pet is null) return;
            if (layers is not > 0)
            {
                Pet.TalentDisplayMarks.Remove(Key);
                return;
            }

            string summary = $"幽鳞紫尘 {layers}/{Threshold}";
            Pet.TalentDisplayMarks[Key] = new(Key,
                summary + "\n同一目标第3次命中触发斩杀并清空标记，施术者全技能回复1 PP。\n受术宠物换下时清除。",
                layers.ToString(), HoverOnly: false, Summary: summary) { Origin = MarkOrigin.Enemy, ResourceLayers = layers };
        }
    }

    private readonly Target _mine = new(), _rival = new();
    private uint _round;

    internal void Begin(SpiritState? mine, SpiritState? rival)
    {
        _round = 0;
        SetActive(true, mine, confirmedSwitch: true);
        SetActive(false, rival, confirmedSwitch: true);
        _mine.LastHitRound = _rival.LastHitRound = null;
    }

    internal void BeginRound(uint round)
    {
        if (round <= _round) return;
        if (round - _round > 1)
        {
            // 回放缺轮且未确认换宠时，无法从后续命中恢复准确的模三计数。
            _mine.SetLayers(null);
            _rival.SetLayers(null);
        }
        _round = round;
    }

    internal void SetActive(bool mine, SpiritState? pet, bool confirmedSwitch)
    {
        var target = mine ? _mine : _rival;
        if (ReferenceEquals(target.Pet, pet)) return;
        int? startingLayers = confirmedSwitch || target.Layers.HasValue ? 0 : null;
        target.Pet?.TalentDisplayMarks.Remove(Key);
        target.Pet = pet;
        target.SetLayers(startingLayers);
    }

    internal void ObserveHit(uint round, bool mine, SpiritState? defender, AttackResInfo attack)
    {
        var target = mine ? _rival : _mine;
        if (round != _round || target.LastHitRound == round || target.Layers is not int layers
            || defender is not { Id: > 0 } || !ReferenceEquals(target.Pet, defender) || attack.IsMiss) return;
        if (!attack.AttackAffects.Any(affect => affect.Id == attack.DefenseId && affect.Index == attack.DefenseIndex
            && (affect.HpVar.HitTimes > 0 || !affect.IsPp && affect.HpVar.HpV < 0
                || affect.BuffVars.Any(buff => buff is { Id: 5, BuffType: 1 })))) return;

        // 同侧一次主动技能可能拆成多段或同轮补包。第三次结算后立即清空。
        target.LastHitRound = round;
        target.SetLayers((layers + 1) % Threshold);
    }
}
