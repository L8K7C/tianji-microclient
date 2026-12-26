using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Tianji.Core.Combat;
using Tianji.Core.Replay;
using Tianji.Core.Server;

namespace Tianji.Core.Diag;

/// <summary>把对局回放传到服务端 /api/replay（带卡密+设备头做校验）。失败只记日志。</summary>
public static class ReplayUploader
{
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    internal enum Outcome { Sent, AlreadySent, Excluded, Failed }

    internal static async Task<bool> UploadAsync(string path, SharedDataPermit permit) =>
        await SendAsync(path, permit).ConfigureAwait(false) is Outcome.Sent or Outcome.AlreadySent;

    internal static async Task<Outcome> SendAsync(string path, SharedDataPermit permit, uint? recordedOwner = null)
    {
        var ct = permit.Revoked;
        if (permit.Access != SharedDataAccess.ReplayUpload || permit.Uin == 0 || ct.IsCancellationRequested)
            return Outcome.Excluded;

        try
        {
            // 历史回放按开战帧里的真实账号构造负载；目录所属账号只用于本机授权/取消。
            byte[]? payload = BuildPayload(path, recordedOwner is > 0 ? recordedOwner.Value : permit.Uin, ct);
            if (payload is null) return Outcome.Excluded;
            // 本局开局快照随同一回放文件上传；找不到快照（旧局）时保持原回放负载。
            payload = TeamSnapshotUpload.AttachForReplay(payload, path, AppConfig.WindowDir);
            if (payload.Length > 8 * 1024 * 1024) return Outcome.Excluded;
            ct.ThrowIfCancellationRequested();
            var baseUrl = TianjiServerConfig.LicenseBaseUrl;
            if (baseUrl is null) return Outcome.Failed;
            // 所有窗口共享同一份回执。仅写入负载摘要，断电或请求失败留下的空文件允许重试。
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
            string folder = Path.Combine(AppConfig.OwnDir, "replay-receipts", hash[..2]);
            Directory.CreateDirectory(folder);
            using var receipt = new FileStream(Path.Combine(folder, hash), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            if (receipt.ReadByte() == 1) return Outcome.AlreadySent;
            var state = TianjiServerLicense.Current ?? TianjiServerLicense.Load();
            if (state is null || (string.IsNullOrWhiteSpace(state.Key) && string.IsNullOrWhiteSpace(state.Token)))
                return Outcome.Failed;
            bool gzip = payload.Length >= 1024;
            if (gzip) payload = Compress(payload);
            using var content = new ByteArrayContent(payload);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-ndjson");
            if (gzip) content.Headers.ContentEncoding.Add("gzip");
            var device = TianjiLicense.DeviceId();
            var ticket = await VerifyGate.BusinessTicketAsync(baseUrl, device, ct).ConfigureAwait(false);
            var key = string.IsNullOrWhiteSpace(state.Key) ? null : TianjiLicense.Format(state.Key);
            using var request = GroupServiceRequest.Replay(baseUrl, content, key, state.Token, device, ticket);
            request.Headers.Add(SharedDataConsent.Header, SharedDataConsent.Version.ToString(CultureInfo.InvariantCulture));
            using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Outcome.Failed;
            receipt.Position = 0;
            receipt.WriteByte(1);
            receipt.Flush();
            return Outcome.Sent;
        }
        catch
        {
            return Outcome.Failed;
        }
    }

    /// <summary>回放 NDJSON 冗余度高，线上按 gzip 上传，服务端按 Content-Encoding 解压落盘。</summary>
    private static byte[] Compress(byte[] payload)
    {
        using var output = new MemoryStream(payload.Length / 8 + 256);
        using (var zip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            zip.Write(payload, 0, payload.Length);
        return output.ToArray();
    }

    // 旧录制保持原负载与去重摘要，绝不回填来源。新版采集不走只读入站的播放器。
    private static byte[]? BuildPayload(string path, uint uin, CancellationToken ct)
    {
        using (var input = File.OpenText(path))
        {
            if (input.ReadLine() is not { } first) return null;
            if (first.Contains("\"captureVersion\"", StringComparison.Ordinal))
            {
                using var header = JsonDocument.Parse(first);
                var meta = header.RootElement;
                if (meta.GetProperty("t").GetString() != "meta" || meta.GetProperty("captureVersion").GetInt32() != 2)
                    return null;
                return ReplayCapture.Build(input, meta.GetProperty("source").GetString(), uin, ct);
            }
        }
        using var stream = new MemoryStream();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
        bool started = false;
        var items = ReplayFeed.Load(path).ItemsForDump();
        if (items.Count(x => x.Cmd == ReplayPlan.CmdStart) != 1) return null;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            if (!ReplayCapture.IsRecordedEvent(item.Cmd) || Adf.TryRead(item.Bytes, out var frame) <= 0) continue;
            if (item.Cmd == ReplayPlan.CmdStart)
            {
                if (started) return null;
                var start = CombatCodec.DecodeStartResponse(frame.Body);
                if (start.Code.Code != 0 || !ReplayLibrary.ShareableOpening(uin, start.MyInfo.Id,
                    start.CombatType, start.RivalInfo.Id)) return null;
                started = true;
            }
            if (!started) continue;
            if (frame.Head.Uin != 0 && frame.Head.Uin != uin) return null;
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                ts = item.Ts,
                dir = "r",
                cmd = "0x" + item.Cmd.ToString("X6"),
                uin = frame.Head.Uin,
                serial = frame.Head.Serial,
                hex = Convert.ToHexString(frame.Body),
            }));
            if (item.Cmd == ReplayPlan.CmdRound &&
                CombatCodec.DecodeFightResult(frame.Body).CombatResInfo is { Finished: not 0 })
            {
                writer.Flush();
                return stream.ToArray();
            }
        }
        return null;
    }
}
