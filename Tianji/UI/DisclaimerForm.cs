using System.Drawing;
using System.Drawing.Drawing2D;
using Tianji.Core;

namespace Tianji.UI;

/// <summary>首次启动必须单独勾选同意的免责声明；同意一次后不再弹出。</summary>
internal sealed class DisclaimerForm : ClientSurfaceForm
{
    private static string MarkerPath => Path.Combine(AppConfig.OwnDir, "disclaimer-agreed.flag");
    internal static bool Agreed => File.Exists(MarkerPath);

    private const string Body =
        "1. 天机微端是第三方辅助工具，与腾讯及《洛克王国》官方无隶属或合作关系。\r\n\r\n" +
        "2. 请自行确认使用本工具不违反游戏用户协议及当地法律法规；因使用产生的账号风险（包括但不限于封禁、数据异常、道具损失）由使用者自行承担。\r\n\r\n" +
        "3. 请勿将本工具用于商业牟利、代练欺诈、破坏游戏平衡或其他侵害他人权益的行为。\r\n\r\n" +
        "4. 工具可能因游戏更新而失效，更新与维护不构成服务承诺。\r\n\r\n" +
        "5. 同意本声明即表示同意天机在每次启动时自动扫描本机历史回放，并将本机所有登录过的 QQ 账号的天梯、系别和自由对战回放上传到天机服务器；内容含双方 QQ、昵称、阵容和战斗记录。不含导入文件、野怪、NPC 和录屏。该上传默认开启，不提供单独关闭。";

    private readonly CheckBox _agree;
    private readonly Button _ok;

    public DisclaimerForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(18, 22, 27);
        Text = "天机微端 · 用户须知与免责声明";
        ClientSize = new Size(560, 470);
        KeyPreview = true;

        var title = new Label
        {
            Text = "用户须知与免责声明",
            Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold),
            ForeColor = Color.FromArgb(0xF0, 0xD8, 0xA8),
            AutoSize = true,
            Location = new Point(28, 20),
            BackColor = Color.Transparent,
        };
        var body = new Label
        {
            Text = Body,
            Font = new Font("Microsoft YaHei UI", 10f),
            ForeColor = Color.FromArgb(0xEC, 0xEA, 0xE2),
            AutoSize = false,
            Location = new Point(28, 70),
            Size = new Size(504, 290),
            BackColor = Color.Transparent,
        };
        _agree = new CheckBox
        {
            Text = "我已阅读并同意以上全部内容",
            Font = new Font("Microsoft YaHei UI", 10f),
            ForeColor = Color.FromArgb(0xEC, 0xEA, 0xE2),
            AutoSize = true,
            Location = new Point(28, 370),
            BackColor = Color.Transparent,
        };
        _ok = new Button
        {
            Text = "同意并继续",
            FlatStyle = FlatStyle.Flat,
            Bounds = new Rectangle(300, 412, 116, 34),
            Enabled = false,
            BackColor = Color.FromArgb(0x8E, 0x2B, 0x22),
            ForeColor = Color.White,
        };
        _ok.FlatAppearance.BorderSize = 0;
        var exit = new Button
        {
            Text = "退出",
            FlatStyle = FlatStyle.Flat,
            Bounds = new Rectangle(428, 412, 104, 34),
            BackColor = Color.FromArgb(0x2A, 0x30, 0x36),
            ForeColor = Color.FromArgb(0xDC, 0xDC, 0xD6),
        };
        exit.FlatAppearance.BorderSize = 0;

        _agree.CheckedChanged += (_, _) => _ok.Enabled = _agree.Checked;
        _ok.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(AppConfig.OwnDir);
                File.WriteAllText(MarkerPath, DateTimeOffset.Now.ToString("O"));
                ReplayAutoSync.MarkConsent();
            }
            catch { }
            DialogResult = DialogResult.OK;
            Close();
        };
        exit.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        Controls.Add(title);
        Controls.Add(body);
        Controls.Add(_agree);
        Controls.Add(_ok);
        Controls.Add(exit);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(90, 0xD8, 0xBE, 0x86), 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    internal static bool EnsureAgreed(IWin32Window owner)
    {
        // 历史回放授权已并入声明；已同意过旧声明的用户直接放行，由 ReplayAutoSync 自动补标记，
        // 不再额外弹一次声明。首次使用者仍需阅读并同意。
        if (Agreed) return true;
        if (Environment.GetEnvironmentVariable("TIANJI_DISCLAIMER_OFF") == "1") return true;
        using var dlg = new DisclaimerForm();
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }
}
