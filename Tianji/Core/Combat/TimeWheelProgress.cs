using System.Globalization;

namespace Tianji.Core.Combat;

/// <summary>时轮的展示刻度。667是技能增益饱和点，不冒充服务端资源上限。</summary>
public sealed record TimeWheelProgress(long Min, long? Max, int MaxHp)
{
    public int Half => MaxHp / 2 + 1;
    public int SixtyFive => (int)((long)MaxHp * 65 / 100) + 1;
    public int Limit => Math.Max(667, SixtyFive);
    public string? Display => Min > 667 ? "667+" : Max == Min ? Min.ToString(CultureInfo.InvariantCulture) : null;
    public int[] Nodes => new[] { Half, SixtyFive, 600, 667 }.Distinct().OrderBy(n => n).ToArray();
    private string KnownBonus(string skill, decimal factor, int cap)
    {
        int low = (int)Math.Min(cap, Min * factor);
        int high = Max is long maximum ? (int)Math.Min(cap, maximum * factor) : cap;
        return low == high ? $"{skill}＋{low}威力" : "";
    }
    public string BonusText => string.Join(" · ", new[]
    {
        KnownBonus("迷境", .15m, 100),
        Min >= SixtyFive ? KnownBonus("裁光", .1m, 60) : "",
    }.Where(text => text.Length > 0));
    public string Tip => $"{Half}（严格大于50%最大精力）：裁光视对手魔防为−1；迷境后续威力伤害＜120时可提升魔攻。"
        + $"\n{SixtyFive}（严格大于65%最大精力）：裁光必中并开始获得10%时轮的增威。"
        + "\n600：裁光增威达到60点上限。\n667：迷境增威达到100点上限。自身换下清零。";
}
