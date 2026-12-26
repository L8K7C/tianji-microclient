using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Tianji.UI;

/// <summary>
/// 天机 · 更新说明 / 更新内容：无边框、圆角、深空底 + 金线装裱，
/// 正文按字宽自动折行，滚轮翻页；右下角金色「知道了」。
///
/// 缩放兼容（2026-11-03）：整窗按 460×286 的设计稿写死，所有尺寸/字号都乘
/// <see cref="S"/>（= 当前宽度 / 460）。UiScaling.ApplyForm 放大 ClientSize 后，
/// 自绘内容跟着一起放大，不会出现「窗口变大、字还是原来那么小」。
/// </summary>
internal sealed class UpdateNotesForm : ClientSurfaceForm
{
    private const int BaseW = 460;
    private const int BasePad = 24;
    private const int BaseHeadH = 46;
    private const int BaseFootH = 54;

    private readonly string _title;
    private readonly string _text;
    private readonly bool _progressMode;

    private List<string> _lines = new();
    private int _wrappedForWidth = -1;
    private List<string> _wrappedCache = new();

    private int _scroll;
    private Rectangle _btnRect;
    private Rectangle _closeRect;
    private bool _hoverBtn;
    private bool _hoverClose;
    private bool _dragging;
    private Point _dragFrom;

    private double _progress;
    private string _progressLabel = "";

    /// <summary>当前缩放：100% 时为 1，UiScaling 放大窗口后自动变大。</summary>
    private float S => Math.Max(0.5f, Width / (float)BaseW);

    private int Pad => (int)Math.Round(BasePad * S);
    private int HeadH => (int)Math.Round(BaseHeadH * S);
    private int FootH => (int)Math.Round(BaseFootH * S);

    private Font HeadFont => LauncherTheme.Serif(15f * S);
    private Font BodyFont => LauncherTheme.Sans(13.5f * S);
    private Font BtnFont => LauncherTheme.Sans(13f * S);
    private Font HintFont => LauncherTheme.Sans(12f * S);
    private int LineHeight => (int)Math.Ceiling(BodyFont.GetHeight()) + (int)Math.Round(4 * S);

    public UpdateNotesForm(string text, string title = "天机 · 更新说明", bool progressMode = false)
    {
        _progressMode = progressMode;
        _title = string.IsNullOrWhiteSpace(title) ? "更新说明" : title;
        _text = text ?? string.Empty;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = LauncherTheme.Night0;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

        var estimate = Math.Max(3, Math.Min(8, _text.Replace("\r\n", "\n").Split('\n').Length + 1));
        ClientSize = new Size(BaseW, (int)((BaseHeadH + estimate * 22 + BaseFootH + 10)));
        UpdateRegion();
    }

    /// <summary>进度模式下调这个：ratio 0..1，label 显示在进度条上方。</summary>
    public void SetProgress(double ratio, string label)
    {
        void Apply()
        {
            _progress = Math.Clamp(ratio, 0, 1);
            _progressLabel = label ?? "";
            Invalidate();
        }
        if (InvokeRequired) BeginInvoke(new Action(Apply));
        else Apply();
    }

