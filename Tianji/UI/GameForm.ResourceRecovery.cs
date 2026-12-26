
namespace Tianji.UI;

public sealed partial class GameForm
{
    private bool _resourceClosePending => Disposing || IsDisposed;
    private bool _resourceCloseVerified => IsDisposed;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || SnapshotMode) return;
        if (e.CloseReason == CloseReason.UserClosing && Program.Config.MisclickGuard)
        {
            string text = "确定要关闭天机微端吗？";
            if (_battle is { InBattle: true }) text += "\r\n\r\n当前正在战斗中，关闭后将中断游戏连接。";
            if (ClientMessageBox.Show(this, text, "天机 · 误点保护", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                e.Cancel = true;
                SetStatus("误点保护：已取消「关闭天机」");
                return;
            }
        }

    }
}
