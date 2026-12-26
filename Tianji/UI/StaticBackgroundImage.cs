using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using Tianji.Core;
using Tianji.Core.Net;

namespace Tianji.UI;

/// <summary>后台一次解码，固定尺寸重新编码，只保留静态像素；不持有原文件或元数据。</summary>
internal static class StaticBackgroundImage
{
    private static string Folder => Path.Combine(AppConfig.OwnDir, "scene-background");
    internal static byte[] Prepare(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || new Uri(Path.GetFullPath(path)).IsUnc)
            throw new InvalidDataException("请选择本机磁盘中的图片");
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
            throw new InvalidDataException("支持PNG、JPEG和BMP静态图片");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > 16 * 1024 * 1024) throw new InvalidDataException("图片需小于16MB");
        using var source = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
        if (source.Width is <= 0 or > 8192 || source.Height is <= 0 or > 8192 || (long)source.Width * source.Height > 24_000_000
            || source.FrameDimensionsList.Any(id => source.GetFrameCount(new FrameDimension(id)) > 1))
            throw new InvalidDataException("请选择尺寸适中的单帧图片");
        using var image = new Bitmap(StaticBackgroundPolicy.Width, StaticBackgroundPolicy.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.FromArgb(24, 32, 43));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            double fit = Math.Max(image.Width / (double)source.Width, image.Height / (double)source.Height);
            var target = new RectangleF((float)((image.Width - source.Width * fit) / 2), (float)((image.Height - source.Height * fit) / 2),
                (float)(source.Width * fit), (float)(source.Height * fit));
            g.DrawImage(source, target);
        }
        using var output = new MemoryStream(); image.Save(output, ImageFormat.Png);
        var bytes = output.ToArray();
        if (!StaticBackgroundPolicy.IsPng(bytes)) throw new InvalidDataException("图片转换后过大");
        return bytes;
    }
    internal static string Save(byte[] png)
    {
        if (!StaticBackgroundPolicy.IsPng(png)) throw new InvalidDataException("图片格式不兼容");
        string id = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant() + ".png";
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, id), temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, png); File.Move(temporary, path, overwrite: true); }
        finally { try { File.Delete(temporary); } catch (IOException) { } }
        return id;
    }
    internal static byte[] Read(string id)
    {
        if (!StaticBackgroundPolicy.IsId(id)) throw new InvalidDataException("图片编号不兼容");
        string path = Path.Combine(Folder, id);
        if (new FileInfo(path).Length > StaticBackgroundPolicy.MaxPngBytes) throw new InvalidDataException("图片过大");
        var bytes = File.ReadAllBytes(path);
        if (!StaticBackgroundPolicy.IsPng(bytes) || Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + ".png" != id)
            throw new InvalidDataException("图片已损坏，请重新选择");
        return bytes;
    }
}
