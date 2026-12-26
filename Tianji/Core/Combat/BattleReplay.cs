namespace Tianji.Core.Combat;

/// <summary>
/// 离线回放引擎：把回放 JSONL 里的战斗帧喂进「采集层 → 规则层 → 状态层 → 展示层」。
/// 和 BattleWatcher 共用 <see cref="CombatRound"/> 的编排，所以回归结果等价于在线路径；
/// 区别只有：不碰 socket、不发包、不写录制。
/// </summary>
public sealed class BattleReplay
{
    private CombatCatalog? _catalog;

    public CombatModel Model { get; } = new();
    public CombatRules Rules { get; }
    public BattleBroadcast Broadcast { get; } = new();
    public bool InBattle { get; private set; }
    public Action<string>? Trace { get; set; }

    /// <summary>
    /// 最新一份冻结快照（和在线 <see cref="Tianji.Core.Sniff.BattleWatcher.Snapshot"/> 同一套读模型）。
    /// 离线回归靠它验证"按技能那一帧 PP 就已经变了"——以前只比对 <see cref="CombatModel"/>，看不到展示层。
    /// </summary>
    public BattleSnapshot? Snapshot { get; private set; }

    /// <summary>快照版本号（每处理一帧变了就 +1）。</summary>
    public long SnapshotVersion => _version;
    private long _version;
    public Func<long> Clock { get; set; } = () => Environment.TickCount64;
    private bool _urgentNext;

    private readonly NativeRuleDisplay? display;
    public BattleReplay() : this(NativeRuleDisplay.Create()) { }
    internal BattleReplay(NativeRuleDisplay? display)
    {
        this.display = display;
        Rules = new CombatRules(Model);
    }

    /// <summary>挂数据表（技能名/描述/变化技能判定）。</summary>
    public CombatCatalog? Catalog
    {
        get => _catalog;
        set
        {
            _catalog = value;
            Model.IsChangeSkill = id => _catalog?.Skill(id) is { } sk && sk.DamageType == 3;
            Model.IsPowerSkill = id => _catalog?.Skill(id) is { } sk && sk.PowerValue > 0;
        }
    }

    /// <summary>
    /// 喂一帧。<paramref name="sent"/> = 我方上行（只有出招会影响 PP 记录）。
    /// 处理完只要有状态变化就捕获一份快照——和在线路径同一条 <see cref="BattleSnapshotBuilder"/>。
    /// </summary>
    public void Feed(uint cmd, byte[] body, bool sent = false)
    {
        display?.Record(cmd, body, sent, Clock());
        bool changed = FeedCore(cmd, body, sent);
        if (changed)
        {
            long version = ++_version;
            Snapshot = BattleSnapshotBuilder.Capture(Model, Rules, Broadcast, InBattle, version,
                Clock(), urgent: _urgentNext);
            Snapshot.CaptureDisplay(display, Rules);
            _urgentNext = false;
        }
    }

    /// <summary>返回 true = 这一帧动了状态（需要新快照）。</summary>
    private bool FeedCore(uint cmd, byte[] body, bool sent)
    {
        if (sent)
        {
            // 与在线路径一样按请求里的宠物位预扣显示；成功回执覆盖。
            if (cmd == 0x0B0003 && body.Length >= 6 && body[0] == 1)
            {
                uint skill = (uint)((body[2] << 24) | (body[3] << 16) | (body[4] << 8) | body[5]);
                Model.NoteSkillSent(skill, body[1]);
                if (InBattle) Rules.Morpheus.NoteRequestedUse(body[1], skill);
                if (InBattle) Rules.Satiety.NoteRequestedUse(body[1], skill);
                _urgentNext = true;
                return true;
            }
            return false;
        }

        switch (cmd)
        {
            case 0x0B0001:
            {
                var start = CombatCodec.DecodeStartResponse(body);
                if (start.Code.Code != 0) return false;       // 0x3D 等拒绝码：不进战斗状态
                CombatRound.Start(Model, Rules, Broadcast, start, Catalog);
                InBattle = true;
                _urgentNext = true;
                return true;
            }
            case 0x0B0007 when InBattle:
            {
                var cs = CombatCodec.DecodeReplaceSpirit(body);
                CombatRound.Switch(Model, Rules, Broadcast, cs, Catalog, Clock());
                _urgentNext = true;
                return true;
            }
            case 0x0B0002 when InBattle:
                try { if (CombatCodec.DecodeResLoadedAck(body).Code.Code != 0) return false; }
                catch (CombatDecodeException) { return false; }
                return CombatRound.Ready(Model, Rules, Broadcast, Catalog, Clock())
                    || Rules.Delay.Snapshot.Active || Broadcast.ShowExtras;
            case 0x0B0008 when InBattle:
                if (body.Length < 4) return false;
                return CombatRound.Ready(Model, Rules, Broadcast, Catalog, Clock())
                    || Rules.Delay.Snapshot.Active || Broadcast.ShowExtras;
            case 0x0B0003:
            {
                // 服务端出招 ack：带该槽扣完后的 ppLeft（原版客户端靠它立刻更新技能条）
                if (body.Length < 4) return false;
                int code = (body[0] << 24) | (body[1] << 16) | (body[2] << 8) | body[3];
                bool timed = false;
                if (InBattle)
                {
                    try { CombatCodec.DecodeResLoadedAck(body); Rules.Delay.ActionAck(Clock()); timed = true; }
                    catch (CombatDecodeException) { }
                }
                if (code != 0) return timed;
                try
                {
                    var ack = CombatCodec.DecodeFightAck(body);
                    bool changed = Model.NoteActionAck(ack.ReqType, ack.SpiritIndex, ack.SkillIndex, ack.PpLeft);
                    if (changed && InBattle) Rules.Morpheus.NoteConfirmedUse(ack.SpiritIndex, ack.SkillIndex, ack.PpLeft);
                    if (changed) _urgentNext = true;   // ack 带绝对 PP：当拍刷新
                    return changed || InBattle;
                }
                catch { }
                return timed;
            }
            case 0x0B0004:
            {
                if (!InBattle) return false;                  // 本地已脱战：只当服务端补发，不灌状态
                var res = CombatCodec.DecodeFightResult(body);
                if (Rules.HasSettledFrame(res.Round, body)) return false;
                if (!CombatRound.Receive(Model, Rules, Broadcast, res, Catalog, Trace, Clock())) return false;
                Rules.RememberSettledFrame(res.Round, body);
                display?.MarkSettled();
                if (res.CombatResInfo is { Finished: not 0 }) InBattle = false;
                _urgentNext = true;      // 回合结算：HP/PP 都在这一帧
                return true;
            }
        }
        return false;
    }

    /// <summary>包含逐回合检测所需的资源就绪、操作回执、动画完成帧；回放必须保留这些时序事件。</summary>
    public static bool IsBattleFrame(uint cmd) => cmd is 0x0B0001 or 0x0B0002 or 0x0B0003 or 0x0B0004 or 0x0B0007 or 0x0B0008;
}
