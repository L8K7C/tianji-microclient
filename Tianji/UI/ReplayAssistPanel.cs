using System.Drawing;
using System.Windows.Forms;
using Tianji.Core.Replay;

namespace Tianji.UI;

/// <summary>
/// 回放助手。
/// 回放选项由 GameForm 在开始时读取，镜像在本地播放时生效。
/// </summary>
internal sealed class ReplayAssistPanel : UserControl
{
    private float _ui = 1f;
    private readonly ComboBox _accounts = new(), _list = new();
    private readonly ToolTip _tips = ClientToolTips.Attach(new());
    private sealed record ArchiveAccount(ReplayAccount Account, bool Current)
    {
        public override string ToString()
        {
            string label = Account.Nickname is { Length: > 0 } name ? $"{name}（QQ {Account.Id}）" : $"QQ {Account.Id}";
            return Current ? $"{label} · 当前登录" : label;
        }
    }
    private readonly CheckBox _record = new(), _mirror = new();
    private readonly Button _start = new(), _pause = new(), _stop = new(), _import = new(), _export = new(), _skip = new();
    private readonly Button _delete = new(), _clear = new(), _refresh = new();
    private readonly Label _state = new();
    private readonly Label _progressText = new();
    private readonly NumericUpDown _jumpTo = new();
    private readonly Button _jump = new();
    private int _round, _total;
    private readonly List<string> _files = new();
    private readonly List<string> _labels = new();
    private bool _updatingFiles;

    public event Action? RefreshRequested;
    public event Action<uint>? AccountSelected;
    public event Action<string, bool>? StartRequested;
    public event Action? PauseRequested;
    public event Action? StopRequested;
    public event Action? SkipRoundRequested;
    /// <summary>快进到第 N 回合（只能往后）。</summary>
    public event Action<int>? JumpRequested;
    internal bool MirrorSelected => _mirror.Checked;
    public event Action? ImportRequested;
    public event Action<string>? ExportRequested;
    public event Action<string>? DeleteRequested;
    /// <summary>打开「管理录制」：单独勾选或批量删除本机回放。</summary>
    public event Action? ManageRequested;
    public event Action<bool>? RecordChanged;
    /// <summary>录屏开关（对局录成 MP4，默认关）。</summary>
    public event Action<bool>? VideoChanged;
    public event Action? OpenVideosRequested;
    public event Action? StorageSettingsRequested;
    public event Action? LocalHistoryRequested;
    /// <summary>录屏设置变了：(帧率, 画质 0 流畅 / 1 高清 / 2 原画)。</summary>
    public event Action<int, int>? VideoOptionsChanged;
    private readonly ContextMenuStrip _videoMenu = new ThemedContextMenuStrip();
    private readonly ContextMenuStrip _sourceMenu = new ThemedContextMenuStrip();
    private int _videoFps = 24, _videoQuality;
    private readonly CheckBox _video = new();
    private readonly Button _videos = new();
    private bool _videoSilent;
    /// <summary>录制范围变了：(天梯, 系别, 自由, 野怪/NPC)。</summary>
    public event Action<bool, bool, bool, bool>? RangeChanged;
    private readonly CheckBox _ladder = new(), _element = new(), _free = new(), _wild = new();
    private readonly CheckBox _preserveMode=new();
    private readonly RadioButton _standardPets=new(),_simplePets=new(),_standardEffects=new(),_simpleEffects=new(),_noEffects=new();
    private readonly GroupBox _visualMode;
    private byte _visualModeValue=1;
    private bool _visualSilent;
    public event Action<int>? ReplayModeChanged;

    public string? SelectedFile => _list.SelectedIndex >= 0 && _list.SelectedIndex < _files.Count ? _files[_list.SelectedIndex] : null;

