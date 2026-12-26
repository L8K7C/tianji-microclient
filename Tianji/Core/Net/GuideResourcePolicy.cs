using System.Text;
using System.Text.RegularExpressions;

namespace Tianji.Core.Net;

/// <summary>仅识别旧缓存的资源路径和内容指纹，用于定向清理。</summary>
public static class GuideResourcePolicy
{
    public const string TopConfig = "plugins/TopIconBar/TopIconBarConfig.xml";
    public const string ActiveConfig = "plugins/ActiveSystem/ActiveConfig.xml";
    public const string Movie = "activity/2539/ui2539.swf";
    public const string Script = "activity/2539/s2539.swf";
    public const string TopIcon = "plugins/TopIconBar/icons/icon2539.swf";
    public const string ActivityIcon = "activity/2539/icons/icon.swf";

    public static bool IsBlocked(string? value)
    {
        string path = ResourcePath(value);
        return path.StartsWith("activity/2539/", StringComparison.OrdinalIgnoreCase)
            || path.Equals(TopIcon, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsConfiguration(string? value)
    {
        string path = ResourcePath(value);
        return path.Equals(TopConfig, StringComparison.OrdinalIgnoreCase)
            || path.Equals(ActiveConfig, StringComparison.OrdinalIgnoreCase);
    }

    // 只处理官方资源站或本机资源代理。宠物编号2539、其它网站和其它活动均不匹配。
    public static string ResourcePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string path = value.Trim();
        if (path.Contains("://", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            if (path.StartsWith("//", StringComparison.Ordinal)) path = "https:" + path;
            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || (!uri.Host.Equals("res.17roco.qq.com", StringComparison.OrdinalIgnoreCase) && !uri.IsLoopback)) return "";
            path = uri.AbsolutePath;
        }
        else path = path.Split('?', '#')[0];
        try { return Uri.UnescapeDataString(path).Replace('\\', '/').TrimStart('/'); }
        catch (UriFormatException) { return ""; }
    }

    public static bool IsPrivateUrl(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && IsOfficial(uri) && (IsBlocked(value) || IsConfiguration(value))
            && Regex.IsMatch(uri.Query, @"^\?fileVersion=[0-9]{1,20}_tjguide_[0-9a-f]{32}$");
    }

    // 原版配置也禁止注入：WinINet属于Windows用户，其他辅助会读取同一个键。
    public static bool IsSharedGuideUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && IsOfficial(uri)
        && (IsBlocked(value) || IsConfiguration(value)) && !IsPrivateUrl(value);

    private static bool IsOfficial(Uri uri) => (uri.Scheme == "http" || uri.Scheme == "https")
        && uri.Host.Equals("res.17roco.qq.com", StringComparison.OrdinalIgnoreCase)
        && uri.UserInfo.Length == 0 && uri.IsDefaultPort;

    public static bool IsLegacyPollution(string url, byte[] body)
    {
        if (!IsSharedGuideUrl(url)) return false;
        string path = ResourcePath(url);
        if (IsBlocked(url)) return path.EndsWith(".swf", StringComparison.OrdinalIgnoreCase)
            && Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body)) == "3E1EF20430F8B4E5CDCC7C1AFAAB7D8D2F8BE756F323997943BA514E07F37722";
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body));
        return path.Equals(TopConfig, StringComparison.OrdinalIgnoreCase)
            ? hash == "95BE115C133DC8F1F7788DA51BC357A6382F9B31BF6F8E4862457F00B584B126"
            : hash == "BADE3B69D56DA1EF4CEC7985C6072DF3861FFAEAAF3E61946A88C46DC3ED3933";
    }
}
