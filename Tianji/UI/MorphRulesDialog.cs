using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Tianji.Core.Net;

namespace Tianji.UI;

/// <summary>
/// 视觉沿用客户端现有的暖金 + 白卡片风格：金色标题条、圆角卡片、自绘按钮与列表。
/// 缩放：调用方在 Show 之前执行 UiScaling.ApplyForm(this)，本窗 AutoScaleMode=None。
/// </summary>
internal sealed class MorphRulesDialog : ClientSurfaceForm
{
    private static readonly int[] ColumnDesign = { 176, 258, 96, 218 };

    private readonly MorphRuleSet _set;
    private readonly List<MorphRule> _rules = new();
    private readonly MorphList _list;
    private readonly Label _foot = new();
    private readonly Label _empty;
    private string _rulesLoadError;

    public MorphRulesDialog()
    {
        MorphRuleSet.TryLoadForMutation(out var loadedRules, out _rulesLoadError);
        _set = loadedRules;
        _rules.AddRange(_set.Rules);

        Text = "天机 · 本地规则";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(780, 566);
        Font = TjTheme.Ui;
        BackColor = TjTheme.Pane;
        ForeColor = MorphPalette.Ink;

        Controls.Add(new MorphHeader
        {
            Bounds = new Rectangle(0, 0, 780, 74),
            Title = "本地规则",
            Subtitle = "仅供本地编辑、导入和导出，不应用到游戏",
        });

        var card = new MorphCard { Bounds = new Rectangle(16, 80, 748, 338), BackColor = TjTheme.Pane };
        _list = new MorphList { Bounds = new Rectangle(14, 12, 720, 314) };
        _list.Columns.Add("名称", ColumnDesign[0]);
        _list.Columns.Add("匹配（URL / 正则）", ColumnDesign[1]);
        _list.Columns.Add("方式", ColumnDesign[2]);
        _list.Columns.Add("目标", ColumnDesign[3]);
        _list.CheckBoxes = true;
        _list.ItemChecked += (_, e) =>
        {
            if (e.Item.Tag is MorphRule rule) rule.Enabled = e.Item.Checked;
        };
        _list.DoubleClick += (_, _) => EditSelected();
        _list.SelectedIndexChanged += (_, _) => UpdateFoot();
        _list.Resize += (_, _) => ScaleColumns();
        card.Controls.Add(_list);

        _empty = new Label
        {
            Bounds = new Rectangle(14, 150, 720, 24),
            Text = _rulesLoadError.Length == 0 ? "还没有规则 —— 点左下「新增…」添加一条，或「导入规则…」批量导入。" :
                "规则读取失败，已禁止普通保存；请检查规则文件或重新导入。",
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = MorphPalette.Sub,
            Font = UiFont.Pt("Microsoft YaHei UI", 9f),
            BackColor = MorphPalette.Card,
        };
        card.Controls.Add(_empty);

        var add = Make("新增…", MorphButtonKind.Secondary, 16, 432, 94);
        var edit = Make("编辑…", MorphButtonKind.Secondary, 118, 432, 94);
        var del = Make("删除", MorphButtonKind.Danger, 220, 432, 82);
        var save = Make("保存规则", MorphButtonKind.Primary, 618, 432, 146);
        var import = Make("导入规则…", MorphButtonKind.Ghost, 16, 474, 100);
        var export = Make("导出规则…", MorphButtonKind.Ghost, 120, 474, 100);
        var batch = Make("整只宠物…", MorphButtonKind.Secondary, 224, 474, 96);
        var folder = Make("批量目录…", MorphButtonKind.Secondary, 324, 474, 96);
        var close = Make("关闭", MorphButtonKind.Ghost, 660, 474, 104);

        add.Click += (_, _) => AddRule();
        edit.Click += (_, _) => EditSelected();
        del.Click += (_, _) => DeleteSelected();
        import.Click += (_, _) => ImportRules();
        export.Click += (_, _) => ExportRules();
        save.Click += (_, _) => SaveAll();
        batch.Click += (_, _) => AddPetBatch();
        folder.Click += (_, _) => AddFolderBatch();
        close.Click += (_, _) => Close();


        _foot.Bounds = new Rectangle(18, 536, 744, 20);
        _foot.Font = UiFont.Pt("Microsoft YaHei UI", 8f);
        _foot.ForeColor = MorphPalette.Sub;

        Controls.AddRange(new Control[] { card, add, edit, del, save, import, export, batch, folder, close, _foot });
        AcceptButton = save;
        CancelButton = close;

        RefreshList();
    }

