using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Text;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 战斗播报：贴在主窗旁的独立浮窗，也可嵌入直播侧栏。
/// 表头和底部握柄都可拖动窗口。
/// 跟随主窗移动/改高；由主窗「战况 → 战斗播报」按钮开关。
/// </summary>
internal sealed partial class BroadcastForm : ClientSurfaceForm
{
    private static readonly Color TextBackground = Color.FromArgb(0xFA, 0xFA, 0xFA);
    private const int HeaderH = BattleReportLayout.HeaderHeight;
    private const int StandaloneHeaderH = BattleReportLayout.HeaderHeight;
    private const int FooterH = 8;
    private const int PanelW = BattleReportLayout.DefaultWidth;
    private const int BaseH = 720;
    private const int BodyMargin = 6;
    private const int TextInset = 6;

    private float _scale = 1f;
    private readonly Font _headerFont = UiFont.Pt("Microsoft YaHei UI", 9f);
    private readonly Font _textFont = UiFont.Pt("Microsoft YaHei UI", 10.5f);
    private float BodyFontPixels => _textFont.Size * _scale * _preferredFontPt / BattleReportLayout.DefaultFontPt;
    private float _preferredFontPt;
    private bool _reflowQueued;
    public event Action<float>? PreferredFontSizeChanged;

