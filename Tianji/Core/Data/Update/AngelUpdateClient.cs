using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tianji.Core.Data.Update;

/// <summary>上一次见到的缓存协商信息（来自 update-state.json）。</summary>
public sealed record RemoteValidators(string? ETag, string? LastModified, long? ContentLength);

public enum CheckOutcome
{
    /// <summary>304 或条件请求确认未变。</summary>
    Unchanged,
    /// <summary>200，有变化；`Body` 非空表示条件 GET 顺手带回了正文。</summary>
    Changed,
}

public sealed record UpdateCheck(CheckOutcome Outcome, RemoteValidators Validators, byte[]? Body, int StatusCode);

public sealed record DownloadedAsset(byte[] Bytes, string? ETag, string? LastModified, long? DeclaredLength);

/// <summary>
/// 官方 CDN 的只读客户端：HEAD 优先（ETag / Last-Modified / Content-Length），
/// HEAD 不被支持时退回条件 GET（304 = 未变）。关自动解压，拿原始字节。
/// </summary>
public sealed class AngelUpdateClient : IDisposable
{
    public const string DefaultAngelUrl = "https://res.17roco.qq.com/conf/Angel.config?60450";
    public const string DefaultWeatherUrl = "https://res.17roco.qq.com/plugins/Combat/CombatConfig.xml";

    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
        "Chrome/124.0.0.0 Safari/537.36";

    // 属性顺序不固定：用两个 lookahead，name="config" 与 src 谁先谁后都能取。
    private static readonly Regex ConfigConfRegex = new(
        @"<Conf\b(?=[^>]*\bname\s*=\s*""config"")(?=[^>]*\bsrc\s*=\s*""([^""]+)"")[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HttpClient DohClient = CreateDohClient();
    private static readonly Dictionary<string, (IPAddress Ip, long Expires)> DnsCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient _http;

    public AngelUpdateClient(
        HttpMessageHandler? handler = null,
        string? angelUrl = null,
        string? weatherUrl = null,
        TimeSpan? timeout = null,
        string? userAgent = null)
    {
        var ownsHandler = handler is null;
        handler ??= CreateDirectHandler();

        _http = new HttpClient(handler, disposeHandler: ownsHandler)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(60),
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent ?? DefaultUserAgent);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");

        AngelUrl = string.IsNullOrWhiteSpace(angelUrl) ? ResolveAngelUrl() : angelUrl;
        WeatherUrl = string.IsNullOrWhiteSpace(weatherUrl) ? ResolveWeatherUrl() : weatherUrl;
    }

    public string AngelUrl { get; }
    public string WeatherUrl { get; }

    /// <summary>单次操作最多尝试次数（含第一次）；默认不重试，离线交给 UpdateService 退避。</summary>
    public int MaxAttempts { get; set; } = 1;

    // ---------------- 检查 ----------------

    public async Task<UpdateCheck> CheckAsync(RemoteValidators? known, CancellationToken ct = default, string? sourceUrl = null)
    {
        var url = sourceUrl ?? AngelUrl;
        try
        {
            using var head = BuildRequest(HttpMethod.Head, url, known);
            using var response = await _http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if ((int)response.StatusCode == 304)
                return new UpdateCheck(CheckOutcome.Unchanged, ReadValidators(response, known), null, 304);

            if (response.StatusCode == HttpStatusCode.OK)
                return new UpdateCheck(CheckOutcome.Changed, ReadValidators(response, known), null, (int)response.StatusCode);
        }
        catch (HttpRequestException)
        {
            // HEAD 被拒/连接异常 → 退回条件 GET；GET 也失败时由上层记离线。
        }

        return await ConditionalGetAsync(url, known, ct).ConfigureAwait(false);
    }

    private async Task<UpdateCheck> ConditionalGetAsync(string url, RemoteValidators? known, CancellationToken ct)
    {
        using var request = BuildRequest(HttpMethod.Get, url, known);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if ((int)response.StatusCode == 304)
            return new UpdateCheck(CheckOutcome.Unchanged, ReadValidators(response, known), null, 304);

        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
        var bytes = await ReadBodyAsync(response, ct).ConfigureAwait(false);
        return new UpdateCheck(CheckOutcome.Changed, ReadValidators(response, known), bytes, (int)response.StatusCode);
    }

    // ---------------- 下载 ----------------

