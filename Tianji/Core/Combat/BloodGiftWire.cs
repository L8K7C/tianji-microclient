using System.Globalization;
using System.Xml.Linq;

namespace Tianji.Core.Combat;

public readonly record struct BloodGiftChange(uint Uin, int Slot, uint Index);

public static class BloodGiftWire
{
    public const string Url = "https://17roco.qq.com/cgi-bin/blood_gift";

    public static bool ValidIndex(uint index) => index is <= 2 or 4;

    public static bool IsEndpoint(string url) => url.StartsWith(Url + "?", StringComparison.OrdinalIgnoreCase);

    public static BloodGiftChange? ReadChange(string url)
    {
        if (!IsEndpoint(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        uint uin = 0, slot = 0, index = uint.MaxValue, cmd = 0;
        foreach (var part in uri.Query[1..].Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0 || !uint.TryParse(part.AsSpan(eq + 1), NumberStyles.None, CultureInfo.InvariantCulture, out uint value))
                continue;
            switch (part[..eq])
            {
                case "angel_uin": uin = value; break;
                case "index": slot = value; break;
                case "bloodindex": index = value; break;
                case "cmd": cmd = value; break;
            }
        }
        return cmd == 4 && slot is >= 1 and <= 6 && uin != 0 && ValidIndex(index)
            ? new BloodGiftChange(uin, (int)slot, index) : null;
    }

    public static bool Accepted(XDocument? doc) =>
        doc?.Root?.DescendantsAndSelf("msg").FirstOrDefault()?.Value.Trim() == "ok";

    public static uint? ReadEquippedIndex(XDocument? doc)
    {
        if (doc?.Root is not { } root) return null;
        var messages = root.DescendantsAndSelf("msg").Take(2).ToArray();
        var indices = root.Descendants("dressInfo").Take(2).ToArray();
        // 重复/嵌套或缺字段都不能确认当前装备；-1/MAX也不是已核实的卸下选项4。
        if (messages.Length != 1 || messages[0].HasElements || messages[0].Value.Trim() != "ok"
            || indices.Length != 1 || indices[0].HasElements) return null;
        return uint.TryParse(indices[0].Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && ValidIndex(index) ? index : null;
    }
}
