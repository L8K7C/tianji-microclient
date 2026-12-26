using System.Text;

namespace Tianji.Core.Combat;

/// <summary>
/// 四个血脉的标记推断（依据官方血脉说明图）：
///   - 噬元械龙（talent 24，圣湮伊莱娜 2810）：对同一目标累计 3 次威力技能或主动析界成微 → 掠夺对方主副属性，威力 +[20+5×所克制属性数]，≤120；
///     受到的单段伤害被限到 350 → 威力 +35，≤140。写 <see cref="SpiritState.PowerBonus"/>，技能详细里显示提升后的威力。
///   - 属性方程（talent 59，御械女帝 3124）：上场时「能源倾泻」获取下场非神系队友主副属性的克制能力；
///     火力增长上限通常为5，力场庇护5回合内为7；按说明图的 +1/-1 规则算「能源倾泻」对当前对手的修正。
///   - 充能机甲（talent 31，噬元械龙 2862）：奇数回合登场 → a = 已受击次数（≤8）；偶数回合登场 → b = 已触发限伤次数（≤3）；换下重置。
///   - 鬻财（talent 121，赑瑞玄龟 3361）：全局首次「济寿散蚨」→ 对方全体存活各 2 层青蚨；持有青蚨的对手先手主动出招 +1（≤4）；
///     玄龟主动用威力技能打 4 层的对手 → 回收至 1、回收增益计数 +1（计到 6），自动续段不回收。
/// 全部是**推断**（服务端不下发这些计数），悬停里注明；数据不对就看 tianji_battle.log 的 blood: 行。
/// 只写 SpiritState 上的展示字段，不改 HP/PP/状态，不影响别的规则。
/// </summary>
public sealed class BloodRules
{
    public const ushort TalentShiYuan = 24;     // 噬元械龙
    public const ushort TalentChongNeng = 31;   // 充能机甲
    public const ushort TalentEquation = 59;    // 属性方程
    public const ushort TalentYuCai = 121;      // 鬻财

    // 属性方程火力：默认上限5；力场庇护3147的5个结算回合内提升到7。
    public const int EquationBaseFireCap = 5, EquationFieldFireCap = 7, EquationFieldTurns = 5;

    private const int ShiYuanPlunderCap = 120, ShiYuanLimitCap = 140, ShiYuanLimitDamage = 350;

    private readonly CombatModel _m;
    public BloodRules(CombatModel model) => _m = model;

    private sealed class ShiYuan
    {
        public (bool Mine, int Index) Target;
        public int Hits;
        public uint? LastUseRound;
        public readonly List<int> Plundered = new();
        public readonly HashSet<int> Covered = new();   // 已经算过加成的"被克制属性"
        public int PlunderBonus, LimitBonus;
    }

    private sealed class Equation
    {
        public readonly List<int> Attrs = new();         // 能源倾泻已获取的属性
        public int Fire;
        public int Entries;                            // 实际登场次数，首发也算一次
        // 力场庇护3147：施放回合为第0段，之后5个自然回合为第1～5段；到第6段（施放+6）才失效。
        // 与防控播报的“主动后下一回合起第1次”同一口径，第5段仍在上限7内。
        public uint FieldUntilRound;                   // 此回合起失效（施放回合+6）
        public int FireCap => FieldUntilRound > 0 ? EquationFieldFireCap : EquationBaseFireCap;

        public void AddFire()
        {
            // 力场庇护结束后R11的自身回复为基础份量（火力已回落到5），故到期时压回基础上限。
            // 上限内按层加层；已有超额层数不因一次“加层”反而减少，降低仍走能源/格式化公式。
            if (Fire < FireCap) Fire++;
        }
    }

    private sealed class ChongNeng
    {
        public bool Odd = true;   // 奇数回合登场
        public int A;
        // 配招可能晚到。两套计数都按登场重置，不能先按未带黑炎算，再把次数套到另一条。
        public int WithWall, WithoutWall;
        public void Receive(int damage)
        {
            if (WithWall < 3 && damage == 120 * (WithWall + 1)) WithWall++;
            if (WithoutWall < 3 && damage == 90 * (WithoutWall + 1)) WithoutWall++;
        }
    }

    private readonly Dictionary<(bool, int), ShiYuan> _shiyuan = new();
    private readonly Dictionary<(bool, int), Equation> _equation = new();
    private readonly Dictionary<(bool, int), ChongNeng> _chongneng = new();
    private readonly Dictionary<(bool, int), int> _recycles = new();   // 鬻财：回收次数（按玄龟）
    private readonly HashSet<uint> _resourceActors = new();             // 每自然回合每侧只认第一个正式动作；同轮补包保留
    private readonly Dictionary<(bool, int), (uint Round, int Count)> _program = new(); // 程序入侵：两自然回合续段
    private bool _jiShouMine, _jiShouRival;                           // 全局首次济寿散蚨（按一方）
    private int _lastMine, _lastRival;                                // 上一次看到的出战位（女帝「下场队友」用）
    private readonly Dictionary<(bool Mine, int Index), uint> _deathRounds = new();

    public Action<string>? Trace { get; set; }

    public void Reset()
    {
        _salem.Clear();
        _salemYaoJie.Clear();
        _program.Clear();
        _salemRound = 0;
        _songActors.Clear();
        _songBlocks.BeginPacket(true);
        _hits.BeginPacket(true);
        _wId = 0; _wEnd = 0;
        _shiyuan.Clear();
        _equation.Clear();
        _chongneng.Clear();
        _recycles.Clear();
        _resourceActors.Clear();
        _jiShouMine = _jiShouRival = false;
        _lastMine = _lastRival = 0;
        _deathRounds.Clear();
    }

