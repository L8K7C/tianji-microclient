using System.Diagnostics;

namespace Tianji.Core.Net;

public static class ResPaths
{
    /// <summary>场景资源目录：sceneVer==1 → <c>res/scene/{id}/</c>，&gt;1 → <c>res/scene/{id}.{ver}/</c>（实测 13 → 13.2）。</summary>
    public static string SceneDir(ushort scene, int ver) =>
        ver > 1 ? $"res/scene/{scene}.{ver}/" : $"res/scene/{scene}/";

    public static string SceneSwf(ushort scene, int ver) => SceneDir(scene, ver) + "scene.swf";
    public static string SceneNpc(ushort scene, int ver) => SceneDir(scene, ver) + "npc.xml";

    /// <summary>
    /// 场景配置 <c>bgMusic="new_42.swf|amb_1.swf"</c>：客户端只拉第一段。
    /// </summary>
    public static string? SceneMusic(string? bgMusic)
    {
        if (string.IsNullOrWhiteSpace(bgMusic)) return null;
        var first = bgMusic.Split('|')[0].Trim();
        return first.Length == 0 ? null : "res/music/" + first;
    }

    public static string Normalize(string? path) => (path ?? "").Trim().TrimStart('/');

    /// <summary>完整 URL → 路径部分（去掉协议/主机/查询串）；本来就是路径就原样返回。</summary>
    public static string UrlPath(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        var s = url!;
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            int slash = s.IndexOf('/', scheme + 3);
            s = slash >= 0 ? s[slash..] : "/";
        }
        int q = s.IndexOfAny(new[] { '?', '#' });
        return q >= 0 ? s[..q] : s;
    }

    public static string UrlExt(string? url) => ExtOf(UrlPath(url));

    // 这两项由剧院背景选择器管理。普通预读写回原版场景会重新打开中央播放器。
    internal static bool IsTheaterBackground(string path)
    {
        var relative = path.AsSpan().TrimStart('/');
        return relative.Equals("res/scene/144/scene.swf", StringComparison.OrdinalIgnoreCase)
            || relative.Equals("res/scene/144/npc.xml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 从字节魔数猜扩展名（头像 CDN 的 URL 形如 /avatar/&lt;32位hash&gt;?key=0&amp;ver=57，没有后缀）。
    /// 猜不到返回 null（调用方保留 .bin）。
    /// </summary>
    public static string? SniffExt(byte[]? body)
    {
        if (body is not { Length: > 4 }) return null;
        if (body[0] is (byte)'F' or (byte)'C' or (byte)'Z' && body[1] == 'W' && body[2] == 'S') return ".swf";
        if (body[0] == 0x89 && body[1] == 'P' && body[2] == 'N' && body[3] == 'G') return ".png";
        if (body[0] == 0xFF && body[1] == 0xD8) return ".jpg";
        if (body[0] == '<') return ".xml";
        return null;
    }

    public static string ExtOf(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext.Length is > 0 and <= 6 ? ext : ".bin";
    }

    /// <summary>客户端只认 SWF / XML / 图片；拉回来的东西不像就不许写进缓存（免得把坏字节塞给客户端）。</summary>
    public static bool LooksLike(string path, byte[] body)
    {
        if (body.Length < 4) return false;
        switch (ExtOf(path))
        {
            case ".swf":
                return body.Length > 8 && (body[0] is (byte)'F' or (byte)'C' or (byte)'Z')
                       && body[1] == 'W' && body[2] == 'S';
            case ".xml":
                return body[0] == '<' || (body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF);
            case ".png":
                return body[0] == 0x89 && body[1] == 'P' && body[2] == 'N' && body[3] == 'G';
            case ".jpg":
            case ".jpeg":
                return body[0] == 0xFF && body[1] == 0xD8;
            default:
                return true;
        }
    }

    public static string ContentTypeOf(string ext) => ext switch
    {
        ".swf" => "application/x-shockwave-flash",
        ".xml" => "text/xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        _ => "application/octet-stream",
    };
}

// 旧版写入过的缓存只允许用户手动清理。
public static class ResPrefetch
{
    public static int ClearInjected()
    {
        var index = Path.Combine(AppConfig.OwnDir, "cache", "prefetch", "injected.txt");
        if (!File.Exists(index)) return 0;
        int removed = 0;
        foreach (var line in File.ReadLines(index))
        {
            if (Uri.TryCreate(line.Trim(), UriKind.Absolute, out var url)
                && url.Scheme is "http" or "https" && url.Host == "res.17roco.qq.com"
                && CacheInjector.TryDelete(url.AbsoluteUri).Removed) removed++;
        }
        return removed;
    }
}
