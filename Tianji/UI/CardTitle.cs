namespace Tianji.UI;

/// <summary>
/// 卡头标题拆成「性别/血脉前缀」+「宠物名」。
/// Split：名字前缀全部拆出（旧用法）；SplitGender：只拆性别符号（奶位高亮，[亲密] 也染蓝）。
/// </summary>
internal static class CardTitle
{
    public static (string Prefix, string Name) Split(string title)
    {
        if (string.IsNullOrEmpty(title)) return ("", "");
        int i = title.LastIndexOf("]  ", StringComparison.Ordinal);
        if (i >= 0) return (title[..(i + 3)], title[(i + 3)..]);
        i = title.LastIndexOf("] ", StringComparison.Ordinal);
        if (i >= 0) return (title[..(i + 2)], title[(i + 2)..]);
        i = title.LastIndexOf("  ", StringComparison.Ordinal);
        if (i >= 0) return (title[..(i + 2)], title[(i + 2)..]);
        return ("", title);
    }

    /// <summary>
    /// 奶位高亮用：只把性别符号留黑，「[灵犀] 海芙约式」整段染色。
    /// </summary>
    public static (string Prefix, string Name) SplitGender(string title)
    {
        if (string.IsNullOrEmpty(title)) return ("", "");
        if (title[0] is '♂' or '♀')
        {
            int i = 1;
            while (i < title.Length && title[i] == ' ') i++;
            return (title[..i], title[i..]);
        }
        return ("", title);
    }
}
