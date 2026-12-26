using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.Core.Pet;

/// <summary>亲密培养 CGI 的会话凭证（来自游戏进程内存里的 spirit_train URL）。</summary>
public sealed record SpiritTrainCredentials(
    string AngelUin,
    string AngelKey,
    string Skey,
    string Unknown)
{
    public bool IsComplete =>
        !string.IsNullOrWhiteSpace(AngelUin) &&
        !string.IsNullOrWhiteSpace(AngelKey) &&
        !string.IsNullOrWhiteSpace(Skey) &&
        !string.IsNullOrWhiteSpace(Unknown);

    public string Describe() =>
        "uin=" + AngelUin + " keyLen=" + AngelKey.Length + " skeyLen=" + Skey.Length + " unkLen=" + Unknown.Length;

    /// <summary>从一条 spirit_train?... 请求 URL 里解析凭证。</summary>
    public static SpiritTrainCredentials? ParseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        int q = url.IndexOf('?');
        var query = q >= 0 ? url[(q + 1)..] : url;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            map[part[..eq]] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        string Get(params string[] keys)
        {
            foreach (var k in keys) if (map.TryGetValue(k, out var v)) return v;
            return "";
        }
        var c = new SpiritTrainCredentials(Get("angel_uin", "uin"), Get("angel_key"), Get("skey"), Get("unkown", "unknown"));
        return c.IsComplete ? c : null;
    }
}

public sealed record SpiritTrainState(
    bool Ok,
    string Message,
    int Times,
    int Limit,
    int PetId,
    int Level,
    long CatchTime,
    int Intimacy,
    int Type,
    IReadOnlyList<int> Attrs,
    string Raw = "")
{
    public string Describe() =>
        "ok=" + Ok + " times=" + Times + "/" + Limit + " pet=" + PetId + " lv=" + Level +
        " catch=" + CatchTime + " intimacy=" + Intimacy + " type=" + Type +
        " attrs=" + string.Join(",", Attrs);
}

public sealed record SpiritTrainResult(bool Ok, string Message, string Raw = "")
{
    public int? RelationType { get; init; }
}

/// <summary>
/// 宠物亲密关系按服务端编号显示。
/// 服务端 `PetInfo/type` 是 1-based（0 = 无关系）。
/// 已实测：**4 = 灵犀**（游戏宠物面板徽章显示「灵犀」）、**5 = 友好**、**0 = 无**。
/// </summary>
public static class SpiritRelation
{
    public const int None = 0;
    public const int Friendly = 5;
    private static readonly string[] Names = { "无", "亲密", "不弃", "形影", "灵犀", "友好" };

    public static string NameOf(int type) => type >= 0 && type < Names.Length ? Names[type] : "未知(" + type + ")";

    /// <summary>UI 目标序号（0 亲密 / 1 不弃 / 2 形影 / 3 灵犀 / 4 友好）→ 服务端 type。</summary>
    public static int FromUiIndex(int index) => index < 0 ? 1 : index + 1;
    public static string UiName(int index) => NameOf(FromUiIndex(index));
}

/// <summary>
/// 51 项加点方案依次按精力、攻击、魔攻、防御、魔抗排序。
/// 每项取 0 / 10 / 20，合计 50，编号从 1 开始。
/// </summary>
public static class AddTypeTable
{
    private static readonly int[] Steps = [0, 10, 20];
    private static readonly (int Atk, int Ma, int Hp, int Def, int Md)[] Combinations =
        (from hp in Steps
         from atk in Steps
         from ma in Steps
         from def in Steps
         let md = 50 - hp - atk - ma - def
         where Steps.Contains(md)
         select (atk, ma, hp, def, md)).ToArray();

    /// <summary>按五项数值查找加点方案编号。</summary>
        public static int? Lookup(int atk, int ma, int hp, int def, int md)
        {
            int index = Array.IndexOf(Combinations, (atk, ma, hp, def, md));
            return index < 0 ? null : index + 1;
        }

        /// <summary>把 1..51 的 addtype 还原成五项亲密加点（精力/攻击/防御/魔攻/魔抗，各 0/10/20，合计 50）。</summary>
        public static (int Hp, int Atk, int Def, int Ma, int Md)? Points(int addType)
        {
            if (addType is < 1 or > 51) return null;
            var c = Combinations[addType - 1];
            return (c.Hp, c.Atk, c.Def, c.Ma, c.Md);
        }
    }

