using System.Diagnostics;
using System.Globalization;
using System.Text;
using Tianji.Core.Server;

namespace Tianji.Core.Update;

/// <summary>自动更新失败；DownloadUrl 是能直接手动下载的文件地址（拿不到时为空）。</summary>
public sealed class AutoUpdateException : Exception
{
    public AutoUpdateException(string reason, string message, string? downloadUrl = null) : base(message)
    {
        Reason = reason;
        DownloadUrl = downloadUrl;
    }

    public string Reason { get; }
    public string? DownloadUrl { get; }
}

/// <summary>清单里选中的自更新文件；Path 在下载完成前为空。</summary>
public sealed record AutoUpdatePackage(
    string Version,
    string FileName,
    string ManifestPath,
    string ManifestUrl,
    string Sha256,
    long Size,
    string DownloadUrl,
    string Path);

public sealed record AutoUpdateProgress(long Done, long Total, double BytesPerSecond)
{
    public double Ratio => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : 0;
}

/// <summary>
/// 自更新的不碰界面部分：拉签名清单 → 选 exe → 下载（带进度/断点/重试一次）→ SHA-256 校验 →
/// 交给「新 exe 的 --apply-update 隐藏模式」等旧进程退出、备份、替换、重启；失败还原 .bak。
///
/// --apply-update 参数：
///   新格式：--apply-update &lt;新文件&gt; &lt;目标exe&gt; &lt;pid&gt; [sha256] [下载地址] [--quiet] [--no-launch]
///   旧格式：--apply-update &lt;pid&gt; &lt;目标exe&gt;（1.0.x 启动器已经在用，新 exe 必须继续认）
/// --quiet 只写日志/退出码不弹窗（自动化用）；--no-launch 替换后不启动目标（诊断用）。
/// 退出码：0 成功；2 参数错误；3 旧进程未退出；4 新文件无效；5 替换失败；6 备份失败；7 还原失败；8 启动失败。
/// </summary>
public static class AutoUpdate
{
    /// <summary>2026-12-04 用户要求：最终 C# 版停用自动更新，统一走群文件下载。</summary>
    public static bool Disabled => true;
    private const int MaxDownloadAttempts = 2;      // 中断重试一次
    private const int WaitForOldProcessMs = 60000;
    private const int ReplaceAttempts = 20;
    private const int ReplaceRetryDelayMs = 300;

    public static string TempRoot => Path.Combine(Path.GetTempPath(), "tianji-update");
    public static string LogPath => Path.Combine(TempRoot, "auto-update.log");

    // ---------------- 清单 ----------------

    /// <summary>拉 channel=stable 的签名清单，验签后挑出自更新 exe，并确认它比本机新。</summary>
    public static async Task<AutoUpdatePackage> FetchAsync(string localVersion, string channel = "stable",
        CancellationToken ct = default)
    {
        if (!TianjiUpdateClient.Enabled)
            throw new AutoUpdateException("DISABLED", "没有配置更新地址或更新清单公钥，无法自动更新");

        TianjiManifest manifest;
        try
        {
            manifest = await TianjiUpdateClient.FetchManifestAsync(channel, schema: 1, ct, localVersion).ConfigureAwait(false);
        }
        catch (TianjiUpdateException ex)
        {
            throw new AutoUpdateException(ex.Reason, ex.Message, BaseUrl() + "/api/update/latest?channel=" + Uri.EscapeDataString(channel));
        }

        var file = SelectSelfUpdateFile(manifest);
        ValidateManifestFile(file);

        var baseUrl = TianjiServerConfig.UpdateBaseUrl
                      ?? throw new AutoUpdateException("DISABLED", "没有配置 " + TianjiServerConfig.UpdateUrlEnv);
        var downloadUrl = baseUrl.TrimEnd('/') + "/" + file.Url.TrimStart('/');

        if (!IsNewer(manifest.Version, localVersion))
        {
            throw new AutoUpdateException("NOT_NEWER",
                "服务端最新版本 " + manifest.Version + " 不高于当前版本 " + localVersion + "，没有可自更新的客户端包",
                downloadUrl);
        }

        Log("manifest ok: version=" + manifest.Version + " file=" + file.Path + " size=" + file.Size + " sha=" + file.Sha256);
        return new AutoUpdatePackage(
            manifest.Version,
            SafeFileName(file.Path),
            file.Path,
            file.Url,
            file.Sha256.ToLowerInvariant(),
            file.Size,
            downloadUrl,
            "");
    }

