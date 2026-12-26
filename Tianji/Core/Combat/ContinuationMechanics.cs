using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>全库已审连续技能的实际头轮次。只给收到的动作装饰编号，不推演触发条件或补造结算。</summary>
public sealed class ContinuationMechanics(CombatModel model)
{
    internal const uint Requiem = 2797;
    internal const uint IceAndSnow = 614;
    private const uint SpringWater = 3263;
    private const uint FlyingCloud = 2733;
    private const uint LuckyDivination = 3871;
    private const uint SnowHeart = 2385;
    private const uint RainSway = 1960;
    private const uint Sandstorm = 195;
    private const uint BudBarrier = 1818;
    private const uint GrassGuard = 1878;
    private const uint HeavenAndEarth = 1808;
    private const uint FarCloud = 2856;
    private const uint FoxBell = 2997;
    private const uint StarShift = 3676;
    private const uint DragonSlayer = 3038;
    private const uint FrostRainbow = 2045;
    private const uint StoneChime = 1840;
    private const uint Maze = 3700;
    private readonly record struct Pet(uint Uin,byte Index);
    private sealed record Cycle(uint Start,uint Last,int Phase,int DisplayPhase=1,bool Uncertain=false,bool Ended=false,
        int? QiYunLength=null,bool ShieldedRainbow=false,bool ProvisionalOpening=false,bool EmptyFollowupHasOrigin=false,
        Pet? ScorchTarget=null, bool ScorchDeletesPp=false, int? UnmeasuredEarthPp=null);
    private readonly record struct Readout(int Phase,bool Carry,bool Unknown,bool End=false,bool Suppress=false,
        bool SongSpeedSnapshot=false, int? ObservedDamageWithoutOrigin=null);
    private readonly Dictionary<(Pet,uint),Cycle> _cycles=new();
    // 实收的首招打空，但宝典未说明能否继续。只有相邻轮的独立出招凭证才能认回这次起手。
    private readonly Dictionary<(Pet,uint),uint> _missedOpenings = new();
    private sealed record PartialCast(Cycle Prior, (string Signature, int Occurrence) Receipt, AttackResInfo Head);
    private readonly Dictionary<(Pet Owner, uint Skill), PartialCast> _partialCasts = new();
    private readonly HashSet<Pet> _earnedExtraTurn = new(); // 不辨自清，本次在场已取得额外回合。
    private (Pet Owner, uint Skill)? _receivedChoice;
    private readonly Dictionary<(Pet,uint),(uint Last, uint Previous)> _lastExecution = new();
    private readonly Dictionary<(Pet,uint),(uint Start, uint Last)> _controlOrigins = new();
    private readonly Dictionary<Pet, uint> _springWaterStarts = new();
    private readonly Dictionary<Pet, uint> _entryRounds = new();
    private readonly Dictionary<uint,byte> _field=new();
    private readonly Dictionary<Pet,int> _hp=new();
    private readonly Dictionary<Pet,byte[]> _pps=new();
    private readonly Dictionary<uint,(Pet Pet,uint Skill,byte Type)> _actors=new();
    private readonly Dictionary<uint,(Pet Pet,uint Skill,byte Type)> _previousActors=new();
    private readonly HashSet<(uint Uin,byte From,uint To)> _swaps=new();
    private readonly Dictionary<(int,Pet,uint),Readout> _readouts=new();
    private readonly Dictionary<(string,int),Readout> _confirmedReadouts=new();
    private readonly HashSet<(string,int)> _appliedEffects=new();
    private readonly HashSet<int> _repeatedSongSpeedOrders = new();
    private readonly Dictionary<(uint Uin,byte Index,uint Skill),int> _typeOneCounts=new();
    private readonly HashSet<AttackResInfo> _knownTimedContinuations=new();
    private readonly HashSet<AttackResInfo> _knownEmptyStarts = new();
    private readonly HashSet<AttackResInfo> _soleRecasts = new();
    private readonly Dictionary<Pet, (uint Round, int Slot, byte[] Pp)> _earthBeforeKnockout = new();
    private readonly List<ContinuationEffectNotice> _effectNotices = new();
    private bool _hasRoundResult;
    private int _confusionBlockedSlot;
    internal ControlledContinuationEvidence ControlEvidence { get; } = new(model);
    // 191353 R9：致论精微已经确认迫使同一宠重新使用续曲，四回合从这次重新计起。
    internal void ConfirmInducedRequiem(uint round, uint owner, byte slot)
    {
        var pet = new Pet(owner, slot);
        var key = (pet, Requiem);
        if (round == _round && _field.GetValueOrDefault(owner) == slot && _hp.GetValueOrDefault(pet) > 0
            && _lastExecution.GetValueOrDefault(key).Last == round)
            _cycles[key] = new(round, round, 1);
    }
    private ContinuationCutoff? _cutoff;
    private CombatCatalog? _catalog;
    private uint _round;
    private bool Known(uint uid)=>uid!=0&&(uid==model.MyUin||uid==model.RivalUin);
    private SpiritState? Find(Pet p)=>!Known(p.Uin)?null:BattleState.Find(p.Uin==model.MyUin?model.MySpirits:model.RivalSpirits,p.Index);
    private bool Executed(AttackResInfo a)=>a.IsMiss||a.AttackAffects.Any(f=>f.HasHpReceipt()
        ||f.HasAllHp && (a.SkillId!=2683 || a.SkillType!=5 || TeamHpChanged(f, lossOnly:true))
        ||f.BuffVars.Count>0||f.ImmunityVars.Count>0||f.ProVars!=new SpiritProps(0,0,0,0,0,0,0,0));

    private bool TeamHpChanged(AttackAffect affect, bool lossOnly = false)
    {
        // 223310 R40：羲庭伏波的 type5 只同步上轮已经落地的全队精力。
        for (int i = 0; i < affect.AllSpiritsHp.Count; i++)
            if (_hp.TryGetValue(new(affect.Id, (byte)(i + 1)), out var before)
                && (lossOnly ? affect.AllSpiritsHp[i] < before : affect.AllSpiritsHp[i] != before))
                return true;
        return false;
    }

    private bool PpChanged(AttackResInfo action, Pet target, bool decrease)
    {
        if (!_pps.TryGetValue(target, out var before)) return false;
        foreach (var effect in action.AttackAffects)
        {
            if (!effect.IsPp || effect.Id != target.Uin || effect.Index != target.Index) continue;
            for (int i = 0; i < Math.Min(before.Length, effect.PpVar.Length); i++)
                if (decrease ? effect.PpVar[i] < before[i] : effect.PpVar[i] > before[i]) return true;
        }
        return false;
    }

    private bool SelectedPpEffect(AttackResInfo action) => action.SkillId == 2106
        && CombatModel.IsPpOnlySupplement(action)
        && (PpChanged(action, new(action.DefenseId, action.DefenseIndex), decrease: true)
            || PpChanged(action, new(action.OffenseId, action.OffenseIndex), decrease: false)
            // 200443 R6：觉醒灼霞首段只实扣本格，下一块旧云涛又返还该格。
            || action is { IsHurt: true, IsMiss: false } && Spent(action));

    private bool IsTorrentPpOpening(AttackResInfo action)
    {
        if (action is not { SkillId: PandoraTorrentMechanics.Skill, SkillType: 1, IsMiss: false }
            || !CombatModel.IsPpOnlySupplement(action)) return false;
        // 200608 R17–19：低血目标实扣 PP，潘多拉耗本招 PP 并回复其他槽；后续段没有这组删返效果。
        var source = new Pet(action.OffenseId, action.OffenseIndex);
        var target = new Pet(action.DefenseId, action.DefenseIndex);
        int hp = _hp.GetValueOrDefault(target);
        return source.Uin != target.Uin && _field.GetValueOrDefault(target.Uin) == target.Index
            && Find(target) is { MaxHp: > 0 } pet && hp > 0 && hp * 2 <= pet.MaxHp
            && Spent(action) && PpChanged(action, target, decrease: true) && PpChanged(action, source, decrease: false);
    }

