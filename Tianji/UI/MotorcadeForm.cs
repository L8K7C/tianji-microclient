using System.Globalization;
using System.Text;
using Tianji.Core.Diag;

namespace Tianji.UI;

internal sealed class MotorcadeForm : ClientSurfaceForm
{
    private static readonly string[] AttendanceHeaders =
        ["序号", "账号", "QQ", "当前段位", "最高段位", "胜场/总场", "负场", "其他结算", "状态"];

    private readonly DataGridView _windows = CreateGrid("窗口", "账号", "QQ", "状态", "阵容检查");
    private readonly DataGridView _attendance = CreateGrid(AttendanceHeaders);
    private readonly DataGridView _roster = CreateGrid("账号", "QQ");
    private readonly RichTextBox _log = CreateLog();
    private readonly DateTimePicker _date = new() { Format = DateTimePickerFormat.Short, Width = 116 };
    private readonly TextBox _qq = new() { PlaceholderText = "QQ 号码", MaxLength = 10, Width = 125 };
    private readonly TextBox _name = new() { PlaceholderText = "本地备注", MaxLength = 48, Width = 160 };
    private readonly Label _summary = new() { AutoSize = true, Margin = new Padding(10, 9, 0, 0) };
    private readonly Label _windowSummary = new() { AutoSize = true, Margin = new Padding(4, 9, 0, 0) };
    private readonly Button _export = new() { Text = "导出 CSV", AutoSize = true, Enabled = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 2000 };
    private readonly List<(int Slot, uint Account, string Text, Color Color)> _logs = [];
    private readonly Dictionary<(int Slot, uint Account), (Form Form, RichTextBox Log)> _logWindows = new();
    private Dictionary<uint, string> _members = new();
    private Dictionary<uint, LocalMotorcade.Totals> _totals = new();
    private MotorcadeWindow[] _current = [];
    private string[][] _rows = [];
    private CancellationTokenSource? _historyLoad;
    private readonly Action<Tianji.Core.Motorcade.MotorcadeAuto.Options>? _startMotorcade;
    private readonly Func<bool>? _startFarm;
    private readonly Func<Task<string>>? _claimLedger;
    private int _rosterVersion;
    private bool _attendanceReady;
    private bool _readingWindows;
    private bool _closing;

    public MotorcadeForm(Action<Tianji.Core.Motorcade.MotorcadeAuto.Options>? startMotorcade = null,
        Func<bool>? startFarm = null, Func<Task<string>>? claimLedger = null)
    {
        _startMotorcade = startMotorcade;
        _startFarm = startFarm;
        _claimLedger = claimLedger;
        Text = "车队管理 · 天机微端";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1160, 535);
        MinimumSize = new Size(760, 405);
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;

