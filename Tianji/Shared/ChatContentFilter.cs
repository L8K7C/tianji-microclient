using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tianji.Chat;

internal static class ChatContentFilter
{
    private static readonly string[] Insults =
    [
        "傻逼", "傻屄", "傻比", "傻b", "煞笔", "煞筆", "脑残", "腦殘", "狗杂种", "狗雜種",
        "狗东西", "狗東西", "狗儿子", "狗兒子", "废物东西", "廢物東西", "你是废物", "你是廢物",
        "操你妈", "操你媽", "草你妈", "草你媽", "艹你妈", "艹你媽", "去你妈", "去你媽",
        "你妈死了", "你媽死了", "死全家", "全家死光", "妈的逼", "媽的逼"
    ];

    // 缩写按独立词判断，避免误拦 USB、class 等正常用语。匹配副本不改变消息正文。
    private static readonly Regex AbusiveWord = new(
        @"(?<![a-z0-9])(?:s[\W_]*b|n[\W_]*m[\W_]*s[\W_]*l|c[\W_]*n[\W_]*m|fuck[\W_]*you|motherfucker|asshole)(?![a-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsBlocked(string text)
    {
        var words = new StringBuilder(text.Length);
        var compact = new StringBuilder(text.Length);
        string normalized;
        try { normalized = text.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return true; }
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format) continue;
            string value = rune.ToString();
            words.Append(value);
            if (Rune.IsLetterOrDigit(rune)) compact.Append(value);
        }
        var joined = compact.ToString();
        return Insults.Any(term => joined.Contains(term, StringComparison.OrdinalIgnoreCase))
            || AbusiveWord.IsMatch(words.ToString());
    }
}
