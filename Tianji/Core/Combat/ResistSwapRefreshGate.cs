using System.Buffers.Binary;

namespace Tianji.Core.Combat;

/// <summary>
/// 防卡换刷的原生同款判定器（2026-11-03 IG5 深挖后重写）。
///
/// 原生：
///  - obj+8 = 我方出战位（0-based，0xff = 无效）；obj+0x82 = 对方出战位；
///  - 0xB0001 开战：记战斗类型、双方出战位；
///  - 0xB0007：按 id 判断是我方还是对方换宠，更新对应出战位，并刷新时间戳（开关 + 类型 17/21）；
///  - 0xB0004：解析前存双方出战位，解析后比较：
///      · 我方出战位仍有效 → 任一方变化就刷新时间戳（换宠发生），不扣帧；
///      · 我方出战位无效（结束）→ 整帧 0x53 且距时间戳 &lt;3000ms 才扣，扣完把时间戳清 0。
///
/// 这里不再用「换宠块」近似，而是照模型同样的规则从二进制帧推出双方出战位：
/// 攻击块的 OffenseId/DefenseId + Index 就是当前出手/在场的位号（与 CombatModel.ApplyRound 一致）。
/// </summary>
public sealed class ResistSwapRefreshGate
{
    private readonly ResistSwapRefresh _policy = new();
    private uint _myUin;
    private int _myActive = -1;
    private int _rivalActive = -1;
    private bool _panelReady;          // 原生 controller+0x30：战斗面板里已建的宠物卡数量（6 才算就绪）
    private string _rivalName = "";

    public bool Enabled { get => _policy.Enabled; set => _policy.Enabled = value; }
    public bool Protected => _policy.Protected;
    public int MyActive => _myActive;
    public int RivalActive => _rivalActive;
    public long LastRefreshMs => _policy.LastRefreshMs;
    public bool PanelReady => _panelReady;
    public string RivalName => _rivalName;
    public bool TakeNotice() => _policy.TakeNotice();
    public int TakeLastHoldMs(long nowMs) => _policy.TakeLastHoldMs(nowMs);

    public void Reset()
    {
        _policy.Reset();
        _myUin = 0; _myActive = -1; _rivalActive = -1;
    }

    /// <summary>
    /// 原生 0xB0004 里的 round=0 && isFinished=1 分支：
    /// 吞掉原帧，向游戏注入一条 0x0B0001（code=-1 + 提示文本）当失败回执，并弹提示。
    /// 原生这条分支不受「防卡换刷」开关控制，总是执行；天机靠本地中继实现，所以只有中继在跑时才生效。
    /// </summary>
    public bool TryInterceptRound0(in Tianji.Core.Adf.Frame frame, out string message)
    {
        message = "";
        if (frame.Head.CmdId != CombatCodec.TResFight) return false;
        try
        {
            var res = CombatCodec.DecodeFightResult(frame.Body);
            if (res.Round != 0 || res.CombatResInfo is not { Finished: 1 }) return false;
            message = "检测到对方恶意卡匹配，已为您拦截（本局按开战失败处理）";
            return true;
        }
        catch { return false; }
    }

    /// <summary>处理一条 S→C 帧；返回要扣住的毫秒数（0 = 不扣）。</summary>
    public int Decide(in Tianji.Core.Adf.Frame frame, long nowMs)
    {
        switch (frame.Head.CmdId)
        {
            case CombatCodec.TReqStart:
            {
                try
                {
                    var start = CombatCodec.DecodeStartResponse(frame.Body);
                    if (start.Code.Code != 0) return 0;
                    _policy.OnStart(start.CombatType);
                    if (!_policy.Protected) { _myActive = _rivalActive = -1; return 0; }
                    _myUin = start.MyInfo.Id != 0 ? start.MyInfo.Id : frame.Head.Uin;
                    _myActive = start.MyInfo.CIndex;
                    _rivalActive = start.RivalInfo.CIndex;
                    _rivalName = start.RivalInfo.NickName ?? "";
                    // 原生 controller+0x30 == 6（六张宠物卡都建好）才算「面板就绪」。
                    _panelReady = start.MyInfo.Spirits.Count >= 6 && start.RivalInfo.Spirits.Count >= 6;
                }
                catch { }
                return 0;
            }
            case CombatCodec.TResCs:
            {
                if (!_policy.Protected) return 0;
                try
                {
                    var cs = CombatCodec.DecodeReplaceSpirit(frame.Body);
                    if (cs.Id != 0 && cs.Id == _myUin) _myActive = cs.NewIndex;
                    else if (cs.Id != 0) _rivalActive = cs.NewIndex;
                    _policy.OnSwapNotify(nowMs);
                }
                catch { }
                return 0;
            }
            case CombatCodec.TResFight:
            {
                if (!_policy.Protected) return 0;
                int oldMy = _myActive, oldRival = _rivalActive;
                bool finished = false;
                try
                {
                    var res = CombatCodec.DecodeFightResult(frame.Body);
                    finished = res.CombatResInfo is { Finished: not 0 } || res.Round == 0;
                    // 与 CombatModel.ApplyRound 同规则：攻击块的出手方就是该侧当前出战位。
                    foreach (var b in res.Blocks)
                    {
                        if (b.Kind != FightBlockKind.Attack || b.Value is not AttackResInfo a) continue;
                        if (a.OffenseId == _myUin) _myActive = a.OffenseIndex;
                        else if (a.DefenseId == _myUin) { /* 防守方不动 */ }
                        else if (a.OffenseId != 0) _rivalActive = a.OffenseIndex;
                    }
                }
                catch { /* 解析失败按「不结束、没变化」处理 */ }
                if (finished) { _myActive = -1; _panelReady = false; }   // 原生：结束帧把双方出战位置 0xff，面板随后清空
                bool changed = oldMy != _myActive || oldRival != _rivalActive;
                // 原生谓词 =（战斗面板已建 && 我方出战位有效）；谓词真才走「刷新」，假才可能扣帧。
                bool predicate = _panelReady && _myActive >= 0 && _myActive < 6;
                return _policy.OnRoundFrame(nowMs, Tianji.Core.Adf.HeadLen + frame.Body.Length, finished, changed, predicate);
            }
            default:
                return 0;
        }
    }
}
