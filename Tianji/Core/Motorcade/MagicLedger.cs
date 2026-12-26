using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Tianji.Core.Behavior;

namespace Tianji.Core.Motorcade;

/// <summary>魔法账本结果。</summary>
public sealed class LedgerResult
{
    public bool Ok;
    public string Message = "";
    public long Money;
    /// <summary>服务器原话，便于排查。</summary>
    public string Raw = "";
}

/// <summary>
/// 魔法账本：一条写死参数的 GET，没有签名。
/// 签名由服务端按登录态校验，客户端不参与。
/// </summary>
public sealed class MagicLedger
{
    /// <summary>星河里写死的 CGI 段。</summary>
    public const string CgiPath = "hurdle_game_award?id=2121&score=10000&type=2";

    public static string CgiTemplate => FlashLoginRoute.Official.GameCgiTemplate;

    public delegate void LogHandler(int color, string text);

    private readonly HttpClient _http;
    private readonly LogHandler _log;

    public MagicLedger(HttpClient? http = null, LogHandler? log = null)
    {
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, UseCookies = true })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _log = log ?? ((_, _) => { });
    }

    /// <summary>按登录票据拼出完整 URL。</summary>
    public static string BuildUrl(string angelUin, string angelKey, string skey, long unkown,
        FlashLoginRoute? route = null)
    {
        return string.Format(route?.GameCgiTemplate ?? CgiTemplate, CgiPath, unkown, skey, angelKey, angelUin);
    }

    /// <summary>发起一次领奖。</summary>
    public async Task<LedgerResult> ClaimAsync(string angelUin, string angelKey, string skey,
        CancellationToken ct = default, FlashLoginRoute? route = null)
    {
        var res = new LedgerResult();
        string url;
        try { url = BuildUrl(angelUin, angelKey, skey, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), route); }
        catch (Exception ex) { res.Message = "URL 拼接失败：" + ex.Message; return res; }

        string xml;
        try
        {
            xml = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            res.Message = "请检查网络";
            res.Raw = ex.Message;
            _log(0xFF, "魔法账本: 请检查网络");
            return res;
        }

        res.Raw = xml;
        if (string.IsNullOrWhiteSpace(xml))
        {
            res.Message = "请检查网络";
            _log(0xFF, "魔法账本: 请检查网络");
            return res;
        }

        res.Message = ExtractTag(xml, "msg");
        string moneyText = ExtractTag(xml, "money");
        if (long.TryParse(moneyText, out long money)) res.Money = money;

        res.Ok = res.Message.Contains("成功") || res.Money > 0;
        _log(res.Ok ? 0x80FF : 0xFF,
             "魔法账本: " + (res.Ok ? "成功获得奖励" : res.Message) + (res.Money > 0 ? " 币 " + res.Money : ""));
        return res;
    }

    /// <summary>取标签内的文本；带 CDATA 也能取。</summary>
    public static string ExtractTag(string xml, string tag)
    {
        if (string.IsNullOrEmpty(xml)) return "";
        try
        {
            var doc = XDocument.Parse(xml);
            var el = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == tag);
            if (el is not null) return el.Value.Trim();
        }
        catch { }

        string open = "<" + tag + ">";
        string close = "</" + tag + ">";
        int a = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (a < 0) return "";
        a += open.Length;
        int b = xml.IndexOf(close, a, StringComparison.OrdinalIgnoreCase);
        if (b < 0) return "";
        string v = xml.Substring(a, b - a).Trim();
        if (v.StartsWith("<![CDATA[")) v = v.Substring(9);
        if (v.EndsWith("]]>")) v = v.Substring(0, v.Length - 3);
        return v.Trim();
    }
}