    /// <summary>
    /// 统一识别出战位变化，避免多次换宠时漏记已获取的标记。
    /// 以前只在 0x0B0007 里按 <c>cs.OldIndex</c> 找下场队友 —— 但状态层换宠用的是「换之前的出战位」而不是 OldIndex
    /// （ApplyReplaceSpirit 里 leaving = Find(MyActiveIndex)），OldIndex 对不上就收不到；
    /// 而且按出招位号推断的换宠（CombatModel.SwitchTo）根本不走 OnReplace。现在记住每边上一次的出战位，
    /// 换宠帧 / 回合结算 / 开战都来对一次：变了就是「旧位下场、新位登场」。
    /// </summary>
    private void SyncActive(CombatCatalog? cat, uint entryRound, uint deathReplacementOwner = 0)
    {
        foreach (bool mine in new[] { true, false })
        {
            int now = mine ? _m.MyActiveIndex : _m.RivalActiveIndex;
            int last = mine ? _lastMine : _lastRival;
            if (now <= 0 || now == last) continue;
            if (mine) _lastMine = now; else _lastRival = now;
            if (last <= 0) continue;                                  // 开战首发：没有下场队友
            _program.Remove((mine, last));
            var incoming = Find(mine, now);
            // 充能机甲与女帝共用出战位变化判定：0xB0004 推断换宠也必须初始化。
            _chongneng.Remove((mine, last));
            if (ResourceTalent(incoming) == TalentChongNeng)
            {
                // 阵亡补位在刚结束的回合登场，普通主动换宠在其动作回合登场。
                uint enteredAt = deathReplacementOwner == (mine ? _m.MyUin : _m.RivalUin)
                    ? Math.Max(1u, _m.Round)
                    : Find(mine, last) is { Died: true } && _deathRounds.TryGetValue((mine, last), out uint deathRound)
                        ? Math.Max(1u, deathRound) : entryRound;
                _chongneng[(mine, now)] = new ChongNeng { Odd = enteredAt % 2 == 1 };
            }
            if (ResourceTalent(incoming) != TalentEquation) continue;
            var eq = Eq((mine, now));
            eq.Entries++;
            var (a, b) = AttrsOf(Find(mine, last), cat);
            foreach (var attr in new[] { a, b })
                if (attr != 0 && !AttrChart.IsGod(attr) && !eq.Attrs.Contains(attr))
                {
                    eq.Attrs.Add(attr);
                    Trace?.Invoke($"blood: equation +{AttrChart.Name(attr)} from idx={last} (mine={mine})");
                }
        }
    }

    /// <summary>双方实收编号优先。值为 0 时只查单血脉表，不用展示缓存替多血脉宠物选定分支。</summary>
    public static ushort TalentOf(SpiritState? sp)
    {
        if (sp is null) return 0;
        if (sp.TalentId != 0) return sp.TalentId;
        return TalentCatalogData.Single.TryGetValue(sp.Id, out var t) ? t : (ushort)0;
    }

    /// <summary>仅服务端明确给出该血脉且已觉醒时，才能建立需要觉醒的专属资源计数。</summary>
    public static bool HasAwakenedTalent(SpiritState? sp, ushort talent) =>
        sp is not null && sp.TalentId == talent && sp.TalentLevel > 0;

    // 明传未觉醒与隐藏血脉分开。只影响这三个资源，不改公共的物种查表语义。
    private static ushort ResourceTalent(SpiritState? sp) =>
        sp is { TalentId: TalentShiYuan or TalentChongNeng or TalentEquation, TalentLevel: 0 }
            ? (ushort)0 : TalentOf(sp);

    private static (int Main, int Sub) AttrsOf(SpiritState? sp, CombatCatalog? cat)
    {
        var f = sp is null ? null : cat?.Spirit(sp.Id)?.Features;
        if (f is null || f.Length == 0) return (0, 0);
        return (f[0], f.Length > 1 ? f[1] : 0);
    }

    private SpiritState? Find(bool mine, int index) => BattleState.Find(mine ? _m.MySpirits : _m.RivalSpirits, index);
    private SpiritState? Active(bool mine) => Find(mine, mine ? _m.MyActiveIndex : _m.RivalActiveIndex);

    // ---------------- 事件 ----------------

    /// <summary>开战：首发的充能机甲按第 1 回合（奇数）登场。</summary>
    public void OnBattleStart(CombatCatalog? cat)
    {
        foreach (bool mine in new[] { true, false })
        {
            if (Active(mine) is { } sp && ResourceTalent(sp) == TalentChongNeng)
                _chongneng[(mine, sp.Index)] = new ChongNeng { Odd = true };
            if (Active(mine) is { } equation && ResourceTalent(equation) == TalentEquation)
                Eq((mine, equation.Index)).Entries = 1;
        }
        _lastMine = _m.MyActiveIndex;
        _lastRival = _m.RivalActiveIndex;
        Refresh(cat);
    }

    /// <summary>换宠（0x0B0007，状态层已经换好）：女帝收下场队友属性、充能机甲按登场回合重置、噬元械龙计数重置。</summary>
    public void OnReplace(ReplaceSpirit cs, CombatCatalog? cat)
    {
        bool mine = cs.Id == _m.MyUin;
        if (!mine && cs.Id != _m.RivalUin) return;

        if ((_lastMine, _lastRival) != (_m.MyActiveIndex, _m.RivalActiveIndex))
            ResetShiYuanHits();
        if ((mine ? _lastMine : _lastRival) != (mine ? _m.MyActiveIndex : _m.RivalActiveIndex))
            _salemYaoJie.Remove(mine);

        // 普通通知对应下一动作回合；已知阵亡后的补位仍属于刚结算的回合。
        // 同位重复通知不重新初始化；真正离场/入场只由 SyncActive 统一处理。
        ExpireEquationFields(_m.Round + 1);
        bool fromDeath = Find(mine, mine ? _lastMine : _lastRival) is { Died: true };
        SyncActive(cat, _m.Round + 1, fromDeath ? cs.Id : 0);
        Refresh(cat);
    }

