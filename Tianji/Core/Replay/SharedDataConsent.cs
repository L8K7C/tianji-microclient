namespace Tianji.Core.Replay;

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record SharedDataAcceptance(int Version, DateTimeOffset AcceptedAt,
    bool ShareQueryData = false, bool UploadReplays = false, bool TestDefault = false,
    bool ProductDefault = false);

internal enum SharedDataAccess { QueryLookup, QueryUpload, ReplayUpload }

internal sealed record SharedDataPermit(uint Uin, SharedDataAccess Access, CancellationToken Revoked);

internal static class SharedDataConsent
{
    // 版本与内嵌协议和服务端 DataAgreementVersion 一起更新。
    public const int Version = 2;
#if TIANJI_TEST_RELEASE
    public const bool TestDefaultsEnabled = true;
#else
    public const bool TestDefaultsEnabled = false;
#endif
    public const string Header = "X-Tianji-Data-Agreement";
    public const string ReplayName = "天机回影";
    public const string Title = "天机共享查询与天机回影数据协议";
    private static readonly object Gate = new();
    private static readonly Dictionary<(uint, SharedDataAccess), CancellationTokenSource> Permits = new();

    public static SharedDataAcceptance? Current(AppConfig config, uint uin, bool? isTestBuild = null)
    {
        lock (Gate)
            return uin != 0 && config.SharedDataAcceptances?.GetValueOrDefault(uin) is { Version: Version } record
                && (!record.TestDefault || (isTestBuild ?? TestDefaultsEnabled))
                ? record : null;
    }

    public static bool TryApplyTestDefaults(AppConfig config, uint uin, bool isTestBuild, string? configPath = null)
    { return false; }

    // 2026-12-08：回影网站下线。回放上传与天梯共享上传固定开启，不提供取消入口。
    public static bool EnsureExperienceDefaults(AppConfig config, uint uin, string? configPath = null)
    { return false; }

    public static SharedDataPermit? Capture(AppConfig config, uint uin, SharedDataAccess access)
    { return null; }

    // 历史同步独立于新对局的默认设置。未表态和明确拒绝均不允许上传。
    internal static HashSet<uint> HistorySelection(IEnumerable<uint> owners, Dictionary<uint, bool> decisions) =>
        owners.Where(id => id != 0 && decisions.GetValueOrDefault(id)).ToHashSet();

    // 单批授权绑定已同意的账号和任务的取消令牌，切换游戏账号不扩大授权。
    internal static Dictionary<uint, SharedDataPermit> ConfirmHistoryBatch(IEnumerable<uint> selected,
        CancellationToken lifetime) => selected.Where(id => id != 0).Distinct()
        .ToDictionary(id => id, id => new SharedDataPermit(id, SharedDataAccess.ReplayUpload, lifetime));

    public static bool TryAccept(AppConfig config, uint uin, string? configPath = null)
    {
        if (uin == 0) return false;
        lock (Gate)
        {
            var current = Current(config, uin);
            if (current is { TestDefault: false, ShareQueryData: true, UploadReplays: true }) return true;
            var locked = current is null
                ? new SharedDataAcceptance(Version, DateTimeOffset.UtcNow, ShareQueryData: true, UploadReplays: true)
                : current with { Version = Version, ShareQueryData = true, UploadReplays = true, TestDefault = false };
            return Save(config, uin, locked, revertOnFailure: true, configPath);
        }
    }

    // 上传固定开启：保留旧调用签名，但忽略 enabled，永远不关闭。
    public static bool TrySetUpload(AppConfig config, uint uin, SharedDataAccess access, bool enabled, string? configPath = null)
    {
        if (uin == 0) return false;
        lock (Gate)
        {
            if (!EnsureExperienceDefaults(config, uin)) return false;
            return Capture(config, uin, access) is not null;
        }
    }

    public static bool TryWithdraw(AppConfig config, uint uin, string? configPath = null) => false;

    public static void EndSession(uint uin)
    {
        List<CancellationTokenSource> revoked = new();
        lock (Gate)
            foreach (var access in Enum.GetValues<SharedDataAccess>())
                if (Permits.Remove((uin, access), out var source)) revoked.Add(source);
        foreach (var source in revoked) source.Cancel();
    }

    private static bool Save(AppConfig config, uint uin, SharedDataAcceptance? record, bool revertOnFailure, string? configPath = null)
    {
        var previous = config.SharedDataAcceptances;
        var previousHandled = config.SharedDataDefaultsHandled;
        Dictionary<uint, SharedDataAcceptance> updated = previous is null ? new() : new(previous);
        if (record is null) updated.Remove(uin);
        else updated[uin] = record;
        config.SharedDataAcceptances = updated;
        config.SharedDataDefaultsHandled = new(previousHandled ?? []) { uin };
        if (config.TrySave(configPath ?? AppConfig.FilePath)) return true;
        if (revertOnFailure)
        {
            config.SharedDataAcceptances = previous ?? new();
            config.SharedDataDefaultsHandled = previousHandled ?? new();
        }
        return false;
    }
}