    private void UpdateRegion()
    {
        using var path = LauncherTheme.Round(new RectangleF(0, 0, Width, Height), 14f * S);
        Region = new Region(path);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width > 0) UpdateRegion();
    }

    /// <summary>按当前宽度折行；宽度变了（缩放）就重算。</summary>
    private List<string> Wrap(Graphics g)
    {
        var inner = Width - Pad * 2;
        if (_wrappedForWidth == inner) return _wrappedCache;

        var font = BodyFont;
        var result = new List<string>();
        var normalized = _text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var raw in normalized.Split('\n'))
        {
            if (raw.Length == 0) { result.Add(string.Empty); continue; }
            var line = "";
            foreach (var ch in raw)
            {
                var probe = line + ch;
                if (LauncherTheme.Measure(g, probe, font, 0.2f * S) > inner && line.Length > 0)
                {
                    result.Add(line);
                    line = ch.ToString();
                }
                else line = probe;
            }
            if (line.Length > 0) result.Add(line);
        }
        _wrappedCache = result;
        _wrappedForWidth = inner;
        return result;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        var s = S;
        var pad = Pad;
        var headH = HeadH;
        var footH = FootH;

        var full = new RectangleF(0, 0, Width, Height);
        using (var bg = new LinearGradientBrush(full, LauncherTheme.Night1, LauncherTheme.Night0, 90f))
            g.FillRectangle(bg, full);

        LauncherTheme.Nebula(g, new PointF(Width - 60 * s, -30 * s), 210 * s, 150 * s, LauncherTheme.Gold, 26);
        LauncherTheme.Nebula(g, new PointF(30 * s, Height + 20 * s), 190 * s, 130 * s, LauncherTheme.Jade, 16);

        using (var border = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, 58), Math.Max(1f, 1f * s)))
        using (var path = LauncherTheme.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 14f * s))
            g.DrawPath(border, path);
        LauncherTheme.Corners(g, new RectangleF(6 * s, 6 * s, Width - 12 * s, Height - 12 * s),
            LauncherTheme.Alpha(LauncherTheme.Gold, 96), 12f * s, 0f);

        // 标题
        LauncherTheme.Text(g, _title, HeadFont, LauncherTheme.GoldHi, pad, 14 * s, 1.4f * s);
        LauncherTheme.HLine(g, pad, headH, Width - pad * 2, LauncherTheme.Alpha(LauncherTheme.Gold, 52));

        // 关闭
        var cx = Width - pad - 14 * s;
        var cy = 20f * s;
        _closeRect = _progressMode ? Rectangle.Empty
            : new Rectangle((int)(cx - 8 * s), (int)(cy - 8 * s), (int)(26 * s), (int)(26 * s));
        if (!_progressMode)
        {
            var crossColor = _hoverClose ? LauncherTheme.GoldHi : LauncherTheme.Alpha(LauncherTheme.PaperMid, 180);
            using var pen = new Pen(crossColor, Math.Max(1f, 1.2f * s));
            g.DrawLine(pen, cx - 4 * s, cy + 2 * s, cx + 4 * s, cy + 10 * s);
            g.DrawLine(pen, cx + 4 * s, cy + 2 * s, cx - 4 * s, cy + 10 * s);
        }

        // 正文
        _lines = Wrap(g);
        var bodyFont = BodyFont;
        var lineH = LineHeight;
        var bodyRect = new Rectangle(pad, headH + (int)(8 * s), Width - pad * 2, Height - headH - footH - (int)(8 * s));
        var visible = Math.Max(1, bodyRect.Height / Math.Max(1, lineH));
        var maxScroll = Math.Max(0, _lines.Count - visible);
        if (_scroll > maxScroll) _scroll = maxScroll;
        var state = g.Save();
        g.SetClip(bodyRect);
        for (var i = 0; i < visible; i++)
        {
            var idx = _scroll + i;
            if (idx >= _lines.Count) break;
            var line = _lines[idx];
            var isFeedback = line.StartsWith("有问题请加群反馈", StringComparison.Ordinal);
            var isVersion = line.StartsWith("版本 ", StringComparison.Ordinal);
            var font = isVersion ? LauncherTheme.Mono(13f * s) : bodyFont;
            var color = isVersion ? LauncherTheme.GoldHi
                : isFeedback ? LauncherTheme.Alpha(LauncherTheme.Gold, 225)
                : LauncherTheme.Paper;
            LauncherTheme.Text(g, line, font, color, bodyRect.X, bodyRect.Y + i * lineH, (isVersion ? 0.6f : 0.2f) * s);
        }
        g.Restore(state);

        if (maxScroll > 0)
        {
            var trackH = bodyRect.Height - 8 * s;
            var thumbH = Math.Max(24f * s, trackH * visible / (float)_lines.Count);
            var thumbY = bodyRect.Y + 4 * s + (trackH - thumbH) * (_scroll / (float)maxScroll);
            using var thumb = new SolidBrush(LauncherTheme.Alpha(LauncherTheme.Gold, 110));
            g.FillRectangle(thumb, Width - 12 * s, thumbY, 2.5f * s, thumbH);
        }

        // 底栏
        LauncherTheme.HLine(g, pad, Height - footH, Width - pad * 2, LauncherTheme.Alpha(LauncherTheme.Gold, 40));
        if (_progressMode)
        {
            var barRect = new Rectangle(pad, Height - footH + (int)(22 * s), Width - pad * 2, (int)Math.Max(4, 8 * s));
            using (var track = new SolidBrush(LauncherTheme.Alpha(LauncherTheme.Gold, 26)))
            using (var path = LauncherTheme.Round(barRect, 4f * s))
                g.FillPath(track, path);
            var inner = new Rectangle(barRect.X, barRect.Y, Math.Max(2, (int)(barRect.Width * _progress)), barRect.Height);
            using (var fill = new SolidBrush(LauncherTheme.Gold))
            using (var path = LauncherTheme.Round(inner, 4f * s))
                g.FillPath(fill, path);
            LauncherTheme.Text(g, _progressLabel, HintFont, LauncherTheme.PaperMid, pad, Height - footH + 2 * s, 0.3f * s);
            _btnRect = Rectangle.Empty;
            return;
        }

        LauncherTheme.Text(g, "Esc 关闭 · 滚轮翻页", HintFont, LauncherTheme.Mute, pad, Height - footH + 18 * s, 0.3f * s);

        _btnRect = new Rectangle(Width - pad - (int)(96 * s), Height - footH + (int)(12 * s), (int)(96 * s), (int)(30 * s));
        using (var fill = new SolidBrush(_hoverBtn ? LauncherTheme.Alpha(LauncherTheme.Gold, 34) : LauncherTheme.Alpha(LauncherTheme.Gold, 14)))
        using (var path = LauncherTheme.Round(_btnRect, 8f * s))
        using (var edge = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, _hoverBtn ? 190 : 120), Math.Max(1f, s)))
        {
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
        LauncherTheme.TextCenter(g, "知道了", BtnFont, _hoverBtn ? LauncherTheme.GoldHi : LauncherTheme.Paper, _btnRect, 1.2f * s);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta > 0) _scroll = Math.Max(0, _scroll - 1);
        else _scroll++;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_btnRect.Contains(e.Location) || (!_closeRect.IsEmpty && _closeRect.Contains(e.Location))) return;
        _dragging = true;
        _dragFrom = e.Location;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
        if (_btnRect.Contains(e.Location) || (!_closeRect.IsEmpty && _closeRect.Contains(e.Location))) Close();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            Left += e.X - _dragFrom.X;
            Top += e.Y - _dragFrom.Y;
            return;
        }
        var hb = _btnRect.Contains(e.Location);
        var hc = !_closeRect.IsEmpty && _closeRect.Contains(e.Location);
        if (hb != _hoverBtn || hc != _hoverClose)
        {
            _hoverBtn = hb;
            _hoverClose = hc;
            Cursor = hb || hc ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData is Keys.Escape or Keys.Enter)
        {
            Close();
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }
}
