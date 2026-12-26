namespace Tianji.Core.Combat;

public enum MarkOrigin { Unspecified, Self, Ally, Enemy }

/// <summary>
/// 独立的血脉/技能机制展示记录；只读模型快照，不修改真实HP、PP或技能。
/// 自身资源默认只进血脉悬停；明确施加在目标身上的持续效果才令HoverOnly=false。
/// 字典键由观察器命名空间隔离；记录本身不可变，SpiritState.Copy复制字典即可冻结。
/// </summary>
public sealed record TalentDisplayMark(string Key, string Tip, string? Count = null, bool HoverOnly = true,
    string? Summary = null)
{
    // 仅传递确定的资源量。Count 也可能是持续回合，不能一律作为层数。
    internal int? ResourceLayers { get; init; }
    // 只在发布快照时固定数值。附属资源的 ID 由导出白名单指定，不解析悬停文字。
    internal int? SecondaryLayers { get; init; }
    internal int? TertiaryLayers { get; init; }
    internal (int? Power, int? Solid, int? HealDown)? MoonResources { get; init; }
    internal int? DamageCap { get; init; }
    internal static int? Consensus(IEnumerable<int> candidates)
    {
        int? result = null;
        foreach (var value in candidates)
        {
            if (value < 0 || result.HasValue && value != result.Value) return null;
            result = value;
        }
        return result;
    }
    public MarkOrigin Origin { get; init; }
    public bool FlatHealingReduction { get; init; }
    public TimeWheelProgress? TimeWheel { get; init; }
    public PanlongMechanics.Readout? Panlong { get; init; }
    // 供回血证据使用的结构化时点；避免拿回合结束展示值反套同回合先手回血。
    public uint HealingSourceUin { get; init; }
    public byte HealingSourceIndex { get; init; }
    public uint HealingExpiresAfterSourceAction { get; init; }
    // 预告只供界面使用。Count/真实行动窗口继续供回血反校读取，隐藏不能删掉实际效果。
    public bool HealingPreviewHidden { get; init; }
    public string? HealingPreviewCount { get; init; }
    public string? HealingPreviewName { get; init; }
    public bool ExclusiveDaylightRate { get; init; }
    // 服务端百分比只能覆盖同类推断，不能隐藏独立的定额减疗。
    public bool HiddenByHealingRate(bool rateKnown) => Key == "healing_down" && rateKnown && !FlatHealingReduction;
}
