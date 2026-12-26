using System.Drawing;
using System.Windows.Forms;
using Tianji.Core;
using Tianji.Core.Combat;

namespace Tianji.UI;

internal sealed class NonDeletableForm : ClientSurfaceForm
{
    private readonly Func<uint, string>? _nameOf;
    private readonly NumericUpDown _id = new();
    private readonly TextBox _name = new();
    private readonly ListBox _list = new();
    private readonly Label _status = new();
    private readonly CheckBox _ml = new();

    public NonDeletableForm(Func<uint, string>? nameOf)
    {
        _nameOf = nameOf;
        Text = "免删统计 - 天机微端";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(520, 410);
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        BackColor = Color.FromArgb(0xF7, 0xF7, 0xF7);

        var desc = new Label
        {
            Left = 12, Top = 10, Width = 496, Height = 62,
            Text = "免删名单已对照洛克宝典核定，用于化奶时排除不能汲取的技能 PP。\n" +
                   "可以手动添加或移除条目，恢复名单会还原核定结果。",
            ForeColor = Color.FromArgb(0x55, 0x55, 0x55)
        };

        _ml.Left = 12; _ml.Top = 78; _ml.Width = 120; _ml.Text = "机器学习";
        _ml.Checked = Program.Config.IsNonDeletableMl;
        _ml.CheckedChanged += (_, _) =>
        {
            Program.Config.IsNonDeletableMl = _ml.Checked;
            Program.Config.Save();
            _status.Text = _ml.Checked ? "机器学习：已开启" : "机器学习：已关闭";
        };

        var idLabel = new Label { Left = 12, Top = 112, Width = 70, Text = "技能编号" };
        _id.Left = 86; _id.Top = 108; _id.Width = 90; _id.Minimum = 0; _id.Maximum = 65535;
        _name.Left = 190; _name.Top = 108; _name.Width = 318; _name.ReadOnly = true;
        _id.ValueChanged += (_, _) => _name.Text = _nameOf?.Invoke((uint)_id.Value) ?? "";
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (_list.SelectedItem is not string s) return;
            int close = s.IndexOf(']');
            if (close > 1 && int.TryParse(s.AsSpan(1, close - 1), out var picked) && picked > 0)
                _id.Value = picked;
        };

        var add = new Button { Left = 12, Top = 142, Width = 90, Height = 26, Text = "添加" };
        var remove = new Button { Left = 110, Top = 142, Width = 90, Height = 26, Text = "移除" };
        add.Click += (_, _) =>
        {
            int id = (int)_id.Value;
            if (id <= 0) { _status.Text = "请先输入技能编号（0 不是有效编号）"; return; }
            if (NonDeletableStore.Contains(id)) { _status.Text = $"[{id}] 已在库中，不用重复添加"; return; }
            if (!NonDeletableStore.Add(id)) { _status.Text = $"添加失败：[{id}] 无效（需 1~65535）"; return; }
            SaveAndRefresh("已添加 " + id);
        };
        remove.Click += (_, _) =>
        {
            if (!NonDeletableStore.Remove((int)_id.Value)) { _status.Text = "移除失败：编号不在库中"; return; }
            SaveAndRefresh("已移除 " + _id.Value);
        };

        _list.Left = 12; _list.Top = 176; _list.Width = 496; _list.Height = 160;
        _list.IntegralHeight = false;

        var load = new Button { Left = 12, Top = 346, Width = 110, Height = 26, Text = "载入 .key" };
        load.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Filter = "旧版密钥 (*.key)|*.key|JSON (*.json)|*.json|所有文件 (*.*)|*.*" };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            bool ok = NonDeletableStore.LoadKey(d.FileName, out var msg);
            SaveAndRefresh((ok ? "载入成功：" : "载入失败：") + msg);
            if (ok && _id.Value <= 0) _id.Value = NonDeletableStore.All.FirstOrDefault();
        };

        var scan = new Button { Left = 232, Top = 346, Width = 110, Height = 26, Text = "恢复核定名单" };
        scan.Click += (_, _) =>
        {
            int n = NonDeletableStore.LoadFromCatalog(GameData.Current);
            SaveAndRefresh($"已恢复 {n} 条核定记录");
        };

        var save = new Button { Left = 130, Top = 346, Width = 90, Height = 26, Text = "保存" };
        save.Click += (_, _) => { Save(); _status.Text = "已保存到 " + JsonPath; };

        var close = new Button { Left = 418, Top = 346, Width = 90, Height = 26, Text = "关闭" };
        close.Click += (_, _) => Close();

        _status.Left = 12; _status.Top = 380; _status.Width = 496; _status.Height = 20;
        _status.ForeColor = Color.FromArgb(0x55, 0x55, 0x55);

        Controls.AddRange(new Control[] { desc, _ml, idLabel, _id, _name, add, remove, _list, load, scan, save, close, _status });
        RefreshList();
        _id.Value = NonDeletableStore.All.FirstOrDefault();
        _name.Text = _nameOf?.Invoke((uint)_id.Value) ?? "";
    }

    private static string JsonPath => AppConfig.OwnPath("non_deletable.json", seedFromLegacyDirectory: true);

    private void SaveAndRefresh(string message)
    {
        Save();
        RefreshList();
        _status.Text = message + " · 当前 " + NonDeletableStore.All.Count + " 条";
    }

    private static void Save()
    {
        try { NonDeletableStore.SaveJson(JsonPath); } catch { }
    }

    private void RefreshList()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var id in NonDeletableStore.All.OrderBy(x => x))
        {
            var n = _nameOf?.Invoke(id) ?? "";
            _list.Items.Add($"[{id}] {n}");
        }
        _list.EndUpdate();
        _status.Text = "当前免删库：" + NonDeletableStore.All.Count + " 条";
    }
}
