using System.Text.Json;

namespace Tianji.UI;

/// <summary>启动器专用设置，固定JSON字段，不依赖加密包中的成员名称。</summary>
internal static class LauncherBackgroundSettings
{
    public const int MinimumBrightness = 0, MaximumBrightness = 100, DefaultBrightness = 100;
    public static int Normalize(int value) => Math.Clamp(value, MinimumBrightness, MaximumBrightness);
    // 100% 是原图，不叠遮罩；向下只盖中性黑色，避免增益截断高光或有色渐变偏色。
    public static int DimmingAlpha(int value) => (int)Math.Round(255d * (100 - Normalize(value)) / 100d);

    public static int LoadBrightness(string path)
    {
        if (!File.Exists(path)) return DefaultBrightness;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 4096) throw new InvalidDataException("背景亮度设置文件过大。");
        using var doc = JsonDocument.Parse(stream);
        // v1 的百分比基于有色遮罩和 RGB 增益，与原图亮度不同，升级后回到原图。
        return doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("Version", out var version)
            && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int format) && format == 2
            && doc.RootElement.TryGetProperty("Brightness", out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int brightness)
            ? Normalize(brightness) : DefaultBrightness;
    }

    public static void SaveBrightness(string path, int value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("Version", 2);
                json.WriteNumber("Brightness", Normalize(value));
                json.WriteEndObject();
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
