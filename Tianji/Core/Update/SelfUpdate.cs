using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tianji.Core.Server;

namespace Tianji.Core.Update;

/// <summary>
/// 客户端自更新：拉 manifest → 下载新 exe → 校验 SHA256 → 交给新 exe 的 --apply-update 覆盖旧文件并重启。
/// 旧进程在 Windows 上不能覆盖自己，所以由「新下来的那个 exe」等旧进程退出后再覆盖。
/// </summary>
public static class SelfUpdate
{
    public sealed record Package(string Version, string Path, string Sha256, long Size);

    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromMinutes(10),
    };

    private static string BaseUrl =>
        (TianjiServerConfig.UpdateBaseUrl ?? TianjiServerConfig.LicenseBaseUrl ?? "").TrimEnd('/');

    /// <summary>清单拉取带备用域名回落：主域名失败就试备用，成功那条记进运行期首选。</summary>
    private static async Task<(string Base, string Text)?> GetManifestTextAsync(string channel, CancellationToken ct)
    {
        foreach (string candidate in TianjiServerConfig.UpdateBaseUrls())
        {
            var url = candidate + "/api/update/manifest?channel=" + Uri.EscapeDataString(channel) + "&schema=1";
            try
            {
                var text = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
                TianjiServerConfig.RuntimePreferredUpdateBaseUrl = candidate;
                return (candidate, text);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // 换下一个候选入口
            }
        }
        return null;
    }

    /// <summary>有新版本就返回新版本号 + 说明，否则 null。</summary>
    public static async Task<(string Version, string Notes)?> CheckAsync(string localVersion, string channel = "stable",
        CancellationToken ct = default)
    {
        try
        {
            if (TianjiServerConfig.UpdateBaseUrls().Count == 0) return null;
            var fetched = await GetManifestTextAsync(channel, ct).ConfigureAwait(false);
            if (fetched is not { } got) return null;
            var text = got.Text;
            using var doc = JsonDocument.Parse(text);
            return AutoUpdate.ReadLegacyOffer(doc.RootElement, localVersion);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>下载新 exe 到临时目录并校验；progress 报 (已下载, 总大小)。</summary>
    public static async Task<Package?> DownloadAsync(string channel, IProgress<(long Done, long Total)>? progress,
        CancellationToken ct = default)
    {
        try
        {
            var fetched = await GetManifestTextAsync(channel, ct).ConfigureAwait(false);
            if (fetched is not { } got) return null;
            var text = got.Text;
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!root.TryGetProperty("version", out var vEl)) return null;
            var version = vEl.GetString() ?? "";
            if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return null;

            string? relUrl = null, sha = null;
            long size = 0;
            foreach (var f in files.EnumerateArray())
            {
                var path = f.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                relUrl = f.TryGetProperty("url", out var u) ? u.GetString() : null;
                sha = f.TryGetProperty("sha256", out var s) ? s.GetString() : null;
                size = f.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var l) ? l : 0;
                break;
            }
            if (relUrl is null) return null;

            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tianji-update", version);
            Directory.CreateDirectory(dir);
            var target = System.IO.Path.Combine(dir, "Tianji.exe");

            // 兼容两种清单：相对路径走本服务端，绝对地址（例如 OSS）直接使用，不再拼接 base。
            var url = relUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? relUrl : got.Base + relUrl;
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? size;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = File.Create(target))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    progress?.Report((done, total));
                }
            }

            var actual = await Sha256Async(target, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(sha) && !string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(target); } catch { }
                return null;
            }
            if (size > 0 && new FileInfo(target).Length != size) return null;
            return new Package(version, target, actual, new FileInfo(target).Length);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 清掉 %TEMP%\tianji-update 下上一次自动更新留下的副本。
    /// 正常路径是 Move（临时文件已经变成正式文件），只有跨盘回退成 Copy 时才会留一份，
    /// 所以这里只是兜底；删不掉（文件被占用）就跳过，下次启动再试。
    /// </summary>
    public static void CleanupOldDownloads()
    {
        try
        {
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tianji-update");
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.GetDirectories(root))
            {
                try
                {
                    var exe = System.IO.Path.Combine(dir, "Tianji.exe");
                    // 自己正跑在这份副本里（--apply-update 期间）就别动它
                    if (string.Equals(Environment.ProcessPath, exe, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.Delete(dir, recursive: true);
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>把新 exe 交给它自己完成覆盖并重启；调用后当前进程应退出。</summary>
    public static bool ApplyAndRestart(Package pkg)
    {
        try
        {
            var current = Environment.ProcessPath ?? System.Windows.Forms.Application.ExecutablePath;
            var pid = Environment.ProcessId;
            var psi = new ProcessStartInfo
            {
                FileName = pkg.Path,
                Arguments = "--apply-update " + pid + " " + Quote(current),
                UseShellExecute = false,
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 兼容入口：真正实现已统一到 <see cref="AutoUpdate.ApplyFromCommandLine"/>（带 .bak 备份/还原）。
    /// 1.0.x 启动器的旧参数 --apply-update &lt;pid&gt; &lt;目标&gt; 仍由那边解析。
    /// </summary>
    public static int ApplyFromCommandLine(string[] args) => AutoUpdate.ApplyFromCommandLine(args, null);

    private static string Quote(string s) => "\"" + s + "\"";

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
