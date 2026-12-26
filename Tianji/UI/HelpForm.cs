using System.Drawing;
using System.Text;

namespace Tianji.UI;

/// <summary>离线内置使用说明；文案来自 docs/帮助-内置.md。</summary>
internal sealed class HelpForm : ClientSurfaceForm
{
    public HelpForm()
    {
        Text = "天机微端 · 使用说明";
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(620, 590);
        MinimumSize = new Size(420, 360);
        Font = UiFont.Pt(UiFont.DefaultFamily, 10f);
        BackColor = Color.FromArgb(30, 30, 31);
        ForeColor = Color.FromArgb(230, 230, 230);

        var text = new TextBox
        {
            Bounds = new Rectangle(20, 18, 580, 512),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            BackColor = BackColor,
            ForeColor = ForeColor,
            Text = ReadHelpText().Replace("\r\n", "\n").Replace("\n", "\r\n"),
            Margin = Padding.Empty,
        };
        var close = new Button
        {
            Text = "知道了",
            Bounds = new Rectangle(504, 546, 96, 30),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            DialogResult = DialogResult.OK,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(55, 55, 58),
            ForeColor = ForeColor,
            Margin = Padding.Empty,
            Cursor = Cursors.Hand,
        };
        close.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 94);
        Controls.Add(text);
        Controls.Add(close);
        AcceptButton = close;
        CancelButton = close;
        HandleCreated += (_, _) => AppearanceTheme.ApplyTitleBar(this, true);
        Shown += (_, _) =>
        {
            text.SelectionStart = 0;
            text.SelectionLength = 0;
            text.ScrollToCaret();
            close.Focus();
        };
    }

    private static string ReadHelpText()
    {
        using var stream = typeof(HelpForm).Assembly.GetManifestResourceStream("Tianji.HelpText")
            ?? throw new InvalidOperationException("内置使用说明资源缺失");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