    private MorphButton Make(string text, MorphButtonKind kind, int x, int y, int w) => new()
    {
        Text = text, Kind = kind, Bounds = new Rectangle(x, y, w, 32), Font = TjTheme.Ui,
    };

    private void ScaleColumns()
    {
        if (_list.Columns.Count != ColumnDesign.Length) return;
        var scale = Math.Max(0.6f, _list.ClientSize.Width / (float)(ColumnDesign.Sum() + 10));
        for (var i = 0; i < ColumnDesign.Length; i++)
            _list.Columns[i].Width = (int)Math.Round(ColumnDesign[i] * scale);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ScaleColumns();
        UpdateFoot();
    }

    private void UpdateFoot()
    {
        if (_foot is null) return;
        var enabled = _rules.Count(r => r.Enabled);
        var bad = _rules.Count(r => r.Enabled && r.Problem.Length != 0);
        var text = $"共 {_rules.Count} 条规则，已启用 {enabled} 条";
        if (bad > 0) text += $" · {bad} 条有问题（红字行）";
        _foot.Text = text + "　·　仅保存本地规则，不修改游戏资源。";
    }

    private void RefreshList()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var rule in _rules)
        {
            var item = new ListViewItem(new[]
            {
                string.IsNullOrWhiteSpace(rule.Name) ? "(未命名)" : rule.Name,
                rule.Match,
                rule.Mode switch { "remote" => "远程替换", "block" => "屏蔽", _ => "本地替换" },
                rule.Mode switch { "remote" => rule.RemoteUrl, "block" => "—", _ => rule.LocalPath },
            })
            {
                Tag = rule,
                Checked = rule.Enabled,
            };
            var problem = rule.Problem;
            if (problem.Length != 0) item.ToolTipText = problem;
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        ScaleColumns();
        _empty.Visible = _rules.Count == 0;
        UpdateFoot();
    }

    private MorphRule? Selected => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as MorphRule : null;

    private void AddRule()
    {
        var draft = new MorphRule { Id = "", Name = "新规则", Enabled = true, Mode = "local" };
        if (EditRule(draft))
        {
            _rules.Add(draft);
            RefreshList();
        }
    }

    private void EditSelected()
    {
        if (Selected is not { } rule) return;
        if (EditRule(rule)) RefreshList();
    }

    private void DeleteSelected()
    {
        if (Selected is not { } rule) return;
        if (ClientMessageBox.Show(this, "删除规则「" + (string.IsNullOrWhiteSpace(rule.Name) ? rule.Match : rule.Name) + "」？",
                "天机 · 本地规则", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        _rules.Remove(rule);
        RefreshList();
    }

    private bool EditRule(MorphRule rule)
    {
        using var edit = new MorphRuleEditDialog(rule);
        UiScaling.ApplyForm(edit, UiScaling.Current);
        TjTheme.DarkForm(edit);
        if (edit.ShowDialog(this) != DialogResult.OK) return false;
        edit.ApplyTo(rule);
        if (rule.Problem.Length != 0)
            ClientMessageBox.Show(this, "这条规则有问题：" + rule.Problem, "天机 · 本地规则",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return true;
    }

    private void ImportRules()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "导入规则文件（morph-rules.json）",
            Filter = "规则文件 (*.json)|*.json|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var list = System.Text.Json.JsonSerializer.Deserialize<List<MorphRule>>(File.ReadAllText(dlg.FileName));
            if (list is null) return;
            _rules.Clear();
            _rulesLoadError = "";
            _rules.AddRange(list);
            RefreshList();
            _foot.Text = $"已导入 {list.Count} 条，点「保存规则」写入。";
        }
        catch (Exception ex)
        {
            ClientMessageBox.Show(this, "导入失败：" + ex.Message, "天机 · 本地规则", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ExportRules()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "导出规则",
            Filter = "规则文件 (*.json)|*.json",
            FileName = "morph-rules.json",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(_rules,
                new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
            _foot.Text = "已导出到 " + dlg.FileName;
        }
        catch (Exception ex)
        {
            ClientMessageBox.Show(this, "导出失败：" + ex.Message, "天机 · 本地规则", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>把“为什么不生效”需要看的东西一次性收集出来，写文件并弹出来。</summary>
    private void AddFolderBatch()
    {
        using var batch = new MorphBatchFolderDialog();
        UiScaling.ApplyForm(batch, UiScaling.Current);
        TjTheme.DarkForm(batch);
        if (batch.ShowDialog(this) != DialogResult.OK || batch.Result.Count == 0) return;
        _rules.AddRange(batch.Result);
        RefreshList();
        _foot.Text = $"已加入 {batch.Result.Count} 条规则，点「保存规则」保存到本地。";
    }

    /// <summary>整只宠物：一次生成多条规则（战斗模型/形象/预览/图标）。</summary>
    private void AddPetBatch()
    {
        using var batch = new MorphPetBatchDialog();
        UiScaling.ApplyForm(batch, UiScaling.Current);
        TjTheme.DarkForm(batch);
        if (batch.ShowDialog(this) != DialogResult.OK || batch.Result.Count == 0) return;
        _rules.AddRange(batch.Result);
        RefreshList();
        _foot.Text = $"已加入 {batch.Result.Count} 条规则，点「保存规则」保存到本地。";
    }

    private void SaveAll()
    {
        if (_rulesLoadError.Length > 0)
        {
            ClientMessageBox.Show(this, "规则读取失败，未覆盖原文件：" + _rulesLoadError, "天机 · 本地规则",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Enabled = false;
        try
        {
        _set.ReplaceAll(_rules);
        if (!_set.Save())
        {
            ClientMessageBox.Show(this, "写入规则文件失败（可能是权限或文件被占用）。", "天机 · 本地规则",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        MorphRuleSet.Reload();
        RefreshList();
        _foot.Text = "已保存到本地，未修改游戏资源。";
        }
        catch (Exception ex) { _foot.Text = "保存未完成：" + ex.Message; }
        finally { Enabled = true; }
    }
}

/// <summary>本窗用的配色：暖金主色 + 中性灰，深浅色由 TjTheme.Dark 决定。</summary>
internal static class MorphPalette
{
    private static bool Dark => TjTheme.Dark;
    public static Color Ink => LiquidGlassTheme.Active ? LiquidGlassTheme.Text : Dark ? Color.FromArgb(0xEC, 0xE8, 0xE1) : Color.FromArgb(0x2B, 0x2B, 0x2B);
    public static Color Sub => LiquidGlassTheme.Active ? LiquidGlassTheme.Muted : Dark ? Color.FromArgb(0x9C, 0x96, 0x8C) : Color.FromArgb(0x8A, 0x86, 0x7E);
    public static Color Card => LiquidGlassTheme.Active ? LiquidGlassTheme.Card : Dark ? Color.FromArgb(0x25, 0x25, 0x25) : Color.White;
    public static Color CardEdge => LiquidGlassTheme.Active ? LiquidGlassTheme.Edge : Dark ? Color.FromArgb(0x3A, 0x38, 0x34) : Color.FromArgb(0xE8, 0xE3, 0xD9);
    public static Color Gold => LiquidGlassTheme.Active ? LiquidGlassTheme.Accent : Color.FromArgb(0xC2, 0x9B, 0x4E);
    public static Color GoldHot => LiquidGlassTheme.Active ? LiquidGlassTheme.Accent : Color.FromArgb(0xD4, 0xAF, 0x63);
    public static Color Ghost => LiquidGlassTheme.Active ? LiquidGlassTheme.Panel : Dark ? Color.FromArgb(0x36, 0x34, 0x30) : Color.FromArgb(0xFA, 0xF7, 0xF1);
    public static Color RowHover => LiquidGlassTheme.Active ? LiquidGlassTheme.Selected : Dark ? Color.FromArgb(0x2E, 0x2C, 0x28) : Color.FromArgb(0xFB, 0xF6, 0xEA);
    public static Color RowSelect => LiquidGlassTheme.Active ? LiquidGlassTheme.Selected : Dark ? Color.FromArgb(0x3A, 0x33, 0x24) : Color.FromArgb(0xF6, 0xEC, 0xD6);
    public static Color Danger => Color.FromArgb(0xA9, 0x3D, 0x32);
}

/// <summary>顶部标题区：金色竖条 + 标题 + 副标题。</summary>
internal sealed class MorphHeader : Panel
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";

    public MorphHeader()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(TjTheme.Pane));
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, ClientRectangle, LiquidGlassTheme.Panel, LiquidGlassTheme.Radius);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(MorphPalette.Gold))
            g.FillRectangle(brush, 18, 20, 3, 34);
        TextRenderer.DrawText(g, Title, UiFont.Pt("Microsoft YaHei UI", 13f, FontStyle.Bold),
            new Rectangle(30, 16, Width - 60, 30), MorphPalette.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, Subtitle, UiFont.Pt("Microsoft YaHei UI", 8.5f),
            new Rectangle(31, 46, Width - 60, 20), MorphPalette.Sub,
            TextFormatFlags.Left | TextFormatFlags.NoPrefix);
        using var pen = new Pen(MorphPalette.CardEdge);
        g.DrawLine(pen, 16, Height - 8, Width - 16, Height - 8);
    }
}

/// <summary>圆角白卡片。</summary>
internal sealed class MorphCard : Panel
{
    public MorphCard()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(Parent?.BackColor ?? TjTheme.Pane));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        BasicSettingsPanel.RoundRect(g, new Rectangle(0, 0, Width - 1, Height - 1), 8,
            MorphPalette.CardEdge, MorphPalette.Card);
    }
}

internal enum MorphButtonKind { Primary, Secondary, Danger, Ghost }

/// <summary>自绘按钮：主按钮金色，次按钮白底细边，危险按钮红字，幽灵按钮无边框。</summary>
internal sealed class MorphButton : Button
{
    public MorphButtonKind Kind { get; set; } = MorphButtonKind.Secondary;

    public MorphButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(TjTheme.AF(Parent?.BackColor ?? TjTheme.Pane));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var hot = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
        var down = hot && (Control.MouseButtons & MouseButtons.Left) != 0;
        var body = new Rectangle(0, 0, Width - 1, Height - 1);
        Color fill, edge, text;

        switch (Kind)
        {
            case MorphButtonKind.Primary:
                fill = hot ? MorphPalette.GoldHot : MorphPalette.Gold;
                edge = fill;
                text = Color.White;
                break;
            case MorphButtonKind.Danger:
                fill = hot ? MorphPalette.RowHover : Color.Transparent;
                edge = hot ? MorphPalette.CardEdge : Color.Transparent;
                text = MorphPalette.Danger;
                break;
            case MorphButtonKind.Ghost:
                fill = hot ? MorphPalette.Ghost : Color.Transparent;
                edge = hot ? MorphPalette.CardEdge : Color.Transparent;
                text = MorphPalette.Sub;
                break;
            default:
                fill = hot ? MorphPalette.RowHover : MorphPalette.Card;
                edge = hot ? MorphPalette.Gold : MorphPalette.CardEdge;
                text = MorphPalette.Ink;
                break;
        }

        if (down) fill = ControlPaint.Dark(fill == Color.Transparent ? MorphPalette.Ghost : fill, 0.03f);
        if (Kind == MorphButtonKind.Primary || Kind == MorphButtonKind.Secondary || hot)
            BasicSettingsPanel.RoundRect(g, body, 6, edge, fill);
        g.SmoothingMode = SmoothingMode.None;
        TextRenderer.DrawText(g, Text, Font, body, Enabled ? text : MorphPalette.Sub,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
            | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }
}

/// <summary>自绘规则列表：表头浅底、行分隔线、悬停与选中高亮，行高固定 26。</summary>
internal sealed class MorphList : ListView
{
    private int _hot = -1;

    public MorphList()
    {
        View = View.Details;
        FullRowSelect = true;
        MultiSelect = false;
        HideSelection = false;
        BorderStyle = BorderStyle.None;
        HeaderStyle = ColumnHeaderStyle.Nonclickable;
        OwnerDraw = true;
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        BackColor = MorphPalette.Card;
        ForeColor = MorphPalette.Ink;
        SmallImageList = new ImageList { ImageSize = new Size(1, 24) };
        DoubleBuffered = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        var index = hit.Item?.Index ?? -1;
        if (index != _hot) { _hot = index; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hot != -1) { _hot = -1; Invalidate(); }
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using var bg = new SolidBrush(TjTheme.Dark ? Color.FromArgb(0x2C, 0x2A, 0x26) : Color.FromArgb(0xFA, 0xF8, 0xF4));
        e.Graphics.FillRectangle(bg, e.Bounds);
        using (var pen = new Pen(MorphPalette.CardEdge))
            e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", UiFont.Pt("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
            new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height), MorphPalette.Sub,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private static GraphicsPath RoundPath(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
        // 背景统一在 OnDrawSubItem 里画，避免和整行选中互相覆盖
        e.DrawDefault = false;
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        var item = e.Item;
        if (item is null) return;
        var row = new Rectangle(0, item.Bounds.Top, ClientSize.Width, item.Bounds.Height);
        var selected = item.Selected;
        var hot = item.Index == _hot;
        using var bg = new SolidBrush(selected ? MorphPalette.RowSelect
            : hot ? MorphPalette.RowHover : MorphPalette.Card);
        if (e.ColumnIndex == 0) e.Graphics.FillRectangle(bg, row);
        var text = e.SubItem?.Text ?? "";
        var rule = item.Tag as MorphRule;
        var color = rule is not null && rule.Problem.Length != 0 && !selected ? MorphPalette.Danger : MorphPalette.Ink;
        var left = e.Bounds.X + 8;
        if (e.ColumnIndex == 0)
        {
            // OwnerDraw 下系统不画勾选框：自己画一个 14px 的方块，命中仍由 ListView 处理
            var box = new Rectangle(left, row.Top + (row.Height - 14) / 2, 14, 14);
            var g2 = e.Graphics;
            g2.SmoothingMode = SmoothingMode.AntiAlias;
            if (item.Checked)
            {
                using var fill = new SolidBrush(MorphPalette.Gold);
                using var path = RoundPath(box, 3);
                g2.FillPath(fill, path);
                using var pen = new Pen(Color.White, 1.8f)
                {
                    StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
                };
                g2.DrawLines(pen, new[]
                {
                    new PointF(box.Left + 3.2f, box.Top + 7.4f),
                    new PointF(box.Left + 6.1f, box.Top + 10.2f),
                    new PointF(box.Left + 11f, box.Top + 4.4f),
                });
            }
            else
            {
                using var pen = new Pen(TjTheme.Dark ? Color.FromArgb(0x5A, 0x55, 0x4C) : Color.FromArgb(0xC9, 0xC3, 0xB6));
                using var path = RoundPath(box, 3);
                using var fill2 = new SolidBrush(MorphPalette.Card);
                g2.FillPath(fill2, path);
                g2.DrawPath(pen, path);
            }
            g2.SmoothingMode = SmoothingMode.None;
            left += 22;
        }
        var rect = new Rectangle(left, e.Bounds.Y, e.Bounds.Width - (left - e.Bounds.X) - 6, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, text, Font, rect, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix
            | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        using (var pen = new Pen(MorphPalette.CardEdge))
            e.Graphics.DrawLine(pen, 0, row.Bottom - 1, row.Right, row.Bottom - 1);
    }
}

/// <summary>单条规则编辑窗（与主窗同一套视觉）。</summary>
internal sealed class MorphRuleEditDialog : ClientSurfaceForm
{
    private readonly TextBox _name;
    private readonly TextBox _match;
    private readonly ComboBox _mode;
    private readonly TextBox _local;
    private readonly Button _browse;
    private readonly TextBox _remote;
    private readonly Label _localLabel;
    private readonly Label _remoteLabel;

    public MorphRuleEditDialog(MorphRule rule)
    {
        Text = "天机 · 编辑规则";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(600, 396);
        Font = TjTheme.Ui;
        BackColor = TjTheme.Pane;
        ForeColor = MorphPalette.Ink;

        Controls.Add(new MorphHeader
        {
            Bounds = new Rectangle(0, 0, 600, 74),
            Title = "编辑规则",
            Subtitle = "匹配串支持 /正则/ 或普通字符串（按包含匹配）",
        });

        var card = new MorphCard { Bounds = new Rectangle(16, 84, 568, 254), BackColor = TjTheme.Pane };

        // 常用分类：选类别 + 填编号 → 自动生成匹配串（不用记资源路径）
        card.Controls.Add(Cap("分类", 18, 16));
        var kind = new ComboBox
        {
            Bounds = new Rectangle(96, 13, 210, 24),
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = TjTheme.Ui,
        };
        foreach (var entry in MorphCatalog.All) kind.Items.Add(entry.Name);
        kind.SelectedIndex = 0;
        card.Controls.Add(kind);

        card.Controls.Add(Cap("编号", 18, 52));
        var idBox = Field(96, 49, 120, "");
        idBox.PlaceholderText = "例如 3432";
        card.Controls.Add(idBox);

        var build = new MorphButton
        {
            Text = "生成匹配", Kind = MorphButtonKind.Secondary,
            Bounds = new Rectangle(224, 48, 96, 26), Font = TjTheme.Ui,
        };
        card.Controls.Add(build);

        card.Controls.Add(Cap("名称", 18, 90));
        _name = Field(96, 87, 448, rule.Name);
        card.Controls.Add(_name);

        card.Controls.Add(Cap("匹配", 18, 128));
        _match = Field(96, 125, 448, rule.Match);
        card.Controls.Add(_match);

        card.Controls.Add(Cap("方式", 18, 166));
        _mode = new ComboBox
        {
            Bounds = new Rectangle(96, 163, 150, 24),
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = TjTheme.Ui,
            Items = { "本地替换", "远程替换", "屏蔽" },
            SelectedIndex = rule.Mode switch { "remote" => 1, "block" => 2, _ => 0 },
        };
        _mode.SelectedIndexChanged += (_, _) => SyncMode();
        card.Controls.Add(_mode);

        _localLabel = Cap("文件", 18, 204);
        card.Controls.Add(_localLabel);
        _local = Field(96, 201, 356, rule.LocalPath);
        _browse = new MorphButton
        {
            Text = "选择…", Kind = MorphButtonKind.Secondary,
            Bounds = new Rectangle(460, 200, 84, 26), Font = TjTheme.Ui,
        };
        _browse.Click += (_, _) => PickFile();
        card.Controls.AddRange(new Control[] { _local, _browse });

        _remoteLabel = Cap("地址", 18, 204);
        card.Controls.Add(_remoteLabel);
        _remote = Field(96, 201, 448, rule.RemoteUrl);
        card.Controls.Add(_remote);

        var ok = new MorphButton
        {
            Text = "保存", Kind = MorphButtonKind.Primary,
            Bounds = new Rectangle(400, 352, 88, 30), Font = TjTheme.Ui, DialogResult = DialogResult.OK,
        };
        var cancel = new MorphButton
        {
            Text = "取消", Kind = MorphButtonKind.Ghost,
            Bounds = new Rectangle(496, 352, 88, 30), Font = TjTheme.Ui, DialogResult = DialogResult.Cancel,
        };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_match.Text))
            {
                ClientMessageBox.Show(this, "匹配串不能为空。", "天机 · 本地规则", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
            }
        };

        build.Click += (_, _) =>
        {
            var entry = MorphCatalog.All[Math.Clamp(kind.SelectedIndex, 0, MorphCatalog.All.Length - 1)];
            var id = idBox.Text.Trim();
            if (entry.Name == "自定义") return;
            if (id.Length == 0)
            {
                ClientMessageBox.Show(this, entry.Hint, "天机 · 本地规则", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _match.Text = entry.Build(id);
            if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text == "新规则")
                _name.Text = entry.Name.Split('·')[0].Trim() + " " + id;
        };

        Controls.AddRange(new Control[] { card, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
        SyncMode();
    }

    private static Label Cap(string text, int x, int y) => new()
    {
        Text = text, Bounds = new Rectangle(x, y, 70, 20), Font = TjTheme.Ui, ForeColor = MorphPalette.Sub,
    };

    private static TextBox Field(int x, int y, int w, string value) => new()
    {
        Bounds = new Rectangle(x, y, w, 26),
        Text = value ?? "",
        Font = TjTheme.Ui,
        BorderStyle = BorderStyle.FixedSingle,
    };

    private void SyncMode()
    {
        var remote = _mode.SelectedIndex == 1;
        var block = _mode.SelectedIndex == 2;
        _local.Visible = _browse.Visible = _localLabel.Visible = !remote && !block;
        _remote.Visible = _remoteLabel.Visible = remote;
    }

    private void PickFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "选择替换用的文件",
            Filter = "游戏资源 (*.swf;*.png;*.jpg;*.gif;*.webp;*.xml;*.json)|*.swf;*.png;*.jpg;*.jpeg;*.gif;*.webp;*.xml;*.json|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _local.Text = dlg.FileName;
    }

    public void ApplyTo(MorphRule rule)
    {
        rule.Name = _name.Text.Trim();
        rule.Match = _match.Text.Trim();
        rule.Mode = _mode.SelectedIndex switch { 1 => "remote", 2 => "block", _ => "local" };
        rule.LocalPath = _local.Text.Trim();
        rule.RemoteUrl = _remote.Text.Trim();
        rule.Enabled = true;
        rule.Recompile();
    }
}
