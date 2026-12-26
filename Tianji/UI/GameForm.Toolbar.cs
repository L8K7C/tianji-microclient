using System.Diagnostics;
using System.Drawing;
using Microsoft.Web.WebView2.Core;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Net;

namespace Tianji.UI;

public sealed partial class GameForm
{
    // ---------------- 外观助手 ----------------

    /// <summary>外观助手·工具栏项：取消勾选的按钮连同后面的分隔线隐藏，其余按钮依次往左靠（右侧勾选/按钮区不动）。</summary>
    private void RelayoutToolbar()
    {
        var tools = TjLayout.Tools;
        int visibleCount = tools.Count(t => t.Kind == "toolbutton" && AppearanceTheme.ToolVisible(Program.Config, t.Text));
        int fixedStart = tools.Where(t => t.Kind is not ("toolbutton" or "sep")).Min(t => t.Rect.X);
        // 默认63+6；全勾选时按右侧固定控件前的空间压缩，每次重新计算，隐藏后恢复原宽。
        int stride = Math.Min(69, (fixedStart - 2) / Math.Max(1, visibleCount));
        int x = 2;
        for (int i = 0; i < tools.Length; i++)
        {
            var t = tools[i];
            if (t.Kind != "toolbutton") continue;
            bool show = AppearanceTheme.ToolVisible(Program.Config, t.Text);
            var sep = i + 1 < tools.Length && tools[i + 1].Kind == "sep" ? tools[i + 1] : null;
            t.Hidden = !show;
            if (sep is not null) sep.Hidden = !show;
            if (!show) continue;
            t.Rect = t.Rect with { X = x, W = Math.Max(1, stride - (sep?.Rect.W ?? 0)) };
            x += t.Rect.W;
            if (sep is not null)
            {
                sep.Rect = sep.Rect with { X = x };
                x += sep.Rect.W;
            }
        }
    }

