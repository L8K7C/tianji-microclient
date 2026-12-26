using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 一行说明 + 一个输入框 + 自动识别到的目标宠物，输 "120" 或 "30%" 都行。
/// </summary>
internal sealed class TargetValueDialog : ClientSurfaceForm
{
    private readonly TextBox _input;
    private readonly Label _error;
    private readonly int _maxHp;

    /// <summary>解析后的绝对值；取消 = -1。</summary>
    public int Result { get; private set; } = -1;

    public TargetValueDialog(string title, string caption, int initial, int maxHp, string petLabel)
    {
        _maxHp = maxHp;
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(392, 188);
        Font = TjTheme.Ui;
        BackColor = TjTheme.Pane;
        ForeColor = Color.FromArgb(0x2A, 0x2A, 0x2A);

        Controls.Add(new Label
        {
            Bounds = new Rectangle(18, 14, 356, 22),
            Text = caption,
        });

        Controls.Add(new Label
        {
            Bounds = new Rectangle(18, 42, 356, 20),
            Text = petLabel,
            ForeColor = Color.FromArgb(0x78, 0x78, 0x78),
        });

        _input = new TextBox
        {
            Bounds = new Rectangle(18, 72, 160, 25),
            Font = TjTheme.Ui,
            Text = initial.ToString(),
        };
        Controls.Add(_input);

        Controls.Add(new Label
        {
            Bounds = new Rectangle(186, 75, 190, 20),
            Text = "填数字或百分比，例如 120 / 30%",
            ForeColor = Color.FromArgb(0x93, 0x93, 0x93),
        });

        _error = new Label
        {
            Bounds = new Rectangle(18, 104, 356, 20),
            ForeColor = Color.FromArgb(0xA9, 0x3D, 0x32),
            Text = "",
        };
        Controls.Add(_error);

        var ok = new Button { Text = "开始", Bounds = new Rectangle(190, 140, 90, 30), Font = TjTheme.Ui, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", Bounds = new Rectangle(286, 140, 90, 30), Font = TjTheme.Ui, DialogResult = DialogResult.Cancel };

        ok.Click += (_, _) =>
        {
            var v = TargetSpec.Parse(_input.Text, _maxHp);
            if (v < 0)
            {
                _error.Text = _maxHp > 0 ? "只认数字或百分比，例如 120 或 30%" : "这只宠读不到上限，只能填具体数值";
                DialogResult = DialogResult.None;
                return;
            }
            Result = v;
        };

        Controls.Add(ok);
        Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