    /// <summary>当前账号下的回放（显示名, 路径），批量删除对话框用。</summary>
    public IReadOnlyList<(string Label, string Path)> FileItems =>
        _files.Select((path, i) => (i < _labels.Count ? _labels[i] : path, path)).ToList();
    internal string? SelectedAccountLabel => _accounts.SelectedItem?.ToString();
    internal ReplayAccount[] LocalArchives => _accounts.Items.Cast<ArchiveAccount>().Select(x => x.Account).ToArray();

    private static Font Small => UiFont.Pt("Microsoft YaHei UI", 8.5f);
    private static Font Tiny => UiFont.Pt("Microsoft YaHei UI", 8f);

    public ReplayAssistPanel(bool recording, bool ladder = true, bool element = true, bool free = true, bool video = false, bool wild = false,int replayMode=1)
    {
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = TjTheme.Pane;   // 页面底色统一 #F9F9F9
        Font = UiFont.Pt("Microsoft YaHei UI", 9f);
        Bounds = TjLayout.Content;

        var data = Group("战斗数据", 4, 198);
        data.Controls.Add(new Label { Text = "账号", Left = 8, Top = 19, Width = 32, Height = 19, Font = Tiny });
        _accounts.SetBounds(42, 15, 148, 23);
        _accounts.AccessibleName = "查看本机录像的账号";
        _accounts.DropDownStyle = ComboBoxStyle.DropDownList; _accounts.Font = Small;
        _accounts.DropDown += (_, _) =>
        {
            int longest = _accounts.Items.Cast<ArchiveAccount>()
                .Select(item => TextRenderer.MeasureText(item.ToString(), _accounts.Font, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width).DefaultIfEmpty(0).Max();
            _accounts.DropDownWidth = Math.Clamp(longest + SystemInformation.VerticalScrollBarWidth + 8,
                _accounts.Width, Math.Max(_accounts.Width, Screen.FromControl(_accounts).WorkingArea.Width));
        };
        _accounts.SelectedIndexChanged += (_, _) => _tips.SetToolTip(_accounts, _accounts.SelectedItem?.ToString());
        _accounts.SelectionChangeCommitted += (_, _) =>
        {
            if (_accounts.SelectedItem is ArchiveAccount item) AccountSelected?.Invoke(item.Account.Id);
        };
        data.Controls.Add(_accounts);
        _list.Left = 8; _list.Top = 42; _list.Width = 182; _list.Height = 23;
        _list.AccessibleName = "录像列表";
        _list.DropDownStyle = ComboBoxStyle.DropDownList; _list.Font = Small;
        _list.SelectedIndexChanged += (_, _) => { if (!_updatingFiles) UpdateButtons(); };
        data.Controls.Add(_list);
        // 2026-11-27 用户要求：录制锁死，玩家不能取消；录屏（_video）仍可自由开关。
        _record.Text = "录制"; _record.Left = 8; _record.Top = 68; _record.Width = 56; _record.Font = Tiny;
        _record.Checked = true;
        _record.Enabled = false;
        _record.AccessibleDescription = "录制已锁定，不能关闭；录屏仍可自行开关";
        _tips.SetToolTip(_record, "录制已锁定，不能关闭（录屏可以自行开关）");
        _record.CheckedChanged += (_, _) => { if (_record.Checked) RecordChanged?.Invoke(true); };
        data.Controls.Add(_record);
        _mirror.Text = "镜像"; _mirror.SetBounds(64, 68, 52, 22); _mirror.Font = Tiny;
        data.Controls.Add(_mirror);
        // 录屏（对局录成视频，打完可导出；默认关）
        _video.Text = "录屏"; _video.Left = 8; _video.Top = 96; _video.Width = 52; _video.Font = Tiny;
        _video.Checked = video;
        _video.CheckedChanged += (_, _) => { if (!_videoSilent) VideoChanged?.Invoke(_video.Checked); };
        data.Controls.Add(_video);
        Btn(data, _delete, "删除选中", 120, 66, 70, () => { if (SelectedFile is { } f) DeleteRequested?.Invoke(f); });
        Btn(data, _refresh, "刷新", 64, 94, 50, () => RefreshRequested?.Invoke());
        Btn(data, _clear, "管理录制", 120, 94, 70, () => ManageRequested?.Invoke());
        _tips.SetToolTip(_clear, "左键管理录制，右键声明录制来源（下一帧起生效，本次运行有效）");
        _clear.ContextMenuStrip = _sourceMenu;
        foreach (var (label, source) in new[] { ("未声明", "unknown"), ("玩家手动", "human"), ("自动接管", "auto") })
        {
            var option = new ToolStripMenuItem(label) { Tag = source };
            option.Click += (_, _) => Tianji.Core.Diag.BattleRecorder.DeclaredSource = source;
            _sourceMenu.Items.Add(option);
        }
        _sourceMenu.Opening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in _sourceMenu.Items)
                item.Checked = Equals(item.Tag, Tianji.Core.Diag.BattleRecorder.DeclaredSource);
        };