    /// <summary>回合结算后（状态层已更新）。</summary>
    public void OnRound(FightResult res, CombatCatalog? cat, ContinuationMechanics? continuations = null)
    {
        if (res.Round < _salemRound) return;
        _hits.BeginPacket(res.Round > _salemRound);
        ExpireEquationFields(res.Round);
        int salemMine = _lastMine, salemRival = _lastRival;
        var field = (Mine: _lastMine, Rival: _lastRival);
        SyncActive(cat, res.Round);   // 按出招位号推断出来的换宠（没有 0x0B0007）也要算登场
        bool newSalemRound = res.Round > _salemRound;
        if (newSalemRound) _salemRound = res.Round;
        if (newSalemRound) _songActors.Clear();
        _songBlocks.BeginPacket(newSalemRound);
        if (newSalemRound) _resourceActors.Clear();
        int attackOrder = 0;
        foreach (var block in res.Blocks)
        {
            if (block.Value is not AttackResInfo atk) continue;
            attackOrder++;
            if (atk.ActiveAfter is { } next && field != next)
            {
                ResetShiYuanHits();
                field = next;
            }
            // 同轮首包可能只有另一侧。重复气象块不回滚场地，后到的本侧仍可结算一次。
            if (_songBlocks.Fresh((atk.OffenseId, atk.OffenseIndex, atk.DefenseId, atk.DefenseIndex,
                atk.SkillType, atk.SkillId, atk.Weather, atk.SkillBgFlag)))
            {
                bool songCast = (atk.OffenseId == _m.MyUin || atk.OffenseId == _m.RivalUin)
                    && atk.SkillType is >= 1 and <= 4 && _songActors.Add(atk.OffenseId)
                    && atk.SkillType == CombatSession.SkillTypeSkill && atk.SkillId != 0;
                salemMine = _m.AttackActiveIndex(atk, _m.MyUin, salemMine);
                salemRival = _m.AttackActiveIndex(atk, _m.RivalUin, salemRival);
                SalemBlock(atk, res.Round, cat, songCast, salemMine, salemRival);
                if (songCast) ConfirmSongReceipt(atk);
            }
            bool mine = atk.OffenseId == _m.MyUin;
            if (!mine && atk.OffenseId != _m.RivalUin) continue;
            bool isSkill = atk.SkillType == CombatSession.SkillTypeSkill;
            // 甘棠瑶草的续段也会下发type1：先锁定每侧正式动作，不能仅凭技能类型/威力认主动。
            // 换宠、道具、逃跑同样占主动位置；type5不占位。补包中的另一侧仍能正常结算。
            // 属性方程和青蚨共用每侧首动作。另一方先到、同轮后送本方时仍要结算。
            bool resourcePrimary = atk.SkillType is >= 1 and <= 4
                && _resourceActors.Add(atk.OffenseId) && isSkill;
            var caster = Find(mine, atk.OffenseIndex);
            var sk = isSkill ? cat?.Skill(atk.SkillId) : null;
            bool power = sk is { PowerValue: > 0 };
            ushort talent = ResourceTalent(caster);

            // 程序入侵3149：末回合本体+1火力，不是“非机械属性技能”血脉加层。
            // 自动续段常为type5；空通知不算续段，重复回合/同回合追加不能提前完成。
            if (talent == TalentEquation && caster is not null && atk.SkillId == 3149
                && atk.SkillType is 1 or 5 && (resourcePrimary || atk.AttackAffects.Count > 0 || atk.IsMiss || atk.IsHurt))
            {
                var programKey = (mine, caster.Index);
                _program.TryGetValue(programKey, out var chain);
                if (chain.Round != res.Round)
                {
                    // R11/R12 连续主动使用程序会重新开招，不能同时结算上一招的末段。
                    int count = resourcePrimary ? 1 : chain.Count == 1 && chain.Round + 1 == res.Round ? 2 : 0;
                    _program[programKey] = (res.Round, count);
                    if (count == 2)
                    {
                        var equation = Eq(programKey);
                        equation.AddFire();
                        Trace?.Invoke($"blood: program final +1 fire={equation.Fire} mine={mine}");
                    }
                }
            }

            // 析界成微是变化技能，首段也算一次噬元。后三段同样可带 type1 技能头。
            if (talent == TalentShiYuan && caster is not null
                && atk.OffenseIndex == (mine ? field.Mine : field.Rival)
                && atk.DefenseIndex == (mine ? field.Rival : field.Mine)
                && (atk.SkillId == CombatModel.XijieSkill
                    ? isSkill && continuations?.IsConfirmedOpening(atk, attackOrder) == true
                    : power))
                RecordShiYuanUse(mine, atk, res.Round, cat);

            // 属性方程只为本回合的主动技能加层；type1 自动续段与重复结算不能再加。
            if (resourcePrimary && talent == TalentEquation && caster is not null)
            {
                var eq = Eq((mine, caster.Index));
                // 洛克宝典完整公式：力场庇护3147为电系，5回合内上限7，首回合额外+1。
                // 先应用临时上限，再分别结算技能自身与非机械技能血脉的加层。
                if (atk.SkillId == 3147)
                {
                    // 宝典：5回合内上限提升到7，且首回合额外获得1层火力。
                    // 播报/防控口径都以施放回合为起点、下一回合为第1段，此处也按施放+5段到期。
                    eq.FieldUntilRound = res.Round + EquationFieldTurns + 1;
                    eq.AddFire();
                }
                if (sk is not null && sk.Property != AttrChart.Mech)
                    eq.AddFire();
                // 格式化的效果必中，IsMiss 只可能表示威力未命中，仍须压低火力。
                if (eq.Fire >= 4 && (atk.SkillId == 3150
                    || atk.SkillId == 3148 && eq.Attrs.Count >= 4 && !atk.IsMiss))
                {
                    int cap = atk.SkillId == 3150 && eq.Fire > 5 ? 2 : 3;
                    eq.Fire = Math.Min(eq.Entries, cap);
                    Trace?.Invoke($"blood: equation reset skill={atk.SkillId} fire={eq.Fire} entries={eq.Entries} mine={mine}");
                }
            }

            // 鬻财：济寿散蚨（全局首次）→ 对方全体存活各 2 层
            if (resourcePrimary && sk?.Name == "济寿散蚨" && HasAwakenedTalent(caster, TalentYuCai))
            {
                ref bool used = ref (mine ? ref _jiShouMine : ref _jiShouRival);
                if (!used)
                {
                    used = true;
                    foreach (var foe in mine ? _m.RivalSpirits : _m.MySpirits)
                        if (!foe.Died) foe.QingFu = Math.Max(foe.QingFu, 2);
                    Trace?.Invoke($"blood: qingfu x2 to all foes (caster mine={mine})");
                }
            }
            // 鬻财：持有青蚨的一方先手主动出招 +1
            if (resourcePrimary && _resourceActors.Count == 1 && caster is { QingFu: > 0 and < 4 })
                caster.QingFu++;
            // 鬻财：只由主动威力技能回收；主动变化后带出的type1威力续段不满足条件。
            if (resourcePrimary && power && caster is not null && HasAwakenedTalent(caster, TalentYuCai)
                && Find(!mine, atk.DefenseIndex) is { QingFu: >= 4 } victim)
            {
                victim.QingFu = 1;
                var key = (mine, caster.Index);
                _recycles[key] = Math.Min(6, (_recycles.TryGetValue(key, out var n) ? n : 0) + 1);
                Trace?.Invoke($"blood: qingfu recycled from idx={victim.Index} count={_recycles[key]}");
            }

            // 受击：噬元械龙限伤 / 属性方程 1 点固伤 / 充能机甲受击与限伤
            bool shiYuanFloor = false;
            foreach (var af in atk.AttackAffects)
            {
                bool defMine = af.Id == _m.MyUin;
                if (!defMine && af.Id != _m.RivalUin) continue;
                var hurt = Find(defMine, af.Index);
                if (atk.SkillType is 1 or 5 && atk.OffenseId != atk.DefenseId
                    && af.Id == atk.DefenseId && af.Index == atk.DefenseIndex && af.HpVar.HitTimes > 0
                    && HasAwakenedTalent(hurt, TalentShiYuan))
                {
                    // 133107 R20 低血保留1点后回60；150043 R3/R4 同招50%减疗变为回30。
                    int recovered = atk.OtherDetreat == 0 ? 60 : 60 * atk.OtherDetreat / 100;
                    if (shiYuanFloor && recovered > 0 && af.HpVar.HpV == recovered && af.HpVar.HpLeft == 1 + recovered
                        && FreshHit(atk, af))
                        CreditShiYuanLimit(defMine, af.Index);
                    shiYuanFloor = af.HpVar is { HpLeft: 1, HpV: > -ShiYuanLimitDamage and < 0 };
                }
                if (af.HpVar.HpV >= 0) continue;
                int dmg = -af.HpVar.HpV;
                switch (ResourceTalent(hurt))
                {
                    case TalentShiYuan when dmg == ShiYuanLimitDamage && FreshHit(atk, af):
                        CreditShiYuanLimit(defMine, af.Index);
                        break;
                    // 按同轮、同源、同槽及包内出现次数合并重报，不吃掉后包新到的一点伤害。
                    case TalentEquation when dmg == 1 && af.HasHpReceipt() && FreshHit(atk, af):
                    {
                        var eq = Eq((defMine, hurt!.Index));
                        eq.AddFire();
                        break;
                    }
                    case TalentChongNeng:
                    {
                        if (!_chongneng.TryGetValue((defMine, hurt!.Index), out var cn) || !FreshHit(atk, af)) break;
                        int hits = Math.Max(1, (int)af.HpVar.HitTimes);
                        if (cn.Odd) cn.A = Math.Min(8, cn.A + hits);
                        else cn.Receive(dmg);
                        break;
                    }
                }
            }
        }
        // 保存已确认的阵亡回合：下一帧仅有新宠攻击头、缺独立补位通知时也能恢复登场奇偶。
        foreach (bool mine in new[] { true, false })
            foreach (var pet in mine ? _m.MySpirits : _m.RivalSpirits)
                if (pet.Died && pet.MaxHp > 0) _deathRounds.TryAdd((mine, pet.Index), res.Round);
                else _deathRounds.Remove((mine, pet.Index));
        Refresh(cat);
    }

