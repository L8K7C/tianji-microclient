using System.Drawing;
using System.Windows.Forms;

namespace Tianji.UI;

/// <summary>
///   折叠顶栏 —— 收起 / 展开最上面那排工具栏，窗口跟着变矮 30（给游戏画面腾地方），记住状态；
///   联系对方 —— 当前 / 上一场 PVP 对手：复制 QQ 号并唤起 QQ 聊天窗口（tencent://message）；
///   加入社群 —— 打开天机官方 QQ 群（OpenQqGroup，GameForm.cs）。
/// 折叠的做法：把整块画布 _chrome 放进一个裁剪容器 _chromeHost，折叠时画布上移一个工具栏高度、容器和窗口变矮。
/// 画布内部坐标（TjLayout）一律不动，所以命中测试 / 各页面面板都不用改。
/// </summary>
public sealed partial class GameForm
{
    private Panel? _chromeHost;
    private bool _toolbarFolded;

    /// <summary>当前因折叠少掉的设计像素高度（0 或工具栏高）。</summary>
    private int FoldDesign => _toolbarFolded || _compactUi ? TjLayout.Toolbar.Height : 0;   // 紧凑界面恒收起（GameForm.Compact.cs）

    /// <summary>构造里 _chrome 建好后调：套进裁剪容器，按配置恢复折叠状态。</summary>
    private void InitChromeHost()
    {
        if (_chromeHost is not null || _chrome is null) return;
        _chromeHost = new Panel { BackColor = TjTheme.Bg, Margin = Padding.Empty, Padding = Padding.Empty };
        Controls.Remove(_chrome);
        _chromeHost.Controls.Add(_chrome);
        Controls.Add(_chromeHost);
        _toolbarFolded = Program.Config.FoldToolbar;
        ApplyToolbarFold();
    }

    private void ApplyToolbarFold()
    {
        if (_chromeHost is null || _chrome is null) return;
        int fold = FoldDesign;
        int winW = (int)Math.Round(TjLayout.WinW * _ui);
        int titleH = (int)Math.Round(TitleBarH * _ui);
        _ningLayout = PlanNingguangWorkspace(winW);
        int winH = NingguangEnabled ? titleH + ChromePixelHeight - NingPx(fold)
            : (int)Math.Round((TjLayout.WinH + BadgeExtraHeight + TitleBarH - fold - ParallelCut) * _ui);
        _ningHostLayout = true;
        try
        {
            _chromeHost.Bounds = new Rectangle(0, titleH, winW, winH - titleH);
            _chrome.Location = new Point(0, -(int)Math.Round(fold * _ui));
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            int sideWidth = LayoutLiveSidebar(winW, winH, titleH);
            if (_ningLayout.RailWidth > 0) sideWidth += NingPx(NingGap) + _ningLayout.RailWidth;
            ClientSize = new Size(winW + sideWidth, winH);
            PlaceLiveModeButton();
            ResizeBadgeSurfaces();
            if (NingguangEnabled)
            {
                FitNingguangHost();
                LayoutNingguangWorkspace(winW, titleH);
            }
            var outer = Size;
            MinimumSize = outer;
            MaximumSize = outer;
            Invalidate();
        }
        finally { _ningHostLayout = false; }
    }

    private void ToggleToolbarFold()
    {
        _toolbarFolded = !_toolbarFolded;
        Program.Config.FoldToolbar = _toolbarFolded;
        try { Program.Config.Save(); } catch { }
        ApplyToolbarFold();
        SetStatus(_toolbarFolded ? "折叠顶栏：工具栏已收起（再点「折叠顶栏」展开）" : "折叠顶栏：工具栏已展开");
    }

    /// <summary>联系对方：对战中的对手；不在战斗就用上一场的对手。只认玩家（野怪 / NPC 没有 QQ）。</summary>
    private void ContactRival()
    {
        var b = _battle;
        uint uin = 0;
        string name = "";
        if (b is not null)
        {
            uin = b.Snapshot?.State.RivalUin is uint u and not 0 ? u : b.LastRivalId;
            name = b.Broadcast.Rival;
            byte type = b.LastCombatType;
            if (uin != 0 && !Tianji.Core.Behavior.RecordPolicy.IsPlayer(type, uin)) uin = 0;
        }
        if (uin == 0) { SetStatus("联系对方：还没有和玩家对战过（野怪 / NPC 没有 QQ）"); return; }
        string who = name.Length > 0 ? $"{name}（{uin}）" : uin.ToString();
        try { Clipboard.SetText(uin.ToString()); } catch { }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "tencent://message/?uin=" + uin + "&Site=tianji&Menu=yes") { UseShellExecute = true });
            SetStatus($"联系对方：已唤起与 {who} 的 QQ 聊天（QQ 号已复制）");
        }
        catch
        {
            SetStatus($"联系对方：没能唤起 QQ，对方 QQ 号 {uin} 已复制到剪贴板");
        }
    }
}
