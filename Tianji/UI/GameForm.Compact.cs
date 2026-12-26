using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Tianji.UI;

/// <summary>
/// 主窗口支持经典布局和紧凑布局。
/// 紧凑 = 顶部工具栏收起（复用「折叠顶栏」的裁剪容器，GameForm.TopTabs.cs）+ 底部标签栏换成一排动作按钮：
///   刷新｜换服｜[场景号]｜跳图｜天梯免时｜一键回血｜背包助手｜战前微操｜对战细节｜其他功能 ……… 联系对方
/// 按钮全部转调经典界面已有的功能（Activate / SwitchTab / RunRoutine…），这里不复制任何功能逻辑，也不发包。
/// 下面 130 高的内容区沿用原来的页面：对战细节 = 计数助手，背包助手 = 宠物助手，其他功能 = CompactOtherPanel。
/// 切换：外观助手「紧凑界面」勾选 / 其他功能页「经典界面」按钮，立即生效并记到 AppConfig.CompactUi。
/// </summary>
public sealed partial class GameForm
{
    private bool _compactUi;
    private int _compactHover = -1;
    private int _compactPress = -1;
    private string _compactPage = "对战细节";
    private CompactOtherPanel? _compactOther;

    private sealed record CompactBtn(string Text, Rectangle Rect, bool IsPage);

    private const int CompactY = 590, CompactH = 21;

    private static readonly CompactBtn[] CompactBtns =
    {
        new("刷新", new Rectangle(2, CompactY, 46, CompactH), false),
        new("换服", new Rectangle(50, CompactY, 46, CompactH), false),
        // 场景号输入框：x=98 w=44（_sceneEdit 挪过来）
        new("跳图", new Rectangle(144, CompactY, 46, CompactH), false),
        new("天梯免时", new Rectangle(192, CompactY, 60, CompactH), false),
        new("一键回血", new Rectangle(254, CompactY, 60, CompactH), false),
        new("背包助手", new Rectangle(316, CompactY, 60, CompactH), true),
        new("压技能", new Rectangle(378, CompactY, 60, CompactH), false),
        new("对战细节", new Rectangle(440, CompactY, 60, CompactH), true),
        new("其他功能", new Rectangle(502, CompactY, 60, CompactH), true),
        new("自定义压血", new Rectangle(564, CompactY, 78, CompactH), false),
        new("联系对方", new Rectangle(TjLayout.WinW - 63, CompactY, 60, CompactH), false),
    };

    private static readonly Rectangle CompactSceneBox = new(98, CompactY, 44, CompactH);

    // 天机自己的配色（不照抄参考软件的青色）：靛蓝底白字，当前页 / 已开启更深
    private static readonly Color CompactFace = Color.FromArgb(0x3A, 0x5F, 0x8F);
    private static readonly Color CompactHoverFace = Color.FromArgb(0x4A, 0x74, 0xA8);
    private static readonly Color CompactOnFace = Color.FromArgb(0x24, 0x40, 0x66);
    private static readonly Color CompactBarBg = Color.FromArgb(0xEE, 0xF1, 0xF5);

    /// <summary>构造末尾调一次：读配置、挂外观助手的切换事件。</summary>
    private void InitCompactUi()
    {
        _appearance.CompactChanged += on => SetCompactUi(on, save: true);
        _appearance.SyncCompact(Program.Config.CompactUi);
        TjTheme.DarkControls(_chrome);   // 深色适配：构造时已有的页面（基础 / 对战 / 宠物 / 外观）
        if (!Program.Config.CompactUi) return;
        // 构造期：别的页（回放 / 改模 …）还没建，不走 SwitchTab；默认页本来就是计数助手 = 对战细节
        _compactUi = true;
        _compactPage = "对战细节";
        ApplyToolbarFold();
        PlaceSceneEditor();
    }