    private void RecordShiYuanUse(bool mine, AttackResInfo action, uint round, CombatCatalog? cat)
    {
        var st = Sy((mine, action.OffenseIndex));
        if (st.LastUseRound == round) return;
        st.LastUseRound = round;
        var target = (Mine: !mine, Index: (int)action.DefenseIndex);
        if (st.Target != target) { st.Target = target; st.Hits = 0; }
        var (main, sub) = AttrsOf(Find(target.Mine, target.Index), cat);
        bool hasNewAttribute = (main > 0 && !st.Plundered.Contains(main))
            || (sub > 0 && !st.Plundered.Contains(sub));
        if (!hasNewAttribute) st.Hits = 0;
        else if (++st.Hits == 3)
        {
            Plunder(st, main, sub);
            st.Hits = 0;
        }
    }

    private void ResetShiYuanHits()
    {
        foreach (var state in _shiyuan.Values) state.Hits = 0;
    }

    // 同轮补包可带回旧受击，按每包内的出现序号取并集，保留同包等值多段。
    private readonly record struct HitKey(uint Owner, byte From, uint Skill, byte Kind, uint Target, byte Slot, HpVar Hp);
    private readonly RoundOccurrences<HitKey> _hits = new();
    private bool FreshHit(AttackResInfo attack, AttackAffect affect)
    {
        var key = new HitKey(attack.OffenseId, attack.OffenseIndex, attack.SkillId, attack.SkillType,
            affect.Id, affect.Index, affect.HpVar);
        return _hits.Fresh(key);
    }

    private void CreditShiYuanLimit(bool mine, int index)
    {
        var state = Sy((mine, index));
        state.LimitBonus = Math.Min(ShiYuanLimitCap, state.LimitBonus + 35);
        Trace?.Invoke($"blood: shiyuan limit hit -> limit bonus {state.LimitBonus}");
    }

    // ---------------- 塞勒姆（咏叹调 118 / 宣叙调 119，按官方血脉说明重做） ----------------
    public const ushort TalentYongTan = 118, TalentXuanXu = 119;
    private const int SalemMaxMelody = 6, SalemMaxSongs = 3;
    private const uint XuanHuaDianShao = 3811;

    /// <summary>旋律 / 歌曲：全局有效 → 按「边 + 血脉」记，不跟着某一只宠（对方血脉未知时两种都算，展示时并列）。</summary>
    private sealed class SalemSt
    {
        public int Melody, Songs, ConfirmedSongs;
        public uint ReceiptRound, ReceiptSkill;
        public int ReceiptSlot, BeforeReceipt;
    }
    private readonly Dictionary<(bool Mine, ushort Talent), SalemSt> _salem = new();
    private sealed record SalemYaoJie(int Index, uint Until, bool NebulaReady = false);
    private readonly Dictionary<bool, SalemYaoJie> _salemYaoJie = new();
    private uint _salemRound;
    private readonly HashSet<uint> _songActors = new();
    private readonly RoundOccurrences<(uint Actor, byte Slot, uint Target, byte To, byte Type, uint Skill,
        byte Weather, byte Turns)> _songBlocks = new();

    /// <summary>回合开始的魅惑变化也必须刷新展示文本。</summary>
    public void RefreshDisplay(CombatCatalog? cat) => Refresh(cat);

    /// <summary>进入下一回合选招时独立推进力场时限，不依赖魅惑是否变化。</summary>
    public bool BeginDecision(uint round, CombatCatalog? cat)
    {
        if (!ExpireEquationFields(round)) return false;
        Refresh(cat);
        return true;
    }

