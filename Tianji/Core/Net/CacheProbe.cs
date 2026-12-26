using System.Runtime.InteropServices;

namespace Tianji.Core.Net;

/// <summary>WinINet 缓存条目（GetUrlCacheEntryInfoW 的结果；Hit=false 时其余字段无意义）。</summary>
public readonly record struct CacheEntry(bool Hit, long Size, long ExpireFileTime, string LocalFile)
{
    public int UseCount { get; init; }
    public long LastAccessFileTime { get; init; }
}

/// <summary>枚举出来的缓存条目（FindFirstUrlCacheEntry 的结果）：多了「最近访问时间」。</summary>
public readonly record struct CacheItem(string Url, long Size, string LocalFile, long ExpireFileTime, long LastAccessFileTime)
{
    public int UseCount { get; init; }
}

/// <summary>
/// 查 WinINet 缓存条目。资源预取器靠它回答两件事：
///   1. 这个 URL 在缓存里有没有字节？有 → 本地读出来重写远期条目（零网络，见 <see cref="ResPrefetch"/>）；
///   2. 现在这条目是不是「我们注入的远期条目」？是 → 跳过，不重复写。
///
/// 为什么不能只看「有没有缓存」（2026-10-31 本机实测，docs/RESOURCE_BYPASS_20261031.md §2）：
///   - 客户端自己缓存下来的条目，每次请求**照样回源**：InternetOpenUrl 普通 GET 75~180ms（一次 RTT，这台机还走 Clash TUN）；
///   - CacheInjector 写进去、过期时间给到 365 天的条目是**本地命中**：第一次 8ms、之后 0.2ms，不出网。
/// 所以「有缓存」≠「不回源」，只有「剩余寿命够长」的条目才算数（判据见 <see cref="FreshTtlTicks"/>）。
///
/// 坑：INTERNET_CACHE_ENTRY_INFO 里的四个时间字段是 FILETIME（两个 DWORD，4 字节对齐），
/// **不能**在 C# 里写成 long —— long 是 8 字节对齐，结构体会整体偏移 4 字节，读出来是乱的时间。
/// </summary>
public static class CacheProbe
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public long Value => ((long)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Entry
    {
        public int StructSize;
        public IntPtr SourceUrlName;
        public IntPtr LocalFileName;
        public int CacheEntryType;
        public int UseCount;
        public int HitRate;
        public int SizeLow;
        public int SizeHigh;
        public FileTime LastModifiedTime;
        public FileTime ExpireTime;
        public FileTime LastAccessTime;
        public FileTime LastSyncTime;
        public IntPtr HeaderInfo;
        public int HeaderInfoSize;
        public IntPtr FileExtension;
        public int Reserved;
    }

    [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUrlCacheEntryInfoW(string url, IntPtr info, ref int cb);

    [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstUrlCacheEntryW(string? pattern, IntPtr info, ref int cb);

    [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextUrlCacheEntryW(IntPtr h, IntPtr info, ref int cb);

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool FindCloseUrlCache(IntPtr h);

    private const int InsufficientBuffer = 122;

    /// <summary>WinINet 给「没有显式过期时间」的条目写的 FILETIME 哨兵（比 DateTime.MaxValue 还大）。</summary>
    public static long NeverSentinel => DateTime.MaxValue.ToFileTimeUtc();

    /// <summary>
    /// 「远期条目」的门槛：剩余寿命 ≥ 30 天。
    /// 依据（实测）：CDN 的 <c>Cache-Control: max-age=86400</c>（1 天）——客户端自己缓存下来的条目最多也就 1 天；
    /// CacheInjector 注入的是 +365 天。两者差一个数量级，用 30 天这条线分得干净。
    /// </summary>
    public static long FreshTtlTicks => 30L * 24 * 3600 * 10_000_000;

    /// <summary>远期条目的最长剩余寿命（防脏值）。</summary>
    public static long MaxTtlTicks => 10L * 365 * 24 * 3600 * 10_000_000;

    public static long NowFileTime => DateTime.UtcNow.ToFileTimeUtc();

    /// <summary>查一个 URL 的缓存条目；查不到（或 wininet 不可用）返回 <see cref="CacheEntry"/> 的 miss。</summary>
    public static CacheEntry Query(string url)
    {
        if (string.IsNullOrEmpty(url)) return default;
        int cb = 32768;
        IntPtr buf = Marshal.AllocHGlobal(cb);
        try
        {
            if (!GetUrlCacheEntryInfoW(url, buf, ref cb))
            {
                if (Marshal.GetLastWin32Error() != InsufficientBuffer) return default;
                buf = Marshal.ReAllocHGlobal(buf, (IntPtr)cb);
                if (!GetUrlCacheEntryInfoW(url, buf, ref cb)) return default;
            }
            var e = Marshal.PtrToStructure<Entry>(buf);
            long size = ((long)e.SizeHigh << 32) | (uint)e.SizeLow;
            var local = e.LocalFileName == IntPtr.Zero ? "" : Marshal.PtrToStringUni(e.LocalFileName) ?? "";
            return new CacheEntry(true, size, e.ExpireTime.Value, local)
                { UseCount = e.UseCount, LastAccessFileTime = e.LastAccessTime.Value };
        }
        catch { return default; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>迁移清理用：仅ERROR_FILE_NOT_FOUND算不存在，查询错误保留重试记录。</summary>
    internal static bool TryQuery(string url, out CacheEntry entry, out string error)
    {
        entry = default;
        error = "";
        if (string.IsNullOrEmpty(url)) { error = "缓存URL为空。"; return false; }
        int cb = 32768;
        IntPtr buffer = Marshal.AllocHGlobal(cb);
        try
        {
            if (!GetUrlCacheEntryInfoW(url, buffer, ref cb))
            {
                int code = Marshal.GetLastWin32Error();
                if (code == 2) return true;
                if (code != InsufficientBuffer || cb <= 0 || cb > 1024 * 1024)
                { error = "缓存查询失败 err=" + code; return false; }
                buffer = Marshal.ReAllocHGlobal(buffer, (IntPtr)cb);
                if (!GetUrlCacheEntryInfoW(url, buffer, ref cb))
                {
                    code = Marshal.GetLastWin32Error();
                    if (code == 2) return true;
                    error = "缓存查询失败 err=" + code;
                    return false;
                }
            }
            var value = Marshal.PtrToStructure<Entry>(buffer);
            long size = ((long)value.SizeHigh << 32) | (uint)value.SizeLow;
            string local = value.LocalFileName == IntPtr.Zero ? "" : Marshal.PtrToStringUni(value.LocalFileName) ?? "";
            entry = new CacheEntry(true, size, value.ExpireTime.Value, local)
                { UseCount = value.UseCount, LastAccessFileTime = value.LastAccessTime.Value };
            return true;
        }
        catch (Exception ex) { error = "缓存查询异常：" + ex.GetType().Name; return false; }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>
    /// 这条缓存条目是不是「远期条目」：命中、有字节、剩余寿命 ≥ <see cref="FreshTtlTicks"/>。
    /// 客户端自己缓存下来的（CDN 给 1 天）一律 false —— 它们每次都回源，需要原地升级。
    /// </summary>
    public static bool IsFresh(CacheEntry entry, long nowFileTime) =>
        entry.Hit && entry.Size > 0 && IsFreshExpire(entry.ExpireFileTime, nowFileTime);

    /// <summary>
    /// 枚举当前用户的 WinINet 缓存条目（最多 <paramref name="max"/> 条）。
    /// 资源预取器用它回答「客户端刚才到底拉了哪些东西」——不猜 URL 规则，直接看它碰过的条目
    /// （实测进一次王国城堡会碰到 130+ 条：scene.swf v1/v2、头像、守护兽、称号、活动组件…）。
    /// </summary>
    public static IReadOnlyList<CacheItem> Enumerate(int max = 6000)
        => EnumerateChecked(max, out _);

    /// <summary>迁移界面必须区分完整扫描和因错误／上限返回的部分列表。</summary>
    public static IReadOnlyList<CacheItem> EnumerateChecked(int max, out bool complete)
    {
        complete = false;
        if (max <= 0) return Array.Empty<CacheItem>();
        var list = new List<CacheItem>(Math.Min(max, 512));
        int cb = 65536;
        IntPtr buf = Marshal.AllocHGlobal(cb);
        IntPtr h = IntPtr.Zero;
        try
        {
            int required = cb;
            h = FindFirstUrlCacheEntryW(null, buf, ref required);
            if (h == IntPtr.Zero && Marshal.GetLastWin32Error() == InsufficientBuffer && required > cb && required <= 1024 * 1024)
            {
                cb = required;
                buf = Marshal.ReAllocHGlobal(buf, (IntPtr)cb);
                h = FindFirstUrlCacheEntryW(null, buf, ref required);
            }
            if (h == IntPtr.Zero)
            { complete = Marshal.GetLastWin32Error() == 259; return list; }
            while (list.Count < max)
            {
                var e = Marshal.PtrToStructure<Entry>(buf);
                var url = e.SourceUrlName == IntPtr.Zero ? "" : (Marshal.PtrToStringUni(e.SourceUrlName) ?? "");
                var local = e.LocalFileName == IntPtr.Zero ? "" : (Marshal.PtrToStringUni(e.LocalFileName) ?? "");
                if (url.Length > 0)
                {
                    long size = ((long)e.SizeHigh << 32) | (uint)e.SizeLow;
                    list.Add(new CacheItem(url, size, local, e.ExpireTime.Value, e.LastAccessTime.Value)
                        { UseCount = e.UseCount });
                }
                int cb2 = cb;
                if (!FindNextUrlCacheEntryW(h, buf, ref cb2))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != InsufficientBuffer)
                    { complete = error == 259; break; }
                    if (cb2 <= cb || cb2 > 1024 * 1024) break;
                    cb = cb2;
                    buf = Marshal.ReAllocHGlobal(buf, (IntPtr)cb);
                    if (!FindNextUrlCacheEntryW(h, buf, ref cb)) break;
                }
            }
        }
        catch { }
        finally { if (h != IntPtr.Zero) FindCloseUrlCache(h); Marshal.FreeHGlobal(buf); }
        return list;
    }

    public static bool IsFreshExpire(long expireFileTime, long nowFileTime)
    {
        if (expireFileTime <= 0 || expireFileTime > NeverSentinel) return false;   // 哨兵 / 脏值
        long ttl = expireFileTime - nowFileTime;
        return ttl >= FreshTtlTicks && ttl <= MaxTtlTicks;
    }
}