    public async Task<DownloadedAsset> DownloadAsync(string url, CancellationToken ct = default)
    {
        Exception? last = null;
        var attempts = Math.Max(1, MaxAttempts);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                using var request = BuildRequest(HttpMethod.Get, url, null);
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

                if ((int)response.StatusCode == 304)
                    throw new InvalidDataException("下载请求收到 304，缺少正文");
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);

                var bytes = await ReadBodyAsync(response, ct).ConfigureAwait(false);
                var content = response.Content;
                var hasEncoding = content is not null && content.Headers.ContentEncoding.Count > 0;
                return new DownloadedAsset(
                    bytes,
                    response.Headers.ETag?.ToString(),
                    content?.Headers.LastModified?.ToString("R"),
                    hasEncoding || content is null ? null : content.Headers.ContentLength);
            }
            catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) &&
                                      !ct.IsCancellationRequested)
            {
                last = ex;
                if (attempt + 1 < attempts) await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }

        throw last ?? new HttpRequestException("下载失败");
    }

    /// <summary>关闭自动解压后，遇到 Content-Encoding 手动还原；声明长度此时不可信。</summary>
    private static async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content is null) return Array.Empty<byte>();
        var raw = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var encodings = response.Content.Headers.ContentEncoding;
        if (encodings.Count == 0) return raw;

        // Content-Encoding 按“应用顺序”列出，解码要逆序。
        for (var i = encodings.Count - 1; i >= 0; i--)
        {
            var encoding = encodings.ElementAt(i).Trim().ToLowerInvariant();
            raw = encoding switch
            {
                "" or "identity" => raw,
                "gzip" or "x-gzip" => Inflate(raw, s => new GZipStream(s, CompressionMode.Decompress)),
                "deflate" => Inflate(raw, s => new ZLibStream(s, CompressionMode.Decompress)),
                "br" => Inflate(raw, s => new BrotliStream(s, CompressionMode.Decompress)),
                _ => throw new InvalidDataException("不支持的 Content-Encoding: " + encoding),
            };
        }
        return raw;
    }

    private static byte[] Inflate(byte[] raw, Func<Stream, Stream> open)
    {
        using var input = new MemoryStream(raw, writable: false);
        using var decoder = open(input);
        using var output = new MemoryStream(raw.Length * 4);
        decoder.CopyTo(output);
        return output.ToArray();
    }

    private static RemoteValidators ReadValidators(HttpResponseMessage response, RemoteValidators? known)
    {
        var etag = response.Headers.ETag?.ToString();
        if (string.IsNullOrWhiteSpace(etag)) etag = known?.ETag;

        var content = response.Content;
        var lastModified = content?.Headers.LastModified?.ToString("R");
        if (string.IsNullOrWhiteSpace(lastModified)) lastModified = known?.LastModified;

        long? length = content is not null && content.Headers.ContentEncoding.Count == 0
            ? content.Headers.ContentLength
            : null;

        return new RemoteValidators(etag, lastModified, length);
    }

    private static HttpRequestMessage BuildRequest(HttpMethod method, string url, RemoteValidators? known)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("Accept", "*/*");
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (!string.IsNullOrWhiteSpace(known?.ETag))
            request.Headers.TryAddWithoutValidation("If-None-Match", known.ETag);
        if (!string.IsNullOrWhiteSpace(known?.LastModified))
            request.Headers.TryAddWithoutValidation("If-Modified-Since", known.LastModified);
        return request;
    }

    // ---------------- URL ----------------

    internal async Task<string> ReadOfficialAngelUrlAsync(CancellationToken ct)
    {
        var supplied = Environment.GetEnvironmentVariable("TIANJI_ANGEL_URL");
        if (IsHttpUrl(supplied)) return supplied!.Trim();

        var bytes = await _http.GetByteArrayAsync("https://res.17roco.qq.com/Global.xml", ct).ConfigureAwait(false);
        var match = ConfigConfRegex.Match(System.Text.Encoding.UTF8.GetString(bytes));
        var src = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
        if (src.StartsWith("//", StringComparison.Ordinal)) src = "https:" + src;
        if (Uri.TryCreate(src, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host.Equals("res.17roco.qq.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.Equals("/conf/Angel.config", StringComparison.OrdinalIgnoreCase))
            return uri.AbsoluteUri;

        throw new InvalidDataException("官方 Global.xml 未给出有效的游戏资料地址。");
    }

    /// <summary>`TIANJI_ANGEL_URL` → Global.xml 的 Conf name="config" → 常量。</summary>
    public static string ResolveAngelUrl()
    {
        var env = Environment.GetEnvironmentVariable("TIANJI_ANGEL_URL");
        if (IsHttpUrl(env)) return env!.Trim();

        foreach (var root in ProbeRoots())
        {
            var global = Path.Combine(root, "game_swf", "Global.xml");
            if (!File.Exists(global)) continue;
            try
            {
                var match = ConfigConfRegex.Match(File.ReadAllText(global));
                if (!match.Success) continue;
                var src = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
                if (IsHttpUrl(src)) return src;
            }
            catch { /* 解析失败继续找 */ }
        }

        return DefaultAngelUrl;
    }

    public static string ResolveWeatherUrl()
    {
        var env = Environment.GetEnvironmentVariable("TIANJI_WEATHER_URL");
        return IsHttpUrl(env) ? env!.Trim() : DefaultWeatherUrl;
    }

    /// <summary>从 URL 查询串取版本：`?60450` → `"60450"`。</summary>
    public static string VersionFromUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "";
        var query = uri.Query.TrimStart('?');
        if (query.Length == 0) return "";
        if (query.All(char.IsDigit)) return query;

        var first = query.Split('&', 2)[0];
        if (first.Length > 0 && first.All(char.IsDigit)) return first;

        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;
            var value = Uri.UnescapeDataString(pair[1]).Trim();
            if (value.Length > 0 && value.All(char.IsDigit)) return value;
        }
        return "";
    }

    private static bool IsHttpUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static IEnumerable<string> ProbeRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var starts = new List<string> { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        foreach (var start in starts)
        {
            var dir = new DirectoryInfo(start);
            for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                if (seen.Add(dir.FullName)) yield return dir.FullName;
            }
        }
    }

    // ---------------- 直连真实 CDN ----------------

    /// <summary>
    /// 默认 handler 不走系统 hosts：先用 DoH（223.5.5.5）解析真实 IP。
    /// DoH 不可用时退回系统 DNS，但解析到回环地址就拒绝，避免被本地代理截走。
    /// </summary>
    internal static SocketsHttpHandler CreateDirectHandler()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            UseProxy = false,
        };
        handler.ConnectCallback = ConnectDirectAsync;
        return handler;
    }

    private static async ValueTask<Stream> ConnectDirectAsync(
        SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        IPAddress address;

        if (IPAddress.TryParse(host, out var literal))
        {
            address = literal;
        }
        else
        {
            address = await ResolveViaDohAsync(host, ct).ConfigureAwait(false)
                      ?? (await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false))
                          .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                      ?? throw new HttpRequestException("无法解析 " + host);

            if (IPAddress.IsLoopback(address) &&
                (host.Equals("17roco.qq.com", StringComparison.OrdinalIgnoreCase) ||
                 host.EndsWith(".17roco.qq.com", StringComparison.OrdinalIgnoreCase)))
                throw new HttpRequestException(host + " 被 hosts 指向本机，自动更新拒绝走本地代理");
        }

        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<IPAddress?> ResolveViaDohAsync(string host, CancellationToken ct)
    {
        lock (DnsCache)
        {
            if (DnsCache.TryGetValue(host, out var cached) && cached.Expires > Environment.TickCount64)
                return cached.Ip;
        }

        try
        {
            var url = "https://223.5.5.5/resolve?name=" + Uri.EscapeDataString(host) + "&type=A";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");
            using var response = await DohClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("Answer", out var answers)) return null;

            foreach (var answer in answers.EnumerateArray())
            {
                if (!answer.TryGetProperty("data", out var data)) continue;
                if (IPAddress.TryParse(data.GetString(), out var ip) &&
                    ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    lock (DnsCache) DnsCache[host] = (ip, Environment.TickCount64 + 60_000);
                    return ip;
                }
            }
        }
        catch
        {
            // DoH 被墙/超时：退回系统 DNS，由上面的回环检查兜底。
        }
        return null;
    }

    private static HttpClient CreateDohClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            AutomaticDecompression = DecompressionMethods.None,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
    }

    public void Dispose() => _http.Dispose();
}
