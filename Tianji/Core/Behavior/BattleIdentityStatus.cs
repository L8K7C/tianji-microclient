namespace Tianji.Core.Behavior;

/// <summary>状态栏保留完整身份；没有真实段位时回退QQ，不让查询反馈挤掉名字。</summary>
internal static class BattleIdentityStatus
{
    internal static string Format(bool mine, string? name, uint uin, string? rank)
    {
        name = name?.Replace('\r', ' ').Replace('\n', ' ').Trim() ?? "";
        rank = rank?.Trim();
        if (name.Length == 0 && uin == 0) return "";
        string prefix = mine ? "我方:" : "对方:";
        if (!string.IsNullOrEmpty(rank)) return prefix + (name.Length > 0 ? name : uin.ToString()) + "(" + rank + ")";
        if (name.Length == 0) return prefix + uin;
        return prefix + name + (uin == 0 ? "" : "(" + uin + ")");
    }
}
