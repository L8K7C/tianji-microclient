using System.Drawing;
using System.Windows.Forms;
using Tianji.Core.Combat;
using Tianji.Core.Net;

namespace Tianji.UI;

/// <summary>
/// 改模助手：
///   作用对象（双方全体 / 我方全体 / 对方全体）｜改模规则（标记启用、+ / ×、原编号 → 新编号、导入 / 导出、列表：原编号 / 新编号 / 备注）
///   ｜我方外观、对方外观（维持原样 / 启用更改 / 屏蔽外观）｜外观规则（宠物 + 外观、应用 / 移除、列表：宠物 / 外观）。
/// 每次改动都存 %APPDATA%\Tianji\remodel.json，并把一份**拷贝**交给 socket 线程（不和界面共用同一个列表）。
/// </summary>
internal sealed class RemodelPanel : UserControl
{
    private float _ui = 1f;
    private readonly Func<CombatCatalog?> _catalog;
    private readonly Action<string>? _status;
    private RemodelConfig _cfg;

    private readonly RadioButton _scopeBoth = new(), _scopeMine = new(), _scopeRival = new();
    private readonly CheckBox _enabled = new();
    private readonly ComboBox _from = new(), _to = new(), _lookPet = new(), _lookSkin = new();
    private readonly TextBox _note = new();
    private readonly ListView _rules = new(), _looks = new();
    private readonly RadioButton[] _mineLook = { new(), new(), new() };
    private readonly RadioButton[] _rivalLook = { new(), new(), new() };
    private bool _loading;
    private string[]? _names, _skinNames;
    private bool _filtering;

    public event Action<RemodelConfig>? Changed;

    private static Font Small => UiFont.Pt("Microsoft YaHei UI", 8.5f);
    private static Font Tiny => UiFont.Pt("Microsoft YaHei UI", 8f);

    /// <summary>外观下拉当前每一项对应的外观序号（0 = 原始外观）。</summary>
    private readonly List<int> _skinN = new();