    /// <summary>经典 ⇄ 紧凑。只改画法 / 命中 / 顶栏折叠，不重建任何页面。</summary>
    private void SetCompactUi(bool on, bool save)
    {
        if (save)
        {
            Program.Config.CompactUi = on;
            try { Program.Config.Save(); } catch { }
        }
        _appearance.SyncCompact(on);
        if (_compactUi == on) return;
        bool wasNingguang = NingguangEnabled;
        if (on && wasNingguang) SuspendNingguangWorkspace();
        _compactUi = on;
        ResetChromePointer();
        ApplyToolbarFold();                 // FoldDesign 在紧凑下恒为工具栏高
        PlaceSceneEditor();
        if (on)
        {
            ShowCompactPage(_compactPage);
            if (wasNingguang)
            {
                BindFloating();
                if (Program.Config.IsBroadcastExpanded) OpenBroadcast();
            }
            SetStatus("已切换到紧凑界面（其他功能 →「经典界面」或 外观助手 可切回）");
        }
        else
        {
            ShowCompactOther(false);
            SyncNingguangSkin();
            SwitchTab(TabIndexOf("计数助手"));
            SetStatus("已切换到经典界面");
        }
        _chrome.Invalidate();
    }

    private int TabIndexOf(string text)
    {
        int i = Array.FindIndex(_tabs, t => t.Text == text);
        return i >= 0 ? i : Array.FindIndex(_tabs, t => t.Text == "计数助手");
    }

    private int ToolIndexOf(string text) => Array.FindIndex(TjLayout.Tools, t => t.Text == text);

    // ---------------- 绘制 ----------------

    private void PaintCompactBar(Graphics g)
    {
        TjTheme.Fill(g, WinterSkin.ClientFrostScroll ? WinterSkin.Night : WinterSkin.ClientWinter ? WinterSkin.Ice : CompactBarBg,
            0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height);
        TjTheme.Fill(g, TjTheme.TabLine, 0, TjLayout.TabBar.Bottom - 1, TjLayout.WinW, 1);

        for (int i = 0; i < CompactBtns.Length; i++)
        {
            var b = CompactBtns[i];
            bool on = b.IsPage ? b.Text == _compactPage : b.Text == "天梯免时" && _checks[0];
            var face = WinterSkin.ClientFrostScroll
                ? (on || i == _compactHover ? WinterSkin.InkSelected : WinterSkin.InkPanel)
                : WinterSkin.ClientWinter
                ? (on || i == _compactHover ? WinterSkin.Plum : WinterSkin.Jade)
                : (on ? CompactOnFace : i == _compactHover ? CompactHoverFace : CompactFace);
            var r = _compactPress == i ? new Rectangle(b.Rect.X, b.Rect.Y + 1, b.Rect.Width, b.Rect.Height) : b.Rect;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, r,
                on || i == _compactHover ? LiquidGlassTheme.Selected : LiquidGlassTheme.Card, TjTheme.BoxRadius);
            else TjTheme.RoundFill(g, face, r, TjTheme.BoxRadius);
            if (LiquidGlassTheme.Active && b.IsPage && on && BottomHost is ChromeSurface surface) surface.PaintSelection(g, r);
            g.SmoothingMode = old;
            TjTheme.Text(g, b.Text, r, LiquidGlassTheme.Active ? LiquidGlassTheme.Text : WinterSkin.ClientFrostScroll && on ? WinterSkin.Gold : Color.White, true);
        }

