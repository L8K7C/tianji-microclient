namespace Tianji.Core.Combat;

/// <summary>由可归属、未截断的回血收窄资源；保留整数截断带来的歧义，不取中点。</summary>
internal static class ResourceHealingEvidence
{
    // HpV是回包中的回复量，HpLeft是封顶后的血量。超过缺失精力的HpV已经证明未截断。
    // 恰好补满则无法排除HpV也被截断，继续保留未知。
    internal static bool HasUnclippedAmount(int before, int maximum, HpVar heal) => before > 0 && maximum > 0
        && heal.HpV > 0 && heal.HpLeft == Math.Min(maximum, before + heal.HpV)
        && (heal.HpLeft < maximum || before + heal.HpV > maximum);

    internal static int? FlatReduction(SpiritState? spirit, FightResult? frame = null, AttackResInfo? healing = null)
    {
        if (spirit is null) return null;
        var preceding = frame?.Blocks.Select(b => b.Value).OfType<AttackResInfo>()
            .TakeWhile(a => !ReferenceEquals(a, healing)).ToArray() ?? Array.Empty<AttackResInfo>();
        bool newTorrent = healing is not null && preceding.Any(a => a.SkillId == PandoraTorrentMechanics.Skill
            && a.DefenseId == healing.OffenseId && a.DefenseIndex == healing.OffenseIndex && !a.IsMiss);
        // 鹤的观察器会先发布本帧结束状态；同帧改动定额减疗时不倒用那个结果。
        if (healing is not null && frame?.Blocks.Select(b => b.Value).OfType<AttackResInfo>().Any(a =>
            a.SkillId == CraneResonanceMechanics.Wave && a.DefenseId == healing.OffenseId && a.DefenseIndex == healing.OffenseIndex) == true) return null;
        int amount = 0;
        bool torrent = false;
        foreach (var (key, mark) in spirit.TalentDisplayMarks)
        {
            bool isTorrent = mark.Key == PandoraTorrentMechanics.TargetMark;
            // 资源观察器先于湮沦观察器结算，同帧先换下再回血时不能继续套用旧减疗。
            if (mark.FlatHealingReduction && mark.HealingSourceIndex > 0 && preceding.Any(a =>
                a.OffenseId == mark.HealingSourceUin && a.SkillType == 2 && a.SkillId is >= 1 and <= 6
                && a.SkillId != mark.HealingSourceIndex)) continue;
            if (mark.FlatHealingReduction && frame is not null && mark.HealingExpiresAfterSourceAction > 0
                && frame.Round >= mark.HealingExpiresAfterSourceAction && preceding.Any(a =>
                    a.OffenseId == mark.HealingSourceUin && a.SkillType is >= 1 and <= 4
                    && (a.SkillType != 1 || a.IsMiss || key.StartsWith("crane/healing/", StringComparison.Ordinal) && a.AttackAffects.Count == 0
                        || a.AttackAffects.Any(af => af.HasHpReceipt() || af.HasAllHp || af.BuffVars.Count > 0
                        || af.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0))))) continue;
            torrent |= isTorrent;
            int next = isTorrent ? 60
                : key.StartsWith("crane/healing/", StringComparison.Ordinal) ? 50 : 0;
            if (next > 0)
            {
                // 多来源是否叠加未有证据，不能直接求和；不确定持续状态也不用于反校。
                if (amount != 0 || !int.TryParse(mark.Count, out int turns) || turns <= 0) return null;
                amount = next;
            }
            else if (mark.Key == "healing_down" && !key.StartsWith("sea/healing/", StringComparison.Ordinal)) return null;
        }
        // 首段在同帧刚生效但尚未发布、或到期又重施时，不把缺少快照误认成零减疗。
        return newTorrent && !torrent ? null : amount;
    }

    internal static int? StablePercent(byte current, byte? previous)
    {
        int percent = current == 0 ? 100 : current;
        // 同招前后治疗系数改变时，攻击头是结算后值，不能强套到前面的回血。
        if (previous is { } old && (old == 0 ? 100 : old) != percent) return null;
        return percent;
    }

    internal static (int Min, int Max)? ResourceBounds(int healed, int cap, int divisor, int baseHeal, int percent, int flatReduction = 0)
    {
        if (healed <= 0 || cap <= 0 || divisor <= 0 || percent <= 0) return null;
        if (flatReduction < 0 || flatReduction > 0 && healed <= 1) return null;
        int min = -1, max = -1;
        for (int resource = 0; resource <= cap; resource++)
        {
            // 无治疗修正时两式相同；有修正时兼容“先截基础回复”与“最终截断”，不假定舍入次序。
            long first = ((long)baseHeal + resource / divisor) * percent / 100;
            long last = ((long)baseHeal * divisor + resource) * percent / (divisor * 100L);
            if (flatReduction > 0)
            {
                // 定额与比例的先后若未公开，覆盖两种次序；不把减疗后的低值误作低资源。
                long flatFirst = Math.Max(1, (long)baseHeal + resource / divisor - flatReduction) * percent / 100;
                long flatLast = Math.Max(divisor, ((long)baseHeal - flatReduction) * divisor + resource) * percent / (divisor * 100L);
                first = Math.Min(Math.Max(1, first - flatReduction), Math.Min(flatFirst, flatLast));
                last = Math.Max(Math.Max(1, last - flatReduction), Math.Max(flatFirst, flatLast));
            }
            if (healed < first || healed > last) continue;
            if (min < 0) min = resource;
            max = resource;
        }
        return min >= 0 ? (min, max) : null;
    }
}