    private bool ExpireEquationFields(uint round)
    {
        bool changed = false;
        foreach (var eq in _equation.Values)
            if (eq.FieldUntilRound > 0 && round >= eq.FieldUntilRound)
            {
                // 力场庇护结束：上限回到5，超出的临时层数一并压回基础上限。
                eq.FieldUntilRound = 0;
                if (eq.Fire > EquationBaseFireCap) eq.Fire = EquationBaseFireCap;
                changed = true;
            }
        return changed;
    }

    // 场上天气 / 环境（照游戏 WeatherUILogic：weather≠0 时换上，剩余 = skillBgFlag；结束回合 = 当时回合 + skillBgFlag）
    private int _wId;
    private uint _wEnd;

    private static bool IsEnv(int id, CombatCatalog? cat) => (cat?.Weather(id)?.Tooltip ?? "").Split('：')[0].EndsWith("环境");

    /// <summary>确认觉醒的血脉直接计算；对方帧未公开血脉时按塞勒姆的两种候选推断。</summary>
    private static ushort[] SalemTalents(SpiritState? sp, bool mine)
    {
        if (sp is null) return Array.Empty<ushort>();
        if (sp.TalentLevel > 0 && sp.TalentId is TalentYongTan or TalentXuanXu) return new[] { sp.TalentId };
        if (!mine && sp.TalentId == 0 && CombatModel.IsSalem(sp)) return new[] { TalentYongTan, TalentXuanXu };
        return Array.Empty<ushort>();
    }

    private SalemSt Sl(bool mine, ushort t) => _salem.TryGetValue((mine, t), out var v) ? v : _salem[(mine, t)] = new SalemSt();

    private static void AddMelody(SalemSt st, int n) => st.Melody = Math.Min(SalemMaxMelody, st.Melody + n);
    private static void AddSong(SalemSt st) => st.Songs = Math.Min(SalemMaxSongs, st.Songs + 1);

    private bool SalemNebulaBeforePower(AttackResInfo atk, uint round, CombatCatalog? cat, bool primarySkill,
        bool mine, int mineOnField, int rivalOnField)
    {
        bool power = cat?.Skill(atk.SkillId) is { PowerValue: > 0 };
        bool ready = false;
        foreach (bool side in new[] { true, false })
        {
            int activeIndex = side ? mineOnField : rivalOnField;
            uint uid = side ? _m.MyUin : _m.RivalUin;
            bool ownAttack = atk.OffenseId == uid;
            bool activeCast = ownAttack && atk.OffenseIndex == activeIndex && primarySkill;
            if (_salemYaoJie.TryGetValue(side, out var current) && current.Index != activeIndex)
                _salemYaoJie.Remove(side);
            if (activeCast && atk.SkillId == 3810 && CombatModel.IsSalem(Find(side, activeIndex)))
                _salemYaoJie[side] = new(activeIndex, round + 6);
            if (!_salemYaoJie.TryGetValue(side, out var guard) || !power) continue;

            if (activeCast && guard.NebulaReady)
            {
                ready = side == mine;
                guard = guard with { NebulaReady = false };
            }
            if (round < guard.Until && !atk.IsMiss && atk.IsHurt && atk.AttackAffects.Any(af =>
                    !af.IsPp && af.HpVar.HpV < 0 && (ownAttack
                        ? atk.OffenseIndex == activeIndex && atk.DefenseId != uid && af.Id == atk.DefenseId
                            && af.Index == atk.DefenseIndex && af.RestrainType is -2 or -3
                        : atk.DefenseId == uid && atk.DefenseIndex == activeIndex && af.Id == uid
                            && af.Index == activeIndex && af.RestrainType is 2 or 3)))
                guard = guard with { NebulaReady = true };
            _salemYaoJie[side] = guard;
        }
        return ready;
    }

    // 双血脉共有的提示性回血对应出招时点。与轮末清场加歌分开核对，不从首数倒推旋律。
    internal (int Before, int After)? SongAtCast(bool mine, ushort talent, int slot, uint round, uint skill)
    {
        if (!_salem.TryGetValue((mine, talent), out var st) || st.ReceiptRound != round
            || st.ReceiptSkill != skill || st.ReceiptSlot != slot) return null;
        return (st.BeforeReceipt, st.ConfirmedSongs);
    }

    // 1218/224756 R17 流云的 2 点吸取不能当歌，R25 本体回复后另有独立的 1 点。
    private void ConfirmSongReceipt(AttackResInfo atk)
    {
        if (!atk.IsHurt || atk.IsMiss || atk.SkillId is not (3810 or 3811 or 3814)) return;
        bool mine = atk.OffenseId == _m.MyUin;
        var caster = Find(mine, atk.OffenseIndex);
        if (caster is not { Id: 3362, TalentLevel: > 0, TalentId: TalentYongTan or TalentXuanXu, MaxHp: > 0 }) return;
        HpVar? tail = null;
        for (int n = atk.AttackAffects.Count - 1; n >= 0; --n)
        {
            var f = atk.AttackAffects[n];
            if (f.HasAllHp && f.Id == atk.OffenseId) return;
            if (!f.HasHpReceipt()) continue;
            if (f.Id != atk.OffenseId || f.Index != atk.OffenseIndex)
            {
                if (tail is null) return;
                continue;
            }
            if (f.IsPp || f.HpVar.HitTimes != 1) return;
            if (tail is null)
            {
                tail = f.HpVar;
                if (tail.HpV is < 1 or > SalemMaxSongs || tail.HpLeft >= caster.MaxHp) return;
                continue;
            }
            if (f.HpVar.HpV >= 40 && f.HpVar.HpLeft > 0 && f.HpVar.HpLeft + tail.HpV == tail.HpLeft)
            {
                var st = Sl(mine, caster.TalentId);
                // 191004 R32 独立提示 1，不能用推演的 2 覆盖。全局首数不会低于此前实收。
                st.ReceiptRound = _salemRound;
                st.ReceiptSkill = atk.SkillId;
                st.ReceiptSlot = atk.OffenseIndex;
                st.BeforeReceipt = st.Songs;
                if (tail.HpV >= st.ConfirmedSongs)
                    st.ConfirmedSongs = st.Songs = tail.HpV;
            }
            return;
        }
    }

