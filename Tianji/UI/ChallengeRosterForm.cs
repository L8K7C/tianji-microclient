using System.Globalization;
using Tianji.Core.Replay;
using Tianji.Core.Server;

namespace Tianji.UI;

/// <summary>
/// 「屏蔽名单」窗口：只展示服务端下发的共享黑名单（只读）。
/// 本地不再提供可编辑名单——判定一律以服务端名单为准，避免各人一套标准。
/// </summary>
internal sealed class ChallengeRosterForm : ClientSurfaceForm
{
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, ShowItemToolTips = true };
    private readonly Label _summary = new();
    private readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "按 QQ 号或游戏名字搜索", AccessibleName = "按 QQ 号或游戏名字搜索" };
    private readonly Button _refresh = new() { Text = "同步名单", AutoSize = true };
    private readonly List<(uint Uin, string Details)> _entries = new();
    private Dictionary<uint, string> _names = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SharedDataPermit? _permit;
    private readonly Func<uint, string?> _localName;
    private string _syncStatus = "本地缓存";
    private DateTime? _cacheStamp;

    public ChallengeRosterForm(SharedDataPermit? permit, Func<uint, string?> localName)
    {
        _permit = permit;
        _localName = localName;
        Text = "屏蔽名单 · 天机微端";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(460, 380);
        MinimumSize = new Size(400, 320);
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9F);

        var head = new Label
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(10, 8, 10, 0),
            Text = "开启「黑名单避让」后，天机会拦截名单内玩家发来和你发给他们的自由对战邀请。",
        };

        _summary.Dock = DockStyle.Top;
        _summary.Height = 24;
        _summary.Padding = new Padding(10, 2, 10, 0);
        _summary.ForeColor = SystemColors.GrayText;

        _list.Dock = DockStyle.Fill;
        _list.Columns.Add("QQ 号", 104);
        var nicknameColumn = _list.Columns.Add("洛克ID（游戏名字）", 205);
        _list.Columns.Add("屏蔽原因", 95);
        _list.ClientSizeChanged += (_, _) => nicknameColumn.Width = Math.Max(120,
            _list.ClientSize.Width - _list.Columns[0].Width - _list.Columns[2].Width - SystemInformation.VerticalScrollBarWidth - 4);
        _list.BorderStyle = BorderStyle.FixedSingle;
        _list.TabStop = true;
        _search.TextChanged += (_, _) => ShowMatches();

        var bar = new ClientGlassFlowPanel
        {
            Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8), WrapContents = false,
        };
        _refresh.Click += async (_, _) => await RefreshAsync();
        var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.Cancel };
        bar.Controls.AddRange(new Control[] { _refresh, close });

        Controls.Add(_list);
        Controls.Add(_summary);
        Controls.Add(_search);
        Controls.Add(head);
        Controls.Add(bar);
        CancelButton = close;

        LoadLocal();
        var cacheTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        cacheTimer.Tick += (_, _) =>
        {
            if (_permit?.Revoked.IsCancellationRequested == true && _names.Count > 0)
            {
                _names.Clear();
                ShowMatches();
            }
            if (_refresh.Enabled) LoadLocal(onlyIfChanged: true);
        };
        Shown += async (_, _) => { cacheTimer.Start(); await RefreshAsync(); };
        FormClosed += (_, _) => cacheTimer.Stop();
        Disposed += (_, _) => { cacheTimer.Dispose(); _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    private void LoadLocal(bool onlyIfChanged = false)
    {
        try
        {
            var path = SharedBlacklist.FilePath;
            var info = new FileInfo(path);
            DateTime? stamp = info.Exists ? info.LastWriteTimeUtc : null;
            if (onlyIfChanged && _cacheStamp == stamp) return;
            var lines = stamp.HasValue ? File.ReadAllLines(path) : Array.Empty<string>();
            _entries.Clear();
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int cut = line.IndexOfAny(new[] { ' ', '\t', ',' });
                var id = cut < 0 ? line : line[..cut];
                if (!uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out uint uin) || uin == 0) continue;
                string details = cut < 0 ? "" : line[(cut + 1)..].Trim();
                if (details.StartsWith("stall ", StringComparison.Ordinal)) details = "卡加载 " + details[6..];
                else if (details.StartsWith("fleet ", StringComparison.Ordinal)) details = "车队 " + details[6..];
                else if (details.StartsWith("delay ", StringComparison.Ordinal)) details = "卡秒 " + details[6..];
                _entries.Add((uin, details));
            }
            _cacheStamp = stamp;
            if (onlyIfChanged) _syncStatus = stamp.HasValue ? "后台已同步" : "本地缓存";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _syncStatus = "本地名单读取失败"; }
        ShowMatches();
    }

    private void ShowMatches()
    {
        string query = _search.Text.Trim();
        string? selected = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Name : null;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var entry in _entries)
            {
                string id = entry.Uin.ToString(CultureInfo.InvariantCulture);
                string? name = _permit?.Revoked.IsCancellationRequested == false ? _names.GetValueOrDefault(entry.Uin) : null;
                name ??= _localName(entry.Uin);
                if (!id.Contains(query, StringComparison.Ordinal) && name?.Contains(query, StringComparison.OrdinalIgnoreCase) != true) continue;
                var row = new ListViewItem(new[] { id, string.IsNullOrWhiteSpace(name) ? "暂无昵称" : name, entry.Details })
                    { Name = id, ToolTipText = name ?? "" };
                _list.Items.Add(row);
                if (id == selected) row.Selected = true;
            }
        }
        finally { _list.EndUpdate(); }
        string lastSync = _cacheStamp is DateTime stamp ? $" · {stamp.ToLocalTime():HH:mm:ss}" : "";
        _summary.Text = $"{_syncStatus}{lastSync} · 共 {_entries.Count} 条" + (query.Length > 0 ? $" · 匹配 {_list.Items.Count} 条" : "");
    }

    private async Task RefreshAsync()
    {
        if (!_refresh.Enabled) return;
        _refresh.Enabled = false;
        _syncStatus = "正在同步";
        ShowMatches();
        bool success;
        if (_permit is { } permit && !permit.Revoked.IsCancellationRequested)
        {
            var names = await SharedBlacklist.RefreshRosterAsync(permit, _lifetime.Token);
            success = names is not null;
            if (names is not null && !permit.Revoked.IsCancellationRequested) _names = names;
        }
        else success = await SharedBlacklist.RefreshAsync(_lifetime.Token) >= 0;
        if (IsDisposed) return;
        _refresh.Enabled = true;
        _syncStatus = success ? "同步完成" : "同步失败，显示本地缓存";
        LoadLocal();
    }
}
