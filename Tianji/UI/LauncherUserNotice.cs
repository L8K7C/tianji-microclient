using System.Windows.Forms;
using Tianji.Core;
using Tianji.Core.Diag;

namespace Tianji.UI;

internal static class LauncherUserNotice
{
    // 进入游戏前还没有登录 QQ。按 Windows 用户保存，多个启动器共享这一个选择。
    private static string PreferencePath => Path.Combine(AppConfig.OwnDir, "launcher-user-notice.dismissed");
    internal static bool Hidden => File.Exists(PreferencePath);

    internal static bool TrySetHidden(bool hidden)
    {
        try
        {
            if (hidden)
            {
                Directory.CreateDirectory(AppConfig.OwnDir);
                using var marker = new FileStream(PreferencePath, FileMode.OpenOrCreate, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            else if (File.Exists(PreferencePath))
                File.Delete(PreferencePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ClientDiagnostics.RecordException(ex, "launcher_user_notice_save", fatal: false);
            return false;
        }
    }

    internal static bool ConfirmStart(IWin32Window owner)
    {
        if (Hidden) return true;
        var remember = new TaskDialogVerificationCheckBox("下次启动不再显示", false);
        var start = new TaskDialogButton("继续启动");
        var page = new TaskDialogPage
        {
            Caption = "天机 · 用户须知",
            Heading = "只显示你想看的对战信息",
            Text = "隐藏标记图标\r\n打开「对战助手 → 战斗显示」，在「通用图标」「天机计数」或「血脉标记」里，取消勾选不想看的标记。\r\n\r\n"
                + "精简战斗播报\r\n在同一页点「战斗播报」，可分别关闭「我方摘要」「对方摘要」，也可取消勾选「隐式结算」「异常提醒」等提示。\r\n\r\n"
                + "调整标记和摘要\r\n打开「对战助手 → 快捷 → 标记排序」，把常看的标记移到前面，或在「摘要设置」里只勾选想看的类别，最后点「应用」。",
            Verification = remember,
            Buttons = { start, TaskDialogButton.Cancel },
            DefaultButton = start,
            AllowCancel = true
        };
        if (TaskDialog.ShowDialog(owner, page, TaskDialogStartupLocation.CenterOwner) != start) return false;
        if (remember.Checked && !TrySetHidden(true))
            ClientMessageBox.Show(owner, "未能保存「下次启动不再显示」。本次可以继续启动。", "用户须知");
        return true;
    }
}
