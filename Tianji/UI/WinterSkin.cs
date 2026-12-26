using System.Drawing.Imaging;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Tianji.Core;

namespace Tianji.UI;

internal static class WinterSkin
{
    public const string Style = "snow-plum";
    public const string FrostScrollStyle = "frost-scroll";
    public const int MaxSkinFileBytes = 3_000_000;
    private const int MaxJpegBytes = 2_000_000;
    private static readonly ImageAttributes MotifInk = MakeMotifInk();
    private static Image? _motif;

    public static string ArtworkId { get; private set; } = "";
    public static byte[]? Artwork { get; private set; }
    internal static string ChromeStyle { private get; set; } = "";
    public static bool Active => Artwork is not null && !TjTheme.Dark;
    public static bool FrostScroll => Artwork is not null && TjTheme.Dark && ChromeStyle == FrostScrollStyle;
    public static bool ClientFrostScroll => !LiquidGlassTheme.Active && FrostScroll;
    public static bool ClientWinter => !LiquidGlassTheme.Active && Active;
    public static readonly Color Ice = Color.FromArgb(0xE4, 0xED, 0xF2);
    public static readonly Color Paper = Color.FromArgb(0xF6, 0xF8, 0xF7);
    public static readonly Color Jade = Color.FromArgb(0x4C, 0x6C, 0x70);
    public static readonly Color Plum = Color.FromArgb(0x95, 0x4C, 0x56);
    public static readonly Color Night = Color.FromArgb(0x10, 0x1C, 0x2A);
    public static readonly Color InkPanel = Color.FromArgb(0x22, 0x33, 0x45);
    public static readonly Color InkSelected = Color.FromArgb(0x31, 0x43, 0x53);
    public static readonly Color Gold = Color.FromArgb(0xD8, 0xB8, 0x83);
    public static readonly Color Bronze = Color.FromArgb(0x77, 0x65, 0x4F);
    public static readonly Color Parchment = Color.FromArgb(0xF2, 0xE9, 0xD7);

    private static string ArtworkPath(string id, string? configDir) =>
        Path.Combine(configDir ?? AppConfig.OwnDir, "skin-artwork", id + ".jpg");

    internal static byte[]? ReadArtwork(string? id, string? configDir = null)
    {
        if (id is not { Length: 64 } || !id.All(Uri.IsHexDigit)) return null;
        try
        {
            var file = new FileInfo(ArtworkPath(id, configDir));
            if (!file.Exists || file.Length is < 4 or > MaxJpegBytes) return null;
            var bytes = File.ReadAllBytes(file.FullName);
            return Convert.ToHexString(SHA256.HashData(bytes)).Equals(id, StringComparison.OrdinalIgnoreCase) ? bytes : null;
        }
        catch { return null; }
    }

    internal static bool TryImportArtwork(string? encoded, out string id, string? configDir)
    {
        id = "";
        if (string.IsNullOrEmpty(encoded) || encoded.Length > MaxSkinFileBytes) return false;
        var bytes = Convert.FromBase64String(encoded);
        using var image = Decode(bytes);
        if (image is null) return false;
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        string path = ArtworkPath(digest, configDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (ReadArtwork(digest, configDir) is null)
        {
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(pending, bytes);
                File.Move(pending, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
        id = digest;
        return true;
    }

    internal static void Apply(string? id, string? configDir = null)
    {
        id ??= "";
        if (id == ArtworkId) return;
        byte[]? bytes = ReadArtwork(id, configDir);
        var motif = bytes is null ? null : Decode(bytes);
        _motif?.Dispose();
        _motif = motif;
        Artwork = motif is null ? null : bytes;
        ArtworkId = motif is null ? "" : id;
    }

    private static Image? Decode(byte[] bytes)
    {
        if (bytes.Length is < 4 or > MaxJpegBytes || bytes[0] != 0xFF || bytes[1] != 0xD8 ||
            !HasBoundedDimensions(bytes)) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream, false, true);
            return image.RawFormat.Guid == ImageFormat.Jpeg.Guid &&
                image.Width is >= 480 and <= 2048 && image.Height is >= 280 and <= 2048
                ? new Bitmap(image) : null;
        }
        catch { return null; }
    }

    private static bool HasBoundedDimensions(ReadOnlySpan<byte> jpeg)
    {
        int offset = 2;
        while (offset + 3 < jpeg.Length && jpeg[offset++] == 0xFF)
        {
            while (offset < jpeg.Length && jpeg[offset] == 0xFF) offset++;
            if (offset + 2 >= jpeg.Length) return false;
            byte marker = jpeg[offset++];
            if (marker is 0xDA or 0xD9) return false;
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[offset..]);
            if (length < 2 || length > jpeg.Length - offset) return false;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return length >= 8 &&
                    BinaryPrimitives.ReadUInt16BigEndian(jpeg[(offset + 3)..]) is >= 280 and <= 2048 &&
                    BinaryPrimitives.ReadUInt16BigEndian(jpeg[(offset + 5)..]) is >= 480 and <= 2048;
            }
            offset += length;
        }
        return false;
    }

    internal static Color Surface(Color color) => !Active ? color : color.ToArgb() switch
    {
        unchecked((int)0xFFE9E9E9) or unchecked((int)0xFFF0F0F0) or
        unchecked((int)0xFFF2F2F2) or unchecked((int)0xFFF3F3F3) => Ice,
        unchecked((int)0xFFF9F9F9) or unchecked((int)0xFFFAFAFA) or
        unchecked((int)0xFFFDFDFD) or unchecked((int)0xFFFEFEFE) => Paper,
        _ => color,
    };

    internal static Color Edge(Color color) => !Active ? color : color.ToArgb() switch
    {
        unchecked((int)0xFFA5A5A5) or unchecked((int)0xFF9BA0AA) => Color.FromArgb(0x91, 0xAB, 0xB0),
        unchecked((int)0xFFB9B9B9) or unchecked((int)0xFFD0D0D0) or unchecked((int)0xFFDCDCDC) => Color.FromArgb(0xB7, 0xC9, 0xCC),
        _ => color,
    };

    private static ImageAttributes MakeMotifInk()
    {
        var ink = new ImageAttributes();
        ink.SetColorMatrix(new ColorMatrix { Matrix33 = 0.25f });
        return ink;
    }

    public static void PaintMotif(Graphics graphics, Rectangle area)
    {
        if (LiquidGlassTheme.Active) return; // 只撤外壳装饰，保留原战斗图片和配置。
        if (!(Active || FrostScroll) || _motif is not { } art || area.Width <= 0 || area.Height <= 0) return;
        int width = area.Width < 280 ? art.Width / 2 : art.Width;
        int height = Math.Clamp((int)Math.Round(width * (double)area.Height / area.Width), 1, art.Height / 2);
        graphics.DrawImage(art, area, 0, art.Height / 12, width, height, GraphicsUnit.Pixel, MotifInk);
    }
}
