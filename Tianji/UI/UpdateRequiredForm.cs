using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Tianji.UI;

/// <summary>
/// 版本过低提示：远程更新已下线，只引导用户去群文件覆盖安装，不再提供任何自动下载。
/// </summary>
internal sealed class UpdateRequiredForm : ClientSurfaceForm
{
    private const int BaseW = 560;
    private const int BaseH = 300;
    private const int BasePad = 26;
    private const int BaseFootH = 64;
    private const int BW = 116;
    private const int BH = 32;

    private readonly string _current;
    private readonly string _latest;
    private readonly string _hint;
    private string _copyStatus = "";

    private Rectangle _primaryRect;
    private Rectangle _secondaryRect;
    private bool _hoverPrimary;
    private bool _hoverSecondary;

    private float S => Math.Max(0.6f, Width / (float)BaseW);
    private int Pad => (int)Math.Round(BasePad * S);
    private int FootH => (int)Math.Round(BaseFootH * S);
    private Font HeadFont => LauncherTheme.Serif(15f * S);
    private Font BodyFont => LauncherTheme.Sans(12f * S);
    private Font MonoFont => LauncherTheme.Mono(12.5f * S);
    private Font HintFont => LauncherTheme.Sans(10.5f * S);

    public UpdateRequiredForm(string currentVersion, string minVersion, string hint)
    {
        _current = string.IsNullOrWhiteSpace(currentVersion) ? "未知" : currentVersion;
        _latest = string.IsNullOrWhiteSpace(minVersion) ? "最新版" : minVersion;
        _hint = hint ?? "";

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = LauncherTheme.Night0;
        Text = "天机微端 · 需要更新";
        DoubleBuffered = true;
        KeyPreview = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        ClientSize = new Size(BaseW, BaseH);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var s = S;
        var pad = Pad;

        using (var bg = new LinearGradientBrush(new RectangleF(0, 0, Width, Height),
                   LauncherTheme.Night0, LauncherTheme.Night1, 90f))
            g.FillRectangle(bg, new RectangleF(0, 0, Width, Height));
        using (var border = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, 58), Math.Max(1f, s)))
        using (var path = LauncherTheme.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 14f * s))
            g.DrawPath(border, path);
        LauncherTheme.Corners(g, new RectangleF(6 * s, 6 * s, Width - 12 * s, Height - 12 * s),
            LauncherTheme.Alpha(LauncherTheme.Gold, 96), 12f * s, 0f);

        LauncherTheme.Text(g, "天机微端 · 需要更新", HeadFont, LauncherTheme.GoldHi, pad, 14 * s, 1.4f * s);
        LauncherTheme.HLine(g, pad, (int)Math.Round(48 * s), Width - pad * 2, LauncherTheme.Alpha(LauncherTheme.Gold, 52));

        var y = 48 * s + 12 * s;
        LauncherTheme.Text(g, "当前版本 " + _current + "    最新版本 " + _latest, MonoFont, LauncherTheme.Paper, pad, y, 0.4f * s);
        y += MonoFont.GetHeight() + 10 * s;

        foreach (var line in new[]
                 {
                     "这个版本已经停止使用，请更新后再进入游戏。",
                     "远程更新已关闭：请到 QQ 群文件下载最新版，覆盖旧文件后重新打开。",
                 })
        {
            LauncherTheme.Text(g, line, BodyFont, LauncherTheme.Paper, pad, y, 0.2f * s);
            y += BodyFont.GetHeight() + 3 * s;
        }

        y += 4 * s;
        var hint = string.IsNullOrWhiteSpace(_hint) ? "1群 1125266802 → 群文件 → 天机微端 最新版" : _hint;
        LauncherTheme.Text(g, "下载位置：" + hint, HintFont, LauncherTheme.Alpha(LauncherTheme.Paper, 225), pad, y, 0.2f * s);
        y += HintFont.GetHeight() + 6 * s;
        LauncherTheme.Text(g, "覆盖安装不会清除账号和配置；更新后再启动即可。", HintFont,
            LauncherTheme.Alpha(LauncherTheme.PaperMid, 210), pad, y, 0.2f * s);

        if (_copyStatus.Length > 0)
            LauncherTheme.Text(g, _copyStatus, HintFont, LauncherTheme.Jade, pad, Height - (int)(FootH * s) - (int)(28 * s), 0.2f * s);

        var footTop = Height - FootH;
        var bw = (int)(BW * s);
        var bh = (int)(BH * s);
        var primary = new Rectangle(Width - pad - bw, footTop + (int)(14 * s), bw, bh);
        var secondary = new Rectangle(primary.X - (int)(12 * s) - bw, primary.Y, bw, bh);
        _primaryRect = primary;
        _secondaryRect = secondary;
        DrawButton(g, primary, "复制群号", true, _hoverPrimary);
        DrawButton(g, secondary, "退出", false, _hoverSecondary);
    }

    private void DrawButton(Graphics g, Rectangle r, string text, bool primary, bool hover)
    {
        var s = S;
        using var fill = new SolidBrush(primary
            ? LauncherTheme.Alpha(LauncherTheme.Gold, hover ? 60 : 38)
            : LauncherTheme.Alpha(LauncherTheme.Gold, hover ? 24 : 10));
        using var path = LauncherTheme.Round(r, 8f * s);
        using var edge = new Pen(LauncherTheme.Alpha(LauncherTheme.Gold, primary ? (hover ? 210 : 150) : (hover ? 150 : 90)),
            Math.Max(1f, s));
        g.FillPath(fill, path);
        g.DrawPath(edge, path);
        LauncherTheme.Text(g, text, LauncherTheme.Sans(11.5f * s),
            primary ? LauncherTheme.GoldHi : LauncherTheme.Paper, r.X + 14f * s, r.Y + 7f * s, 1.0f * s);
    }

    private void Hit(Point p)
    {
        if (_primaryRect.Contains(p))
        {
            try
            {
                Clipboard.SetText("1125266802");
                _copyStatus = "群号 1125266802 已复制，去 QQ 搜索即可打开群文件";
            }
            catch { _copyStatus = "复制失败，请手动在 QQ 搜索 1125266802"; }
            Invalidate();
            return;
        }
        if (_secondaryRect.Contains(p)) Close();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hp = _primaryRect.Contains(e.Location);
        var hs = _secondaryRect.Contains(e.Location);
        if (hp != _hoverPrimary || hs != _hoverSecondary)
        {
            _hoverPrimary = hp;
            _hoverSecondary = hs;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) Hit(e.Location);
    }
}