    public RemodelPanel(RemodelConfig cfg, Func<CombatCatalog?> catalog, Action<string>? status)
    {
        _cfg = cfg;
        _catalog = catalog;
        _status = status;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = TjTheme.Pane;   // 页面底色统一 #F9F9F9
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        Bounds = TjLayout.Content;

        // ① 作用对象
        var scope = Group("作用对象", 4, 84);
        Radio(scope, _scopeBoth, "双方全体", 4, 22);
        Radio(scope, _scopeMine, "我方全体", 4, 52);
        Radio(scope, _scopeRival, "对方全体", 4, 82);
        foreach (var r in new[] { _scopeBoth, _scopeMine, _scopeRival })
            r.CheckedChanged += (_, _) => { if (!_loading && ((RadioButton)r).Checked) Commit(); };

        // ② 改模规则
        var rules = Group("改模规则", 92, 394);
        _enabled.Text = "标记启用"; _enabled.Left = 8; _enabled.Top = 18; _enabled.Width = 74; _enabled.Font = Tiny;
        _enabled.CheckedChanged += (_, _) => { if (!_loading) Commit(); };
        rules.Controls.Add(_enabled);
        PetCombo(rules, _from, 82, 17, 90, "原编号或名字");
        rules.Controls.Add(new Label { Text = "→", Left = 175, Top = 20, Width = 14, Font = Small, ForeColor = Color.FromArgb(0x55, 0x55, 0x55) });
        PetCombo(rules, _to, 191, 17, 90, "新编号或名字");
        _note.Left = 285; _note.Top = 17; _note.Width = 60; _note.Height = 22; _note.Font = Tiny;
        _note.PlaceholderText = "备注";
        rules.Controls.Add(_note);
        // 按原编号列出同一只宠的其他形态（进化链 / 同名不同模型），点了填进新编号
        Btn(rules, "形态", 350, 16, 36, ShowForms);

        List(rules, _rules, 8, 44, 302, 76, ("原编号", 98), ("新编号", 98), ("备注", 102));
        _rules.SelectedIndexChanged += (_, _) => PickRule();
        Btn(rules, "+", 316, 44, 32, AddRule);
        Btn(rules, "×", 352, 44, 32, RemoveRule);
        Btn(rules, "导入", 316, 72, 32, Import);
        Btn(rules, "导出", 352, 72, 32, Export);
        Btn(rules, "本地规则", 316, 98, 68, OpenMorphRules);

        // ③ 我方外观 / 对方外观
        var mineLook = Group("我方外观", 490, 84);
        var rivalLook = Group("对方外观", 578, 84);
        string[] lookNames = { "维持原样", "启用更改", "屏蔽外观" };
        for (int i = 0; i < 3; i++)
        {
            Radio(mineLook, _mineLook[i], lookNames[i], 8, 22 + i * 30);
            Radio(rivalLook, _rivalLook[i], lookNames[i], 8, 22 + i * 30);
            var a = _mineLook[i]; var b = _rivalLook[i];
            a.CheckedChanged += (_, _) => { if (!_loading && a.Checked) Commit(); };
            b.CheckedChanged += (_, _) => { if (!_loading && b.Checked) Commit(); };
        }

        // ④ 外观规则
        var looks = Group("外观规则", 666, 284);
        PetCombo(looks, _lookPet, 8, 17, 128, "宠物（下拉里是有皮肤的宠物，也可以输编号 / 名字）");
        _lookPet.SelectedIndexChanged += (_, _) => { if (!_filtering) FillSkins(ParsePet(_lookPet.Text), 0); };
        _lookPet.Leave += (_, _) => FillSkins(ParsePet(_lookPet.Text), CurrentSkinN());
        _lookSkin.Left = 8; _lookSkin.Top = 44; _lookSkin.Width = 128; _lookSkin.Font = Tiny;
        _lookSkin.DropDownStyle = ComboBoxStyle.DropDownList;
        _lookSkin.DropDownWidth = 160;
        looks.Controls.Add(_lookSkin);
        FillSkins(0, 0);
        Btn(looks, "应用", 8, 72, 61, ApplyLook);
        Btn(looks, "移除", 75, 72, 61, RemoveLook);
        looks.Controls.Add(new Label
        {
            Text = "背包即时，对战下场", Left = 8, Top = 102, Width = 128, Height = 16,
            Font = Tiny, ForeColor = Color.FromArgb(0x99, 0x99, 0x99),
        });
        List(looks, _looks, 142, 17, 137, 103, ("宠物", 67), ("外观", 66));
        _looks.SelectedIndexChanged += (_, _) => PickLook();

        LoadUi();
        RoundUi.Apply(this);
    }

    /// <summary>打开「本地规则（移花接木）」规则窗；本页只做入口，规则逻辑在 MorphRulesDialog。</summary>
    private void OpenMorphRules()
    {
        using var rules = new MorphRulesDialog();
        UiScaling.ApplyForm(rules, _ui);
        TjTheme.DarkForm(rules);
        rules.HandleCreated += (_, _) => AppearanceTheme.ApplyTitleBar(rules, TjTheme.Dark);
        rules.ShowDialog(FindForm());
        var set = MorphRuleSet.Load();
        var n = set.Rules.Count(r => r.Enabled);
        _status?.Invoke(n == 0 ? "本地规则：暂无启用规则" : $"本地规则：已记录 {n} 条勾选规则");
    }

    // ---------------- 构件 ----------------

    private GroupBox Group(string text, int left, int width)
    {
        var g = new GroupBox
        {
            Text = text, Left = left, Top = 2, Width = width, Height = 126,
            Font = Tiny, ForeColor = Color.FromArgb(0x44, 0x44, 0x44), BackColor = Color.Transparent,
        };
        Controls.Add(g);
        return g;
    }

    private static void Radio(Control parent, RadioButton r, string text, int x, int y)
    {
        r.Text = text; r.Left = x; r.Top = y; r.Width = 76; r.Height = 22; r.Font = Tiny;
        parent.Controls.Add(r);
    }

    private static void Btn(Control parent, string text, int x, int y, int w, Action click)
    {
        var b = new Button { Text = text, Left = x, Top = y, Width = w, Height = 24, FlatStyle = FlatStyle.System, Font = Small };
        b.Click += (_, _) => click();
        parent.Controls.Add(b);
    }

