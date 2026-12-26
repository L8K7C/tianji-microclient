using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Tianji.Core.Behavior;

/// <summary>
/// 2026-11-30：活动直购收银台（腾讯米大师 minipay）链接拼装。
/// 游戏 startPay type=2 给的是相对 goods-token 链接 + 本局会话票据；官方网页版把它们拼成
/// pay.qq.com/midas/minipay_v2/views/cpay/goods.shtml?… 再打开。
/// 这里只做同样的本地拼装，直接把页面交给内嵌 WebView2；票据只在内存里用，不落盘、不写日志。
/// </summary>
public static class MiniPayLink
{
    public const string GoodsPage = "https://pay.qq.com/midas/minipay_v2/views/cpay/goods.shtml";
    public const string PlatformTag = "lkwg-guanwang_zhigou-website";

    public sealed record Fields(uint Uin, string OpenId, string OpenKey, string GoodsUrl);

    /// <summary>从 startPay 的 XML+JSON 里读活动直购字段；读不到或格式不对返回 false（不抛异常、不写日志）。</summary>
    public static bool TryReadPayment(string? request, out Fields? fields)
    {
        fields = null;
        if (request is null || request.Length is < 1 or > 32768) return false;
        try
        {
            using var reader = XmlReader.Create(new StringReader(request), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768 });
            var root = XElement.Load(reader);
            if (root.Name != "invoke" || (string?)root.Attribute("name") != "startPay") return false;
            string text = root.Element("arguments")?.Element("string")?.Value ?? "";
            using var json = JsonDocument.Parse(text);
            var body = json.RootElement;
            if (body.ValueKind != JsonValueKind.Object) return false;
            if (!body.TryGetProperty("type", out var type) || !type.TryGetInt32(out int kind) || kind != 2) return false;
            if (!TryGetString(body, "uin", out string uinText) || !uint.TryParse(uinText,
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint uin)
                || uin < 10000) return false;
            if (!TryGetString(body, "openid", out string openId) || !IsTicket(openId)) return false;
            if (!TryGetString(body, "access_token", out string openKey) || !IsTicket(openKey)) return false;
            if (!TryGetString(body, "url", out string goodsUrl)) return false;
            string relative = GoodsTokenPath(goodsUrl);
            if (relative.Length == 0) return false;
            fields = new Fields(uin, openId, openKey, relative);
            return true;
        }
        catch (Exception e) when (e is XmlException or JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    /// <summary>拼官方收银台 URL；字段不合法返回 false。</summary>
    public static bool TryBuildGoodsUrl(Fields? fields, out string url)
    {
        url = "";
        if (fields is null) return false;
        if (fields.Uin < 10000) return false;
        if (!IsTicket(fields.OpenId) || !IsTicket(fields.OpenKey)) return false;
        if (fields.GoodsUrl.Length is 0 or > 2048 || fields.GoodsUrl[0] != '/') return false;
        var sb = new System.Text.StringBuilder(GoodsPage);
        sb.Append("?appid=").Append(fields.Uin);
        sb.Append("&pf=").Append(PlatformTag);
        sb.Append("&openid=").Append(Uri.EscapeDataString(fields.OpenId));
        sb.Append("&openkey=").Append(Uri.EscapeDataString(fields.OpenKey));
        sb.Append("&session_id=openid&session_type=kp_accesstoken&zoneid=1");
        sb.Append("&goodstokenurl=").Append(Uri.EscapeDataString(fields.GoodsUrl));
        sb.Append("&supportCloseConfirm=1");
        url = sb.ToString();
        return true;
    }

    /// <summary>票据只允许可见 ASCII 字母数字，长度 8..256。</summary>
    private static bool IsTicket(string? value)
        => !string.IsNullOrEmpty(value) && value.Length is >= 8 and <= 256 && value.All(c => char.IsAsciiLetterOrDigit(c));

    private static bool TryGetString(JsonElement body, string name, out string value)
    {
        value = "";
        if (!body.TryGetProperty(name, out var element)) return false;
        if (element.ValueKind == JsonValueKind.String) { value = (element.GetString() ?? "").Trim(); return value.Length > 0; }
        if (element.ValueKind == JsonValueKind.Number) { value = element.GetRawText(); return true; }
        return false;
    }

    /// <summary>把游戏给的地址收敛成 goodstokenurl 需要的「路径+查询」：相对路径原样，绝对地址只取 PathAndQuery。</summary>
    private static string GoodsTokenPath(string raw)
    {
        string url = (raw ?? "").Trim();
        if (url.Length == 0) return "";
        if (url[0] == '/') return url.Length <= 2048 ? url : "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)) return "";
        if (!(uri.Host.Equals("qq.com", StringComparison.OrdinalIgnoreCase)
              || uri.Host.EndsWith(".qq.com", StringComparison.OrdinalIgnoreCase))) return "";
        string path = uri.PathAndQuery;
        return path.Length is > 0 and <= 2048 ? path : "";
    }
}
