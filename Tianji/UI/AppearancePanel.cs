using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tianji.Core;

namespace Tianji.UI;

/// <summary>
/// 外观的运行时状态：把配置里的色彩 / 国风底蕴 / 高差 / 深色标题栏 推到 TjTheme 和各窗口。
/// 字体与字号在 <see cref="UiFont"/> 启动时读取。整窗比例由主窗口即时应用。
/// </summary>
internal static class AppearanceTheme
{
    // 默认配色（TjTheme 原值）：重置外观 / 关国风时回到这里
    private static readonly Color DefBg = Color.FromArgb(0xF0, 0xF0, 0xF0);
    private static readonly Color DefPane = Color.FromArgb(0xF9, 0xF9, 0xF9);
    private static readonly Color DefCard = Color.FromArgb(0xF8, 0xF8, 0xF8);
    private static readonly Color DefCardHover = Color.FromArgb(0xE8, 0xF0, 0xFF);
    public static readonly Color DefMilk = Color.FromArgb(0x00, 0x00, 0xFF);


    public static Color DefaultCard(AppConfig c) => WinterSkin.FrostScroll ? WinterSkin.InkPanel : DefCard;
    public static Color DefaultCardHover(AppConfig c) => WinterSkin.FrostScroll ? WinterSkin.InkSelected : DefCardHover;
    public static Color DefaultCardActive(AppConfig c) => WinterSkin.FrostScroll ? WinterSkin.InkSelected
        : c.ThemeDark ? Color.FromArgb(0x33, 0x2E, 0x1F) : Color.FromArgb(0xFF, 0xF8, 0xDC);

    public static Color Parse(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var h = hex.Trim().TrimStart('#');
            if (h.Length != 6) return fallback;
            return Color.FromArgb(Convert.ToInt32(h[..2], 16), Convert.ToInt32(h.Substring(2, 2), 16), Convert.ToInt32(h.Substring(4, 2), 16));
        }
        catch { return fallback; }
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>
    /// 只改显示文字；逻辑里一律还用原名（SwitchTab / Activate 按原名分发），别把这里的名字写回 TjLayout。
    /// </summary>
    public static bool Guofeng;

    private static readonly Dictionary<string, string> GuofengNames = new(StringComparer.Ordinal)
    {
        ["基础设置"] = "乾坤定序",   // 定下根本规矩
        ["计数助手"] = "洞若观火",   // 对面每只宠的技能 / PP / 血量看得一清二楚
        ["对战助手"] = "排兵布阵",
        ["宠物助手"] = "驭灵万象",   // 阵容 / 天赋 / 亲密度
        ["改模助手"] = "千面化形",
        ["娱乐助手"] = "游心物外",
        ["查询助手"] = "按图索骥",
        ["回放助手"] = "温故知新",
        ["外观助手"] = "锦绣华章",
        ["折叠顶栏"] = "藏锋守拙",
        ["联系对方"] = "尺素传音",
        ["加入社群"] = "高朋满座",
        ["收起拓展"] = "化繁为简",
    };

    /// <summary>界面上显示的名字：国风开着且有雅称就换，否则原样。</summary>
    public static string Display(string text) =>
        Guofeng && GuofengNames.TryGetValue(text, out var n) ? n : text;

    /// <summary>把配置推到 TjTheme（颜色、高差）。调用方负责重画。</summary>
    public static void Apply(AppConfig c, string? configDir = null)
    {
        Guofeng = c.ThemeGuofeng;
        TjTheme.Dark = c.ThemeDark;
        WinterSkin.Apply(c.ThemeArtworkId, configDir);
        LiquidGlassTheme.Apply(c.ClientUiTheme, c.ClientUiCardWorkspace);
        WinterSkin.ChromeStyle = LiquidGlassTheme.Active ? "" : c.ThemeChromeStyle;
        TjTheme.Bg = DefBg;
        TjTheme.Pane = DefPane;
        TjTheme.Card = LiquidGlassTheme.Active ? LiquidGlassTheme.Card : Parse(c.ColorCard, DefaultCard(c));
        TjTheme.CardHover = LiquidGlassTheme.Active ? LiquidGlassTheme.Selected : DefaultCardHover(c);
        TjTheme.CardActive = Parse(c.EffectiveCardActiveColor, DefaultCardActive(c));
        TjTheme.MilkName = Parse(c.ColorMilkName, DefMilk);
        TjTheme.TextDy = Math.Clamp(c.UiTextOffset, -6, 6);
    }

