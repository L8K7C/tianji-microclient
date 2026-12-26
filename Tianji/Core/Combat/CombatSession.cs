using Tianji.Core;

namespace Tianji.Core.Combat;

/// <summary>状态常量对齐 CombatStates.as:6-28（WAITING_CS 为死常量，不复刻）。</summary>
public enum CombatState
{
    WaitingCall,
    WaitingStart,
    WaitingLoad,
    WaitingOther,
    SpiritOut,
    WaitingFight,
    WaitingResult,
    PlayResult,
    PlayResultEnd,
    PlayMyChangeSpirit,
    PlayOtherChangeSpirit,
}

public sealed class CombatSessionOptions
{
    /// <summary>无动画：不出演 segment 队列，回合结算后立刻推进。</summary>
    public bool NoAnimation { get; init; } = true;

    /// <summary>收到 T_REQ_START ack 后自动上报 T_RESLOAD(0)（原版由资源加载完成触发）。</summary>
    public bool AutoResLoad { get; init; } = true;

    /// <summary>回合结算后自动发 T_REQ_MVEND(0)。</summary>
    public bool AutoMovieEnd { get; init; } = true;

    /// <summary>回合结算后补发 combatAllMovieEnded。</summary>
    public bool AutoSkipAnimation { get; init; } = true;
}

/// <summary>
/// 战斗内核：ADF body 进 → 6 个事件 + 自动应答出。
/// 迁移自 CombatSystemDP/StateTask，但把“演出队列”换成事件（无动画模式），
/// </summary>
public sealed class CombatSession
{
    public const byte SkillTypeSkill = 1;
    public const byte SkillTypeChangeSpirit = 2;
    public const byte SkillTypeUseItem = 3;
    public const byte SkillTypeEscape = 4;

    private readonly Queue<Action> _pump = new();
    private bool _pumping;

    public CombatSession(CombatSessionOptions? options = null) => Options = options ?? new CombatSessionOptions();

    public CombatSessionOptions Options { get; }
    public CombatState State { get; private set; } = CombatState.WaitingCall;
    public CombatModel Model { get; } = new();

    /// <summary>发帧回调：cmdId + body（不含 20 B ADF 头）。</summary>
    public Action<uint, byte[]>? Sender { get; set; }

    /// <summary>测试/诊断用：记录本会话发出的所有 body。</summary>
    public List<(uint CmdId, byte[] Body)> Sent { get; } = new();

    public event EventHandler<CombatStartedEvent>? Started;
    public event EventHandler<CombatResourceLoadedEvent>? ResourceLoaded;
    public event EventHandler<CombatActionSelectedEvent>? ActionSelected;
    public event EventHandler<CombatRoundSettledEvent>? RoundSettled;
    public event EventHandler<CombatSpiritSummonedEvent>? SpiritSummoned;
    public event EventHandler<CombatAllMovieEndedEvent>? AllMovieEnded;
    public event EventHandler<ReplaceSkillAck>? SkillChanged;
    public event EventHandler<SpiritUpgrade>? SpiritUpgraded;
    public event EventHandler<CombatDecodeException>? DecodeFailed;


    public void RequestStart(byte combatType, uint rivalId, uint catchTime = 0, bool sendResLoadImmediately = false)
    {
        State = CombatState.WaitingStart;
        SendFrame(CombatCodec.TReqStart, CombatCodec.EncodeReqStart(combatType, rivalId, catchTime));
        if (sendResLoadImmediately) SendResLoad(true);
    }

    public void SendResLoad(bool ok)
    {
        State = CombatState.WaitingOther;
        SendFrame(CombatCodec.TResLoad, CombatCodec.EncodeResLoad(ok));
    }

    /// <summary>出招/换宠/道具/逃跑（skillType 见 SkillType*）。</summary>
    public void SelectAction(byte skillType, byte spiritIndex, uint skillId)
    {
        State = CombatState.WaitingResult;
        SendFrame(CombatCodec.TReqFight, CombatCodec.EncodeReqFight(skillType, spiritIndex, skillId));
    }

    public void SendMovieEnd(uint flag = 0) =>
        SendFrame(CombatCodec.TReqMvend, CombatCodec.EncodeMovieEnd(flag));

    public void SendReplaceSkill(byte spiritIndex, short oldSkill, short newSkill, uint version) =>
        SendFrame(CombatCodec.TReqCsskill, CombatCodec.EncodeReqCSkill(spiritIndex, oldSkill, newSkill, version));

    public void SendSwapSpirits(byte from, byte to) =>
        SendFrame(CombatCodec.TSwapSpirits, CombatCodec.EncodeSwapSpirits(from, to));

    /// <summary>speciesId = 宠物种类 ID（实测首字段不是 UID）。</summary>
    public void SendUseItem(uint speciesId, byte petIndex, uint itemId) =>
        SendFrame(CombatCodec.TSpiritUseItem, CombatCodec.EncodeSpiritUseItem(speciesId, petIndex, itemId));

    // ---- 入站 ----

