using Tianji.Core.Net;

namespace Tianji.UI;

/// <summary>
/// 「整只宠物替换」：一次填编号 + 几个文件，自动生成 4 条规则
/// （战斗模型 / 背包形象 / 出场预览 / 界面图标），和逐条加的规则完全等价。
/// </summary>
internal sealed class MorphPetBatchDialog : ClientSurfaceForm
{
    private static readonly (string Label, string Ext, string Hint)[] Slots =
    {
        ("战斗模型", "swf", "/res/combat/spirits/{0}-.swf"),
        ("背包形象", "swf", "/res/spirit/{0}-.swf"),
        ("出场预览", "swf", "/res/combat/previews/{0}-idle.swf"),
        ("界面图标", "png", "/res/combat/icons/{0}-.png"),
    };

    private readonly TextBox _id;
    private readonly TextBox[] _paths = new TextBox[Slots.Length];
    private readonly Label _foot;

    public List<MorphRule> Result { get; } = new();

    public MorphPetBatchDialog()
    {
        Text = "天机 · 整只宠物替换";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(660, 372);
        Font = TjTheme.Ui;
        BackColor = TjTheme.Pane;
        ForeColor = MorphPalette.Ink;

        Controls.Add(new MorphHeader
        {
            Bounds = new Rectangle(0, 0, 660, 74),
            Title = "整只宠物替换",
            Subtitle = "填宠物编号，挑要换的文件；留空的那项保持原样",
        });

        var card = new MorphCard { Bounds = new Rectangle(16, 84, 628, 216), BackColor = TjTheme.Pane };

        card.Controls.Add(new Label
        {
            Text = "宠物编号", Bounds = new Rectangle(18, 20, 78, 20), Font = TjTheme.Ui, ForeColor = MorphPalette.Sub,
        });
        _id = new TextBox { Bounds = new Rectangle(104, 17, 140, 26), Font = TjTheme.Ui, BorderStyle = BorderStyle.FixedSingle };
        _id.PlaceholderText = "例如 3432";
        card.Controls.Add(_id);

        for (var i = 0; i < Slots.Length; i++)
        {
            var y = 56 + i * 38;
            card.Controls.Add(new Label
            {
                Text = Slots[i].Label, Bounds = new Rectangle(18, y + 4, 78, 20),
                Font = TjTheme.Ui, ForeColor = MorphPalette.Sub,
            });
            var box = new TextBox
            {
                Bounds = new Rectangle(104, y, 420, 26), Font = TjTheme.Ui, BorderStyle = BorderStyle.FixedSingle,
            };
            _paths[i] = box;
            card.Controls.Add(box);
            var pick = new MorphButton
            {
                Text = "选择…", Kind = MorphButtonKind.Secondary,
                Bounds = new Rectangle(534, y - 1, 78, 26), Font = TjTheme.Ui,
            };
            var index = i;
            pick.Click += (_, _) => Pick(index);
            card.Controls.Add(pick);
        }

        _foot = new Label
        {
            Bounds = new Rectangle(18, 312, 624, 20), Font = UiFont.Pt("Microsoft YaHei UI", 8f),
            ForeColor = MorphPalette.Sub, Text = "保存后会追加到规则列表，再点主窗口的「保存规则」保存到本地。",
        };

        var ok = new MorphButton
        {
            Text = "生成规则", Kind = MorphButtonKind.Primary,
            Bounds = new Rectangle(452, 330, 96, 30), Font = TjTheme.Ui, DialogResult = DialogResult.OK,
        };
        var cancel = new MorphButton
        {
            Text = "取消", Kind = MorphButtonKind.Ghost,
            Bounds = new Rectangle(556, 330, 88, 30), Font = TjTheme.Ui, DialogResult = DialogResult.Cancel,
        };
        ok.Click += (_, _) => Build();
        Controls.AddRange(new Control[] { card, _foot, ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private void Pick(int index)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "选择替换用的文件（" + Slots[index].Label + "）",
            Filter = index == 3
                ? "图片 (*.png;*.jpg)|*.png;*.jpg|所有文件 (*.*)|*.*"
                : "动画 (*.swf)|*.swf|所有文件 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) _paths[index].Text = dlg.FileName;
    }

    private void Build()
    {
        Result.Clear();
        var id = _id.Text.Trim();
        if (id.Length == 0)
        {
            ClientMessageBox.Show(this, "先填宠物编号。", "天机 · 整只宠物替换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
            return;
        }
        for (var i = 0; i < Slots.Length; i++)
        {
            var path = _paths[i].Text.Trim();
            if (path.Length == 0 || !File.Exists(path)) continue;
            Result.Add(new MorphRule
            {
                Id = "rule-" + Guid.NewGuid().ToString("N")[..10],
                Name = Slots[i].Label + " " + id,
                Enabled = true,
                Match = string.Format(Slots[i].Hint, id),
                Mode = "local",
                LocalPath = path,
            });
        }
        if (Result.Count == 0)
        {
            ClientMessageBox.Show(this, "至少选一个文件。", "天机 · 整只宠物替换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
        }
    }
}