    private static void List(Control parent, ListView lv, int x, int y, int w, int h, params (string Name, int Width)[] cols)
    {
        lv.Left = x; lv.Top = y; lv.Width = w; lv.Height = h;
        lv.View = View.Details; lv.FullRowSelect = true; lv.MultiSelect = false; lv.HideSelection = false;
        lv.HeaderStyle = ColumnHeaderStyle.Nonclickable; lv.Font = Tiny; lv.BorderStyle = BorderStyle.FixedSingle;
        foreach (var (name, width) in cols) lv.Columns.Add(name, width);
        parent.Controls.Add(lv);
    }

    /// <summary>用控件自己的宽下拉框，系统联想浮窗只有编辑框宽，会截断编号。</summary>
    private void PetCombo(Control parent, ComboBox c, int x, int y, int w, string hint)
    {
        c.Left = x; c.Top = y; c.Width = w; c.Font = Tiny;
        c.DropDownStyle = ComboBoxStyle.DropDown;
        c.DropDownWidth = 220;
        c.MaxDropDownItems = 8;
        c.Enter += (_, _) => FillNames(c, false);
        c.DropDown += (_, _) => { if (!_filtering) FillNames(c, false); };
        c.TextUpdate += (_, _) => { if (!_filtering) FillNames(c, true); };
        ClientToolTips.Attach(new ToolTip()).SetToolTip(c, hint);
        parent.Controls.Add(c);
    }