    /// <summary>工具栏项是否显示（按钮名；「开启静音」对应「静音设置」）。</summary>
    public static bool ToolVisible(AppConfig c, string toolText)
    {
        var key = ToolKey(toolText);
        if (key is null) return true;
        foreach (var part in (c.ToolbarHidden ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (part == key) return false;
        return true;
    }

    /// <summary>工具栏按钮名 → 外观助手里的勾选项名；不归外观助手管的返回 null。</summary>
    public static string? ToolKey(string toolText) => toolText switch
    {
        "刷新重登" => "刷新重登",
        "更换房间" => "更换房间",
        "修复白屏" => "修复白屏",
        "清除卡圈" => "清除卡圈",
        "清理缓存" => "清理缓存",
        "优化内存" => "优化内存",
        "开启静音" or "关闭静音" or "静音设置" => "静音设置",
        _ => null,
    };

    public static void SetToolVisible(AppConfig c, string key, bool visible)
    {
        var set = new List<string>((c.ToolbarHidden ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        set.Remove(key);
        if (!visible) set.Add(key);
        c.ToolbarHidden = string.Join(",", set);
    }

    // ---- 深色适配：Windows 10 1809+ / 11 的深色标题栏（DWMWA_USE_IMMERSIVE_DARK_MODE = 20，老版本 19） ----
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void ApplyTitleBar(Form f, bool dark)
    {
        try
        {
            if (!f.IsHandleCreated) return;
            int v = dark ? 1 : 0;
            if (DwmSetWindowAttribute(f.Handle, 20, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(f.Handle, 19, ref v, sizeof(int));
        }
        catch { }
    }

    public static void ApplyTitleBars(bool dark)
    {
        foreach (Form f in Application.OpenForms) ApplyTitleBar(f, dark);
    }

    // ---- 皮肤包：外观相关配置导出 / 导入（.tjskin = JSON） ----
    private sealed class Skin
    {
        [JsonPropertyName("UiFontFamily")] public string UiFontFamily { get; set; } = "";
        [JsonPropertyName("UiFontSize")] public float UiFontSize { get; set; } = 9f;
        [JsonPropertyName("UiFontScale")] public int UiFontScale { get; set; } = 100;
        [JsonPropertyName("UiTextOffset")] public int UiTextOffset { get; set; }
        [JsonPropertyName("ColorCard")] public string ColorCard { get; set; } = "";
        [JsonPropertyName("ColorCardHover")] public string ColorCardHover { get; set; } = "";
        [JsonPropertyName("ColorCardActive")] public string? ColorCardActive { get; set; }
        [JsonPropertyName("ColorMilkName")] public string ColorMilkName { get; set; } = "";
        [JsonPropertyName("ToolbarHidden")] public string? ToolbarHidden { get; set; }
        [JsonPropertyName("ThemeGuofeng")] public bool ThemeGuofeng { get; set; }
        [JsonPropertyName("ThemeDark")] public bool ThemeDark { get; set; }
        [JsonPropertyName("ThemeStyle")] public string? ThemeStyle { get; set; }
        [JsonPropertyName("ChromeStyle")] public string? ChromeStyle { get; set; }
        [JsonPropertyName("BattleArtwork")] public string? BattleArtwork { get; set; }
    }

    public static string Export(AppConfig c, string? configDir = null)
    {
        if (c.ClientUiTheme is { } ui && ui.IsValid()) return ClientUiSkinPackage.Export(ui, c.ClientUiCardWorkspace);
        var artwork = WinterSkin.ReadArtwork(c.ThemeArtworkId, configDir);
        return JsonSerializer.Serialize(new Skin
        {
            UiFontFamily = c.UiFontFamily, UiFontSize = c.UiFontSize, UiFontScale = c.UiFontScale, UiTextOffset = c.UiTextOffset,
            ColorCard = c.ColorCard, ColorCardHover = c.ColorCardHover, ColorCardActive = c.EffectiveCardActiveColor, ColorMilkName = c.ColorMilkName,
            ToolbarHidden = c.ToolbarHidden, ThemeGuofeng = c.ThemeGuofeng, ThemeDark = c.ThemeDark,
            ThemeStyle = artwork is null ? null : WinterSkin.Style,
            ChromeStyle = artwork is not null && c.ThemeChromeStyle == WinterSkin.FrostScrollStyle
                ? c.ThemeChromeStyle : null,
            BattleArtwork = artwork is null ? null : Convert.ToBase64String(artwork),
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
    }

    public static bool Import(AppConfig c, string json, string? configDir = null)
    {
        try
        {
            if (ClientUiSkinPackage.IsPackage(json)) return ClientUiSkinPackage.TryApply(c, json);
            using var legacy = JsonDocument.Parse(json);
            if (legacy.RootElement.ValueKind != JsonValueKind.Object || !legacy.RootElement.EnumerateObject().Any(p =>
                p.Name is "UiFontFamily" or "UiFontSize" or "UiFontScale" or "UiTextOffset" or "ColorCard" or "ColorCardHover" or "ColorCardActive"
                    or "ColorMilkName" or "ToolbarHidden" or "ThemeGuofeng" or "ThemeDark" or "ThemeStyle" or "ChromeStyle" or "BattleArtwork")) return false;
            var s = JsonSerializer.Deserialize<Skin>(json);
            if (s is null) return false;
            string artworkId = "";
            if (s.ChromeStyle is not (null or WinterSkin.FrostScrollStyle)) return false;
            if (s.ThemeStyle is not null || s.BattleArtwork is not null || s.ChromeStyle is not null)
            {
                if (s.ThemeStyle != WinterSkin.Style || !WinterSkin.TryImportArtwork(s.BattleArtwork, out artworkId, configDir))
                    return false;
            }
            c.UiFontFamily = s.UiFontFamily ?? "";
            c.UiFontSize = s.UiFontSize <= 0 ? 9f : Math.Clamp(s.UiFontSize, 6f, 16f);
            c.UiFontScale = Math.Clamp(s.UiFontScale, 80, 130);
            c.UiTextOffset = Math.Clamp(s.UiTextOffset, -6, 6);
            c.ColorCard = s.ColorCard ?? "";
            c.ColorCardHover = s.ColorCardHover ?? "";
            c.ColorCardActive = s.ColorCardActive ?? s.ColorCardHover ?? "";
            c.ColorMilkName = s.ColorMilkName ?? "";
            if (s.ToolbarHidden is not null) c.ToolbarHidden = s.ToolbarHidden;
            c.ThemeGuofeng = s.ThemeGuofeng;
            c.ThemeDark = s.ThemeDark;
            c.ThemeArtworkId = artworkId;
            c.ThemeChromeStyle = s.ChromeStyle ?? "";
            c.ClientUiTheme = null;
            c.ClientUiCardWorkspace = false;
            return true;
        }
        catch { return false; }
    }

    public static void Reset(AppConfig c)
    {
        // 纯界面包的还原只撤包，保留玩家原有字体、配色和游戏图片设置。
        if (c.ClientUiTheme is not null) { c.ClientUiTheme = null; c.ClientUiCardWorkspace = false; return; }
        c.UiFontFamily = "";
        c.UiFontFile = "";
        c.UiFontSize = 9f;
        c.UiFontScale = 100;
        c.WindowScalePercent = 100;
        c.UiTextOffset = 0;
        c.ColorCard = c.ColorCardHover = c.ColorMilkName = "";
        c.ColorCardActive = "";
        c.ToolbarHidden = "修复白屏";
        c.ThemeGuofeng = false;
        c.ThemeDark = false;
        c.ThemeArtworkId = "";
        c.ThemeChromeStyle = "";
    }
}

/// <summary>
/// 外观助手页：应用字体 / 控件色彩 / 工具栏项 / 全局设置。
/// 控件全部复用基础设置那套自绘控件（TjCheck / TjSpin / TjCombo / TjButton），外观一致。
/// </summary>
internal sealed class AppearancePanel : UserControl
{
    private const int Row1 = 30;   // 和基础设置页同一套行距，底下留 6px
    private const int Row2 = 65;
    private const int Row3 = 100;

    private static readonly Rectangle[] Panels =
    {
        new(6, 0, 290, 127),
        new(302, 0, 166, 127),
        new(474, 0, 176, 127),
        new(656, 0, 297, 127),
    };

    private static readonly string[] Titles = { "应用字体", "控件色彩", "工具栏项", "全局设置" };

    private readonly AppConfig _cfg = Program.Config;
    private readonly Action<string>? _status;
    private float _ui = 1f;
    private readonly Font _label = UiFont.Pt(UiFont.DefaultFamily, 9f);
    private readonly Font _title = UiFont.Pt(UiFont.DefaultFamily, 9f, FontStyle.Bold);

    private TjCombo _font = null!;
    private TjSpin _size = null!;
    private readonly Dictionary<string, TjCheck> _toolChecks = new();
    private TjSpin _offset = null!, _scale = null!;
    private TjCheck _guofeng = null!, _dark = null!, _tray = null!;
    private readonly ContextMenuStrip _skinMenu = new ThemedContextMenuStrip() { ShowImageMargin = false };
    private string[] _families = Array.Empty<string>();

    /// <summary>颜色 / 高差 / 国风 / 工具栏项改了：主窗重画 + 工具栏重排。</summary>
    public event Action? Changed;
    public event Action? WindowScaleChanged;
    public event Action<bool>? DarkModeChanged;

    /// <summary>托盘图标开关。</summary>
    public event Action<bool>? TrayChanged;

    /// <summary>界面样式：true = 紧凑。</summary>
    public event Action<bool>? CompactChanged;

    /// <summary>打开内置使用说明。</summary>
    public event Action? HelpClicked;
    public Func<bool>? HasBattleArtworkBridge { get; init; }
    private TjCheck? _compact;
    private bool _syncingCompact;

    /// <summary>别处（紧凑界面的「经典界面」按钮）切了样式：勾选跟着变，不再触发事件。</summary>
    public void SyncCompact(bool on)
    {
        if (_compact is null || _compact.Checked == on) return;
        _syncingCompact = true;
        try { _compact.Checked = on; } finally { _syncingCompact = false; }
    }

    public AppearancePanel(Action<string>? status = null)
    {
        _status = status;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = TjTheme.Pane;
        ForeColor = Color.FromArgb(0x33, 0x33, 0x33);
        Font = _label;
        Build();
    }

    public void SetUiScale(float scale)
    {
        _ui = UiScaling.ControlScale(scale);
        UiScaling.Apply(this, _ui);
        Invalidate();
    }

    private bool Save(bool notify = true)
    {
        bool saved = _cfg.TrySave();
        if (notify) Changed?.Invoke();
        return saved;
    }

    /// <summary>字体下拉：只列中文字体（几百个西文字体塞进菜单没法选），当前字体排第一。</summary>
    private static string[] ChineseFamilies()
    {
        var list = new List<string>();
        try
        {
            using var fonts = new InstalledFontCollection();
            foreach (var f in fonts.Families)
            {
                var n = f.Name;
                if (n.StartsWith('@')) continue;
                bool cjk = n.Any(ch => ch >= 0x2E80) || n.Contains("YaHei") || n.Contains("JhengHei")
                           || n.StartsWith("Sim") || n.StartsWith("NSim") || n.Contains("DengXian") || n.Contains("KaiTi")
                           || n.Contains("FangSong") || n.Contains("Source Han") || n.Contains("Noto Sans SC")
                           || n.Contains("Noto Sans CJK") || n.Contains("HarmonyOS") || n.Contains("MiSans");
                if (cjk) list.Add(n);
            }
        }
        catch { }
        if (!list.Contains(UiFont.DefaultFamily)) list.Insert(0, UiFont.DefaultFamily);
        list.Sort(StringComparer.CurrentCulture);
        list.Remove(UiFont.DefaultFamily);
        list.Insert(0, UiFont.DefaultFamily);
        return list.Take(60).ToArray();
    }

    private void Build()
    {
        // ---------------- 应用字体 ----------------
        _families = ChineseFamilies();
        var cur = string.IsNullOrWhiteSpace(_cfg.UiFontFamily) ? UiFont.DefaultFamily : _cfg.UiFontFamily;
        int sel = Array.IndexOf(_families, cur);
        if (sel < 0 && !string.IsNullOrWhiteSpace(_cfg.UiFontFamily))
        {
            _families = new[] { _cfg.UiFontFamily }.Concat(_families).ToArray();
            sel = 0;
        }
        _font = Combo(52, Row1, 236, _families, Math.Max(0, sel));

        _size = Spin(52, Row2, 60, 6, 16, 1, (decimal)(_cfg.UiFontSize <= 0 ? 9f : _cfg.UiFontSize), 0, "", "", v => { });
        var apply = Button("设置", 120, Row2, 80);
        apply.Click += (_, _) =>
        {
            _cfg.UiFontFamily = _font.SelectedIndex == 0 ? "" : _families[_font.SelectedIndex];
            _cfg.UiFontFile = "";
            _cfg.UiFontSize = (float)_size.Value;
            Save(false);
            _status?.Invoke($"外观助手：字体已设为「{(_cfg.UiFontFamily.Length == 0 ? UiFont.DefaultFamily : _cfg.UiFontFamily)}」{_cfg.UiFontSize:0} 号，重启天机后生效");
        };
        var restore = Button("还原", 208, Row2, 80);
        restore.Click += (_, _) =>
        {
            _cfg.UiFontFamily = "";
            _cfg.UiFontFile = "";
            _cfg.UiFontSize = 9f;
            _font.SelectedIndex = 0;
            _size.Value = 9;
            Save(false);
            _status?.Invoke("外观助手：字体已还原为 Microsoft YaHei UI 9 号，重启天机后生效");
        };

        var advanced = Button("高级选项", 13, Row3, 134);
        advanced.Click += (_, _) => PickFontDialog();
        var local = Button("本地载入", 154, Row3, 134);
        local.Click += (_, _) => LoadLocalFont();

        // ---------------- 控件色彩 ----------------
        ColorRow("宠物信息", Row1, () => TjTheme.Card, c => _cfg.ColorCard = AppearanceTheme.Hex(c));
        ColorRow("当前宠物", Row2, () => TjTheme.CardActive, c => _cfg.ColorCardActive = AppearanceTheme.Hex(c));
        ColorRow("高亮名称", Row3, () => TjTheme.MilkName, c => _cfg.ColorMilkName = AppearanceTheme.Hex(c));

        // ---------------- 工具栏项 ----------------
        string[] tools = { "刷新重登", "更换房间", "修复白屏", "清除卡圈", "清理缓存", "优化内存", "静音设置" };
        for (int i = 0; i < tools.Length; i++)
        {
            var key = tools[i];
            int x = i % 2 == 0 ? 482 : 566;
            int y = 24 + i / 2 * 25;
            _toolChecks[key] = Check(key, x, y, 80, AppearanceTheme.ToolVisible(_cfg, key), v =>
            {
                AppearanceTheme.SetToolVisible(_cfg, key, v);
                Save();
            });
        }

        // ---------------- 全局设置 ----------------
        var help = Button("使用说明", 856, 3, 90);
        help.Click += (_, _) => HelpClicked?.Invoke();
        _offset = Spin(700, Row1, 58, -6, 6, 1, _cfg.UiTextOffset, 0, "", "", v =>
        {
            _cfg.UiTextOffset = (int)v;
            Save();
        });
        _scale = Spin(700, Row2, 58, 75, 200, 25, _cfg.WindowScalePercent, 0, "", "%", v =>
        {
            _cfg.WindowScalePercent = (int)v;
            WindowScaleChanged?.Invoke();
            bool saved = Save(false);
            _status?.Invoke($"整窗比例 {(int)v}% · 点数字或 Ctrl+0 恢复 100%" + (saved ? "" : "（本次生效，保存失败）"));
        });
        _scale.AccessibleName = "整窗比例，点击数字恢复旧版窗口大小（100%）";
        _scale.TextClicked += (_, _) => ResetWindowScale();
        // 原「待定」占位换成界面样式切换（经典 / 紧凑，GameForm.Compact.cs）
        _compact = Check("紧凑界面", 663, Row3, 96, _cfg.CompactUi, v =>
        {
            if (_syncingCompact) return;
            CompactChanged?.Invoke(v);
        });

        _guofeng = Check("国风底蕴", 768, Row1, 82, _cfg.ThemeGuofeng, v =>
        {
            _cfg.ThemeGuofeng = v;
            Save();
        });
        _dark = Check("深色适配", 768, Row2, 82, _cfg.ThemeDark, v =>
        {
            // CheckedChanged 早于下一帧绘制，先让玩家看到这一次点击。
            _dark.Refresh();
            DarkModeChanged?.Invoke(v);
        });
        _tray = Check("托盘图标", 768, Row3, 82, _cfg.TrayIcon, v =>
        {
            _cfg.TrayIcon = v;
            Save(false);
            TrayChanged?.Invoke(v);
        });

        var skins = Button("皮肤包 ▾", 856, Row1, 90);
        skins.AccessibleName = "皮肤包：导入、导出和一键还原";
        _skinMenu.Items.Add("导入皮肤包…", null, (_, _) => ImportSkin());
        _skinMenu.Items.Add("导出皮肤包…", null, (_, _) => ExportSkin());
        _skinMenu.Items.Add("一键还原", null, (_, _) => ResetAll());
        skins.Click += (_, _) =>
        {
            _skinMenu.Font = skins.Font;
            _skinMenu.Show(skins, new Point(skins.Width, 0), ToolStripDropDownDirection.AboveLeft);
        };
    }

    private readonly Dictionary<string, Rectangle> _swatches = new();

    private void ColorRow(string label, int y, Func<Color> get, Action<Color> set)
    {
        _swatches[label] = new Rectangle(374, y + 1, 30, 20);
        var b = Button("更改", 410, y, 52);
        b.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { Color = get(), FullOpen = true, AnyColor = true };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            set(dlg.Color);
            AppearanceTheme.Apply(_cfg);
            Save();
            Invalidate();
        };
    }

    private void PickFontDialog()
    {
        try
        {
            using var cur = new Font(UiFont.CurrentFamily, Math.Clamp(_cfg.UiFontSize <= 0 ? 9f : _cfg.UiFontSize, 6f, 16f));
            using var dlg = new FontDialog { Font = cur, ShowEffects = false, AllowVerticalFonts = false, MinSize = 6, MaxSize = 16, FontMustExist = true };
            if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
            _cfg.UiFontFamily = dlg.Font.Name == UiFont.DefaultFamily ? "" : dlg.Font.Name;
            _cfg.UiFontFile = "";
            _cfg.UiFontSize = (float)Math.Round(dlg.Font.SizeInPoints);
            Save(false);
            _size.Value = (decimal)Math.Clamp(_cfg.UiFontSize, 6f, 16f);
            _status?.Invoke($"外观助手：字体已设为「{dlg.Font.Name}」{_cfg.UiFontSize:0} 号，重启天机后生效");
        }
        catch (Exception ex) { _status?.Invoke("外观助手：字体设置失败（" + ex.Message + "）"); }
    }

    /// <summary>本地载入：选一个 .ttf/.otf/.ttc，复制到 %APPDATA%\Tianji\fonts，下次启动用它（不装进系统）。</summary>
    private void LoadLocalFont()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "选择字体文件",
            Filter = "字体文件 (*.ttf;*.otf;*.ttc)|*.ttf;*.otf;*.ttc|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            using (var pfc = new PrivateFontCollection())
            {
                pfc.AddFontFile(dlg.FileName);
                if (pfc.Families.Length == 0) throw new InvalidDataException("文件里没有可用字体");
            }
            var dir = Path.Combine(AppConfig.OwnDir, "fonts");
            Directory.CreateDirectory(dir);
            var dst = Path.Combine(dir, Path.GetFileName(dlg.FileName));
            if (!string.Equals(Path.GetFullPath(dst), Path.GetFullPath(dlg.FileName), StringComparison.OrdinalIgnoreCase))
                File.Copy(dlg.FileName, dst, true);
            _cfg.UiFontFile = dst;
            Save(false);
            _status?.Invoke("外观助手：已载入本地字体「" + Path.GetFileName(dst) + "」，重启天机后生效（还原可改回）");
        }
        catch (Exception ex) { _status?.Invoke("外观助手：字体文件载入失败（" + ex.Message + "）"); }
    }

    private void ExportSkin()
    {
        using var dlg = new SaveFileDialog { Title = "导出皮肤包", Filter = "天机皮肤包 (*.tjskin)|*.tjskin", FileName = "天机外观.tjskin" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, AppearanceTheme.Export(_cfg));
            _status?.Invoke("外观助手：皮肤包已导出到 " + dlg.FileName);
        }
        catch (Exception ex) { _status?.Invoke("外观助手：导出失败（" + ex.Message + "）"); }
    }

    private void ImportSkin()
    {
        using var dlg = new OpenFileDialog { Title = "导入皮肤包", Filter = "天机皮肤包 (*.tjskin)|*.tjskin|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
        try
        {
            if (new FileInfo(dlg.FileName).Length > WinterSkin.MaxSkinFileBytes ||
                !AppearanceTheme.Import(_cfg, File.ReadAllText(dlg.FileName)))
            {
                _status?.Invoke("外观助手：这个文件不是天机皮肤包");
                return;
            }
            SyncControls();
            AppearanceTheme.Apply(_cfg);
            AppearanceTheme.ApplyTitleBars(_cfg.ThemeDark);
            bool saved = Save();
            string message = _cfg.ClientUiTheme is { } ui ? "界面皮肤「" + ui.Name + "」已应用"
                : string.IsNullOrEmpty(_cfg.ThemeArtworkId)
                ? "皮肤包已应用，字体重启后生效"
                : (_cfg.ThemeChromeStyle == WinterSkin.FrostScrollStyle ? "霜华卷" : "冬季皮肤") + "已应用"
                    + (HasBattleArtworkBridge?.Invoke() == false ? "，当前游戏未接入战斗背景" : "，战斗背景在对局中加载");
            _status?.Invoke("外观助手：" + message + (saved ? "" : "（设置写入失败，本次运行有效）"));
        }
        catch (Exception ex) { _status?.Invoke("外观助手：加载失败（" + ex.Message + "）"); }
    }

    private void ResetAll()
    {
        bool uiOnly = _cfg.ClientUiTheme is not null;
        if (ClientMessageBox.Show(FindForm(), _cfg.ClientUiTheme is not null ? "移除当前界面皮肤，恢复原有外观？" : "把字体、色彩、工具栏项、国风/深色全部恢复默认？", "天机 · 重置外观",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        AppearanceTheme.Reset(_cfg);
        SyncControls();
        AppearanceTheme.Apply(_cfg);
        AppearanceTheme.ApplyTitleBars(_cfg.ThemeDark);
        Save();
        _status?.Invoke(uiOnly ? "外观助手：已恢复原有界面外观" : "外观助手：已重置（字体重启后恢复默认）");
    }

    private bool _syncing;

    internal void ResetWindowScale()
    {
        _scale.Value = 100;
    }

    /// <summary>导入 / 重置后把控件显示同步成配置值（不重复触发保存）。</summary>
    private void SyncControls()
    {
        _syncing = true;
        try
        {
            int sel = Array.IndexOf(_families, string.IsNullOrEmpty(_cfg.UiFontFamily) ? UiFont.DefaultFamily : _cfg.UiFontFamily);
            _font.SelectedIndex = Math.Max(0, sel);
            _size.Value = (decimal)Math.Clamp(_cfg.UiFontSize <= 0 ? 9f : _cfg.UiFontSize, 6f, 16f);
            _offset.Value = Math.Clamp(_cfg.UiTextOffset, -6, 6);
            _scale.Value = _cfg.WindowScalePercent;
            _scale.Invalidate();
            _guofeng.Checked = _cfg.ThemeGuofeng;
            _dark.Checked = _cfg.ThemeDark;
            foreach (var (key, c) in _toolChecks) c.Checked = AppearanceTheme.ToolVisible(_cfg, key);
        }
        finally { _syncing = false; }
        Invalidate();
    }

    // ---------------- 控件工厂（同 BasicSettingsPanel） ----------------

    private TjCheck Check(string text, int x, int y, int w, bool value, Action<bool> set)
    {
        var c = new TjCheck { Text = text, Left = x, Top = y, Width = w, Height = 22, Checked = value, Font = _label };
        c.CheckedChanged += (_, _) => { if (!_syncing) set(c.Checked); };
        Controls.Add(c);
        return c;
    }

    private TjSpin Spin(int x, int y, int w, decimal min, decimal max, decimal step, decimal value,
        int decimals, string prefix, string suffix, Action<decimal> set)
    {
        var n = new TjSpin
        {
            Left = x, Top = y, Width = w, Height = 22, Font = _label,
            Minimum = min, Maximum = max, Increment = step, Decimals = decimals, Prefix = prefix, Suffix = suffix,
        };
        n.Value = Math.Clamp(value, min, max);
        n.ValueChanged += (_, _) => { if (!_syncing) set(n.Value); };
        Controls.Add(n);
        return n;
    }

    private TjCombo Combo(int x, int y, int w, string[] items, int selected)
    {
        var c = new TjCombo { Left = x, Top = y, Width = w, Height = 22, Font = _label, Items = items };
        c.SelectedIndex = Math.Clamp(selected, 0, Math.Max(0, items.Length - 1));
        Controls.Add(c);
        return c;
    }

    private TjButton Button(string text, int x, int y, int w)
    {
        var b = new TjButton { Text = text, Left = x, Top = y, Width = w, Height = 22, Font = _label, Cursor = Cursors.Hand };
        Controls.Add(b);
        return b;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        if (Math.Abs(_ui - 1f) >= 0.001f) g.ScaleTransform(_ui, _ui);
        try
        {
            g.Clear(TjTheme.AF(BackColor));
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Canvas(g, new Rectangle(0, 0, (int)Math.Ceiling(ClientSize.Width / _ui), (int)Math.Ceiling(ClientSize.Height / _ui)));
            g.SmoothingMode = SmoothingMode.None;
            for (int i = 0; i < Panels.Length; i++)
            {
                var p = Panels[i];
                if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, p, LiquidGlassTheme.Panel, TjTheme.CardRadius);
                BasicSettingsPanel.RoundRect(g, p, BasicSettingsPanel.PanelRadius, BasicSettingsPanel.Edge);
                DrawText(g, Titles[i], _title, new Rectangle(p.X + 4, p.Y + 2, p.Width - 8, 18));
            }
            DrawText(g, "字体:", _label, new Rectangle(13, Row1 + 3, 40, 18));
            DrawText(g, "字号:", _label, new Rectangle(13, Row2 + 3, 40, 18));
            DrawText(g, "宠物信息:", _label, new Rectangle(309, Row1 + 3, 64, 18));
            DrawText(g, "当前宠物:", _label, new Rectangle(309, Row2 + 3, 64, 18));
            DrawText(g, "高亮名称:", _label, new Rectangle(309, Row3 + 3, 64, 18));
            DrawText(g, "高差:", _label, new Rectangle(663, Row1 + 3, 36, 18));
            DrawText(g, "比例:", _label, new Rectangle(663, Row2 + 3, 36, 18));

            Swatch(g, "宠物信息", TjTheme.Card);
            Swatch(g, "当前宠物", TjTheme.CardActive);
            Swatch(g, "高亮名称", TjTheme.MilkName);
        }
        finally { g.Restore(state); }
    }

    private void Swatch(Graphics g, string key, Color c)
    {
        if (!_swatches.TryGetValue(key, out var r)) return;
        if (key == "当前宠物")
        {
            TjTheme.RoundFill(g, c, r, BasicSettingsPanel.BoxRadius, applyTheme: false);
            TjTheme.RoundEdge(g, Color.FromArgb(0x33, 0x33, 0x33), r, BasicSettingsPanel.BoxRadius);
            return;
        }
        BasicSettingsPanel.RoundRect(g, r, BasicSettingsPanel.BoxRadius, Color.FromArgb(0x33, 0x33, 0x33), c);   // 3px 圆角
    }

    private void DrawText(Graphics g, string text, Font font, Rectangle box, Color? color = null) =>
        TjTheme.DrawPanelText(g, text, font, box, color ?? Color.FromArgb(0x33, 0x33, 0x33), _ui);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _skinMenu.Dispose();
            _label.Dispose();
            _title.Dispose();
        }
        base.Dispose(disposing);
    }
}
