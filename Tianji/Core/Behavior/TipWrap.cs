using System.Text;

namespace Tianji.Core.Behavior;

/// <summary>
/// 悬停提示折行：WinForms ToolTip 不会自动换行，长技能描述会拉成横跨整个窗口的一条（玩家反馈"太挡视野"）。
/// 按显示宽度折行：汉字/全角算 2，ASCII 算 1，默认一行 48 个单位（约 24 个汉字）。
/// 原有的换行保留；标点不放到行首（允许它稍微超出一点，挂在上一行末尾）。
/// </summary>
public static class TipWrap
{
    public const int DefaultUnits = 48;

    private const string NoLineStart = "，。、；：！？）》」』”’,.;:!?)";

    public static string Wrap(string? text, int maxUnits = DefaultUnits)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        if (maxUnits < 2) maxUnits = 2;
        var sb = new StringBuilder(text.Length + 16);
        bool first = true;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (!first) sb.Append('\n');
            first = false;
            int units = 0;
            foreach (var ch in line)
            {
                int w = ch > 0x7F ? 2 : 1;
                if (units > 0 && units + w > maxUnits && NoLineStart.IndexOf(ch) < 0)
                {
                    sb.Append('\n');
                    units = 0;
                }
                sb.Append(ch);
                units += w;
            }
        }
        return sb.ToString();
    }
}