public sealed record SpiritTrainUseResult(
    bool Ok, string Message, int Score, int Intimacy, IReadOnlyList<int> Attrs, int Num, string Raw);

/// <summary>一种培养道具的实测参数。type/index 来自真机抓到的 spirit_train URL，不是推断。</summary>
public sealed record SpiritTrainItem(string Name, long Id, int Type, int Index);

// 仅血脉只读查询的归因；不返回原始响应或凭证，不把查询失败当作“未装备”。
internal enum BloodGiftReadStatus { Success, InvalidTarget, LoginRequired, RequestFailed, InvalidResponse }
internal readonly record struct BloodGiftReadResult(uint? Index, BloodGiftReadStatus Status);

/// <summary>
/// 洛克王国宠物亲密培养：https://17roco.qq.com/cgi-bin/spirit_train
/// 不是 ADF 封包，是 HTTP GET + XML；封包助手抓不到是正常的。
/// </summary>
public sealed class SpiritTrainClient
{
    public const string BaseUrl = "https://17roco.qq.com/cgi-bin/spirit_train";
    public const string HasItemUrl = "https://17roco.qq.com/cgi-bin/has_item";
    public const string BuyItemsUrl = "https://17roco.qq.com/cgi-bin/buy_items";

    // 三种培养道具（手册记录的分类 id）
    public const long ItemTreat = 67373731;   // 海洋之心，type=2
    public const long ItemHealth = 67373701;  // 圣水，type=1
    public const long ItemFood = 67373623;    // 云朵棉花糖，type=0

    /// <summary>
    /// 圣水 type=1 index=2；海洋之心 type=2 index=2。
    /// 表里没有确认培养参数的道具不参与发送。
    /// </summary>
    public static readonly IReadOnlyList<SpiritTrainItem> Items = new[]
    {
        new SpiritTrainItem("云朵棉花糖", 67373623, 0, 0),
        new SpiritTrainItem("彩虹棒棒糖", 67373597, 0, 0),
        new SpiritTrainItem("火花便当", 67373634, 0, 1),
        new SpiritTrainItem("金豌豆", 67373667, 0, 2),
        new SpiritTrainItem("圣水", 67373701, 1, 2),
        new SpiritTrainItem("海洋之心", 67373731, 2, 2),
    };

