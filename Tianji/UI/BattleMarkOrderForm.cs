using System.Drawing;
using System.Windows.Forms;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

internal sealed class BattleMarkOrderForm : ClientSurfaceForm
{
    internal List<string> ResultOrder { get; private set; } = new();
    internal List<string> ResultGroupOrder { get; private set; } = new();
    internal List<string> ResultCounterOrder { get; private set; } = new();
    internal Dictionary<string, bool>? ResultGroupVisibility { get; private set; }
    internal List<string> ResultSummaryOrder { get; private set; } = new();
    internal Dictionary<string, bool> ResultSummaryVisibility { get; private set; } = new(StringComparer.Ordinal);

    internal BattleMarkOrderForm(AppConfig config, Func<TeamPet[]?>? readTeam = null)
    {
        Text = "天机 · 标记显示顺序";
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(520, 480);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = TjTheme.Pane;
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        var groups = new BattleMarkGroupedOrderPane(config, groupsMode: true,
            groupVisibility: config.MarkGroupVisibility) { Dock = DockStyle.Fill };
        var counters = new BattleMarkGroupedOrderPane(config, groupsMode: false, readTeam: readTeam) { Dock = DockStyle.Fill };
        var summary = new BattleSummaryOrderPane(config.BattleSummaryOrder, config.BattleSummaryVisibility);
        var tabs = new TabControl { Bounds = new Rectangle(8, 8, 504, 424) };
        var groupPage = new TabPage("图标类型排序") { BackColor = BackColor };
        var counterPage = new TabPage("天机计数排序") { BackColor = BackColor };
        var summaryPage = new TabPage("摘要设置") { BackColor = BackColor };
        groupPage.Controls.Add(groups); counterPage.Controls.Add(counters); summaryPage.Controls.Add(summary);
        tabs.TabPages.AddRange([groupPage, counterPage, summaryPage]);
        ClientTransition.HookTabs(tabs);
        var apply = new Button { Text = "应用", Bounds = new Rectangle(318, 442, 90, 28) };
        var cancel = new Button { Text = "取消", Bounds = new Rectangle(418, 442, 90, 28), DialogResult = DialogResult.Cancel };
        apply.Click += (_, _) =>
        {
            ResultGroupOrder = groups.SaveGroups();
            ResultCounterOrder = counters.SaveCounters();
            ResultOrder = groups.Save(ResultCounterOrder);
            ResultGroupVisibility = groups.SaveVisibility();
            ResultSummaryOrder = summary.Save();
            ResultSummaryVisibility = summary.SaveVisibility();
            DialogResult = DialogResult.OK;
        };
        Controls.AddRange([tabs, apply, cancel]);
        AcceptButton = apply; CancelButton = cancel;
        var desktop=Screen.FromControl(Form.ActiveForm??this).WorkingArea;
        float fit=Math.Min((desktop.Width-40f)/ClientSize.Width,(desktop.Height-70f)/ClientSize.Height);
        UiScaling.ApplyForm(this, Math.Min(UiScaling.Current,Math.Max(.5f,fit)));
        TjTheme.DarkControls(this);
    }

}
