namespace Tianji.Core.Behavior;

/// <summary>只清理已确认黑屏的战斗插件产物；未知内容、官方文件和正常倒计时资源一律保留。</summary>
internal static class RejectedCombatResourcePolicy
{
    internal const string Legacy = "CF6EFC3AA2CAF9AB983EDA9EDDAA70D2EF56D5662C89A27BA35D3493D5D1BF56";
    internal const string StartQueueCombined = "C79F12BA8AC207104B20B2563527EC1A34D701E8BB602867E8EF4A27C5AC867A";
    internal const string StartQueueOnly = "98994F15ADE1338DED00D7293BD914C2DB3F0221AF1864F5145721A204069DE2";

    internal static bool IsCandidateUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var url)
        && url.Scheme is "http" or "https" && url.IsDefaultPort && url.UserInfo.Length == 0
        && url.Host.Equals("res.17roco.qq.com", StringComparison.OrdinalIgnoreCase)
        && (url.AbsolutePath.Equals("/plugins/Combat/CombatPluginLib.swf", StringComparison.OrdinalIgnoreCase)
            || url.AbsolutePath.Equals("/plugins/Combat/CombatPluginLib.60430.swf", StringComparison.OrdinalIgnoreCase));

    internal static bool IsRejectedHash(string? hash) => hash is not null &&
        (hash.Equals(Legacy, StringComparison.OrdinalIgnoreCase)
         || hash.Equals(StartQueueCombined, StringComparison.OrdinalIgnoreCase)
         || hash.Equals(StartQueueOnly, StringComparison.OrdinalIgnoreCase));
}
