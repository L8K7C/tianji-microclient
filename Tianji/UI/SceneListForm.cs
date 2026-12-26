using Tianji.Core;

namespace Tianji.UI;

/// <summary>
/// 按名称或编号筛选，确认只回填工具栏。
/// </summary>
public sealed class SceneListForm : ClientSurfaceForm
{
    private readonly ListBox _list;
    private readonly TextBox _search;
    private List<(int Id, int Ver, string Name)> _matches = new();
    private readonly List<(int Id, int Ver, string Name)> _all;

    public int SelectedScene { get; private set; }

    /// <summary>下拉框用法：选中后回调一次再关；点外面/按 Esc 收起。</summary>
    public event Action<int, int>? Picked;

    public SceneListForm(int current, bool dropdown = false, string query = "")
    {
        AutoScaleMode = AutoScaleMode.None;
        if (dropdown)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            KeyPreview = true;
            KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        }
        else
        {
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            Text = "场景列表";
        }
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(320, 420);
        BackColor = Color.FromArgb(0xF7, 0xF7, 0xF7);
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);

        _all = SceneCatalog.All().ToList();
        _search = new TextBox { Left = 6, Top = 6, Width = 308, Text = query,
            PlaceholderText = "输入地图名或编号", MaxLength = 64, ImeMode = ImeMode.On };
        Controls.Add(_search);
        _list = new ListBox
        {
            Left = 6, Top = 36, Width = 308, Height = 378,
            IntegralHeight = false,
            Font = Font,
            BorderStyle = BorderStyle.FixedSingle,
        };
        _list.DoubleClick += (_, _) => Confirm();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Confirm(); e.Handled = true; } };
        Controls.Add(_list);
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Confirm(); }
            else if (e.KeyCode is Keys.Down or Keys.Up && _matches.Count > 0)
            {
                e.SuppressKeyPress = true;
                _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1), 0, _matches.Count - 1);
            }
        };

        Fill();
        int idx = _list.Items.IndexOf(Label(current));
        if (idx >= 0) { _list.SelectedIndex = idx; _list.TopIndex = Math.Max(0, idx - 4); }
    }

    private string Label(int id)
    {
        var e = _all.FirstOrDefault(x => x.Id == id);
        return e.Name is null ? id.ToString() : $"{e.Id}{(e.Ver > 1 ? "." + e.Ver : "")}  {e.Name}";
    }

    private void Fill()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        _matches = SceneCatalog.Search(_all, _search.Text);
        foreach (var e in _matches)
            _list.Items.Add($"{e.Id}{(e.Ver > 1 ? "." + e.Ver : "")}  {e.Name}");
        if (_matches.Count == 0) _list.Items.Add("没有匹配的地图");
        _list.EndUpdate();
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private void Confirm()
    {
        int index = _list.SelectedIndex;
        if (index < 0 || index >= _matches.Count) return;
        var scene = _matches[index];
        SelectedScene = scene.Id;
        Picked?.Invoke(scene.Id, scene.Ver);
        Close();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _search.Focus();
        _search.SelectionStart = _search.TextLength;
    }
}