    private void SalemBlock(AttackResInfo atk, uint round, CombatCatalog? cat, bool primarySkill,
        int mineOnField, int rivalOnField)
    {
        // 原版回合开始时，天气剩余 = 结束回合 - 当前回合；21 是无天气环境的锁定状态。
        bool active = _wId is not (0 or 21 or 100) && round < _wEnd;
        bool weatherNow = active && !IsEnv(_wId, cat);
        bool envNow = active && IsEnv(_wId, cat);
        bool locked = atk.Weather == 21;
        bool cleared = atk.Weather == 100 || atk.SkillBgFlag == 0;
        bool mine = atk.OffenseId == _m.MyUin;
        bool nebulaReady = SalemNebulaBeforePower(atk, round, cat, primarySkill, mine, mineOnField, rivalOnField);
        // 211703 R59：瑶阶带出的星云和流云的冰雹连续落地，攻击块只留下冰雹。
        bool nebulaThenHail = nebulaReady && atk is { SkillId: 3812, Weather: 3, SkillBgFlag: 4 };
        int replacements = nebulaThenHail ? 1 + (weatherNow && _wId != 20 ? 1 : 0)
            : weatherNow && atk.Weather != 0 && !locked && !cleared && atk.Weather != _wId ? 1 : 0;
        bool ownReplacement = primarySkill && replacements > 0 && atk.OffenseIndex == (mine ? mineOnField : rivalOnField);
        if (primarySkill)
        {
            var caster = Find(mine, atk.OffenseIndex);
            var sk = cat?.Skill(atk.SkillId);
            bool change = sk is not null && sk.PowerValue <= 0;
            // 095033 R4/R9：瑶阶带出的星云和先手流云的冰雹都在威力伤害前生效。
            bool startsWeatherBeforePower = atk is { Weather: 20, SkillBgFlag: 4 } && sk is { PowerValue: > 0 }
                || atk is { SkillId: 3812, Weather: 3, SkillBgFlag: 4 };
            bool xuanHua = atk.SkillId == XuanHuaDianShao && !atk.IsMiss;
            var target = xuanHua && atk.DefenseId == (mine ? _m.RivalUin : _m.MyUin)
                ? Find(!mine, atk.DefenseIndex) : null;
            bool releasedCharm = false;
            foreach (var t in SalemTalents(caster, mine))
            {
                var st = Sl(mine, t);
                if (xuanHua)
                {
                    // 185501 R3：本体先解魅惑唱首歌，然后宣叙才能再把旋律换成第二首。
                    if (st.Songs == 0 && target is { Charmed: true })
                    {
                        AddSong(st);
                        releasedCharm = true;
                    }
                    if (st.Songs > 0) AddMelody(st, 1);
                }
                if (t == TalentYongTan && ownReplacement) AddMelody(st, replacements);
                int need = t == TalentYongTan ? 3 : 5;
                // 180556 R3：宣叙调主动由4补到5，当招已置速度1并回1点血脉精力。
                int available = st.Melody;
                if (t == TalentXuanXu && !weatherNow && !startsWeatherBeforePower)
                    available += !envNow && change ? 2 : 1;
                // 璇花同招叠加的旋律先封顶再兑换：实收增疗105%，对应换完留下1段。
                if (xuanHua) available = Math.Min(SalemMaxMelody, available);
                if (available >= need && st.Songs < SalemMaxSongs)
                {
                    available -= need;
                    AddSong(st);
                    Trace?.Invoke($"blood: salem({t}) melody->song songs={st.Songs} mine={mine}");
                }
                st.Melody = Math.Min(SalemMaxMelody, available);
            }
            if (releasedCharm && target is not null) _m.ReleaseCharm(mine, atk.OffenseIndex, target, round);
        }

        // ② 天气 / 环境变化（谁放的都算，塞勒姆在场才收）。自然到期只结束场地状态。
        if (atk.Weather == 0) return;
        // 21 也用于暂时屏蔽或锁定续期。221259 R3/R7：暮云伺隙 21/3 会清除星云再锁定。
        // 213405 R7/R10：青霄丹霞在恐惧被免疫时清冰雹/星云并锁场，次回合提示回血分别为 1、2。
        // 亡灵续曲的阵亡清场可合并在借尸还魂或敌方击杀块中。只认对应宠物实际阵亡且锁两轮。
        bool deathLock = locked && atk.SkillBgFlag == 2 && atk.SkillId is 1284 or 3813 &&
            atk.AttackAffects.Any(af => !af.IsPp && af.HpVar is { HitTimes: > 0, HpV: < 0, HpLeft: 0 }
                && (atk.SkillId == 1284 ? af.Id == atk.OffenseId && af.Index == atk.OffenseIndex
                    : af.Id == atk.DefenseId && af.Index == atk.DefenseIndex));
        bool clearsWithLock = locked && (atk.SkillId == 3676 || deathLock ||
            atk is { SkillId: 3969, SkillBgFlag: 4 } ||
            weatherNow && atk is { SkillId: 3679 or 2333, SkillBgFlag: 3 }
                or { SkillId: 2667, SkillBgFlag: 2 } or { SkillId: 2798, SkillBgFlag: >= 1 and <= 3 }
            || ClearsEnvironmentWithLock(atk.SkillId));
        bool clearedEarly = active && (cleared || clearsWithLock);
        foreach (bool side in new[] { true, false })
        {
            var sp = Find(side, side ? mineOnField : rivalOnField);
            foreach (var t in SalemTalents(sp, side))
            {
                var st = Sl(side, t);
                if (t == TalentYongTan)
                {
                    if (clearedEarly && weatherNow) AddSong(st);                 // 天气提前被清除 → 直接 1 首歌曲
                    else if (replacements > 0 && !(ownReplacement && side == mine)) AddMelody(st, replacements);
                }
                else if (clearedEarly && envNow) AddSong(st);                     // 宣叙调：环境提前被清除 → 1 首歌曲
            }
        }
        if (cleared) { _wId = 0; _wEnd = 0; }
        else { _wId = atk.Weather; _wEnd = round + atk.SkillBgFlag; }
    }

    // 仅收录技能文本明确清除环境后锁定的招式；单纯屏蔽环境也会回 21。
    private static bool ClearsEnvironmentWithLock(uint skill) => skill is
        1834 or 1844 or 1890 or 1945 or 2047 or 2333 or 2667 or 2722 or 2798 or
        3162 or 3296 or 3583 or 3639 or 3679 or 3765 or 3773;

