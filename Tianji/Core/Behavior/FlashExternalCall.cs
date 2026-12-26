using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Tianji.Core.Behavior;

/// <summary>仅接已知的Flash平台/支付入口；不解释脚本、不保存或转发票据。</summary>
public static class FlashExternalCall
{
    public const string PlatformMethod = "get_platfrom_src"; // 官方AS的拼写
    public static string PlatformResult => PlatformResultFor(FlashLoginRoute.Official);
    public static string PlatformResultFor(FlashLoginRoute route) => $"<number>{route.Channel}</number>";
    public const string NullResult = "<null/>";
    // 2026-12-02：腾讯充值中心两个入口——洛克钻(c=lkmzty) / 洛克王国VIP(c=lkwg)。
    // 之前两者都用 c=lkwg，商城点「充值钻石」会落到 VIP 开通页（用户截图实证）。
    public const string DiamondRechargeUrl = "https://pay.qq.com/ipay/index.shtml?c=lkmzty";
    public const string VipRechargeUrl = "https://pay.qq.com/ipay/index.shtml?c=lkwg";
    public const string MatchPermission = "tianjiMatchPermissionV1";
    public const string LegacyCombatUi = "tianjiLegacyCombatUi48";
    public const string LegacyCombatUiFallback = "tianjiLegacyCombatUiFallback";
    public sealed record Invocation(string Method, int PaymentType = -1, uint Account = 0, string Mode = "", string Url = "");

    public static bool TryParse(string? request, out Invocation? invocation)
    {
        invocation = null;
        if (request is null || request.Length is < 1 or > 32768) return false;
        try
        {
            using var reader = XmlReader.Create(new StringReader(request), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768 });
            var root = XElement.Load(reader);
            if (root.Name != "invoke" || root.Elements().Count() != 1 || root.Element("arguments") is not { } args) return false;
            string? method = (string?)root.Attribute("name");
            if ((method is PlatformMethod or LegacyCombatUi or LegacyCombatUiFallback) && !args.Elements().Any())
            { invocation = new(method); return true; }
            if (method == MatchPermission)
            {
                var fields = args.Elements().ToArray();
                if (fields.Length != 2 || fields[0].Name != "string" || fields[1].Name != "string"
                    || fields.Any(f => f.HasElements) || fields[1].Value is not ("ladder" or "peak" or "element")
                    || !uint.TryParse(fields[0].Value, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out uint account) || account == 0) return false;
                invocation = new(method, Account: account, Mode: fields[1].Value);
                return true;
            }
            if (method != "startPay" || args.Elements().Count() != 1 || args.Element("string") is not { HasElements: false } value) return false;
            using var json = JsonDocument.Parse(value.Value, new JsonDocumentOptions { MaxDepth = 12 });
            var body = json.RootElement;
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("type", out var type)
                || !type.TryGetInt32(out int kind) || kind is < 0 or > 2) return false;
            // 活动直购（type=2）由游戏传入活动页 URL：只接受 https 的腾讯官方域名，其它一律拒绝。
            string activityUrl = "";
            if (kind == 2)
            {
                if (!body.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String) return false;
                activityUrl = NormalizeActivityUrl(url.GetString() ?? "");
                if (!IsAllowedActivityUrl(activityUrl)) return false;
            }
            invocation = new(method, kind, Url: activityUrl);
            return true;
        }
        catch (Exception e) when (e is XmlException or JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    /// <summary>只用于诊断日志：返回方法名与支付类型/活动页域名，绝不返回票据原文。</summary>
    internal static string Describe(string request)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(request), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768 });
            var root = XElement.Load(reader);
            string method = (string?)root.Attribute("name") ?? "?";
            if (method != "startPay") return "call " + method;
            string text = root.Element("arguments")?.Element("string")?.Value ?? "";
            using var json = JsonDocument.Parse(text);
            var body = json.RootElement;
            int type = body.TryGetProperty("type", out var t) && t.TryGetInt32(out int kind) ? kind : -1;
            string host = "";
            string urlInfo = "url=none";
            if (body.TryGetProperty("url", out var u))
            {
                if (u.ValueKind == JsonValueKind.String)
                {
                    string raw = (u.GetString() ?? "").Trim();
                    string normalized = NormalizeActivityUrl(raw);
                    urlInfo = "urlLen=" + raw.Length + " rawHead=" + SafeUrlHead(raw);
                    if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri)) { host = uri.Host; urlInfo += " scheme=" + uri.Scheme + " path=" + SafePath(uri); }
                }
                else urlInfo = "urlKind=" + u.ValueKind;
            }
            var keys = string.Join(",", body.EnumerateObject().Select(p => p.Name));
            int num = body.TryGetProperty("num", out var n) && n.TryGetInt32(out int amount) ? amount : -1;
            return "startPay type=" + type + " num=" + num + " " + urlInfo + " host=" + host + " keys=" + keys;
        }
        catch { return "call unparsed"; }
    }

    /// <summary>游戏有时给 //host/path 或 /path：补成 https 绝对地址再校验。</summary>
    internal static string NormalizeActivityUrl(string raw)
    {
        string url = (raw ?? "").Trim();
        if (url.StartsWith("//", StringComparison.Ordinal)) return "https:" + url;
        if (url.StartsWith("/", StringComparison.Ordinal)) return "https://17roco.qq.com" + url;
        return url;
    }

    /// <summary>诊断用：只保留协议/域名/路径，去掉查询串与账号密码（那里可能有票据）。</summary>
    private static string SafePath(Uri uri) => uri.AbsolutePath.Length > 80 ? uri.AbsolutePath[..80] : uri.AbsolutePath;

    private static string SafeUrlHead(string raw)
    {
        string head = raw.Length <= 24 ? raw : raw[..24];
        int cut = head.IndexOfAny(new[] { '?', '#', '&' });
        return cut >= 0 ? head[..cut] : head;
    }

    internal static bool IsAllowedActivityUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2048) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (!string.IsNullOrEmpty(uri.Fragment) && uri.Fragment.Length > 256) return false;
        string host = uri.Host;
        return host.Equals("qq.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".qq.com", StringComparison.OrdinalIgnoreCase);
    }
}
