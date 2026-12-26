namespace Tianji.UI;

/// <summary>
/// 天梯匹配到屏蔽名单玩家时弹出的等待窗：告诉用户本局已放弃、不要出手，
/// 倒计时 60 秒（服务端作废需要的时间），到点后「确定」才可点。
/// 给玩家一个明确的"别动手"提示，避免误操作把作废变成自己判负。
/// </summary>
internal sealed class BlacklistWaitForm : ClientSurfaceForm
{
    private readonly Label _countdown = new();
    private readonly Button _ok = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private int _left;

    public BlacklistWaitForm(uint opponentUin, int seconds = 60)
    {
        _left = Math.Max(1, seconds);
        Text = "本局已放弃 · 天机微端";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 190);
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 9F);

        var title = new Label
        {
            Text = "对面是屏蔽名单里的玩家",
            Left = 20, Top = 18, Width = 380, Height = 26,
            Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
        };
        var who = new Label
        {
            Text = $"QQ {opponentUin}",
            Left = 20, Top = 48, Width = 380, Height = 22,
            ForeColor = Color.FromArgb(200, 60, 60),
        };
        var tip = new Label
        {
            Text = "本局已放弃：请不要出招，也不要关闭游戏。\n服务端大约 1 分钟后会把这一局作废——\n这样你不扣次数、不扣分。",
            Left = 20, Top = 72, Width = 380, Height = 60,
        };
        _countdown.Left = 20;
        _countdown.Top = 134;
        _countdown.Width = 240;
        _countdown.Height = 24;
        _countdown.ForeColor = Color.FromArgb(0, 120, 200);

        _ok.Text = "确定";
        _ok.Left = 300;
        _ok.Top = 130;
        _ok.Width = 96;
        _ok.Height = 30;
        _ok.Enabled = false;
        _ok.Click += (_, _) => Close();

        Controls.AddRange(new Control[] { title, who, tip, _countdown, _ok });

        _timer.Tick += (_, _) =>
        {
            _left--;
            if (_left > 0)
            {
                UpdateCountdown();
                return;
            }
            _timer.Stop();
            _countdown.Text = "可以了，点「确定」关闭。";
            _ok.Enabled = true;
            _ok.Focus();
        };
        UpdateCountdown();
        _timer.Start();
    }

    private void UpdateCountdown() => _countdown.Text = $"请耐心等待，还剩 {_left} 秒…";

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Dispose();
        base.OnFormClosed(e);
    }
}