    private string SalemTip(bool mine, SpiritState sp, ushort[] talents, CombatCatalog? cat)
    {
        var sb = new StringBuilder();
        foreach (var t in talents)
        {
            var st = _salem.TryGetValue((mine, t), out var v) ? v : new SalemSt();
            int need = t == TalentYongTan ? 3 : 5;
            if (talents.Length > 1) sb.Append("【若是").Append(t == TalentYongTan ? "咏叹调" : "宣叙调").Append("】");
            else sb.Append(t == TalentYongTan ? "咏叹调" : "宣叙调").Append("（塞勒姆血脉，推断）");
            sb.Append('\n');
            sb.Append("歌曲 ").Append(st.Songs).Append('/').Append(SalemMaxSongs);
            if (st.Songs > 0)
                sb.Append("：威力技能 ×").Append((0.5 + 0.5 * st.Songs).ToString("0.#")).Append("，每次出招回复 ").Append(st.Songs).Append(" 精力");
            sb.Append('\n');
            sb.Append("旋律 ").Append(st.Melody).Append('/').Append(SalemMaxMelody).Append("（出招时满 ").Append(need).Append(" 段转 1 首歌曲，速度等级置 1）\n");
            sb.Append(t == TalentYongTan
                ? "得旋律：天气被替换；得歌曲：天气提前被清除\n独有：双方克制伤害 -25%；星云天气下可克制神系\n"
                : "得旋律：场上不是天气时出招（无天气无环境用变化技能再 +1）；得歌曲：环境提前被清除\n独有：任意环境下威力伤害 +25%\n");
        }
        sb.Append("天气或环境自然到期本身不增加歌曲或旋律\n");
        sb.Append("璇花点韶：尚未唱歌且目标已魅惑时，解除魅惑、唱 1 首并回复全技能 2 PP；唱过歌（含本次）时获得 1 段旋律\n");
        if (_m.State.CharmTurns > 0 && Find(_m.State.CharmTargetMine, _m.State.CharmTargetIndex) is { } foe && !foe.Charmed)
            sb.Append("魅惑进度：").Append(cat?.Spirit(foe.Id)?.Name ?? "#" + foe.Id).Append(" 已连续在场 ").Append(_m.State.CharmTurns).Append("/3");
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>被魅惑那只的悬停：效果取决于对面塞勒姆的血脉。</summary>
    public string CharmTip(bool charmedMine)
    {
        bool sourceMine = !charmedMine;
        var salem = (sourceMine ? _m.MySpirits : _m.RivalSpirits).FirstOrDefault(x => SalemTalents(x, sourceMine).Length > 0);
        var ts = SalemTalents(salem, sourceMine);
        string a = "塞勒姆在场时，回复后的精力不超过最大精力的 85%（咏叹调）";
        string b = "无法对塞勒姆造成克制（宣叙调）";
        string name = "魅惑（塞勒姆在场 3 回合后本局永久）";
        return ts.Length == 1 ? name + "\n" + (ts[0] == TalentYongTan ? a : b) : name;
    }

    // ---------------- 计算 ----------------

    private ShiYuan Sy((bool, int) k) => _shiyuan.TryGetValue(k, out var v) ? v : _shiyuan[k] = new ShiYuan();
    private Equation Eq((bool, int) k) => _equation.TryGetValue(k, out var v) ? v : _equation[k] = new Equation();

    private void Plunder(ShiYuan st, int main, int sub)
    {
        foreach (var attr in new[] { main, sub })
        {
            if (attr == 0 || st.Plundered.Contains(attr)) continue;   // 每种属性只能掠夺一次
            st.Plundered.Add(attr);
            int add = 20;
            if (attr != AttrChart.Mech && !AttrChart.IsGod(attr))   // 机械 / 神系：只有基础 20
                foreach (var d in AttrChart.Restrains(attr))
                    if (st.Covered.Add(d)) add += 5;                  // 同一种被克制属性只算一次
            st.PlunderBonus = Math.Min(ShiYuanPlunderCap, st.PlunderBonus + add);
            Trace?.Invoke($"blood: shiyuan plunder {AttrChart.Name(attr)} +{add} -> {st.PlunderBonus}");
        }
    }

    private static bool? CarriesWall(SpiritState sp)
    {
        // 1571 黑炎铁壁。已知编号不依赖图鉴是否加载，空槽不能证明未带。
        if (sp.SkillIds.Contains((ushort)1571)) return true;
        return sp.SkillIds.All(id => id > 0) ? false : null;
    }

    /// <summary>
    /// 能源倾泻对 <paramref name="foe"/> 的修正（说明图）：合并后的克制关系里有对手主属性 +1、有副属性 +1；
    /// 对手主属性抵抗机械 -1、副属性抵抗机械 -1。结果 2 双重克制 / 1 克制 / 0 不克制不抵抗 / -1 抵抗 / -2 强力抵抗。
    /// </summary>
    public static int EquationScore(IReadOnlyCollection<int> acquired, int foeMain, int foeSub)
    {
        bool Hit(int d) => d != 0 && (AttrChart.Of(AttrChart.Mech, d) == 1 || acquired.Any(a => AttrChart.Of(a, d) == 1));
        int score = 0;
        if (Hit(foeMain)) score++;
        if (Hit(foeSub)) score++;
        if (foeMain != 0 && AttrChart.Of(AttrChart.Mech, foeMain) == -1) score--;
        if (foeSub != 0 && AttrChart.Of(AttrChart.Mech, foeSub) == -1) score--;
        return score;
    }

    public static string ScoreText(int score) => score switch
    {
        >= 2 => "双重克制(+2)",
        1 => "克制(+1)",
        0 => "不克制不抵抗(0)",
        -1 => "抵抗(-1)",
        _ => "强力抵抗(-2)",
    };

    private static string AttrText(int main, int sub) =>
        main == 0 ? "未知属性" : sub == 0 ? AttrChart.Name(main) : AttrChart.Name(main) + "/" + AttrChart.Name(sub);

    /// <summary>把推断结果写到每只宠的展示字段上（状态层只这一处写）。</summary>
    private void Refresh(CombatCatalog? cat)
    {
        foreach (bool mine in new[] { true, false })
        {
            var foe = Active(!mine);
            var (foeMain, foeSub) = AttrsOf(foe, cat);
            foreach (var sp in mine ? _m.MySpirits : _m.RivalSpirits)
            {
                sp.BloodKey = "";
                sp.BloodCount = -1;
                sp.BloodTip = "";
                sp.BloodSummary = null;
                sp.PowerBonus = 0;
                sp.EquationNote = "";
                sp.CharmNote = sp.Charmed ? CharmTip(mine) : "";
                var salemTs = SalemTalents(sp, mine);
                if (salemTs.Length > 0)
                {
                    // 两种血脉继续各自计算，血脉未公开时不投影任一方的数值。
                    if (salemTs.Length != 1)
                    {
                        sp.Chorus = sp.Melody = -1;
                        continue;
                    }
                    var known = _salem.TryGetValue((mine, salemTs[0]), out var v) ? v : new SalemSt();
                    sp.Chorus = known.Songs;
                    sp.Melody = known.Melody;
                    sp.BloodKey = "salem";
                    sp.BloodCount = known.Songs;
                    sp.BloodTip = SalemTip(mine, sp, salemTs, cat);
                    continue;
                }
                var key = (mine, sp.Index);
                switch (ResourceTalent(sp))
                {
                    case TalentShiYuan:
                    {
                        var st = _shiyuan.TryGetValue(key, out var v) ? v : null;
                        int bonus = (st?.PlunderBonus ?? 0) + (st?.LimitBonus ?? 0);
                        sp.BloodKey = "shiyuan";
                        sp.PowerBonus = bonus;
                        sp.BloodCount = bonus;
                        string attributes = st is { Plundered.Count: > 0 }
                            ? string.Join("、", st.Plundered.Select(AttrChart.Name).Where(name => name.Length > 0)) : "";
                        string attributeText = attributes.Length > 0
                            ? $"属性[{attributes.Replace("恶魔", "恶魇", StringComparison.Ordinal)}]" : "属性×";
                        sp.BloodSummary = $"增威{bonus}点·{attributeText}·噬元{st?.Hits ?? 0}/3";
                        var sb = new StringBuilder("噬元械龙：技能威力 +").Append(bonus).Append("（推断）\n");
                        sb.Append("掠夺 ").Append(st?.PlunderBonus ?? 0).Append('/').Append(ShiYuanPlunderCap).Append("：")
                          .Append(attributes.Length > 0 ? attributes : "还没有").Append('\n');
                        if (st is { Hits: > 0 } && Find(st.Target.Mine, st.Target.Index) is { } t)
                            sb.Append("对当前目标（").Append(cat?.Spirit(t.Id)?.Name ?? "#" + t.Id).Append("）已打 ").Append(st.Hits).Append("/3\n");
                        sb.Append("限伤（单段 350）加成 ").Append(st?.LimitBonus ?? 0).Append('/').Append(ShiYuanLimitCap);
                        sp.BloodTip = sb.ToString();
                        break;
                    }
                    case TalentEquation:
                    {
                        var eq = _equation.TryGetValue(key, out var v) ? v : new Equation();
                        sp.BloodKey = "equation";
                        sp.BloodCount = eq.Fire;
                        var sb = new StringBuilder("属性方程：火力 ").Append(eq.Fire).Append("（推断）\n")
                            .Append("当前增长上限 ").Append(eq.FireCap)
                            .Append(eq.FieldUntilRound > 0 ? "（力场庇护）\n" : "\n");
                        sb.Append("能源倾泻已获取：").Append(eq.Attrs.Count > 0 ? string.Join("、", eq.Attrs.Select(AttrChart.Name)) : "无（只有机械系）").Append('\n');
                        if (foe is not null && foeMain != 0)
                        {
                            int score = EquationScore(eq.Attrs, foeMain, foeSub);
                            sp.EquationNote = "能源倾泻 对 " + (cat?.Spirit(foe.Id)?.Name ?? "#" + foe.Id) + "（" + AttrText(foeMain, foeSub) + "）：" + ScoreText(score);
                            sb.Append(sp.EquationNote);
                        }
                        sp.BloodTip = sb.ToString().TrimEnd('\n');
                        break;
                    }
                    case TalentChongNeng:
                    {
                        if (!_chongneng.TryGetValue(key, out var cn)) break;   // 不在场（换下重置）
                        bool? wall = CarriesWall(sp);
                        sp.BloodKey = "chongneng";
                        if (cn.Odd)
                        {
                            sp.BloodCount = cn.A;
                            sp.BloodTip = $"充能机甲（奇数回合登场）：已受击 {cn.A}/8";
                            if (wall is bool fixedReduction)
                                sp.BloodTip += fixedReduction
                                    ? $"\n每段伤害减少 {Math.Max(0, 75 - 15 * cn.A)} 点（推断）"
                                    : $"\n每段伤害减少 {Math.Max(20, 60 - 10 * cn.A)}%（推断）";
                        }
                        else
                        {
                            sp.BloodCount = wall switch
                            {
                                true => cn.WithWall, false => cn.WithoutWall,
                                null => cn.WithWall == cn.WithoutWall ? cn.WithWall : -1
                            };
                            sp.BloodTip = "充能机甲（偶数回合登场）";
                            if (sp.BloodCount >= 0) sp.BloodTip += $"：已限伤 {sp.BloodCount}/3";
                            if (wall is bool carries)
                                sp.BloodTip += $"\n每段伤害不超过 {(carries ? 120 : 90) * (sp.BloodCount + 1)}（推断）";
                        }
                        // 只在四格配招均已知且全为威力类时确认；未公开/未收全的技能不能当成“不带变化”。
                        if (HasAwakenedTalent(sp, TalentChongNeng) && sp.SkillIds.Length == 4
                            && sp.SkillIds.All(id => id != 0 && cat?.Skill(id)?.DamageType is 1 or 2))
                            sp.BloodTip += "\n永久免控：未携带变化类技能（换下失效）。";
                        break;
                    }
                    case TalentYuCai when HasAwakenedTalent(sp, TalentYuCai):
                    {
                        int n = _recycles.TryGetValue(key, out var r) ? r : 0;
                        sp.BloodKey = "qingfu";
                        sp.BloodCount = n;
                        sp.BloodTip = $"鬻财：已回收青蚨 {n}/6 次（推断）\n" +
                                      $"护盾每次 +20% 最大精力（总上限 300）；速度强化置为 -{Math.Min(6, n)}\n" +
                                      $"物攻视为 +{Math.Min(6, n) * 10}% 最大精力";
                        break;
                    }
                }
            }
        }
    }
}

