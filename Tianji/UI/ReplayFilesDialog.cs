using System.Drawing;
using System.Windows.Forms;
using Tianji.Core;

namespace Tianji.UI;

/// <summary>
/// 回放批量管理：按日期/类型多选筛选，全选只勾当前显示的条目，再删除或清空。
/// 只负责选择，不直接动文件；真正删除由 GameForm 统一确认和刷新列表。
/// </summary>
internal sealed class ReplayFilesDialog : Form
{
    private readonly CheckedListBox _list = new();
    private readonly ComboBox _date = new();
    private readonly CheckBox _ladder = new(), _element = new(), _free = new(), _wild = new(), _other = new();
    private readonly Label _count = new();
    private readonly List<Row> _rows = new();
    private readonly List<Row> _visible = new();
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
    private Button _all = null!, _none = null!, _delete = null!, _clear = null!;
    private bool _updating;

    public IReadOnlyList<string> SelectedPaths { get; private set; } = Array.Empty<string>();
    public bool ClearAll { get; private set; }

    public ReplayFilesDialog(IReadOnlyList<(string Label, string Path)> files)
    {
        Text = "天机 · 管理回放";
        ClientSize = new Size(480, 520);
        MinimumSize = new Size(380, 380);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;

        foreach (var file in files) _rows.Add(Row.Parse(file));

        _list.Dock = DockStyle.Fill;
        _list.CheckOnClick = true;
        _list.IntegralHeight = false;
        _list.Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        _list.ItemCheck += (_, e) =>
        {
            if (_updating || e.Index < 0 || e.Index >= _visible.Count) return;
            string path = _visible[e.Index].Path;
            if (e.NewValue == CheckState.Checked) _checked.Add(path);
            else _checked.Remove(path);
            RefreshButtons();
        };

        var filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 64,
            WrapContents = true,
            Padding = new Padding(8, 6, 8, 2),
            Font = UiFont.Pt("Microsoft YaHei UI", 8.5f),
        };
        filters.Controls.Add(new Label { Text = "日期", AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
        _date.DropDownStyle = ComboBoxStyle.DropDownList;
        _date.Width = 104;
        _date.Font = UiFont.Pt("Microsoft YaHei UI", 8.5f);
        _date.Items.Add("全部日期");
        foreach (var date in _rows.Select(r => r.Date).Where(d => d.Length > 0).Distinct()
                     .OrderByDescending(d => d, StringComparer.Ordinal)) _date.Items.Add(date);
        _date.SelectedIndex = 0;
        _date.SelectedIndexChanged += (_, _) => ApplyFilter();
        filters.Controls.Add(_date);
        foreach (var (box, text) in new[] { (_ladder, "天梯"), (_element, "系别"), (_free, "自由"), (_wild, "野怪"), (_other, "其他") })
        {
            box.Text = text;
            box.AutoSize = true;
            box.Checked = true;
            box.Margin = new Padding(10, 5, 0, 0);
            box.CheckedChanged += (_, _) => ApplyFilter();
            filters.Controls.Add(box);
        }
        _count.AutoSize = true;
        _count.Margin = new Padding(10, 5, 0, 0);
        filters.Controls.Add(_count);

        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 26,
            Text = "按日期/类型筛选；全选只勾当前显示的条目；删除后无法恢复。",
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            Font = UiFont.Pt("Microsoft YaHei UI", 8.5f),
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8, 8, 8, 8),
        };
        var cancel = Small("取消", () => DialogResult = DialogResult.Cancel);
        _clear = Small("清空全部", () =>
        {
            if (_rows.Count == 0) return;
            if (GameDialog.Show(this, Screen.FromControl(this).WorkingArea, $"确定清空当前账号全部 {_rows.Count} 份本机回放？删除后无法恢复。",
                    "天机 · 管理回放", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            ClearAll = true;
            DialogResult = DialogResult.OK;
        });
        _delete = Small("删除选中", () =>
        {
            var selected = _rows.Where(r => _checked.Contains(r.Path)).Select(r => r.Path).ToList();
            if (selected.Count == 0)
            {
                GameDialog.Show(this, Screen.FromControl(this).WorkingArea, "先勾选要删除的回放。", "天机 · 管理回放", MessageBoxButtons.OK);
                return;
            }
            SelectedPaths = selected;
            DialogResult = DialogResult.OK;
        });
        _none = Small("全不选", () => { foreach (var row in _visible) _checked.Remove(row.Path); ApplyFilter(); });
        _all = Small("全选", () => { foreach (var row in _visible) _checked.Add(row.Path); ApplyFilter(); });
        buttons.Controls.AddRange([cancel, _clear, _delete, _none, _all]);

        Controls.Add(_list);
        Controls.Add(hint);
        Controls.Add(filters);
        Controls.Add(buttons);
        TjTheme.DarkForm(this);
        HandleCreated += (_, _) => AppearanceTheme.ApplyTitleBar(this, TjTheme.Dark);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_updating) return;
        _updating = true;
        try
        {
            string date = _date.SelectedItem as string ?? "全部日期";
            bool Allow(string kind) => kind switch
            {
                "天梯" => _ladder.Checked,
                "系别" => _element.Checked,
                "自由" => _free.Checked,
                "野怪" => _wild.Checked,
                _ => _other.Checked,
            };
            _list.BeginUpdate();
            _list.Items.Clear();
            _visible.Clear();
            foreach (var row in _rows)
            {
                if (date != "全部日期" && row.Date != date) continue;
                if (!Allow(row.Kind)) continue;
                _visible.Add(row);
                _list.Items.Add(row, _checked.Contains(row.Path));
            }
            _list.EndUpdate();
        }
        finally { _updating = false; }
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        if (_all is null) return;
        _count.Text = $"显示 {_visible.Count}/{_rows.Count} · 已选 {_checked.Count}";
        _all.Enabled = _visible.Count > 0;
        _none.Enabled = _visible.Count > 0;
        _delete.Enabled = _checked.Count > 0;
        _clear.Enabled = _rows.Count > 0;
    }

    private Button Small(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(72, 26), FlatStyle = FlatStyle.System };
        b.Click += (_, _) => click();
        return b;
    }

    private sealed record Row(string Label, string Path, string Kind, string Date, string Time)
    {
        public override string ToString() => Label;

        internal static Row Parse((string Label, string Path) file)
        {
            string kind = "其他";
            string rest = file.Label;
            int open = rest.IndexOf('['), close = rest.IndexOf(']');
            if (open >= 0 && close > open)
            {
                kind = rest.Substring(open + 1, close - open - 1);
                rest = rest[(close + 1)..].Trim();
            }
            string stamp = rest.Split(' ')[0];
            string date = "", time = "";
            int dash = stamp.IndexOf('-');
            if (dash > 0)
            {
                date = stamp[..dash];
                time = stamp[(dash + 1)..];
            }
            if (kind is not ("天梯" or "系别" or "自由" or "野怪")) kind = "其他";
            return new Row(file.Label, file.Path, kind, date, time);
        }
    }
}