        // 野怪/NPC由用户显式开启，四项放在原录制范围区域。
        var range = Group("录制范围", 208, 90);
        void Box(CheckBox c, string text, int y, bool on)
        {
            c.Text = text; c.Left = 8; c.Top = y; c.Width = 76; c.Height = 22; c.Font = Tiny; c.Checked = on;
            c.CheckedChanged += (_, _) => RangeChanged?.Invoke(_ladder.Checked, _element.Checked, _free.Checked, _wild.Checked);
            range.Controls.Add(c);
        }
        Box(_ladder, "天梯对战", 20, ladder);
        Box(_element, "系别对战", 44, element);
        Box(_free, "自由对战", 68, free);
        Box(_wild, "野怪/NPC", 92, wild);

        // 常用功能（开始 / 导入 / 暂停 / 导出 / 停止 / 回合快进）
        var common = Group("常用功能", 304, 170);
        Btn(common, _start, "开始回放", 8, 18, 74, () => { if (SelectedFile is { } f) StartRequested?.Invoke(f, _mirror.Checked); });
        Btn(common, _import, "导入回放", 88, 18, 74, () => ImportRequested?.Invoke());
        Btn(common, _pause, "暂停回放", 8, 50, 74, () => PauseRequested?.Invoke());
        Btn(common, _export, "导出回放", 88, 50, 74, () => { if (SelectedFile is { } f) ExportRequested?.Invoke(f); });
        Btn(common, _stop, "停止回放", 8, 82, 74, () => StopRequested?.Invoke());
        Btn(common, _skip, "回合快进", 88, 82, 74, () => SkipRoundRequested?.Invoke());
        _visualMode=Group("回放模式",480,170);
        var pets=new ClientGlassPanel{Bounds=new(8,18,78,96)};var effects=new ClientGlassPanel{Bounds=new(90,18,74,96)};
        _visualMode.Controls.AddRange([pets,effects]);
        _preserveMode.Text="维持原样";_preserveMode.SetBounds(0,0,78,22);_preserveMode.Font=Tiny;pets.Controls.Add(_preserveMode);
        void Radio(Panel parent,RadioButton radio,string label,int y)
        {radio.Text=label;radio.SetBounds(0,y,parent.Width,22);radio.Font=Tiny;parent.Controls.Add(radio);
            radio.CheckedChanged+=(_,_)=>{if(radio.Checked)VisualModeChanged();};}
        Radio(pets,_standardPets,"标准宠物",32);Radio(pets,_simplePets,"简洁宠物",64);
        Radio(effects,_standardEffects,"标准特效",0);Radio(effects,_simpleEffects,"简洁特效",32);Radio(effects,_noEffects,"屏蔽特效",64);
        _preserveMode.CheckedChanged+=(_,_)=>VisualModeChanged();SetReplayVisualMode(replayMode);

