namespace Tianji.Core.Combat;

// 背包顺序为攻、防、魔攻、魔抗、速度、精力。冻结成面板顺序，避免 byte[] 被 JSON 编成 Base64。
internal sealed record OwnTrainingEvidence(IReadOnlyList<int>? Effort, byte? Nature, IReadOnlyList<int>? Ivs,
    IntimacyReading Intimacy)
{
    /// <summary>0xB061A 的观察时刻；超过 5 分钟仍保留性格/努力/个体，但标记不新鲜。</summary>
    public long ObservedAtMs { get; init; }
    public bool Fresh { get; init; } = true;

    internal static OwnTrainingEvidence From(TeamPet bag, long observedAtMs = 0, bool fresh = true)
    {
        static IReadOnlyList<int> PanelOrder(int[] values)
        {
            int hp = values[5];
            Array.Copy(values, 0, values, 1, 5);
            values[0] = hp;
            return Array.AsReadOnly(values);
        }
        return new(
            bag.Efforts.Count == 6 && bag.Efforts.Sum(v => (int)v) <= 510
                ? PanelOrder(bag.Efforts.Select(v => (int)v).ToArray()) : null,
            bag.NatureId is >= 1 and <= 25 ? bag.NatureId : null,
            bag.Talents.Count == 6 && bag.Talents.All(v => v <= 31)
                ? PanelOrder(bag.Talents.Select(v => (int)v).ToArray()) : null, bag.Intimacy)
        {
            ObservedAtMs = observedAtMs,
            Fresh = fresh,
        };
    }
}

/// <summary>本局开局前已收到的本人面板。只复用已有背包观察入口，不发查询、不读取强化等级。</summary>
public sealed record OwnBattlePanelEvidence(ushort Attack, uint CatchTime, long ObservedAtMs)
{
    public static void Capture(CombatModel model, uint account, IReadOnlyList<TeamPet> team, long observedAtMs, long nowMs)
    {
        foreach (var sp in model.MySpirits)
        {
            sp.OwnPanelEvidence = null;
            sp.OwnTraining = null;
        }
        if(account==0||account!=model.MyUin||observedAtMs<=0||nowMs<observedAtMs)return;
        bool trainingFresh=nowMs-observedAtMs<=300000;
        foreach(var sp in model.MySpirits)
        {
            if(sp.Index is <1 or >6||sp.Level==0||model.MySpirits.Count(s=>s.Id==sp.Id)!=1)continue;
            var matches=team.Where(p=>p.Slot==sp.Index&&p.Species==sp.Id&&p.Level==sp.Level).ToArray();
            if(matches.Length!=1||team.Count(p=>p.Species==sp.Id)!=1)continue;
            var bag=matches[0];
            if (bag.CatchTime == 0 || bag.Skills.Count is < 1 or > 4 ||
                !bag.Skills.Select(s => s.Id).SequenceEqual(sp.SkillIds.Where(id => id != 0))) continue;
            sp.OwnTraining = OwnTrainingEvidence.From(bag, observedAtMs, trainingFresh);
            // 原有攻击面板证据仍要求四格全部确认。
            if (!trainingFresh || bag.Skills.Count != 4 || bag.PanelAttack is not > 0) continue;
            sp.OwnPanelEvidence=new(bag.PanelAttack.Value,bag.CatchTime,observedAtMs);
        }
    }
}
