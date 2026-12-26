namespace Tianji.UI;

/// <summary>黑名单/踢下线时置顶显示原因，用户点退出或 15 秒后进程结束。</summary>
internal sealed class TerminateDialog : ClientSurfaceForm
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15_000 };

    public TerminateDialog(string reason)
    {
        Text = "授权已停止";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        TopMost = true;
        ClientSize = new Size(430, 190);
        BackColor = Color.FromArgb(18, 21, 28);
        ForeColor = Color.FromArgb(230, 233, 240);
        Font = UiFont.Pt("Microsoft YaHei UI", 9.5f);

        Controls.Add(new Label
        {
            Text = "该 QQ 已被禁用",
            AutoSize = true,
            Font = UiFont.Pt("Microsoft YaHei UI", 14f, FontStyle.Bold),
            ForeColor = Color.FromArgb(229, 83, 75),
            Location = new Point(24, 22),
        });

        Controls.Add(new Label
        {
            Text = string.IsNullOrWhiteSpace(reason) ? "客户端将退出。" : reason,
            AutoSize = false,
            Size = new Size(382, 62),
            Location = new Point(24, 62),
            ForeColor = Color.FromArgb(200, 205, 216),
        });

        var quit = new Button
        {
            Text = "退出",
            DialogResult = DialogResult.OK,
            Size = new Size(96, 30),
            Location = new Point(310, 140),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(217, 180, 91),
            ForeColor = Color.FromArgb(22, 19, 10),
        };
        quit.FlatAppearance.BorderSize = 0;
        Controls.Add(quit);
        AcceptButton = quit;
        CancelButton = quit;

        _timer.Tick += (_, _) => { _timer.Stop(); Close(); };
        Shown += (_, _) => _timer.Start();
        FormClosed += (_, _) => _timer.Dispose();
    }
}
