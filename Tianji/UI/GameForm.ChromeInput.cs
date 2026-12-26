using System.Drawing;
using Tianji.Core.Behavior;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // ---------------- 交互 ----------------

    private bool IsExtArea(TjTool t) => t.Kind is "check" or "push" or "combo" or "line";

    private string TextOf(int index)
    {
        var tool = TjLayout.Tools[index];
        if (tool.Kind == "combo")
            return _sceneText;
        if (tool.Text == "开启静音" && Program.Config.MuteGameAudio)
            return "关闭静音";
        if (tool.Text == "压防控") return "压技能";
        return _textOverride.TryGetValue(index, out var s) ? s : tool.Text;
    }

    private int HitTool(Point p)
    {
        for (int i = 0; i < TjLayout.Tools.Length; i++)
        {
            var t = TjLayout.Tools[i];
            if (_collapsed && IsExtArea(t)) continue;
            if (t.Hidden) continue;
            if (!t.Rect.R.Contains(p)) continue;
            // 场景 combo：输入区归 TextBox（直接改数字），只有右边下三角才算"点开列表"。
            if (t.Kind == "combo" && t.EditRect.R.Contains(p)) return -1;
            return i;
        }
        return -1;
    }

    private int HitTab(Point p)
    {
        if (_compactUi || NingguangEnabled) return -1;  // 各自的底栏处理入口
        for (int i = 0; i < _tabs.Length; i++)
            if (_tabs[i].Rect.R.Contains(p)) return i;
        return -1;
    }

    private void ChromeHover(Point e)
    {
        e = L(e);
        int ht = HitTool(e);
        int tab = HitTab(e);
        int card = WatcherPageVisible ? _watcher.HitTest(e) : -1;
        if (_watcherHold.Index >= 0)
        {
            if (card == _watcherHold.Index) return;
            _watcherHold.Cancel();
        }
        _badgeTip.Track(SurfaceAt(e.Y), WatcherPageVisible ? _watcher.TipAt(e) : null, _ui);   // 平行视界：卡片在拓展窗
        if (ht != _hoverTool || tab != _hoverTab || card != _hoverCard)
        {
            _hoverTool = ht;
            _hoverTab = tab;
            _hoverCard = card;
            _watcher.HoverIndex = card;
            SurfaceAt(e.Y).Cursor = (ht >= 0 || tab >= 0) ? Cursors.Hand : Cursors.Default;
            _chrome.Invalidate();
            InvalidateNingguangCounter();
        }
        if (_compactUi) SurfaceAt(e.Y).Cursor = CompactHover(e) || ht >= 0 ? Cursors.Hand : Cursors.Default;
    }

    private void HideWatcherTips()
    {
        _badgeTip.Hide(_chrome);
        if (_extSurface is not null) _badgeTip.Hide(_extSurface);
        if (_ningCounterSurface is { } counter) _badgeTip.Hide(counter);
    }

    private void ChromeLeave()
    {
        _watcherHold.Cancel();
        HideWatcherTips();
        CompactLeave();
        if (_hoverTool != -1 || _hoverTab != -1 || _hoverCard != -1)
        {
            _hoverTool = _hoverTab = _hoverCard = -1;
            _watcher.HoverIndex = -1;
            _chrome.Invalidate();
            InvalidateNingguangCounter();
        }
    }

    private void ChromeDown(Point p, MouseButtons button)
    {
        p = L(p);
        // 右键：切换 对方 / 我方（知己知彼），不弹菜单
        if (button == MouseButtons.Right)
        {
            ToggleWatcherSide();
            return;
        }

        if (button == MouseButtons.Left)
        {
            if (WatcherPageVisible)
            {
                _watcherHold.Begin(_watcher.Items, _watcher.HitTest(p));
                if (_watcherHold.Index >= 0) _badgeTip.Hide(SurfaceAt(p.Y));
            }
            CompactDown(p);
            _pressTool = HitTool(p);
            if (_pressTool < 0 && p.Y < TjLayout.Toolbar.Height)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                return;
            }
            InvalidateChrome(new Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
        }
    }

    private void ChromeUp(Point p, MouseButtons button)
    {
        p = L(p);
        if (button != MouseButtons.Left) return;
        _watcherHold.Cancel();
        int hit = HitTool(p);
        int pressed = _pressTool;
        CancelToolbarPress();
        // 弹窗或异步切换会使消息循环重入，进入命令前已消费这次按下。
        if (pressed >= 0 && hit == pressed) Activate(pressed);

        if (CompactUp(p)) return;
        int tab = HitTab(p);
        if (tab >= 0 && tab != _activeTab) SwitchTab(tab);
    }

    private void ClearTabHover() => _hoverTab = -1;

    private void CancelToolbarPress()
    {
        if (_pressTool < 0) return;
        _pressTool = -1;
        InvalidateChrome(new Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
    }

    private void ResetChromePointer()
    {
        CancelToolbarPress();
        ChromeLeave();
    }

    private void ChromeCaptureChanged(object? sender, EventArgs e)
    {
        if (sender is not Control { Capture: false }) return;
        _watcherHold.Cancel();
        CancelToolbarPress();
        if (_compactPress >= 0) CompactLeave();
    }

    /// <summary>游戏区内的一条短提示（2 秒后自动消失），用于点击盾这类没法弹窗的反馈。</summary>

    /// <summary>
    /// 对战模式：只吞「洛克新闻」按钮的点击（不碰全体恢复），点的时候给个提示。
    /// 新闻一旦打开会加载资源、抬脚本，天梯里误触很烦。
    /// </summary>
    private void EnsureNewsShield()
    {
        if (!Program.Config.IsCombatMode) return;
        var host = _flash?.Handle ?? IntPtr.Zero;
        if (host == IntPtr.Zero) return;

        var target = FindWindowEx(host, IntPtr.Zero, null, null);
        if (target == IntPtr.Zero) target = host;
        if (_flashHooked == target) return;

        _flashProc ??= NewsShieldProc;
        if (SetWindowSubclass(target, _flashProc, (UIntPtr)1, UIntPtr.Zero)) _flashHooked = target;
    }

    private IntPtr NewsShieldProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg is WM_LBUTTONDOWN or WM_LBUTTONUP)
        {
            int x = (short)((long)lParam & 0xFFFF);
            int y = (short)(((long)lParam >> 16) & 0xFFFF);
            int sx = _ui >= 0.999f ? x : (int)Math.Round(x / _ui);
            int sy = _ui >= 0.999f ? y : (int)Math.Round(y / _ui);
            // 极限模式已停用TopIconBar，旧新闻热区现在是原版战斗图标。
            // 按实际加载模式判断，开关等待安全重载时仍与当前画面一致。
            if (Program.Config.IsCombatMode && _playbackMovie?.ExtremeSmooth != true && NewsRect.Contains(sx, sy))
            {
                if (msg == WM_LBUTTONUP)
                {
                    SetStatus("对战模式：已屏蔽洛克新闻");
                    ShowToast("对战模式：新闻已屏蔽");
                }
                return IntPtr.Zero;
            }
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }
}