    private readonly BattleBroadcast _broadcast;
    private readonly bool _embedded;
    private readonly PrintableRichTextBox _text = new();
    private readonly Panel _marksPanel = new ClientGlassPanel() { AutoScroll = true, Visible = false };
    private readonly MarkLabel _mineMarks = new() { UseMnemonic = false, BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(4) };
    private readonly MarkLabel _rivalMarks = new() { UseMnemonic = false, BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(4) };
    private int _marksHeight;
    private readonly BattleBroadcast.BroadcastCursor _cursor = new();   // 读到第几行（按累计版本，不按行数）
    private readonly List<string> _incoming = new();
    private readonly List<int> _incomingRounds = new();
    private readonly List<int> _displayCharCounts = new();
    private BattleReportContent _visibleContent = BattleReportContent.All;
    private bool _detached;
    private int _displayRound;
    private bool _syncQueued;                    // 本帧只安排一次刷新（以前每行一次 BeginInvoke）
    private readonly bool _syncFromSnapshot;
    private (int Generation, int Revision)? _snapshotReport;
    private static bool PaperPalette => !LiquidGlassTheme.Active && WinterSkin.FrostScroll;
    private bool _paperPalette = PaperPalette;
    private int _uiThemeRevision = LiquidGlassTheme.Revision;
    private bool _darkPalette = TjTheme.Dark;
    private Form? _ownerForm;
    private string _delayStatus = "";
    public void SetDelayStatus(string status)
    {
        if (!Program.Config.IsStuckMonitor) status = "";
        if (IsDisposed || _delayStatus == status) return;
        _delayStatus = status;
        Invalidate(new Rectangle(0, 0, ClientSize.Width, S(HeaderHeight)));
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr ScrollMessage(IntPtr hwnd, uint msg, IntPtr wparam, ref Point point);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr RedrawMessage(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam);

    [StructLayout(LayoutKind.Sequential)]
    private struct ParagraphFormat
    {
        public uint Size, Mask;
        public ushort Numbering, Effects;
        public int StartIndent, RightIndent, Offset;
        public ushort Alignment;
        public short TabCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public int[] Tabs;
        public int SpaceBefore, SpaceAfter, LineSpacing;
        public short Style;
        public byte LineSpacingRule, OutlineLevel;
        public ushort ShadingWeight, ShadingStyle, NumberingStart, NumberingStyle, NumberingTab;
        public ushort BorderSpace, BorderWidth, Borders;
    }
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr ParagraphMessage(IntPtr hwnd, uint msg, IntPtr wparam, ref ParagraphFormat format);

    public BroadcastForm(BattleBroadcast broadcast, bool embedded = false, bool syncFromSnapshot = false,
        float fontSizePt = BattleReportLayout.DefaultFontPt)
    {
        _broadcast = broadcast;
        _embedded = embedded;
        _syncFromSnapshot = syncFromSnapshot;
        _preferredFontPt = BattleReportLayout.FontPt(fontSizePt);
        if (embedded) TopLevel = false;
        Text = "战斗播报 - 天机微端";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;                // 无系统边框：和本阵点兵拼成一列时不留双标题栏
        MinimumSize = new Size(BattleReportLayout.MinimumWidth, BattleReportLayout.MinimumHeight);
        ShowInTaskbar = false;
        // 不设 TopMost：靠 Owner 跟着主窗，切到别的软件时可以被盖住
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(PanelW, BaseH);
        BackColor = TjTheme.Pane;
        Font = _headerFont;
        // 拉伸时重画整个背景，清掉原尺寸的圆角底边，避免中间留下接缝。
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

        _text.Bounds = Rectangle.Inflate(BodyBounds, -S(TextInset), -S(TextInset));
        _text.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        _text.ReadOnly = true;
        _text.ScrollBars = RichTextBoxScrollBars.Vertical;
        _text.WordWrap = false; // 一条信息始终一行；只在该行超宽时适配字号，不拆句。
        _text.BorderStyle = BorderStyle.None;
        _text.DetectUrls = false;
        _text.BackColor = _paperPalette ? WinterSkin.Parchment : TjTheme.AF(TextBackground);
        _text.ForeColor = ReportInk(CInk);
        _text.Font = _textFont;
        UpdateBodyFont();
        AttachReportMenu();

        Controls.Add(_text);
        _marksPanel.Controls.Add(_mineMarks);
        _marksPanel.Controls.Add(_rivalMarks);
        Controls.Add(_marksPanel);

        if (!_syncFromSnapshot) _broadcast.Changed += OnBroadcastChanged;
        Disposed += (_, _) => Detach();
        RefreshText();
    }

    /// <summary>主窗按 DPI 缩放时，播报窗的字、表头、边距一起放大。</summary>
    public void SetUiScale(float scale)
    {
        scale = UiScaling.ControlScale(scale);
        if (Math.Abs(scale - _scale) < 0.001f) return;
        float previousScale = _scale;
        var previousSize = ClientSize;
        _scale = scale;

        var oldHeader = Font;
        Font = new Font(_headerFont.FontFamily, _headerFont.Size * scale, _headerFont.Style, _headerFont.Unit);
        UpdateBodyFont();
        if (!ReferenceEquals(oldHeader, _headerFont)) oldHeader?.Dispose();

        MinimumSize = new Size(S(BattleReportLayout.MinimumWidth), S(BattleReportLayout.MinimumHeight));
        ClientSize = _userSized
            ? new Size((int)Math.Round(previousSize.Width * scale / previousScale), (int)Math.Round(previousSize.Height * scale / previousScale))
            : new Size(S(PanelW), S(BaseH));
        _text.Bounds = Rectangle.Inflate(BodyBounds, -S(TextInset), -S(TextInset));
        RefreshText(recolor: true);
        Invalidate();
    }

    private int S(int v) => (int)Math.Round(v * _scale);

    public void SetPreferredFontSize(float points)
    {
        points = BattleReportLayout.FontPt(points);
        if (Math.Abs(points - _preferredFontPt) < 0.001f) return;
        _preferredFontPt = points;
        UpdateBodyFont();
        RefreshText(recolor: true);
        Invalidate();
    }

    private void UpdateBodyFont()
    {
        var old = _text.Font;
        _text.Font = new Font(_textFont.FontFamily, BodyFontPixels, FontStyle.Regular, GraphicsUnit.Pixel);
        if (!ReferenceEquals(old, _textFont)) old.Dispose();
        LayoutActiveMarks();
    }

    /// <summary>双方当前宠物的简要标记固定在播报顶部，独立于日志滚动。</summary>
    public void SetActiveMarks(string mine, string rival, TimeWheelProgress? mineWheel = null, TimeWheelProgress? rivalWheel = null)
    {
        if (!BattleDisplayOptions.ShowReportSummary(Program.Config, mine: true)) { mine = ""; mineWheel = null; }
        if (!BattleDisplayOptions.ShowReportSummary(Program.Config, mine: false)) { rival = ""; rivalWheel = null; }
        if (IsDisposed || (_mineMarks.RawText == mine && _rivalMarks.RawText == rival
            && _mineMarks.Wheel == mineWheel && _rivalMarks.Wheel == rivalWheel)) return;
        _mineMarks.SetRawText(mine);
        _rivalMarks.SetRawText(rival);
        _mineMarks.SetWheel(mineWheel);
        _rivalMarks.SetWheel(rivalWheel);
        LayoutActiveMarks();
        _text.Bounds = Rectangle.Inflate(BodyBounds, -S(TextInset), -S(TextInset));
        Invalidate();
    }

    private void LayoutActiveMarks()
    {
        if (_marksPanel is null || _text is null) return; // Form基类构造时可能先收到Resize。
        int scrollY = -_marksPanel.AutoScrollPosition.Y;
        _marksPanel.AutoScrollPosition = Point.Empty;
        bool show = _mineMarks.Text.Length > 0 || _rivalMarks.Text.Length > 0;
        int width = Math.Max(1, ClientSize.Width - S(BodyMargin * 2));
        int textWidth = Math.Max(1, width - SystemInformation.VerticalScrollBarWidth - S(10));
        int y = 0;
        foreach (var label in new[] { _mineMarks, _rivalMarks })
        {
            label.Visible = label.Text.Length > 0;
            label.Font = _text.Font;
            label.BackColor = _text.BackColor;
            label.BorderStyle = LiquidGlassTheme.Active ? BorderStyle.None : BorderStyle.FixedSingle;
            label.ForeColor = ReportInk(CInk);
            if (label.Text.Length == 0) continue;
            int labelWidth = Math.Max(1, width - SystemInformation.VerticalScrollBarWidth);
            int height = label.HasStrikeNames || label.VisibleWheel is not null ? label.StyledHeight(labelWidth)
                : TextRenderer.MeasureText(label.Text, label.Font,
                    new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + S(10);
            height += label.WheelHeight;
            label.Bounds = new Rectangle(0, y, labelWidth, height);
            y += height + S(4);
        }
        // 窄窗或标记多时仅这块可滚动，日志仍保留至少56px，不挤出窗口。
        _marksHeight = show ? Math.Min(Math.Max(0, y), Math.Max(0,
            ClientSize.Height - S(HeaderHeight + DragFooterHeight + BodyMargin * 2 + 56))) : 0;
        _marksPanel.Visible = show && _marksHeight > 0;
        _marksPanel.Bounds = new Rectangle(S(BodyMargin), S(HeaderHeight + BodyMargin), width, _marksHeight);
        _marksPanel.AutoScrollMinSize = new Size(0, y);
        _marksPanel.AutoScrollPosition = new Point(0, scrollY);
        _text.Bounds = Rectangle.Inflate(BodyBounds, -S(TextInset), -S(TextInset));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_text is null) return; // Form基类构造期间字段尚未初始化。
        LayoutActiveMarks();
        _text.Bounds = Rectangle.Inflate(BodyBounds, -S(TextInset), -S(TextInset));
        if (!IsHandleCreated || IsDisposed || Disposing || _reflowQueued) return;
        _reflowQueued = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _reflowQueued = false;
                if (!IsDisposed && !Disposing) RefreshText(recolor: true);
            }));
        }
        catch (InvalidOperationException) { _reflowQueued = false; }
    }

    public void RefreshAppearance()
    {
        bool recolor = _paperPalette != PaperPalette || _darkPalette != TjTheme.Dark || _uiThemeRevision != LiquidGlassTheme.Revision;
        _uiThemeRevision = LiquidGlassTheme.Revision;
        _paperPalette = PaperPalette;
        _darkPalette = TjTheme.Dark;
        _text.BackColor = _paperPalette ? WinterSkin.Parchment : TjTheme.AF(TextBackground);
        LayoutActiveMarks();
        if (recolor)
        {
            _text.ForeColor = ReportInk(CInk);
            RefreshText(recolor: true);
        }
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_embedded) WinCorners.Small(Handle);   // Win11 窗口小圆角
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _text.FollowLatest();
    }

    private int HeaderHeight => Math.Max(_embedded ? HeaderH : StandaloneHeaderH,
        (int)Math.Ceiling(Font.Size / _scale) + 4); // 默认16；用户自选大字时留足标题字高度。

    private Rectangle BodyBounds => Rectangle.FromLTRB(S(BodyMargin), S(HeaderHeight + BodyMargin) + _marksHeight,
        ClientSize.Width - S(BodyMargin), ClientSize.Height - S(DragFooterHeight + BodyMargin));

    private Point ToLogical(Point p) => Math.Abs(_scale - 1f) < 0.001f ? p
        : new Point((int)Math.Round(p.X / _scale), (int)Math.Round(p.Y / _scale));

    /// <summary>贴到主窗旁边，按主窗高度和屏幕可用区定高。</summary>
    public void DockTo(Form owner)
    {
        if (!ReferenceEquals(_ownerForm, owner))
        {
            DetachOwner();
            _ownerForm = owner;
            owner.Move += OwnerBoundsChanged;
            owner.Resize += OwnerBoundsChanged;
        }
        _userPlaced = false;    // 重新贴边
        Follow();
    }

    private void OwnerBoundsChanged(object? sender, EventArgs e) => Follow();

    public void ExpandStandalone()
    {
        if (_userSized) return;
        if (_ownerForm is not { IsDisposed: false } owner) return;
        var screen = Screen.FromControl(this).WorkingArea;
        int top = Math.Clamp(Top, screen.Top, Math.Max(screen.Top, screen.Bottom - MinimumSize.Height));
        Top = top;
        Height = Math.Max(MinimumSize.Height, Math.Min(owner.Height, screen.Bottom - top));
    }

    /// <summary>由主窗统一排版（和本阵点兵上下叠放）时，自己不再跟随吸附。</summary>
    public bool Stacked { get; set; }

    private void Follow()
    {
        if (Stacked || _userPlaced) return;
        if (_ownerForm is null || _ownerForm.IsDisposed) return;
        var screen = Screen.FromControl(_ownerForm).WorkingArea;
        int top = Math.Max(screen.Top, _ownerForm.Top);
        int height = Math.Min(_ownerForm.Height, screen.Bottom - top);
        int x = _ownerForm.Right + 1;
        if (x + Width > screen.Right) x = Math.Max(screen.Left, _ownerForm.Left - Width - 1);
        Location = new Point(x, top);
        Height = Math.Max(S(320), height);
    }

    private void Detach()
    {
        if (_detached) return;
        _detached = true;
        _broadcast.Changed -= OnBroadcastChanged;
        DetachOwner();
        var fonts = new HashSet<Font>(ReferenceEqualityComparer.Instance) { _text.Font, _textFont, Font, _headerFont };
        foreach (var font in fonts) font.Dispose();
    }

    private void DetachOwner()
    {
        if (_ownerForm is null) return;
        _ownerForm.Move -= OwnerBoundsChanged;
        _ownerForm.Resize -= OwnerBoundsChanged;
        _ownerForm = null;
    }

    private Rectangle _closeRect;
    private Rectangle _fontMinusRect, _fontPlusRect;
    private Point _dragOrigin;
    private bool _dragging;
    private bool _moved;
    private bool _userPlaced;   // 用户拖过：不再吸回主窗右侧，由主窗按位移量带着走（GameForm.FollowSideWindows）
    private bool _userSized;
    private ReportResizeEdges _resizeEdges;
    private Rectangle _resizeOrigin;
    private Point _resizePointer;
    public bool UserPlaced => _userPlaced;
    public bool UserSized => _userSized;
    public event Action? DragStarted;
    public event Action? DragFinished;

    /// <summary>自己会跟着主窗吸附（贴右侧且没被拖走、也没叠放）；否则由主窗按位移量平移。</summary>
    public bool FollowsSelf => !Stacked && !_userPlaced;

    protected override void WndProc(ref Message m)
    {
        if (WindowPrintContext.RequestsClient(m) && m.WParam != IntPtr.Zero
            && _text is not null && _marksPanel is not null)
        {
            if ((m.LParam.ToInt64() & WindowPrintContext.PrfCheckVisible) != 0 && !Visible)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            using var print = WindowPrintContext.Enter(this, m);
            if (print.IsUsable && WindowPrintContext.PrintOpaqueClient(m.WParam, ClientRectangle, PaintCapture))
            {
                // 客户区已包含原生摘要和日志。交回 WM_PRINT 会再绘制一遍子窗口。
                m.Result = IntPtr.Zero;
                return;
            }
        }
        base.WndProc(ref m);
    }

    private bool PaintCapture(Graphics graphics)
    {
        PaintReportFrame(graphics);
        if (_marksPanel.Visible)
        {
            var viewport = new Rectangle(_marksPanel.Location, _marksPanel.ClientSize);
            using var fill = new SolidBrush(_text.BackColor);
            graphics.FillRectangle(fill, viewport);
            _mineMarks.PaintCapture(graphics, viewport);
            _rivalMarks.PaintCapture(graphics, viewport);
        }
        // 正文的独立位图失败时，直接在已经画好摘要的战报画布上绘制可见正文。
        if (_text.Visible && !WindowPrintContext.PaintChildClient(graphics, _text.Bounds, _text.PrintOnReportSurface))
            _text.PaintCaptureFallback(graphics, _text.Location);
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // 父容器的打印有时直接触发子控件绘制，不会给这个战报单独发送打印消息。
        if (WindowPrintContext.Active && WindowPrintContext.PaintChildClient(e.Graphics, ClientRectangle, PaintCapture)) return;
        PaintReportFrame(e.Graphics);
    }

    private void PaintReportFrame(Graphics g)
    {
        using (var background = new SolidBrush(TjTheme.AF(TjTheme.Pane))) g.FillRectangle(background, ClientRectangle);
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Canvas(g, ClientRectangle);

        // 表头：与主窗工具栏同一套浅灰，底边一条细线
        var head = new Rectangle(0, 0, ClientSize.Width, S(HeaderHeight));
        TjTheme.Fill(g, TjTheme.Bg, head);
        WinterSkin.PaintMotif(g, head);
        TjTheme.Fill(g, _paperPalette ? WinterSkin.Bronze : TjTheme.ToolbarLine,
            0, head.Bottom - Math.Max(1, S(1)), head.Width, Math.Max(1, S(1)));

        _closeRect = new Rectangle(head.Right - S(24), S(2), S(20), S(HeaderHeight - 4));
        int fontRight = _embedded ? head.Right - S(6) : _closeRect.Left - S(4);
        _fontPlusRect = new Rectangle(fontRight - S(20), 0, S(20), head.Height);
        var fontValueRect = new Rectangle(_fontPlusRect.Left - S(32), 0, S(32), head.Height);
        _fontMinusRect = new Rectangle(fontValueRect.Left - S(20), 0, S(20), head.Height);
        var ink = _paperPalette ? WinterSkin.Gold : TjTheme.AT(Color.FromArgb(0x33, 0x33, 0x33));
        var fontFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.HorizontalCenter;
        if (LiquidGlassTheme.Active)
        {
            LiquidGlassTheme.Material(g, Rectangle.Inflate(_fontMinusRect, -1, -2), LiquidGlassTheme.Card, 5);
            LiquidGlassTheme.Material(g, Rectangle.Inflate(_fontPlusRect, -1, -2), LiquidGlassTheme.Card, 5);
            if (!_embedded) LiquidGlassTheme.Material(g, _closeRect, LiquidGlassTheme.Card, 5);
        }
        WindowPrintContext.DrawText(g, "A−", Font, _fontMinusRect, ink, fontFlags);
        WindowPrintContext.DrawText(g, _preferredFontPt.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), Font, fontValueRect, ink, fontFlags);
        WindowPrintContext.DrawText(g, "A+", Font, _fontPlusRect, ink, fontFlags);
        WindowPrintContext.DrawText(g, "战斗播报", Font, new Rectangle(S(8), 0, Math.Max(0, _fontMinusRect.Left - S(12)), head.Height),
            _paperPalette ? WinterSkin.Gold : TjTheme.AT(Color.FromArgb(0x33, 0x33, 0x33)),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
            | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        WindowPrintContext.DrawText(g, _delayStatus, Font,
            new Rectangle(S(80), 0, Math.Max(0, _fontMinusRect.Left - S(86)), head.Height),
            TjTheme.AT(CRed), TextFormatFlags.Right | TextFormatFlags.VerticalCenter
            | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (!_embedded)
        {
            using var p = new Pen(TjTheme.AL(Color.FromArgb(0x66, 0x66, 0x66)));
            int cy = head.Height / 2, r = Math.Max(1, S(4)), inset = Math.Max(1, S(5));
            g.DrawLine(p, _closeRect.X + inset, cy - r, _closeRect.Right - inset, cy + r);
            g.DrawLine(p, _closeRect.X + inset, cy + r, _closeRect.Right - inset, cy - r);
        }

        // 文本框稍微内缩，留出圆角描边。
        var body = BodyBounds;
        TjTheme.RoundFill(g, _text.BackColor, body, S(TjTheme.CardRadius), applyTheme: !_paperPalette);
        TjTheme.RoundEdge(g, _paperPalette ? WinterSkin.Bronze : Color.FromArgb(0xD8, 0xD8, 0xD8),
            body, S(TjTheme.CardRadius));
        if (!_embedded)
        {
            int gripWidth = S(22);
            TjTheme.Fill(g, TjTheme.ToolbarLine, (ClientSize.Width - gripWidth) / 2,
                ClientSize.Height - S(FooterH / 2), gripWidth, Math.Max(1, S(1)));
        }
    }

    private int DragFooterHeight => _embedded ? 0 : FooterH;
    private bool InDragFooter(int y) => y >= BodyBounds.Bottom && y < ClientSize.Height;

    private ReportResizeEdges ResizeEdgesAt(Point point) => _embedded || _closeRect.Contains(point)
        ? ReportResizeEdges.None : BattleReportLayout.HitEdges(point, ClientSize, Math.Max(4, S(5)));

    private static Cursor ResizeCursor(ReportResizeEdges edges) => edges switch
    {
        ReportResizeEdges.Left or ReportResizeEdges.Right => Cursors.SizeWE,
        ReportResizeEdges.Top or ReportResizeEdges.Bottom => Cursors.SizeNS,
        ReportResizeEdges.TopLeft or ReportResizeEdges.BottomRight => Cursors.SizeNWSE,
        ReportResizeEdges.TopRight or ReportResizeEdges.BottomLeft => Cursors.SizeNESW,
        _ => Cursors.Default,
    };

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_fontMinusRect.Contains(e.Location) || _fontPlusRect.Contains(e.Location))
        {
            SetPreferredFontSize(_preferredFontPt + (_fontPlusRect.Contains(e.Location) ? 0.5f : -0.5f));
            PreferredFontSizeChanged?.Invoke(_preferredFontPt);
            return;
        }
        if (_embedded) return;
        if (_closeRect.Contains(e.Location)) { Close(); return; }
        var edges = ResizeEdgesAt(e.Location);
        if (edges != ReportResizeEdges.None)
        {
            // 先标记手调，再解除叠放；旧的 ExpandStandalone 不能在此恢复默认高度。
            _userSized = _userPlaced = true;
            _resizeEdges = edges;
            _resizeOrigin = Bounds;
            _resizePointer = Cursor.Position;
            DragStarted?.Invoke();
            Capture = true;
            Cursor = ResizeCursor(edges);
            return;
        }
        if (e.Y < S(HeaderHeight + BodyMargin) || InDragFooter(e.Y))
        {
            _dragging = true;
            _moved = false;
            _dragOrigin = e.Location;
            Capture = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging && _resizeEdges == ReportResizeEdges.None &&
            (_fontMinusRect.Contains(e.Location) || _fontPlusRect.Contains(e.Location)))
        {
            Cursor = Cursors.Hand;
            return;
        }
        if (_embedded) { Cursor = Cursors.Default; return; }
        if (_resizeEdges != ReportResizeEdges.None && Capture)
        {
            var now = Cursor.Position;
            Bounds = BattleReportLayout.Resize(_resizeOrigin,
                new Point(now.X - _resizePointer.X, now.Y - _resizePointer.Y), _resizeEdges, MinimumSize);
            return;
        }
        if (!_dragging || !Capture)
        {
            var edges = ResizeEdgesAt(e.Location);
            Cursor = edges != ReportResizeEdges.None ? ResizeCursor(edges)
                : InDragFooter(e.Y) ? Cursors.SizeAll : Cursors.Default;
            return;
        }
        int dx = e.X - _dragOrigin.X, dy = e.Y - _dragOrigin.Y;
        if (!_moved)
        {
            if (Math.Abs(dx) + Math.Abs(dy) <= 3) return;
            _moved = true;
            _userPlaced = true;
            DragStarted?.Invoke();
        }
        Location = new Point(Left + dx, Top + dy);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _resizeEdges != ReportResizeEdges.None)
        {
            _resizeEdges = ReportResizeEdges.None;
            Capture = false;
            Cursor = Cursors.Default;
            return; // 尺寸调整不走 DragFinished 的自动吸附/扩高。
        }
        if (e.Button != MouseButtons.Left || !_dragging) return;
        _dragging = false;
        Capture = false;
        if (_moved) DragFinished?.Invoke();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!Capture) Cursor = Cursors.Default;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        _resizeEdges = ReportResizeEdges.None;
        _dragging = false;
        Cursor = Cursors.Default;
    }

    /// <summary>
    /// 播报有新行：主窗的刷新入口会主动调 <see cref="Sync"/>（和卡片同一时刻）；
    /// 窗口自己收到事件时也走这里——同一帧内合并成一次刷新，不再每行一次 BeginInvoke + ScrollToCaret。
    /// </summary>
    private void OnBroadcastChanged() => Sync();

    /// <summary>在本控件线程上把"还没画的行"补上去。可从任意线程调用。</summary>
    public void Sync()
    {
        if (!IsHandleCreated || IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            if (_syncQueued) return;
            _syncQueued = true;
            try { BeginInvoke(new Action(() => { _syncQueued = false; RefreshText(); })); }
            catch { _syncQueued = false; }
            return;
        }
        if (_syncQueued) _syncQueued = false;
        RefreshText();
    }

    // 只清本窗口的展示游标，不能清除共享播报模型或改变局次。
    internal void ClearSnapshotDisplay()
    {
        if (!_syncFromSnapshot || IsDisposed || Disposing) return;
        _snapshotReport = null;
        _cursor.Generation = -1;
        _cursor.Position = _cursor.RetainedStart = 0;
        _cursor.Reset = false;
        _incoming.Clear();
        _incomingRounds.Clear();
        _displayCharCounts.Clear();
        _displayRound = 0;
        _text.Clear();
        _text.ClearUndo();
        SetActiveMarks("", "");
        SetDelayStatus("");
        Text = "战斗播报 - 天机微端";
    }

    public void Sync(BattleSnapshot snapshot)
    {
        _snapshotReport = (snapshot.BroadcastGeneration, snapshot.BroadcastRevision);
        RefreshText();
        if (_cursor.Generation == snapshot.BroadcastGeneration)
            Text = string.IsNullOrEmpty(snapshot.State.RivalName) ? "战斗播报 - 天机微端"
                : "战斗播报 - " + snapshot.State.RivalName + " | 天机微端";
    }

    public (int Generation, int Revision) DisplayedPosition => (_cursor.Generation, _cursor.Position);

    public void PaintNow()
    {
        Update();
        _text.Update();
    }

    private static readonly Color CInk = Color.FromArgb(0x22, 0x22, 0x22);
    private static readonly Color CMuted = Color.FromArgb(0x62, 0x68, 0x70);
    private static readonly Color CRed = Color.FromArgb(0xD0, 0x2A, 0x2A);

    private void RefreshText(bool recolor = false)
    {
        if (IsDisposed || (_syncFromSnapshot && _snapshotReport is null)) return;
        if (!_syncFromSnapshot && !string.IsNullOrEmpty(_broadcast.Rival))
            Text = "战斗播报 - " + _broadcast.Rival + " | 天机微端";

        // 按"累计行号"增量读：行数到 400 封顶也不会停更。
        int generation = _cursor.Generation;
        int retainedStart = _cursor.RetainedStart;
        var content = BattleDisplayOptions.ReportContent(Program.Config);
        if (recolor || content != _visibleContent) _cursor.Generation = -1;
        _visibleContent = content;
        if (!_broadcast.Read(_cursor, _incoming, _incomingRounds, _snapshotReport, boundedDisplay: true, visible: content)) return;
        bool hasVisibleLines = _incoming.Any(line => line.Length > 0);
        if (!_cursor.Reset && !hasVisibleLines)
        {
            _displayCharCounts.AddRange(Enumerable.Repeat(0, _incoming.Count));
            return;
        }

        bool newBattle = generation != _cursor.Generation;
        bool follow = newBattle || _text.FollowingLatest;
        bool rebuilt = _cursor.Reset;
        int selection = 0, length = 0, anchor = 0, anchorY = 0, removed = 0;
        int? previousFirstLength = null;
        int insertedPrefix = 0;
        var position = new Point();
        if (!follow)
        {
            selection = _text.SelectionStart;
            length = _text.SelectionLength;
            ScrollMessage(_text.Handle, 0x04DD, IntPtr.Zero, ref position); // EM_GETSCROLLPOS
            if (rebuilt)
            {
                anchor = _text.GetCharIndexFromPosition(Point.Empty);
                anchorY = _text.GetPositionFromCharIndex(anchor).Y;
                int dropped = Math.Clamp(_cursor.RetainedStart - retainedStart, 0, _displayCharCounts.Count);
                removed = _displayCharCounts.Take(dropped).Sum();
                if (dropped < _displayCharCounts.Count) previousFirstLength = _displayCharCounts[dropped];
            }
        }
        RedrawMessage(_text.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero); // WM_SETREDRAW
        _text.SuspendLayout();
        try
        {
            if (_cursor.Reset)                 // 换局 / 落后超过 400 行：整块重画
            {
                _text.Clear();
                _displayRound = 0;
                _displayCharCounts.Clear();
                _cursor.Reset = false;
            }
            // RichEdit 把字符字号存成磅。按正文窗口的 DPI 从目标像素换算一次，整批短行共用。
            using var reportFont = RichEditFont(BodyFontPixels, _text.DeviceDpi);
            for (int i = 0; i < _incoming.Count; i++)
            {
                int before = _text.TextLength;
                if (_incoming[i].Length > 0) AppendLine(_incoming[i], _incomingRounds[i], reportFont);
                _displayCharCounts.Add(_text.TextLength - before);
            }
            if (previousFirstLength is int oldLength && _displayCharCounts.Count > 0)
                insertedPrefix = _displayCharCounts[0] - oldLength; // 首条保留消息可能补回合标题。
            _text.ClearUndo(); // 只读播报不需要保存程序追加/重排的撤销历史。
        }
        finally
        {
            _text.ResumeLayout();
            if (!follow)
            {
                int start = rebuilt ? BattleReportLayout.RebaseTextIndex(selection, removed, insertedPrefix, _text.TextLength)
                    : Math.Min(selection, _text.TextLength);
                int end = rebuilt ? BattleReportLayout.RebaseTextIndex(selection + length, removed, insertedPrefix, _text.TextLength)
                    : Math.Min(selection + length, _text.TextLength);
                _text.Select(start, Math.Max(0, end - start));
                if (rebuilt)
                {
                    int mapped = BattleReportLayout.RebaseTextIndex(anchor, removed, insertedPrefix, _text.TextLength);
                    var current = new Point();
                    ScrollMessage(_text.Handle, 0x04DD, IntPtr.Zero, ref current);
                    position.Y = Math.Max(0, current.Y + _text.GetPositionFromCharIndex(mapped).Y - (anchor < removed ? 0 : anchorY));
                }
                ScrollMessage(_text.Handle, 0x04DE, IntPtr.Zero, ref position); // EM_SETSCROLLPOS
            }
            RedrawMessage(_text.Handle, 0x000B, new IntPtr(1), IntPtr.Zero);
            _text.Invalidate();
        }

        if (follow && (newBattle || hasVisibleLines)) _text.FollowLatest();

        // 自检用：设了 TIANJI_RTF_DUMP 就把富文本存下来，验证颜色段
        if (Environment.GetEnvironmentVariable("TIANJI_RTF_DUMP") is { Length: > 0 } dump)
        {
            try { File.WriteAllText(dump, _text.Rtf); } catch { }
        }
    }

    private void AppendLine(string line, int round, Font reportFont)
    {
        const string separator = "===Round:";
        if (line.StartsWith(separator, StringComparison.Ordinal) && line.EndsWith("===", StringComparison.Ordinal) &&
            int.TryParse(line.AsSpan(separator.Length, line.Length - separator.Length - 3), out int legacyRound))
        {
            WriteRound(legacyRound, reportFont);
            return;
        }

        const string prefix = "[Round-";
        if (line.StartsWith(prefix, StringComparison.Ordinal))
        {
            int end = line.IndexOf("] ", StringComparison.Ordinal);
            if (end > prefix.Length && int.TryParse(line.AsSpan(prefix.Length, end - prefix.Length), out int taggedRound))
            {
                round = taggedRound;
                line = line[(end + 2)..];
            }
        }

        line = line.Replace('\r', ' ').Replace('\n', ' ');
        bool summary = line.StartsWith("历经", StringComparison.Ordinal) && line.EndsWith("战斗结束。", StringComparison.Ordinal);
        if (!summary) WriteRound(round, reportFont);
        using var fitted = FitLineFont(line, reportFont);
        Font lineFont = fitted ?? reportFont;
        Color color = line.StartsWith("⚠", StringComparison.Ordinal) || line.StartsWith("[卡秒]", StringComparison.Ordinal) ? CRed :
            BattleReportLayout.IsActiveAction(line) ? CInk : CMuted;
        int offset = 0;
        foreach (var (start, length) in BattleBroadcast.StatusHighlights(line)
                     .Concat(BattleBroadcast.BlindHighlights(line))
                     .Concat(BattleReportLayout.SegmentNumbers(line)).OrderBy(range => range.Start))
        {
            if (start > offset) Write(line[offset..start], color, lineFont: lineFont);
            Write(line.Substring(start, length), CRed, lineFont: lineFont);
            offset = start + length;
        }
        if (offset < line.Length) Write(line[offset..], color, lineFont: lineFont);
        Write(Environment.NewLine, CInk, lineFont: lineFont);
    }

    private void WriteRound(int round, Font reportFont)
    {
        if (round <= 0 || round == _displayRound) return;
        string line = $"====Round:{round}====";
        using var fitted = FitLineFont(line, reportFont);
        Write(line + Environment.NewLine, CInk, lineFont: fitted ?? reportFont, heading: true);
        _displayRound = round;
    }

    private Font RichEditFont(float pixels, int dpi) => new(_textFont.FontFamily, pixels * 72f / dpi,
        _textFont.Style, GraphicsUnit.Point, _textFont.GdiCharSet, _textFont.GdiVerticalFont);

    private Font? FitLineFont(string line, Font reportFont)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int available = Math.Max(1, _text.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - S(6));
        int width = TextRenderer.MeasureText(line, reportFont, Size.Empty, flags).Width;
        if (width <= available) return null;
        float pixels = Math.Max(0.25f, BattleReportLayout.FitFontPixels(BodyFontPixels, width, available));
        // GDI量化后可能比比例估算略宽，继续测量，确保颜色分段前整句已适配。
        for (int i = 0; i < 12; i++)
        {
            var font = RichEditFont(pixels, _text.DeviceDpi);
            if (TextRenderer.MeasureText(line, font, Size.Empty, flags).Width <= available || pixels <= 0.25f) return font;
            font.Dispose();
            pixels = Math.Max(0.25f, pixels * 0.9f);
        }
        return RichEditFont(pixels, _text.DeviceDpi);
    }

    private void Write(string text, Color color, Font lineFont, bool heading = false)
    {
        _text.SelectionStart = _text.TextLength;
        _text.SelectionLength = 0;
        _text.SelectionColor = ReportInk(color);
        _text.SelectionFont = lineFont;
        float pixels = lineFont.SizeInPoints * _text.DeviceDpi / 72f;
        float fontScale = pixels / 14f;
        float twips = 1440f / Math.Max(1, _text.DeviceDpi);
        var paragraph = new ParagraphFormat
        {
            Size = (uint)Marshal.SizeOf<ParagraphFormat>(),
            Mask = 0x40 | 0x80 | 0x100, // PFM_SPACEBEFORE / SPACEAFTER / LINESPACING
            Tabs = new int[32],
            SpaceBefore = heading && _text.TextLength > 0 ? (int)Math.Round(2 * fontScale * twips) : 0,
            SpaceAfter = heading ? 0 : (int)Math.Round(fontScale * twips),
            LineSpacing = (int)Math.Round(Math.Ceiling(pixels * 1.2f) * twips),
            LineSpacingRule = 3, // 最小行距；较大的用户字体仍完整显示，不截字。
        };
        ParagraphMessage(_text.Handle, 0x0447, IntPtr.Zero, ref paragraph);
        _text.AppendText(text);
    }

    private Color ReportInk(Color color)
    {
        if (!_paperPalette) return TjTheme.AT(color);
        if (color == CRed) return Color.FromArgb(0xA6, 0x32, 0x37);
        if (color == CMuted) return Color.FromArgb(0x6A, 0x5F, 0x52);
        return Color.FromArgb(0x30, 0x30, 0x39);
    }

    /// <summary>阵亡厄影队友名字及当前时轮进度自绘，其余保留原Label绘制和量字。</summary>
    private sealed class MarkLabel : Label
    {
        internal void PaintCapture(Graphics graphics, Rectangle viewport)
        {
            if (!Visible || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var bounds = new Rectangle(viewport.X + Left, viewport.Y + Top, ClientSize.Width, ClientSize.Height);
            var clip = Rectangle.Intersect(viewport, bounds);
            if (clip.IsEmpty) return;
            var state = graphics.Save();
            try
            {
                graphics.SetClip(clip, System.Drawing.Drawing2D.CombineMode.Intersect);
                graphics.TranslateTransform(bounds.X, bounds.Y);
                using var e = new PaintEventArgs(graphics, ClientRectangle);
                OnPaintBackground(e);
                OnPaint(e);
                if (BorderStyle != BorderStyle.None)
                    ControlPaint.DrawBorder(graphics, ClientRectangle, TjTheme.ToolbarLine, ButtonBorderStyle.Solid);
            }
            finally { graphics.Restore(state); }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if (LiquidGlassTheme.Active)
                LiquidGlassTheme.Material(e.Graphics, ClientRectangle, LiquidGlassTheme.Card,
                    Math.Max(4, LiquidGlassTheme.Radius * DeviceDpi / 96));
        }
        private CharacterRange[] _strikeNames = Array.Empty<CharacterRange>();
        private readonly ToolTip _wheelTip = ClientToolTips.Attach(new() { AutoPopDelay = 20000, ShowAlways = true });
        public string RawText { get; private set; } = "";
        public bool HasStrikeNames => _strikeNames.Length > 0;
        public TimeWheelProgress? Wheel { get; private set; }
        public TimeWheelProgress? VisibleWheel => Wheel is { } wheel && wheel.Min < wheel.Limit ? wheel : null;
        public int WheelHeight => VisibleWheel is null ? 0 : Font.Height + 14;

        public void SetWheel(TimeWheelProgress? wheel)
        {
            Wheel = wheel is { Display: not null } ? wheel : null;
            _wheelTip.SetToolTip(this, wheel?.Tip + (VisibleWheel is null ? "" : "\n进度条节点间距已压缩，标注数值仍为实际触发点。"));
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _wheelTip.Dispose();
            base.Dispose(disposing);
        }

        public void SetRawText(string raw)
        {
            if (RawText == raw) return;
            RawText = raw;
            var prepared = MarkTipStyle.Prepare(raw);
            _strikeNames = prepared.StrikeRanges;
            Text = prepared.CleanText;
            Invalidate(); // 活/死切换可能只有样式变化，清理后的名字文本完全相同。
        }

        public int StyledHeight(int width)
        {
            int border = BorderStyle == BorderStyle.None ? 0 : 2;
            using var graphics = CreateGraphics();
            using var format = StringFormat.GenericDefault;
            int contentWidth = Math.Max(1, width - Padding.Horizontal - border);
            return (int)Math.Ceiling(graphics.MeasureString(Text, Font, contentWidth, format).Height)
                + Padding.Vertical + border;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var bounds = new RectangleF(Padding.Left, Padding.Top,
                Math.Max(0, ClientSize.Width - Padding.Horizontal), Math.Max(0, ClientSize.Height - Padding.Vertical - WheelHeight));
            bool plainLabel = !HasStrikeNames && VisibleWheel is null && !WindowPrintContext.Active;
            if (plainLabel && !UseCompatibleTextRendering) { base.OnPaint(e); return; }

            // 高 DPI 兼容标签和自绘摘要都用 GDI+。只在画摘要文字时指定平滑方式。
            var oldHint = e.Graphics.TextRenderingHint;
            try
            {
                e.Graphics.TextRenderingHint = WindowPrintContext.Active
                    ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.ClearTypeGridFit;
                if (plainLabel) { base.OnPaint(e); return; }
                MarkTipStyle.Draw(e.Graphics, Text, Font, ForeColor, bounds, _strikeNames);
            }
            finally { e.Graphics.TextRenderingHint = oldHint; }
            if (VisibleWheel is not { } wheel || bounds.Width < 20) return;
            var bar = new RectangleF(bounds.Left + 3, bounds.Bottom + 4, Math.Min(bounds.Width - 6, 260f * DeviceDpi / 96), 5);
            int[] nodes = wheel.Nodes;
            // 触发前区间只占18%，其余节点等距。
            float At(long value)
            {
                double n = Math.Clamp((double)value, 0, wheel.Limit);
                if (n <= nodes[0]) return bar.Left + bar.Width * .18f * (float)(n / Math.Max(1, nodes[0]));
                for (int i = 1; i < nodes.Length; i++)
                    if (n <= nodes[i]) return bar.Left + bar.Width * (.18f + .82f
                        * (i - 1 + (float)((n - nodes[i - 1]) / (nodes[i] - nodes[i - 1]))) / (nodes.Length - 1));
                return bar.Right;
            }
            using var track = new SolidBrush(Color.FromArgb(65, ForeColor));
            var wheelColor = LiquidGlassTheme.Active ? LiquidGlassTheme.Accent : Color.FromArgb(0x2F, 0x95, 0xBA);
            using var fill = new SolidBrush(wheelColor);
            using var ink = new SolidBrush(ForeColor);
            using var tick = new Pen(ForeColor, 1);
            e.Graphics.FillRectangle(track, bar);
            e.Graphics.FillRectangle(fill, bar.Left, bar.Top, At(wheel.Min) - bar.Left, bar.Height);
            e.Graphics.DrawLine(tick, At(wheel.Min), bar.Top - 3, At(wheel.Min), bar.Bottom + 2);
            e.Graphics.FillEllipse(fill, At(wheel.Min) - 3, bar.Top - 3, 6, 6);
            using var nodeFont = new Font(Font.FontFamily, Font.Size * .85f, FontStyle.Regular, Font.Unit);
            float labelRight = bounds.Left - 3;
            foreach (int value in nodes)
            {
                float x = At(value);
                e.Graphics.DrawLine(tick, x, bar.Top, x, bar.Bottom + 3);
                string text = value.ToString();
                float width = e.Graphics.MeasureString(text, nodeFont).Width;
                float left = Math.Clamp(x - width / 2, bounds.Left, Math.Max(bounds.Left, bounds.Right - width));
                if (left < labelRight + 3) continue; // 窄窗保留节点线，完整阈值在悬停中。
                e.Graphics.DrawString(text, nodeFont, ink, left, bar.Bottom + 3);
                labelRight = left + width;
            }
        }
    }

    /// <summary>右上角复制图标：两个叠起来的小方框。</summary>
    private sealed class CopyIcon : Control
    {
        public CopyIcon()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var background = new SolidBrush(TjTheme.AF(Color.FromArgb(0xE9, 0xE9, 0xE9))))
                g.FillRectangle(background, ClientRectangle);
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, ClientRectangle, LiquidGlassTheme.Card, 5);
            using var pen = new Pen(TjTheme.AL(Color.FromArgb(0x44, 0x44, 0x44)));
            g.DrawRectangle(pen, 3, 2, 9, 11);
            g.DrawRectangle(pen, 6, 5, 9, 11);
        }
    }
}
