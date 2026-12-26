#if TIANJI_FLASH_PROBE
using System.Text.Json;
using System.Xml.Linq;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private static Rectangle VisualProbeTitleRect => new(TjLayout.WinW - TitleBtnW * 2 - 180, 4, 84, 22);

    private static readonly string[] VisualProbeGlobals =
        ["UI", "MainRoleData", "modelManager", "SysAPI", "GEventAPI", "DataAPI", "sceneWatcher"];

    private static readonly string[] VisualProbeKeys =
    [
        "combatSPMsgType", "combatSPType", "combatEFType", "modeData",
        "combatSetting", "combatSettings", "combatConfig", "battleSetting", "battleSettings", "battleConfig"
    ];

    private void AddVisualProbeButton()
    {
        var button = CreateVisualProbeButton(S(VisualProbeTitleRect), _ui, TakeVisualProbe);
        Controls.Add(button);
        button.BringToFront();
    }

    private static Button CreateVisualProbeButton(Rectangle bounds, float scale, Action takeReading)
    {
        var font = UiFont.Pt(UiFont.DefaultFamily, 8f * scale);
        var button = new TjButton
        {
            Bounds = bounds,
            Text = "记录读数",
            AccessibleName = "记录画面设置读数",
            Cursor = Cursors.Hand,
            Font = font
        };
        button.Click += (_, _) => takeReading();
        button.Disposed += (_, _) => font.Dispose();
        return button;
    }

    private void TakeVisualProbe()
    {
        var flash = _flash;
        if (flash is null || CallVisualProbe(flash, "tianjiProbeReady") is not { Name.LocalName: "number", Value: "1" })
        {
            SetStatus("画面探针暂不可用");
            return;
        }

        try
        {
            var snapshot = new
            {
                at = DateTimeOffset.Now,
                globals = ReadVisualProbes(flash, "tianjiProbeGlobal", VisualProbeGlobals),
                role = ReadVisualProbes(flash, "tianjiProbeRole", VisualProbeKeys),
                local = ReadVisualProbes(flash, "tianjiReadLocal", VisualProbeKeys),
                panels = ReadVisualProbes(flash, "tianjiProbeSettingsPanel", ["window", "plugin", "stage"]),
                tree = ReadVisualProbeValue(flash, "tianjiStageTree"),
                describe = ReadVisualProbes(flash, "tianjiDescribeGlobal", ["UI", "SysAPI"]),
                children = ReadVisualProbes(flash, "tianjiListChildren", ["window", "plugin"]),
                windowTree = ReadVisualProbeValue(flash, "tianjiWindowTree"),
                windowVars = ReadVisualProbeValue(flash, "tianjiWindowVars")
            };
            var log = Path.Combine(Path.GetTempPath(), "tianji_visual_probe.jsonl");
            File.AppendAllText(log, JsonSerializer.Serialize(snapshot) + Environment.NewLine);
            SetStatus("画面探针 · 已记录本次设置读数");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("画面探针 · 无法写入本地诊断文件");
        }
    }

    private static string ReadVisualProbeValue(FlashHost flash, string callback)
    {
        if (CallVisualProbe(flash, callback) is not { Name.LocalName: "string" } reply || reply.Value == "-1") return "-1";
        try
        {
            using var json = JsonDocument.Parse(reply.Value);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("v", out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "-1";
        }
        catch (JsonException) { }
        return "-1";
    }

    private static Dictionary<string, object> ReadVisualProbes(FlashHost flash, string callback, string[] keys)
    {
        var readings = new Dictionary<string, object>(keys.Length);
        foreach (var key in keys)
        {
            readings[key] = "-1";
            if (CallVisualProbe(flash, callback, key) is not { Name.LocalName: "string" } reply)
                continue;
            if (reply.Value.Length <= 3 && reply.Value.StartsWith("-", StringComparison.Ordinal))
            {
                readings[key] = "diag" + reply.Value;
                continue;
            }
            try
            {
                using var json = JsonDocument.Parse(reply.Value);
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("t", out var type) && type.ValueKind == JsonValueKind.String
                    && json.RootElement.TryGetProperty("v", out var value)
                    && (type.GetString() switch
                    {
                        "number" => value.ValueKind == JsonValueKind.Number,
                        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                        "string" or "object" => value.ValueKind == JsonValueKind.String,
                        _ => false
                    }))
                    readings[key] = new { t = type.GetString(), v = value.Clone() };
            }
            catch (JsonException) { }
        }
        return readings;
    }

    private static XElement? CallVisualProbe(FlashHost flash, string callback, string? key = null)
    {
        var args = new XElement("arguments", key is null ? null : new XElement("string", key));
        var request = new XElement("invoke", new XAttribute("name", callback), new XAttribute("returntype", "xml"), args);
        if (flash.Invoke("CallFunction", request.ToString(SaveOptions.DisableFormatting)) is not string { Length: <= 16384 } xml)
            return null;
        try { return XElement.Parse(xml); }
        catch (System.Xml.XmlException) { return null; }
    }
}
#endif
