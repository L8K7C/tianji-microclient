using System.Drawing;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 娱乐助手：
///   模拟对战｜动画屏蔽（3×3）｜游戏选项（2×3）｜洛克征召｜常用功能。
/// 能用的（有证据 / 天机已有实现）：天空城Go（跳场景 20「天空城」，scene_conf.xml）、
/// 虚空位移（原生普通移动过滤）、返回场景（回到进剧院 / 跳图之前的地图）。
/// 页面本身不发包；所有动作都回调给 GameForm（那边统一守"战斗中不发包"）。
/// </summary>
internal sealed class FunPanel : TjPage
{
    private readonly TjCheck _vip, _fly, _simulation, _virtualMovement;
    private readonly NumericUpDown _bossId;

    /// <summary>天空城Go。</summary>
    public event Action? SkyCityRequested;
    public event Action<uint>? SimulationChanged;
    /// <summary>返回场景。</summary>
    public event Action? BackSceneRequested;
    public event Action? CalibrateOnlineRequested;
    public event Action? DisconnectRequested;
    public event Action? GenerateLoginCodeRequested;
    public event Action? PasswordlessLoginRequested;
    /// <summary>已移除功能的兼容订阅；不发布事件。</summary>
    public event Action<bool>? VipImitationChanged { add { } remove { } }
    /// <summary>已移除功能的兼容订阅；不发布事件。</summary>
    public event Action<bool>? SimFlyChanged { add { } remove { } }
    /// <summary>虚空位移：保存并同步本机普通移动过滤开关。</summary>
    public event Action<bool>? VirtualMovementChanged;
    /// <summary>洛克征召「开始选择」：true = 联机。</summary>
    public event Action<bool>? RecruitRequested;
    private bool _recruitOnline;
    /// <summary>动画屏蔽改了（位标志，见 SocketTap.AnimBlock*）。</summary>
    public event Action<int>? AnimBlockChanged;
    public event Action<bool>? AutoContinueMatchChanged;
    private int _animMask;

    public FunPanel(Action<string>? status, bool vipImitation, int animBlock = 0, bool autoContinueMatch = false,
        bool virtualMovement = false) : base(status)
    {
        // ① 模拟对战
        Panel(6, 78, "模拟对战");
        _simulation = Check("勾选启用", 12, Row1, 68, false, _ => ChangeSimulation(),
            "启用后前往天空城，手动点击小火龙发起所填 BOSS 的对战。");
        _bossId = new NumericUpDown
        {
            Minimum = 1, Maximum = 999999, Value = CustomPlanWire.SkyDragonBoss, Font = SmallFont,
            AccessibleName = "BOSS 编号",
        };
        _bossId.SetBounds(12, Row2, 66, 22);
        Tip.SetToolTip(_bossId, "BOSS 编号，可直接输入");
        _bossId.ValueChanged += (_, _) =>
        {
            if (_simulation.Checked) ChangeSimulation();
        };
        Controls.Add(_bossId);
        Btn("天空城Go", 12, Row3, 66, () => SkyCityRequested?.Invoke(), "跳到天空城（场景 20）");

        Panel(90, 270, "动画屏蔽");
        string[,] anim =
        {
            { "经验增加", "好友申请", "暴击特效" },
            { "天赋改造", "强化升降", "阻止定格" },
            { "人物交互", "天梯奖励", "" },
        };
        int[] rows = { Row1, Row2, Row3 };
        // 已接入下行通知屏蔽和交给 Flash 的战斗表现改写。
        _animMask = animBlock;
        var live = new Dictionary<string, (int Bit, string Tip)>
        {
            ["经验增加"] = (Tianji.Core.Sniff.SocketTap.AnimBlockExperience, "屏蔽经验升级通知（保留计数助手的原始数据）"),
            ["暴击特效"] = (Tianji.Core.Sniff.SocketTap.AnimBlockCritical, "隐藏游戏内暴击特效，伤害与播报仍按实际结算"),
            ["强化升降"] = (Tianji.Core.Sniff.SocketTap.AnimBlockChange, "隐藏游戏内出招造成的强化升降表现，计数助手仍按实际结算"),
            ["天赋改造"] = (Tianji.Core.Sniff.SocketTap.AnimBlockTalent, "不弹天赋改造的动画（只改交给游戏的下行包）"),
            ["人物交互"] = (Tianji.Core.Sniff.SocketTap.AnimBlockInteract, "场景里看不到别的玩家（进出、走动都不显示），只剩自己；不影响对战邀请"),
        };
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                var name = anim[r, c];
                if (name.Length == 0) { Check("敬请期待", 98 + c * 86, rows[r], 82, false, null, "敬请期待"); continue; }
                if (live.TryGetValue(name, out var lv))
                {
                    int bit = lv.Bit;
                    Check(name, 98 + c * 86, rows[r], 82, (animBlock & bit) != 0, v =>
                    {
                        _animMask = v ? _animMask | bit : _animMask & ~bit;
                        AnimBlockChanged?.Invoke(_animMask);
                    }, lv.Tip);
                    continue;
                }
                Check(name, 98 + c * 86, rows[r], 82, false, null);
            }

