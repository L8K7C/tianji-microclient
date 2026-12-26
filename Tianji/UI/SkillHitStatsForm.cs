using System.Text;

namespace Tianji.UI;

internal sealed class SkillHitStatsForm : ClientSurfaceForm
{
    private sealed record Card(string Name, string Hit, string Number, string Kind, string Source);

    public SkillHitStatsForm()
    {
        Text = "必中／非必中技能统计";
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(580, 460);
        MinimumSize = new Size(480, 320);
        MinimizeBox = false;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var categories = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var search = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "搜索技能名称或游戏编号" };
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, VirtualMode = true,
            FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable };
        list.Columns.Add("技能名称", 145);
        list.Columns.Add("命中类型", 78);
        list.Columns.Add("游戏编号", 80);
        list.Columns.Add("技能类型", 78);
        list.Columns.Add("分类依据", 145);
        var status = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
        var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        var footer = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(close, 1, 0);
        layout.Controls.Add(categories, 0, 0);
        layout.Controls.Add(search, 0, 1);
        layout.Controls.Add(list, 0, 2);
        layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout);
        CancelButton = close;

        using var stream = typeof(SkillHitStatsForm).Assembly.GetManifestResourceStream("Tianji.Combat.SkillHit");
        if (stream is null)
        {
            search.Enabled = false;
            status.Text = "技能分类清单未载入";
            return;
        }
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var cards = new List<Card>();
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            cards.Add(new Card(fields[0], fields[1], fields[2], fields[3], fields[4]));
        }
        Card[] visible = [];
        string category = "全部";
        void Filter()
        {
            string term = search.Text.Trim();
            visible = cards.Where(c => (category == "全部" || c.Hit == category)
                && (c.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || c.Number.Contains(term))).ToArray();
            list.VirtualListSize = visible.Length;
            list.Invalidate();
            status.Text = term.Length == 0 ? "按洛克宝典技能卡统计" : $"找到 {visible.Length} 张技能卡";
        }
        list.RetrieveVirtualItem += (_, e) =>
        {
            var card = visible[e.ItemIndex];
            e.Item = new ListViewItem(new[] { card.Name, card.Hit, card.Number, card.Kind, card.Source });
        };
        void AddCategory(string label, int total)
        {
            var choice = new RadioButton { Text = $"{label}（{total}）", AutoSize = true, Checked = label == "全部" };
            choice.CheckedChanged += (_, _) =>
            {
                if (!choice.Checked) return;
                category = label;
                Filter();
            };
            categories.Controls.Add(choice);
        }
        AddCategory("全部", cards.Count);
        foreach (var group in cards.GroupBy(c => c.Hit).OrderBy(g => g.Key == "必中" ? 0 : g.Key == "非必中" ? 1 : 2))
            AddCategory(group.Key, group.Count());
        search.TextChanged += (_, _) => Filter();
        Filter();
        ActiveControl = search;
    }
}
