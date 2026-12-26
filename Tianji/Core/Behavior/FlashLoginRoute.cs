using System.Globalization;

namespace Tianji.Core.Behavior;

/// <summary>社区版只保留官网渠道参数。</summary>
public sealed class FlashLoginRoute
{
    public const string OfficialPage = "https://17roco.qq.com/login.html";
    public const string Redirect = "https://17roco.qq.com/logintarget.html";
    private static readonly Uri Callback = new(Redirect);
    private const string Login3 = "https://web2.17roco.qq.com/fcgi-bin/login3?platfrom_src=";
    private const string Cgi = "https://17roco.qq.com/cgi-bin/{0}&unkown={1}&skey={2}&angel_uin={4}&angel_key={3}&platfrom=";

    public static FlashLoginRoute Official { get; } = new();
    private FlashLoginRoute() { }
    public string LoginPageUrl => OfficialPage;
    public string Channel => "2";
    public string Login3Prefix => Login3 + Channel + "&code=";
    public string GameCgiTemplate => Cgi + Channel;

    public static bool IsCallback(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Callback.Scheme && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Host == Callback.Host &&
        uri.AbsolutePath.Equals(Callback.AbsolutePath, StringComparison.OrdinalIgnoreCase);

    public string FlashSuffix(int? scene) =>
        (scene is int value ? "&scene=" + value.ToString(CultureInfo.InvariantCulture) : "") +
        "&platfrom=" + Channel;
}
