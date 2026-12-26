using System.Drawing;

namespace Tianji.UI;

/// <summary>
/// 游戏区居中的提示框：替代 MessageBox（那个会居中到窗口或屏幕，压到下面的面板上）。
/// 调用方传入游戏区的屏幕矩形，弹窗自己算中心。
/// </summary>
internal sealed class GameDialog : ClientSurfaceForm
{
    private GameDialog(string title, string text, MessageBoxButtons buttons)
    {
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Font = UiFont.Pt("Microsoft YaHei UI", 9.5f);
        BackColor = Color.White;

        var label = new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(420, 0),
            Left = 20,
            Top = 18,
        };
        Controls.Add(label);

        int y = label.Bottom + 16;
        int w = Math.Max(label.Width, 240);

        Button Make(string caption, DialogResult result, bool primary)
        {
            var b = new Button
            {
                Text = caption,
                Width = 84,
                Height = 26,
                DialogResult = result,
                FlatStyle = primary ? FlatStyle.System : FlatStyle.System,
            };
            return b;
        }

        if (buttons == MessageBoxButtons.YesNo)
        {
            var yes = Make("是", DialogResult.Yes, true);
            var no = Make("否", DialogResult.No, false);
            yes.Left = w - 84 - 100; no.Left = w - 84;
            yes.Top = no.Top = y;
            Controls.Add(yes); Controls.Add(no);
            AcceptButton = yes; CancelButton = no;
            y += 40;
        }
        else
        {
            var ok = Make("确定", DialogResult.OK, true);
            ok.Left = w - 84;
            ok.Top = y;
            Controls.Add(ok);
            AcceptButton = ok;
            y += 40;
        }

        ClientSize = new Size(w + 40, y);
    }

    /// <summary>三选一：每个按钮的文案与返回值由调用方给（例如 前往 / 稍后 / 本次不再提醒）。</summary>
    public static DialogResult ShowChoice(IWin32Window? owner, Rectangle screenArea, string text, string title,
        (string Caption, DialogResult Result)[] choices)
    {
        if (choices.Length == 0) return DialogResult.Cancel;
        using var dlg = new GameDialog(title, text, choices);
        float scale = UiScaling.ControlScale(UiScaling.Current);
        UiScaling.ApplyForm(dlg, scale);
        var workArea = Screen.FromRectangle(screenArea).WorkingArea;
        dlg.LayoutChoices(workArea.Width, scale);
        dlg.CenterInWorkArea(screenArea, workArea);
        return owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
    }

    private GameDialog(string title, string text, (string Caption, DialogResult Result)[] choices)
        : this(title, text, MessageBoxButtons.OK)
    {
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.None;
        foreach (Control c in Controls.Cast<Control>().Where(c => c is Button).ToList()) { Controls.Remove(c); c.Dispose(); }
        for (int i = 0; i < choices.Length; i++)
        {
            var b = new Button
            {
                Text = choices[i].Caption,
                DialogResult = choices[i].Result,
                TabIndex = i,
                FlatStyle = FlatStyle.System,
            };
            Controls.Add(b);
            if (i == 0) AcceptButton = b;
        }
        CancelButton = Controls.OfType<Button>().FirstOrDefault(b => b.DialogResult is DialogResult.Cancel or DialogResult.No);
        ResumeLayout();
    }

    private void LayoutChoices(int workWidth, float scale)
    {
        int Px(int units) => (int)Math.Round(units * scale);
        var label = Controls.OfType<Label>().Single();
        var buttons = Controls.OfType<Button>().ToArray();
        int padding = Px(20), gap = Px(8);
        int maxContent = Math.Max(1, workWidth - (Width - ClientSize.Width) - 2 * padding);
        label.MaximumSize = new Size(Math.Min(Px(420), maxContent), 0);
        label.Location = new Point(padding, Px(18));

        var preferred = buttons.Select(b => b.GetPreferredSize(Size.Empty)).ToArray();
        int width = Math.Min(maxContent, Math.Max(Px(96), preferred.Max(s => s.Width) + Px(12)));
        int height = Math.Max(Px(28), preferred.Max(s => s.Height) + Px(4));
        int columns = Math.Min(buttons.Length, Math.Max(1, (maxContent + gap) / (width + gap)));
        int contentWidth = Math.Min(maxContent, Math.Max(label.Width, columns * (width + gap) - gap));

        SuspendLayout();
        int top = label.Bottom + Px(16);
        for (int row = 0; row * columns < buttons.Length; row++)
        {
            int first = row * columns;
            int count = Math.Min(columns, buttons.Length - first);
            int rowWidth = count * (width + gap) - gap;
            int left = padding + (contentWidth - rowWidth) / 2;
            for (int i = 0; i < count; i++)
                buttons[first + i].SetBounds(left + i * (width + gap), top, width, height);
            top += height + gap;
        }
        ClientSize = new Size(contentWidth + 2 * padding, top + padding - gap);
        ResumeLayout();
    }

    /// <summary>在 screenArea（游戏区屏幕矩形）正中弹出。</summary>
    public static DialogResult Show(IWin32Window? owner, Rectangle screenArea, string text, string title,
        MessageBoxButtons buttons = MessageBoxButtons.OK)
    {
        using var dlg = new GameDialog(title, text, buttons);
        UiScaling.ApplyForm(dlg, UiScaling.Current);
        var workArea = Screen.FromRectangle(screenArea).WorkingArea;
        if (dlg.Width > workArea.Width) dlg.LayoutChoices(workArea.Width, UiScaling.ControlScale(UiScaling.Current));
        dlg.CenterInWorkArea(screenArea, workArea);
        return owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
    }

    private void CenterInWorkArea(Rectangle screenArea, Rectangle workArea)
    {
        var size = Size;
        int x = screenArea.Left + (screenArea.Width - size.Width) / 2;
        int y = screenArea.Top + (screenArea.Height - size.Height) / 2;
        Location = new Point(Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - size.Width)),
            Math.Clamp(y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - size.Height)));
    }
}
