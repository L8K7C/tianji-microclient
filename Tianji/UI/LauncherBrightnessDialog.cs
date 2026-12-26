using System.Drawing;
using System.Windows.Forms;

namespace Tianji.UI;

internal sealed class LauncherBrightnessDialog : ClientSurfaceForm
{
    public LauncherBrightnessDialog(int initial, Action<int> preview)
    {
        Text = "背景亮度";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(390, 185);
        BackColor = LauncherTheme.Night1;
        ForeColor = LauncherTheme.Paper;

        var value = new NumericUpDown { Minimum = LauncherBackgroundSettings.MinimumBrightness,
            Maximum = LauncherBackgroundSettings.MaximumBrightness, Value = LauncherBackgroundSettings.Normalize(initial),
            Width = 68, BackColor = LauncherTheme.Night2, ForeColor = LauncherTheme.Paper };
        var slider = new TrackBar { Dock = DockStyle.Fill, Minimum = LauncherBackgroundSettings.MinimumBrightness,
            Maximum = LauncherBackgroundSettings.MaximumBrightness, Value = (int)value.Value,
            TickFrequency = 25, LargeChange = 10, SmallChange = 1, AutoSize = false, Height = 42,
            BackColor = LauncherTheme.Night1, AccessibleName = "背景亮度" };
        var heading = new ClientGlassFlowPanel { Dock = DockStyle.Fill, AutoSize = true };
        heading.Controls.AddRange([new Label { Text = "背景亮度", AutoSize = true, Padding = new Padding(0, 4, 8, 0) },
            value, new Label { Text = "%", AutoSize = true, Padding = new Padding(0, 4, 0, 0) }]);
        var reset = Button("恢复原图亮度");
        var save = Button("保存"); save.DialogResult = DialogResult.OK;
        var cancel = Button("取消"); cancel.DialogResult = DialogResult.Cancel;
        var buttons = new ClientGlassFlowPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, save, reset]);
        var layout = new ClientGlassTablePanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(slider, 0, 1);
        layout.Controls.Add(new Label { Text = "100% = 原图亮度，向左调暗。\n拖动即时预览，关闭或取消会撤销。", AutoSize = true,
            ForeColor = LauncherTheme.PaperMid, Margin = new Padding(0, 0, 0, 8) }, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        AcceptButton = save; CancelButton = cancel;
        slider.ValueChanged += (_, _) => value.Value = slider.Value;
        value.ValueChanged += (_, _) => { slider.Value = (int)value.Value; preview(slider.Value); };
        reset.Click += (_, _) => value.Value = LauncherBackgroundSettings.DefaultBrightness;
    }

    private static Button Button(string text)
    {
        var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat,
            BackColor = LauncherTheme.Night2, ForeColor = LauncherTheme.Paper, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderColor = LauncherTheme.GoldDim;
        return button;
    }
}