using Tianji.Core;
using Tianji.Core.Chat;

namespace Tianji.UI;

internal static class TianjiChatPhrasesDialog
{
    internal static void Edit(IWin32Window owner, AppConfig config)
    {
        using var form = new ClientSurfaceForm
        {
            Text = "编辑快捷短语", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, ShowInTaskbar = false,
            MaximizeBox = false, MinimizeBox = false, ClientSize = new Size(378, 252),
            AutoScaleMode = AutoScaleMode.Dpi,
        };
        var label = new Label { Text = $"每行一条，每条最多 {ChatText.MaxChars} 字。", AutoSize = true, Location = new Point(12, 12) };
        var input = new TextBox
        {
            Bounds = new Rectangle(12, 38, 354, 164), Multiline = true,
            AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, WordWrap = false,
            AccessibleName = "快捷短语，每行一条", Lines = (config.TianjiChatPhrases ?? []).ToArray(),
        };
        var error = new Label { Bounds = new Rectangle(12, 212, 185, 30), ForeColor = Color.Firebrick };
        var save = new Button { Text = "保存", Bounds = new Rectangle(204, 212, 76, 28) };
        var cancel = new Button { Text = "取消", Bounds = new Rectangle(290, 212, 76, 28), DialogResult = DialogResult.Cancel };
        save.Click += (_, _) =>
        {
            if (!ChatText.ReadPhrases(input.Lines, out var phrases, out int invalidLine))
            {
                error.Text = $"第 {invalidLine} 行超过 {ChatText.MaxChars} 字";
                input.Focus();
                input.Select(input.GetFirstCharIndexFromLine(invalidLine - 1), input.Lines[invalidLine - 1].Length);
                return;
            }
            var previous = config.TianjiChatPhrases ?? new List<string>();
            config.TianjiChatPhrases = phrases;
            if (config.TrySave()) { form.DialogResult = DialogResult.OK; return; }
            config.TianjiChatPhrases = previous;
            error.Text = "保存失败，请再试一次";
        };
        form.Controls.AddRange([label, input, error, save, cancel]);
        form.CancelButton = cancel;
        form.ActiveControl = input;
        form.ShowDialog(owner);
    }
}