        // 回放状态
        var st = Group("回放状态", 656, 212);
        _state.Left = 8; _state.Top = 18; _state.Width = 196; _state.Height = 44; _state.Font = Tiny;_state.AutoEllipsis=true;
        _state.ForeColor = Color.FromArgb(0x44, 0x44, 0x44);
        _state.Text = "选择录制并开始回放，接受天机回放NPC邀请后播放。\n请先结束当前对局或匹配。";
        st.Controls.Add(_state);

        // 播放器式进度条（第 N / M 回合，自绘在 st 上）+ 快进到第 N 回合
        _progressText.Left = 8; _progressText.Top = 64; _progressText.Width = 196; _progressText.Height = 24; _progressText.Font = Tiny;
        _progressText.Paint += (_, e) => PaintProgress(e.Graphics, _progressText.ClientRectangle);
        _progressText.Cursor = Cursors.Hand;
        _progressText.MouseClick += (_, e) =>
        {
            // 点进度条 = 快进到点的那一回合（只能往后）
            if (!_playing || _total <= 0) return;
            int target = (int)Math.Ceiling(e.X * (double)_total / Math.Max(1, _progressText.Width));
            if (target > _round) JumpRequested?.Invoke(Math.Min(target, _total));
        };
        st.Controls.Add(_progressText);
        var jl = new Label { Text = "快进到第", Left = 8, Top = 96, Width = 56, Height = 20, Font = Tiny, ForeColor = Color.FromArgb(0x44, 0x44, 0x44) };
        st.Controls.Add(jl);
        _jumpTo.Left = 64; _jumpTo.Top = 93; _jumpTo.Width = 52; _jumpTo.Font = Tiny; _jumpTo.Minimum = 1; _jumpTo.Maximum = 999;
        st.Controls.Add(_jumpTo);
        var jr = new Label { Text = "回合", Left = 120, Top = 96, Width = 32, Height = 20, Font = Tiny, ForeColor = Color.FromArgb(0x44, 0x44, 0x44) };
        st.Controls.Add(jr);
        Btn(st, _jump, "快进", 154, 92, 50, () => JumpRequested?.Invoke((int)_jumpTo.Value));
        // 录屏设置（帧率 / 画质 / 打开录像文件夹）：按钮弹菜单，不占面板位置
        var local = Group("本机记录", 874, 76);
        Btn(local, new Button(), "本机战绩", 8, 16, 60, () => LocalHistoryRequested?.Invoke());
        Btn(local, _videos, "录屏设置", 8, 42, 60, () => { BuildVideoMenu(); _videoMenu.Show(_videos, new Point(0, _videos.Height)); });
        Btn(local, new Button(), "存储设置", 8, 94, 60, () => StorageSettingsRequested?.Invoke());

