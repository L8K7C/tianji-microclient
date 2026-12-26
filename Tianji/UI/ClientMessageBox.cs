using System.Threading;

namespace Tianji.UI;

/// <summary>自有提示在凝光下使用同一材质；所有调用仍同步返回原DialogResult。</summary>
internal static class ClientMessageBox
{
    [ThreadStatic] private static bool _showing;
    public static DialogResult Show(string text, string caption = "", MessageBoxButtons buttons = MessageBoxButtons.OK,
        MessageBoxIcon icon = MessageBoxIcon.None, MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1) =>
        Show(null, text, caption, buttons, icon, defaultButton);

    public static DialogResult Show(IWin32Window? owner, string text, string caption = "",
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        DialogResult Native() => MessageBox.Show(owner, text, caption, buttons, icon, defaultButton);
        if (!LiquidGlassTheme.Active || _showing || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA
            || owner is Control { IsHandleCreated: true, InvokeRequired: true }
            || buttons is not (MessageBoxButtons.OK or MessageBoxButtons.OKCancel or MessageBoxButtons.YesNo)) return Native();
        int index = (int)defaultButton / 256;
        int count = buttons == MessageBoxButtons.OK ? 1 : 2;
        if ((int)defaultButton % 256 != 0 || index < 0 || index >= count) return Native();
        _showing = true;
        try
        {
            using var dialog = new GlassMessageDialog(text, caption, buttons, icon, index);
            UiScaling.ApplyForm(dialog, UiScaling.Current);
            return owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        }
        catch { return Native(); } // 绘制不可用/异常线程仍保留原生错误提示，不异步吞掉调用。
        finally { _showing = false; }
    }

    private sealed class GlassMessageDialog : ClientSurfaceForm
    {
        private readonly MessageBoxButtons _buttons;
        private readonly Button _default;
        private readonly string _message;
        private readonly string _copyText;
        public GlassMessageDialog(string message, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, int defaultIndex)
        {
            _buttons = buttons;
            _message = message;
            Text = caption;
            Font = TjTheme.Ui;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            ControlBox = buttons != MessageBoxButtons.YesNo;
            BackColor = LiquidGlassTheme.Background;
            ForeColor = LiquidGlassTheme.Text;
            var measured = TextRenderer.MeasureText(message, Font, new Size(512, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            int width = Math.Clamp(measured.Width + 88, 350, 600);
            int height = Math.Clamp(measured.Height + 40, 90, 380);
            var content = new ClientGlassPanel
            { Bounds = new Rectangle(14, 14, width - 28, height), AutoScroll = true, BackColor = LiquidGlassTheme.Card };
            var text = new Label
            { Text = message, AutoSize = true, MaximumSize = new Size(width - 108, 0), Location = new Point(54, 14), UseMnemonic = false };
            content.Controls.Add(text);
            Icon? symbol = icon switch
            {
                MessageBoxIcon.Error => SystemIcons.Error,
                MessageBoxIcon.Warning => SystemIcons.Warning,
                MessageBoxIcon.Information => SystemIcons.Information,
                MessageBoxIcon.Question => SystemIcons.Question,
                _ => null,
            };
            if (symbol is not null)
            {
                var image = symbol.ToBitmap();
                var picture = new PictureBox { Image = image, Bounds = new Rectangle(14, 16, 28, 28), SizeMode = PictureBoxSizeMode.Zoom };
                picture.Disposed += (_, _) => image.Dispose();
                content.Controls.Add(picture);
            }
            Controls.Add(content);
            (string Text, DialogResult Result)[] choices = buttons switch
            {
                MessageBoxButtons.YesNo => new[] { ("是(&Y)", DialogResult.Yes), ("否(&N)", DialogResult.No) },
                MessageBoxButtons.OKCancel => new[] { ("确定", DialogResult.OK), ("取消", DialogResult.Cancel) },
                _ => new[] { ("确定", DialogResult.OK) },
            };
            _copyText = "---------------------------\r\n" + caption + "\r\n---------------------------\r\n" + _message
                + "\r\n---------------------------\r\n" + string.Join("   ", choices.Select(x => x.Text.Replace("&", ""))) + "\r\n---------------------------";
            var rendered = new List<Button>();
            for (int i = 0; i < choices.Length; i++)
            {
                var choice = choices[i];
                var button = new Button
                {
                    Text = choice.Text, DialogResult = choice.Result, FlatStyle = FlatStyle.Flat,
                    Bounds = new Rectangle(width - 14 - (choices.Length - i) * 92, height + 26, 84, 30),
                    TabIndex = i, BackColor = LiquidGlassTheme.Card, ForeColor = LiquidGlassTheme.Text,
                };
                rendered.Add(button); Controls.Add(button);
                if (choice.Result == DialogResult.Cancel || buttons == MessageBoxButtons.OK) CancelButton = button;
            }
            _default = rendered[defaultIndex];
            AcceptButton = _default;
            ActiveControl = _default; // 显示前指定默认No/Cancel，不能先让第一按钮获得焦点。
            ClientSize = new Size(width, height + 70);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.C))
            { try { Clipboard.SetText(_copyText); } catch { } return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        protected override bool ProcessDialogKey(Keys keyData)
        {
            var code = keyData & Keys.KeyCode;
            var modifiers = keyData & Keys.Modifiers;
            if (_buttons == MessageBoxButtons.YesNo && (modifiers & ~(Keys.Alt | Keys.Shift)) == Keys.None
                && code is Keys.Y or Keys.N)
            { DialogResult = code == Keys.Y ? DialogResult.Yes : DialogResult.No; return true; }
            if ((keyData & Keys.KeyCode) == Keys.Escape && _buttons == MessageBoxButtons.YesNo) return true;
            return base.ProcessDialogKey(keyData);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                if (_buttons == MessageBoxButtons.YesNo && DialogResult is not (DialogResult.Yes or DialogResult.No))
                { e.Cancel = true; DialogResult = DialogResult.None; }
                else if (_buttons == MessageBoxButtons.OK) DialogResult = DialogResult.OK;
                else if (_buttons == MessageBoxButtons.OKCancel && DialogResult != DialogResult.OK)
                    DialogResult = DialogResult.Cancel;
            }
            base.OnFormClosing(e);
        }
    }
}