        // 场景号输入框的底框（数字由 _sceneEdit 画）
        var sb = CompactSceneBox;
        var o = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        TjTheme.RoundFill(g, Color.White, sb, TjTheme.BoxRadius);
        TjTheme.RoundEdge(g, Color.FromArgb(0xB8, 0xC4, 0xD4), sb, TjTheme.BoxRadius);
        g.SmoothingMode = o;
    }

    // ---------------- 命中 / 点击 ----------------

    private int HitCompact(Point p)
    {
        if (!_compactUi) return -1;
        for (int i = 0; i < CompactBtns.Length; i++)
            if (CompactBtns[i].Rect.Contains(p)) return i;
        return -1;
    }

    /// <summary>ChromeHover 调：返回 true = 光标在紧凑按钮上。</summary>
    private bool CompactHover(Point logical)
    {
        if (!_compactUi) return false;
        int hit = HitCompact(logical);
        if (hit != _compactHover)
        {
            _compactHover = hit;
            InvalidateChrome(new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height));
        }
        return hit >= 0;
    }

    private void CompactLeave()
    {
        if (_compactHover == -1 && _compactPress == -1) return;
        _compactHover = _compactPress = -1;
        InvalidateChrome(new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height));
    }

    private void CompactDown(Point logical)
    {
        if (!_compactUi) return;
        _compactPress = HitCompact(logical);
        if (_compactPress >= 0) InvalidateChrome(new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height));
    }

    /// <summary>ChromeUp 调：返回 true = 已处理（紧凑模式下底栏的点击全在这里）。</summary>
    private bool CompactUp(Point logical)
    {
        if (!_compactUi) return false;
        int hit = HitCompact(logical);
        int pressed = _compactPress;
        _compactPress = -1;
        InvalidateChrome(new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height));
        if (hit >= 0 && hit == pressed) CompactActivate(CompactBtns[hit]);
        return logical.Y >= TjLayout.TabBar.Y && logical.Y < TjLayout.TabBar.Bottom;
    }

    private void CompactActivate(CompactBtn b)
    {
        if (b.IsPage) { ShowCompactPage(b.Text); return; }
        switch (b.Text)
        {
            case "刷新": ActivateTool("刷新重登"); break;
            case "换服": ActivateTool("更换房间"); break;
            case "跳图": JumpToSceneText(); break;
            case "天梯免时": ActivateTool("剧院免时"); break;
            case "一键回血": ActivateTool("宠物恢复"); break;
            case "压技能": ShowRoutineDialog(); break;
            case "自定义压血": ActivateTool("自定义压血"); break;
            case "联系对方": ContactRival(); break;
        }
        InvalidateChrome(new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height));
    }

    /// <summary>转调经典工具栏的同名按钮（误点保护、勾选状态、状态栏提示都走原逻辑）。</summary>
    private void ActivateTool(string text)
    {
        // 先处理不在工具栏布局里的命令（对战助手·快捷区用的）
        switch (text)
        {
            case "执行方案":
                OpenPlanPicker();
                return;
            case "压血":
            case "自定义压血":
            case "自定义压精力":
                TryOpenCustomPressure();
                return;
        }
        int i = ToolIndexOf(text);
        if (i >= 0) Activate(i);
        else SetStatus(text + "：没找到对应功能");
    }

    // ---------------- 页面 ----------------

    private void ShowCompactPage(string page)
    {
        _compactPage = page;
        switch (page)
        {
            case "背包助手":
                ShowCompactOther(false);
                SwitchTab(TabIndexOf("宠物助手"));
                break;
            case "其他功能":
                SwitchTab(TabIndexOf("计数助手"));   // 先把别的页收掉，再盖上「其他功能」
                ShowCompactOther(true);
                break;
            default:
                _compactPage = "对战细节";
                ShowCompactOther(false);
                SwitchTab(TabIndexOf("计数助手"));
                break;
        }
        InvalidateChrome(new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.WinH - TjLayout.TabBar.Y));
    }

    /// <summary>「其他功能」里点了某个完整页面（基础设置 / 对战助手 …）：直接切过去，底栏不高亮任何页。</summary>
    private void OpenFullPage(string tabText)
    {
        ShowCompactOther(false);
        _compactPage = "";
        SwitchTab(TabIndexOf(tabText));
        InvalidateChrome(new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.TabBar.Height));
    }

    private void ShowCompactOther(bool show)
    {
        if (show && _compactOther is null)
        {
            _compactOther = new CompactOtherPanel(SetStatus, CompactCommand, OnSettingsChanged)
            {
                Bounds = S(new Rectangle(0, 612, TjLayout.WinW, 133)),
                Visible = false,
            };
            _compactOther.SetUiScale(_ui);
            BottomHost.Controls.Add(_compactOther);
        }
        if (_compactOther is null) return;
        if (show) _compactOther.SyncFromConfig(Program.Config.MuteGameAudio);
        _compactOther.Visible = show;
        if (show) _compactOther.BringToFront();
    }

    /// <summary>「其他功能」页里需要 GameForm 状态的动作。</summary>
    private void CompactCommand(string cmd)
    {
        switch (cmd)
        {
            case "经典界面": SetCompactUi(false, save: true); break;
            case "优化内存": ActivateTool("优化内存"); break;
            case "清理缓存": ActivateTool("清理缓存"); break;
            case "修复白屏": ActivateTool("修复白屏"); break;
            case "清除卡圈": ActivateTool("清除卡圈"); break;
            case "静音:on":
            case "静音:off":
            {
                bool want = cmd == "静音:on";
                if (want != Program.Config.MuteGameAudio)
                    SetGameMuted(want);
                break;
            }
            case "自动回血:on":
            case "自动回血:off":
                SetAutoRecovery(cmd == "自动回血:on");
                break;
            default:
                if (cmd.StartsWith("页:", StringComparison.Ordinal)) OpenFullPage(cmd.Substring(2));
                break;
        }
    }
}
