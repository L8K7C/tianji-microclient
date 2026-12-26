using System.Security.Cryptography;
using System.Text;

namespace Tianji.Core.Behavior;

public enum ReplacementDeleteState { Removed, Missing, Failed }
public readonly record struct ReplacementDeleteResult(ReplacementDeleteState State, string Error = "");
public sealed record ReplacementLedgerReport(bool Succeeded, bool IndexSaved, int Tracked,
    int Committed = 0, int Removed = 0, int Missing = 0, int Failed = 0, string Error = "");

/// <summary>Exact URL ledger, recorded before mutation. Delegates must not recursively enter this ledger.</summary>
public sealed class ReplacementLedger
{
    private readonly string _path, _mutexName;
    private readonly int _timeoutMs;

    public ReplacementLedger(string indexPath, int timeoutMs = 5000)
    {
        if (timeoutMs is < 1 or > 30000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        _path = Path.GetFullPath(indexPath);
        _timeoutMs = timeoutMs;
        string identity = OperatingSystem.IsWindows() ? _path.ToUpperInvariant() : _path;
        _mutexName = (OperatingSystem.IsWindows() ? @"Local\" : "") + "Tianji.ReplacementLedger." +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
    public ReplacementLedgerReport Clear(Func<string, ReplacementDeleteResult> delete,
        IEnumerable<string>? explicitUrls = null)
    {
        ArgumentNullException.ThrowIfNull(delete);
        return Locked(urls =>
        {
            if (explicitUrls is not null)
                foreach (string url in explicitUrls) { ValidateUrl(url); urls.Add(url); }
            WriteIndex(urls);
            int removed = 0, missing = 0, failed = 0;
            string error = "";
            foreach (string url in urls.ToArray())
            {
                ReplacementDeleteResult result;
                try { result = delete(url); }
                catch (Exception ex) { result = new(ReplacementDeleteState.Failed, ex.Message); }
                switch (result.State)
                {
                    case ReplacementDeleteState.Removed: removed++; urls.Remove(url); break;
                    case ReplacementDeleteState.Missing: missing++; urls.Remove(url); break;
                    default:
                        failed++;
                        if (error.Length == 0) error = result.Error.Length > 0 ? result.Error : "缓存删除失败。";
                        break;
                }
            }
            try { WriteIndex(urls); }
            catch (Exception ex)
            {
                return new(false, false, -1, Removed: removed, Missing: missing, Failed: failed,
                    Error: "无法保存清理结果，旧清单保留供重试：" + ex.Message);
            }
            return new(failed == 0, true, urls.Count, Removed: removed, Missing: missing, Failed: failed, Error: error);
        });
    }

    private ReplacementLedgerReport Locked(Func<HashSet<string>, ReplacementLedgerReport> action)
    {
        Mutex? mutex = null;
        bool held = false;
        try
        {
            mutex = new Mutex(false, _mutexName);
            try { held = mutex.WaitOne(_timeoutMs); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) return new(false, false, -1, Error: "替换清单正在使用，请稍后重试。");
            return action(ReadIndex());
        }
        catch (Exception ex) { return new(false, false, -1, Error: ex.Message); }
        finally
        {
            if (held) try { mutex!.ReleaseMutex(); } catch { }
            mutex?.Dispose();
        }
    }

    private HashSet<string> ReadIndex()
    {
        string[] lines;
        try { lines = File.ReadAllLines(_path); }
        catch (FileNotFoundException) { lines = []; }
        catch (DirectoryNotFoundException) { lines = []; }
        var urls = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            ValidateUrl(line);
            urls.Add(line);
        }
        return urls;
    }

    private void WriteIndex(HashSet<string> urls)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
                foreach (string url in urls.OrderBy(x => x, StringComparer.Ordinal)) writer.WriteLine(url);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }
        finally { try { File.Delete(temporary); } catch { } }
    }

    private static void ValidateUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url != url.Trim() || url.Contains('\r') || url.Contains('\n') ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidDataException("替换清单包含无效URL，未覆盖原清单。");
    }

    /// <summary>Explicit legacy success records only; never infer targets from arbitrary cache contents.</summary>
    public static bool TryLegacyAppliedUrl(string line, out string url)
    {
        url = "";
        if (line.Length < 20 || line.Length > 32768 || line[2] != ':' || line[5] != ':' || line[8] != '.' ||
            line.Substring(12, 4) != " ok ") return false;
        int end = line.IndexOf(" <- ", 16, StringComparison.Ordinal);
        if (end < 0) return false;
        string candidate = line[16..end];
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !uri.Host.Equals("res.17roco.qq.com", StringComparison.OrdinalIgnoreCase)) return false;
        url = candidate;
        return true;
    }

    public static string? VersionVariant(string url, string versionQuery)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !uri.Host.Equals("res.17roco.qq.com", StringComparison.OrdinalIgnoreCase) || uri.Fragment.Length > 0)
            return null;
        foreach (string parameter in uri.Query.TrimStart('?').Split('&'))
        {
            string key = parameter.Split('=')[0];
            if (Uri.UnescapeDataString(key).Equals("fileVersion", StringComparison.OrdinalIgnoreCase)) return null;
        }
        string suffix = versionQuery.TrimStart('?', '&');
        if (suffix.Length == 0) return null;
        string separator = !url.Contains('?') ? "?" : url.EndsWith('?') || url.EndsWith('&') ? "" : "&";
        return url + separator + suffix;
    }
}
