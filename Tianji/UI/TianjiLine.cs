using System.Drawing;
using System.Windows.Forms;

namespace Tianji.UI;

/// <summary>
/// 单行输入（QQ 号 / 验证码用）。视觉跟 TianjiInput 同一套：深色圆角 + 金边，
/// 但不做卡密那种 4 位分组，只按 MaxLength 限制字符。
/// </summary>
internal sealed class TianjiLine : LauncherInputSurface
{
    private string _value = "";

    public TianjiLine()
    {
        BackColor = Color.FromArgb(0x0E, 0x0D, 0x0B);
        Height = 34;
    }

    public int MaxLength { get; set; } = 32;
    public bool AllowLetters { get; set; } = true;
    public string Placeholder { get; set; } = "";

    public event EventHandler? ValueChanged;

    public string Value
    {
        get => _value;
        set
        {
            _value = Filter(value);
            ValueChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
        }
    }

    private string Filter(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            bool ok = ch is >= '0' and <= '9' || (AllowLetters && (ch is >= 'A' and <= 'Z' || ch is >= 'a' and <= 'z'));
            if (!ok) continue;
            sb.Append(char.ToUpperInvariant(ch));
            if (sb.Length >= MaxLength) break;
        }
        return sb.ToString();
    }

    protected override void PaintValue(Graphics g, float h)
    {
        var font = LauncherTheme.Mono(11.5f);
        float x = 12;
        float y = (h - font.GetHeight(g)) / 2f;
        var text = _value.Length > 0 ? _value : Placeholder;
        var color = LiquidGlassTheme.Active ? (_value.Length == 0 ? LiquidGlassTheme.Muted : LiquidGlassTheme.Text) : _value.Length == 0 ? LauncherTheme.Alpha(LauncherTheme.PaperMid, 110) : LauncherTheme.Paper;
        LauncherTheme.Text(g, text, font, color, x, y, 1.6f);

        if (Focused && CaretOn)
        {
            float cx = x + LauncherTheme.Measure(g, _value, font, 1.6f) + 1;
            using var caret = new Pen(LauncherTheme.GoldHi, 1.2f);
            g.DrawLine(caret, cx, 9, cx, h - 9);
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
            if (_value.Length > 0)
            {
                _value = _value[..^1];
                ValueChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        if (e.Control && e.KeyCode == Keys.V)
        {
            try
            {
                if (Clipboard.ContainsText()) Value = Clipboard.GetText();
            }
            catch { }
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        var ch = e.KeyChar;
        if (ch is >= '0' and <= '9' || (AllowLetters && (ch is >= 'A' and <= 'Z' || ch is >= 'a' and <= 'z')))
        {
            if (_value.Length < MaxLength)
            {
                _value += char.ToUpperInvariant(ch);
                ValueChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
            }
        }
        e.Handled = true;
        base.OnKeyPress(e);
    }
}
