using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>百分比只用红/绿加号，定额沿用黄色减疗图标；不改变服务端系数或机制计数。</summary>
internal static class HealingDisplay
{
    internal const string RateDown = "healing_rate_down", RateUp = "healing_rate_up";
    internal static TalentDisplayMark? ServerRate(byte? rate, IEnumerable<TalentDisplayMark>? marks = null)
    {
        if (rate is null or 0 or 100) return null;
        string label = rate < 100 ? "减疗" : "增疗";
        var all = (marks ?? Array.Empty<TalentDisplayMark>()).ToArray();
        bool otherRateSource = all.Any(m => m.HealingPreviewName != "日月齐光"
            && (m.Key == HealingRateWindowMechanics.Key || m.Key == "healing_down" && !m.FlatHealingReduction));
        if (rate == 70 && !otherRateSource && all.Any(m => m.ExclusiveDaylightRate && m.HealingPreviewHidden)) return null;
        var durations = all.Where(m => !m.HealingPreviewHidden
            && (m.Count is null || CompactMarkText.ConfirmedCount(m.Count) is not null)).Select(m =>
            m.Key == HealingRateWindowMechanics.Key ? CompactMarkText.ConfirmedTooltip(m.Tip)
            : m.Key == "healing_down" && !m.FlatHealingReduction
                ? System.Text.RegularExpressions.Regex.Match(CompactMarkText.ConfirmedTooltip(m.Tip),
                    @"(?:还剩|剩余|持续)?\s*\d+\s*回合").Value.Trim() : "")
            .Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        string tip = $"{label} · 精力回复系数{rate}%";
        if (durations.Length > 0) tip += "\n" + string.Join("\n", durations);
        return new(rate < 100 ? RateDown : RateUp, tip, rate + "%", HoverOnly:false, Summary:label + rate + "%");
    }
    internal static TalentDisplayMark Marker(TalentDisplayMark mark)
    {
        if (mark.HealingPreviewCount is { } preview && mark.HealingPreviewName is { } name)
            mark = mark with { Count = preview, Tip = $"{name}：减疗预告{preview}回合\n" + mark.Tip,
                Summary = (mark.Summary?.Split('·')[0] ?? name) + "·" + preview + "回合" };
        if (mark.FlatHealingReduction || mark.Key == PandoraTorrentMechanics.SettledMark)
            return mark with { Key="healing_down" };
        if(mark.Key=="healing_down")
        {
            string confirmed = CompactMarkText.ConfirmedTooltip(mark.Tip);
            var percent=System.Text.RegularExpressions.Regex.Match(confirmed,@"(?:降低|减少|削减)\s*(\d+)%");
            string? rate=(mark.Count is null || CompactMarkText.ConfirmedCount(mark.Count) is not null)
                && percent.Success&&int.TryParse(percent.Groups[1].Value,out int reduction)
                ? Math.Max(0,100-reduction)+"%" : null;
            return mark with {Key=RateDown,Tip=rate is null ? "减疗" : "减疗 · 精力回复系数"+rate+"（技能推断）\n"+confirmed,
                Count=rate,Summary=rate is null?"减疗":"减疗"+rate};
        }
        return mark;
    }
}
