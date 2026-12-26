using System.Drawing;
using System.Windows.Forms;
using Tianji.Core;

namespace Tianji.UI;

/// <summary>
/// 卡密输入：自绘 48px 内凹框，Consolas 15 + 4.5px 字距，自动按 4 位分组。
/// 只接受 A-Z/0-9，长度 16；不做选区，光标固定在末尾（卡密框够用）。
/// </summary>
internal sealed class TianjiInput : LauncherInputSurface
{
    private string _raw = "";

    public event EventHandler? KeyChanged;

    public TianjiInput() => BackColor = TianjiBrand.CoverInk;

    public string Raw => _raw;

    public void SetKey(string? key)
    {
        _raw = TianjiLicense.Normalize(key);
        Invalidate();
    }

    /// <summary>卡密默认掩码（TJ00-****-****-E625），由启动器的「显示」开关控制。</summary>
    public bool Masked { get; set; } = true;

    /// <summary>掩码后的展示文本：首组 + 末 4 位，中间打星。</summary>
    public string Display()
    {
        if (_raw.Length == 0) return "请输入卡密";
        var full = TianjiLicense.Format(_raw);
        if (!Masked || full.Length < 13) return full;
        return full[..5] + "****-****-" + full[^4..];
    }

    protected override void PaintValue(Graphics g, float h)
    {
        var font = LauncherTheme.Mono(15f);
        float x = 16;
        float y = (h - font.GetHeight(g)) / 2f;
        var display = Display();
        var color = LiquidGlassTheme.Active ? (_raw.Length == 0 ? LiquidGlassTheme.Muted : LiquidGlassTheme.Text) : _raw.Length == 0 ? LauncherTheme.Alpha(LauncherTheme.PaperMid, 120) : LauncherTheme.Paper;
        LauncherTheme.Text(g, display, font, color, x, y, 3.2f);

        if (Focused && CaretOn)
        {
            float cx = x + LauncherTheme.Measure(g, display, font, 3.2f) + 1;
            using var caret = new Pen(LauncherTheme.GoldHi, 1.2f);
            g.DrawLine(caret, cx, 12, cx, h - 12);
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        var code = keyData & Keys.KeyCode;
        return code is Keys.Back or Keys.Delete || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Back)
        {
            if (_raw.Length > 0) _raw = _raw[..^1];
            Changed();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.V)
        {
            Paste();
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        var ch = e.KeyChar;
        if (ch is >= '0' and <= '9' || ch is >= 'A' and <= 'Z' || ch is >= 'a' and <= 'z')
        {
            if (_raw.Length < 16)
                _raw += char.ToUpperInvariant(ch);
            Changed();
        }
        e.Handled = true;
        base.OnKeyPress(e);
    }

    private void Paste()
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            var text = TianjiLicense.Normalize(Clipboard.GetText());
            if (text.Length > 16) text = text[..16];
            if (text.Length == 0) return;
            _raw = text;
            Changed();
        }
        catch { /* 剪贴板被占用 */ }
    }

    private void Changed()
    {
        CaretOn = true;
        KeyChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }
}
