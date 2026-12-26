using System.Drawing;
using Tianji.Core;
using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>
/// 紧凑界面的「其他功能」页：把经典界面里散在顶栏 / 基础设置的常用项收到一页。
/// 全部绑定已有配置（和基础设置页同一个字段，改完调 OnSettingsChanged），不新增任何功能、不发包。
/// 清圈由用户指定紧邻修复白屏；其他没有证据的动画/隐藏玩家等项不放。
/// </summary>
internal sealed class CompactOtherPanel : TjPage
{
    private readonly Action<string> _cmd;
    private readonly Action _applied;
    private bool _syncing;

    private readonly TjCheck _combat, _mute, _autoHeal, _vip, _lowerQ, _autoTrim, _noErr, _guard, _snap;
    private readonly TjCombo _quality;

    private static AppConfig Cfg => Program.Config;

    public CompactOtherPanel(Action<string>? status, Action<string> command, Action applied) : base(status)
    {
        _cmd = command;
        _applied = applied;

        // ① 常用操作
        Panel(6, 176, "常用操作");
        Btn("优化内存", 14, Row1, 78, () => _cmd("优化内存"));
        Btn("清理缓存", 96, Row1, 78, () => _cmd("清理缓存"));
        Btn("修复白屏", 14, Row2, 78, () => _cmd("修复白屏"), "Flash 白屏 / 黑屏时重建游戏画面并原地重进");
        Btn("清除卡圈", 96, Row2, 78, () => _cmd("清除卡圈"), "清除本地小加载圈和遮罩");
        Btn("自定义改模", 14, Row3, 78, () => _cmd("页:改模助手"));
        Btn("经典界面", 96, Row3, 78, () => _cmd("经典界面"));


        // ③ 开关（3 × 3）
        Panel(310, 300, "开关");
        _combat = Check("对战模式", 318, Row1, 94, Cfg.IsCombatMode, v => Set(() => Cfg.IsCombatMode = v));
        _mute = Check("游戏静音", 414, Row1, 94, false, v => { if (!_syncing) _cmd(v ? "静音:on" : "静音:off"); });
        _autoHeal = Check("自动回血", 510, Row1, 94, Cfg.IsAutoRecovery, v => { if (!_syncing) _cmd(v ? "自动回血:on" : "自动回血:off"); },
            "天梯 / 自由对战打完自动回血（压防控 / 压精力 / 战前微操不回）");

_vip = new TjCheck { Visible = false, Enabled = false };
        _lowerQ = Check("战斗降质", 414, Row2, 94, Cfg.BattleLowerQuality, v => Set(() => Cfg.BattleLowerQuality = v),
            "战斗中高画质降到中画质，出战斗恢复（为了稳定 24 帧）");
        _autoTrim = Check("自动优化内存", 510, Row2, 96, Cfg.IsAutoManagement, v => Set(() => Cfg.IsAutoManagement = v));
        _noErr = Check("屏蔽报错", 318, Row3, 94, Cfg.SuppressErrors, v => Set(() => Cfg.SuppressErrors = v));
        _guard = Check("误点保护", 414, Row3, 94, Cfg.MisclickGuard, v => Set(() => Cfg.MisclickGuard = v));
        _snap = Check("窗口贴边", 510, Row3, 94, Cfg.WindowSnap, v => Set(() => Cfg.WindowSnap = v));

        // ④ 画质
        Panel(616, 124, "画质");
        _quality = new TjCombo
        {
            Items = new[] { "低品质", "中品质", "高品质" },
            Left = 624, Top = Row1, Width = 108, Height = 22, Font = LabelFont,
        };
        _quality.SelectedIndex = TheaterPolicy.QualityIndex(Cfg.DefaultQuality);
        _quality.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing) return;
            Cfg.DefaultQuality = TheaterPolicy.QualityValue(_quality.SelectedIndex);
            Save();
        };
        Controls.Add(_quality);

        // ⑤ 完整页面（经典界面的标签页，紧凑下从这里进）
        Panel(746, 207, "完整页面");
        string[] pages = { "基础设置", "对战助手", "娱乐助手", "查询助手", "回放助手", "外观助手" };
        for (int i = 0; i < pages.Length; i++)
        {
            var name = pages[i];
            int x = i % 2 == 0 ? 754 : 852;
            int y = i / 2 == 0 ? Row1 : i / 2 == 1 ? Row2 : Row3;
            Btn(name, x, y, 94, () => _cmd("页:" + name));
        }
    }

    private void Set(Action write)
    {
        if (_syncing) return;
        write();
        Save();
    }

    private void Save()
    {
        try { Cfg.Save(); } catch { }
        _applied();   // GameForm.OnSettingsChanged：和基础设置页改完走同一条路
    }

    // 顶栏动作只更新对应的勾选，不覆盖正在编辑的场景号。
    public void SyncToolbarChecks(bool muted)
    {
        bool previous = _syncing;
        _syncing = true;
        try
        {
            _mute.Checked = muted;
            _autoHeal.Checked = Cfg.IsAutoRecovery;
        }
        finally { _syncing = previous; }
    }

    /// <summary>每次打开这页时按当前配置刷一遍（别的页 / 顶栏可能改过）。</summary>
    public void SyncFromConfig(bool muted)
    {
        _syncing = true;
        try
        {
            _combat.Checked = Cfg.IsCombatMode;
            SyncToolbarChecks(muted);
            _vip.Checked = Cfg.VipImitation;
            _lowerQ.Checked = Cfg.BattleLowerQuality;
            _autoTrim.Checked = Cfg.IsAutoManagement;
            _noErr.Checked = Cfg.SuppressErrors;
            _guard.Checked = Cfg.MisclickGuard;
            _snap.Checked = Cfg.WindowSnap;
            _quality.SelectedIndex = TheaterPolicy.QualityIndex(Cfg.DefaultQuality);
        }
        finally { _syncing = false; }
    }
}
