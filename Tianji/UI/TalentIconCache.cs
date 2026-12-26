using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Tianji.UI;

/// <summary>预取与战斗卡片共享解码后的血脉图；绘制方只借用，不释放。</summary>
internal sealed class TalentIconCache(string directory, Func<int, Stream?> openBundled, Func<int, Task<byte[]>> download,
    Func<int, bool> preferBundled, Func<DateTime>? catalogEpoch = null)
{
    private sealed class Entry
    {
        public Bitmap? Image;
        public Task Work = Task.CompletedTask;
        public long RetryAt;
        public readonly HashSet<Action> Listeners = new();
    }

    private readonly Dictionary<int, Entry> _entries = new();

    internal Task Request(int id, Action? onReady, out Bitmap? image)
    {
        lock (_entries)
        {
            if (!_entries.TryGetValue(id, out var entry)) _entries[id] = entry = new Entry();
            image = entry.Image;
            if (image is not null || Environment.TickCount64 < entry.RetryAt) return Task.CompletedTask;
            if (onReady is not null) entry.Listeners.Add(onReady);
            if (entry.Work.IsCompleted) entry.Work = Task.Run(() => ResolveAsync(id, entry));
            return entry.Work;
        }
    }

    private async Task ResolveAsync(int id, Entry entry)
    {
        var path = Path.Combine(directory, id + "_small.png");
        var epoch = catalogEpoch?.Invoke() ?? default;
        bool stale = false;
        try { stale = epoch != default && File.GetLastWriteTimeUtc(path) < epoch; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Bitmap? image = preferBundled(id)
            ? Decode(() => openBundled(id)) ?? Decode(() => File.OpenRead(path))
            : Decode(() => File.OpenRead(path)) ?? Decode(() => openBundled(id));
        if (image is null || stale && !preferBundled(id))
        {
            try
            {
                byte[] bytes = await download(id).ConfigureAwait(false);
                if (Decode(() => new MemoryStream(bytes, writable: false)) is { } current)
                {
                    image?.Dispose();
                    image = current;
                    await SaveAsync(path, bytes).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
            { /* 下载或落盘失败；本次已经解码成功的图片仍可用于绘制。 */ }
        }

        Action[] listeners;
        lock (_entries)
        {
            entry.Image = image;
            if (image is null) entry.RetryAt = Environment.TickCount64 + 30_000;
            listeners = entry.Listeners.ToArray();
            entry.Listeners.Clear();
        }
        if (image is not null)
            foreach (var ready in listeners)
                try { ready(); } catch (InvalidOperationException) { /* 卡片窗口已关闭。 */ }
    }

    private static Bitmap? Decode(Func<Stream?> open)
    {
        try
        {
            using var stream = open();
            if (stream is null) return null;
            using var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            if (decoded.RawFormat.Guid != ImageFormat.Png.Guid || decoded.Width <= 1 || decoded.Height <= 1) return null;
            using var pixels = new Bitmap(decoded);
            var first = pixels.GetPixel(0, 0);
            for (int y = 0; y < pixels.Height; y++)
                for (int x = 0; x < pixels.Width; x++)
                {
                    var color = pixels.GetPixel(x, y);
                    if (color != first && (color.A != 0 || first.A != 0))
                        return (Bitmap)pixels.Clone();
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException or OutOfMemoryException)
        { /* 缺失或损坏的旧缓存继续尝试下一个来源。 */ }
        return null;
    }

    private static async Task SaveAsync(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
