using System.Net.Http;
using System.Net.Sockets;
using System.Xml;

namespace Tianji.Core.Behavior;

// 不使用异常消息、URL 或响应正文。只有明确未建立连接的失败可在原预算内补试。
internal readonly record struct WindowRenewalFailure(string Kind, string Hint, bool BeforeConnect = false)
{
    internal static WindowRenewalFailure From(Exception error) => error switch
    {
        OperationCanceledException => new("timeout", "登录确认超时"),
        InvalidDataException or XmlException => new("invalid_reply", "登录回复格式异常"),
        HttpRequestException { StatusCode: { } status } => new("http", $"登录服务返回 HTTP {(int)status}"),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } =>
            new("dns", "登录服务域名解析失败", true),
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError,
            InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } } =>
            new("refused", "登录服务连接被拒绝", true),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
            new("tls", "登录安全连接失败"),
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } =>
            new("proxy", "登录代理连接失败"),
        IOException => new("read", "登录回复读取失败"),
        _ => new("network", "登录服务连接异常")
    };

    internal static async Task<T> ConfirmAsync<T>(Func<Task<T>> confirm, Func<bool> stillCurrent,
        Action<Exception> onRetry, CancellationToken budget)
    {
        budget.ThrowIfCancellationRequested();
        try { return await confirm(); }
        catch (HttpRequestException ex) when (From(ex).BeforeConnect)
        {
            // 同一路径，仅限确认登录或首次只读查询。不可用于换房、培养或任何写操作。
            await Task.Delay(250, budget);
            if (!stillCurrent()) throw;
            budget.ThrowIfCancellationRequested();
            onRetry(ex);
            return await confirm();
        }
    }
}
