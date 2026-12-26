using System.Security.Cryptography;
using Tianji.Core.Behavior;

namespace Tianji.Core.Net;

/// <summary>旧UI功能已撤销。只做一次后台残留清理，不提供启用、资源替换或登录前置条件。</summary>
public static class LegacyLadderUiCleanup
{
    public const string ResourcePath = "/plugins/LadderMatch/LadderMatchPluginLib.swf";
    public const string OriginalLegacyHash = "735ECB4CB25768F3391D6C8DB131178F09EFEED01CAB81EE3E45A6906C803BE9";
    public const string Version231Hash = "A2593D06E2D700BA3F80104AC8657C9572BDDE68CCE5EB138B4DC8FE48CB0FF7";
    private static int _started;

    public static bool IsCandidateUrl(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http" && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && uri.Host.Equals("res.17roco.qq.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.Equals(ResourcePath, StringComparison.OrdinalIgnoreCase);

    public static bool IsRetiredHash(string hash) => hash.Equals(OriginalLegacyHash, StringComparison.OrdinalIgnoreCase)
        || hash.Equals(Version231Hash, StringComparison.OrdinalIgnoreCase);

    public static bool ShouldSkipPrefetch(string url) => IsCandidateUrl(url) &&
        (!MorphRuleSet.TryLoadForMutation(out var rules, out _) || rules.Match(url) is null);

    public static void StartInBackground()
    {
        if (!OperatingSystem.IsWindows() || Interlocked.Exchange(ref _started, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                using var mutex = new Mutex(false, @"Local\Tianji.LegacyLadderUiPatch");
                bool held = false;
                try
                {
                    try { held = mutex.WaitOne(5000); } catch (AbandonedMutexException) { held = true; }
                    if (!held) { Log("旧UI迁移未取得锁，保留清单供下次启动重试。"); return; }
                    string state = AppConfig.OwnPath("legacy-ladder-ui.enabled");
                    Directory.CreateDirectory(Path.GetDirectoryName(state)!);
                    string temporary = state + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temporary, "0:" + Guid.NewGuid().ToString("N"));
                        File.Move(temporary, state, true);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                    string index = AppConfig.OwnPath("legacy-ladder-ui-applied.txt");
                    if (!File.Exists(index)) return;
                    var result = new ReplacementLedger(index).Clear(DeleteRetired);
                    Log($"旧UI迁移 removed={result.Removed} retained={result.Tracked} failed={result.Failed} {result.Error}");
                }
                finally { if (held) mutex.ReleaseMutex(); }
            }
            catch (Exception ex) { Log("旧UI迁移未完成：" + ex.GetType().Name); }
        });
    }

    private static ReplacementDeleteResult DeleteRetired(string url)
    {
        if (!IsCandidateUrl(url)) return new(ReplacementDeleteState.Failed, "清单中非天梯资源未删除。");
        var deleted = CacheInjector.TryDeleteChecked(url, () =>
        {
            if (!MorphRuleSet.TryLoadForMutation(out var rules, out string error)) return (false, error);
            if (rules.Match(url) is not null) return (false, "");
            if (!CacheProbe.TryQuery(url, out var entry, out error)) return (false, error);
            if (!entry.Hit) return (false, "");
            if (string.IsNullOrEmpty(entry.LocalFile) || !File.Exists(entry.LocalFile))
                return (false, "资源缓存暂不可读。");
            long length = new FileInfo(entry.LocalFile).Length;
            if (length > 2 * 1024 * 1024) return (false, "");
            return (IsRetiredHash(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(entry.LocalFile)))), "");
        });
        return new(deleted.Success ? deleted.Removed ? ReplacementDeleteState.Removed : ReplacementDeleteState.Missing
            : ReplacementDeleteState.Failed, deleted.Error);
    }

    private static void Log(string text)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "mx_legacy_ladder_cleanup.log"),
            DateTime.Now.ToString("HH:mm:ss") + " " + text + Environment.NewLine); } catch { }
    }
}
