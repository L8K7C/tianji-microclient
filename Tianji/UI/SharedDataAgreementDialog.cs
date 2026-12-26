using Tianji.Core.Replay;

namespace Tianji.UI;

internal sealed class SharedDataAgreementDialog : ClientSurfaceForm
{
    public SharedDataAgreementDialog(bool signedIn, bool accepted)
    {
        Text = SharedDataConsent.Title;
        Font = UiFont.Pt("Microsoft YaHei UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(570, 390);
        MinimumSize = new Size(470, 320);
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;

        using var stream = typeof(SharedDataAgreementDialog).Assembly
            .GetManifestResourceStream("Tianji.SharedDataAgreement");
        using var reader = stream is null ? null : new StreamReader(stream);
        string? agreement = reader?.ReadToEnd();

        var layout = new ClientGlassTablePanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            Margin = new Padding(3, 0, 3, 8),
            Text = !signedIn ? "协议默认启用，登录游戏后为当前账号保存。" : accepted
                ? "协议默认启用。共享数据和同步回放分别设置。"
                : "协议设置尚未保存，可关闭窗口后重试。",
        }, 0, 0);
        var content = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window,
            Text = (agreement ?? "协议暂时无法读取。").ReplaceLineEndings(Environment.NewLine),
        };
        layout.Controls.Add(content, 0, 1);
        var actions = new ClientGlassFlowPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        layout.Controls.Add(actions, 0, 2);

        var close = new Button { AutoSize = true, Text = "关闭", DialogResult = DialogResult.Cancel };
        actions.Controls.Add(close);
        CancelButton = close;
        Shown += (_, _) => { content.Focus(); content.Select(0, 0); };
    }
}