        SetPlaying(false, false);
        RoundUi.Apply(this);   // 分组框 / Flat 按钮改圆角
    }

    private GroupBox Group(string text, int left, int width)
    {
        var g = new GroupBox
        {
            Text = text, Left = left, Top = 2, Width = width, Height = 126,
            Font = Tiny, ForeColor = Color.FromArgb(0x44, 0x44, 0x44), BackColor = Color.Transparent,
        };
        Controls.Add(g);
        return g;
    }

    private static void Btn(Control parent, Button b, string text, int x, int y, int w, Action click)
    {
        b.Text = text; b.Left = x; b.Top = y; b.Width = w; b.Height = 26;
        b.FlatStyle = FlatStyle.System; b.Font = Small;
        b.Click += (_, _) => click();
        parent.Controls.Add(b);
    }

    private bool _playing, _paused, _removing;

    internal void SetRemoving(bool removing)
    {
        _removing = removing;
        UpdateButtons();
    }

    public void SetPlaying(bool playing, bool paused)
    {
        _playing = playing; _paused = paused;
        _pause.Text = paused ? "继续回放" : "暂停回放";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool has = SelectedFile is not null;
        bool own = _accounts.SelectedItem is ArchiveAccount { Current: true };
        _accounts.Enabled = !_playing && _accounts.Items.Count > 0;
        _start.Enabled = has && !_playing && !_removing;
        _export.Enabled = has;
        _delete.Enabled = has && !_playing && !_removing;
        _clear.Enabled = _accounts.Items.Count > 0 && !_playing && !_removing;
        _pause.Enabled = _playing;
        _stop.Enabled = _playing;
        _skip.Enabled = _playing;
        _jump.Enabled = _playing;
        _jumpTo.Enabled = _playing;
        _list.Enabled = !_playing;
        _mirror.Enabled = !_playing;
        bool localOnly = _accounts.Items.Count == 0;
        _import.Text = localOnly ? "打开录像" : "导入回放";
        _import.Enabled = (own || localOnly) && !_playing && !_removing;
        _visualMode.Enabled=!_playing;
    }
    public void SetReplayVisualMode(int value)
    {
        _visualSilent=true;
        try
        {
            _visualModeValue=ReplayVisualMap.Normalize(value);_preserveMode.Checked=(_visualModeValue&1)!=0;
            _simplePets.Checked=(_visualModeValue&0x18)==8;_standardPets.Checked=!_simplePets.Checked;
            _simpleEffects.Checked=(_visualModeValue&0x60)==32;_noEffects.Checked=(_visualModeValue&0x60)==64;
            _standardEffects.Checked=!_simpleEffects.Checked&&!_noEffects.Checked;
        }
        finally{_visualSilent=false;UpdateVisualModeEnabled();}
    }
    private void VisualModeChanged()
    {
        UpdateVisualModeEnabled();if(_visualSilent)return;
        _visualModeValue=(byte)((_visualModeValue&0x80)|(_preserveMode.Checked?1:0)|(_simplePets.Checked?8:0)
            |(_noEffects.Checked?64:_simpleEffects.Checked?32:0));
        ReplayModeChanged?.Invoke(_visualModeValue);
    }
    private void UpdateVisualModeEnabled()
    {
        bool change=!_preserveMode.Checked;
        foreach(var radio in new[]{_standardPets,_simplePets,_standardEffects,_simpleEffects,_noEffects})radio.Enabled=change;
    }

    public void SetAccounts(IReadOnlyList<ReplayAccount> accounts, uint login, uint viewed)
    {
        var items = accounts.Select(account => new ArchiveAccount(account, account.Id == login)).ToArray();
        if (!items.SequenceEqual(_accounts.Items.Cast<ArchiveAccount>()))
        {
            _accounts.BeginUpdate();
            try
            {
                _accounts.Items.Clear();
                _accounts.Items.AddRange(items);
            }
            finally { _accounts.EndUpdate(); }
        }
        _accounts.SelectedIndex = Array.FindIndex(items, item => item.Account.Id == viewed);
        UpdateButtons();
    }

    /// <summary>(显示名, 文件路径)，新的在前；默认不选。</summary>
    public void SetFiles(IReadOnlyList<(string Label, string Path)> files, string? select = null)
    {
        var keep = select ?? SelectedFile;
        bool same = files.Count == _files.Count;
        for (int i = 0; same && i < files.Count; i++)
            same = _files[i] == files[i].Path && Equals(_list.Items[i], files[i].Label);
        if (same)
        {
            if (select is not null) _list.SelectedIndex = _files.IndexOf(select);
            return;
        }

        _updatingFiles = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            _files.Clear();
            _labels.Clear();
            var labels = new object[files.Count];
            for (int i = 0; i < files.Count; i++)
            {
                labels[i] = files[i].Label;
                _files.Add(files[i].Path);
                _labels.Add(files[i].Label);
            }
            _list.Items.AddRange(labels);
            _list.SelectedIndex = keep is null ? -1 : _files.IndexOf(keep);
        }
        finally
        {
            _list.EndUpdate();
            _updatingFiles = false;
        }
        UpdateButtons();
    }

    public void SetState(string text) => _state.Text = text;

    /// <summary>录屏设置当前值（GameForm 按配置填）。</summary>
    public void SetVideoOptions(int fps, int quality)
    {
        _videoFps = fps;
        _videoQuality = quality;
    }

    private void BuildVideoMenu()
    {
        _videoMenu.Items.Clear();
        var fpsMenu = new ToolStripMenuItem("帧率");
        foreach (var f in Tianji.Core.Media.GameRecorder.FpsChoices)
        {
            var fps = f;
            fpsMenu.DropDownItems.Add(new ToolStripMenuItem($"{fps} 帧" + (fps == 24 ? "（推荐，和游戏一致）" : fps == 60 ? "（更占显卡和硬盘）" : ""),
                null, (_, _) => { _videoFps = fps; VideoOptionsChanged?.Invoke(_videoFps, _videoQuality); }) { Checked = fps == _videoFps });
        }
        var qMenu = new ToolStripMenuItem("画质");
        string[] hints = { "720p，最省空间", "1080p", "不缩放，最大 1440p，最占空间" };
        for (int i = 0; i < Tianji.Core.Media.GameRecorder.QualityNames.Length; i++)
        {
            var q = i;
            qMenu.DropDownItems.Add(new ToolStripMenuItem($"{Tianji.Core.Media.GameRecorder.QualityNames[q]}（{hints[q]}）",
                null, (_, _) => { _videoQuality = q; VideoOptionsChanged?.Invoke(_videoFps, _videoQuality); }) { Checked = q == _videoQuality });
        }
        _videoMenu.Items.Add(fpsMenu);
        _videoMenu.Items.Add(qMenu);
        _videoMenu.Items.Add(new ToolStripSeparator());
        _videoMenu.Items.Add(new ToolStripMenuItem("打开录屏文件夹", null, (_, _) => OpenVideosRequested?.Invoke()));
    }

    /// <summary>程序改录屏勾选（比如没有显卡编码器被拒）：不再触发 VideoChanged。</summary>
    public void SetVideo(bool on)
    {
        _videoSilent = true;
        try { _video.Checked = on; } finally { _videoSilent = false; }
    }

    /// <summary>进度：已放 <paramref name="round"/> / 共 <paramref name="total"/> 回合（0/0 = 清空）。</summary>
    public void SetProgress(int round, int total)
    {
        _round = Math.Max(0, round);
        _total = Math.Max(0, total);
        if (_total > 0)
        {
            _jumpTo.Maximum = _total;
            if (_jumpTo.Value <= _round && _round < _total) _jumpTo.Value = Math.Min(_total, _round + 1);
        }
        _progressText.Invalidate();
    }

    private void PaintProgress(Graphics g, Rectangle r)
    {
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var bar = new Rectangle(r.X, r.Y + 8, r.Width - 64, 8);
        TjTheme.RoundFill(g, Color.FromArgb(0xE3, 0xE3, 0xE3), bar, 4);
        if (_total > 0 && _round > 0)
        {
            var done = new Rectangle(bar.X, bar.Y, Math.Max(8, (int)(bar.Width * Math.Min(1.0, _round / (double)_total))), bar.Height);
            if (LiquidGlassTheme.Active) LiquidGlassTheme.SemanticPill(g, done, LiquidGlassTheme.Accent, 4);
            else TjTheme.RoundFill(g, Color.FromArgb(0x2E, 0x7D, 0xD2), done, 4);
        }
        TextRenderer.DrawText(g, _total > 0 ? $"{_round} / {_total} 回合" : "— / —",
            Tiny, new Rectangle(bar.Right + 4, r.Y, 60, r.Height), TjTheme.AT(Color.FromArgb(0x44, 0x44, 0x44)),
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }

    public void SetUiScale(float scale)
    {
        _ui = UiScaling.ControlScale(scale);
        UiScaling.Apply(this, _ui);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _sourceMenu.Dispose(); _tips.Dispose(); }
        base.Dispose(disposing);
    }
}
