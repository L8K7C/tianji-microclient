using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>仅嵌入“标记显示顺序”的摘要设置页；与图标顺序一起应用/取消。</summary>
internal sealed class BattleSummaryOrderPane : UserControl
{
    private readonly List<BattleSummaryCategory> _items;
    private readonly Dictionary<string, bool> _visibility;
    private bool _binding;
    internal List<string> Save() => _items.Select(i => i.Key).ToList();
    internal Dictionary<string, bool> SaveVisibility() => new(_visibility, StringComparer.Ordinal);

    internal BattleSummaryOrderPane(IEnumerable<string>? previous, IReadOnlyDictionary<string, bool>? visibility = null)
    {
        AutoScaleMode = AutoScaleMode.None;
        Dock = DockStyle.Fill;
        BackColor = TjTheme.Pane;
        _visibility = visibility?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
        var help = new Label { Text = "战斗播报上方摘要：勾选要显示的类别，越靠前越先显示。", Bounds = new(12, 10, 474, 30) };
        var list = new CheckedListBox { IntegralHeight = false, CheckOnClick = true, Bounds = new(12, 48, 365, 210) };
        var previewTitle = new Label { Text = "摘要示例", Bounds = new(12, 270, 474, 22) };
        var preview = new Label { Bounds = new(12, 296, 474, 42) };
        _items = BattleSummaryOrder.Normalize(previous)
            .Select(key => BattleSummaryOrder.Categories.Single(c => c.Key == key)).ToList();
        void UpdatePreview()
        {
            string text = BattleSummaryOrder.Join(new (string? Category, string Text)[] { ("guard", "防控4回合"), ("self", "怒火120"),
                ("ally", "厄影"), ("enemy", "魔障"), ("healing", "回复85%") }, _items.Select(i => i.Key), _visibility);
            preview.Text = text.Length > 0 ? text : "（未选择摘要类别）";
        }
        void Refresh(int selected)
        {
            _binding = true; list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var item in _items) list.Items.Add(item, BattleSummaryOrder.Enabled(item.Key, _visibility));
                list.SelectedIndex = Math.Clamp(selected, 0, _items.Count - 1);
            }
            finally { list.EndUpdate(); _binding = false; }
            UpdatePreview();
        }
        list.ItemCheck += (_, e) =>
        {
            if (_binding || e.Index < 0 || e.Index >= _items.Count) return;
            _visibility[_items[e.Index].Key] = e.NewValue == CheckState.Checked;
            UpdatePreview();
        };
        void Move(int to)
        {
            int from = list.SelectedIndex;
            if (from < 0 || to < 0 || to >= _items.Count || from == to) return;
            var item = _items[from]; _items.RemoveAt(from); _items.Insert(to, item); Refresh(to);
        }
        void Add(string text, int y, Action action)
        {
            var b = new Button { Text = text, Bounds = new(388, y, 94, 28) };
            b.Click += (_, _) => action(); Controls.Add(b);
        }
        Add("移到最前", 48, () => Move(0)); Add("上移", 84, () => Move(list.SelectedIndex - 1));
        Add("下移", 120, () => Move(list.SelectedIndex + 1)); Add("移到最后", 156, () => Move(_items.Count - 1));
        Add("恢复默认", 210, () => {
            _items.Clear(); _items.AddRange(BattleSummaryOrder.Categories);
            foreach (var item in _items) _visibility[item.Key] = true;
            Refresh(0);
        });
        var note = new Label { Text = "双方摘要应用此显示选择与顺序，组内先后不变。\n关闭类别不影响图标和血脉悬停。", Bounds = new(12, 344, 474, 50) };
        Controls.AddRange([help, list, previewTitle, preview, note]); Refresh(0);
    }
}
