using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Tianji.UI;

/// <summary>本地启动器背景。GDI+ 解码期间保留内存流，源文件可以随时移动。</summary>
internal sealed class LauncherWallpaper : IDisposable
{
    private const int MaxBytes = 20 * 1024 * 1024;
    private const int MaxGifPixels = 1920 * 1080;
    private const int MaxStaticPixels = 50_000_000;
    private const int FrameDelayProperty = 0x5100;
    private readonly MemoryStream _data;
    private readonly Image _image;
    private readonly int[] _delays;
    private int _frame;

    private LauncherWallpaper(MemoryStream data, Image image, int[] delays)
    {
        _data = data;
        _image = image;
        _delays = delays;
    }

    public bool IsAnimated => _delays.Length > 1;
    public int Delay => IsAnimated ? _delays[_frame] : 0;

    public static LauncherWallpaper Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxBytes)
            throw new InvalidDataException("请选择 20 MB 以内的背景图片。");

        Span<byte> header = stackalloc byte[10];
        if (file.Length < header.Length)
            throw new InvalidDataException("请选择有效的背景图片。");
        file.ReadExactly(header);
        bool gif = header[..6].SequenceEqual("GIF89a"u8) || header[..6].SequenceEqual("GIF87a"u8);
        bool png = header[0] == 0x89 && header[1..8].SequenceEqual("PNG\r\n\u001a\n"u8);
        bool jpeg = header[0] == 0xff && header[1] == 0xd8 && header[2] == 0xff;
        if (!gif && !png && !jpeg)
            throw new InvalidDataException("请选择 JPG、PNG 或 GIF 图片。");
        if (gif)
        {
            int width = BinaryPrimitives.ReadUInt16LittleEndian(header[6..8]);
            int height = BinaryPrimitives.ReadUInt16LittleEndian(header[8..10]);
            if (width is 0 or > 1920 || height is 0 or > 1920 || width * height > MaxGifPixels)
                throw new InvalidDataException("GIF 尺寸过大，请选用 1920×1080 以内的素材。");
        }

        var data = new MemoryStream((int)file.Length);
        Image? image = null;
        try
        {
            file.Position = 0;
            file.CopyTo(data);
            data.Position = 0;
            image = Image.FromStream(data, useEmbeddedColorManagement: false, validateImageData: gif);
            int count = gif && image.FrameDimensionsList.Contains(FrameDimension.Time.Guid)
                ? image.GetFrameCount(FrameDimension.Time) : 1;
            if (count < 2)
            {
                if (image.Width > 12000 || image.Height > 12000 || (long)image.Width * image.Height > MaxStaticPixels)
                    throw new InvalidDataException("静态图片尺寸过大，请先缩小再导入。");
                var result = CreateStatic(image, data);
                image.Dispose();
                if (result._data != data) data.Dispose();
                return result;
            }
            byte[]? metadata = image.PropertyIdList.Contains(FrameDelayProperty)
                ? image.GetPropertyItem(FrameDelayProperty)?.Value : null;
            var delays = new int[count];
            for (int i = 0; i < count; i++)
            {
                int offset = i * sizeof(int);
                int centiseconds = metadata is not null && offset <= metadata.Length - sizeof(int)
                    ? BinaryPrimitives.ReadInt32LittleEndian(metadata.AsSpan(offset, sizeof(int))) : 0;
                delays[i] = centiseconds <= 0 ? 100 : Math.Clamp(centiseconds, 4, 65535) * 10;
            }
            image.SelectActiveFrame(FrameDimension.Time, 0);
            return new LauncherWallpaper(data, image, delays);
        }
        catch
        {
            image?.Dispose();
            data.Dispose();
            throw;
        }
    }

    private static LauncherWallpaper CreateStatic(Image source, MemoryStream original)
    {
        // 以启动器画布的两倍尺寸缓存静态图，避免重启时再次解码大图。
        double scale = Math.Min(1d, Math.Min(2160d / source.Width, 1360d / source.Height));
        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        MemoryStream data = scale < 1d ? new MemoryStream() : original;
        try
        {
            using (var g = Graphics.FromImage(image))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using var attributes = new ImageAttributes();
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(source, new Rectangle(0, 0, width, height),
                    0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            }
            if (data != original) image.Save(data, ImageFormat.Png);
            return new LauncherWallpaper(data, image, []);
        }
        catch
        {
            if (data != original) data.Dispose();
            image.Dispose();
            throw;
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                _data.WriteTo(file);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void Advance()
    {
        if (!IsAnimated) return;
        _frame = (_frame + 1) % _delays.Length;
        _image.SelectActiveFrame(FrameDimension.Time, _frame);
    }

    public void Draw(Graphics graphics, int width, int height) => DrawCover(graphics, _image, width, height);

    internal static void DrawCover(Graphics graphics, Image image, int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        float scale = Math.Max(width / (float)image.Width, height / (float)image.Height);
        float imageWidth = image.Width * scale, imageHeight = image.Height * scale;
        var bounds = new RectangleF((width - imageWidth) / 2f, (height - imageHeight) / 2f, imageWidth, imageHeight);
        graphics.DrawImage(image, bounds);
    }

    public void Dispose()
    {
        _image.Dispose();
        _data.Dispose();
    }
}
