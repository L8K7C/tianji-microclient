namespace Tianji.UI;

public sealed partial class GameForm
{
    private void QueueFirstRunHelp()
    {
        if (SnapshotMode || Program.Config.HelpShownOnce) return;
        BeginInvoke(new Action(() =>
        {
            if (!Program.Config.HelpShownOnce) ShowHelp();
        }));
    }

    private void ShowHelp()
    {
        if (SnapshotMode || IsDisposed || Disposing) return;
        try
        {
            using var form = new HelpForm();
            UiScaling.ApplyForm(form, _ui);
            var area = Screen.FromControl(this).WorkingArea;
            form.Size = new Size(Math.Min(form.Width, area.Width - 24),
                Math.Min(form.Height, area.Height - 24));
            form.ShowDialog(this);
            Program.Config.HelpShownOnce = true;
            Program.Config.Save();
        }
        catch (Exception ex)
        {
            SetStatus("使用说明：打开失败（" + ex.Message + "）");
        }
    }
}
