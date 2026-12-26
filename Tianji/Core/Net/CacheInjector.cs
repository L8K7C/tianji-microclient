using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Tianji.Core.Net;

public static class CacheInjector
{
    [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteUrlCacheEntryW(string url);

    private static readonly object Gate = new();
    public static void Delete(string url)
    {
        lock (Gate) { try { DeleteUrlCacheEntryW(url); } catch { } }
    }

    /// <summary>在缓存写锁内检查内容并删除，避免同进程验证后又被正常写入覆盖。</summary>
    internal static CacheDeleteResult TryDeleteChecked(string url, Func<(bool Delete, string Error)> check)
    {
        lock (Gate)
        {
            try
            {
                var decision = check();
                if (decision.Error.Length != 0) return new(false, false, decision.Error);
                return decision.Delete ? TryDelete(url) : new(true, false, "");
            }
            catch (Exception ex) { return new(false, false, ex.Message); }
        }
    }

    /// <summary>Only an explicit FILE_NOT_FOUND is an idempotent miss; locked entries remain failures.</summary>
    public static CacheDeleteResult TryDelete(string url)
    {
        lock (Gate)
        {
            try
            {
                if (DeleteUrlCacheEntryW(url)) return new(true, true, "");
                int error = Marshal.GetLastWin32Error();
                return error == 2 ? new(true, false, "") : new(false, false,
                    $"删除缓存失败 err={error} ({new Win32Exception(error).Message})");
            }
            catch (Exception ex) { return new(false, false, ex.Message); }
        }
    }

}

public readonly record struct CacheDeleteResult(bool Success, bool Removed, string Error);