    /// <summary>清单里的自更新 exe：优先 Tianji-&lt;版本&gt;-win-x64.exe；只有一个 exe 就用它；多个含糊时拒绝。</summary>
    public static TianjiManifestFile SelectSelfUpdateFile(TianjiManifest manifest)
    {
        var candidates = manifest.Files
            .Where(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count == 0)
            throw new AutoUpdateException("NO_SELF_UPDATE_FILE", "更新清单里没有 exe 文件，不能自动更新");

        var expected = "Tianji-" + manifest.Version + "-win-x64.exe";
        var exact = candidates.FirstOrDefault(f =>
            string.Equals(SafeFileName(f.Path), expected, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        if (candidates.Count == 1) return candidates[0];

        var named = candidates
            .Where(f => SafeFileName(f.Path).StartsWith("Tianji-", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (named.Count == 1) return named[0];

        throw new AutoUpdateException("NO_SELF_UPDATE_FILE",
            "更新清单里有 " + candidates.Count + " 个 exe，无法确定自更新文件（期望 " + expected + "）");
    }

    private static void ValidateManifestFile(TianjiManifestFile file)
    {
        if (string.IsNullOrWhiteSpace(file.Url))
            throw new AutoUpdateException("BAD_MANIFEST", "清单里的 exe 没有下载地址：" + file.Path);
        if (file.Size <= 0)
            throw new AutoUpdateException("BAD_MANIFEST", "清单里的 exe 大小为 0：" + file.Path);
        if (!IsSha256(file.Sha256))
            throw new AutoUpdateException("BAD_MANIFEST", "清单里的 exe SHA-256 不合法：" + file.Path);
    }

    // ---------------- 下载 ----------------

    /// <summary>下载到 %TEMP%\tianji-update\&lt;版本&gt;\；网络中断重试一次（第二次断点续传），最后再验一次 SHA-256。</summary>
    public static async Task<AutoUpdatePackage> DownloadAsync(AutoUpdatePackage package,
        IProgress<AutoUpdateProgress>? progress = null, CancellationToken ct = default)
    {
        var directory = Path.Combine(TempRoot, SafeSegment(package.Version));
        Directory.CreateDirectory(directory);
        var manifestFile = new TianjiManifestFile(package.ManifestPath, package.Sha256, package.Size,
            package.ManifestUrl, "application/octet-stream");

        Exception? last = null;
        for (var attempt = 1; attempt <= MaxDownloadAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // 用同步适配器：Progress<T> 会异步排队，下载结束时可能把旧的百分比排到 100% 之后，
                // 进度条就会倒退（实测 2026-11-18）。这里在下载线程上算速度并直接 Report。
                var clock = Stopwatch.StartNew();
                var reporter = new DownloadProgressAdapter(progress, clock);
                var downloaded = await TianjiUpdateClient.DownloadAsync(manifestFile, directory, reporter, ct)
                    .ConfigureAwait(false);

                // DownloadAsync 内部已校验一遍；这里再独立验一次，避免把「大小对、内容错」的文件交给 updater。
                var actual = TianjiUpdateClient.Sha256File(downloaded);
                if (!string.Equals(actual, package.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(downloaded);
                    throw new AutoUpdateException("HASH_MISMATCH",
                        "下载完成但 SHA-256 不符（期望 " + package.Sha256 + "，实际 " + actual + "）", package.DownloadUrl);
                }

                progress?.Report(new AutoUpdateProgress(package.Size, package.Size, 0));
                Log("download ok: " + downloaded + " sha=" + actual + " attempt=" + attempt);
                return package with { Path = downloaded };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < MaxDownloadAttempts && IsTransient(ex))
            {
                last = ex;
                Log("download interrupted, retry once: " + ex.Message);
                await Task.Delay(800, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                last = ex;
                break;
            }
        }

        var manual = last is AutoUpdateException { DownloadUrl: { Length: > 0 } url } ? url : package.DownloadUrl;
        Log("download failed: " + last);
        throw new AutoUpdateException("DOWNLOAD_FAILED", "下载更新失败：" + (last?.Message ?? "未知错误"), manual);
    }

    private sealed class DownloadProgressAdapter : IProgress<(long Done, long Total)>
    {
        private readonly IProgress<AutoUpdateProgress>? _outer;
        private readonly Stopwatch _clock;

        public DownloadProgressAdapter(IProgress<AutoUpdateProgress>? outer, Stopwatch clock)
        {
            _outer = outer;
            _clock = clock;
        }

        public void Report((long Done, long Total) value)
        {
            if (_outer is null) return;
            var seconds = Math.Max(0.001, _clock.Elapsed.TotalSeconds);
            _outer.Report(new AutoUpdateProgress(value.Done, value.Total, value.Done / seconds));
        }
    }

    private static bool IsTransient(Exception ex) => ex switch
    {
        AutoUpdateException { Reason: "HASH_MISMATCH" or "BAD_MANIFEST" or "DISABLED" } => false,
        TianjiUpdateException { Reason: "HASH_MISMATCH" or "BAD_SIGNATURE" or "INVALID_PATH" or "NO_MANIFEST"
            or "CLIENT_UPGRADE_REQUIRED" or "DISABLED" } => false,
        TianjiUpdateException => true,
        HttpRequestException => true,
        IOException => true,
        TaskCanceledException => true,
        System.Net.Sockets.SocketException => true,
        _ => false,
    };

    // ---------------- 交接给 updater ----------------

    /// <summary>启动「新 exe 的隐藏模式」；调用方随后应退出主进程。</summary>
    public static bool ApplyAndRestart(AutoUpdatePackage package, out string error) =>
        ApplyAndRestart(package, CurrentExePath(), Environment.ProcessId, out error);

    /// <summary>测试/诊断用：显式指定目标 exe 和要等待退出的 pid。</summary>
    public static bool ApplyAndRestart(AutoUpdatePackage package, string targetExe, int waitForPid, out string error)
    {
        error = "";
        try
        {
            if (string.IsNullOrWhiteSpace(package.Path) || !File.Exists(package.Path))
            {
                error = "下载文件不存在：" + package.Path;
                return false;
            }

            var target = string.IsNullOrWhiteSpace(targetExe) ? CurrentExePath() : targetExe;
            var arguments = BuildApplyArguments(package.Path, target, waitForPid, package.Sha256, package.DownloadUrl);
            var start = new ProcessStartInfo
            {
                FileName = package.Path,
                Arguments = arguments,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(package.Path) ?? TempRoot,
            };
            if (Process.Start(start) is null)
            {
                error = "无法启动更新进程";
                return false;
            }

            Log("updater started: " + package.Path + " " + arguments);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log("updater start failed: " + ex);
            return false;
        }
    }

    public static string BuildApplyArguments(string newFile, string targetExe, int pid, string sha256,
        string downloadUrl)
    {
        var sb = new StringBuilder("--apply-update ");
        sb.Append(Quote(Path.GetFullPath(newFile))).Append(' ');
        sb.Append(Quote(Path.GetFullPath(targetExe))).Append(' ');
        sb.Append(pid.ToString(CultureInfo.InvariantCulture));
        if (IsSha256(sha256)) sb.Append(' ').Append(sha256.ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(downloadUrl)) sb.Append(' ').Append(Quote(downloadUrl));
        return sb.ToString();
    }

    // ---------------- updater 本体 ----------------

    public static int ApplyFromCommandLine(string[] args, Action<string>? notify)
    {
        try
        {
            var parsed = AutoUpdateApplyArguments.TryParse(args);
            if (parsed is null)
            {
                Log("apply rejected: bad arguments: " + string.Join(" ", args));
                Notify(notify, "自动更新失败，请手动下载：" + FallbackManualUrl());
                return 2;
            }
            return Apply(parsed, notify);
        }
        catch (Exception ex)
        {
            Log("apply crashed: " + ex);
            Notify(notify, "自动更新失败，请手动下载：" + FallbackManualUrl() + "\n\n" + ex.Message);
            return 1;
        }
    }

    private static int Apply(AutoUpdateApplyArguments a, Action<string>? notify)
    {
        var newFile = Path.GetFullPath(a.NewFile);
        var target = Path.GetFullPath(a.Target);
        var url = a.DownloadUrl.Length > 0 ? a.DownloadUrl : FallbackManualUrl();
        Log("apply start: new=" + newFile + " target=" + target + " pid=" + a.Pid + " legacy=" + a.Legacy);

        if (!File.Exists(newFile) || !File.Exists(target))
        {
            var missing = !File.Exists(newFile) ? "新文件不存在：" + newFile : "目标程序不存在：" + target;
            Log(missing);
            return Fail(notify, url, missing, null, target, 4);
        }
        if (string.Equals(newFile, target, StringComparison.OrdinalIgnoreCase))
        {
            Log("apply rejected: new file equals target");
            return Fail(notify, url, "更新文件与目标程序是同一个文件", null, target, 4);
        }

        var newLength = new FileInfo(newFile).Length;
        var newHash = TianjiUpdateClient.Sha256File(newFile);
        if (a.Sha256.Length > 0 && !string.Equals(newHash, a.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            Log("apply rejected: payload sha mismatch: " + newHash + " != " + a.Sha256);
            return Fail(notify, url, "下载的更新文件校验失败（SHA-256 不符）", null, target, 4);
        }

        // 先确认是 PE：坏 exe 交给 Process.Start 时 Windows 会弹「不支持的 16 位应用程序」模态框，
        // 把 updater 卡死（实测 2026-11-18）。这里提前拒绝，目标一个字节都不动。
        if (!LooksLikeExecutable(newFile))
        {
            Log("apply rejected: payload is not a valid PE: " + newFile);
            return Fail(notify, url, "下载的更新文件不是有效的 Windows 程序（PE 头不完整）", null, target, 4);
        }

        // 1) 等旧进程退出；等不到就什么都不动。
        if (a.Pid > 0)
        {
            try
            {
                using var old = Process.GetProcessById(a.Pid);
                if (!old.WaitForExit(WaitForOldProcessMs))
                {
                    Log("apply aborted: old process " + a.Pid + " still running");
                    return Fail(notify, url, "旧程序没有在 " + WaitForOldProcessMs / 1000 + " 秒内退出，本次不替换", null, target, 3);
                }
            }
            catch (ArgumentException)
            {
                // 已经退出
            }
        }

        // 2) 先把新文件复制到目标目录（同盘才能原子改名）；写不进去 = 权限/杀软，目标一个字节都没动。
        var directory = Path.GetDirectoryName(target)!;
        var staged = Path.Combine(directory, "." + Path.GetFileName(target) + ".new-" +
                                              Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        if (!StageCopy(newFile, staged, newLength, newHash, out var stageError))
        {
            TryDelete(staged);
            Log("apply aborted at staging: " + stageError);
            return Fail(notify, url, "无法写入程序目录（可能权限不足或被杀毒软件拦截）：" + stageError, null, target, 5);
        }

        // 3) 备份旧 exe（.bak-时间），备份失败就不替换。
        string? backup = null;
        try
        {
            backup = NextBackupPath(target);
            File.Copy(target, backup, overwrite: false);
            if (new FileInfo(backup).Length != new FileInfo(target).Length)
                throw new IOException("备份大小不一致");
            Log("backup ok: " + backup);
        }
        catch (Exception ex)
        {
            TryDelete(staged);
            Log("apply aborted at backup: " + ex);
            return Fail(notify, url, "无法备份旧程序，本次不替换：" + ex.Message, null, target, 6);
        }

        // 4) 原子替换（同盘 rename）；文件占用/杀软扫描时重试。
        var moved = false;
        for (var attempt = 0; attempt < ReplaceAttempts && !moved; attempt++)
        {
            try
            {
                File.Move(staged, target, overwrite: true);
                moved = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt + 1 < ReplaceAttempts) Thread.Sleep(ReplaceRetryDelayMs);
                else Log("replace attempt failed: " + ex.Message);
            }
        }
        if (!moved)
        {
            // 原子 rename 失败说明旧 exe 一个字节都没动，不需要（也不能）用备份覆盖它；
            // .bak 留着，用户仍可手动还原。
            TryDelete(staged);
            Log("apply aborted at replace: target unchanged, backup=" + backup);
            return FailWithoutRestore(notify, url,
                "无法替换程序文件（可能被杀毒软件或其它进程占用），旧版本没有改动", backup, 5);
        }

        // 5) 替换后再校验一遍；不对就还原。
        try
        {
            var actual = TianjiUpdateClient.Sha256File(target);
            if (new FileInfo(target).Length != newLength ||
                !string.Equals(actual, newHash, StringComparison.OrdinalIgnoreCase))
            {
                Log("replace verify failed: " + actual + " len=" + new FileInfo(target).Length);
                return Fail(notify, url, "替换后的程序校验失败", backup, target, 7);
            }
        }
        catch (Exception ex)
        {
            Log("replace verify threw: " + ex);
            return Fail(notify, url, "替换后的程序无法读取：" + ex.Message, backup, target, 7);
        }

        // 6) 启动新 exe；启动不了就还原（否则用户既没有旧版也没有能跑的新版）。
        if (!a.NoLaunch)
        {
            try
            {
                // 不用 ShellExecute：坏 exe 会立刻抛 Win32Exception（ERROR_BAD_EXE_FORMAT），
                // 也不会弹出「选择打开方式」之类的系统对话框把 updater 卡住。
                using var launched = Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    WorkingDirectory = directory,
                    UseShellExecute = false,
                });
                Log("launch ok: " + target);
            }
            catch (Exception ex)
            {
                Log("launch failed: " + ex);
                return Fail(notify, url, "新版本已替换但启动失败：" + ex.Message, backup, target, 8);
            }
        }

        Log("apply success: " + target + " backup=" + backup);
        return 0;
    }

    private static bool StageCopy(string newFile, string staged, long expectedLength, string expectedHash,
        out string error)
    {
        error = "";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.Copy(newFile, staged, overwrite: true);
                if (new FileInfo(staged).Length == expectedLength &&
                    string.Equals(TianjiUpdateClient.Sha256File(staged), expectedHash,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
                error = "写入后的文件校验不一致";
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            Thread.Sleep(ReplaceRetryDelayMs);
        }
        return false;
    }

    private static int Fail(Action<string>? notify, string url, string detail, string? backup, string target, int code)
    {
        var restored = backup is null || RestoreFile(backup, target);
        var message = "自动更新失败，请手动下载：" + url + "\n\n" + detail;
        if (backup is not null)
            message += restored
                ? "\n\n旧版本已还原。"
                : "\n\n旧版本备份在：" + backup + "\n请手动用它覆盖。";
        Log(message.Replace("\n", " | "));
        Notify(notify, message);
        return restored ? code : 7;
    }

    private static int FailWithoutRestore(Action<string>? notify, string url, string detail, string? backup, int code)
    {
        var message = "自动更新失败，请手动下载：" + url + "\n\n" + detail;
        if (backup is not null) message += "\n\n旧版本备份在：" + backup;
        Log(message.Replace("\n", " | "));
        Notify(notify, message);
        return code;
    }

    internal static bool RestoreFile(string backup, string target)
    {
        for (var attempt = 0; attempt < ReplaceAttempts; attempt++)
        {
            try
            {
                File.Copy(backup, target, overwrite: true);
                Log("restored backup: " + backup);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(ReplaceRetryDelayMs);
            }
            catch (Exception ex)
            {
                Log("restore failed: " + ex);
                return false;
            }
        }
        Log("restore failed: retries exhausted");
        return false;
    }

    private static void Notify(Action<string>? notify, string message)
    {
        try { notify?.Invoke(message); }
        catch { /* 弹窗失败不影响退出码 */ }
    }

    // ---------------- 小工具 ----------------

    public static string CurrentExePath()
    {
        var path = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(path)) return path;
        try { return Process.GetCurrentProcess().MainModule?.FileName ?? ""; }
        catch { return ""; }
    }

    public static string NextBackupPath(string target) =>
        NextBackupPath(target, DateTime.Now);

    public static string NextBackupPath(string target, DateTime stamp)
    {
        var basePath = target + ".bak-" + stamp.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var candidate = basePath;
        for (var n = 1; File.Exists(candidate) && n < 100; n++)
            candidate = basePath + "-" + n.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    public static string BackupPath(string target, DateTime stamp) =>
        target + ".bak-" + stamp.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    /// <summary>
    /// 轻量 PE 检查：MZ + e_lfanew 指向 PE\0\0 + PE32/PE32+ 的 optional header + 常见 subsystem。
    /// 不替代杀软/签名校验，只用来挡住「下载到半截/根本不是 exe」时 Process.Start 弹出的系统模态框。
    /// </summary>
    public static bool LooksLikeExecutable(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 0x40 + 4) return false;
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt16() != 0x5A4D) return false; // MZ
            stream.Position = 0x3C;
            var peOffset = reader.ReadInt32();
            if (peOffset < 0x40 || peOffset > stream.Length - 26) return false;
            stream.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550) return false; // PE\0\0
            stream.Position = peOffset + 24;
            var magic = reader.ReadUInt16();
            if (magic is not (0x10B or 0x20B)) return false; // PE32 / PE32+
            if (peOffset + 24 + 70 > stream.Length) return false;
            stream.Position = peOffset + 24 + 68;
            var subsystem = reader.ReadUInt16();
            return subsystem is 2 or 3; // WINDOWS_GUI / WINDOWS_CUI
        }
        catch
        {
            return false;
        }
    }

    public static bool IsNewer(string remote, string local)
    {
        var r = ParseVersion(remote);
        var l = ParseVersion(local);
        return r is not null && l is not null && r > l;
    }

    private static Version? ParseVersion(string value)
    {
        var text = (value ?? "").Trim();
        if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text[1..];
        var cut = text.IndexOfAny(new[] { '-', '+' });
        if (cut > 0) text = text[..cut];
        return Version.TryParse(text, out var version) ? version : null;
    }

    // Older launcher notifications also accept nonempty, opaque release labels.
    internal static (string Version, string Notes)? ReadLegacyOffer(System.Text.Json.JsonElement manifest, string localVersion)
    {
        if (!manifest.TryGetProperty("version", out var v) || v.ValueKind != System.Text.Json.JsonValueKind.String ||
            string.IsNullOrWhiteSpace(v.GetString())) return null;
        string version = v.GetString()!;
        if (Version.TryParse(version, out var remote) && Version.TryParse(localVersion, out var local) && remote <= local)
            return null;
        string? notes = manifest.TryGetProperty("notes", out var n) && n.ValueKind == System.Text.Json.JsonValueKind.String ? n.GetString() : null;
        return (version, notes ?? "");
    }

    public static bool IsSha256(string value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static string BaseUrl() =>
        (TianjiServerConfig.UpdateBaseUrl ?? TianjiServerConfig.LicenseBaseUrl ?? "").TrimEnd('/');

    public static string FallbackManualUrl()
    {
        var baseUrl = BaseUrl();
        return baseUrl.Length == 0 ? "（未配置更新地址）" : baseUrl + "/api/update/latest?channel=stable";
    }

    private static string SafeFileName(string path)
    {
        var name = Path.GetFileName(path.Replace('/', Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            throw new AutoUpdateException("INVALID_PATH", "清单里的文件名不合法：" + path);
        return name;
    }

    private static string SafeSegment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '_' or '-' ? ch : '_');
        var text = sb.ToString().Trim('.');
        return text.Length == 0 ? "unknown" : text;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>按 Windows 命令行规则给参数加引号（路径含空格也能正确传给新进程）。</summary>
    public static string Quote(string value)
    {
        if (value.Length > 0 && value.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return value;
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var backslashes = 0;
            while (i < value.Length && value[i] == '\\')
            {
                i++;
                backslashes++;
            }
            if (i == value.Length)
            {
                sb.Append('\\', backslashes * 2);
                break;
            }
            if (value[i] == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                if (backslashes > 0) sb.Append('\\', backslashes);
                sb.Append(value[i]);
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(TempRoot);
            File.AppendAllText(LogPath,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + message +
                Environment.NewLine, new UTF8Encoding(false));
        }
        catch { }
    }
}

/// <summary>--apply-update 的参数（新旧两种格式都认）。</summary>
public sealed record AutoUpdateApplyArguments(
    string NewFile,
    string Target,
    int Pid,
    string Sha256,
    string DownloadUrl,
    bool Legacy,
    bool Quiet,
    bool NoLaunch)
{
    public static AutoUpdateApplyArguments? TryParse(string[] args)
    {
        if (args.Length < 3 || !string.Equals(args[0], "--apply-update", StringComparison.OrdinalIgnoreCase))
            return null;

        var flags = args.Skip(1)
            .Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .Select(a => a.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var values = args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();

        string newFile;
        string target;
        int pid;
        var legacy = false;

        // 旧格式：--apply-update <pid> <target>
        if (values.Length == 2 && int.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var oldPid)
                               && oldPid > 0)
        {
            newFile = AutoUpdate.CurrentExePath();
            target = values[1];
            pid = oldPid;
            legacy = true;
        }
        // 新格式：--apply-update <新文件> <目标exe> <pid> [sha256] [url]；pid=0 表示没有要等的旧进程。
        else if (values.Length >= 3 &&
                 int.TryParse(values[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var newPid) &&
                 newPid >= 0)
        {
            newFile = values[0];
            target = values[1];
            pid = newPid;
        }
        else
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(newFile) || string.IsNullOrWhiteSpace(target)) return null;

        var sha = "";
        var url = "";
        foreach (var extra in values.Skip(3))
        {
            if (sha.Length == 0 && AutoUpdate.IsSha256(extra)) sha = extra.ToLowerInvariant();
            else if (url.Length == 0 && (extra.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                         || extra.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) url = extra;
        }

        return new AutoUpdateApplyArguments(
            newFile,
            target,
            pid,
            sha,
            url,
            legacy,
            flags.Contains("--quiet"),
            flags.Contains("--no-launch"));
    }
}
