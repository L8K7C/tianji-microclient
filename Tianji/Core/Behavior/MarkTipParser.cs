using System.Text;

namespace Tianji.Core.Behavior;

/// <summary>
/// 解析播报摘要里阵亡的厄影队友和幽魂名字。
/// 阵亡后缀要换成删除线而不是原样显示；厄影队友在摘要里通常是**中间一段**
/// （防控5回合·青蚨3/4·魔能3·厄影队友：迪斯佩尔（已阵亡），爱丽赛亚（已阵亡）），
/// 所以不能只认行首。解析放 Core 里，界面只负责画线。
/// </summary>
public static class MarkTipParser
{
    public const string AllyLabel = "厄影队友";
    public const string AllyPrefix = AllyLabel + "：";
    public const string ShortAllyPrefix = "厄影[";
    public const string DeadSuffix = "（已阵亡）";
    public const string GhostPrefix = "幽魂[";
    public const string DeadGhostSuffix = "（幽魂阵亡）";

    /// <summary>清理后的文本 + 需要画删除线的名字区间（起、长）。</summary>
    public static (string Clean, (int Start, int Length)[] Strikes) Parse(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return (raw ?? "", Array.Empty<(int, int)>());
        if (!raw.Contains(DeadSuffix, StringComparison.Ordinal) && !raw.Contains(DeadGhostSuffix, StringComparison.Ordinal))
            return (raw, Array.Empty<(int, int)>());
        var dead = FindDeadNames(raw);
        if (dead.Length == 0) return (raw, Array.Empty<(int, int)>());

        var text = new StringBuilder(raw.Length);
        var ranges = new List<(int, int)>(dead.Length);
        int copied = 0;
        foreach (var (nameStart, nameLength, suffixStart, suffixLength) in dead)
        {
            text.Append(raw, copied, nameStart - copied);
            int cleanStart = text.Length;
            text.Append(raw, nameStart, nameLength);
            ranges.Add((cleanStart, nameLength));
            int nameEnd = nameStart + nameLength;
            text.Append(raw, nameEnd, suffixStart - nameEnd);
            copied = suffixStart + suffixLength;
        }
        text.Append(raw, copied, raw.Length - copied);
        return (text.ToString(), ranges.ToArray());
    }

    private static (int NameStart, int NameLength, int SuffixStart, int SuffixLength)[] FindDeadNames(string text)
    {
        var found = new List<(int NameStart, int NameLength, int SuffixStart, int SuffixLength)>();
        for (int lineStart = 0; lineStart < text.Length;)
        {
            int newline = text.IndexOf('\n', lineStart);
            int lineEnd = newline < 0 ? text.Length : newline;
            // 幽魂只有一只；专用后缀划定完整名字，兼容「暗雪莉·彼岸花」等带间隔号的名字。
            int ghostEnd = text.IndexOf(DeadGhostSuffix, lineStart, lineEnd - lineStart, StringComparison.Ordinal);
            if (ghostEnd >= 0)
            {
                int count = ghostEnd - lineStart + 1;
                int afterSuffix = ghostEnd + DeadGhostSuffix.Length;
                bool bracketed = afterSuffix < lineEnd && text[afterSuffix] == ']';
                int prefix = bracketed ? text.LastIndexOf(GhostPrefix, ghostEnd, count, StringComparison.Ordinal)
                    : Math.Max(text.LastIndexOf("幽魂:", ghostEnd, count, StringComparison.Ordinal),
                        text.LastIndexOf("幽魂：", ghostEnd, count, StringComparison.Ordinal));
                int nameStart = prefix + GhostPrefix.Length;
                if (prefix >= 0 && nameStart < ghostEnd && (!bracketed || text.IndexOf(']', nameStart, ghostEnd - nameStart) < 0))
                    found.Add((nameStart, ghostEnd - nameStart, ghostEnd, DeadGhostSuffix.Length));
            }
            int start = lineStart;
            while (start < lineEnd && char.IsWhiteSpace(text[start])) start++;
            // 方括号划定整个名单，名字中可以有「·」。旧版冒号名单以段落为界。
            int prefixAt = text.IndexOf(AllyLabel, start, lineEnd - start, StringComparison.Ordinal);
            int prefixLength = AllyLabel.Length;
            foreach (string brief in new[] { ShortAllyPrefix, "厄影：", "厄影:" })
            {
                int briefAt = text.IndexOf(brief, start, lineEnd - start, StringComparison.Ordinal);
                if (briefAt >= 0 && (prefixAt < 0 || briefAt < prefixAt))
                { prefixAt = briefAt; prefixLength = brief.Length; }
            }
            if (prefixAt >= 0)
            {
                int itemStart = prefixAt + prefixLength;
                while (itemStart < lineEnd && char.IsWhiteSpace(text[itemStart])) itemStart++;
                if (itemStart < lineEnd && text[itemStart] is ':' or '：') itemStart++;
                bool bracketed = text[prefixAt + prefixLength - 1] == '[';
                int listEnd = text.IndexOf(bracketed ? ']' : '·', itemStart, lineEnd - itemStart);
                if (listEnd < 0) listEnd = bracketed ? itemStart : lineEnd;
                for (int i = itemStart; i <= listEnd; i++)
                {
                    if (i < listEnd && text[i] is not ('、' or '，' or ',')) continue;
                    int first = itemStart, last = i;
                    while (first < last && char.IsWhiteSpace(text[first])) first++;
                    while (last > first && char.IsWhiteSpace(text[last - 1])) last--;
                    if (text.AsSpan(first, last - first).EndsWith(DeadSuffix, StringComparison.Ordinal))
                    {
                        int nameEnd = last - DeadSuffix.Length;
                        while (nameEnd > first && char.IsWhiteSpace(text[nameEnd - 1])) nameEnd--;
                        if (nameEnd > first) found.Add((first, nameEnd - first, last - DeadSuffix.Length, DeadSuffix.Length));
                    }
                    itemStart = i + 1;
                }
            }
            if (newline < 0) break;
            lineStart = newline + 1;
        }
        return found.OrderBy(range => range.NameStart).ToArray();
    }
}
