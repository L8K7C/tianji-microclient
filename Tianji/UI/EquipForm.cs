using System.Drawing;
using Tianji.Core.Pet;

namespace Tianji.UI;

/// <summary>
/// 装备管理窗口：
///   目标宠物 / 附加属性 / 武器类型 / 防具类型 / 允许脱卸（仓库宠物·背包后位·所有宠物）/ 立即穿戴 · 背包全卸 · 仓库全卸。
/// 纯界面：动作回调 GameForm（那边守「战斗中不操作」，流程见 Core/Pet/EquipManager.cs）。
/// </summary>
internal sealed class EquipForm : ClientSurfaceForm
{
    private static readonly (string Name, int Id)[] Specials =
        { ("暴击", 9), ("闪避", 8), ("命中", 7), ("抗暴", 10) };   // 游戏里装备的附加属性只有这 4 种（用户截图 11-02）

    /// <summary>每只背包宠物是不是魔攻宠（种族魔攻 &gt; 种族物攻），和 _pet 下拉一一对应。</summary>
    private readonly List<bool> _magic = new();

    private readonly ComboBox _pet = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ComboBox _special = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _weapon = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ComboBox _armor = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly CheckBox _fromStorage = new() { Text = "仓库宠物", AutoSize = true, Checked = true };
    private readonly CheckBox _fromBagBack = new() { Text = "背包后位", AutoSize = true };
    private readonly CheckBox _fromAll = new() { Text = "所有宠物", AutoSize = true };
    private readonly Button _wear = new() { Text = "立即穿戴", Width = 110, Height = 30 };
    private readonly Button _bagOff = new() { Text = "背包全卸", Width = 110, Height = 30 };
    private readonly Button _storeOff = new() { Text = "仓库全卸", Width = 110, Height = 30 };
    private readonly Label _status = new() { AutoSize = false, Width = 404, Height = 56, ForeColor = Color.FromArgb(0x66, 0x66, 0x66) };
    private readonly ToolTip _tip = ClientToolTips.Attach(new());

    /// <summary>立即穿戴：(目标宠物下标, 选项)。</summary>
    public event Action<int, EquipWish>? WearRequested;
    public event Action? BagOffRequested;
    public event Action? StorageOffRequested;

    public EquipForm()
    {
        Text = "天机 · 装备管理";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        // 字号只由 UiScaling 放大一次；磅字体在 DPI 感知下还会被系统再放大。
        AutoScaleMode = AutoScaleMode.None;
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        ClientSize = new Size(428, 222);

        Row("目标宠物:", _pet, 12, 12);
        Row("附加属性:", _special, 244, 12);
        Row("武器类型:", _weapon, 12, 46);
        Row("防具类型:", _armor, 244, 46);
        foreach (var (n, _) in Specials) _special.Items.Add(n);
        _weapon.Items.AddRange(new object[] { "物攻", "魔攻" });
        _armor.Items.AddRange(new object[] { "物防", "魔防" });
        _special.SelectedIndex = 2;
        _weapon.SelectedIndex = 1;
        _armor.SelectedIndex = 1;

        // 物攻宠 = 物攻 + 物防，魔攻宠 = 魔攻 + 魔防；附加属性不动。天机按种族值物攻 / 魔攻谁高判断（4 只对照全中）。
        _pet.SelectedIndexChanged += (_, _) => ApplyPetTendency();
        _tip.SetToolTip(_weapon, "切换目标宠物时自动按宠物的物攻 / 魔攻倾向选好，也可以手动改");

        Controls.Add(new Label { Text = "允许脱卸:", AutoSize = true, Location = new Point(12, 86) });
        _fromStorage.Location = new Point(84, 84);
        _fromBagBack.Location = new Point(176, 84);
        _fromAll.Location = new Point(268, 84);
        Controls.AddRange(new Control[] { _fromStorage, _fromBagBack, _fromAll });
        _tip.SetToolTip(_fromStorage, "可以把仓库宠物身上的装备拆下来给目标穿");
        _tip.SetToolTip(_fromBagBack, "可以拆背包里除首发、目标以外宠物身上的装备");
        _tip.SetToolTip(_fromAll, "任何宠物身上的装备都可以拆（包括背包首发）");

        _wear.Location = new Point(12, 116);
        _bagOff.Location = new Point(159, 116);
        _storeOff.Location = new Point(306, 116);
        Controls.AddRange(new Control[] { _wear, _bagOff, _storeOff });
        _tip.SetToolTip(_wear, "武器 / 防具按上面的类型挑，饰品不分类型；附加属性对上的优先，其次看基础数值");

        _status.Location = new Point(12, 156);
        _status.Text = "选好目标宠物和属性，点「立即穿戴」；战斗中不能操作。";
        Controls.Add(_status);

        _wear.Click += (_, _) =>
        {
            if (_pet.SelectedIndex < 0) { SetStatus("背包里没有宠物（先点「刷新背包」）"); return; }
            WearRequested?.Invoke(_pet.SelectedIndex, new EquipWish(
                _weapon.SelectedIndex == 0 ? 1 : 3,
                _armor.SelectedIndex == 0 ? 2 : 4,
                Specials[Math.Max(0, _special.SelectedIndex)].Id,
                _fromStorage.Checked, _fromBagBack.Checked, _fromAll.Checked));
        };
        _bagOff.Click += (_, _) => BagOffRequested?.Invoke();
        _storeOff.Click += (_, _) => StorageOffRequested?.Invoke();

        UiScaling.ApplyForm(this, UiScaling.Current);
        TjTheme.DarkForm(this);
    }

    private void Row(string label, Control box, int x, int y)
    {
        Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(x, y + 4) });
        box.Location = new Point(x + 64, y);
        Controls.Add(box);
    }

    /// <summary>背包宠物（按出战顺序）+ 是否魔攻宠；尽量保留之前选中的那只。</summary>
    public void SetPets(IReadOnlyList<(string Name, bool Magic)> pets)
    {
        var keep = _pet.SelectedIndex;
        _pet.Items.Clear();
        _magic.Clear();
        for (int i = 0; i < pets.Count; i++)
        {
            _pet.Items.Add($"{i + 1}.{pets[i].Name}");
            _magic.Add(pets[i].Magic);
        }
        if (_pet.Items.Count > 0) _pet.SelectedIndex = keep >= 0 && keep < _pet.Items.Count ? keep : 0;
        ApplyPetTendency();   // 下标没变时 SelectedIndexChanged 不一定触发，这里再套一次
    }

    private void ApplyPetTendency()
    {
        int i = _pet.SelectedIndex;
        if (i < 0 || i >= _magic.Count) return;
        int idx = _magic[i] ? 1 : 0;   // 下拉顺序：0 物攻 / 物防，1 魔攻 / 魔防
        _weapon.SelectedIndex = idx;
        _armor.SelectedIndex = idx;
    }

    public void SetBusy(bool busy)
    {
        _wear.Enabled = _bagOff.Enabled = _storeOff.Enabled = !busy;
        if (busy) SetStatus("执行中，请稍候……");
    }

    public void SetStatus(string text)
    {
        _status.Text = text;
        _tip.SetToolTip(_status, text);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }   // 关闭 = 收起
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tip.Dispose();
        base.Dispose(disposing);
    }
}
