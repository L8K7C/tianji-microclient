namespace Tianji.Core.Combat;

/// <summary>一次出招决策：skillType 语义见 CombatCodec（1 技能 / 2 换宠 / 3 道具 / 4 逃跑）。</summary>
public sealed record CombatAction(byte SkillType, byte SpiritIndex, uint SkillId, string Reason)
{
    public byte[] Encode() => CombatCodec.EncodeReqFight(SkillType, SpiritIndex, SkillId);

    public override string ToString() =>
        $"type={SkillType} index={SpiritIndex} id={SkillId} ({Reason})";
}

/// <summary>
/// 自动出招策略：只用本地数据（技能威力/PP、精灵 HP）+ 服务端回合结果，不依赖动画。
/// 与原生不同，不硬编码对手/技能；原生脚本的硬编码路线见 docs/SCRIPT_VM.md。
/// </summary>
public sealed class AutoBattlePolicy
{
    public CombatCatalog? Catalog { get; init; }

    /// <summary>HP 低于该百分比时优先吃药（0 = 禁用）。</summary>
    public int HpPotionPercent { get; init; } = 25;

    /// <summary>使用的道具：默认 0x1010002 小瓶HP药剂（+30HP，type=1/subType=1）。</summary>
    public uint HpPotionItemId { get; init; } = 0x1010002;

    /// <summary>回合数达到该值时逃跑（0 = 不逃；对应刷取脚本的收尾逃跑）。</summary>
    public uint EscapeAfterRound { get; init; }

    /// <summary>
    /// 出招决策。<c>null</c> = 当前 <see cref="CombatBar"/> 下没有合法指令（原生此回合整条栏 setHandlerEnabled(false)），
    /// 调用方应等下一帧而不是硬发一个会被服务端拒的包。
    /// </summary>
    public CombatAction? Decide(CombatModel model)
    {
        var bar = model.Bar;
        var active = model.MyActive;
        if (active is null)
            return bar.CanEscape ? Escape(1, "no active spirit") : null;

        // 阵亡先换宠：0 血喝药救不回来（实测 22:39 那一局，血 0 后连发 3 回合道具，队伍被打穿）。
        if (active.Died)
        {
            var bench = model.AliveMine.FirstOrDefault();
            if (bench is not null && bar.CanChangeSpirit)
                return Change(active, bench, $"active {active.Index} dead, switch to {bench.Index} ({bench.Hp}/{bench.MaxHp})");
            return bar.CanEscape ? Escape(active.Index, "all spirits dead") : null;
        }

        if (EscapeAfterRound > 0 && model.Round >= EscapeAfterRound && bar.CanEscape)
            return Escape(active.Index, $"round {model.Round} >= {EscapeAfterRound}");

        if (bar.CanUseItem && HpPotionPercent > 0 && HpPotionItemId != 0 && active.HpPercent <= HpPotionPercent)
            return new CombatAction(CombatSession.SkillTypeUseItem, (byte)active.Index, HpPotionItemId,
                $"hp {active.Hp}% <= {HpPotionPercent}%");

        if (bar.CanAttack)
        {
            var best = BestSkill(active);
            if (best is not null)
                return new CombatAction(CombatSession.SkillTypeSkill, (byte)active.Index, best.Value.Id, best.Value.Reason);
        }

        var next = model.AliveMine.FirstOrDefault(s => s.Index != active.Index);
        if (next is not null && bar.CanChangeSpirit)
            return Change(active, next, $"no usable action, switch to {next.Index}");

        return bar.CanEscape ? Escape(active.Index, "no usable action, escape") : null;
    }

    private static CombatAction Change(SpiritState from, SpiritState to, string reason) =>
        new(CombatSession.SkillTypeChangeSpirit, (byte)from.Index, (uint)to.Index, reason);

    private static CombatAction Escape(int index, string reason) =>
        new(CombatSession.SkillTypeEscape, (byte)index, 0, reason);

    private (ushort Id, string Reason)? BestSkill(SpiritState spirit)
    {
        (ushort Id, int Score, string Reason)? best = null;
        for (int slot = 0; slot < 4; slot++)
        {
            var id = spirit.SkillIds[slot];
            if (id == 0 || spirit.Pps[slot] == 0) continue;

            var skill = Catalog?.Skill(id);
            var power = skill?.PowerValue ?? 0;
            var speed = skill?.Speed ?? 0;
            // 威力优先，其次先手；变化技能（power=0）只在没有威力技能时使用
            var score = power * 100 + speed;
            if (best is null || score > best.Value.Score)
            {
                var why = skill is null
                    ? $"slot {slot} id={id} (no catalog)"
                    : $"slot {slot} {skill.Name} power={power} speed={speed} pp={spirit.Pps[slot]}";
                best = (id, score, why);
            }
        }
        return best is null ? null : (best.Value.Id, best.Value.Reason);
    }
}

/// <summary>
/// 内核胶水：目录 + 会话 + 策略。上层只需把 ADF 帧喂进 <see cref="Feed(byte[])"/>，
/// 并把 <see cref="CombatSession.Sender"/> 接到真实 socket。
/// </summary>
public sealed class CombatRuntime
{
    private DateTime _lastAction = DateTime.MinValue;

    public CombatRuntime(CombatCatalog catalog, CombatSessionOptions? options = null, AutoBattlePolicy? policy = null)
    {
        Catalog = catalog;
        Session = new CombatSession(options);
        Policy = policy ?? new AutoBattlePolicy { Catalog = catalog };
        Session.RoundSettled += OnRoundSettled;
        Session.Started += (_, e) => LastStarted = e.Start;
    }

    public CombatCatalog Catalog { get; }
    public CombatSession Session { get; }
    public AutoBattlePolicy Policy { get; }
    public StartResponse? LastStarted { get; private set; }

    /// <summary>自动出招（原生自动战斗的等价开关）。</summary>
    public bool AutoPlay { get; set; }

    /// <summary>两次动作的最小间隔；原生动作后等 4 s，并有 9 s + 1 s 双时间戳限速。</summary>
    public int MinActionIntervalMs { get; set; }

    public bool Feed(byte[] adfFrame) => Session.HandleAdf(adfFrame);

    public void Feed(uint cmdId, byte[] body) => Session.HandleFrame(cmdId, body);

    private void OnRoundSettled(object? sender, CombatRoundSettledEvent e)
    {
        if (!AutoPlay) return;
        if (e.Result.CombatResInfo is { Finished: not 0 }) return;

        if (MinActionIntervalMs > 0)
        {
            var elapsed = (DateTime.UtcNow - _lastAction).TotalMilliseconds;
            if (elapsed < MinActionIntervalMs) return;
        }

        var action = Policy.Decide(Session.Model);
        if (action is null) return;   // 掩码下无合法指令：等下一帧，别发必拒包
        _lastAction = DateTime.UtcNow;
        Session.SelectAction(action.SkillType, action.SpiritIndex, action.SkillId);
    }
}