    public void HandleFrame(uint cmdId, byte[] body)
    {
        try
        {
            switch (cmdId)
            {
                case CombatCodec.TReqStart: OnStartAck(body); break;
                case CombatCodec.TResLoad: OnResLoadAck(body); break;
                case CombatCodec.TReqFight: OnFightAck(body); break;
                case CombatCodec.TResFight: OnFightResult(body); break;
                case CombatCodec.TResCs: OnReplaceSpirit(body); break;
                case CombatCodec.TReqAllMvend: OnAllMovieEnd(body); break;
                case CombatCodec.TReqCsskill: OnSkillAck(body); break;
                case CombatCodec.TSpiritUpgrade: OnSpiritUpgrade(body); break;
                default: break; // 非战斗 opcode 交给上层分发器
            }
        }
        catch (CombatDecodeException ex)
        {
            Post(() => DecodeFailed?.Invoke(this, ex));
        }
    }

    /// <summary>便捷入口：整帧 ADF（20 B 头 + body）。</summary>
    public bool HandleAdf(byte[] frame)
    {
        var n = Adf.TryRead(frame, out var f);
        if (n <= 0) return false;
        HandleFrame(f.Head.CmdId, f.Body);
        return true;
    }

    private void OnStartAck(byte[] body)
    {
        var start = CombatCodec.DecodeStartResponse(body);
        if (start.IsEmptySuccess) return;
        if (start.Code.Code != 0)
        {
            State = CombatState.WaitingCall;
            return;
        }

        Model.ApplyStart(start);
        State = CombatState.WaitingLoad;

        Post(() => Started?.Invoke(this, new CombatStartedEvent { CmdId = CombatCodec.TReqStart, Start = start }));
        if (Options.AutoResLoad) SendResLoad(true);
    }

    private void OnResLoadAck(byte[] body)
    {
        var ack = CombatCodec.DecodeResLoadedAck(body);
        Post(() => ResourceLoaded?.Invoke(this, new CombatResourceLoadedEvent { CmdId = CombatCodec.TResLoad, Ack = ack }));
        if (ack.Code.Code < 0)
        {
            State = CombatState.WaitingCall;
            return;
        }
        // 无动画：跳过 SPIRIT_OUT 的出场演出，直接进入可出招
        State = Options.NoAnimation ? CombatState.WaitingFight : CombatState.SpiritOut;
    }

    private void OnFightAck(byte[] body)
    {
        var ack = CombatCodec.DecodeFightAck(body);
        Post(() => ActionSelected?.Invoke(this, new CombatActionSelectedEvent { CmdId = CombatCodec.TReqFight, Ack = ack }));
        if (ack.Code.Code == 0) State = CombatState.WaitingResult;
        else State = CombatState.WaitingFight;
    }

    private void OnFightResult(byte[] body)
    {
        var result = CombatCodec.DecodeFightResult(body);
        Model.ApplyRound(result);
        State = CombatState.PlayResult;

        Post(() => RoundSettled?.Invoke(this, new CombatRoundSettledEvent
        {
            CmdId = CombatCodec.TResFight,
            Result = result,
            Model = Model,
        }));

        var finished = result.CombatResInfo?.Finished ?? 0;
        if (finished == 0)
        {
            if (Options.AutoMovieEnd) SendMovieEnd();
            State = CombatState.WaitingFight;
            if (Options.AutoSkipAnimation)
            {
                Post(() => AllMovieEnded?.Invoke(this, new CombatAllMovieEndedEvent
                {
                    CmdId = CombatCodec.TResFight,
                    Flag = result.Round,
                }));
            }
        }
        else
        {
            State = CombatState.PlayResultEnd;
            // 无动画：结算演出立即结束，原版此时走结果脚本链并回到 WAITING_CALL
            if (Options.NoAnimation) State = CombatState.WaitingCall;
        }
    }

    private void OnReplaceSpirit(byte[] body)
    {
        var cs = CombatCodec.DecodeReplaceSpirit(body);
        Model.ApplyReplaceSpirit(cs);
        State = Model.IsMine(cs.Id)
            ? CombatState.PlayMyChangeSpirit
            : CombatState.PlayOtherChangeSpirit;

        Post(() => SpiritSummoned?.Invoke(this, new CombatSpiritSummonedEvent
        {
            CmdId = CombatCodec.TResCs,
            Spirit = cs,
        }));

        // 无动画：换宠演出直接结束
        if (Options.NoAnimation) State = CombatState.WaitingFight;
    }

    private void OnAllMovieEnd(byte[] body)
    {
        uint flag = 0;
        if (body.Length >= 4) flag = new CombatReader(body).U32();
        if (State == CombatState.PlayResult) State = CombatState.PlayResultEnd;
        Post(() => AllMovieEnded?.Invoke(this, new CombatAllMovieEndedEvent
        {
            CmdId = CombatCodec.TReqAllMvend,
            Flag = flag,
        }));
    }

    private void OnSkillAck(byte[] body)
    {
        var ack = CombatCodec.DecodeReplaceSkill(body);
        Post(() => SkillChanged?.Invoke(this, ack));
    }

    private void OnSpiritUpgrade(byte[] body)
    {
        var up = CombatCodec.DecodeSpiritUpgrade(body);
        Post(() => SpiritUpgraded?.Invoke(this, up));
    }

    // ---- 内部 ----

    private void SendFrame(uint cmdId, byte[] body)
    {
        Sent.Add((cmdId, body));
        Sender?.Invoke(cmdId, body);
    }

    private void Post(Action action)
    {
        _pump.Enqueue(action);
        if (_pumping) return;
        _pumping = true;
        try
        {
            while (_pump.Count > 0) _pump.Dequeue()();
        }
        finally
        {
            _pumping = false;
        }
    }
}
