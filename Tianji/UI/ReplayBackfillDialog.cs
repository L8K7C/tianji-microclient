using System.Drawing;
using System.Windows.Forms;
using Tianji.Core.Replay;

namespace Tianji.UI;

internal sealed class ReplayBackfillDialog : Form
{
    private readonly CheckedListBox _accounts = new() { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
    private readonly Label _state = new() { Dock = DockStyle.Bottom, Height = 52, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _start = new() { Text = "保存设置", Width = 104, Height = 32 };
    private readonly Button _all = new() { Text = "全选", Width = 84, Height = 32 };
    private readonly ReplayAccount[] _archives;
    private readonly string _root;


    internal ReplayBackfillDialog(ReplayAccount[] archives, string root, Dictionary<uint, bool> decisions)
    {
        _archives = archives;
        _root = root;
        Text = "天机 · 历史对战自动同步";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(510, 440);
        MinimumSize = new Size(490, 365);
        Padding = new Padding(14);
        StartPosition = FormStartPosition.CenterScreen;
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 116,
            Text = "勾选即同意天机在每次启动时自动将所选账号的全部历史天梯、系别和自由对战回放上传到天机服务器，含双方 QQ、昵称、阵容和战斗记录。仅选择你有权分享的账号。\r\n不含导入文件、野怪、NPC 和录屏。旧版本没有上传回执，首次可能重复。可在回放助手的管理录制中关闭。"
        };
        foreach (var account in archives)
            _accounts.Items.Add($"QQ {account.Id}  {account.Nickname}", decisions.GetValueOrDefault(account.Id));
        if (_accounts.CheckedItems.Count == archives.Length) _all.Text = "取消全选";
        _state.Text = "取消勾选并保存即可停止对应账号的历史同步。\r\n" + ReplayAutoSync.Status;
        _all.Click += (_, _) =>
        {
            bool value = _accounts.CheckedItems.Count != archives.Length;
            for (int i = 0; i < archives.Length; i++) _accounts.SetItemChecked(i, value);
        };
        _accounts.ItemCheck += (_, e) =>
        {
            int count = _accounts.CheckedItems.Count + (e.NewValue == CheckState.Checked ? 1 : -1);
            _all.Text = count == archives.Length ? "取消全选" : "全选";
        };
        _start.Click += (_, _) => SaveSelection();
        var decline = new Button { Text = "全部关闭", Width = 96, Height = 32 };
        decline.Click += (_, _) => { _accounts.ClearSelected(); for (int i = 0; i < archives.Length; i++) _accounts.SetItemChecked(i, false); SaveSelection(); };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange([_start, _all, decline]);
        Controls.AddRange([_accounts, hint, _state, actions]);
        TjTheme.DarkForm(this);
        HandleCreated += (_, _) => AppearanceTheme.ApplyTitleBar(this, TjTheme.Dark);
    }

    private void SaveSelection()
    {
        try
        {
            var selected = _accounts.CheckedIndices.Cast<int>().Select(i => _archives[i].Id).ToHashSet();
            ReplayAutoSync.Apply(_root, _archives.ToDictionary(x => x.Id, x => selected.Contains(x.Id)));
            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _state.Text = "未能保存自动同步设置，请稍后重试。";
        }
    }
}
