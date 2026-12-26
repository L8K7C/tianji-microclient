using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Diag;
using Tianji.Core.Replay;
using Tianji.Core.Server;

namespace Tianji.UI;

internal static class ReplayAutoSync
{
    private static CancellationTokenSource? _running;
    internal static string Status { get; private set; } = "尚未开始同步";

    private static string SettingsPath(string root)
    {
        string key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        return Path.Combine(AppConfig.OwnDir, "history-v1-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }

    // 首次同意免责声明时写入；与免责声明同一个同意动作，不再单独弹选账号窗口。
    internal static bool ConsentGiven => File.Exists(Path.Combine(AppConfig.OwnDir, "history-sync-consent.flag"));

    internal static void MarkConsent()
    {
        try
        {
            Directory.CreateDirectory(AppConfig.OwnDir);
            using var marker = new FileStream(Path.Combine(AppConfig.OwnDir, "history-sync-consent.flag"),
                FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ClientDiagnostics.RecordException(ex, "history_sync_consent", fatal: false);
        }
    }

    private static Dictionary<uint, bool> Read(string root)
    {
        string path = SettingsPath(root);
        if (!File.Exists(path)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<uint, bool>>(File.ReadAllText(path)) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static void Save(string root, Dictionary<uint, bool> decisions)
    {
        Directory.CreateDirectory(AppConfig.OwnDir);
        string path = SettingsPath(root);
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, decisions);
    }

    internal static void Apply(string root, Dictionary<uint, bool> changes)
    {
        var decisions = Read(root);
        foreach (var (id, value) in changes) decisions[id] = value;
        Save(root, decisions);
        Start();
    }

    internal static void Stop() => _running?.Cancel();

    private static bool ServiceReady() =>
        TianjiServerLicense.Current is { Revoked: false } state && state.LicenseExpiresAt > DateTimeOffset.Now &&
        (!string.IsNullOrWhiteSpace(state.Token) || !string.IsNullOrWhiteSpace(state.Key));

    internal static async void Start()
    {
        Stop();
        using var job = new CancellationTokenSource();
        _running = job;
        var ct = job.Token;
        try
        {
            await Task.Delay(1200, ct);
            string root = BattleRecorder.RootDir;
            string path = SettingsPath(root);
            Directory.CreateDirectory(AppConfig.OwnDir);
            // 多开共享同一个资料目录。另一个窗口正在扫描时，不同时读盘或重复弹窗。
            using var lease = await AcquireAsync(path + ".lock", ct);
            if (lease is null) { Status = "其他窗口正在同步"; return; }
            var owners = await Task.Run(() => ReplayLibrary.HistoryOwners(root, ct), ct);
            ct.ThrowIfCancellationRequested();
            var decisions = Read(root);
            // 历史补传默认覆盖本机所有账号；不按账号选择、不看目录账号与开战账号是否一致。
            // 缺同意标记的旧版升级用户直接按已同意处理。
            if (!ConsentGiven) MarkConsent();
            foreach (uint id in owners) decisions[id] = true;
            Save(root, decisions);
            var selected = owners.ToHashSet();
            if (selected.Count == 0) { Status = "未发现本机历史回放"; return; }
            Status = "等待天机服务就绪";
            bool waiting = !ServiceReady();
            if (waiting)
            {
                lease.Dispose();
                while (!ServiceReady()) await Task.Delay(5000, ct);
            }
            using var resumed = waiting ? await AcquireAsync(path + ".lock", ct) : null;
            if (waiting && resumed is null) { Status = "其他窗口正在同步"; return; }
            var progress = new Progress<string>(text => { if (_running == job) Status = text; });
            Status = "正在检查本机历史对战";
            string result = await Task.Run(() => UploadAsync(root, selected, progress, ct), ct);
            if (_running == job) Status = result;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_running == job) Status = "同步中断，下次启动重试";
            ClientDiagnostics.Record("history_sync_error", ClientDiagnostics.Fields(("kind", ex.GetType().Name)));
        }
        finally { if (_running == job) _running = null; }
    }

    private static async Task<FileStream?> AcquireAsync(string path, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(500, ct); }
        }
        return null;
    }

    private static async Task<string> UploadAsync(string root, HashSet<uint> selected,
        IProgress<string> progress, CancellationToken ct)
    {
        var permits = SharedDataConsent.ConfirmHistoryBatch(selected, ct);
        int sent = 0, done = 0, skipped = 0, failed = 0;
        string Counts() => $"已传 {sent}　已同步 {done}　跳过 {skipped}　失败 {failed}";
        var retry = new List<(uint Owner, string Path)>();
        var recent = new List<(uint Owner, string Path)>();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        async Task Send(uint owner, string path, bool again)
        {
            ct.ThrowIfCancellationRequested();
            // 另一窗口撤销授权或更换目录后，不再继续发送旧批次。
            if (!RecordingStorage.SameFolder(root, BattleRecorder.RootDir) ||
                !Read(root).GetValueOrDefault(owner)) throw new OperationCanceledException();
            uint recorded = ReplayLibrary.RecordedOwnerId(path);
            var status = await ReplayUploader.SendAsync(path, permits[owner], recorded == 0 ? null : recorded).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (again) failed--;
            switch (status)
            {
                case ReplayUploader.Outcome.Sent: sent++; break;
                case ReplayUploader.Outcome.AlreadySent: done++; break;
                case ReplayUploader.Outcome.Excluded: skipped++; break;
                default: failed++; if (!again) retry.Add((owner, path)); break;
            }
            if (timer.ElapsedMilliseconds >= 500)
            {
                progress.Report(Counts());
                timer.Restart();
            }
            if (status is ReplayUploader.Outcome.Sent or ReplayUploader.Outcome.Failed)
                await Task.Delay(300, ct).ConfigureAwait(false);
        }
        foreach (var (owner, path) in ReplayLibrary.HistoryForUpload(root, selected,
                     BattleRecorder.CurrentPath, DateTime.Now, ct, (id, file) => recent.Add((id, file))))
            await Send(owner, path, false);
        if (recent.Count > 0)
        {
            progress.Report(Counts() + "，等待最近录制写完");
            await Task.Delay(TimeSpan.FromMinutes(3), ct);
            foreach (var (owner, path) in recent)
            {
                ct.ThrowIfCancellationRequested();
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is <= 0 or > 16 * 1024 * 1024 ||
                    file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    DateTime.Now - file.LastWriteTime < TimeSpan.FromMinutes(3) ||
                    StringComparer.OrdinalIgnoreCase.Equals(path, BattleRecorder.CurrentPath)) continue;
                await Send(owner, path, false);
            }
        }
        if (retry.Count > 0) await Task.Delay(3000, ct);
        foreach (var (owner, path) in retry) await Send(owner, path, true);
        ClientDiagnostics.Record("history_sync_done", ClientDiagnostics.Fields(
            ("sent", sent), ("synced", done), ("excluded", skipped), ("failed", failed)));
        return Counts();
    }
}