    public static SpiritTrainItem? ItemByName(string? name) =>
        string.IsNullOrEmpty(name)
            ? null
            : Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.Ordinal));

    /// <summary>诊断回调：每条请求 URL（凭证已打码）+ 响应原文都会来这里。null 时不记录。</summary>
    public Action<string>? Trace { get; set; }
    internal FlashLoginRoute LoginRoute { get; init; } = FlashLoginRoute.Official;
    internal sealed record QueryTiming(int HttpStatus, long ElapsedMs, long? HttpDateMinusStartMs, string Outcome);
    internal Action<QueryTiming>? ObserveFirstQuery;
    internal Func<bool>? CanRetryFirstQuery;

    private readonly SpiritTrainCredentials _c;
    private readonly HttpClient _http;

    public SpiritTrainClient(SpiritTrainCredentials credentials, HttpClient? http = null)
    {
        _c = credentials;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124.0 Safari/537.36");
    }

    private string Common(string cmd, params (string Key, string Value)[] extra)
    {
        var q = new List<string>
        {
            "angel_uin=" + Uri.EscapeDataString(_c.AngelUin),
            "angel_key=" + Uri.EscapeDataString(_c.AngelKey),
            "time=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            "cmd=" + cmd,
            "unkown=" + Uri.EscapeDataString(_c.Unknown),
            "skey=" + Uri.EscapeDataString(_c.Skey),
        };
        q.AddRange(extra.Select(e => e.Key + "=" + Uri.EscapeDataString(e.Value)));
        return string.Join("&", q);
    }

    internal bool UsesSameCredentialsAs(SpiritTrainClient other) => _c == other._c && LoginRoute == other.LoginRoute;
    internal bool UsesSameAccountAs(SpiritTrainClient other) => _c.AngelUin == other._c.AngelUin;

    internal async Task<BloodGiftReadResult> ReadEquippedBloodGiftAsync(uint uin, int slot,
        Func<bool> stillOutsideBattle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (uin == 0 || !uint.TryParse(_c.AngelUin, out uint account) || account != uin ||
            slot is < 1 or > 6 || !stillOutsideBattle()) return new(null, BloodGiftReadStatus.InvalidTarget);
        var target = ("index", slot.ToString(CultureInfo.InvariantCulture));
        var platform = ("platfrom", LoginRoute.Channel);
        var (doc, _, status) = await FetchAsync(BloodGiftWire.Url + "?" + Common("0", target, platform), ct).ConfigureAwait(false);
        if (!stillOutsideBattle()) return new(null, BloodGiftReadStatus.InvalidTarget);
        if (status is 401 or 403) return new(null, BloodGiftReadStatus.LoginRequired);
        if (status is < 200 or >= 300) return new(null, BloodGiftReadStatus.RequestFailed);
        var index = BloodGiftWire.ReadEquippedIndex(doc);
        return index is { } known ? new(known, BloodGiftReadStatus.Success)
            : new(null, BloodGiftReadStatus.InvalidResponse);
    }

    // 既有换装/网页方案继续沿用可空索引接口；只有明确成功才给出实际装备项。
    internal async Task<uint?> ReadEquippedBloodGiftIndexAsync(uint uin, int slot,
        Func<bool> stillOutsideBattle, CancellationToken ct)
    {
        var result = await ReadEquippedBloodGiftAsync(uin, slot, stillOutsideBattle, ct).ConfigureAwait(false);
        return result.Status == BloodGiftReadStatus.Success ? result.Index : null;
    }

    internal async Task<bool> ChangeBloodGiftAsync(uint uin, int slot, uint index, Func<bool> stillOutsideBattle,
        CancellationToken ct, uint? expectedIndex = null)
    {
        if (!BloodGiftWire.ValidIndex(index) || expectedIndex.HasValue && !BloodGiftWire.ValidIndex(expectedIndex.Value))
            return false;
        var current = await ReadEquippedBloodGiftIndexAsync(uin, slot, stillOutsideBattle, ct).ConfigureAwait(false);
        if (current is null || expectedIndex.HasValue && current != expectedIndex || !stillOutsideBattle()) return false;
        if (current == index) return true;
        var target = ("index", slot.ToString(CultureInfo.InvariantCulture));
        var platform = ("platfrom", LoginRoute.Channel);
        string change = BloodGiftWire.Url + "?" + Common("4", target,
            ("bloodindex", index.ToString(CultureInfo.InvariantCulture)), platform);
        var (result, _, _) = await FetchAsync(change, ct).ConfigureAwait(false);
        if (!BloodGiftWire.Accepted(result) || !stillOutsideBattle()) return false;
        return await ReadEquippedBloodGiftIndexAsync(uin, slot, stillOutsideBattle, ct).ConfigureAwait(false) == index;
    }

    private static readonly Regex SecretQuery = new(@"(angel_key|skey|unkown)=([^&]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>日志用：凭证值只留前 6 位，其余打码；其余参数原样保留（协议字段才是证据）。</summary>
    public static string Redact(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        return SecretQuery.Replace(url, m =>
        {
            var name = m.Groups[1].Value;
            var v = Uri.UnescapeDataString(m.Groups[2].Value);
            var shown = v.Length <= 6 ? new string('*', v.Length) : v[..6] + "…*" + (v.Length - 6);
            return name + "=" + shown;
        });
    }

    private static string Clip(string? s, int max = 700)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[..max] + "…(len=" + s.Length + ")";
    }

    private async Task<(XDocument? Doc, string Raw, int Status)> FetchAsync(string url, CancellationToken ct,
        Action<DateTimeOffset?>? observeDate = null, Func<bool>? retryQuery = null,
        Action<string>? queryFailure = null)
    {
        try
        {
            using var resp = retryQuery is null ? await _http.GetAsync(url, ct).ConfigureAwait(false) :
                await WindowRenewalFailure.ConfirmAsync(() => _http.GetAsync(url, ct), retryQuery,
                    ex => Trace?.Invoke("培养首次查询建连前补试 " + WindowRenewalFailure.From(ex).Kind), ct)
                    .ConfigureAwait(false);
            observeDate?.Invoke(resp.Headers.Date);
            int code = (int)resp.StatusCode;
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Trace?.Invoke("GET " + Redact(url) + " -> HTTP " + code + " body=" + Clip(text));
            if (!resp.IsSuccessStatusCode) return (null, text, code);
            XDocument? doc = null;
            try { doc = XDocument.Parse(text); }
            catch (Exception ex) { Trace?.Invoke("XML 解析失败 " + ex.Message + " body=" + Clip(text, 200)); }
            return (doc, text, code);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            string reason = WindowRenewalFailure.From(ex).Kind;
            queryFailure?.Invoke(reason);
            Trace?.Invoke("HTTP 异常 " + reason);
            return (null, reason, 0);
        }
    }

    /// <summary>原样 GET 一段 URL 并返回响应文本（探针用，便于把服务器原文打出来）。</summary>
    public async Task<string> RawGetAsync(string url, CancellationToken ct = default)
    {
        var (_, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        return raw;
    }

    private static SpiritTrainResult ResultOf(XDocument? doc, string raw)
    {
        if (doc is null) return new SpiritTrainResult(false, "HTTP/XML 解析失败", raw);
        var value = doc.Root?.Element("result")?.Attribute("value")?.Value;
        var msg = doc.Root?.Element("result")?.Element("msg")?.Value ?? "";
        return new SpiritTrainResult(value == "0", string.IsNullOrEmpty(msg) ? "ok" : msg, raw);
    }

    /// <summary>cmd=0：读今日次数、catch_time、亲密度类型/属性。</summary>
    public async Task<SpiritTrainState> QueryAsync(int petId, int platform = 0, CancellationToken ct = default,
        long expectedCatchTime = 0)
    {
        var observer = Interlocked.Exchange(ref ObserveFirstQuery, null);
        var retryQuery = Interlocked.Exchange(ref CanRetryFirstQuery, null);
        string? failure = null;
        var started = DateTimeOffset.UtcNow;
        long tick = Environment.TickCount64;
        DateTimeOffset? responseDate = null;
        var url = BaseUrl + "?" + Common("0",
            ("id", petId.ToString(CultureInfo.InvariantCulture)),
            ("platfrom", platform.ToString(CultureInfo.InvariantCulture)));
        var (doc, raw, status) = await FetchAsync(url, ct, observer is null ? null : date => responseDate = date,
            retryQuery, reason => failure = reason).ConfigureAwait(false);
        if (observer is not null)
        {
            var result = doc?.Root?.Element("result");
            var message = result?.Element("msg")?.Value;
            string outcome = result is null ? "unreadable" : result.Attribute("value")?.Value == "0" ? "ok"
                : message?.Contains("签名校验失败") == true && message.Contains("时间戳超时") ? "signature_expired" : "rejected";
            observer(new(status, Environment.TickCount64 - tick,
                responseDate?.ToUnixTimeMilliseconds() - started.ToUnixTimeMilliseconds(), failure ?? outcome));
        }
        if (doc is null)
        {
            string message = failure switch
            {
                "dns" => "宠物服务域名解析失败",
                "refused" => "宠物服务连接被拒绝",
                "tls" => "宠物服务安全连接失败",
                "proxy" => "宠物服务代理连接失败",
                not null => "未能读取宠物服务回复",
                _ when status is < 200 or >= 300 => $"宠物服务返回 HTTP {status}",
                _ => "宠物服务回复格式异常"
            };
            return new SpiritTrainState(false, message, 0, 0, petId, 0, 0, 0, 0, Array.Empty<int>(), raw);
        }

        var root = doc.Root!;
        var matches = root.Elements("PetInfo").Where(p => Int(p.Element("id")?.Value) == petId &&
            (expectedCatchTime <= 0 || Long(p.Element("catch_time")?.Value) == expectedCatchTime)).Take(2).ToArray();
        var pet = matches.Length == 1 ? matches[0] : null;
        var attrs = pet?.Elements("attr").Select(e => int.TryParse(e.Value, out var v) ? v : 0).ToList() ?? new List<int>();
        return new SpiritTrainState(
            root.Element("result")?.Attribute("value")?.Value == "0",
            root.Element("result")?.Element("msg")?.Value ?? "",
            Int(root.Element("times")?.Value),
            Int(root.Element("limit")?.Value),
            Int(pet?.Element("id")?.Value),
            Int(pet?.Element("level")?.Value),
            Long(pet?.Element("catch_time")?.Value),
            Int(pet?.Element("intimacy")?.Value),
            int.TryParse(pet?.Element("type")?.Value, out int type) ? type : -1,
            attrs,
            raw);
    }

    private static int Int(string? s) => int.TryParse(s, out var v) ? v : 0;
    private static long Long(string? s) => long.TryParse(s, out var v) ? v : 0;

    /// <summary>cmd=1：使用道具培养。type/index 必须与实测表一致（见 <see cref="Items"/>）。</summary>
    public async Task<SpiritTrainResult> UseItemAsync(int petId, long catchTime, int type, int index,
        long itemId, int num, CancellationToken ct = default)
    {
        var url = BaseUrl + "?" + Common("1",
            ("id", petId.ToString(CultureInfo.InvariantCulture)),
            ("catchtime", catchTime.ToString(CultureInfo.InvariantCulture)),
            ("type", type.ToString(CultureInfo.InvariantCulture)),
            ("index", index.ToString(CultureInfo.InvariantCulture)),
            ("itemid", itemId.ToString(CultureInfo.InvariantCulture)),
            ("num", num.ToString(CultureInfo.InvariantCulture)));
        var (doc, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        return ResultOf(doc, raw);
    }

    /// <summary>
    /// cmd=6：提交属性分配。**必须带 catchtime** —— 不带服务器回「请求参数错误」，
    /// 带上才进入业务判断（实测返回「该宠物不满足条件」）。addtype=50 是手册记录的档位。
    /// </summary>
    public async Task<SpiritTrainResult> CommitAsync(int petId, long catchTime, int addType = 50,
        CancellationToken ct = default)
    {
        var url = BaseUrl + "?" + Common("6",
            ("id", petId.ToString(CultureInfo.InvariantCulture)),
            ("catchtime", catchTime.ToString(CultureInfo.InvariantCulture)),
            ("addtype", addType.ToString(CultureInfo.InvariantCulture)),
            ("platfrom", LoginRoute.Channel));
        var (doc, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        return ResultOf(doc, raw);
    }

    /// <summary>
    /// cmd=1 的结构化版本。注意：**num 传大于 1 服务器也只吃 1 个**（回包 <num>1</num>），
    /// 要 N 个就发 N 次，每次 num=1。
    /// </summary>
    public async Task<SpiritTrainUseResult> UseItemExAsync(int petId, long catchTime, int type, int index,
        long itemId, int num, CancellationToken ct = default)
    {
        var url = BaseUrl + "?" + Common("1",
            ("id", petId.ToString(CultureInfo.InvariantCulture)),
            ("catchtime", catchTime.ToString(CultureInfo.InvariantCulture)),
            ("type", type.ToString(CultureInfo.InvariantCulture)),
            ("index", index.ToString(CultureInfo.InvariantCulture)),
            ("itemid", itemId.ToString(CultureInfo.InvariantCulture)),
            ("num", num.ToString(CultureInfo.InvariantCulture)),
            ("platfrom", LoginRoute.Channel));
        var (doc, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        var res = ResultOf(doc, raw);
        var root = doc?.Root;
        var attrs = root?.Elements("attr").Select(e => int.TryParse(e.Value, out var v) ? v : 0).ToList()
                    ?? new List<int>();
        return new SpiritTrainUseResult(res.Ok, res.Message,
            Int(root?.Element("score")?.Value),
            int.TryParse(root?.Element("intimacy")?.Value, out int intimacy) ? intimacy : -1,
            attrs,
            Int(root?.Element("num")?.Value),
            raw);
    }

    /// <summary>
    /// cmd=4：提交/确认。携带 id、catchtime 和当前游戏渠道 platfrom。
    /// cmd=6 只负责"分配属性"，cmd=4 才像"让关系落地"的那一步。
    /// </summary>
    public async Task<SpiritTrainResult> ConfirmAsync(int petId, long catchTime, CancellationToken ct = default)
    {
        var url = BaseUrl + "?" + Common("4",
            ("id", petId.ToString(CultureInfo.InvariantCulture)),
            ("catchtime", catchTime.ToString(CultureInfo.InvariantCulture)),
            ("platfrom", LoginRoute.Channel));
        var (doc, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        var result = ResultOf(doc, raw);
        var types = doc?.Root?.Descendants("type").Take(2).ToArray();
        return result.Ok && types is { Length: 1 } && int.TryParse(types[0].Value, out int type) &&
            type is > SpiritRelation.None and <= SpiritRelation.Friendly
            ? result with { RelationType = type }
            : result;
    }

    /// <summary>
    /// cmd=8：遗忘/重置亲密度。与 cmd=6 同样必须带 catchtime —— 只带 id 时服务器回「请求参数错误」。
    /// </summary>
    public async Task<SpiritTrainResult> ResetAsync(int petId, long catchTime, CancellationToken ct = default)
    {
        var url = BaseUrl + "?" + Common("8",
            ("id", petId.ToString(CultureInfo.InvariantCulture)),
            ("catchtime", catchTime.ToString(CultureInfo.InvariantCulture)),
            ("platfrom", LoginRoute.Channel));
        var (doc, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        return ResultOf(doc, raw);
    }

    /// <summary>仅使用回包中明确给出的库存数量。</summary>
    internal async Task<int?> QueryInventoryCountAsync(long itemId, int type, CancellationToken ct)
    {
        var (doc, _, _) = await FetchAsync(BaseUrl + "?" + Common("5"), ct).ConfigureAwait(false);
        if (doc?.Root is not { } root || root.Element("result")?.Attribute("value")?.Value is not (null or "0"))
            return null;

        foreach (var item in root.Descendants("item"))
        {
            if (long.TryParse(item.Attribute("id")?.Value, out long id) && id == itemId &&
                int.TryParse(item.Attribute("type")?.Value, out int itemType) && itemType == type &&
                int.TryParse(item.Attribute("count")?.Value, out int count) && count >= 0)
                return count;
        }
        return null;
    }

    /// <summary>has_item：flag=0 表示没有；返回 null 表示回包里没有 flag（参数或结构不对，不能据此判断）。</summary>
    public async Task<bool?> HasItemAsync(long itemId, int platform = 0, CancellationToken ct = default)
    {
        // 服务器要求带 cmd=0，否则回 <Result value="-1"><Msg>cmd不正确</Msg>，也不带 flag。
        var url = HasItemUrl + "?angel_uin=" + Uri.EscapeDataString(_c.AngelUin) +
                  "&angel_key=" + Uri.EscapeDataString(_c.AngelKey) +
                  "&itemId=" + itemId.ToString(CultureInfo.InvariantCulture) +
                  "&platfrom=" + platform.ToString(CultureInfo.InvariantCulture) +
                  "&cmd=0";
        Trace?.Invoke("has_item itemId=" + itemId);
        var (doc, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        // 服务器有时回 <Angel><Result value="-1"><Msg>cmd不正确</Msg>，此时没有 flag —— 不能当成「有道具」。
        var flag = doc?.Root?.Element("flag")?.Value;
        if (flag is null)
        {
            Trace?.Invoke("has_item itemId=" + itemId + " 没有 flag 字段（回包没读懂）raw=" + raw);
            return null;
        }
        Trace?.Invoke("has_item itemId=" + itemId + " flag=" + flag);
        return flag != "0";
    }

    /// <summary>buy_items：ran 用随机数防缓存。</summary>
    public async Task<SpiritTrainResult> BuyItemsAsync(long itemId, int num, CancellationToken ct = default)
    {
        var ran = Random.Shared.Next(100000, 999999).ToString(CultureInfo.InvariantCulture);
        var url = BuyItemsUrl + "?angel_uin=" + Uri.EscapeDataString(_c.AngelUin) +
                  "&angel_key=" + Uri.EscapeDataString(_c.AngelKey) +
                  "&id=" + itemId.ToString(CultureInfo.InvariantCulture) +
                  "&num=" + num.ToString(CultureInfo.InvariantCulture) +
                  "&ran=" + ran;
        var (doc, raw, _) = await FetchAsync(url, ct).ConfigureAwait(false);
        return ResultOf(doc, raw);
    }
}
