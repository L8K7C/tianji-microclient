using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tianji.Core;

/// <summary>仅客户端绘制参数。没有图片、路径、脚本、游戏设置或功能开关。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClientUiSkin
{
    public const string WorkspaceLayout = "card-workspace";
    public string Name { get; init; } = "天机 · 凝光";
    public string Style { get; init; } = "liquid-glass";
    public string Accent { get; init; } = "#2563EB";
    public string Background { get; init; } = "#EAF0F8";
    public string Panel { get; init; } = "#F4F7FC";
    public string Card { get; init; } = "#FAFCFF";
    public string Selected { get; init; } = "#E4EEFF";
    public string Text { get; init; } = "#17243B";
    public string Muted { get; init; } = "#53647E";
    public string Edge { get; init; } = "#C4D1E4";
    public int Radius { get; init; } = 8;
    public int MotionMs { get; init; } = 140;
    public bool ReducedMotion { get; init; }

    public bool IsValid() => Style == "liquid-glass" && Name is { Length: > 0 and <= 48 }
        && !Name.Any(char.IsControl) && Radius is >= 4 and <= 12 && MotionMs is >= 0 and <= 240
        && new[] { Accent, Background, Panel, Card, Selected, Text, Muted, Edge }.All(IsColor)
        // 正文和次要文字都要在卡片/面板上可读；状态色仍由原绘制器负责。
        && Contrast(Text, Card) >= 4.5 && Contrast(Text, Panel) >= 4.5
        && Contrast(Muted, Card) >= 4.5 && Contrast(Muted, Panel) >= 4.5
        && Contrast(Text, Background) >= 4.5 && Contrast(Text, Selected) >= 4.5
        && Contrast(Muted, Background) >= 4.5 && Contrast(Muted, Selected) >= 4.5;

    private static bool IsColor(string? s) => s is { Length: 7 } && s[0] == '#'
        && s.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private static double Luminance(string s)
    {
        double Channel(int offset)
        {
            double n = Convert.ToInt32(s.Substring(offset, 2), 16) / 255d;
            return n <= 0.04045 ? n / 12.92 : Math.Pow((n + 0.055) / 1.055, 2.4);
        }
        return Channel(1) * 0.2126 + Channel(3) * 0.7152 + Channel(5) * 0.0722;
    }
    private static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}

/// <summary>新版纯 UI 包按完整白名单解析，不能落入旧冬季背景导入流程。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClientUiSkinPackage
{
    public int SchemaVersion { get; init; }
    public string Kind { get; init; } = "";
    // 旧版Import遇到未知ChromeStyle会在写配置前拒绝，防止把新版包当空旧包导入。
    public string ChromeStyle { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Layout { get; init; }
    public ClientUiSkin? ClientUi { get; init; }
    public static bool IsPackage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
            (doc.RootElement.TryGetProperty(nameof(SchemaVersion), out _) || doc.RootElement.TryGetProperty(nameof(Kind), out _) || doc.RootElement.TryGetProperty(nameof(ClientUi), out _));
    }
    public static bool TryApply(AppConfig config, string json)
    {
        if (json.Length > 8192) return false;
        try
        {
            var p = JsonSerializer.Deserialize<ClientUiSkinPackage>(json);
            if (p is not { Kind: "tianji-client-ui", ClientUi: { } skin } || !skin.IsValid()) return false;
            if (p.Layout is not (null or ClientUiSkin.WorkspaceLayout)) return false;
            bool workspace = p.Layout == ClientUiSkin.WorkspaceLayout;
            if (p.SchemaVersion != (workspace ? 2 : 1)
                || p.ChromeStyle != (workspace ? "client-ui-only-v2" : "client-ui-only-v1")) return false;
            config.ClientUiTheme = skin;
            config.ClientUiCardWorkspace = workspace;
            return true;
        }
        catch { return false; }
    }
    public static string Export(ClientUiSkin skin, bool workspace = false)
    {
        return JsonSerializer.Serialize(new ClientUiSkinPackage
        {
            SchemaVersion = workspace ? 2 : 1,
            Kind = "tianji-client-ui",
            ChromeStyle = workspace ? "client-ui-only-v2" : "client-ui-only-v1",
            Layout = workspace ? ClientUiSkin.WorkspaceLayout : null,
            ClientUi = skin,
        }, new JsonSerializerOptions
        { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
