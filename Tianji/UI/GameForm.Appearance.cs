using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private void OnDarkModeChanged(bool dark)
    {
        var config = Program.Config;
        config.ThemeDark = dark;
        AppearanceTheme.Apply(config);
        string status = dark ? "深色适配 · 已切换至深色" : "深色适配 · 已切换至浅色";
        SetStatus(status);

        // 内嵌窗体随父窗处理；每棵可见控件树仅走一遍，也不用重排工具栏。
        foreach (Form window in Application.OpenForms.Cast<Form>().ToArray())
        {
            if (!window.TopLevel || window.IsDisposed || TjTheme.IsGameSurface(window)) continue;
            AppearanceTheme.ApplyTitleBar(window, dark);
            TjTheme.DarkControlTree(window, deferHidden: true);
        }
        if (NingguangEnabled) RefreshNingguangLayout();
        _appearance.Refresh();
        BottomHost.Update();
        if (!config.TrySave()) SetStatus(status + "（本次生效，保存失败）");
    }

    private void OnAppearanceChanged()
    {
        ApplyWindowScale();
        AppearanceTheme.Apply(Program.Config);
        RelayoutToolbar();
        ResetChromePointer();
        TjTheme.DarkControls(_chrome);   // 深色适配：标准控件（场景号框 / 列表 / 输入框）换色或还原
        if (_extSurface is not null) TjTheme.DarkControls(_extSurface);
        if (_ext is not null) AppearanceTheme.ApplyTitleBar(_ext, TjTheme.Dark);
        if (_broadcastForm is not null) TjTheme.DarkForm(_broadcastForm);
        if (_liveSidebar is not null) TjTheme.DarkControls(_liveSidebar);
        _broadcastForm?.RefreshAppearance();
        _liveBroadcast?.RefreshAppearance();
        _ningReport?.RefreshAppearance();
        SyncNingguangSkin();
        _liveSidebar?.Invalidate(true);
        foreach (Form window in Application.OpenForms)
        {
            if (TjTheme.IsGameSurface(window)) continue;
            TjTheme.DarkForm(window);
            window.Invalidate(true);
        }
        Invalidate();                 // 自绘标题栏
        _chrome.Invalidate(true);     // 连同各页面（自绘控件画的时候按深色换色）
        _extSurface?.Invalidate(true);
        _floating?.Invalidate();
        _broadcastForm?.Invalidate(true);
    }

    /// <summary>设置页开关变更时应用可即时生效的选项。</summary>
    private void OnSettingsChanged()
    {
        bool extremeChanged = RefreshExtremeReloadRequest();
        CrashShield.Suppress = Program.Config.SuppressErrors;
        RebuildTabs();                                  // 简洁模式切换后立刻重排
        var combatMode = Program.Config.IsCombatMode || EffectiveExtremeSmooth;
        var combatChanged = _battle is not null && _battle.Filter.Enabled != combatMode;
        if (_battle is not null)
        {
            _battle.Filter.Enabled = combatMode;
            _battle.SetCombatMode(combatMode, preserveOfficialGuide: !EffectiveExtremeSmooth);
        }
        _battle?.SetVipImitation(Program.Config.VipImitation);
        Tianji.Core.Combat.SpellForge.Enabled = Program.Config.VipImitation;   // 御风术伪造跟着「模仿会员」走
        if (Program.Config.VipImitation != _vipImitateOn)
        {
            RecordVipImitationSetting();
            if (_vipImitateOn && _battle is { } bv && bv.RequestRoleListRefresh())
                SetStatus("模仿会员：已开启，正在刷新角色列表…（马上生效）");
        }
        // 极限流畅仅收紧本连接的活动名单，不能扩大共享严格代理对其他程序的新闻拦截。
        ApplyGameSettings();
        _runtime?.Apply();
        BindFloating();
        ApplyParallel();                                // 平行视界开关（GameForm.Parallel.cs）
        if (extremeChanged)
        {
            SetStatus("极限流畅：已保存，空闲时重载生效；普通地图使用163背景");
            TryApplyExtremeSmooth();
        }
        else if (combatChanged)
            SetStatus(combatMode
                ? "对战模式：已开启（重进游戏后完全生效）"
                : "对战模式：已关闭（重进游戏后恢复活动/任务）");
        else
            SetStatus("设置已应用");
    }

    private void SaveInteractiveSetting()
    {
        if (!Program.Config.TrySave() && !IsDisposed && !Disposing && IsHandleCreated)
            ShowToast("设置未保存，仅本次有效。请检查配置目录是否可写。");
    }
}