        Panel(366, 170, "游戏选项");
        _virtualMovement = Check("虚空位移", 374, Row1, 78, virtualMovement,
            on => { if (!_syncing) VirtualMovementChanged?.Invoke(on); }, "停止同步自己的普通走动，取消后恢复同步。");
        Check("定格状态", 454, Row1, 78, false, null, "尚未核实定格对象和安全解除方法，暂不可用。");

_vip = new TjCheck { Visible = false, Enabled = false };
        Check("自续匹配", 454, Row2, 78, autoContinueMatch, on => AutoContinueMatchChanged?.Invoke(on),
            "仅在游戏支持原生匹配按钮时生效。手动开始匹配后，超时继续排同一模式，取消匹配即停止。");

_fly = new TjCheck { Visible = false, Enabled = false };
        _fly.Enabled = false; // 首次打开后读取实际角色，不能把默认勾选当作已生效。
        Check("体验改进", 454, Row3, 78, true, null, "默认启用");

        // ④ 洛克征召
        Panel(542, 98, "洛克征召");
        Radio("单机模式", "recruit", 550, Row1, 84, true, () => _recruitOnline = false, "红蓝两边都由你来走（练习 / 排阵），不发包");
        Radio("联机模式", "recruit", 550, Row2, 84, false, () => _recruitOnline = true, "填对方 QQ 邀请，用游戏私聊传暗号；对方也要用天机");
        Btn("开始选择", 550, Row3, 82, () => RecruitRequested?.Invoke(_recruitOnline), "禁 6 选 6，先禁后选、蛇形顺序，每步 60 秒");

        // ⑤ 常用功能
        Panel(646, 307, "常用功能");
        Btn("校准在线", 656, Row1, 90, () => CalibrateOnlineRequested?.Invoke(),
            "从游戏服务器读取在线时长，校准标题栏。");
        Btn("生成口令", 754, Row1, 90, () => GenerateLoginCodeRequested?.Invoke(), "生成天机专属本机口令，并管理启动免密。");
        Btn("返回场景", 656, Row2, 90, () => BackSceneRequested?.Invoke(), "回到进剧院 / 跳图之前的那张地图（战斗中不跳）");
        Btn("免密登录（天机专属）", 754, Row2, 188, () => PasswordlessLoginRequested?.Invoke(), "使用本机已授权会话或天机口令登录；可清除记录。");
        Soon(656, Row3, 90);
        Btn("断开连接", 754, Row3, 90, () => DisconnectRequested?.Invoke(),
            "断开当前游戏房间连接，保留登录状态。");
        Caption("灰色的项悬停看原因", 852, Row1, 96, Color.FromArgb(0xA0, 0xA0, 0xA0), SmallFont);
    }

    /// <summary>基础设置页改了模仿会员：这里跟着变（不再触发事件）。</summary>
    public void SyncVip(bool on)
    {
        if (_vip.Checked == on) return;
        _syncing = true;
        try { _vip.Checked = on; } finally { _syncing = false; }
    }

    private bool _syncing;

    public void SyncVirtualMovement(bool enabled)
    {
        bool syncing = _syncing;
        _syncing = true;
        try { _virtualMovement.Checked = enabled; }
        finally { _syncing = syncing; }
    }

    private void ChangeSimulation()
    {
        if (!_syncing) SimulationChanged?.Invoke(_simulation.Checked ? (uint)_bossId.Value : 0);
    }

    internal void ResetSimulation()
    {
        _syncing = true;
        try { _simulation.Checked = false; } finally { _syncing = false; }
    }

    /// <summary>仅同步实际角色状态，不再次触发操作；未知状态禁用并注明原因。</summary>
    public void SyncFly(bool? flying, bool canChange)
    {
        _syncing = true;
        try
        {
            _fly.Checked = flying == true;
            _fly.Enabled = flying.HasValue && canChange;
            Tip.SetToolTip(_fly, !flying.HasValue ? "未读取到当前角色的飞行状态，请进入场景并使用新桥后重新打开。"
                : canChange ? "勾选飞行，取消落地；只改变自己的本地显示。"
                : "当前飞行状态已同步；请等对战、匹配或操作结束后再切换。需开启模仿会员。");
        }
        finally { _syncing = false; }
    }
}
