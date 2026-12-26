using System.Text;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Replay;

namespace Tianji.UI;

internal sealed class LadderHistoryForm : ClientSurfaceForm
{
    private readonly CombatCatalog? _catalog;
    private readonly Func<bool> _isCurrentAccount;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _detailLoad;
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, MultiSelect = false,
        FullRowSelect = true, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly TextBox _detail = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, MaxLength = 0,
        ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window,
    };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _refresh = new() { Text = "刷新", AutoSize = true };

    internal uint Account { get; }

    internal LadderHistoryForm(uint account, CombatCatalog? catalog, Func<bool> isCurrentAccount)
    {
        Account = account;
        _catalog = catalog;
        _isCurrentAccount = isCurrentAccount;
        Text = "天机回影 · 本机天梯战绩";
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(920, 560);
        MinimumSize = new Size(700, 380);
        ShowInTaskbar = false;
        MinimizeBox = false;

        var layout = new ClientGlassTablePanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 2,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var toolbar = new ClientGlassTablePanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.Controls.Add(_status, 0, 0);
        toolbar.Controls.Add(_refresh, 1, 0);
        layout.Controls.Add(toolbar, 0, 0);
        layout.SetColumnSpan(toolbar, 2);

        _list.Columns.Add("开战时间");
        _list.Columns.Add("对手昵称");
        _list.Columns.Add("对手账号");
        _list.SizeChanged += (_, _) => SizeColumns();
        layout.Controls.Add(_list, 0, 1);
        layout.Controls.Add(_detail, 1, 1);
        SizeColumns();

        Shown += async (_, _) => await ReloadAsync();
        _refresh.Click += async (_, _) => await ReloadAsync();
        _list.SelectedIndexChanged += async (_, _) => await LoadSelectionAsync();
        TjTheme.DarkForm(this);
        HandleCreated += (_, _) => AppearanceTheme.ApplyTitleBar(this, TjTheme.Dark);
    }

    private void SizeColumns()
    {
        int width = Math.Max(0, _list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);
        _list.Columns[0].Width = width * 43 / 100;
        _list.Columns[2].Width = width * 23 / 100;
        _list.Columns[1].Width = width - _list.Columns[0].Width - _list.Columns[2].Width;
    }

    private async Task ReloadAsync()
    {
        if (!_isCurrentAccount()) { Close(); return; }
        var token = _lifetime.Token;
        _refresh.Enabled = false;
        _status.Text = "正在读取本机天梯录制…";
        _detailLoad?.Cancel();
        _list.Items.Clear();
        _detail.Text = "选择一局查看双方阵容与出招。";
        try
        {
            string root = BattleRecorder.RootDir;
            string? active = BattleRecorder.CurrentPath;
            var matches = await Task.Run(() => LadderHistory.ReadIndex(root, active, Account, token), token);
            if (!CanShow(token)) return;
            _list.BeginUpdate();
            try
            {
                foreach (var match in matches)
                    _list.Items.Add(new ListViewItem([FormatTime(match), PlayerName(match.OpponentName), match.Opponent.ToString()])
                    {
                        Tag = match,
                    });
            }
            finally { _list.EndUpdate(); }
            _status.Text = matches.Count == 0 ? "暂无本机天梯战绩。回放助手开启录制和天梯范围后，新对局会保存。"
                : $"本机录制 · {matches.Count} 场天梯 · 选择一局查看详情";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (CanShow(token)) _status.Text = "本机录制目录暂不可读，请重试。";
        }
        finally { if (!IsDisposed) _refresh.Enabled = true; }
    }

    private async Task LoadSelectionAsync()
    {
        _detailLoad?.Cancel();
        if (_lifetime.IsCancellationRequested) return;
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not LadderHistory.Match match)
        {
            _detail.Text = "选择一局查看双方阵容与出招。";
            return;
        }

        using var load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _detailLoad = load;
        var token = load.Token;
        _detail.Text = "正在读取这局的记录…";
        try
        {
            var text = await Task.Run(() => LadderHistory.ReadDetail(match, token) is { } detail
                ? FormatDetail(match, detail) : "这局的录制已变化，请刷新列表。", token);
            if (CanShow(token)) _detail.Text = text;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (CanShow(token)) _detail.Text = "这局的录制暂不可读，可能已删除。请刷新列表。";
        }
        finally { if (ReferenceEquals(_detailLoad, load)) _detailLoad = null; }
    }

    private bool CanShow(CancellationToken token)
    {
        if (token.IsCancellationRequested || IsDisposed || Disposing) return false;
        if (_isCurrentAccount()) return true;
        Close();
        return false;
    }

    private string FormatDetail(LadderHistory.Match match, LadderHistory.Detail detail)
    {
        var text = new StringBuilder();
        string result = detail.Result switch
        {
            1 => "负", 2 => "胜", 3 => "逃跑", null => "未记录结算", _ => "已结束，结果未识别",
        };
        text.AppendLine($"开战  {FormatTime(match)}");
        text.Append($"结果  {result}");
        if (detail.LastRound is { } round) text.Append($"　已记录至第 {round} 回合");
        text.AppendLine().AppendLine().AppendLine("开战阵容");
        AppendTeam(text, "我方", detail.Opening.MyInfo);
        AppendTeam(text, "对方", detail.Opening.RivalInfo);

        text.AppendLine("逐回合动作（来自本机录制的结算记录）");
        uint? previous = null;
        foreach (var move in detail.Moves)
        {
            bool mine = move.Player == match.Account;
            var side = mine ? detail.Opening.MyInfo : detail.Opening.RivalInfo;
            string? action = move.Kind switch
            {
                CombatSession.SkillTypeSkill or 5 when move.Value != 0 => "使用 " + SkillName(move.Value) +
                    (move.Miss ? "（未命中）" : move.Critical ? "（暴击）" : ""),
                CombatSession.SkillTypeChangeSpirit => "换上 " + SlotName(side, (int)move.Value),
                CombatSession.SkillTypeUseItem => "使用道具 " + (_catalog?.Item(move.Value)?.Name ?? $"#{move.Value}"),
                CombatSession.SkillTypeEscape => "逃跑",
                _ => null,
            };
            if (action is null) continue;
            if (previous != move.Round)
            {
                text.AppendLine().AppendLine($"第 {move.Round} 回合");
                previous = move.Round;
            }
            text.AppendLine($"  {(mine ? "我方" : "对方")} {SlotName(side, move.Slot)} · {action}");
        }
        if (previous is null) text.AppendLine("没有可显示的动作。");
        return text.ToString();
    }

    private void AppendTeam(StringBuilder text, string label, ObjCombatInfo player)
    {
        text.AppendLine($"{label}  {PlayerName(player.NickName)}（{player.Id}）　守护兽精力 +{player.Guardian.Energy}");
        foreach (var pet in player.Spirits)
        {
            text.AppendLine($"  {pet.Index}. {PetName(pet.Id)}　Lv.{pet.Level}　HP {pet.CurHp}/{pet.MaxHp}");
            if (pet.Skills.Count > 0)
                text.AppendLine("     " + string.Join(" / ", pet.Skills.Select(skill => $"{SkillName(skill.Id)}（PP {skill.PpLeft}）")));
        }
        text.AppendLine();
    }

    private string SlotName(ObjCombatInfo player, int slot) =>
        player.Spirits.FirstOrDefault(pet => pet.Index == slot) is { } pet ? $"{slot}号 {PetName(pet.Id)}"
        : slot > 0 ? $"{slot}号位" : "";

    private string PetName(uint id) => _catalog?.Spirit(id)?.Name ?? $"#{id}";
    private string SkillName(uint id) => _catalog?.Skill(id)?.Name ?? $"#{id}";
    private static string PlayerName(string name) => string.IsNullOrWhiteSpace(name) ? "昵称未记录" : name.ReplaceLineEndings(" ");
    private static string FormatTime(LadderHistory.Match match) => match.OpenedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "时间未记录";

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
