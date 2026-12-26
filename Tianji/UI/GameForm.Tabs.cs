using System.Drawing;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private void SelectTabForPreview() => _activeTab = WatcherTab;

    /// <summary>切 tab：只留当前页的控件可见（三个页面都是覆盖在 612 上的 UserControl）。</summary>
    private void SwitchTab(int tab)
    {
        if (tab < 0 || tab >= _tabs.Length) return;
        if (_tabs[tab].Text == "加入社群") { OpenQqGroup(); return; }   // 外链，不切页
        if (_tabs[tab].Text == "折叠顶栏") { ToggleToolbarFold(); return; }   // 动作标签，不切页（GameForm.TopTabs.cs）
        if (_tabs[tab].Text == "联系对方") { ContactRival(); return; }
        bool wasReplay = _replayPanel?.Visible == true;
        bool showReplay = _tabs[tab].Text == "回放助手";
        if (NingguangEnabled) SelectNingguangTab(tab);
        _watcherHold.Cancel();
        _activeTab = tab;
        if (!WatcherPageVisible) HideWatcherTips();
        if (!showReplay) ShowReplayTab(false);
        ShowRemodelTab(_tabs[tab].Text == "改模助手");     // 改模助手（GameForm.Remodel.cs）
        ShowFunTab(_tabs[tab].Text == "娱乐助手");         // 娱乐助手（GameForm.FunQuery.cs）
        ShowQueryTab(_tabs[tab].Text == "查询助手");       // 查询助手（同上）
        _basicSettings.Visible = tab == BasicTab;
        _battleAssist.Visible = tab == BattleTab;
        _petAssistant.Visible = tab == PetTab;
        _appearance.Visible = _tabs[tab].Text == "外观助手";
        if (_appearance.Visible) _appearance.BringToFront();
        if (_basicSettings.Visible) _basicSettings.BringToFront();
        if (_battleAssist.Visible) _battleAssist.BringToFront();
        if (_petAssistant.Visible)
        {
            _petAssistant.BringToFront();
            if (_battle is { } battle) ShowPetBag(battle.ObservedTeamPets(battle.MyUin) ?? [], battle.Catalog);
        }
        if (showReplay)
            ShowReplayTab(true); // 先撤掉旧助手；回放页创建时已经应用当前主题。
        else if (!NingguangEnabled)
        {
            TjTheme.DarkControls(_chrome);
            if (_extSurface is not null) TjTheme.DarkControls(_extSurface);
        }
        SyncBadgeExpansion();
        if (NingguangEnabled)
        {
            RefreshNingguangLayout();
            return;
        }
        var dirty = new Rectangle(0, TjLayout.TabBar.Y, TjLayout.WinW, TjLayout.WinH - TjLayout.TabBar.Y);
        if (showReplay || wasReplay)
        {
            dirty.Height += BadgeExtraHeight;
            BottomHost.Invalidate(S(dirty), invalidateChildren: true);
        }
        else InvalidateChrome(dirty);
    }

    /// <summary>切到基础设置页（截图/调试用）。</summary>
    public void ShowBasicSettings() => SwitchTab(BasicTab);

    /// <summary>切到对战助手页（截图/调试用）。</summary>
    public void ShowBattleAssist() => SwitchTab(BattleTab);

    /// <summary>切到宠物助手页（截图/调试用）。</summary>
    public void ShowPetAssistant() => SwitchTab(PetTab);

    /// <summary>
    /// 简洁模式：隐藏改模/娱乐/查询/回放/外观助手及折叠顶栏，其余标签从 0 起重新排位。
    /// </summary>
    private void RebuildTabs()
    {
        var activeText = _activeTab >= 0 && _activeTab < _tabs.Length ? _tabs[_activeTab].Text : "基础设置";
        IEnumerable<TjTab> src = TjLayout.Tabs;
        if (Program.Config.ConciseState != 0)
        {
            var hide = new HashSet<string>(StringComparer.Ordinal)
            {
                // 2026-11-06 用户要求：简洁模式收起这五个助手入口，普通模式仍完整显示。
                "改模助手", "娱乐助手", "查询助手", "回放助手", "外观助手",
                "折叠顶栏",   // 「联系对方」2026-11-01 用户要求简洁模式也显示（以前藏掉后就没入口了）
            };
            src = TjLayout.Tabs.Where(t => !hide.Contains(t.Text));
        }
        var arr = src.ToArray();
        int x = 0;
        foreach (var t in arr)
        {
            t.Rect = new TjRect(x, TjLayout.TabBar.Y, 72, TjLayout.TabBar.Height);
            x += 72;
        }
        _tabs = arr;
        var idx = Array.FindIndex(arr, t => t.Text == activeText);
        _activeTab = idx >= 0 ? idx : BasicTab;
        ClearTabHover();
        _chrome.InvalidateTabStrip();
    }
}
