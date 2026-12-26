using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Tianji.Core.Chat;

namespace Tianji.UI;

/// <summary>
/// 天机用户之间的对局内聊天小窗：可拖动、可关闭、消息列表 + 输入框 + 发送。
///
/// 只做展示：收发全部交给 <see cref="TianjiChatSession"/>（HTTPS 轮询），
/// 这里不碰战斗、不碰游戏连接、不发任何帧；打开时不抢游戏焦点（ShowWithoutActivation），
/// 玩家想打字时点一下输入框才会激活本窗。
/// </summary>
internal sealed class TianjiChatWindow : ClientSurfaceForm
{
    private const int TitleH = 28;
    private const int Width0 = 312;
    private const int Height0 = 250;
    private const int WmSetRedraw = 0x000B;
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr RedrawMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam);

    private static readonly Color Back = Color.FromArgb(0x1E, 0x22, 0x28);
    private static readonly Color Edge = Color.FromArgb(0x3A, 0x44, 0x52);
    private static readonly Color TitleBack = Color.FromArgb(0x25, 0x2A, 0x32);
    private static readonly Color Accent = Color.FromArgb(0x0A, 0x84, 0xFF);
    private static readonly Color TextColor = Color.FromArgb(0xEC, 0xEF, 0xF3);
    private static readonly Color MineColor = Color.FromArgb(0x8C, 0xC8, 0xFF);
    private static readonly Color PeerColor = Color.FromArgb(0xFF, 0xD4, 0x79);
    private static readonly Color Muted = Color.FromArgb(0x9A, 0xA4, 0xB2);
    private static readonly Color InputBack = Color.FromArgb(0x2B, 0x31, 0x3A);

    private readonly TianjiChatSession _session;
    private readonly Font _titleFont = UiFont.Pt("Microsoft YaHei UI", 9f, FontStyle.Bold);
    private readonly Font _uiFont = UiFont.Pt("Microsoft YaHei UI", 9f);
    private readonly Font _smallFont = UiFont.Pt("Microsoft YaHei UI", 8f);
    private RichTextBox? _history;
    private readonly TextBox _input = new();
    private readonly Label _status = new();
    private readonly Button _send = new();
    private readonly Button _phrases = new();
    private ThemedContextMenuStrip? _phraseMenu;
    private readonly Rectangle _closeHit;
    private int _rendered;
    private string? _sendError;
    private string? _lastTitle;
    private bool _closingFromOwner;
    private bool _dragging;
    private Point _dragFrom;
    private Point _dragOrigin;

    internal int RenderedCount => _rendered;
    internal void FocusComposer() => _input.Focus();

    public TianjiChatWindow(TianjiChatSession session)
    {
        _session = session;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Back;
        DoubleBuffered = true;
        Text = "天机聊天";
        ClientSize = new Size(Width0, Height0);
        _closeHit = new Rectangle(Width0 - 30, 0, 30, TitleH);

        _input.SetBounds(10, TitleH + 154, Width0 - 88, 26);
        _input.BorderStyle = BorderStyle.FixedSingle;
        _input.BackColor = InputBack;
        _input.ForeColor = TextColor;
        _input.Font = _uiFont;
        _input.MaxLength = ChatText.MaxChars * 2; // 一个 emoji 在 Windows 输入框里可占两个字符
        _input.PlaceholderText = "说点什么…（Enter 发送）";
        _input.TextChanged += (_, _) =>
        {
            _sendError = null;
            UpdateStatus();
        };
        _input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            e.Handled = true;
            Send();
        };

        _send.SetBounds(Width0 - 72, TitleH + 154, 62, 26);
        _send.Text = "发送";
        _send.FlatStyle = FlatStyle.Flat;
        _send.FlatAppearance.BorderColor = Edge;
        _send.BackColor = Accent;
        _send.ForeColor = Color.White;
        _send.Font = _uiFont;
        _send.Cursor = Cursors.Hand;
        _send.TabStop = false;
        _send.Click += (_, _) => Send();

        _status.SetBounds(10, TitleH + 186, Width0 - 103, 20);
        _status.Font = _smallFont;
        _status.ForeColor = Muted;
        _status.Text = "正在连接…";
        _status.AutoEllipsis = true;

        _phrases.SetBounds(Width0 - 86, TitleH + 184, 76, 25);
        _phrases.Text = "快捷短语";
        _phrases.FlatStyle = FlatStyle.Flat;
        _phrases.FlatAppearance.BorderColor = Edge;
        _phrases.BackColor = InputBack;
        _phrases.ForeColor = TextColor;
        _phrases.Font = _smallFont;
        _phrases.Cursor = Cursors.Hand;
        _phrases.Click += (_, _) => ShowPhrases();
        Controls.AddRange(new Control[] { _input, _send, _status, _phrases });
        Pull();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { WinCorners.Small(Handle); } catch { }
    }

    private void ShowPhrases()
    {
        _phraseMenu?.Dispose();
        var menu = _phraseMenu = new ThemedContextMenuStrip { ShowImageMargin = false };
        foreach (string phrase in Program.Config.TianjiChatPhrases ?? [])
        {
            if (string.IsNullOrWhiteSpace(phrase)) continue;
            var elements = new StringInfo(phrase);
            string preview = elements.LengthInTextElements <= 22 ? phrase : elements.SubstringByTextElements(0, 22) + "…";
            var item = menu.Items.Add(preview.Replace("&", "&&"), null, (_, _) => UsePhrase(phrase));
            item.ToolTipText = phrase;
        }
        if (menu.Items.Count != 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("编辑快捷短语…", null, (_, _) => TianjiChatPhrasesDialog.Edit(this, Program.Config));
        menu.Show(_phrases, new Point(0, _phrases.Height));
    }

    internal void UsePhrase(string phrase)
    {
        _input.Text = phrase;
        _input.SelectionStart = _input.TextLength;
        _input.Focus();
    }

    // 空房间不加载原生 RichEdit。首条消息（含预览样例）到达时才需要历史区。
    private RichTextBox CreateHistory()
    {
        var history = new RichTextBox
        {
            Bounds = new Rectangle(10, TitleH + 8, Width0 - 20, 138),
            BorderStyle = BorderStyle.None,
            BackColor = Back,
            ForeColor = TextColor,
            Font = _uiFont,
            ReadOnly = true,
            TabStop = false,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            ShortcutsEnabled = true,
        };
        Controls.Add(history);
        return history;
    }

    /// <summary>一次最多排版 24 条，长记录分批补齐。返回 true 表示还有下一批。</summary>
    internal bool Pull()
    {
        if (IsDisposed) return false;
        var lines = _session.History.LinesFrom(_rendered, 24, out bool more);
        if (lines.Count > 0)
        {
            var history = _history ??= CreateHistory();
            var redrawHandle = lines.Count > 1 && history.Visible && history.IsHandleCreated ? history.Handle : IntPtr.Zero;
            if (redrawHandle != IntPtr.Zero) RedrawMessage(redrawHandle, WmSetRedraw, IntPtr.Zero, IntPtr.Zero);
            try
            {
                history.Select(history.TextLength, 0);
                foreach (var line in lines)
                {
                    history.SelectionColor = line.Mine ? MineColor : PeerColor;
                    history.AppendText((line.Mine ? "我" : _session.PeerNickname) + "：");
                    history.SelectionColor = TextColor;
                    history.AppendText(line.Body + Environment.NewLine);
                }
                _rendered += lines.Count;
                history.Select(history.TextLength, 0);
                history.ScrollToCaret();
            }
            finally
            {
                if (redrawHandle != IntPtr.Zero)
                {
                    RedrawMessage(redrawHandle, WmSetRedraw, new IntPtr(1), IntPtr.Zero);
                    history.Invalidate();
                }
            }
        }
        UpdateStatus();
        string title = _session.PeerNickname + _session.MaskedQq;
        if (_lastTitle != title)
        {
            _lastTitle = title;
            Invalidate(new Rectangle(0, 0, Width, TitleH));
        }
        return more;
    }

    private void UpdateStatus()
    {
        string status = _sendError ?? _session.Status;
        if (_input.Focused || !_send.Enabled) status += "   · 字数 " + ChatText.Count(_input.Text) + "/" + ChatText.MaxChars;
        if (_status.Text != status) _status.Text = status;
    }

    private async void Send()
    {
        if (_send.Enabled == false) return;
        string text = _input.Text;
        _send.Enabled = false;
        try
        {
            string? error = await _session.SendAsync(text);
            if (IsDisposed) return;
            _sendError = error;
            if (error is null && _input.Text == text) _input.Clear();
        }
        finally
        {
            if (!IsDisposed)
            {
                _send.Enabled = true;
                UpdateStatus();
            }
        }
    }

    /// <summary>退出对局时真正释放聊天窗；对局内点 × 只收起，保留草稿和消息。</summary>
    public void CloseFromOwner()
    {
        _closingFromOwner = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closingFromOwner && Owner is not null && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var body = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var back = new SolidBrush(Back)) g.FillRectangle(back, body);
        using (var title = new SolidBrush(TitleBack)) g.FillRectangle(title, 0, 0, Width, TitleH);
        using (var edge = new Pen(Edge)) g.DrawRectangle(edge, body);
        using (var accent = new SolidBrush(Accent)) g.FillRectangle(accent, 0, 0, 3, TitleH);

        string head = "天机聊天 · " + _session.PeerNickname;
        if (!string.IsNullOrWhiteSpace(_session.MaskedQq)) head += "（" + _session.MaskedQq + "）";
        TextRenderer.DrawText(g, head, _titleFont, new Rectangle(12, 0, Width - 46, TitleH), TextColor,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        // 关闭：自绘 ×，不占输入焦点
        var close = _closeHit;
        TextRenderer.DrawText(g, "×", _titleFont, close, Muted,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter
            | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_closeHit.Contains(e.Location)) { Close(); return; }
        if (e.Y >= TitleH) return;
        _dragging = true;
        _dragFrom = Cursor.Position;
        _dragOrigin = Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        var now = Cursor.Position;
        Location = new Point(_dragOrigin.X + now.X - _dragFrom.X, _dragOrigin.Y + now.Y - _dragFrom.Y);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _phraseMenu?.Dispose();
            _titleFont.Dispose();
            _uiFont.Dispose();
            _smallFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