    private static bool IsDawnPpOpening(AttackResInfo a) => a is
        { SkillId: 2106, SkillType: 1, IsHurt: true, Weather: 22 }
        && (a.SkillBgFlag == 6 || a.SkillBgFlag == 3 && a.AttackAffects.Any(f =>
            f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.IsPp && f.PpVar.Length == 4))
        && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.IsPp && f.PpVar.Length == 4);
    // 纯白重置已为0的强化时仍有双方效果回执，数值增量可以全为0。
    // salem-guard-ko R3/5/6：双方锁强255及双方非PP回执；孤立状态快照/空头不够证明主动。
    private static bool PureResetReceipt(AttackResInfo a)=>a.SkillType==1&&a.SkillId==1581
        &&a.MyIntensify==255&&a.OtherIntensify==255
        &&a.AttackAffects.Any(f=>!f.IsPp&&f.Id==a.OffenseId&&f.Index==a.OffenseIndex)
        &&a.AttackAffects.Any(f=>!f.IsPp&&f.Id==a.DefenseId&&f.Index==a.DefenseIndex);
    // 编号只描述已经收到的段，不延长防控/减疗/回血等各自的窗口。
    // 无动画中间轮、药剂仍消耗的自然窗口在全库资料表中显式保留。
    private static bool Counted(ContinuationDefinition definition)=>definition.Clock is
        ContinuationClock.ObservedExecutions or ContinuationClock.ControlPause or ContinuationClock.SuccessfulHits;
    private bool Expired(Cycle cycle,ContinuationDefinition definition)=>Expired(cycle,definition,_round);
    private static bool Expired(Cycle cycle,ContinuationDefinition definition,uint round)=>cycle.Ended&&cycle.Last<round
        || (cycle.QiYunLength is int length ? round >= cycle.Start + length
            : definition.MaximumLength>0&&(Counted(definition)?cycle.Phase>=definition.MaximumLength&&cycle.Last<round
            :round-cycle.Start>=definition.MaximumLength));
    private bool AcceptedAction(AttackResInfo a)=>a.SkillType==1&&a.OffenseId==model.MyUin
        &&model.ContinuationActions.Matches(_round,a.OffenseIndex,a.SkillId)
        // 两个同名type1无法仅凭一份ack区分新旧；type5旧段不会抢主动凭证。
        &&_typeOneCounts.GetValueOrDefault((a.OffenseId,a.OffenseIndex,a.SkillId))==1;
    // 回执必须与唯一的实际技能头配对。122843 R1/R2均已扣PP，湮沦首段可完全没有明细。
    private bool ConfirmedExecution(AttackResInfo a)=>_knownEmptyStarts.Contains(a)||IsDawnPpOpening(a)
        ||IsTorrentPpOpening(a)
        || a.SkillId == CraneResonanceMechanics.Wave && DistinctStartReceipt(a)
        || TimedEffectBroadcastPolicy.IsFireDanceWeatherOpening(a)
        ||AcceptedAction(a)&&(Executed(a)
        // 182225 R12/R15：已确认使用湮沦，本段只有 PP 回执；下一轮仍从第 2 段继续。
        ||a.SkillId==PandoraTorrentMechanics.Skill&&!a.IsMiss&&(a.AttackAffects.Count==0
            ||a.IsHurt&&CombatModel.IsPpOnlySupplement(a)&&a.AttackAffects.Any(f=>
                f.Id==a.OffenseId&&f.Index==a.OffenseIndex&&f.PpVar.Length==4))
        ||a.SkillId is SnowHeart or TimedTargetMechanics.FireDanceWaltz or StoneChime && HasEmptyExecutionHead(a)
        // 双筒实录 R58：瞬间萌化已收选招回执，空头仍占主动，随后柠檬是原连段。
        ||a.SkillId==1426&&a.AttackAffects.Count==0&&!a.IsMiss
        // 145851 R14：有成功选招的灼霞，本次实际效果可只剩删返PP。
        ||SelectedPpEffect(a)
        ||TimedEffectBroadcastPolicy.HasPhoenixWeatherOpening(a)
        ||ContinuationKnowledge.BySkill.GetValueOrDefault(a.SkillId)?.EmptyStart==true);
    private bool StartReceipt(AttackResInfo a)=>AcceptedAction(a)||_soleRecasts.Contains(a)||IsTorrentPpOpening(a)
        ||DistinctStartReceipt(a)||CloudOpening(a)||StarHarmonyOpening(a)||FrostRestart(a, _round)
        || a.SkillId is 2106 or DawnGuardMechanics.Cloud && _knownEmptyStarts.Contains(a)
        || HasSandstormOpening(a) || IsEmptyOpeningSkill(a.SkillId) && _knownEmptyStarts.Contains(a);
    private static bool IsEmptyOpeningSkill(uint skill) => skill is PandoraTorrentMechanics.Skill or FlyingCloud or LuckyDivination or DragonSlayer;

    private static bool HasEmptyExecutionHead(AttackResInfo action) => action is
        { SkillType: 1, IsHurt: true, IsMiss: false, AttackAffects.Count: 0 };

    private bool OtherReceivedChoice(AttackResInfo action) => _receivedChoice is { } choice
        && choice.Owner.Uin == action.OffenseId && choice.Owner.Index == action.OffenseIndex
        && model.ContinuationActions.Matches(_round, choice.Owner.Index, choice.Skill) && choice.Skill != action.SkillId;

    private bool ChoiceExecuted(AttackResInfo head)
    {
        if (!AcceptedAction(head)) return false;
        if (ConfirmedExecution(head))
        {
            // 孤立的全队精力同步可以重发上一招的结果；只有数值真的改变才证明本招出手。
            return head.IsMiss || head.AttackAffects.Count == 0 || head.AttackAffects.Any(e => !e.HasAllHp
                || e.HpVar.HitTimes > 0 || e.BuffVars.Count > 0 || e.ImmunityVars.Count > 0
                || e.ProVars != new SpiritProps(0,0,0,0,0,0,0,0) || TeamHpChanged(e));
        }
        // 102129 R43：破云穿空的正式回执只有对方四槽PP。其他纯PP头要求能看到真实下降。
        var target = new Pet(head.DefenseId, head.DefenseIndex);
        return head.IsHurt && Known(target.Uin) && target.Uin != head.OffenseId
            && head.AttackAffects.Any(e => e.IsPp && e.PpVar.Length == 4 && e.Id == target.Uin && e.Index == target.Index)
            && (head.SkillId == 1841 || PpChanged(head, target, decrease:true));
    }

    private static bool MazeOpening(AttackResInfo action)
    {
        if (action.AttackAffects.FirstOrDefault() is not { IsPp: true } refund
            || refund.Id != action.OffenseId || refund.Index != action.OffenseIndex) return false;
        var hits = action.AttackAffects.Where(e => e.Id == action.DefenseId && e.Index == action.DefenseIndex
            && e.HpVar is { HitTimes: > 0, HpV: < 0 }).Take(2).ToArray();
        // 首段先返 PP，再有独立固伤和威力伤害。184324 R50 的实收为80、150，不能用基础固伤除25反推。
        return hits.Length == 2 && hits[0].HpVar.HitTimes == 1 && hits[0].RestrainType == 0;
    }

    private bool FrostRestart(AttackResInfo action, uint round)
    {
        // 221233 R28：上一轮已出第2段。这次两下均只作用在场上对手，第一下后对手还活着。
        // 第3段必有队伍强化/治疗或波及；这两下只能属于前两段，不能接成旧第3段。
        if (action is not { SkillId: FrostRainbow, SkillType: 1, IsHurt: true, IsMiss: false }
            || _cycles.GetValueOrDefault((new(action.OffenseId, action.OffenseIndex), FrostRainbow))
                is not { Phase: 2, Uncertain: false, Ended: false } cycle || cycle.Last + 1 != round
            || action.AttackAffects is not [var first, var last]) return false;
        return first.Id == action.DefenseId && first.Index == action.DefenseIndex
            && last.Id == first.Id && last.Index == first.Index && !first.IsPp && !last.IsPp
            && !first.HasAllHp && !last.HasAllHp && first.RestrainType == 0
            && (last.RestrainType != 0 || last.HpVar.HpLeft > 0 && first.HpVar.HpV >= -100)
            && first.HpVar is { HitTimes: 1, HpV: < 0, HpLeft: > 0 }
            && last.HpVar is { HitTimes: 1, HpV: < 0 } && last.HpVar.HpLeft < first.HpVar.HpLeft;
    }

    private static bool FrostFinal(AttackResInfo action) => action is
        { SkillId: FrostRainbow, SkillType: 1, IsMiss: false, IsHurt: true }
        && action.AttackAffects.Any(e => e.Id == action.OffenseId && e.Index == action.OffenseIndex
            && e.HpVar is { HitTimes: > 0, HpV: 100 })
        && action.AttackAffects.Any(e => e.Id == action.DefenseId && e.Index == action.DefenseIndex && e.HpVar.HpV < 0)
        && action.AttackAffects.Any(e => e.Id == action.OffenseId && e.HasAllHp)
        && action.AttackAffects.Any(e => e.Id == action.DefenseId && e.HasAllHp);

    // 113245 R31 / 215444 R49：续段先回复自己并返还本方技能PP，攻击也可能被挡而没有伤害明细。
    private static bool HasWaveFollowup(AttackResInfo a)
    {
        if (a is not { SkillType: 1, SkillId: CraneResonanceMechanics.Wave, Weather: 0, IsMiss: false }
            || a.OffenseId == a.DefenseId || DistinctStartReceipt(a)) return false;
        int hit = a.AttackAffects.FindIndex(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex
            && f.HpVar is { HitTimes: > 0, HpV: <= 0 });
        var own = a.AttackAffects.Take(hit < 0 ? a.AttackAffects.Count : hit)
            .Where(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex);
        return own.Any(f => f.HpVar is { HitTimes: > 0, HpV: > 0 }) && own.Any(f => f.IsPp);
    }

    private static bool HasSnowHeartOpening(AttackResInfo action) => action is
        { SkillId: SnowHeart, SkillType: 1, IsHurt: true, IsMiss: false, Weather: 3, SkillBgFlag: 6, MyImdebuff: 1 }
        && (action.MyImbuff & 0x8000) != 0;

    private static bool HasSandstormOpening(AttackResInfo action) => action is
        { SkillId: Sandstorm, SkillType: 1, IsHurt: true, Weather: 18, SkillBgFlag: 6 };

    private static bool HasBudBarrierOpening(AttackResInfo action) => action is
        { SkillId: BudBarrier, SkillType: 1, IsMiss: false, MyProxy: 100 }
        && action.AttackAffects.Any(effect => effect.Id == action.OffenseId && effect.Index == action.OffenseIndex && effect.ProVars.Pd == 2)
        && action.AttackAffects.Any(effect => effect.Id == action.OffenseId && effect.Index == action.OffenseIndex && effect.ProVars.Md == 1);

    private bool CanObserveSandstormImpact(AttackResInfo action)
    {
        if (action.DefenseId == action.OffenseId || _field.GetValueOrDefault(action.DefenseId) != action.DefenseIndex
            || _hp.GetValueOrDefault(new(action.DefenseId, action.DefenseIndex)) <= 0) return false;
        if (action.AttackAffects.Count > 0)
            return action.AttackAffects.All(effect => effect.Id == action.DefenseId && effect.Index == action.DefenseIndex
                && !effect.IsPp && effect.HpVar is { HitTimes: 1, HpV: < 0 });
        // 石、土、机械目标不受沙石暴固伤，实收同源续段仍占轮次。
        return action.IsHurt && !action.IsMiss && Find(new(action.DefenseId, action.DefenseIndex)) is { } target
            && _catalog?.Spirit(target.Id)?.Features.Any(attribute => attribute is 9 or 13 or AttrChart.Mech) == true;
    }

    private bool FarCloudHasZeroDamage(AttackResInfo action)
    {
        var target = new Pet(action.DefenseId, action.DefenseIndex);
        return _field.GetValueOrDefault(target.Uin) == target.Index && _hp.TryGetValue(target, out int hp) && hp > 0
            && Find(target) is { MaxHp: > 0 } pet && (pet.MaxHp - hp) is >= 0 and < 5;
    }

    private static bool HasFollowupDamage(AttackResInfo action) => action.AttackAffects.Any(affect =>
        !affect.IsPp && affect.Id == action.DefenseId && affect.Index == action.DefenseIndex && affect.HpVar.HitTimes > 0
        && (action.SkillId == FlyingCloud ? affect.HpVar.HpV is -30 or -60 or -90
            : affect.HpVar.HpV is >= -120 and <= -50 && affect.HpVar.HpV % 10 == 0));

    private static bool IsCasterOnlySnapshot(AttackResInfo action, AttackAffect effect) =>
        effect.Id == action.OffenseId && effect.Index == action.OffenseIndex && !effect.HasAllHp
        && effect.BuffVars.Count == 0 && effect.ImmunityVars.Count == 0;

    private static bool IsRampartSnapshot(AttackResInfo action) =>
        action is { SkillId: 3405, SkillType: 5, IsHurt: true, IsMiss: false, Weather: 0, SkillBgFlag: 0 }
        && action.AttackAffects.All(effect => IsCasterOnlySnapshot(action, effect)
            && effect.ProVars == new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0)
            && (effect.IsPp ? effect.HpVar is { HitTimes: 0, HpV: 0 } : effect.HpVar is { HitTimes: 1, HpV: >= 1 and <= 5 }));

    private static bool IsSongSpeedSnapshot(AttackResInfo action, IEnumerable<AttackResInfo> earlier) =>
        action is { SkillId: 3813, SkillType: 5, Weather: 0, SkillBgFlag: 0, AttackAffects.Count: 1 }
        && action.AttackAffects[0] is { IsPp: false, HpVar: { HitTimes: 0, HpV: 0 } } speed
        && IsCasterOnlySnapshot(action, speed) && speed.ProVars == new SpiritProps(0, 0, 0, 0, -1, 0, 0, 0)
        && earlier.Any(head => head.OffenseId == action.OffenseId && head.OffenseIndex == action.OffenseIndex
            && HasSongSpeedBoost(head));

    private static bool HasSongSpeedBoost(AttackResInfo head) => head.SkillType == 1 && head.SkillId != 3813
        && head.AttackAffects.Any(effect => effect.Id == head.OffenseId && effect.Index == head.OffenseIndex && effect.ProVars.Ve == 1);

    private static bool StarEnding(AttackResInfo a) => a is { SkillId: StarShift, SkillType: 1 or 5,
        IsHurt: true, IsMiss: false, Weather: 21, SkillBgFlag: 6 };

    private static bool FoxBellFinal(AttackResInfo a, Cycle? cycle, uint round) =>
        a is { SkillId: FoxBell, SkillType: 1, IsHurt: true, IsMiss: false, Weather: 4, SkillBgFlag: 6 }
        && (a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.ProVars.Pa == -1)
            || cycle is { Phase: 2, Uncertain: false } && cycle.Last + 1 == round
                && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex
                    && f.HpVar is { HitTimes: > 0, HpV: < 0 }));

    private bool StarHarmonyOpening(AttackResInfo a)
    {
        if (a is not { SkillId: StarShift, SkillType: 1, IsHurt: true }
            || Find(new(a.OffenseId, a.OffenseIndex)) is not { Id: TimeRewindMechanics.Species,
                TalentId: TimeRewindMechanics.Talent, TalentLevel: > 0 } pet
            || !pet.SkillIds.Contains(TimeRewindMechanics.PassiveSkill)) return false;
        // 时光回溯第2条：只有主动出招后才有独立的1至3点协律提示。
        // 物换自身的常规回复按50的倍数。满血截短的回复不作独立凭据。
        return a.AttackAffects.Count == 2 && a.AttackAffects[0] is { IsPp: false, HasAllHp: false,
            HpVar: { HitTimes: 1, HpV: < 0 } } damage && damage.Id == a.DefenseId && damage.Index == a.DefenseIndex
            && a.AttackAffects[^1] is { IsPp: false, HasAllHp: false,
            HpVar: { HitTimes: 1, HpV: >= 1 and <= 3 } } last
            && last.Id == a.OffenseId && last.Index == a.OffenseIndex && last.HpVar.HpLeft < pet.MaxHp;
    }

    private static bool StarFollowup(AttackResInfo a, IEnumerable<AttackResInfo> heads) =>
        a is { SkillId: StarShift, SkillType: 1, IsHurt: true }
        && a.AttackAffects.Any(e => e.Id == a.OffenseId && e.Index == a.OffenseIndex && e.IsPp
            || e.Id == a.DefenseId && e.Index == a.DefenseIndex && e.HpVar is { HitTimes: > 0, HpV: <= 0 })
        && heads.TakeWhile(h => !ReferenceEquals(h,a)).Any(h => h.OffenseId == a.OffenseId && h.OffenseIndex == a.OffenseIndex
            && h is { SkillId: TimeRewindMechanics.PassiveSkill, SkillType: 1, IsMiss: false }
            && (TimedEffectBroadcastPolicy.IsRewindHealingOpening(h)
                || h is { Weather: 22, SkillBgFlag: 6 } && a is { Weather: 22, SkillBgFlag: 3 }
                    && h.AttackAffects.Any(e => e.Id == h.OffenseId && e.Index == h.OffenseIndex && e.HpVar is { HitTimes: > 0, HpV: > 0 })
                    && a.AttackAffects.Any(e => e.Id == a.OffenseId && e.Index == a.OffenseIndex && e.IsPp)));

    // 云涛第5条。首段只自疗，接下来的吸血即使带闪避文字也属于续段。
    private static bool DawnDrain(AttackResInfo a) => a is { SkillId: DawnGuardMechanics.Cloud, SkillType: 1, Weather: 0, IsHurt: true }
        && a.AttackAffects is [var loss, var gain] && loss.Id == a.DefenseId && loss.Index == a.DefenseIndex
        && gain.Id == a.OffenseId && gain.Index == a.OffenseIndex && loss.Id != gain.Id
        && loss.HpVar is { HitTimes: > 0, HpV: <= 0 } && gain.HpVar is { HitTimes: > 0, HpV: > 0 };

    private bool CloudOpening(AttackResInfo a)
    {
        if (a is not { SkillId: DawnGuardMechanics.Cloud, SkillType: 1, IsHurt: true }
            || Find(new(a.OffenseId, a.OffenseIndex)) is not { MaxHp: > 0 } source
            || a.AttackAffects.Any(e => e.Id != a.OffenseId || e.Index != a.OffenseIndex || e.IsPp)) return false;
        // 第2条的40%和有盾时的25%。觉醒续段为20%并返PP，未觉醒续段另有对手掉血回执。
        return a.AttackAffects.Any(e => e.HpVar is { HitTimes: > 0, HpV: > 0 }
            && (a is { Weather: 22, SkillBgFlag: 6 } || e.HpVar.HpV == source.MaxHp * 2 / 5 || e.HpVar.HpV == source.MaxHp / 4));
    }

    private bool DawnResourceStart(AttackResInfo a, IEnumerable<AttackResInfo> later)
    {
        if (a is not { SkillId: 2106, SkillType: 1, IsHurt: true }) return false;
        var pet = new Pet(a.OffenseId, a.OffenseIndex);
        if (IsDawnPpOpening(a)) return true;
        if (!_pps.TryGetValue(pet, out var before) || Find(pet) is not { } source) return false;
        int slot = Array.IndexOf(source.SkillIds, (ushort)a.SkillId);
        if (slot < 0 || before[slot] == 0 || !a.AttackAffects.Any(e => e.Id == pet.Uin && e.Index == pet.Index
            && e.IsPp && e.PpVar.Length == 4 && e.PpVar[slot] + 1 == before[slot])) return false;
        // 215803 R25：灼霞先花一点，觉醒云涛随后回血并返还到同一技能格。
        return later.Any(h => h is { SkillId: DawnGuardMechanics.Cloud, SkillType: 1 }
            && h.OffenseId == pet.Uin && h.OffenseIndex == pet.Index && h.AttackAffects.All(e => e.Id == pet.Uin && e.Index == pet.Index)
            && h.AttackAffects.Any(e => e.HpVar.HpV > 0)
            && h.AttackAffects.Any(e => e.IsPp && e.PpVar.Length == 4 && e.PpVar[slot] == before[slot]));
    }

    private bool CloudBesideScorch(AttackResInfo cloud, IEnumerable<AttackResInfo> later)
    {
        if (cloud is not { SkillId: DawnGuardMechanics.Cloud, SkillType: 1, IsHurt: true }
            || !cloud.AttackAffects.Any(e => e.HpVar.HpV > 0)
            || cloud.AttackAffects.Any(e => e.Id != cloud.OffenseId || e.Index != cloud.OffenseIndex || e.IsPp)) return false;
        var source = new Pet(cloud.OffenseId, cloud.OffenseIndex);
        var target = new Pet(cloud.DefenseId, cloud.DefenseIndex);
        if (_field.GetValueOrDefault(source.Uin) != source.Index || _field.GetValueOrDefault(target.Uin) != target.Index
            || !_pps.TryGetValue(target, out var before)) return false;
        // 未觉醒灼霞首段删2PP。两个仍有余量的目标格各只少1，证明这是续段。
        // 旁边的云涛只有自疗，没有未觉醒续段必有的目标吸取；即使有增疗也能认出新首段。
        return later.FirstOrDefault(h => h.OffenseId == source.Uin && h.OffenseIndex == source.Index && h.SkillType == 1)
            is { SkillId: 2106, Weather: 0, AttackAffects: [var cost] } && cost.IsPp && cost.Id == target.Uin
            && cost.Index == target.Index && cost.PpVar.Length == 4
            && Enumerable.Range(0, 4).Count(i => cost.PpVar[i] > 0 && before[i] - cost.PpVar[i] == 1) >= 2;
    }

    private static bool DistinctStartReceipt(AttackResInfo a)=>a.SkillType==1&&(
        IsDawnPpOpening(a) || a.SkillId==2628 && a.AttackAffects.Any(f => f.Id==a.OffenseId && f.Index==a.OffenseIndex && f.ProVars.Md>0)
        // 冥刃第2条。召出六轮暗黑城的这一击是新首段，后续只有全队固伤。
        || a is { SkillId: 2322, IsHurt: true, Weather: 5, SkillBgFlag: 6 }
            && a.AttackAffects.Any(e => e.Id == a.DefenseId && e.Index == a.DefenseIndex && e.HasAllHp)
        || !a.IsMiss&&(a.SkillId switch
    {
        Maze => MazeOpening(a),
        // 铁壁下重施析界可能扣一点再回一点。自身先回血、对手受击、自己再返PP可确认首段。
        CombatModel.XijieSkill => XijieOpening(a),
        StarShift => a.AttackAffects.Any(e => e.Id == a.DefenseId && e.Index == a.DefenseIndex
            && e.BuffVars.Any(b => b.Id == 11 && b.BuffType == 1)),
        FarCloud => a.IsHurt && a.AttackAffects.Any(f => f.IsPp && f.Id == a.DefenseId && f.Index == a.DefenseIndex),
        // 有别的全免同时存在时，七控掩码可能被覆盖。雷暴三轮加本招的吸取仍能证明起手。
        FoxBell => TimedEffectBroadcastPolicy.IsFoxBellOpening(a, accepted: false),
        // 后手翠芽的首段召唤3轮芬芳；末段是6轮。普通伤害本身不证明重施。
        BudPolicy.SproutSkill => a is { IsHurt: true, Weather: 16, SkillBgFlag: 3 },
        FrostRainbow => a.AttackAffects.Any(e => e.Id == a.DefenseId && e.Index == a.DefenseIndex
            && e.BuffVars.Any(b => b.Id == 8 && b.BuffType == 1)),
        // 仅主动轮删对方PP；额外轮只有威力伤害。即使对方PP已为0，回执仍可识别重施。
        3813=>a.AttackAffects.Any(f=>f.IsPp&&f.Id==a.DefenseId&&f.Index==a.DefenseIndex),
        // 200055 R30：减对方四槽PP是首段。续段只给本方返PP，不能沿用上次的段数。
        CraneResonanceMechanics.Wave => a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.IsPp)
            || a is { Weather: 2, SkillBgFlag: 3 },
        DawnGuardMechanics.Cloud => a is { Weather: 22, SkillBgFlag: 6 } && a.AttackAffects.Any(f =>
            f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.HpVar is { HitTimes: > 0, HpV: > 0 }),
        // 首段的相邻消耗/自身回血回执与魔能机制共用，不能只等自身PP下降。
        3913=>PandoraMechanics.ObservedJoyStart(a,a.OffenseIndex),
        TwinIceMechanics.Lemon => TwinIceMechanics.HasLemonOpeningHeal(a),
        SnowHeart => HasSnowHeartOpening(a),
        BudBarrier => HasBudBarrierOpening(a),
        // 194552 R1/R4/R7 首段只回自身；旧气蕴实效续段有对目标的固伤。
        CombatRules.QiYunSkill => a.MyImbuff == 0x8000
            && a.AttackAffects.Any(f => f.Id == a.OffenseId && f.Index == a.OffenseIndex && f.HpVar is { HitTimes: > 0, HpV: > 0 })
            && !a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HpVar is { HitTimes: > 0, HpV: < 0 }),
        // 115641 R32：首段独立回复50点，同时发生首段速度变化；额外回合没有这笔回复。
        3805 => HasSweetGrassOpening(a),
        _=>false,
    }));
    internal static bool XijieOpening(AttackResInfo action)
    {
        int heal = action.AttackAffects.FindIndex(f => f.Id == action.OffenseId && f.Index == action.OffenseIndex
            && !f.IsPp && f.HpVar is { HitTimes: > 0, HpV: > 0 });
        if (heal < 0 || action.OffenseId == action.DefenseId) return false;
        int hit = action.AttackAffects.FindIndex(heal + 1, f => f.Id == action.DefenseId && f.Index == action.DefenseIndex
            && !f.IsPp && f.HpVar is { HitTimes: > 0, HpV: <= 0 });
        return hit >= 0 && action.AttackAffects.FindIndex(hit + 1,
            f => f.Id == action.OffenseId && f.Index == action.OffenseIndex && f.IsPp && f.PpVar.Length == 4) >= 0;
    }

    private static bool HasSweetGrassOpening(AttackResInfo action)
    {
        int firstHit = action.AttackAffects.FindIndex(f => f.Id == action.DefenseId && f.Index == action.DefenseIndex
            && f.HpVar is { HitTimes: > 0, HpV: < 0 });
        if (firstHit <= 0) return false;
        var beforeHit = action.AttackAffects.Take(firstHit);
        return beforeHit.Any(f => f.Id == action.OffenseId && f.Index == action.OffenseIndex && f.HpVar is { HitTimes: 1, HpV: 50 })
            && beforeHit.Any(f => f.Id == action.OffenseId && f.Index == action.OffenseIndex && f.ProVars.Ve < 0
                || f.Id == action.DefenseId && f.Index == action.DefenseIndex && f.ProVars.Ve > 0);
    }
    private bool IsRainbowCompanionStart(AttackResInfo action, IEnumerable<AttackResInfo> later)
    {
        if (action is not { SkillId: 3409, SkillType: 1, IsMiss: false, IsHurt: true, Weather: 7, SkillBgFlag: 2, AttackAffects.Count: 0 })
            return false;
        var source = new Pet(action.OffenseId, action.OffenseIndex);
        if (_cycles.GetValueOrDefault((source, 3633u)) is not { Phase: 1, ShieldedRainbow: true, Ended: false } cycle
            || cycle.Last + 1 != _round) return false;
        // 135930 R13：空飒沓确实建梦境，随后的同位虹流只结算盾分支原延续所造成的单段伤害。
        return later.Any(tail => tail.OffenseId == source.Uin && tail.OffenseIndex == source.Index
            && tail is { SkillId: 3633, SkillType: 1, IsHurt: true, IsMiss: false, Weather: 0, AttackAffects.Count: 1 }
            && tail.MyProxy == action.MyProxy && tail.MyProxy > 0 && !StartReceipt(tail) && !Spent(tail)
            && tail.AttackAffects[0] is { IsPp: false, HpVar: { HitTimes: 1, HpV: < 0 } } hit
            && hit.Id == tail.DefenseId && hit.Index == tail.DefenseIndex);
    }
    private bool Spent(AttackResInfo a)
    {
        // 涅槃/冰炎等续段本身会删本技能PP；不能将这种下降误当主动重施。
        if(ContinuationKnowledge.BySkill.GetValueOrDefault(a.SkillId)?.OwnPpCost==true)return false;
        var p=new Pet(a.OffenseId,a.OffenseIndex);
        int slot=Find(p)is{} sp?Array.FindIndex(sp.SkillIds,id=>id==a.SkillId):-1;
        return a.SkillType==1&&a.MyUsePp==0&&slot>=0&&_pps.TryGetValue(p,out var before)
            &&a.AttackAffects.Any(f=>f.Id==p.Uin&&f.Index==p.Index&&f.IsPp&&slot<f.PpVar.Length&&f.PpVar[slot]<before[slot]);
    }
    private bool RefundWithoutSelection(AttackResInfo action, Pet pet, Cycle cycle, ContinuationDefinition definition, uint round)
    {
        // 哀鸣四起 225141 R14：无主动请求，独立type1仍造成固伤并返还本招PP。
        if (action.SkillType != 1 || pet.Uin != model.MyUin || cycle.Last + 1 != round
            || model.ContinuationActions.HasSelection(round, pet.Index, action.SkillId)
            || DistinctStartReceipt(action) || Find(pet) is not { PpKnown: true } source) return false;
        int phase = cycle.Phase + 1;
        if (!definition.Refunds.Any(r => (r.Scope is ContinuationRefundScope.Self or ContinuationRefundScope.OwnSkill)
            && phase >= r.FirstPhase && (r.LastPhase == 0 || phase <= r.LastPhase))) return false;
        int slot = Array.IndexOf(source.SkillIds, (ushort)action.SkillId);
        return slot >= 0 && source.Pps[slot] > 0
            && action.AttackAffects.Any(f => f.IsPp && f.Id == pet.Uin && f.Index == pet.Index
                && slot < f.PpVar.Length && f.PpVar[slot] > source.Pps[slot]);
    }
    private ContinuationRefund? RefundReceipt(AttackResInfo a,ContinuationDefinition definition,Cycle cycle)
    {
        var p=new Pet(a.OffenseId,a.OffenseIndex);
        int phase=cycle.Last==_round?cycle.DisplayPhase:Counted(definition)?cycle.Phase+1:(int)(_round-cycle.Start)+1;
        var actor=_actors.GetValueOrDefault(p.Uin);var previous=_previousActors.GetValueOrDefault(p.Uin);
        uint current=actor.Pet==p&&actor.Type==1?actor.Skill:0;
        uint prior=previous.Pet==p&&previous.Type==1?previous.Skill:0;
        foreach(var rule in definition.Refunds)
        {
            if(phase<rule.FirstPhase||rule.LastPhase>0&&phase>rule.LastPhase)continue;
            foreach(var f in a.AttackAffects.Where(f=>f.IsPp))
            {
                var target=new Pet(f.Id,f.Index);
                if(Find(target)is not{} sp||!_pps.TryGetValue(target,out var before))continue;
                for(int slot=0;slot<Math.Min(4,Math.Min(before.Length,f.PpVar.Length));slot++)
                {
                    uint skill=sp.SkillIds[slot];
                    if(skill==0||f.PpVar[slot]<=before[slot])continue;
                    bool self=target==p,bench=target.Uin==p.Uin&&target.Index!=p.Index&&_hp.GetValueOrDefault(target)>0;
                    bool matches=rule.Scope switch
                    {
                        ContinuationRefundScope.Self=>self,
                        ContinuationRefundScope.OtherSkill=>self&&skill!=a.SkillId,
                        ContinuationRefundScope.OwnSkill=>self&&skill==a.SkillId,
                        ContinuationRefundScope.SelfMiss=>self&&a.IsMiss,
                        ContinuationRefundScope.OwnSkillMiss=>self&&a.IsMiss&&skill==a.SkillId,
                        ContinuationRefundScope.CurrentAction=>self&&skill==current&&current!=a.SkillId,
                        ContinuationRefundScope.CurrentOrPrevious=>self&&before[slot]>0&&(skill==current||skill==prior),
                        ContinuationRefundScope.CurrentPower=>self&&skill==current&&skill is not (204 or 205)&&_catalog?.Skill(skill)?.DamageType is 1 or 2,
                        ContinuationRefundScope.Specific=>self&&skill==rule.TargetSkill,
                        ContinuationRefundScope.FirstSlot=>self&&slot==0,
                        ContinuationRefundScope.PreviousExceptFlight=>self&&skill==prior&&skill!=a.SkillId&&skill is not (2483 or 1565),
                        ContinuationRefundScope.HighestPriority=>self&&skill!=a.SkillId&&HighestPrioritySlot(sp)==slot,
                        ContinuationRefundScope.SameBloodlineBench=>bench&&sp.TalentId>0&&sp.TalentId==Find(p)?.TalentId,
                        ContinuationRefundScope.LightPeacockBench=>bench&&_catalog?.Spirit(sp.Id)?.Name=="光明孔雀女王",
                        // 青霜流虹末段的电系队友含副属性电，如朝曦冰夕（6、4）。
                        ContinuationRefundScope.ElectricBench=>bench&&_catalog?.Spirit(sp.Id)?.Features.Contains(4)==true,
                        ContinuationRefundScope.EitherActive=>self||target.Uin==a.DefenseId&&target.Index==a.DefenseIndex&&_field.GetValueOrDefault(target.Uin)==target.Index,
                        ContinuationRefundScope.ExceptSkill=>self&&skill!=rule.TargetSkill,
                        _=>false,
                    };
                    if(matches)return rule;
                }
            }
        }
        return null;
    }
    private int HighestPrioritySlot(SpiritState sp)
    {
        if(_catalog is null||sp.SkillIds.Any(id=>id!=0&&_catalog.Skill(id)is null))return -1;
        return Enumerable.Range(0,4).Where(i=>sp.SkillIds[i]!=0).OrderByDescending(i=>_catalog.Skill(sp.SkillIds[i])!.Speed).DefaultIfEmpty(-1).First();
    }
    private bool EligiblePrimary(AttackResInfo a)
    {
        if(_knownTimedContinuations.Contains(a) || OtherReceivedChoice(a) || HasWaveFollowup(a) || DawnDrain(a) || FrostFinal(a) && !AcceptedAction(a))return false;
        var p=new Pet(a.OffenseId,a.OffenseIndex);
        if(a.SkillType!=1||!(Executed(a)||PureResetReceipt(a)||ConfirmedExecution(a))
            ||CombatModel.IsPpOnlySupplement(a)&&!a.IsMiss&&!ConfirmedExecution(a)||_field.GetValueOrDefault(p.Uin)!=p.Index||_hp.GetValueOrDefault(p)<=0)return false;
        if(!_cycles.TryGetValue((p,a.SkillId),out var cycle)||!ContinuationKnowledge.BySkill.TryGetValue(a.SkillId,out var definition))return true;
        if(!Expired(cycle,definition)&&RefundWithoutSelection(a,p,cycle,definition,_round))return false;
        return StartReceipt(a)||Spent(a)||Expired(cycle,definition);
    }

    // 地动山摇第8条。耀阳土王遇到免疫恐惧的对手会返还本招一点，扣点和返点可以相抵。
    private bool IsEarthShakeOpening(AttackResInfo a, IEnumerable<AttackResInfo> later)
    {
        if (a is not { SkillId: 2038, SkillType: 1, IsHurt: true, IsMiss: false, AttackAffects.Count: 1 }
            || (a.OtherImbuff & 0x8000) == 0 || Find(new(a.OffenseId, a.OffenseIndex))?.Id != 2560) return false;
        var pp = a.AttackAffects[0];
        if (!pp.IsPp || pp.Id != a.OffenseId || pp.Index != a.OffenseIndex
            || pp.PpVar.Length != 4 || !pp.PpVar.Any(value => value > 0)) return false;
        return later.Any(hit => hit is { SkillId: 2041, SkillType: 1, IsHurt: true }
            && hit.OffenseId == a.OffenseId && hit.OffenseIndex == a.OffenseIndex
            && hit.DefenseId == a.DefenseId && hit.DefenseIndex == a.DefenseIndex
            && hit.AttackAffects.Any(e => e.Id == hit.DefenseId && e.Index == hit.DefenseIndex && e.HpVar.HpV < 0)
            && hit.AttackAffects.Any(e => e.Id == hit.OffenseId && e.Index == hit.OffenseIndex && e.HpVar.HpV > 0));
    }

    // 地爆已有旧段时，单独一个同名头不能排除旧段。把尚未量到的选招消耗保留到下一轮。
    private int? UnmeasuredEarthCost(AttackResInfo hit, AttackResInfo[] actions, Pet pet, Cycle? prior, bool expired, bool spent)
    {
        if (hit.SkillId != 2041 || prior is null || expired || prior.Last + 1 != _round ||
            !_soleRecasts.Contains(hit) || spent || AcceptedAction(hit) || DistinctStartReceipt(hit) ||
            !_pps.TryGetValue(pet, out var pp) || Find(pet) is not { } source) return null;
        int slot = source.PanelSkillSlot(hit.SkillId);
        if (slot < 0 || slot >= pp.Length) return null;
        if (actions.Skip(Array.IndexOf(actions, hit)).SelectMany(a => a.AttackAffects)
            .Any(e => e.IsPp && e.Id == pet.Uin && e.Index == pet.Index)) return null;
        return pp[slot];
    }

    private bool EarthCostHiddenByRefill(AttackResInfo hit, AttackResInfo[] actions, Pet pet, Cycle cycle)
    {
        if (hit.SkillId != 2041 || cycle.UnmeasuredEarthPp is not int before || cycle.Last + 1 != _round ||
            _catalog?.Skill(hit.SkillId) is not { PpMax: > 0 } skill || before <= 0 || before - 1 + 5 < skill.PpMax ||
            Find(pet) is not { } source) return false;
        int slot = source.PanelSkillSlot(hit.SkillId);
        if (slot < 0) return false;
        foreach (var action in actions.TakeWhile(a => !ReferenceEquals(a, hit)))
            foreach (var e in action.AttackAffects)
                if (e.IsPp && e.Id == pet.Uin && e.Index == pet.Index && e.PpVar.Length > slot)
                    return action.SkillId == 2039 && action.OffenseId == pet.Uin && action.OffenseIndex == pet.Index
                        && e.PpVar[slot] == skill.PpMax;
        return false;
    }

    private static int? SingleTargetLoss(AttackResInfo hit)
    {
        if (hit.IsMiss) return null;
        var losses = hit.AttackAffects.Where(e => e.Id == hit.DefenseId && e.Index == hit.DefenseIndex
            && e.HpVar is { HitTimes: > 0, HpV: < 0 }).Take(2).ToArray();
        return losses.Length == 1 ? -losses[0].HpVar.HpV : null;
    }

    private void ObserveEarthKnockout(AttackResInfo[] actions)
    {
        foreach (var hit in actions.Where(a => a is { SkillId: 2041, SkillType: 1, IsHurt: true }))
        {
            var pet = new Pet(hit.OffenseId, hit.OffenseIndex);
            if (Find(pet) is not { Id: 2560 } source) continue;
            if (_earthBeforeKnockout.TryGetValue(pet, out var last) && last.Round + 1 == _round
                && actions is [var star, var shake, var tail] && ReferenceEquals(tail, hit)
                && star is { SkillId: 3490, SkillType: 1 } && star.DefenseId == pet.Uin && star.DefenseIndex == pet.Index
                && IsEarthShakeOpening(shake, [hit]) && _field.GetValueOrDefault(pet.Uin) == pet.Index)
            {
                // 星临苏物删全技能2PP。当轮地动和上轮地爆还各花了1PP。单看致死回合无法区分重施和续段。
                int shakeSlot = Array.IndexOf(source.SkillIds, (ushort)2038);
                if (shakeSlot >= 0 && star.AttackAffects.Any(e => e.IsPp && e.Id == pet.Uin && e.Index == pet.Index
                    && e.PpVar.Length == 4 && last.Pp[last.Slot] >= 3 && last.Pp[shakeSlot] >= 3
                    && last.Pp[last.Slot] - e.PpVar[last.Slot] == 3 && last.Pp[shakeSlot] - e.PpVar[shakeSlot] == 3
                    && Enumerable.Range(0, 4).Any(i => i != last.Slot && i != shakeSlot && e.PpVar[i] > 0 && last.Pp[i] - e.PpVar[i] == 2)))
                    _cycles[(pet, 2041)] = new(last.Round, last.Round, 1);
            }
            int slot = Array.IndexOf(source.SkillIds, (ushort)2041);
            if (slot >= 0 && _cutoff?.Interrupted == true && actions.Length == 1 && _pps.TryGetValue(pet, out var pp)
                && hit.AttackAffects.Any(e => e.Id == hit.DefenseId && e.Index == hit.DefenseIndex && e.HpVar is { HpV: < 0, HpLeft: 0 }))
                _earthBeforeKnockout[pet] = (_round, slot, pp);
        }
    }

    // 只在完整轮内识别可行动宠物的唯一正式用招。样例 143200 R18 和 225839 R7。
    private bool SoleProtectedRecast(AttackResInfo a, AttackResInfo[] actions, FightResult frame)
    {
        if (a is not { SkillId: StarShift or 2041 or 2322, SkillType: 1, IsHurt: true }
            || frame.CombatResInfo is not { Finished: 0 } || _cutoff?.Interrupted == true
            || a.OffenseId == a.DefenseId || (a.MyImbuff & 0x8000) == 0 && !TimedEffectBroadcastPolicy.HasFoxBellControl(a.MyImbuff)
            || ControlEvidence.BlocksSelection(a) || (a.OffenseId == model.MyUin
                && model.ContinuationActions.ConfirmedOtherSkill(_round, a.OffenseIndex, a.SkillId))) return false;
        var pet = new Pet(a.OffenseId, a.OffenseIndex);
        if (Find(pet) is not { Died: false } source || source.Buffs.Any(b => b.Id is 1 or 2 or 4 or 8 or 11)
            || !_pps.TryGetValue(pet, out var before)) return false;
        int slot = Array.IndexOf(source.SkillIds, (ushort)a.SkillId);
        if (slot < 0 || slot >= before.Length || before[slot] == 0
            || actions.Any(h => !ReferenceEquals(h,a) && h.OffenseId == a.OffenseId && h.SkillType is >= 1 and <= 4)) return false;
        return a.AttackAffects.Any(e => e.Id == a.DefenseId && e.Index == a.DefenseIndex && e.HpVar.HitTimes > 0)
            || a.IsMiss && a.AttackAffects.Any(e => e.Id == a.OffenseId && e.Index == a.OffenseIndex && e.HpVar is { HitTimes: > 0, HpV: > 0 });
    }