    /// <summary>「加入社群」：完整分享链接 &gt; 二维码 key &gt; 群号（mqqapi 唤起群卡片）。</summary>
    private void OpenQqGroup()
    {
        var url = Program.Config.QqGroupUrl?.Trim() ?? "";
        if (url.Length == 0) url = AppConfig.DefaultQqGroupUrl;   // 2026-11-01：官方群「天机微端」1125266802 的分享链接
        var key = Program.Config.QqGroupKey?.Trim() ?? "";
        var group = Program.Config.QqGroup?.Trim() ?? "";
        try
        {
            if (url.Length > 0)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                SetStatus("加入社群：已打开 QQ 群邀请链接");
                return;
            }
            if (key.Length > 0)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "https://qm.qq.com/cgi-bin/qm/qr?k=" + Uri.EscapeDataString(key)) { UseShellExecute = true });
                SetStatus("加入社群：已打开 QQ 群链接");
                return;
            }
            if (group.Length > 0)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "mqqapi://card/show_pslcard?src_type=internal&version=1&uin=" + Uri.EscapeDataString(group) +
                    "&card_type=group&source=qrcode") { UseShellExecute = true });
                SetStatus("加入社群：已唤起 QQ 群卡片");
                return;
            }
        }
        catch (Exception ex)
        {
            SetStatus("加入社群失败：" + ex.Message);
            return;
        }
        SetStatus("加入社群：还没配置群号（config 里填 QqGroup，或 QqGroupKey）");
    }

    private int CheckIndexOf(int toolIndex)
    {
        int ci = 0;
        for (int i = 0; i < toolIndex && i < TjLayout.Tools.Length; i++)
            if (TjLayout.Tools[i].Kind == "check") ci++;
        return ci;
    }

    private void SetAutoRecovery(bool enabled)
    {
        _checks[1] = enabled;
        Program.Config.IsAutoRecovery = enabled;
        SaveInteractiveSetting();
        _compactOther?.SyncToolbarChecks(Program.Config.MuteGameAudio);
        InvalidateChrome(new Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
        SetStatus(enabled ? AutoRecoveryEnabledText : "自动回血：已关闭");
    }

    // 点击和维护计时器共用一个结果。Flash 首次出声前可能还没有音频会话。
    private void ApplyGameMute(bool mute)
    {
        int hit = Tianji.Core.Audio.SessionMute.SetCurrentProcess(mute);
        _muteApplied = mute && hit > 0;
    }

    private void RetryPendingMute()
    {
        if (Program.Config.MuteGameAudio && !_muteApplied) ApplyGameMute(true);
    }

    /// <summary>只静音本进程的音频会话。</summary>
    private void SetGameMuted(bool mute)
    {
        Program.Config.MuteGameAudio = mute;
        SaveInteractiveSetting();
        ApplyGameMute(mute);
        _compactOther?.SyncToolbarChecks(mute);
        SetStatus(!mute ? "已取消静音" : _muteApplied ? "已静音" : "已静音（Flash 出声后自动接管）");
        InvalidateChrome(new Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
    }

    /// <summary>「清理缓存」：只清浏览器缓存/历史，保留登录态（cookie/本地存储不动）。</summary>
    private async Task ClearCacheAsync()
    {
        SetStatus("正在清理缓存…");
        try { SetStatus(await ClearBrowserRecordsAsync()); }
        catch (Exception ex) { SetStatus("清理缓存失败：" + ex.Message); }
    }

    private async Task<string> ClearBrowserRecordsAsync()
    {
        var parts = new List<string>();
        var webView = _loginView?.CoreWebView2;
        if (webView is not null)
        {
            try
            {
                var kinds = CoreWebView2BrowsingDataKinds.DiskCache
                            | CoreWebView2BrowsingDataKinds.BrowsingHistory;
                // 不能 GetResult() 阻塞 UI：WebView2 的完成回调要回 UI 线程，阻塞就是死锁。
                await webView.Profile.ClearBrowsingDataAsync(kinds);
                parts.Add("浏览器缓存已清理（登录状态保留）");
            }
            catch { parts.Add("浏览器缓存清理失败（下次启动再试）"); }
        }
        else
        {
            var dir = AppConfig.LoginBrowserDir;
            var n = await Task.Run(() => BrowserCache.Clear(dir, s => Trace("browser-cache " + s)));
            parts.Add(n > 0 ? $"浏览器缓存已清理 {n} 项（登录状态保留）" : "没有可清理的浏览器缓存");
        }

        parts.Add(await Task.Run(() =>
        {
            var report = CleanPolicy.Describe(AssetCleaner.CleanDefault());
            // 资源旁路写进 WinINet 的条目不在上面那些目录里：顺手删掉，否则「删除资源」清不干净
            var n = Tianji.Core.Net.ResPrefetch.ClearInjected();
            return n > 0 ? report + "（缓存条目 " + n + " 条）" : report;
        }));
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// 误点保护打开、并且已经进了服务器（收到过场景）时，
    /// 「刷新重登」「更换房间」先弹确认 —— 这两个一点就掉线，误点代价大。没进服 / 误点保护关着 → 直接执行（和以前一样）。
    /// </summary>
    private bool ConfirmLeaveGame(string what, string effect)
    {
        if (!Program.Config.MisclickGuard) return true;
        if (_battle is not { SceneReady: true } b) return true;
        var text = $"确定要「{what}」吗？\n\n{effect}"
                   + (b.InBattle ? "\n\n⚠ 当前正在战斗中，这一场会直接中断。" : "");
        var area = _chrome.RectangleToScreen(S(TjLayout.GameArea));
        bool ok = GameDialog.Show(this, area, text, "天机 · 误点保护", MessageBoxButtons.YesNo) == DialogResult.Yes;
        if (!ok) SetStatus($"误点保护：已取消「{what}」");
        return ok;
    }

    private void Activate(int index)
    {
        if (index >= 0 && index < TjLayout.Tools.Length && TjLayout.Tools[index].Kind == "combo")
        {
            ShowSceneList(index);     // 点箭头打开场景列表；输入区由 _sceneEdit 接管
            return;
        }
        var text = TextOf(index);
        // 误点保护：同一按钮 250ms 内的第二次点击直接吞掉（换宠/用药最怕双发）
        if (Program.Config.MisclickGuard && _guard.Block(text, Environment.TickCount64))
        {
            SetStatus("误点保护：已忽略重复点击（" + text + "）");
            return;
        }
        // 简洁与经典入口共用同一个设置写入点。
        if (index >= 0 && index < TjLayout.Tools.Length && TjLayout.Tools[index].Kind == "check")
        {
            int ci = CheckIndexOf(index);
            if (ci >= 0 && ci < _checks.Length)
            {
                bool enabled = !_checks[ci];
                if (text == "自动回血")
                {
                    SetAutoRecovery(enabled);
                    return;
                }
                _checks[ci] = enabled;
                InvalidateChrome(new Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
                switch (text)
                {
                    case "剧院免时": ToggleTheaterFree(enabled); break;
                    default:
                        SetStatus(text + (_checks[ci] ? "：开" : "：关"));
                        break;
                }
                return;
            }
        }

        switch (text)
        {
            case "刷新重登":
                if (_roomChangeInProgress) break;
                if (_loginMode && _ticket is null) { RefreshLoginPage(); break; }
                if (!ConfirmLeaveGame("刷新重登", "会退出当前账号，回到扫码 / 密码登录页。")) break;
                ReloginFresh();                      // 换号登录：清凭证、回扫码/密码页
                break;
            case "更换房间":
            {
                if (_roomChangeInProgress) break;
                if (_loginMode || _ticket is null || _flash is null)
                {
                    SetStatus("换服：请先完成当前登录");
                    break;
                }
                if (!ConfirmLeaveGame("更换房间", "会断开当前游戏并回到服务器列表。如需重新授权，请选择当前 QQ。")) break;
                _ = ChangeRoomAsync();
                break;
            }
            case "清理缓存":
                _ = ClearCacheAsync();
                break;
            case "修复白屏":
                if (_roomChangeInProgress) break;
                RecreateFlashPlayer();
                LoadGame();
                SetStatus("修复白屏：已重建游戏画面，正在重新载入…");
                break;
            case "清除卡圈":
                ClearMiniLoadingCircle();
                break;
            case "优化内存":
                _runtime?.ForceTrim(true);
                break;
            case "开启静音":
            case "关闭静音":
                SetGameMuted(!Program.Config.MuteGameAudio);
                break;
            case "收起拓展":
            case "展开拓展":                     // 收起来后按钮文字会变，两个都要认
                _collapsed = !_collapsed;
                _textOverride[index] = _collapsed ? "展开拓展" : "收起拓展";
                PlaceSceneEditor();
                SetStatus(_collapsed ? "已收起拓展" : "已展开拓展");
                InvalidateChrome(new Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
                break;
            case "宠物恢复":
                HealTeamNow();
                break;
            case "跳转":
                JumpToSceneText();
                break;
            case "压技能":
            case "压防控":
                ShowRoutineDialog();
                break;
            case "压精力":
            case "压血":
            case "自定义压血":
                TryOpenCustomPressure();
                break;
            default:
                SetStatus("" + text);
                break;
        }
    }
}
