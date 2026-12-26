using Tianji.Core.Net;

namespace Tianji.UI;

/// <summary>
/// 批量目录替换：选一个文件夹，按文件名到游戏资源表里找对应路径，
/// 一个文件生成一条本地替换规则（特效整组、宠物立绘批量换都走这里）。
/// </summary>
internal sealed class MorphBatchFolderDialog : ClientSurfaceForm
{
    private readonly TextBox _folder;
    private readonly ComboBox _scope;
    private readonly ListView _list;
    private readonly Label _foot;
    private readonly List<(string File, string Path)> _rows = new();

    public List<MorphRule> Result { get; } = new();

    private static readonly (string Name, string Prefix)[] Scopes =
    {
        ("全部资源（按文件名自动匹配）", ""),
        ("宠物战斗模型 res/combat/spirits/", "/res/combat/spirits/"),
        ("宠物形象 res/spirit/", "/res/spirit/"),
        ("宠物图标 res/combat/icons/", "/res/combat/icons/"),
        ("技能特效 res/combat/effects/", "/res/combat/effects/"),
        ("场景 res/scene/", "/res/scene/"),
    };

    public MorphBatchFolderDialog()
    {
        Text = "天机 · 批量目录替换";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(820, 520);
        Font = TjTheme.Ui;
        BackColor = TjTheme.Pane;
        ForeColor = MorphPalette.Ink;

        Controls.Add(new MorphHeader
        {
            Bounds = new Rectangle(0, 0, 820, 74),
            Title = "批量目录替换",
            Subtitle = "选文件夹 → 按文件名匹配游戏资源 → 一次生成多条规则",
        });

        var card = new MorphCard { Bounds = new Rectangle(16, 84, 788, 330), BackColor = TjTheme.Pane };

        card.Controls.Add(new Label { Text = "文件夹", Bounds = new Rectangle(18, 20, 60, 20), Font = TjTheme.Ui, ForeColor = MorphPalette.Sub });
        _folder = new TextBox { Bounds = new Rectangle(84, 17, 560, 26), Font = TjTheme.Ui, BorderStyle = BorderStyle.FixedSingle, ReadOnly = true };
        card.Controls.Add(_folder);
        var pick = new MorphButton { Text = "选择…", Kind = MorphButtonKind.Secondary, Bounds = new Rectangle(652, 16, 118, 28), Font = TjTheme.Ui };
        pick.Click += (_, _) => PickFolder();
        card.Controls.Add(pick);

        card.Controls.Add(new Label { Text = "范围", Bounds = new Rectangle(18, 58, 60, 20), Font = TjTheme.Ui, ForeColor = MorphPalette.Sub });
        _scope = new ComboBox
        {
            Bounds = new Rectangle(84, 55, 686, 24), DropDownStyle = ComboBoxStyle.DropDownList, Font = TjTheme.Ui,
        };
        foreach (var s in Scopes) _scope.Items.Add(s.Name);
        _scope.SelectedIndex = 0;
        _scope.SelectedIndexChanged += (_, _) => Scan();
        card.Controls.Add(_scope);

        _list = new ListView
        {
            Bounds = new Rectangle(18, 92, 752, 224), View = View.Details, FullRowSelect = true, Font = TjTheme.Ui,
            BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable, BackColor = MorphPalette.Card,
        };
        _list.Columns.Add("本地文件", 260);
        _list.Columns.Add("匹配到的资源路径", 470);
        card.Controls.Add(_list);

        _foot = new Label
        {
            Bounds = new Rectangle(18, 424, 786, 20), Font = UiFont.Pt("Microsoft YaHei UI", 8f),
            ForeColor = MorphPalette.Sub, Text = "文件名要和游戏里的资源名一致（例如 3432-.swf、5004_swf）。",
        };

        var ok = new MorphButton { Text = "生成规则", Kind = MorphButtonKind.Primary, Bounds = new Rectangle(580, 452, 108, 30), Font = TjTheme.Ui, DialogResult = DialogResult.OK };
        var cancel = new MorphButton { Text = "取消", Kind = MorphButtonKind.Ghost, Bounds = new Rectangle(696, 452, 88, 30), Font = TjTheme.Ui, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => Build();
        Controls.AddRange(new Control[] { card, _foot, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private void PickFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "选择替换文件所在文件夹" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _folder.Text = dlg.SelectedPath;
        Scan();
    }

    private void Scan()
    {
        _rows.Clear();
        _list.BeginUpdate();
        _list.Items.Clear();
        if (Directory.Exists(_folder.Text))
        {
            // 资源表没加载就先拉一次 ver.config（不然一条都匹配不上）
            if (VerConfig.AllPaths.Count == 0)
            {
                try { Task.Run(async () => await VerConfig.EnsureAsync()).GetAwaiter().GetResult(); } catch { }
            }
            var prefix = Scopes[Math.Clamp(_scope.SelectedIndex, 0, Scopes.Length - 1)].Prefix;
            var paths = VerConfig.AllPaths;
            foreach (var file in Directory.EnumerateFiles(_folder.Text, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                var hit = paths.FirstOrDefault(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase)
                                                    && (prefix.Length == 0 || p.StartsWith(prefix.TrimStart('/'), StringComparison.OrdinalIgnoreCase)));
                var item = new ListViewItem(new[] { name, hit is null ? "（资源表里没有同名文件）" : "/" + hit })
                {
                    Tag = file,
                };
                if (hit is null) item.ForeColor = MorphPalette.Danger;
                _list.Items.Add(item);
                if (hit is not null) _rows.Add((file, "/" + hit));
            }
        }
        _list.EndUpdate();
        _foot.Text = $"可生成 {_rows.Count} 条规则（未匹配到的行是红字，不会生成）。";
    }

    private void Build()
    {
        Result.Clear();
        foreach (var (file, path) in _rows)
        {
            Result.Add(new MorphRule
            {
                Id = "rule-" + Guid.NewGuid().ToString("N")[..10],
                Name = Path.GetFileName(file),
                Enabled = true,
                Match = path,
                Mode = "local",
                LocalPath = file,
            });
        }
        if (Result.Count == 0)
        {
            ClientMessageBox.Show(this, "没有可生成的规则：先把文件名改成和游戏资源一致。", "天机 · 批量目录替换",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
        }
    }
}
