using System.Text.Json.Nodes;
using System.Text;
using System.Diagnostics;
using Tianji.GroupAccess;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;
using Tianji.Core.Replay;
using Tianji.Core.Server;
namespace Tianji.Core.Server {
public static class BlacklistLedger {
private sealed record Row(string Date, ushort Scene, uint Uin, string Kind, int Reports, long At);
public static string FilePath => "";
public static void Record(ushort scene, uint uin, string kind, int reports)  { throw new NotSupportedException(CommunityServices.Message); }
public static IReadOnlyList<(ushort Scene, int Count)> Today()  { throw new NotSupportedException(CommunityServices.Message); }
}
internal static class ClientIntegrity {
internal static string? Header()  { throw new NotSupportedException(CommunityServices.Message); }
internal static string Watermark()  { throw new NotSupportedException(CommunityServices.Message); }
}
internal static class GroupServiceRequest {
internal static HttpRequestMessage Query(HttpMethod method, string baseUrl, string path,
        string license, string device, string ticket)  { throw new NotSupportedException(CommunityServices.Message); }
internal static HttpRequestMessage Replay(string baseUrl, HttpContent content, string? formattedKey,
        string? license, string device, string ticket)  { throw new NotSupportedException(CommunityServices.Message); }
}
internal sealed class GroupVerificationClient {
internal sealed record Challenge(string Code, string Proof, DateTimeOffset Expires);
internal Task<HttpResponseMessage> SubmitCodeAsync(uint qq, string code, string? license, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal bool Accept(JsonElement reply, uint expectedQq, string? replacing = null)  { throw new NotSupportedException(CommunityServices.Message); }
internal  Task<Challenge?> StartRobotAsync(CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal  Task<string> ClaimAsync(string code, string proof, DateTimeOffset expires, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal  Task<bool> RenewAsync(string ticket, uint qq, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal  Task<string> BusinessTicketAsync(uint qq, string requestDevice, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal Task<HttpResponseMessage> BindingAsync(string ticket, bool unbind, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal bool AcceptUnbind(JsonElement reply, string ticket, GroupGrant grant)  { throw new NotSupportedException(CommunityServices.Message); }
}
internal static class LicenseKeys {
public const string ServerBaseUrl = "";
public const string LicensePublicKeyB64 = "";
public const string ManifestPublicKeyB64 = "";
}
internal static class NativeLicense {
internal static bool Available => false;
internal static bool? Verify(string token)  { throw new NotSupportedException(CommunityServices.Message); }
internal static byte[]? DeriveKey(string token, string context)  { throw new NotSupportedException(CommunityServices.Message); }
internal static string? Attest(string nonce)  { throw new NotSupportedException(CommunityServices.Message); }
}
internal static class NativeLicensePolicy {
internal readonly record struct Decision(bool Ok, string Reason, string Sub, long Exp, bool Unknown)
    {
        internal static readonly Decision Unavailable = new(false, "native_unavailable", "", 0, true);
    }
internal static bool Available => false;
internal static Decision Evaluate(string? token, string? device, string? scopesCsv = null,
        string? dllPath = null, long? nowUnix = null)  { throw new NotSupportedException(CommunityServices.Message); }
internal static int RunSelfCheck(string dllPath, string tokenFilePath, string device)  { throw new NotSupportedException(CommunityServices.Message); }
}
internal enum DelayReportResult { Failed, Submitted, AlreadyReported }
public static class SharedBlacklist {
[Obfuscation(Exclude = true, ApplyToMembers = true)]
    private sealed record Item(uint Uin, string Kind, int Reports, string? Nickname = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
    private sealed record Answer(Item[]? Items);
private sealed record ReportAnswer(int Accepted, int AlreadyReported);
public static string FilePath => "";
public static bool Contains(uint uin) => false;
public static int Count => default!;
public static bool TryDescribe(uint uin, out string kind, out int reports) { kind=""; reports=0; return false; }
public static Task<int> RefreshAsync(CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal static  Task<Dictionary<uint, string>?> RefreshRosterAsync(SharedDataPermit permit, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<bool> ReportAbandonAsync(uint uin, uint account, int readyMs, int elapsedMs,
        int rounds, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<bool> ReportAsync(uint uin, string kind, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal static  Task<DelayReportResult> ReportDelayAsync(uint uin, int count)  { throw new NotSupportedException(CommunityServices.Message); }
}
internal sealed record SharedVerification(DateTimeOffset Until, uint Qq, string Device)
{
    /// <summary>
    /// 2026-12-02：记录 MAC。密钥由原生 DLL 从授权 token 派生（tjp_derive_key），
    /// 没有有效 token 就造不出合法 MAC；原生不可用时为空（老包行为，回落放行）。
    /// </summary>
    internal string Mac { get; init; } = "";

    internal string? Rejection(DateTimeOffset now, uint expectedQq, string device)
    {
        if (Until <= now) return "expired";
        if (!string.Equals(Device, device, StringComparison.Ordinal)) return "device_mismatch";
        return expectedQq != 0 && Qq != expectedQq ? "qq_mismatch" : null;
    }

    // 跨窗口只能用本地线索定位 QQ；有效期以本次服务器回复为准。
    internal SharedVerification? ConfirmStatus(JsonElement status, DateTimeOffset now, uint expectedQq, string device)
    {
        if (Rejection(now, expectedQq, device) is not null || status.ValueKind != JsonValueKind.Object
            || !status.TryGetProperty("verified", out var ok) || ok.ValueKind != JsonValueKind.True
            || !status.TryGetProperty("expiresAt", out var expires) || expires.ValueKind != JsonValueKind.String
            || !expires.TryGetDateTimeOffset(out var until) || until <= now)
            return null;
        return new SharedVerification(until, Qq, device);
    }

    /// <summary>MAC 覆盖的规范化串：字段固定顺序、时间用 UTC 往返格式。</summary>
    internal string Canonical()
        => "v1|" + Until.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture)
           + "|" + Qq.ToString(System.Globalization.CultureInfo.InvariantCulture)
           + "|" + Device;

    /// <summary>本记录在给定 token 下的合法 MAC；密钥从原生 DLL 派生。</summary>
    internal string? ComputeMacFor(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        byte[]? key = NativeLicense.DeriveKey(token, "verify.json");
        if (key is null) return null;
        using var hmac = new HMACSHA256(key);
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(Canonical())));
    }

    internal bool HasValidMac(string? token)
    {
        string? expected = ComputeMacFor(token);
        if (expected is null || Mac.Length != expected.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(Mac));
    }

    internal static SharedVerification? Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("Until", out var until) || until.ValueKind != JsonValueKind.String
            || !until.TryGetDateTimeOffset(out var expiration)
            || !root.TryGetProperty("Qq", out var qq) || qq.ValueKind != JsonValueKind.Number
            || !qq.TryGetUInt32(out uint account) || account == 0
            || !root.TryGetProperty("Device", out var device) || device.ValueKind != JsonValueKind.String
            || device.GetString() is not { Length: > 0 } deviceId)
            return null;
        string mac = root.TryGetProperty("Mac", out var m) && m.ValueKind == JsonValueKind.String
            ? m.GetString() ?? ""
            : "";
        return new(expiration, account, deviceId) { Mac = mac };
    }

    internal void Publish(string signedPath, string lookupPath, string? mac) =>
        Write(string.IsNullOrEmpty(mac) ? lookupPath : signedPath, mac);

    internal void Write(string path, string? mac = null)
    {
        // 持久化键独立于 CLR 属性名，Reactor 可以改名或去掉内部属性元数据。
        var json = new JsonObject { ["Until"] = Until.ToString("O"), ["Qq"] = Qq, ["Device"] = Device };
        if (!string.IsNullOrEmpty(mac)) json["Mac"] = mac;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, json.ToJsonString());
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record ChatPeerReply(bool Found, bool Online, string? Nickname, string MaskedQq);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record ChatJoinReply(long RoomId, string? PeerNickname, bool PeerOnline, long ExpiresAt,
    int MaxChars, int PerMinute, string MaskedQq);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record ChatWireLine(long Id, bool Mine, string Body, long At);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record ChatPollReply(ChatWireLine[] Messages, bool Closed);
internal sealed class TianjiChatException : Exception {
public TianjiChatException(string code, string message) { }
public string Code => "";
}
internal static class TianjiChatClient {
public static  Task<ChatPeerReply> PeerAsync(uint me, uint peer, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<ChatJoinReply> JoinAsync(uint me, uint peer, long battleAt, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<long> SendAsync(long roomId, uint me, string text, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<ChatPollReply> PollAsync(long roomId, uint me, long after, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task LeaveAsync(long roomId, uint me, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
}
public static class TianjiCrypto {
public static string BuildManifestPayload(
        string version,
        string channel,
        int schemaVersion,
        string minClient,
        string createdAt,
        IEnumerable<(string Path, string Sha256, long Size)> files)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool Verify(string publicKeyBase64, byte[] data, string signatureBase64Url)  { throw new NotSupportedException(CommunityServices.Message); }
public static byte[] DecodeBase64Url(string value)  { throw new NotSupportedException(CommunityServices.Message); }
public static string EncodeBase64Url(ReadOnlySpan<byte> bytes)  { throw new NotSupportedException(CommunityServices.Message); }
}
public static class TianjiIdentity {
internal sealed record GameAccount(uint Uin, string? Nickname);
internal static GameAccount? GameIdentity => default!;
public static string? Qq => default!;
public static event Action<string>? QqChanged { add { } remove { } } // Removed remote publisher; subscriptions retain no closures.
public static void SetQq(string? raw) { /* Removed private-service notification: never interrupt local processing. */ }
public static void SetQq(uint uin) { /* Removed private-service notification: never interrupt local processing. */ }
public static string? GameUin => default!;
public static void SetGameUin(uint uin) { /* Removed private-service notification: never interrupt local processing. */ }
internal static void ObserveGameNickname(uint uin, string? nickname) { /* Removed private-service notification: never interrupt local processing. */ }
}
public static class TianjiNotesClient {
public static Task<string> LoadAsync(string? clientVersion, string channel = "stable", CancellationToken ct = default) => ct.IsCancellationRequested ? Task.FromCanceled<string>(ct) : Task.FromResult("社区版不连接原版私有公告服务。");
}
public readonly record struct PresenceSnapshot(int Scene, string SceneName, bool InGame, bool InBattle, int UptimeSec = 0);
public static class TianjiPresence {
internal static string PublicIpv4 => "";
public static Func<PresenceSnapshot?>? StateProvider {get;set;} = default!;
public static PresenceSnapshot Snapshot()  { throw new NotSupportedException(CommunityServices.Message); }
public static void BeatNow() { /* Removed private-service notification: never interrupt local processing. */ }
public static event Action<IReadOnlyList<ServerNotice>>? NoticesReceived { add { } remove { } } // Removed remote publisher; subscriptions retain no closures.
public static event Action<string>? TerminateRequested { add { } remove { } } // Removed remote publisher; subscriptions retain no closures.
internal static event Action? Started { add { } remove { } } // Removed remote publisher; subscriptions retain no closures.
public static void Start() { /* Removed private-service notification: never interrupt local processing. */ }
public static void Stop() { /* Removed private-service notification: never interrupt local processing. */ }
public static bool Running => false;
public static string LastError {get;set;} = "";
}
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record QueryPlayer(uint Uin, string Nickname, byte? TrainerLevel);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record QueryBattle(string Id, uint Uin, byte Type, byte Result, uint Rounds,
int Swaps, int? Delays, ushort[] Team, DateTimeOffset ObservedAt);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record QueryHistory(uint Uin, uint? Season, int Index, uint Win, uint Score, uint Round,
uint MyPoint, uint OtherPoint, uint[] MySpirit, uint[] OtherSpirit, uint FType);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record QueryCollection(QueryPlayer[] Players, QueryLadder[] Ladder, QueryRank[] Ranks,
QueryBattle? Battle, DateTimeOffset ObservedAt, QueryHistory[] History);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
internal sealed record QueryAnswer(string Text, ushort[]? Team, bool? Found = null);
internal static class TianjiQueryClient {
public static  Task<QueryAnswer> LookupAsync(string kind, uint target, SharedDataPermit permit, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<bool> CollectAsync(QueryCollection batch, SharedDataPermit permit, CancellationToken ct,
        Action<string>? observe = null)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<HashSet<uint>> FreshAsync(IReadOnlyList<uint> uins, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal static HttpClient SharedHttp => default!;
internal static  Task<HttpRequestMessage> SharedRequestAsync(HttpMethod method, string path, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
}
public static class TianjiServerConfig {
public const string LicenseUrlEnv = "";
public const string UpdateUrlEnv = "";
public const string LicenseKeyEnv = "";
public const string ManifestKeyEnv = "";
public const string LicenseCacheEnv = "";
public const string EmbeddedLicensePublicKey = "";
public const string EmbeddedManifestPublicKey = "";
public const string AltServerBaseUrl = "";
internal static bool IsReleaseVerificationUrl(string url)  { throw new NotSupportedException(CommunityServices.Message); }
public static string? RuntimePreferredBaseUrl {get;set;} = default!;
public static string? RuntimePreferredUpdateBaseUrl {get;set;} = default!;
public static string? LicenseBaseUrl => default!;
public static Func<AppConfig?>? ConfigAccessor {get;set;} = default!;
public static IReadOnlyList<string> LicenseBaseUrlCandidates(AppConfig? config)  { throw new NotSupportedException(CommunityServices.Message); }
public static string? UpdateBaseUrl => default!;
public static IReadOnlyList<string> UpdateBaseUrls()  { throw new NotSupportedException(CommunityServices.Message); }
public static string? LicensePublicKey => default!;
public static string? ManifestPublicKey => default!;
public static bool LicenseEnabled => false;
public static bool UpdateEnabled => false;
public static TimeSpan HttpTimeout => default!;
public static string LicenseCachePath => "";
}
public sealed class ServerLicenseState {
public string Token {get;set;} = "";
public string Key {get;set;} = "";
public string Device {get;set;} = "";
public string Plan {get;set;} = "";
public string LicenseId {get;set;} = "";
public string KeyHint {get;set;} = "";
public DateTimeOffset LicenseExpiresAt {get;set;} = default!;
public DateTimeOffset TokenExpiresAt {get;set;} = default!;
public DateTimeOffset GraceUntil {get;set;} = default!;
public DateTimeOffset LastVerifiedAt {get;set;} = default!;
public int Epoch {get;set;} = default!;
public string LastReason {get;set;} = "";
public List<string> SeenNoticeIds {get;set;} = new();
public string? MinClientVersion {get;set;} = default!;
public string? DownloadHint {get;set;} = default!;
public string? PolicyMessage {get;set;} = default!;
public bool PolicyEnforced {get;set;} = false;
public List<string> Features {get;set;} = new();
public int KickEpoch {get;set;} = default!;
public bool Revoked {get;set;} = false;
public int DaysLeft => default!;
}
public sealed record ServerLicenseResult(bool Valid, string Reason, string Message, ServerLicenseState? State,
    bool Terminate = false, bool Blacklisted = false, int KickEpoch = 0)
{
    public bool OfflineGrace => Valid && Reason == "OFFLINE_GRACE";
}
public sealed record ServerNotice(
    string Id,
    string Kind,
    string Title,
    string Body,
    string Severity,
    string? Version,
    bool Mandatory,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? EndsAt);
public sealed record TianjiTokenClaims(
    string KeyId,
    string Device,
    string Plan,
    long ExpiresAt,
    long LicenseExpiresAt,
    int Epoch,
    int GraceSeconds,
    bool Expired,
    IReadOnlyList<string> Features);
public static class TianjiServerLicense {
public static ServerLicenseState? Current {get;set;} = default!;
public static string LastError {get;set;} = "";
public static IReadOnlyList<ServerNotice> LastNotices {get;set;} = [];
public static string? MinClientVersion {get;set;} = default!;
public static string? DownloadHint {get;set;} = default!;
public static string? PolicyMessage {get;set;} = default!;
public static bool PolicyEnforced {get;set;} = false;
public static bool HasFeature(string feature)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool IsClientSupported(string? currentVersion)  {  return false; }
public static string UpdatePrompt => "";
public static bool Enabled => false;
public static ServerLicenseState? Load()  {  return default!; }
public static void Save(ServerLicenseState state)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool TryApplyCached(TianjiLicense license, string? currentVersion = null)  {  return false; }
public static bool IsUsableOffline(ServerLicenseState? state, DateTime now, out string reason,
        string? currentVersion = null)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool TryReadToken(string? token, out TianjiTokenClaims claims, out string error)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<ServerLicenseResult> ActivateAsync(string? key, string? clientVersion = null,
        CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<ServerLicenseResult> OpenAsync(string? clientVersion = null, CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<ServerLicenseResult> EnsureOpenAsync(string? clientVersion = null, CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<ServerLicenseResult> VerifyAsync(string? clientVersion = null, CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<ServerLicenseResult> HeartbeatAsync(string? clientVersion = null, CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
public static ServerLicenseResult Adopt(string json)  { throw new NotSupportedException(CommunityServices.Message); }
public static IReadOnlyList<ServerNotice> TakeNewNotices()  {  return []; }
}
public sealed record TianjiManifestFile(string Path, string Sha256, long Size, string Url, string? ContentType);
public sealed record TianjiManifest(
    string Version,
    string Channel,
    int SchemaVersion,
    string MinClient,
    string CreatedAt,
    IReadOnlyList<TianjiManifestFile> Files,
    string Signature,
    string Alg,
    string KeyId);
public sealed record TianjiStageResult(bool Ok, string Message, string Root, int Files, long Bytes);
public sealed class TianjiUpdateException : Exception {
public TianjiUpdateException(string reason, string message) { }
public string Reason => "";
}
public static class TianjiUpdateClient {
internal sealed record LocalFile(string Path, long Size, string Sha256, PartialFile? Partial = null);
internal sealed record PartialFile(string TargetSha256, long Bytes);
internal static unsafe JsonElement? NativeDecision(string version, string channel, TianjiManifest manifest,
        IReadOnlyList<LocalFile>? inventory = null)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool Enabled => false;
public static  Task<TianjiManifest> FetchManifestAsync(string channel = "stable", int schema = 1,
        CancellationToken ct = default, string currentVersion = "0.0")  { throw new NotSupportedException(CommunityServices.Message); }
public static TianjiManifest ParseManifest(string json)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool VerifyManifest(TianjiManifest manifest, out string error)  { throw new NotSupportedException(CommunityServices.Message); }
internal static bool VerifyManifest(TianjiManifest manifest,string? publicKey,out string error)  { throw new NotSupportedException(CommunityServices.Message); }
public static Task<string> DownloadAsync(TianjiManifestFile file, string destRoot, CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<string> DownloadAsync(TianjiManifestFile file, string destRoot,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
internal static  Task<string> SaveResponseAsync(HttpResponseMessage downloadResponse,string target,
        TianjiManifestFile file,long existing,IProgress<(long Done,long Total)>? progress,CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<TianjiStageResult> StageAsync(TianjiManifest manifest, string destRoot,
        CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
public static string Sha256File(string path)  { throw new NotSupportedException(CommunityServices.Message); }
}
public static class TianjiUpdatePrompt {
public const string FeedbackLine = "";
public static  Task<(string Title, string Text)?> TryBuildAsync(string localVersion, string channel = "stable",
        CancellationToken ct = default)  { throw new NotSupportedException(CommunityServices.Message); }
internal static string Compose(string version, string? notes)  { throw new NotSupportedException(CommunityServices.Message); }
internal static bool IsNewer(string remote, string local)  { throw new NotSupportedException(CommunityServices.Message); }
}
internal sealed class VerificationTicketStore {
internal (string Token,GroupGrant Grant)? Read(uint qq,string device)  { throw new NotSupportedException(CommunityServices.Message); }
internal GroupGrant? Save(string token,string device,uint expectedQq,string? replacing = null)  { throw new NotSupportedException(CommunityServices.Message); }
internal void Forget(uint qq,string token, string device, string? revokedBinding = null)  { throw new NotSupportedException(CommunityServices.Message); }
}
internal static class VerifyGate {
internal static void SaveSharedGrant(uint qq, string device, DateTimeOffset until)  { throw new NotSupportedException(CommunityServices.Message); }
internal static  Task<string> BusinessTicketAsync(string baseUrl, string device, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool HasValidLocal(AppConfig config)  {  return false; }
public static DateTimeOffset? LocalExpiry(AppConfig config)  { throw new NotSupportedException(CommunityServices.Message); }
public static Task<bool>? StartSharedCheck(AppConfig config,CancellationToken ct,uint enteredQq=0)  { throw new NotSupportedException(CommunityServices.Message); }
public static Task<bool> RevalidateOnStartAsync(AppConfig config,CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<(bool Ok, string Message, bool NetworkError)> SubmitAsync(
        AppConfig config, uint qq, string code, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<GroupVerificationClient.Challenge?> StartRobotAsync(AppConfig config,CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<string> PollRobotAsync(AppConfig config,GroupVerificationClient.Challenge session,CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
public static  Task<(string Message,bool Ok)> BindingAsync(AppConfig config,bool unbind,CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
}
}
namespace Tianji.GroupAccess {
public static class GroupTicketFlow {
public static string NetworkMessage(Exception error, bool polling)  { throw new NotSupportedException(CommunityServices.Message); }
}
public sealed record GroupGrant(uint Qq,string Device,string Binding,long Exp);
public static class GroupTicket {
public const string Header = "";
public const long MaxLifetime = 7200;
public static GroupGrant? Read(string? token, string publicKey, string device, long now, string? issuer = null)  { throw new NotSupportedException(CommunityServices.Message); }
}
}
namespace Tianji.Core {
public sealed record LoginTicket(string Uin, string AngelUin, string AngelKey, string Skey, string Pskey, string Raw)
{
    // 续签使用 with 复制时保留渠道，旧登录记录仍属于官网。
    internal FlashLoginRoute Route { get; init; } = FlashLoginRoute.Official;
}
public sealed class RocoApi {
public const string LoginPageUrl = "";
public static string Login3Template => "";
public static string GameCgiTemplate => "";
public const string ConfigTemplate = "";
public const string MainSwf = "";
public RocoApi(AppConfig cfg) { }
public static string? ExtractCode(string url)  { throw new NotSupportedException(CommunityServices.Message); }
public  Task<LoginTicket?> ExchangeAsync(string code, CancellationToken ct = default, bool persistIdentity = true,
        FlashLoginRoute? route = null)  { throw new NotSupportedException(CommunityServices.Message); }
internal  Task<LoginTicket?> RenewRoomTicketAsync(LoginTicket ticket, CancellationToken ct)  { throw new NotSupportedException(CommunityServices.Message); }
internal static void RenewTrace(string line)  { throw new NotSupportedException(CommunityServices.Message); }
public static string BuildFlashVars(LoginTicket t, int sceneCode)  { throw new NotSupportedException(CommunityServices.Message); }
public static string BuildFlashVars(LoginTicket t, int? sceneCode)  { throw new NotSupportedException(CommunityServices.Message); }
public static string BuildFlashVars(LoginTicket t, int? sceneCode, string? configBase)  { throw new NotSupportedException(CommunityServices.Message); }
public static string BuildGamePage(LoginTicket t, int sceneCode, string baseUrl = "https://17roco.qq.com/")  { throw new NotSupportedException(CommunityServices.Message); }
}
public sealed class TianjiLicense {
public const int LicenseDays = 30;
public string Key {get;set;} = "";
public DateTime Activated {get;set;} = default!;
public DateTime Expires {get;set;} = default!;
public string Device {get;set;} = "";
public bool IsValid => false;
public int DaysLeft => default!;
public static string Dir => "";
public static string FilePath => "";
public static int DaysLeftAt(DateTime expires, DateTime now)  { throw new NotSupportedException(CommunityServices.Message); }
public static string Normalize(string? raw)  { throw new NotSupportedException(CommunityServices.Message); }
public static bool IsWellFormed(string? raw)  { throw new NotSupportedException(CommunityServices.Message); }
public static string Format(string? raw)  { throw new NotSupportedException(CommunityServices.Message); }
public static string NewKey()  { throw new NotSupportedException(CommunityServices.Message); }
public static string DeviceId()  { throw new NotSupportedException(CommunityServices.Message); }
public static TianjiLicense Create()  { throw new NotSupportedException(CommunityServices.Message); }
public static TianjiLicense LoadOrCreate(bool allowCreate = true)  {  return new TianjiLicense(); }
public static TianjiLicense Activate(string? key)  { throw new NotSupportedException(CommunityServices.Message); }
public static void Save(TianjiLicense lic)  { throw new NotSupportedException(CommunityServices.Message); }
}
}
namespace Tianji.Core.Server {
internal static class CommunityServices {
 internal const string Message="社区版已移除登录认证及私有服务器服务。";
}
}
namespace Tianji.Core {
 internal static class TianjiQuickLogin {
  internal static bool Exists=>false;
  internal static bool Valid(LoginTicket ticket)=>false;
  internal static string Seal(LoginTicket ticket)=>throw new NotSupportedException("登录认证已移除");
  internal static LoginTicket Open(string code)=>throw new NotSupportedException("登录认证已移除");
  internal static string? Read()=>null;
  internal static void Save(LoginTicket ticket)=>throw new NotSupportedException("登录认证已移除");
  internal static void Forget(string? expected=null) {}
 }
}