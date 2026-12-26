using System.Security.Cryptography;
using Tianji.Core.Behavior;

namespace Tianji.Core.Net;

/// <summary>清理旧版本写入的改版战斗插件缓存，让游戏重新加载原版。</summary>
public static class CombatPlaybackPatch
{
    public const string PatchedSha256 = "CF6EFC3AA2CAF9AB983EDA9EDDAA70D2EF56D5662C89A27BA35D3493D5D1BF56";
    private static readonly object CleanupGate = new();

    public static bool IsCandidatePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri)) path = uri.AbsolutePath;
        else path = path.Split('?', '#')[0];
        return path.Equals("/plugins/Combat/CombatPluginLib.swf", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/plugins/Combat/CombatPluginLib.60430.swf", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>每次加载Flash前检查；已确认坏内容无法清除时拒绝继续加载。</summary>
    public static bool PrepareCached()
    {
        if (!OperatingSystem.IsWindows()) return true;

        // 每次LoadMovie前都检查，删除失败/枚举不完整时下次加载仍可重试。
        int removed = RestoreCachedCore(out bool blocked);
        if (removed > 0) Log("removed rejected combat patch cache entries: " + removed);
        return !blocked;
    }

    /// <summary>仅删除命中已拒绝SHA256的官方战斗插件缓存，正常资源保持原样。</summary>
    public static int RestoreCached() => RestoreCachedCore(out _);

    private static int RestoreCachedCore(out bool blocked)
    {
        int count = 0;
        blocked = false;
        if (!OperatingSystem.IsWindows()) return count;
        try
        {
            lock (CleanupGate)
            foreach (var item in CacheProbe.Enumerate(6000))
            {
                if (!RejectedCombatResourcePolicy.IsCandidateUrl(item.Url)) continue;
                bool rejected = false;
                try
                {
                    var result = CacheInjector.TryDeleteChecked(item.Url, () =>
                    {
                        // 在Commit同一把锁内重新取当前文件，不能删掉并发写入的正常资源。
                        if (!CacheProbe.TryQuery(item.Url, out var current, out string error)) return (false, error);
                        if (!current.Hit) return (false, "");
                        if (!File.Exists(current.LocalFile)) return (false, "缓存文件暂不可读，保留下次重试");
                        if (new FileInfo(current.LocalFile).Length > 2 * 1024 * 1024) return (false, "");
                        rejected = RejectedCombatResourcePolicy.IsRejectedHash(Digest(File.ReadAllBytes(current.LocalFile)));
                        return (rejected, "");
                    });
                    if (result.Removed) count++;
                    if (!result.Success)
                    { blocked |= rejected; Log("rejected patch cleanup deferred: " + result.Error); }
                }
                catch (Exception ex) { blocked |= rejected; Log("rejected patch cleanup deferred: " + ex.Message); }
            }
        }
        catch { }
        return count;
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static void Log(string text)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_flash_playback.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine); }
        catch { }
    }
}
