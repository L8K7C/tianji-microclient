using System.Drawing;
using System.Runtime.InteropServices;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>原版标记优先读内置PNG；共享只读图像随进程保留，借用方不能释放。</summary>
internal static class MarkIconImages
{
    private static readonly Dictionary<string, Image> Cache = new(StringComparer.Ordinal);
    private static readonly MarkIconRetryGate Retry = new();

    // true表示识别为已登记标记；false交回调用方原有头像/装备读取流程。
    internal static bool TryLoad(string path, out Image? image)
    {
        image = null;
        var resource = MarkIcons.ResourceNameOfPath(path);
        if (resource is null) return false;
        lock (Cache)
        {
            if (Cache.TryGetValue(resource, out image)) return true;
            long now = Environment.TickCount64;
            if (!Retry.CanAttempt(resource, now)) return true;
            image = Decode(() => MarkIcons.OpenBundled(path))
                ?? Decode(() => MarkIconPngFallback.Open(path))
                ?? Decode(() => File.OpenRead(Path.Combine(AppContext.BaseDirectory,
                    path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))));
            if (image is not null)
            {
                Cache[resource] = image;
                Retry.RecordSuccess(resource);
            }
            else Retry.RecordFailure(resource, Environment.TickCount64); // 从失败完成后冷却，不逐帧读盘或永久记null。
            return true;
        }
    }

    private static Image? Decode(Func<Stream?> open)
    {
        try
        {
            using var input = open();
            if (input is null) return null;
            using var decoded = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
            return new Bitmap(decoded); // 独立于资源流，关闭流后仍可绘制。
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or ExternalException or NotSupportedException or OutOfMemoryException or FormatException
            or System.Resources.MissingManifestResourceException or InvalidOperationException
            or System.Security.SecurityException)
        {
            return null;
        }
    }
}
