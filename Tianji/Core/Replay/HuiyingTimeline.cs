using Tianji.Core.Combat;
using Tianji.Huiying;

namespace Tianji.Core.Replay;

/// <summary>仅离线投影服务端绝对值，不调用战斗模型，不推算消耗，不发送封包。</summary>
internal sealed class HuiyingTimeline
{
    private readonly uint _mine, _rival;
    private readonly Dictionary<(uint, int), ArchivePetState> _state = new();
    private int _myActive, _rivalActive, _sequence;
    private uint _lastRound;
    internal List<ArchiveStatePoint> Points { get; } = new();
    internal bool Complete { get; private set; } = true;

    internal HuiyingTimeline(StartResponse opening)
    {
        _mine = opening.MyInfo.Id; _rival = opening.RivalInfo.Id;
        _myActive = opening.MyInfo.CIndex; _rivalActive = opening.RivalInfo.CIndex;
        foreach (var side in new[] { opening.MyInfo, opening.RivalInfo })
            foreach (var pet in side.Spirits)
            {
                bool ppKnown = pet.Skills.Any(skill => skill.PpLeft > 0);
                _state[(side.Id, pet.Index)] = new(pet.Index, pet.CurHp, pet.MaxHp, 0,
                    pet.Skills.Select(skill => new ArchivePp(skill.Id, ppKnown ? (int?)skill.PpLeft : null, 0)).ToArray());
            }
        Capture(0, "opening");
    }

    internal void Replace(ReplaceSpirit swap)
    {
        if (!_state.ContainsKey((swap.Id, swap.NewIndex)) ||
            swap.Id == _mine && _myActive == swap.NewIndex || swap.Id == _rival && _rivalActive == swap.NewIndex) return;
        Active(swap.Id, swap.NewIndex);
        _sequence++;
        // 独立0007没有回合号，只说明上一结算/开场之后的换宠观测。
        Capture(_lastRound, "replace");
    }
    internal void MarkGap() { Complete = false; _myActive = 0; _rivalActive = 0; }

    internal int? Apply(FightResult result)
    {
        _sequence++;
        _lastRound = result.Round;
        foreach (var block in result.Blocks)
        {
            if (block.Value is AttackResInfo attack)
            {
                foreach (uint side in new[] { _mine, _rival })
                {
                    int index = attack.OffenseId == side && attack.OffenseIndex > 0 ? attack.OffenseIndex :
                        attack.DefenseId == side ? attack.DefenseIndex : 0;
                    if (attack.OffenseId == side && attack.SkillType == 2 && attack.SkillId is >= 1 and <= 6 &&
                        _state.ContainsKey((side, (int)attack.SkillId))) index = (int)attack.SkillId;
                    Active(side, index);
                }
                foreach (var affect in attack.AttackAffects)
                {
                    if (affect.HpVar.HitTimes > 0 || !affect.IsPp && affect.HpVar.HpV != 0)
                        Hp(affect.Id, affect.Index, affect.HpVar.HpLeft);
                    if (affect.HasAllHp && affect.AllSpiritsHp.Count >= 6)
                        for (int i = 0; i < 6; i++) Hp(affect.Id, i + 1, affect.AllSpiritsHp[i]);
                    if (affect.IsPp && affect.PpVar.Length == 4 && _state.TryGetValue((affect.Id, affect.Index), out var pet))
                        _state[(affect.Id, affect.Index)] = pet with { Skills = pet.Skills.Select((skill, i) =>
                            skill with { Pp = affect.PpVar[i], ObservedSequence = _sequence }).ToArray() };
                }
            }
            else if (block.Value is BuffAffect buff)
            {
                ApplyBuff(buff);
                if (buff.Other is { } other) ApplyBuff(other);
            }
        }
        return Capture(result.Round, "settlement") ? _sequence : null;
    }

    private void ApplyBuff(BuffAffect buff)
    {
        if (buff.HpVar.HitTimes > 0 || buff.HpVar.HpLeft > 0) Hp(buff.Id, buff.Index, buff.HpVar.HpLeft);
    }
    private void Hp(uint side, int slot, int value)
    {
        if (_state.TryGetValue((side, slot), out var pet))
            _state[(side, slot)] = pet with { Hp = value, HpObservedSequence = _sequence };
    }
    private void Active(uint side, int slot)
    {
        if (!_state.ContainsKey((side, slot))) return;
        if (side == _mine) _myActive = slot;
        else if (side == _rival) _rivalActive = slot;
    }
    private bool Capture(uint round, string phase)
    {
        // 控制手机详情体积。超长记录明确标注状态片段未收全，出招仍保留。
        if (Points.Count >= 512) { Complete = false; return false; }
        ArchivePetState[] Side(uint id) => _state.Where(row => row.Key.Item1 == id)
            .OrderBy(row => row.Key.Item2).Select(row => row.Value).ToArray();
        Points.Add(new(_sequence, round, phase, _myActive, _rivalActive, Side(_mine), Side(_rival)));
        return true;
    }
}