    private void FillNames(ComboBox c, bool typing)
    {
        var cat = _catalog();
        if (cat is null) return;
        _names ??= RemodelCatalog.NormalPets(cat.AllSpirits).Select(s => PetLabel(s.Id, s.Name.Trim())).ToArray();
        _skinNames ??= RemodelCatalog.PetsWithSkins.Where(RemodelCatalog.NormalId).OrderBy(id => id)
            .DistinctBy(id => cat.Spirit(id)?.Name?.Trim() is { Length: > 0 } name ? name : id.ToString())
            .Select(NameOf).OrderBy(x => x, StringComparer.CurrentCulture).ToArray();
        string text = c.Text, query = text.Trim();
        int caret = c.SelectionStart, length = c.SelectionLength;
        var all = c == _lookPet ? _skinNames : _names;
        var items = typing && query.Length > 0
            ? all.Where(label => label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray() : all;
        _filtering = true;
        try
        {
            if (typing || c.Items.Count != all.Length)
            {
                c.BeginUpdate();
                try { c.Items.Clear(); c.Items.AddRange(items); }
                finally { c.EndUpdate(); }
            }
            if (typing) c.DroppedDown = items.Length > 0;
            if (c.Text != text) c.Text = text;
            c.Select(caret, length);
        }
        finally { _filtering = false; }
    }

    private static string PetLabel(uint id, string? name) => string.IsNullOrEmpty(name) ? id.ToString() : $"{name} #{id}";

    private string NameOf(uint id) => PetLabel(id, _catalog()?.Spirit(id)?.Name);

    /// <summary>"诺格佩勒 #3044" / "3044" / "诺格佩勒" → 编号；认不出返回 0。</summary>
    private uint ParsePet(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return 0;
        int hash = text.LastIndexOf('#');
        if (hash >= 0 && uint.TryParse(text[(hash + 1)..].Trim(), out var tagged)) return tagged;
        if (uint.TryParse(text, out var raw)) return raw;
        var cat = _catalog();
        if (cat is null) return 0;
        var hit = cat.AllSpirits.Where(s => RemodelCatalog.NormalId(s.Id) && s.Name?.Trim() == text).OrderBy(s => s.Id).FirstOrDefault();
        return hit?.Id ?? 0;
    }

    // ---------------- 数据 ↔ 界面 ----------------

    private void LoadUi()
    {
        _loading = true;
        try
        {
            _scopeBoth.Checked = _cfg.Scope == RemodelScope.Both;
            _scopeMine.Checked = _cfg.Scope == RemodelScope.Mine;
            _scopeRival.Checked = _cfg.Scope == RemodelScope.Rival;
            _enabled.Checked = _cfg.Enabled;
            for (int i = 0; i < 3; i++)
            {
                _mineLook[i].Checked = (int)_cfg.MineLook == i;
                _rivalLook[i].Checked = (int)_cfg.RivalLook == i;
            }
            RefreshLists();
        }
        finally { _loading = false; }
    }

    private void RefreshLists()
    {
        _rules.BeginUpdate();
        _rules.Items.Clear();
        foreach (var r in _cfg.Rules)
            _rules.Items.Add(new ListViewItem(new[] { NameOf(r.From), NameOf(r.To), r.Note }));
        _rules.EndUpdate();

        _looks.BeginUpdate();
        _looks.Items.Clear();
        foreach (var l in _cfg.Looks)
            _looks.Items.Add(new ListViewItem(new[] { NameOf(l.Pet), RemodelCatalog.SkinLabel(l.Pet, l.Skin) }));
        _looks.EndUpdate();
    }

    /// <summary>
    /// 外观下拉：原始外观 + 这只宠在游戏配置里的皮肤（「祝卦·乾镜双凤」这种名字）。
    /// 配置里没收录的宠（新宠 / 配置旧了）退回「外观 1 ~ 8」，和以前一样能用序号试。
    /// </summary>
    private void FillSkins(uint pet, int select)
    {
        _lookSkin.BeginUpdate();
        _lookSkin.Items.Clear();
        _skinN.Clear();
        _lookSkin.Items.Add("原始外观");
        _skinN.Add(0);
        var skins = pet == 0 ? Array.Empty<RemodelCatalog.Skin>() : RemodelCatalog.SkinsOf(pet);
        if (skins.Length > 0)
            foreach (var sk in skins) { _lookSkin.Items.Add(sk.Name); _skinN.Add(sk.N); }
        else if (pet != 0)
            for (int n = 1; n <= 8; n++) { _lookSkin.Items.Add("外观 " + n); _skinN.Add(n); }
        _lookSkin.EndUpdate();
        int i = _skinN.IndexOf(select);
        if (i < 0 && select > 0) { _lookSkin.Items.Add("外观 " + select); _skinN.Add(select); i = _skinN.Count - 1; }
        _lookSkin.SelectedIndex = Math.Max(0, i);
    }

    private int CurrentSkinN() =>
        _lookSkin.SelectedIndex >= 0 && _lookSkin.SelectedIndex < _skinN.Count ? _skinN[_lookSkin.SelectedIndex] : 0;

    /// <summary>「形态」：原编号这只宠的其他形态，点一个填进新编号。</summary>
    private void ShowForms()
    {
        uint from = ParsePet(_from.Text);
        if (from == 0) { _status?.Invoke("改模助手：先在原编号里选一只宠，再点「形态」"); return; }
        var forms = RemodelCatalog.FormsOf(from).Where(RemodelCatalog.NormalId).Distinct().ToArray();
        if (forms.Length == 0) { _status?.Invoke($"改模助手：{NameOf(from)} 没有别的形态（游戏配置里没找到同系列的其他模型）"); return; }
        var menu = new ThemedContextMenuStrip { Font = Tiny, ShowImageMargin = false };
        foreach (var id in forms)
        {
            var target = id;
            menu.Items.Add(NameOf(target), null, (_, _) =>
            {
                _to.Text = NameOf(target);
                _status?.Invoke($"改模助手：新编号 = {NameOf(target)}（点「+」加成规则）");
            });
        }
        menu.Show(_to, new Point(0, _to.Height));
    }

    /// <summary>界面 → 配置 → 落盘 → 交一份拷贝给 socket 线程。</summary>
    private bool Commit()
    {
        _cfg.Scope = _scopeMine.Checked ? RemodelScope.Mine : _scopeRival.Checked ? RemodelScope.Rival : RemodelScope.Both;
        _cfg.Enabled = _enabled.Checked;
        _cfg.MineLook = (RemodelLook)Math.Max(0, Array.FindIndex(_mineLook, r => r.Checked));
        _cfg.RivalLook = (RemodelLook)Math.Max(0, Array.FindIndex(_rivalLook, r => r.Checked));
        bool saved = _cfg.TrySave();
        Changed?.Invoke(RemodelConfig.FromJson(_cfg.ToJson()));
        if (!saved) _status?.Invoke("本地规则保存失败。");
        return saved;
    }

    private void PickRule()
    {
        if (_rules.SelectedIndices.Count == 0) return;
        int i = _rules.SelectedIndices[0];
        if (i < 0 || i >= _cfg.Rules.Count) return;
        var r = _cfg.Rules[i];
        _from.Text = NameOf(r.From);
        _to.Text = NameOf(r.To);
        _note.Text = r.Note;
    }

    private void PickLook()
    {
        if (_looks.SelectedIndices.Count == 0) return;
        int i = _looks.SelectedIndices[0];
        if (i < 0 || i >= _cfg.Looks.Count) return;
        _lookPet.Text = NameOf(_cfg.Looks[i].Pet);
        FillSkins(_cfg.Looks[i].Pet, _cfg.Looks[i].Skin);
    }

    /// <summary>「+」：同一个原编号再加一次 = 改成新的目标（不重复加行）。</summary>
    private void AddRule()
    {
        uint from = ParsePet(_from.Text), to = ParsePet(_to.Text);
        if (from == 0 || to == 0) { _status?.Invoke("改模助手：原编号 / 新编号没认出来（填编号，或从下拉里选名字）"); return; }
        if (from == to) { _status?.Invoke("改模助手：原编号和新编号一样，不用加"); return; }
        var exist = _cfg.Rules.FirstOrDefault(r => r.From == from);
        if (exist is null) _cfg.Rules.Add(new RemodelRule { From = from, To = to, Note = _note.Text.Trim() });
        else { exist.To = to; exist.Note = _note.Text.Trim(); }
        if (!_enabled.Checked) { _loading = true; _enabled.Checked = true; _loading = false; }
        RefreshLists();
        if (Commit()) _status?.Invoke($"改模助手：{NameOf(from)} → {NameOf(to)}（仅保存本地规则）");
    }

    private void RemoveRule()
    {
        if (_rules.SelectedIndices.Count == 0) return;
        int i = _rules.SelectedIndices[0];
        if (i < 0 || i >= _cfg.Rules.Count) return;
        _cfg.Rules.RemoveAt(i);
        RefreshLists();
        Commit();
    }

    private void ApplyLook()
    {
        uint pet = ParsePet(_lookPet.Text);
        if (pet == 0) { _status?.Invoke("改模助手：外观规则的宠物没认出来"); return; }
        int skin = CurrentSkinN();
        var exist = _cfg.Looks.FirstOrDefault(l => l.Pet == pet);
        if (exist is null) _cfg.Looks.Add(new RemodelLookRule { Pet = pet, Skin = skin });
        else exist.Skin = skin;
        RefreshLists();
        if (Commit()) _status?.Invoke($"改模助手：{NameOf(pet)} 外观 → {RemodelCatalog.SkinLabel(pet, skin)}（仅保存本地规则）");
    }

    private void RemoveLook()
    {
        if (_looks.SelectedIndices.Count == 0) return;
        int i = _looks.SelectedIndices[0];
        if (i < 0 || i >= _cfg.Looks.Count) return;
        _cfg.Looks.RemoveAt(i);
        RefreshLists();
        Commit();
    }

    private void Import()
    {
        using var dlg = new OpenFileDialog { Filter = "改模规则 (*.json)|*.json|所有文件|*.*", Title = "导入改模规则" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            _cfg = RemodelConfig.FromJson(File.ReadAllText(dlg.FileName));
            LoadUi();
            if (Commit()) _status?.Invoke($"改模助手：已导入 {_cfg.Rules.Count} 条改模规则、{_cfg.Looks.Count} 条外观规则");
        }
        catch (Exception ex)
        {
            _status?.Invoke("改模助手：导入失败 —— " + ex.Message);
        }
    }

    private void Export()
    {
        using var dlg = new SaveFileDialog { Filter = "改模规则 (*.json)|*.json", FileName = "remodel.json", Title = "导出改模规则" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, _cfg.ToJson());
            _status?.Invoke("改模助手：已导出 " + dlg.FileName);
        }
        catch (Exception ex)
        {
            _status?.Invoke("改模助手：导出失败 —— " + ex.Message);
        }
    }

    public void SetUiScale(float scale)
    {
        _ui = UiScaling.ControlScale(scale);
        UiScaling.Apply(this, _ui);
        Invalidate();
    }
}
