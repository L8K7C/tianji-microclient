namespace Tianji.Core.Combat;

/// <summary>断彖在当次承受者身上留下本局永久的逆转。实战与回放共用结算回执。</summary>
internal sealed class XuanwuReversalMarks(CombatModel model)
{
    internal const uint Species = 2584, Skill = 2279;
    internal const string Key = "xuanwu_reversal";
    private const int Capacity = 8;
    private readonly Dictionary<SpiritState, int> _layers = new();
    private readonly HashSet<SpiritState> _castersThisRound = new();
    private uint _round;
    private bool _enabled, _completeHistory;

    internal void Reset()
    {
        foreach (var target in _layers.Keys) target.TalentDisplayMarks.Remove(Key);
        _layers.Clear();
        _castersThisRound.Clear();
        _round = 0;
        _enabled = false;
        _completeHistory = false;
    }

    internal void Begin()
    {
        _enabled = model.MySpirits.Any(p => p.Id == Species) || model.RivalSpirits.Any(p => p.Id == Species);
        _completeHistory = model.Round == 0;
    }

    internal void ObserveRound(FightResult frame)
    {
        if (!_enabled || frame.Round < _round || frame.Round < model.Round) return;
        if (frame.Round != _round)
        {
            if (_completeHistory && frame.Round - _round > 1)
            {
                _completeHistory = false;
                foreach (var (target, layers) in _layers) Publish(target, layers);
            }
            _round = frame.Round;
            _castersThisRound.Clear();
        }

        int order = 0;
        foreach (var block in frame.Blocks)
        {
            if (block.Value is not AttackResInfo a) continue;
            order++;
            if (a.SkillId != Skill || a.SkillType is not (1 or 5) || a.OffenseId == a.DefenseId
                || frame.ReportCutoff?.AllowsCast(order, a.OffenseId, a.OffenseIndex, Skill) == false
                || model.State.SideOf(a.OffenseId) is not { } casters || model.State.SideOf(a.DefenseId) is not { } targets
                || BattleState.Find(casters, a.OffenseIndex) is not { Id: Species } caster
                || BattleState.Find(targets, a.DefenseIndex) is not { Id: > 0 } target
                || !Executed(frame, a) || !_castersThisRound.Add(caster)) continue;

            int layers = Math.Min(Capacity, _layers.GetValueOrDefault(target) + 1);
            _layers[target] = layers;
            Publish(target, layers);
        }
    }

    private bool Executed(FightResult frame, AttackResInfo action)
    {
        if (action.AttackAffects.Any(f => f.HasHpReceipt() || f.HasAllHp)) return true;
        // 已执行的断彖即使提示未命中也挂标记。周期结束后的空 type5 通知不代表一次发动。
        if (action.SkillType != 1) return false;
        if (action.IsMiss || action.IsHurt && action.OffenseId == model.MyUin
            && model.ContinuationActions.Matches(frame.Round, action.OffenseIndex, Skill)) return true;

        // 170954 R35：本侧唯一正式出招，只有施放者的四格 PP 回执，次轮续段与全队治疗可复核。
        return action.IsHurt && frame.CombatResInfo is { Finished: 0 }
            && action.AttackAffects.Any(f => f.Id == action.OffenseId && f.Index == action.OffenseIndex && f.IsPp)
            && frame.Blocks.Count(b => b.Value is AttackResInfo { SkillType: >= 1 and <= 4 } other
                && other.OffenseId == action.OffenseId) == 1;
    }

    private void Publish(SpiritState target, int layers)
    {
        string? count = _completeHistory || layers == Capacity ? layers.ToString() : null;
        string summary = count is null ? "逆转" : $"逆转{count}层";
        string tip = summary + "（断彖）\n标记穿透斗转，断彖伤害仍受斗转阻挡。换下或阵亡均保留，每只宠物最多8层。\n"
            + (layers == Capacity ? "已达8层，" : "达到8层时，")
            + "这只宠物对敌使用技能时，威力伤害原数作用于自身，依赖该段威力伤害的吸血失效。";
        target.TalentDisplayMarks[Key] = PetMarkDefinition.Reversal.Create(tip, summary, count, MarkOrigin.Enemy);
    }
}