        var content = new ClientGlassPanel { Dock = DockStyle.Fill };
        var navigation = new ClientGlassFlowPanel
        {
            Dock = DockStyle.Left, Width = 112, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(8)
        };
        var windowsPage = new ClientGlassPanel { Dock = DockStyle.Fill };
        var attendancePage = new ClientGlassPanel { Dock = DockStyle.Fill };
        var rosterPage = new ClientGlassPanel { Dock = DockStyle.Fill };
        content.Controls.AddRange([windowsPage, attendancePage, rosterPage]);
        navigation.Controls.AddRange([
            Button("窗口状态", windowsPage.BringToFront),
            Button("考勤表", attendancePage.BringToFront),
            Button("队伍名单", rosterPage.BringToFront)
        ]);
        Controls.Add(content);
        Controls.Add(navigation);
        windowsPage.BringToFront();

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(_windows);
        split.Panel2.Controls.Add(_log);
        windowsPage.Controls.Add(split);
        windowsPage.Controls.Add(Toolbar(_windowSummary, Button("浮窗日志", OpenLogWindow),
            Button("开始车队", OnStartMotorcadeClicked),
            Button("农场一轮", OnStartFarmClicked),
            Button("魔法账本", OnClaimLedgerClicked)));
        _windows.SelectionChanged += (_, _) => RefreshLog();
        _windows.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenLogWindow(); };

        attendancePage.Controls.Add(_attendance);
        attendancePage.Controls.Add(Toolbar(_date, Button("刷新考勤", async () => await LoadAttendanceAsync()),
            _export, _summary));
        _date.ValueChanged += async (_, _) => await LoadAttendanceAsync();
        _export.Click += (_, _) => ExportAttendance();

        rosterPage.Controls.Add(_roster);
        rosterPage.Controls.Add(Toolbar(_qq, _name, Button("保存成员", () => EditMember(false)),
            Button("移除成员", () => EditMember(true))));
        _roster.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0 || _roster.Rows[e.RowIndex].Tag is not uint account) return;
            _qq.Text = account.ToString(CultureInfo.InvariantCulture);
            _name.Text = _members[account];
        };

        _timer.Tick += async (_, _) => await ReadWindowsAsync();
        Shown += async (_, _) =>
        {
            split.SplitterDistance = split.Height * 3 / 5;
            _windowSummary.Text = "正在读取本机窗口…";
            _timer.Start();
            await Task.WhenAll(ReadWindowsAsync(), LoadAttendanceAsync());
        };
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _closing = true;
        _timer.Dispose();
        _historyLoad?.Cancel();
        base.OnFormClosed(e);
    }

    private async Task ReadWindowsAsync()
    {
        if (_readingWindows || _closing) return;
        _readingWindows = true;
        try
        {
            MotorcadeWindow[] rows = await MotorcadeWindowFeed.ReadAsync();
            if (_closing) return;
            _windowSummary.Text = $"本机窗口 {rows.Length} 个 · 双击一行打开状态日志";
            if (_current.SequenceEqual(rows)) return;

            foreach (var old in _current)
                if (!rows.Any(row => row.Slot == old.Slot && row.Account == old.Account)) AddLog(old, "窗口已离开");
            foreach (var row in rows)
            {
                var old = _current.FirstOrDefault(p => p.Slot == row.Slot && p.Account == row.Account);
                if (old?.Status != row.Status) AddLog(row, row.Status);
                if (old?.Lineup != row.Lineup) AddLog(row, row.Lineup);
            }
            _current = rows;
            RenderWindows();
            RenderAttendance();
        }
        finally { _readingWindows = false; }
    }

    private void RenderWindows()
    {
        var selected = _windows.CurrentRow?.Tag as MotorcadeWindow;
        _windows.Rows.Clear();
        foreach (var row in _current)
        {
            int index = _windows.Rows.Add($"窗口 {row.Slot}", NameOf(row.Account, row),
                row.Account == 0 ? "—" : row.Account.ToString(CultureInfo.InvariantCulture), row.Status, row.Lineup);
            _windows.Rows[index].Tag = row;
            if (row.Slot == selected?.Slot) _windows.CurrentCell = _windows.Rows[index].Cells[0];
        }
        RefreshLog();
    }

    private void AddLog(MotorcadeWindow row, string message)
    {
        Color color = message switch
        {
            "战斗中" or "已结束" => Color.LightGreen,
            "匹配中" or "窗口已离开" => Color.Khaki,
            _ => Color.Gainsboro
        };
        _logs.Add((row.Slot, row.Account, $"[{DateTime.Now:HH:mm:ss}] {message}", color));
        if (_logs.Count > 240) _logs.RemoveAt(0);
        if (_logWindows.TryGetValue((row.Slot, row.Account), out var window))
            ShowLog(window.Log, row.Slot, row.Account);
    }

    private void RefreshLog()
    {
        if (_windows.CurrentRow?.Tag is MotorcadeWindow row) ShowLog(_log, row.Slot, row.Account);
        else _log.Text = "选择一个窗口查看本次打开车队页后的状态记录。";
    }

    private void ShowLog(RichTextBox log, int slot, uint account)
    {
        log.Clear();
        foreach (var entry in _logs)
        {
            if (entry.Slot != slot || entry.Account != account) continue;
            log.SelectionColor = entry.Color;
            log.AppendText(entry.Text + Environment.NewLine);
        }
        log.SelectionStart = log.TextLength;
        log.ScrollToCaret();
    }

    private void OpenLogWindow()
    {
        if (_windows.CurrentRow?.Tag is not MotorcadeWindow row) return;
        var key = (row.Slot, row.Account);
        if (_logWindows.TryGetValue(key, out var existing))
        {
            existing.Form.Activate();
            return;
        }
        var form = new ClientSurfaceForm
        {
            Text = $"窗口 {row.Slot} · {NameOf(row.Account, row)}",
            ClientSize = new Size(400, 230), ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent
        };
        var log = CreateLog();
        form.Controls.Add(log);
        form.FormClosed += (_, _) => _logWindows.Remove(key);
        _logWindows.Add(key, (form, log));
        ShowLog(log, row.Slot, row.Account);
        form.Show(this);
    }

    private async Task LoadAttendanceAsync()
    {
        if (_closing) return;
        _historyLoad?.Cancel();
        using var load = new CancellationTokenSource();
        _historyLoad = load;
        DateTime day = _date.Value.Date;
        int rosterVersion = _rosterVersion;
        _attendanceReady = false;
        _rows = [];
        _attendance.Rows.Clear();
        _export.Enabled = false;
        _summary.Text = "正在读取本机对局录制…";
        try
        {
            var data = await Task.Run(() => (Totals: LocalMotorcade.ReadResults(day, load.Token),
                Members: LocalMotorcade.ReadMembers()), load.Token);
            if (_closing || load.IsCancellationRequested) return;
            if (rosterVersion == _rosterVersion) _members = data.Members;
            _totals = data.Totals;
            RenderRoster();
            RenderWindows();
            _attendanceReady = true;
            RenderAttendance();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_closing && !load.IsCancellationRequested)
            {
                _summary.Text = "读取失败，请重试。";
            }
        }
        finally { if (ReferenceEquals(_historyLoad, load)) _historyLoad = null; }
    }

    private void RenderAttendance()
    {
        if (!_attendanceReady) return;
        var live = _current.Where(row => row.Account != 0).GroupBy(row => row.Account)
            .ToDictionary(group => group.Key, group => group.First());
        var accounts = _members.Keys.Union(_totals.Keys).Union(live.Keys).Order().ToArray();
        _rows = new string[accounts.Length][];
        _attendance.Rows.Clear();
        for (int i = 0; i < accounts.Length; i++)
        {
            uint account = accounts[i];
            var window = live.GetValueOrDefault(account);
            var total = _totals.GetValueOrDefault(account);
            _rows[i] = [(i + 1).ToString(), NameOf(account, window), account.ToString(CultureInfo.InvariantCulture),
                string.IsNullOrEmpty(window?.Rank) ? "—" : window.Rank,
                string.IsNullOrEmpty(window?.PeakRank) ? "—" : window.PeakRank,
                $"{total.Wins}/{total.Total}", total.Losses.ToString(), total.Other.ToString(), window?.Status ?? "未连接"];
            _attendance.Rows.Add(_rows[i]);
        }
        _summary.Text = $"共 {_rows.Length} 个账号 · 仅统计本机录制的完整结算";
        _export.Enabled = _rows.Length > 0;
    }

    private string NameOf(uint account, MotorcadeWindow? row)
    {
        if (_members.TryGetValue(account, out var name) && name.Length > 0) return name;
        return string.IsNullOrWhiteSpace(row?.Name) ? "—" : row.Name;
    }

    private void RenderRoster()
    {
        _roster.Rows.Clear();
        foreach (var pair in _members.OrderBy(pair => pair.Key))
        {
            int index = _roster.Rows.Add(NameOf(pair.Key, null), pair.Key.ToString(CultureInfo.InvariantCulture));
            _roster.Rows[index].Tag = pair.Key;
        }
    }

    private void EditMember(bool remove)
    {
        if (!uint.TryParse(_qq.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint account) || account == 0)
        {
            ClientMessageBox.Show(this, "请输入有效的 QQ 号码。", Text);
            return;
        }
        try
        {
            LocalMotorcade.SaveMember(account, remove ? null : _name.Text.Trim());
            _rosterVersion++;
            _members = LocalMotorcade.ReadMembers();
            if (remove) { _qq.Clear(); _name.Clear(); }
            RenderRoster();
            RenderWindows();
            RenderAttendance();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ClientMessageBox.Show(this, "队伍名单保存失败，请重试。", Text);
        }
    }

    private void ExportAttendance()
    {
        if (!_attendanceReady || _rows.Length == 0) return;
        try
        {
            Directory.CreateDirectory(LocalMotorcade.ExportDirectory);
            using var dialog = new SaveFileDialog
            {
                Title = "导出本机考勤", Filter = "CSV 文件 (*.csv)|*.csv", DefaultExt = "csv",
                FileName = _date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv",
                InitialDirectory = LocalMotorcade.ExportDirectory
            };
            string[][] rows = _rows;
            if (dialog.ShowDialog(this) == DialogResult.OK)
                LocalMotorcade.Export(dialog.FileName, AttendanceHeaders, rows);
        }
        catch (EncoderFallbackException)
        {
            ClientMessageBox.Show(this, "某些账号名称含 GBK 无法表示的字符。可以在队伍名单中设置备注后重试。", Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ClientMessageBox.Show(this, "考勤导出失败，请检查目标文件是否正在使用。", Text);
        }
    }

    private static DataGridView CreateGrid(params string[] columns)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, RowHeadersVisible = false, MultiSelect = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        foreach (string label in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = label, SortMode = DataGridViewColumnSortMode.NotSortable });
        return grid;
    }

    private static RichTextBox CreateLog() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = RichTextBoxScrollBars.Vertical,
        BackColor = Color.FromArgb(34, 34, 34), ForeColor = Color.Gainsboro, DetectUrls = false
    };

    private static FlowLayoutPanel Toolbar(params Control[] controls)
    {
        var bar = new ClientGlassFlowPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(4), WrapContents = false };
        bar.Controls.AddRange(controls);
        return bar;
    }

    /// <summary>
    /// 真跑要按场次换 KeyValue，见 docs 里那份接入说明。
    /// </summary>
    private void OnStartMotorcadeClicked()
    {
        if (_startMotorcade is null)
        {
            ClientMessageBox.Show(this, "当前实例没有接入车队自动化。", Text);
            return;
        }
        _startMotorcade(new Tianji.Core.Motorcade.MotorcadeAuto.Options
        {
            KeyValue = 0u,
            Deadline = DateTime.Now,
            AllMembers = new HashSet<uint>(),
            MoleMembers = new HashSet<uint>(),
        });
        AddLog("已点「开始车队」，看状态栏与 %TEMP%\\tianji_battle.log");
    }

    private void OnStartFarmClicked()
    {
        if (_startFarm is null) { AddLog("当前实例没有接入农场。"); return; }
        AddLog(_startFarm.Invoke() ? "农场已开始，脱战状态下才会发" : "没法开始：正在战斗/匹配，或上一轮还没跑完");
    }

    private async void OnClaimLedgerClicked()
    {
        if (_claimLedger is null) { AddLog("当前实例没有接入魔法账本。"); return; }
        AddLog("魔法账本：请求中…");
        try { AddLog("魔法账本：" + await _claimLedger.Invoke()); }
        catch (Exception ex) { AddLog("魔法账本出错：" + ex.GetType().Name); }
    }

    private void AddLog(string message)
    {
        _log.SelectionStart = _log.TextLength;
        _log.AppendText($"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private static Button Button(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => action();
        return button;
    }
}