public void Reset(){ControlEvidence.Reset();_controlOrigins.Clear();_lastExecution.Clear();_cycles.Clear();_missedOpenings.Clear();_partialCasts.Clear();_earnedExtraTurn.Clear();_receivedChoice=null;_springWaterStarts.Clear();_entryRounds.Clear();_field.Clear();_hp.Clear();_pps.Clear();_actors.Clear();_previousActors.Clear();_swaps.Clear();_readouts.Clear();_confirmedReadouts.Clear();_appliedEffects.Clear();_repeatedSongSpeedOrders.Clear();_typeOneCounts.Clear();_knownTimedContinuations.Clear();_knownEmptyStarts.Clear();_soleRecasts.Clear();_effectNotices.Clear();_hasRoundResult=false;_confusionBlockedSlot=0;_round=0;_cutoff=null;}
    public void Begin()
    {
        foreach(var(uid,team,index)in new[]{(model.MyUin,model.MySpirits,model.MyActiveIndex),(model.RivalUin,model.RivalSpirits,model.RivalActiveIndex)})
        {
            _field[uid]=(byte)index;
            foreach(var sp in team){var p=new Pet(uid,(byte)sp.Index);_hp[p]=sp.Hp;if(sp.PpKnown)_pps[p]=(byte[])sp.Pps.Clone();}
        }
    }
    private void Leave(Pet p,bool death=false)
    {
        _earthBeforeKnockout.Remove(p);
        _earnedExtraTurn.Remove(p);
        foreach (var key in _partialCasts.Keys.Where(k => k.Owner == p).ToArray()) _partialCasts.Remove(key);
        foreach (var key in _missedOpenings.Keys.Where(k => k.Item1 == p).ToArray()) _missedOpenings.Remove(key);
        if (_receivedChoice?.Owner == p) _receivedChoice = null;
        foreach (var key in _lastExecution.Keys.Where(k => k.Item1 == p).ToArray()) _lastExecution.Remove(key);
        foreach (var key in _controlOrigins.Keys.Where(k => k.Item1 == p).ToArray()) _controlOrigins.Remove(key);
        foreach(var k in _cycles.Keys.Where(k=>k.Item1==p&&(death||ContinuationKnowledge.BySkill.GetValueOrDefault(k.Item2)?.RetainOnSwap!=true)).ToArray())_cycles.Remove(k);
        _springWaterStarts.Remove(p);
        _entryRounds.Remove(p);
        if(p.Uin==model.MyUin)model.ContinuationActions.Leave(p.Index);
    }
    private void Enter(uint uid,byte index)
    {
        if(!Known(uid)||index is <1 or >6||Find(new(uid,index))is null)return;
        byte old=_field.GetValueOrDefault(uid);if(old==index)return;
        // 只撤销本地可证明的轮次起点；不宣称原效果换下即消失，也不清其他机制状态。
        Leave(new(uid,old));_field[uid]=index;
        _entryRounds[new(uid, index)] = _round;
    }
    private bool AcceptSwap(uint uid,byte from,uint to)
    {
        byte current=_field.GetValueOrDefault(uid);
        // from==to只报告目标位，不携带旧位，不能永久拒绝该宠以后再次登场。
        if(from!=to&&current!=from&&current!=to&&_swaps.Contains((uid,from,to)))return false;
        _swaps.Add((uid,from,to));return true;
    }
    // 独立换宠通知已经由模型确认；拒旧type2不能阻挡随后真实返场或模型重新同步。
    public void OnReplace(ReplaceSpirit c)
    {
        if (_field.TryGetValue(c.Id, out var old) && old != c.NewIndex && Find(new(c.Id,c.NewIndex)) is not null)
            ControlEvidence.Leave(c.Id);
        _swaps.Add((c.Id,c.OldIndex,c.NewIndex));
        Enter(c.Id,c.NewIndex);
    }
    private void Hp(Pet p, int hp, int order, object receipt, AttackResInfo? cause = null, bool team = false)
    {
        if (!Known(p.Uin)) return;
        if (hp == 0 && _cutoff?.Recovered(receipt, p.Index, team) == true) return;
        if (hp == 0 && _hp.GetValueOrDefault(p) > 0 && _field.GetValueOrDefault(p.Uin) == p.Index)
        {
            // 093937 R7：借尸在续曲的第2自然轮令本宠阵亡，死亡结算直接附在该块。
            if (_cycles.GetValueOrDefault((p, Requiem)) is { Uncertain: false } requiem && _round - requiem.Start < 4)
                _effectNotices.Add(new(_round, order, p.Uin, p.Index, Requiem, (int)(_round - requiem.Start) + 1,
                    OnDeath: true, Kind: BroadcastContinuationKind.ContinuousSkill));
            if (_springWaterStarts.TryGetValue(p, out uint start) && _round - start < 6
                && cause is not null && HasSpringWaterDeathReceipt(cause, p))
                _effectNotices.Add(new(_round, order, p.Uin, p.Index, SpringWater, 1, OnDeath: true));
        }
        _hp[p] = hp;
        if (hp == 0) Leave(p, death: true);
    }
    private static bool HasSpringWaterDeathReceipt(AttackResInfo cause, Pet target)
    {
        if (cause.SkillType is not (1 or 5) || cause.OffenseId == target.Uin
            || cause.DefenseId != target.Uin || cause.DefenseIndex != target.Index) return false;
        // 211851 R48、201104 R15：置双攻的明细可排在本块的致死HP前。
        var changes = cause.AttackAffects.Where(affect => affect.Id == cause.OffenseId && affect.Index == cause.OffenseIndex);
        return changes.Any(affect => affect.ProVars.Pa != 0) && changes.Any(affect => affect.ProVars.Ma != 0);
    }
    private void Buff(BuffAffect b,int order)
    {
        if(b.HasHpReceipt())Hp(new(b.Id,b.Index),b.HpVar.HpLeft,order,b);
        if(b.Other is{} other)Buff(other,order);
    }
    // 先让各技能续上自己的编号，其他机制在识别本轮主动动作时也要看到同一轮次。
    internal void ResumeAfterKnockout(uint round)
    {
        if (_cutoff?.Interrupted != true || round != _round + 1) return;
        foreach (var (key, cycle) in _cycles.ToArray())
            if (cycle.Last < _round && !cycle.Ended && ContinuationKnowledge.BySkill.TryGetValue(key.Item2, out var def)
                && (!Expired(cycle, def, _round) || cycle.Last + 1 == _round &&
                    key.Item2 is FarCloud or FoxBell or CombatRules.QiYunSkill))
                _cycles[key] = cycle with { Start = cycle.Start + 1, Last = cycle.Last + 1 };
        _cutoff = null;
    }
    public void ObserveRound(FightResult result, CombatCatalog? catalog = null,
        Func<AttackResInfo, int, bool>? isTimedContinuation = null, Func<AttackResInfo, int, bool>? isTimedStart = null,
        Func<AttackResInfo, int?>? qiYunLength = null)
    {
        if(result.Round<_round||result.Round<model.Round)return;
        _catalog=catalog??_catalog;
        if(_field.Count==0)Begin();
        if(_round!=result.Round)
        {
            // 224924：上一轮结束时我方已迷惑且不能选招。留住这个出战位，供本轮各分包判断。
            _confusionBlockedSlot = _hasRoundResult && _round + 1 == result.Round && model.Result is { Finished: 0 } previous
                && !CombatBar.From(previous.CanCombat).CanAttack && !model.Bar.CanAttack
                && model.MyActive is { Died: false } pet && pet.Buffs.Any(b => b.Id == 11) ? pet.Index : 0;
            ResumeAfterKnockout(result.Round);
            _previousActors.Clear();
            if(_round>0&&result.Round>_round+1){_cycles.Clear();_springWaterStarts.Clear();_earnedExtraTurn.Clear();}
            else foreach(var pair in _actors)_previousActors[pair.Key]=pair.Value;
            _round=result.Round;_actors.Clear();_confirmedReadouts.Clear();_appliedEffects.Clear();
            _receivedChoice = null;
            _partialCasts.Clear();
            foreach (var key in _missedOpenings.Where(k => _round - k.Value > 1).Select(k => k.Key).ToArray())
                _missedOpenings.Remove(key);
            _hasRoundResult = false;
        }
        _cutoff = result.ReportCutoff;
        _readouts.Clear();_effectNotices.Clear();_repeatedSongSpeedOrders.Clear();int order=0;
        var occurrences=new Dictionary<string,int>(StringComparer.Ordinal);
        List<(AttackResInfo Head,int Order)>? repeatedSpeedBoosts = null;
        var actions=result.Blocks.Select(b=>b.Value).OfType<AttackResInfo>().ToArray();
        ObserveEarthKnockout(actions);
        bool battleEnded = result.CombatResInfo is { Finished: not 0 };
        bool fled = battleEnded
            && actions.FirstOrDefault(a => a.SkillType is >= 1 and <= 4)?.SkillType == CombatSession.SkillTypeEscape;
        _hasRoundResult |= result.CombatResInfo is not null;
        _knownTimedContinuations.Clear();
        _knownEmptyStarts.Clear();
        _soleRecasts.Clear();
        _typeOneCounts.Clear();
        foreach(var action in actions.Where(a=>a.SkillType==1))
        {
            var key=(action.OffenseId,action.OffenseIndex,action.SkillId);
            _typeOneCounts[key]=_typeOneCounts.GetValueOrDefault(key)+1;
            // 同包旧尾可排在真正的重施之前。第二段之后，同宠再次执行的普通远举头已属新周期。
            if (action.SkillId == FarCloud && Executed(action))
            {
                var cloudKey = (new Pet(action.OffenseId, action.OffenseIndex), FarCloud);
                if (FarCloudEndingDue(_cycles.GetValueOrDefault(cloudKey))) _cycles.Remove(cloudKey);
            }
        }
        for (int i = 0; i < actions.Length; i++)
        {
            var action = actions[i];
            if (IsEarthShakeOpening(action, actions.Skip(i + 1)) || DawnResourceStart(action, actions.Skip(i + 1))
                || CloudBesideScorch(action, actions.Skip(i + 1))) _knownEmptyStarts.Add(action);
            else if (isTimedContinuation?.Invoke(action, i + 1) == true) _knownTimedContinuations.Add(action);
            if (SoleProtectedRecast(action, actions, result)) _soleRecasts.Add(action);
            // 仅入站回放也应承接持续效果层已确认的瞬间萌化空主动头（丁丁 R58）。
            if ((action is { SkillType: 1, SkillId: 1426, IsHurt: true, IsMiss: false, AttackAffects.Count: 0 }
                && isTimedStart?.Invoke(action, i + 1) == true) || IsRainbowCompanionStart(action, actions.Skip(i + 1)))
                _knownEmptyStarts.Add(action);
        }
        int weatherAtBlock = model.State.WeatherEndRound > _round ? model.State.WeatherId : 0;
        // 两个不同招都可能有正式攻击头。已配对选招且实收执行的那个才占本宠的主动位。
        for (int i = 0; i < actions.Length; i++)
        {
            var head = actions[i];
            if (ChoiceExecuted(head) && !actions.Take(i).Any(prev => prev.SkillType == 2 && prev.OffenseId == head.OffenseId)
                && _cutoff?.AllowsCast(i + 1, head.OffenseId, head.OffenseIndex, head.SkillId) != false)
            {
                _receivedChoice = (new(head.OffenseId, head.OffenseIndex), head.SkillId);
                break;
            }
        }
        // 后到的分包若含有已选别招的真实执行，可以给本轮先到的那一段补上编号。
        // 此时旧段的精力变化已经落地，只补文字。换下、阵亡、跨轮和同招重放分别有自己的边界。
        foreach (var (key, pending) in _partialCasts.ToArray())
        {
            if (!OtherReceivedChoice(pending.Head) || _cycles.GetValueOrDefault(key) != pending.Prior
                || _field.GetValueOrDefault(key.Owner.Uin) != key.Owner.Index || _hp.GetValueOrDefault(key.Owner) <= 0) continue;
            int phase = pending.Prior.Phase + 1;
            _cycles[key] = pending.Prior with { Last = _round, Phase = phase, DisplayPhase = phase };
            _confirmedReadouts[pending.Receipt] = new(phase, true, false);
            _effectNotices.Add(new(_round, 0, key.Owner.Uin, key.Owner.Index, key.Skill, phase,
                Kind: BroadcastContinuationKind.ContinuousSkill) { ObservedHead = pending.Head });
            _partialCasts.Remove(key);
        }
        foreach(var block in result.Blocks)
        {
            if(block.Value is BuffAffect b){Buff(b,order);continue;}
            if(block.Value is not AttackResInfo a)continue;order++;
            if (_cutoff?.UnreachedHead(order) == true) continue;
            int weatherBefore = weatherAtBlock;
            if (a.Weather != 0) weatherAtBlock = a.Weather;
            var p=new Pet(a.OffenseId,a.OffenseIndex);if(!Known(p.Uin))continue;
            // wire换宠头的OffenseIndex可以已经是新位（lies-theatre R51）；只拒已确认的迟到旧边界。
            if(a.SkillType==2&&(!AcceptSwap(p.Uin,p.Index,a.SkillId)
                ||model.AttackActiveIndex(a,p.Uin,_field.GetValueOrDefault(p.Uin))!=a.SkillId))continue;
            string signature=JsonSerializer.Serialize(a);int occurrence=occurrences.GetValueOrDefault(signature);occurrences[signature]=occurrence+1;
            if (_appliedEffects.Contains((signature, occurrence)) && HasSongSpeedBoost(a))
                (repeatedSpeedBoosts ??= new()).Add((a, order));
            if(_confirmedReadouts.TryGetValue((signature,occurrence),out var frozen))
            {
                _readouts[(order,p,a.SkillId)]=frozen;
                if (frozen.SongSpeedSnapshot)
                {
                    _repeatedSongSpeedOrders.Add(order);
                    // 同一补帧也可重带此前的主招；其同位速度增量同样只落一次。
                    if (repeatedSpeedBoosts is not null)
                        foreach (var (head, boostOrder) in repeatedSpeedBoosts)
                            if (head.OffenseId == p.Uin && head.OffenseIndex == p.Index)
                                _repeatedSongSpeedOrders.Add(boostOrder);
                }
                continue;
            }
            // 回执中的自返PP、小额回血或先手位归位继续落模，但这些尾头没有对应招式的独立执行。
            bool songSpeedSnapshot = IsSongSpeedSnapshot(a, actions.Take(order - 1));
            if (songSpeedSnapshot || CraneResonanceMechanics.IsWaveStageResetSnapshot(a) || IsRampartSnapshot(a)
                // 平波空通知不执行连段；真实先手减疗的收尾由琴澜鸣鹤的窗口单独播报。
                || a is { SkillId: CraneResonanceMechanics.Wave, SkillType: 5, IsMiss: false, AttackAffects.Count: 0 }
                // 暗殒灭的易伤持续至目标换下。空通知不能抢先占用本轮固伤段的播报位置。
                || a is { SkillId: SpiritLureMechanics.Ruin, SkillType: 5, IsMiss: false, AttackAffects.Count: 0 })
            {
                var snapshotReadout = new Readout(0, true, false, Suppress: true, SongSpeedSnapshot: songSpeedSnapshot);
                _readouts[(order,p,a.SkillId)] = snapshotReadout;
                _confirmedReadouts[(signature, occurrence)] = snapshotReadout;
                goto ApplyEffects;
            }
            bool onField=_field.GetValueOrDefault(p.Uin)==p.Index&&_hp.GetValueOrDefault(p)>0;
            // 灼霞的段数沿用原周期，各段的效果随当时形态变化。按块处理，同轮换形前的回执不能倒推。
            if (onField && DawnGuardMechanics.AwakeningChange(a, _catalog) is bool awakened
                && _cycles.TryGetValue((p, 2106), out var scorch))
                _cycles[(p, 2106)] = scorch with { ScorchDeletesPp = !awakened };
            // 正式空首头先记候选，续段须按各技能收到独立效果或专属条件回执。
            bool completeRound = result.CombatResInfo is { Finished: 0 };
            bool emptyOpening = completeRound && onField && IsEmptyOpeningSkill(a.SkillId) && HasEmptyExecutionHead(a)
                && Known(a.DefenseId) && a.DefenseId != p.Uin && _field.GetValueOrDefault(a.DefenseId) == a.DefenseIndex
                && _hp.GetValueOrDefault(new(a.DefenseId, a.DefenseIndex)) > 0 && !_actors.ContainsKey(p.Uin)
                && actions.Count(x => x.OffenseId == p.Uin && x.SkillType is >= 1 and <= 4) == 1
                && !(_cycles.TryGetValue((p, a.SkillId), out var priorOpening) && priorOpening.Last + 1 >= _round
                    && ContinuationKnowledge.BySkill.TryGetValue(a.SkillId, out var priorDefinition)
                    && !Expired(priorOpening, priorDefinition))
                // 153605 R5 / 193257 R43：新上场、非龙阵、双方全免下的唯一空首头。
                && (a.SkillId != DragonSlayer || weatherBefore != 10 && _entryRounds.TryGetValue(p, out uint entered)
                    && entered + 1 >= _round && a is { Weather: 0, SkillBgFlag: 0, MyImdebuff: 0 }
                    && (a.MyImbuff & a.OtherImbuff & 0x8000) != 0);
            if (emptyOpening) _knownEmptyStarts.Add(a);
            // 211959 R2、222029 R1：精力门槛均未触发，空首段仍实收六轮冰雹和双免。
            if (completeRound && onField && a.AttackAffects.Count == 0 && (HasSnowHeartOpening(a) || HasSandstormOpening(a))
                && !_actors.ContainsKey(p.Uin) && actions.Count(x => x.OffenseId == p.Uin && x.SkillType is >= 1 and <= 4) == 1)
                _knownEmptyStarts.Add(a);
            bool pp=CombatModel.IsPpOnlySupplement(a),executed=Executed(a)||ConfirmedExecution(a);
            // 201158 R11：PP药的绝对数组也是正式行动。纯PP过滤只由技能分支处理。
            bool formal = !_knownTimedContinuations.Contains(a) && (a.SkillType is >= 2 and <= 4 || EligiblePrimary(a));
            if (formal && AcceptedAction(a) && _receivedChoice is { } choice && choice.Owner == p && choice.Skill == a.SkillId
                && _actors.TryGetValue(p.Uin, out var earlier) && earlier.Pet == p && earlier.Type == 1)
                _actors[p.Uin] = (p, a.SkillId, a.SkillType);
            else if(formal)_actors.TryAdd(p.Uin,(p,a.SkillId,a.SkillType));
            bool selectedFormal=formal&&_actors.GetValueOrDefault(p.Uin)==(p,a.SkillId,a.SkillType);
            if (selectedFormal && onField && executed && a is { SkillId: FlightDanceMechanics.BreakDance, SkillType: 1 }
                && !pp) _cycles.Remove((p, FlightDanceMechanics.Dance));
            if (selectedFormal && onField && a is { SkillId: SpringWater, SkillType: 1, IsMiss: false }
                && (a.MyImbuff & 0x8000) != 0 && a.AttackAffects.Any(f => f.Id == p.Uin && f.Index == p.Index
                    && f.HpVar is { HitTimes: > 0, HpV: > 0 }))
                _springWaterStarts[p] = _round;
            if(a.SkillType==2&&a.SkillId is >=1 and <=6)Enter(p.Uin,(byte)a.SkillId);
            if(a.SkillType is 1 or 5&&ContinuationKnowledge.BySkill.TryGetValue(a.SkillId,out var definition)
                &&(onField||definition.OffField&&_hp.GetValueOrDefault(p)>0&&_cycles.ContainsKey((p,a.SkillId))))
            {
                var key=(p,a.SkillId);_cycles.TryGetValue(key,out var cycle);
                // 124046 R4：鸣钟三段已完，收尾块可同时携带展诗的回血和全队HP快照。
                if (!fled && onField && a is { SkillId: FoxBell, SkillType: 5, IsHurt: true, IsMiss: false }
                    && FoxBellClosingDue(cycle))
                {
                    CloseFoxBell(p, order);
                    _confirmedReadouts[(signature, occurrence)] = _readouts[(order, p, FoxBell)] = new(0, true, false, Suppress: true);
                    goto ApplyEffects;
                }
                bool otherPrimary=_actors.TryGetValue(p.Uin,out var selected)&&(selected.Pet!=p||selected.Skill!=a.SkillId||selected.Type!=1)
                    ||actions.Any(x=>x.OffenseId==p.Uin&&x.OffenseIndex==p.Index&&x.SkillId!=a.SkillId&&EligiblePrimary(x));
                bool selectedOther = OtherReceivedChoice(a);
                otherPrimary |= selectedOther || StarFollowup(a,actions);
                if (cycle is null && selectedOther && executed && _missedOpenings.TryGetValue(key, out uint missedAt)
                    && missedAt + 1 == _round && definition.Clock == ContinuationClock.ObservedExecutions
                    && !definition.KeepOnRecast && !definition.CompletesPending && !DistinctStartReceipt(a) && !Spent(a)
                    && actions.Count(x => x.OffenseId == p.Uin && x.OffenseIndex == p.Index && x.SkillId == a.SkillId
                        && x.SkillType is 1 or 5) == 1
                    && (a.SkillType == 1 && definition.FixedLength >= 2 || a.AttackAffects.Any(e => !e.IsPp
                        && e.Id == a.DefenseId && e.Index == a.DefenseIndex && e.HpVar is { HitTimes: > 0, HpV: < 0 })))
                {
                    cycle = new(missedAt, missedAt, 1);
                    _missedOpenings.Remove(key);
                }
                bool counted=Counted(definition);
                bool expired=cycle is not null&&Expired(cycle,definition);
                bool isolatedCarry=cycle is not null&&!expired&&RefundWithoutSelection(a,p,cycle,definition,_round);
                // 本轮确认选了别招时，即使只先收到天地同寿的旧段，也沿用已建立的周期。
                otherPrimary |= a.SkillId == HeavenAndEarth && p.Uin == model.MyUin
                    && cycle is not null && !expired && model.ContinuationActions.ConfirmedOtherSkill(_round, p.Index, a.SkillId);
                bool spent=!isolatedCarry&&Spent(a);
                bool blockedRainbowCarry = a is { SkillId: FrostRainbow, SkillType: 1 } && p.Uin == model.MyUin
                    && p.Index == _confusionBlockedSlot && cycle is { Uncertain: false } && !expired && cycle.Last + 1 == _round
                    && !spent && !model.ContinuationActions.HasSelection(_round, p.Index, a.SkillId);
                var history = _lastExecution.GetValueOrDefault(key);
                bool precedingExecution = _round > 1 && (history.Last + 1 == _round || history.Last == _round && history.Previous + 1 == _round);
                bool blockedFollowup = executed && definition.Clock == ContinuationClock.ObservedExecutions && precedingExecution
                    && !spent && !StartReceipt(a) && ControlEvidence.BlocksSelection(a);
                if (a.SkillId is 2279 or 3700 or DataComputationMechanics.Structure && executed)
                {
                    bool opening = HasControlOrigin(a, actions, order, p);
                    bool pairedStructure = a.SkillId == DataComputationMechanics.Structure
                        && actions.Any(x => x.OffenseId == p.Uin && x.OffenseIndex == p.Index
                            && x is { SkillType: 1, SkillId: DataComputationMechanics.Iterate, IsMiss: false }
                            && x.AttackAffects.Any(f => f.Id == x.DefenseId && f.Index == x.DefenseIndex && f.IsPp));
                    if (opening || StartReceipt(a) || spent)
                    {
                        _controlOrigins[key] = (_round, _round);
                        blockedFollowup = false;
                    }
                    else if (_controlOrigins.TryGetValue(key, out var origin) && origin.Last + 1 == _round
                        && _round - origin.Start < definition.MaximumLength && (blockedFollowup || pairedStructure || otherPrimary || a.SkillType == 5))
                    {
                        _controlOrigins[key] = (origin.Start, _round);
                        if (blockedFollowup || pairedStructure)
                        {
                            int previousPhase = (int)(_round - origin.Start);
                            cycle = new(origin.Start, _round - 1, previousPhase, DisplayPhase: previousPhase);
                            expired = false;
                            otherPrimary |= pairedStructure;
                        }
                    }
                }
                bool controlledCarry = blockedFollowup && cycle is { Uncertain: false, ProvisionalOpening: false }
                    && cycle.Last + 1 == _round && !expired;
                if (executed && history.Last != _round) _lastExecution[key] = (_round, history.Last);
                // 全库按已核完整原文限制接收者、槽位及有效阶段；只有实际PP增加才算回执。
                // 已配对的主动请求可建立原文明示的蓄力空首段；普通孤立快照不能建链。
                var refund=pp&&cycle is not null&&!expired&&(otherPrimary||a.SkillType==5||isolatedCarry)?RefundReceipt(a,definition,cycle):null;
                bool ppCarry=refund is not null || pp&&isolatedCarry
                    // 150410 R21：流辉为本轮主动，旧灼霞只删了目标PP，仍是自身第2段。
                    || pp && a.SkillId == 2106 && cycle is not null && !expired && !AcceptedAction(a)
                        && (otherPrimary || a.SkillType == 5)
                        && (PpChanged(a, new(a.DefenseId, a.DefenseIndex), decrease: true)
                            // 222643 R4/R5：原目标四槽已经全空，仍收到独立灼霞头与该目标的完整删PP回执。
                            || completeRound && cycle.Last + 1 == _round && !cycle.Uncertain
                                && cycle.ScorchDeletesPp && cycle.ScorchTarget == new Pet(a.DefenseId, a.DefenseIndex)
                                && _field.GetValueOrDefault(a.DefenseId) == a.DefenseIndex
                                && a is { SkillType: 1, Weather: 0, SkillBgFlag: 0, IsHurt: true, IsMiss: false }
                                && a.AttackAffects.All(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex
                                    && f.PpVar.Length == 4 && f.PpVar.All(value => value == 0)));
                if(pp&&!ppCarry&&!a.IsMiss&&!ConfirmedExecution(a))
                {
                    _readouts[(order,p,a.SkillId)]=new(0,false,false,Suppress:true);
                    goto ApplyEffects;
                }
                // 101923 R11：瞬间萌化先出手，柠檬旧段虽只有空type1头，仍实收同位、全免和IsHurt。
                bool emptyLemonCarry = TwinIceMechanics.HasEmptyLemonCarryReceipt(a)
                    && cycle is { Uncertain: false } && !expired && !AcceptedAction(a) && otherPrimary;
                // 160055 R25：先由青霄松风回满，独立飞宇次段只剩实收空头。
                bool emptyCloudCarry = completeRound && a.SkillId == FlyingCloud && HasEmptyExecutionHead(a)
                    && cycle is { ProvisionalOpening: false, Uncertain: false } && !expired && cycle.Last + 1 == _round
                    && otherPrimary && _actors.ContainsKey(p.Uin) && !AcceptedAction(a)
                    && Find(p) is { MaxHp: > 0 } flyingCaster && _hp.GetValueOrDefault(p) == flyingCaster.MaxHp;
                // 181204-battle-b18e90 R2/R3：草之守护1878首段经选招回执建立3段周期后，后续两段常只有
                // 空type1头（仅IsHurt、无效果明细）；本轮另选了别招 + 旧周期相邻轮，仍占第2/3段。
                bool emptyGrassGuardCarry = completeRound && a.SkillId == GrassGuard && HasEmptyExecutionHead(a)
                    && cycle is { ProvisionalOpening: false, Uncertain: false } && !expired && cycle.Last + 1 == _round
                    && otherPrimary && !AcceptedAction(a) && a is { Weather: 0, SkillBgFlag: 0 };
                // 102129 R42/R43：已选金石的正式空首段；次轮选择破云穿空并实收其回执，金石再出空头。
                bool emptyStoneCarry = a.SkillId == StoneChime && selectedOther && HasEmptyExecutionHead(a)
                    && cycle is { Phase: 1, Uncertain: false } && cycle.Last + 1 == _round && !expired;
                // 2385/1960/2856/1818 的本回合效果可以为空，只有已证旧段与相应回执才占轮次。
                bool emptyObservedCarry = completeRound && HasEmptyExecutionHead(a)
                    && cycle is { Uncertain: false } && !expired && cycle.Last + 1 == _round
                    && otherPrimary && !AcceptedAction(a) && a is { Weather: 0, SkillBgFlag: 0 }
                    && (a.SkillId == SnowHeart && a.MyImdebuff == 1 && (a.MyImbuff & 0x8000) != 0
                        || a.SkillId == RainSway && a.OtherImdebuff == 1
                        || a.SkillId == FarCloud && FarCloudHasZeroDamage(a)
                        // 225128 R4：前三段已执行，用药后收到无伤害的第四段，仍保持免异常。
                        || a.SkillId == FlightDanceMechanics.Dance && cycle.Phase == 3 && cycle.Start + 3 == _round
                            && (a.MyImbuff & 0x8000) != 0
                        || a.SkillId == BudBarrier && cycle.EmptyFollowupHasOrigin && a.MyProxy == 100);
                // 133452 R4/R5、R11、R13/R14：只有旧沙石暴头，无需本侧另一次主动。
                bool sandstormCarry = completeRound && cycle is { EmptyFollowupHasOrigin: true, Uncertain: false }
                    && !expired && cycle.Last + 1 == _round && !AcceptedAction(a) && !spent
                    && a is { SkillId: Sandstorm, SkillType: 1, Weather: 0, SkillBgFlag: 0 }
                    && weatherBefore == 18
                    && CanObserveSandstormImpact(a);
                // 193257 R44：先开龙阵再收到旧段回血；153605 R6/R7 无龙阵，空段只提升威力。
                bool dragonCarry = completeRound && cycle is { Uncertain: false } && !expired && cycle.Last + 1 == _round
                    && otherPrimary && _actors.ContainsKey(p.Uin) && !AcceptedAction(a)
                    && a is { SkillId: DragonSlayer, SkillType: 1, Weather: 0, SkillBgFlag: 0, IsHurt: true, IsMiss: false }
                    && (weatherBefore == 10 ? a.AttackAffects.Any(effect => effect.Id == p.Uin && effect.Index == p.Index
                            && !effect.IsPp && effect.HpVar is { HitTimes: 1, HpV: 50 })
                        : HasEmptyExecutionHead(a) && a.MyImdebuff == 1 && (a.MyImbuff & 0x8000) != 0);
                executed |= ppCarry || emptyLemonCarry || emptyCloudCarry || emptyGrassGuardCarry || emptyStoneCarry || emptyObservedCarry || sandstormCarry || dragonCarry;
                // 湮沦续段有对手固伤和自己回血，或末段相邻队友降闪避。复用魔能计数的证据判定。
                bool tideCarry = a.SkillId == PandoraTorrentMechanics.Skill && cycle is { Phase: 1 or 2 }
                    && cycle.Last + 1 == _round && !spent && !AcceptedAction(a) && !a.IsMiss
                    && PandoraMechanics.ObservedTorrentContinuation(model.State, a, p.Uin == model.MyUin ? 0 : 1, cycle.Phase, out _);
                bool verifiedOpeningCarry = tideCarry || dragonCarry || a.SkillId is (FlyingCloud or LuckyDivination)
                    && cycle is { ProvisionalOpening: true } && cycle.Last + 1 == _round
                    && otherPrimary && !AcceptedAction(a) && !a.IsMiss && HasFollowupDamage(a);
                bool carry=a.SkillType==5||_knownTimedContinuations.Contains(a)||otherPrimary||tideCarry||isolatedCarry||blockedRainbowCarry||controlledCarry||sandstormCarry||HasWaveFollowup(a)
                    ||(definition.ControlPause||definition.CompletesPending)&&cycle is not null&&!spent&&!AcceptedAction(a);
                // 暗殒灭主动必中，窗口内单独收到的闪避也能确认该回合的续段。
                if (a.SkillId == SpiritLureMechanics.Ruin && a.IsMiss && cycle is not null && cycle.Start < _round
                    && !expired && !spent && !AcceptedAction(a)) carry = true;
                carry |= DawnDrain(a);
                bool start=!blockedFollowup&&executed&&a.SkillType==1&&selectedFormal&&!otherPrimary&&(cycle is null||StartReceipt(a)||spent||expired);
                bool qiYun = a.SkillId == CombatRules.QiYunSkill;
                if (!fled && a.SkillId == FoxBell && start) CloseFoxBell(p, order - 1);
                // 100824 R3/R9：别招之后的同源空头是远举第二段的收尾，编号沿用上一轮。
                if (!fled && a is { SkillId: FarCloud, SkillType: 5, IsHurt: true, IsMiss: false, AttackAffects.Count: 0 }
                    && TakeFarCloudEnding(p, order, roundClosed: false) is { } ending)
                    _effectNotices.Add(ending);
                if (qiYun && cycle is not null)
                {
                    start &= StartReceipt(a) || spent;
                    carry |= !start && !expired && executed;
                    if (!fled && (a is { SkillType: 5, IsHurt: true, IsMiss: false, AttackAffects.Count: 0 } || start))
                        CloseQiYun(p, cycle);
                }
                // 空防控快照不会推进连段，也不从其免疫掩码反推气蕴长度。
                if (qiYun && !start && (!executed || expired))
                {
                    _readouts[(order,p,a.SkillId)] = new(0,true,false,Suppress:true);
                }
                // 182925 R6：羲庭的无增量收尾不占执行段，即使前情没收全也不播空续段。
                else if(a.SkillType==5&&(!executed&&(expired||a.SkillId==2683)
                    || a.SkillId==Sandstorm&&a.AttackAffects.Count==0&&(cycle is null||expired)))
                {
                    // 静默与周期到期独立。只有已证周期后的无效果空头标记到期。
                    bool end = expired && !executed && cycle is { ProvisionalOpening: false, Uncertain: false }
                        && a.AttackAffects.Count == 0;
                    _readouts[(order,p,a.SkillId)]=new(0,true,false,End:end,Suppress:true);
                }
                else if (FrostFinal(a) && !AcceptedAction(a))
                {
                    // 青霜的两队精力与自身回复100同在这一块，足以独立认出第三段。
                    _cycles[key] = new(_round, _round, 3, DisplayPhase: 3, Ended: true);
                    _readouts[(order,p,a.SkillId)] = new(3, true, false);
                }
                else if (FoxBellFinal(a,cycle,_round) && !AcceptedAction(a))
                {
                    // 鸣钟第2条：末段实降本方物攻并召雷暴6轮。同轮七控不能替代这次攻击。
                    // 下一轮仍可单独收到隐式收尾。
                    _cycles[key] = new(cycle?.Start ?? _round, _round, 3, DisplayPhase: 3);
                    _readouts[(order,p,a.SkillId)] = new(3,true,false);
                }
                else if(start&&definition.KeepOnRecast&&cycle is not null&&!expired)
                    _readouts[(order,p,a.SkillId)]=new(0,false,false); // 诸神泣血：窗口内重施不刷新原周期。
                else if(start&&definition.CompletesPending&&cycle is not null&&!expired&&cycle.Start<_round)
                {
                    // 识破的改变后效果、催眠尾巴的再次主动：本次结算完成原有第二阶段。
                    int phase=cycle.Last==_round?cycle.DisplayPhase:cycle.Phase+1;
                    _cycles[key]=cycle with{Last=_round,Phase=phase,DisplayPhase=phase};
                    _readouts[(order,p,a.SkillId)]=new(phase,false,false);
                }
                else if(start)
                {
                    int? length = !qiYun ? null : qiYunLength is not null ? qiYunLength(a)
                        : GangQiPolicy.QiYunLength((p.Uin == model.MyUin ? model.RivalSpirits : model.MySpirits).Sum(sp => sp.GangB));
                    cycle=new(_round,_round,1,Ended:StarEnding(a),QiYunLength:length,ShieldedRainbow:a is { SkillId: 3633, Weather: 100, MyProxy: > 0, IsMiss: false },
                        ProvisionalOpening:emptyOpening&&!AcceptedAction(a), EmptyFollowupHasOrigin:HasSandstormOpening(a)||HasBudBarrierOpening(a),
                        ScorchTarget:a.SkillId == 2106 ? new(a.DefenseId,a.DefenseIndex) : null,
                        ScorchDeletesPp:IsDawnPpOpening(a), UnmeasuredEarthPp:UnmeasuredEarthCost(a, actions, p, cycle, expired, spent));
                    _cycles[key]=cycle;
                    _readouts[(order,p,a.SkillId)]=new(1,false,false,
                        ObservedDamageWithoutOrigin:cycle.UnmeasuredEarthPp.HasValue ? SingleTargetLoss(a) : null);
                }
                else if(cycle is not null&&executed&&carry&&!expired&&(!cycle.ProvisionalOpening||verifiedOpeningCarry))
                {
                    int phase=counted&&!qiYun?cycle.Phase+(_round>cycle.Last?1:0):(int)(_round-cycle.Start)+1;
                    bool uncertain=cycle.Uncertain || EarthCostHiddenByRefill(a, actions, p, cycle);
                    if(cycle.Last==_round)phase=cycle.DisplayPhase;
                    int completed=definition.Clock==ContinuationClock.SuccessfulHits&&a.IsMiss?cycle.Phase:phase;
                    cycle=cycle with{Last=_round,Phase=completed,DisplayPhase=phase,Uncertain=uncertain,UnmeasuredEarthPp=null,
                        Ended=refund?.EndsCycle==true || StarEnding(a) || a is { SkillId: 3805, Weather: 16, SkillBgFlag: 6, IsMiss: false },
                        ProvisionalOpening=false};
                    _cycles[key]=cycle;
                    _readouts[(order,p,a.SkillId)]=new(uncertain?0:phase,true,uncertain,
                        ObservedDamageWithoutOrigin:uncertain && a.SkillId == 2041 ? SingleTargetLoss(a) : null);
                }
                else if(cycle is not null&&cycle.Last==_round&&executed)
                    _readouts[(order,p,a.SkillId)]=new(cycle.Uncertain?0:cycle.DisplayPhase,cycle.DisplayPhase>1||carry,cycle.Uncertain);
                // 控制已经生效，但录像缺少连段起点时，不能凭旧的段数报出主动或编造编号。
                else if(blockedFollowup && definition.MaximumLength == 2)
                {
                    // 只有两个回合的技能一旦证实自动带出，编号就只能是 2。
                    _cycles[key] = new(_round - 1, _round, 2, DisplayPhase: 2);
                    _readouts[(order,p,a.SkillId)] = new(2,true,false);
                }
                else if(blockedFollowup)_readouts[(order,p,a.SkillId)]=new(0,true,true,Suppress:true);
                else if(carry)_readouts[(order,p,a.SkillId)]=new(0,true,true);
                else if (result.CombatResInfo is null && _cutoff?.Interrupted != true && onField && p.Uin == model.MyUin
                    && cycle is { Uncertain: false, ProvisionalOpening: false } && cycle.Last + 1 == _round && !expired
                    && a.SkillType == 1 && executed && !spent && !StartReceipt(a)
                    && model.ContinuationActions.RequestedOtherSkill(_round, p.Index, a.SkillId)
                    && definition.Clock == ContinuationClock.ObservedExecutions && !qiYun
                    && !definition.KeepOnRecast && !definition.CompletesPending)
                {
                    _partialCasts.TryAdd(key, new(cycle, (signature, occurrence), a));
                    _readouts[(order,p,a.SkillId)] = new(0,true,true,Suppress:true);
                }
                else if(cycle is not null&&executed)
                    _readouts[(order,p,a.SkillId)]=new(0,false,true); // 这里不能给段号。主动与独立结算仍由各自的回执判定。
                if(definition.Clock==ContinuationClock.Unknown&&(executed||carry))
                    _readouts[(order,p,a.SkillId)]=new(0,carry,true,Suppress:_readouts.GetValueOrDefault((order,p,a.SkillId)).Suppress);
                bool retainMiss = definition.FirstMiss == ContinuationFirstMiss.Continue || HasSandstormOpening(a) || CloudOpening(a);
                if (start)
                {
                    _missedOpenings.Remove(key);
                    if (a.SkillId == 2443)
                        retainMiss = a.Weather == 22 && a.SkillBgFlag == 6 && weatherBefore != 22;
                    if (a.SkillId == 3242 && completeRound)
                    {
                        var rival = actions.Where(x => x.OffenseId == a.DefenseId && x.OffenseIndex == a.DefenseIndex
                            && EligiblePrimary(x)).Take(2).ToArray();
                        if (rival.Length == 1)
                        {
                            int rivalOrder = Array.IndexOf(actions, rival[0]) + 1;
                            if (_cutoff?.AllowsCast(rivalOrder, rival[0].OffenseId, rival[0].OffenseIndex, rival[0].SkillId) != false)
                            {
                                if (_catalog?.Skill(rival[0].SkillId)?.DamageType == 3) _earnedExtraTurn.Add(p);
                                retainMiss = _earnedExtraTurn.Contains(p) && order < rivalOrder;
                            }
                        }
                    }
                }
                if (a.IsMiss && (a.SkillId == 140 || start && _cycles.GetValueOrDefault(key)?.Start == _round && !retainMiss))
                {
                    _cycles.Remove(key);
                    if (start && (definition.FirstMiss == ContinuationFirstMiss.Unknown || a.SkillId == 1868)
                        && (StartReceipt(a) || spent))
                        _missedOpenings[key] = _round;
                }
                if(_readouts.TryGetValue((order,p,a.SkillId),out var confirmed)&&!confirmed.Unknown)
                    _confirmedReadouts[(signature,occurrence)]=confirmed;
            }
            ApplyEffects:
            // 重包中的旧主动PP快照不能将已确认的返PP倒写回旧值。
            if(!_appliedEffects.Add((signature,occurrence)))continue;
            foreach(var f in a.AttackAffects)
            {
                var target=new Pet(f.Id,f.Index);
                f.RecordPp(_pps, target);
                if(f.HasHpReceipt())Hp(target,f.HpVar.HpLeft,order,f,a);
                if(f.HasAllHp)for(int i=0;i<f.AllSpiritsHp.Count;i++)Hp(new(f.Id,(byte)(i+1)),f.AllSpiritsHp[i],order,f,a,team:true);
            }
        }
        // 完整实收的下一自然轮可关闭连段，防控结算另按规则层的时钟播报。
        if (_cutoff?.Interrupted != true && !fled && result.CombatResInfo is not null && actions.Any(a => a.SkillType is >= 1 and <= 3))
            foreach (var (key, cycle) in _cycles.Where(x => x.Key.Item2 == CombatRules.QiYunSkill).ToArray())
                CloseQiYun(key.Item1, cycle);
        // 222325 R5 已带出第3段，R6 的完整回合只含展诗与对方动作，没有鸣钟收尾块。
        if (_cutoff?.Interrupted != true && !fled && result.CombatResInfo is not null && (!battleEnded || actions.Length > 0))
            foreach (var (owner, index) in _field)
                CloseFoxBell(new(owner, index), order);
        if (!fled && (!battleEnded || actions.Any(a => a.SkillType is 1 or 3 or 5)))
            _effectNotices.AddRange(FarCloudEndings(order, roundClosed: battleEnded));
        if(battleEnded){_cycles.Clear();_missedOpenings.Clear();_partialCasts.Clear();_earnedExtraTurn.Clear();_receivedChoice=null;_springWaterStarts.Clear();}
    }

    // 没有单独的到期头时，已出别招或用药即可确认。仅收到对方动作时等选招阶段或下一轮，
    // 让同轮后到的主动远举先重开周期；缺失第2段、离场和阵亡都没有可收尾的来源。
    internal IEnumerable<ContinuationEffectNotice> ConfirmFarCloudEndings() => FarCloudEndings(0, roundClosed: true);

    private IEnumerable<ContinuationEffectNotice> FarCloudEndings(int order, bool roundClosed)
    {
        if (!_hasRoundResult || _cutoff?.Interrupted == true) yield break;
        foreach (var (owner, index) in _field)
            if (TakeFarCloudEnding(new(owner, index), order, roundClosed) is { } ending)
                yield return ending;
    }

    private bool FarCloudEndingDue(Cycle? cycle) =>
        cycle is { Phase: 2, Uncertain: false, Ended: false } && cycle.Last + 1 == _round;

    private bool FoxBellClosingDue(Cycle? cycle) => cycle is
        { Phase: TimedEffectBroadcastPolicy.FoxBellImplicitSettlements, Uncertain: false } && cycle.Last + 1 == _round;

    private void CloseFoxBell(Pet source, int order)
    {
        var key = (source, FoxBell);
        if (!_cycles.TryGetValue(key, out var cycle) || cycle.Ended || !FoxBellClosingDue(cycle)
            || _field.GetValueOrDefault(source.Uin) != source.Index
            || _hp.GetValueOrDefault(source) <= 0) return;
        _cycles[key] = cycle with { Ended = true };
        _effectNotices.Add(new(_round, order, source.Uin, source.Index, FoxBell, cycle.Phase));
    }

    private ContinuationEffectNotice? TakeFarCloudEnding(Pet pet, int order, bool roundClosed)
    {
        var key = (pet, FarCloud);
        if (!_cycles.TryGetValue(key, out var cycle) || !FarCloudEndingDue(cycle)) return null;
        var actor = _actors.GetValueOrDefault(pet.Uin);
        if (actor.Pet == pet && actor.Type == 1 && actor.Skill == FarCloud
            || pet.Uin == model.MyUin && model.ContinuationActions.Matches(_round, pet.Index, FarCloud)) return null;
        if (!roundClosed && (actor.Pet != pet || actor.Type is not (1 or 3))) return null;
        _cycles[key] = cycle with { Ended = true };
        return new(_round, order, pet.Uin, pet.Index, FarCloud, cycle.Phase);
    }

    private void CloseQiYun(Pet pet, Cycle cycle)
    {
        if (cycle.Ended || cycle.QiYunLength is not int length || cycle.Phase != length || cycle.Last + 1 != _round
            || cycle.Start + length != _round || _field.GetValueOrDefault(pet.Uin) != pet.Index
            || _hp.GetValueOrDefault(pet) <= 0) return;
        _cycles[(pet, CombatRules.QiYunSkill)] = cycle with { Ended = true };
    }

    internal IEnumerable<ContinuationEffectNotice> EffectNotices(uint round) => _effectNotices.Where(n => n.Round == round);

    internal bool SkipRepeatedSongSpeed(int order) => _repeatedSongSpeedOrders.Contains(order);

    internal int RemainingQiYun(uint owner, byte index) =>
        _cycles.GetValueOrDefault((new(owner, index), CombatRules.QiYunSkill)) is { QiYunLength: int length, Ended: false } cycle
            ? Math.Max(0, length - (int)(_round - cycle.Start) - 1) : 0;
    public SkillCastEvent WithReadout(SkillCastEvent cast)
    {
        if(cast.IsImplicitExpiry||cast.Round!=_round||!_readouts.TryGetValue((cast.Order,new(cast.CasterUin,cast.CasterIndex),cast.SkillId),out var r))return cast;
        // 已有专项算法的起点/延长/到期证据优先；全库适配仅补缺口。
        bool explicitPause=ContinuationKnowledge.BySkill.GetValueOrDefault(cast.SkillId)?.ControlPause==true;
        bool qiYun = cast.SkillId == CombatRules.QiYunSkill;
        if(!qiYun&&cast.ImplicitPhase is >0&&(!explicitPause||r.Unknown))return cast;
        return cast with{ImplicitPhase=r.Phase,ImplicitContinuation=r.Carry,ContinuationPhaseUnknown=r.Unknown,IsImplicitExpiry=r.End,
            ShowActivePhase=!qiYun,SuppressContinuationCast=r.Suppress,ObservedDamageWithoutOrigin=r.ObservedDamageWithoutOrigin,
            ContinuationKind=r.Carry&&(qiYun||cast.SkillId==IceAndSnow)?BroadcastContinuationKind.ContinuousSkill:cast.ContinuationKind};
    }
    public bool IsConfirmedContinuation(AttackResInfo action,int order) =>
        _readouts.TryGetValue((order,new(action.OffenseId,action.OffenseIndex),action.SkillId),out var r)&&r.Carry&&!r.Unknown&&r.Phase>0;

    internal bool IsConfirmedTorrentFinal(AttackResInfo action, int order) =>
        action is { SkillId: PandoraTorrentMechanics.Skill, IsMiss: false, AttackAffects.Count: > 0 }
        && _readouts.GetValueOrDefault((order, new(action.OffenseId, action.OffenseIndex), action.SkillId))
            is { Phase: 3, Carry: true, Unknown: false, Suppress: false, End: false };

    internal bool IsConfirmedOpening(AttackResInfo action, int order) =>
        _readouts.GetValueOrDefault((order, new(action.OffenseId, action.OffenseIndex), action.SkillId))
            is { Phase: 1, Carry: false, Unknown: false, Suppress: false };

    // 只用于找回受控连段的起点。别让这些读数改变全场一般招式的先后手。
    private bool HasControlOrigin(AttackResInfo a, AttackResInfo[] actions, int order, Pet source)
    {
        if (a.SkillType != 1 || a.IsMiss) return false;
        if (a.SkillId == DataComputationMechanics.Structure)
        {
            // 181336 R13：结构转换命中后从零获得护盾；后续回合只打伤害。
            if (a.MyProxy == 0 || !a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HpVar.HpV < 0)) return false;
            for (int i = order - 2; i >= 0; i--)
            {
                var prev = actions[i];
                if (prev.OffenseId == source.Uin && prev.OffenseIndex == source.Index) return a.MyProxy > prev.MyProxy;
                if (prev.DefenseId == source.Uin && prev.DefenseIndex == source.Index) return a.MyProxy > prev.OtherProxy;
            }
            return Find(source) is { FieldStatusKnown: true } pet && a.MyProxy > pet.Proxy;
        }
        if (a.SkillId == Maze) return MazeOpening(a);
        // 断彖首段返 PP 后造成伤害。
        return a.AttackAffects.FirstOrDefault() is { IsPp: true } refund && refund.Id == source.Uin && refund.Index == source.Index
            && a.AttackAffects.Any(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex && f.HpVar.HitTimes > 0);
    }

    internal bool IsPpNeutralContinuation(AttackResInfo action, int order) =>
        IsConfirmedContinuation(action, order) && ContinuationKnowledge.BySkill.GetValueOrDefault(action.SkillId)
            is { OwnPpCost: false, Refunds.Length: 0 };

    // 给另一来源的主动候选排歧，检查本次续段回执或已有周期，不提前推进轮次。
    internal bool HasPriorContinuation(AttackResInfo a,uint round, FightResult? frame = null)
    {
        var p=new Pet(a.OffenseId,a.OffenseIndex);
        if (a.SkillType != 1 || round < _round || round > _round + 1 || _field.GetValueOrDefault(p.Uin) != p.Index
            || _hp.GetValueOrDefault(p) <= 0 || p.Uin == model.MyUin && model.ContinuationActions.Matches(round, p.Index, a.SkillId))
            return false;
        // 平波续段的回血、返自身PP在威力前。先认出该段，避免它把同轮主动浮影挤成隐式结算。
        // 100419 R51：瑰姿先改变芬芳，随后翠芽带回相同天气。不能凭第二块再认一次起手。
        bool repeatedWeather = a is { SkillId: BudPolicy.SproutSkill, Weather: 16, SkillBgFlag: 3 }
            && frame?.Blocks.Select(b => b.Value).OfType<AttackResInfo>().TakeWhile(head => !ReferenceEquals(head,a))
                .Any(head => head.SkillType == 1 && head.SkillId != a.SkillId && head.OffenseId == a.OffenseId
                    && head.OffenseIndex == a.OffenseIndex && head.Weather == a.Weather
                    && head.SkillBgFlag == a.SkillBgFlag && Executed(head)) == true;
        if (frame is not null && a.SkillId == 2106 && DawnResourceStart(a, frame.Blocks.Select(b => b.Value)
            .OfType<AttackResInfo>().SkipWhile(h => !ReferenceEquals(h, a)).Skip(1))) return false;
        if (frame is not null && a.SkillId == DawnGuardMechanics.Cloud && CloudBesideScorch(a, frame.Blocks.Select(b => b.Value)
            .OfType<AttackResInfo>().SkipWhile(h => !ReferenceEquals(h, a)).Skip(1))) return false;
        if (frame is not null && a.SkillId == StarShift && StarFollowup(a,frame.Blocks.Select(b=>b.Value).OfType<AttackResInfo>())) return true;
        return DawnDrain(a) || HasWaveFollowup(a) || _cycles.TryGetValue((p, a.SkillId), out var cycle) && cycle.Start < round
            && ContinuationKnowledge.BySkill.TryGetValue(a.SkillId, out var definition) && !definition.CompletesPending
            && !Expired(cycle, definition, round) && (!Spent(a) || RefundWithoutSelection(a, p, cycle, definition, round))
            && (!DistinctStartReceipt(a) || repeatedWeather) && !CloudOpening(a) && !StarHarmonyOpening(a) && !FrostRestart(a, round);
    }
}
