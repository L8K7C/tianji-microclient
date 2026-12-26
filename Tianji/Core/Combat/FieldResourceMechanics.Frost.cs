namespace Tianji.Core.Combat;

public sealed partial class FieldResourceMechanics
{
    internal const uint FrostDragon = 3447;
    private const uint FrostJudge = 3448;
    private const int SwordCap = 6;
    private const uint SwordStrikeSkill = 4004;
    private readonly record struct SwordReading(uint Round, uint Skill, int? Layers = null, bool Guard = false,
        bool Current = true, string? Source = null);
    private const uint SwordEdgeSkill = 4003;
    private const uint CalmSwordSkill = 4002;
    private const uint SwordDomainSkill = 4005;
    private const ushort SwordTalent = 136;
    // 本地血脉来源，和触发它的主动技能的防控分开。
    internal const uint SwordGuardSource = 0x80010000u | SwordTalent;
    internal const string FrostKey = "field-resource/frost-pact";
    private const int FrostCap = 15, EntryCost = 12, IceElement = 6;
    internal static int FallenIceGain(int count) => count >= 3 ? 2 : count > 0 ? 1 : 0;
    private const string FrostGuard = "冰霜映魄", FrostJade = "碎琼乱玉", FrostRime = "衔溟缀凇";
    internal const string FrostMirror = "裂镜封川", FrostPeak = "断岳凝天";
    internal const uint FrostMirrorRounds = 3;
    private readonly Dictionary<Pet, uint> _frostWindows = new();
    private readonly Dictionary<Pet, FrostPact> _frostPacts = new();
    private readonly Dictionary<Pet, SwordReading> _swordIntentEvidence = new();
    private readonly Dictionary<Pet, SwordReading> _swordQiEvidence = new();
    private readonly Dictionary<Pet, uint> _swordThirdRound = new();
    private readonly HashSet<Pet> _swordOpening = new(), _swordSecond = new();
    private readonly HashSet<uint> _swordTeamKnown = new();
    private readonly Dictionary<Pet, uint> _swordRenew = new();
    private readonly Dictionary<Pet, (uint Skill, uint Until)> _swordGuard = new();
    private readonly Dictionary<Pet, SwordReading> _fallenSwordQi = new();
    private int _frostWeather;

    // 开局血脉编号优先，避免旧图鉴占位名遮掉已觉醒的霜契。
    private static bool CarriesFrostPact(SpiritState pet) => pet.Id == FrostDragon && pet.TalentId != 0
        && pet.TalentLevel > 0 && (pet.TalentId == 137 || Codex.TalentDesc(pet.TalentId)?.Name is null or "" or "霜契");

    private sealed class FrostPact
    {
        private int _low, _high;
        private int? _entryTier, _entryStacks;
        private uint _mirrorStart;
        private uint _jadeRound, _foePowerRound;
        private int _foePower, _recordedPower;
        private bool _priority;
        private bool? _ice = false;
        internal bool? NextMirror = false;

        internal void LoseHistory()
        {
            LoseSkillEvidence();
            _entryTier = _entryStacks = null;
            _mirrorStart = 0;
            _priority = false;
        }

        internal void LoseSkillEvidence()
        {
            _jadeRound = _foePowerRound = 0;
            _recordedPower = 0;
            _low = 0;
            _high = FrostCap;
            _ice = NextMirror = null;
        }

        internal Readout Read() => new(_low, _high, 0, 0);

        internal void Gain(int low, int high)
        {
            _low = Math.Min(FrostCap, _low + low);
            _high = Math.Min(FrostCap, _high + high);
        }

        internal void Leave()
        {
            _jadeRound = _foePowerRound = 0;
            _recordedPower = 0;
            _mirrorStart = 0;
            _priority = false;
            _entryTier = _entryStacks = null;
            // 资料卡没有说明“下次裂镜封川”的预约能否跨换宠。
            if (NextMirror == true) NextMirror = null;
        }

        internal void Enter(bool starter = false)
        {
            // 首发由开局槽决定，替补第一次登场只结算已攒的霜契。
            if (starter) Gain(6, 6);
            _entryStacks = _low == _high ? _low : null;
            static int Tier(int stacks) => stacks >= 12 ? 12 : stacks >= 6 ? 6 : stacks >= 1 ? 1 : 0;
            _entryTier = Tier(_low) == Tier(_high) ? Tier(_low) : null;
            // 冰霜仅免除这次登场扣层，不返还场上补给或吸取 PP 消耗的层数。
            if (_ice != true) _low = Math.Max(0, _low - EntryCost);
            if (_ice == false) _high = Math.Max(0, _high - EntryCost);
            _ice = false;
        }

        internal void NotePower(uint round, int power)
        {
            _foePowerRound = round;
            _foePower = power;
            if (_jadeRound == round) _recordedPower = power;
        }

        internal void Jade(uint round, int depleted, int possible)
        {
            // 新一轮碎琼先消费旧记录。同回合双方可先后出招，也可分批到达。
            _jadeRound = round;
            _recordedPower = _foePowerRound == round ? _foePower : 0;
            if (_ice != false) Gain(_ice == true ? 1 : 0, 1);
            _ice = true;
            if (_high < 6 || possible == 0) return;
            // 跨过 6 层门槛时，未触发分支仍可剩 5 层。自身也算一只。
            int min = Math.Max(0, Math.Max(6, _low) - 4 * (possible + 1));
            if (depleted > 0)
                _high = Math.Max(_low < 6 ? 5 : 0, _high - 4 * (depleted + 1));
            _low = _low < 6 || depleted == 0 ? Math.Min(_low, min) : min;
        }

        internal void UnconfirmedJade(int hp)
        {
            _jadeRound = 0;
            _recordedPower = 0;
            // 125927 R6 只有技能头。两条分支都不会改变的余额可继续显示。
            if (_ice != false) Gain(0, 1);
            if (_ice != true) _ice = null;
            if (_high >= 6) _low = 0;
            if (hp <= 200) Gain(0, 2);
        }

        internal void SpendOverflow(bool overflowReceipt)
        {
            // 断岳的溢出吸取已发生，扣层当刻一定剩12。后续被动加契仍单独结算。
            if (overflowReceipt) { _low = _high = EntryCost; return; }
            _low = Math.Min(EntryCost, _low);
            _high = Math.Min(EntryCost, _high);
        }

        internal bool InMirror(uint round) => _mirrorStart != 0 && round >= _mirrorStart &&
            round - _mirrorStart < FrostMirrorRounds;

        internal void ObserveMove(uint round, bool mirror, bool chosen, bool? power, bool resolved)
        {
            if (chosen && power != false) _priority = false;
            if (!mirror || !resolved) return;
            if (!InMirror(round))
            {
                if (chosen) _mirrorStart = round;
                return;
            }
            if (round - _mirrorStart == FrostMirrorRounds - 1) _priority = true;
        }

        internal void PublishExtras(SpiritState holder, bool onField, uint round)
        {
            void Show(PetMarkDefinition mark, string summary, string tip, int? layers = null) =>
                holder.TalentDisplayMarks[mark.Key] = mark.Create((summary.Length == 0 ? "" : summary + "\n") + tip, summary) with { ResourceLayers = layers };
            if (_ice == true)
            {
                string iceTip = "下次登场保留霜契，消耗冰霜。已有冰霜时再用碎琼乱玉加1层霜契。";
                if (_recordedPower > 0)
                    iceTip += $"\n碎琼乱玉已记录基础威力{_recordedPower}，下次追加对应威力的冰系魔法固伤。";
                holder.TalentDisplayMarks[PetMarkDefinition.FrostIce.Key] =
                    PetMarkDefinition.FrostIce.Create(iceTip, "冰霜") with { ResourceLayers = 1 };
            }
            if (!onField) return;
            if (_entryTier is > 0)
            {
                string entry = _entryStacks is int n ? $"登场{n}层" : $"登场{_entryTier}层档";
                string detail = entry + "，本次增益固定，换下失效。";
                if (_entryStacks.HasValue || _entryTier == 12)
                {
                    int used = Math.Min(_entryStacks ?? 12, EntryCost);
                    int bonus = 80 + 20 * used;
                    detail += $"\n初始护盾{15 * used}，双防各+{bonus}。";
                    if (_entryTier >= 6) detail += $"魔攻+{bonus}。";
                }
                string brief = _entryTier >= 6 ? "免驱" : "";
                if (_entryTier == 12)
                {
                    brief += "·冰化";
                    detail += "\n回复提升20%，对手非主动技能的威力伤害按冰系计算。";
                }
                holder.TalentDisplayMarks[PetMarkDefinition.FrostEntry.Key] =
                    PetMarkDefinition.FrostEntry.Create(detail, brief) with { ResourceLayers = _entryStacks };
            }
            var chain = new List<string>();
            if (InMirror(round)) chain.Add($"裂镜{round - _mirrorStart + 1}/3");
            if (NextMirror == true) chain.Add("裂镜加契");
            if (_priority) chain.Add("先手+1");
            if (chain.Count != 0)
                Show(PetMarkDefinition.FrostChain, string.Join("·", chain),
                    "裂镜封川持续3回合，每段删对手全技能1PP，仅后两段先手再各删1PP，后手减少环境3回合。连段内断岳凝天不封锁技能，衔溟缀凇不额外删全技能PP。"
                    + "\n首段仅在非冰雹天气下按强化后魔攻的5%提升威力，最多100点。"
                    + "\n后两段固伤为对手最大精力的10%＋自身强化后魔攻的5%，上限200点。"
                    + (NextMirror == true ? "\n下次裂镜（含续段）加1层霜契。" : "")
                    + (_priority ? "\n下次主动威力技能先手值+1。" : ""),
                    layers: InMirror(round) ? (int)(round - _mirrorStart + 1) : null);
        }

        internal TalentDisplayMark Mark(bool hasVeil)
        {
            string value = _low == _high ? $"霜契{_low}/15" : "霜契";
            string entry = _entryTier is > 0 ? $"\n上次登场触发{_entryTier}层档及以下效果。" : "";
            // 按当前层数展示基础值。技能结算中还会加契，不能把这些数当作实际伤害或回复。
            string peak = "";
            if (_low == _high)
            {
                int bonus = Math.Min(_low, EntryCost) * 10;
                peak = $"\n按当前层数，断岳凝天威力+{bonus}。";
                if (_low >= 6) peak += $"追加固伤{30 + bonus}点。";
                if (hasVeil) peak += $"\n映魄被动按当前层数基础回复{10 * _low}点精力。";
            }
            else if (hasVeil) peak = "\n映魄被动每层霜契基础回复10点精力。";
            peak += "\n断岳结算时超过12层，消耗溢出霜契，吸取对手本回合技能PP并回复自身首格技能PP。";
            return PetMarkDefinition.FrostPact.Create(value + entry + peak
                + (_ice == true ? "\n持有冰霜，下次登场保留霜契。" : "")
                + (NextMirror == true ? "\n下次裂镜封川额外获得1层霜契。" : "")
                + "\n仅首发登场加6层。先按登场层数触发，再扣最多12层，有冰霜则只消耗冰霜。"
                + "\n1层起护盾15×层数，最多180，双防各加80＋20×层数，最多320。"
                + "\n6层起免疫驱逐，魔攻加80＋20×层数，最多320。"
                + "\n12层起回复提升20%，受到的非主动技能威力伤害转为冰属性。"
                + "\n场下存活时，冰系队友主动使用冰系威力技，固定获得2层霜契。", value) with { ResourceLayers = _low == _high ? _low : null };
        }
    }

    internal static string? FrostSkillName(CombatCatalog? catalog, uint id)
    {
        // 旧库的 BB1–BB5 仍可按正式编号识别，非正式编号兼容早期资料卡的“淞”。
        if (id is >= 3997 and <= 4001)
            return id switch
            {
                3997 => FrostGuard, 3998 => FrostJade, 3999 => FrostMirror,
                4000 => FrostPeak, _ => FrostRime
            };
        var skill = catalog?.Skill(id)?.Name is { Length: > 0 } name ? name : Codex.SkillDesc(id)?.Name;
        return skill == "衔溟缀淞" ? FrostRime : skill;
    }
    private string? FrostSkillName(uint id) => FrostSkillName(_catalog, id);

    private void ObserveFrostWindow(Pet pet, AttackResInfo action)
    {
        if (Find(pet) is not { Id: FrostDragon or FrostJudge } holder) return;
        if (holder.Id == FrostJudge) ObserveSwordOpening(pet, holder, action);
        if (action.IsMiss) return;
        uint turns = holder.Id switch
        {
            FrostDragon when FrostSkillName(action.SkillId) == FrostGuard => 6,
            FrostJudge when action.SkillId == SwordEdgeSkill => 4,
            _ => 0,
        };
        if (turns > 0) _frostWindows[pet] = _round + turns;
        if (holder.Id == FrostJudge) ObserveSwordEvidence(pet, holder, action);
    }

    // 134841 R39：对手 -2、+2、+1，次回合镇煞回120。取施放前的正等级和。
    private int? SwordOpeningGain(Pet target, AttackResInfo action)
    {
        var stages = StagesBeforeAction(target, action);
        if (stages is null || stages[7] > 0) return null; // 暴击档与普通强化等级的换算未确认。
        return Math.Min(SwordCap, 1 + stages.Where(x => x > 0).Sum());
    }

    private int[]? StagesBeforeAction(Pet target, AttackResInfo action)
    {
        if (_healingFrame is null || model.Round >= _round || Find(target) is not { Died: false } foe ||
            _field.GetValueOrDefault(target.Uin) != target.Index) return null;
        var stages = (int[])foe.Stages.Clone();
        void Apply(uint id, byte index, SpiritProps p)
        {
            if (id != target.Uin || index != target.Index) return;
            int[] delta = [p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp, p.Crit];
            for (int i = 0; i < stages.Length; ++i)
                stages[i] = Math.Clamp(stages[i] + delta[i], i == 5 ? -12 : -6, 6);
        }
        // ObserveRound 早于 ApplyRound，不能直接用上回合快照或本回合末值。
        foreach (var block in _healingFrame.Blocks)
        {
            if (ReferenceEquals(block.Value, action)) break;
            if (block.Value is AttackResInfo prior)
            {
                if (prior.SkillType == 2 && prior.OffenseId == target.Uin) return null;
                foreach (var f in prior.AttackAffects) Apply(f.Id, f.Index, f.ProVars);
            }
            if (block.Value is BuffAffect b)
            {
                Apply(b.Id, b.Index, b.ProVars);
                if (b.Other is { } o) Apply(o.Id, o.Index, o.ProVars);
            }
        }
        return stages;
    }

    private void RetireSwordQi(uint side)
    {
        _swordTeamKnown.Remove(side);
        foreach (var (pet, reading) in _swordQiEvidence)
            if (pet.Uin == side && reading.Current)
                _swordQiEvidence[pet] = reading with { Current = false };
    }

    private int? SwordQi(Pet target) =>
        _swordQiEvidence.TryGetValue(target, out var q) ? (q.Current ? q.Layers : null)
            : _swordTeamKnown.Contains(target.Uin) ? 0 : null;

    private void GiveSwordQi(Pet target, uint skill, int gain, string source)
    {
        int total = 0;
        foreach (var (pet, reading) in _swordQiEvidence)
            if (pet.Uin == target.Uin)
            {
                if (!reading.Current || reading.Layers is not int n) { RetireSwordQi(target.Uin); return; }
                total += n;
            }
        if (!_swordTeamKnown.Contains(target.Uin) || SwordQi(target) is not int current ||
            _fallenSwordQi.Keys.Any(p => p.Uin == target.Uin))
        {
            RetireSwordQi(target.Uin);
            return;
        }
        if (total == SwordCap)
        {
            // 满层后一次赋予只搬运一次，各场下存活持有者出一层。
            var donors = _swordQiEvidence.Where(x => x.Key.Uin == target.Uin && x.Key != target).ToArray();
            if (donors.Any(x => Find(x.Key) is not { Died: false } || _hp.GetValueOrDefault(x.Key) <= 0))
            {
                RetireSwordQi(target.Uin);
                return;
            }
            source = "满层剑气转移";
            gain = donors.Length;
            foreach (var (pet, reading) in donors)
            {
                if (reading.Layers == 1) _swordQiEvidence.Remove(pet);
                else _swordQiEvidence[pet] = new(_round, skill, reading.Layers - 1, Source: source);
            }
        }
        else gain = Math.Min(gain, SwordCap - total);
        if (gain > 0) _swordQiEvidence[target] = new(_round, skill, current + gain, Source: source);
    }

    private void SwordFainted(Pet pet)
    {
        if (_field.GetValueOrDefault(pet.Uin) != pet.Index)
        {
            if (_swordQiEvidence.Remove(pet, out var reading)) _fallenSwordQi[pet] = reading;
            return;
        }
        _swordQiEvidence.Remove(pet);
        uint other = pet.Uin == model.MyUin ? model.RivalUin : model.MyUin;
        var caster = new Pet(other, _field.GetValueOrDefault(other));
        if (Find(caster) is not { Id: FrostJudge } judge) return;
        if (judge.SkillIds.Contains((ushort)CalmSwordSkill)) _swordRenew[caster] = _round + 1;
        else if (judge.SkillIds.Contains((ushort)0)) RetireSwordReadings(caster);
    }

    private void TransferFallenQi(Pet target)
    {
        var fallen = _fallenSwordQi.Where(x => x.Key.Uin == target.Uin).ToArray();
        if (fallen.Length == 0) return;
        foreach (var entry in fallen) _fallenSwordQi.Remove(entry.Key);
        if (fallen.Any(x => !x.Value.Current || !x.Value.Layers.HasValue) || SwordQi(target) is not int n)
        {
            _swordTeamKnown.Remove(target.Uin);
            _swordQiEvidence[target] = new(_round, SwordEdgeSkill, Source: "裁芒转移剑气");
            return;
        }
        int sum = n + fallen.Sum(x => x.Value.Layers.GetValueOrDefault());
        _swordQiEvidence[target] = new(_round, SwordEdgeSkill, sum <= SwordCap ? sum : null, Source: "裁芒转移剑气");
    }

    private bool ObserveSwordSegment(Pet caster, AttackResInfo a)
    {
        if (!_swordThirdRound.TryGetValue(caster, out uint due) || _round + 1 < due || _round > due ||
            a.AttackAffects.Any(f => f.Id == caster.Uin && f.Index == caster.Index &&
                f.HpVar is { HitTimes: > 0, HpV: > 0 })) return false;
        var target = new Pet(a.DefenseId, a.DefenseIndex);
        bool hit = !a.IsMiss && Known(target.Uin) && target.Uin != caster.Uin &&
            _field.GetValueOrDefault(target.Uin) == target.Index &&
            a.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index &&
                f.HpVar is { HitTimes: > 0, HpV: < 0 });
        if (_round < due)
        {
            if (hit) _swordSecond.Add(caster);
            return true;
        }
        _swordThirdRound.Remove(caster);
        bool second = _swordSecond.Remove(caster);
        if (a.IsMiss) return true;
        var prior = _swordIntentEvidence.GetValueOrDefault(caster);
        int? qi = SwordQi(target);
        if (!hit || !second || !prior.Current || prior.Layers is not int intent ||
            (intent > 0 && qi is null) || Find(caster) is not { } holder)
        {
            RetireSwordReadings(caster);
            return true;
        }
        // 153322 R33 同层给自身；164401 R57 比较实际受击者，不能用全队总和。
        const string source = "镇煞折锐第三段";
        if (intent == 0 || intent <= qi.GetValueOrDefault())
            _swordIntentEvidence[caster] = new(_round, SwordStrikeSkill, Math.Min(SwordCap, intent + 1),
                SwordGuard(holder, a), Source: source);
        else
            GiveSwordQi(target, SwordStrikeSkill, 1, source);
        return true;
    }

    private void RetireSwordReadings(Pet caster)
    {
        if (_swordIntentEvidence.TryGetValue(caster, out var prior) && prior.Layers.HasValue)
            _swordIntentEvidence[caster] = prior with { Current = false };
        RetireSwordQi(caster.Uin == model.MyUin ? model.RivalUin : model.MyUin);
    }

    private void ObserveSwordOpening(Pet caster, SpiritState holder, AttackResInfo action)
    {
        bool fresh = _swordOpening.Remove(caster);
        bool renewed = _swordRenew.TryGetValue(caster, out uint due) && due <= _round && _swordRenew.Remove(caster);
        bool guarded = SwordGuard(holder, action);
        if (!fresh && !renewed)
        {
            if (_swordGuard.TryGetValue(caster, out var g))
            {
                if (!guarded) _swordGuard[caster] = (g.Skill, 0);
                else if (action.SkillId == g.Skill) _swordGuard[caster] = (g.Skill, _round + 5);
            }
            return;
        }
        var foe = new Pet(action.DefenseId, action.DefenseIndex);
        _swordGuard.Remove(caster);
        if (guarded) _swordGuard[caster] = (action.SkillId, _round + 5);
        if (!guarded || foe.Uin == caster.Uin || SwordOpeningGain(foe, action) is not int gain)
        {
            RetireSwordReadings(caster);
            return;
        }
        string source = fresh ? "登场首招" : "易气澄心重定首招";
        bool? power = action.SkillId switch
        {
            CalmSwordSkill or SwordEdgeSkill => false,
            SwordStrikeSkill or SwordDomainSkill => true,
            _ => _catalog?.Skill(action.SkillId)?.DamageType switch { 1 or 2 => true, 3 => false, _ => null }
        };
        if (power == true) GiveSwordQi(foe, action.SkillId, gain, source);
        else if (power == false)
        {
            var prior = _swordIntentEvidence.GetValueOrDefault(caster);
            int? layers = fresh ? gain : prior.Current && prior.Layers is int n ? Math.Min(SwordCap, n + gain) : null;
            _swordIntentEvidence[caster] = new(_round, action.SkillId, layers, true, Source: source);
        }
        else RetireSwordReadings(caster);
    }

    private void ObserveSwordEvidence(Pet caster, SpiritState holder, AttackResInfo action)
    {
        var before = _swordIntentEvidence.GetValueOrDefault(caster);
        if (action.SkillId == SwordStrikeSkill)
        {
            ObserveSwordStrike(caster, holder, action);
            return;
        }
        // 4002/4003 的技能本身不召曙光。只认自己的召唤事件（22/4），气象存在不够。
        if (action.SkillId is CalmSwordSkill or SwordEdgeSkill && action.Weather == 22 && action.SkillBgFlag == 4
            && (holder.TalentId == 0 || BloodRules.HasAwakenedTalent(holder, SwordTalent)))
        {
            if (_swordIntentEvidence.GetValueOrDefault(caster) is not { Current: true, Layers: > 0 })
                _swordIntentEvidence[caster] = new(_round, action.SkillId);
        }
        if (action.SkillId is not (CalmSwordSkill or SwordEdgeSkill or SwordDomainSkill) || !Known(action.DefenseId)
            || caster.Uin == action.DefenseId) return;
        var target = new Pet(action.DefenseId, action.DefenseIndex);
        if (_field.GetValueOrDefault(target.Uin) != target.Index || Find(target) is not { Id: > 0 }) return;

        if (action.SkillId == CalmSwordSkill)
        {
            ObserveCalmExchange(caster, target, holder, action, before);
            return;
        }
        if (action.SkillId == SwordDomainSkill)
        {
            if (!ConfirmedSwordDomain(action, target)) return;
            if (_swordIntentEvidence.GetValueOrDefault(caster) is not { Current: true, Layers: > 0 })
                _swordIntentEvidence[caster] = new(_round, SwordDomainSkill);
            if (SwordQi(target) is not > 0)
            {
                _swordTeamKnown.Remove(target.Uin);
                _swordQiEvidence[target] = new(_round, action.SkillId);
            }
        }
        else
        {
            ObserveSwordDrains(action, caster, target);
            if (action.AttackAffects.Any(f => f.Id == target.Uin && f.Index == target.Index &&
                f.HpVar is { HitTimes: > 0, HpV: < 0, HpLeft: > 0 })) TransferFallenQi(target);
        }
    }

    private void ObserveCalmExchange(Pet caster, Pet target, SpiritState holder, AttackResInfo action, SwordReading before)
    {
        int? intent = before.Current ? before.Layers : null;
        int? qi = SwordQi(target);
        if (intent == 1 || intent > 0 && qi > 0) return;
        bool Self(AttackAffect f) => f.Id == caster.Uin && f.Index == caster.Index;
        bool Enemy(AttackAffect f) => f.Id == target.Uin && f.Index == target.Index;
        static AttackAffect[] Hits(AttackResInfo a) => a.AttackAffects
            .Where(f => f.HpVar.HitTimes > 0 && f.HpVar.HpV != 0).ToArray();
        var hits = Hits(action);
        bool damaged = hits.Any(f => Self(f) && f.HpVar.HpV < 0);
        bool half = hits.Length > 0 && Self(hits[0]) && hits[0].HpVar.HitTimes == 1 &&
            hits[0].HpVar.HpV == holder.MaxHp / 2;
        // 161046 R43、164559 R44：回复半血、受伤、紧接着自身回100或目标扣100。
        if (half && hits.Length == 3 && Self(hits[1]) && hits[1].HpVar is { HitTimes: 1, HpV: < 0 } &&
            hits[0].HpVar.HpLeft + hits[1].HpVar.HpV == hits[1].HpVar.HpLeft && hits[2].HpVar.HitTimes == 1)
        {
            if (Self(hits[2]) && hits[2].HpVar.HpV == 100 && hits[1].HpVar.HpLeft + 100 == hits[2].HpVar.HpLeft &&
                intent is null or 0 && qi is null or >= 2)
            {
                ConvertIn();
                return;
            }
            if (Enemy(hits[2]) && hits[2].HpVar.HpV == -100 && intent is null or >= 2 && qi is null or 0)
            {
                ConvertOut();
                return;
            }
        }
        // 134841 R13：后手暗涌的受伤、反伤、回复在同一个对方结算块内。
        if (_healingFrame is { } frame)
            foreach (var block in frame.Blocks.SkipWhile(b => !ReferenceEquals(b.Value, action)).Skip(1))
            {
                if (block.Value is not AttackResInfo a || a.OffenseId != target.Uin || a.OffenseIndex != target.Index ||
                    a.DefenseId != caster.Uin || a.DefenseIndex != caster.Index) continue;
                var later = Hits(a);
                if (!later.Any(f => Self(f) && f.HpVar.HpV < 0)) continue;
                // 205708 R15、214734 R5：半血在易气，受伤及回100在对方主动块。
                // 只接受首个受伤块中同槽连续、精力逐笔对平的唯一回复。
                if (!damaged && half && hits.Length == 1 && intent == 0 && qi >= 2 &&
                    a.SkillType == 1 && !a.IsMiss && HasInwardReceipt(later))
                {
                    ConvertIn();
                    return;
                }
                damaged = true;
                if (intent >= 2 && qi == 0 && a.SkillId == 3911 && later.Length == 3 &&
                    Self(later[0]) && later[0].HpVar.HpV < 0 && Enemy(later[1]) && later[1].HpVar.HpV == -100 &&
                    Enemy(later[2]) && later[2].HpVar.HpV == 100 && later[1].HpVar.HpLeft + 100 == later[2].HpVar.HpLeft)
                {
                    ConvertOut();
                    return;
                }
            }
        if (damaged && !(intent == 0 && qi <= 1)) RetireSwordReadings(caster);

        bool HasInwardReceipt(AttackAffect[] later)
        {
            int hp = hits[0].HpVar.HpLeft;
            bool hurt = false, healed = false;
            foreach (var f in later.Where(Self))
            {
                var v = f.HpVar;
                if (v.HitTimes != 1 || hp + v.HpV != v.HpLeft || v.HpLeft == 0) return false;
                hp = v.HpLeft;
                if (v.HpV < 0) hurt = true;
                else if (hurt && !healed && v.HpV == 100) healed = true;
                else return false;
            }
            return healed;
        }

        void ConvertIn()
        {
            _swordIntentEvidence[caster] = new(_round, CalmSwordSkill, 1, SwordGuard(holder, action));
            _swordQiEvidence[target] = new(_round, CalmSwordSkill, qi - 1);
        }

        void ConvertOut()
        {
            _swordIntentEvidence[caster] = new(_round, CalmSwordSkill, intent - 1, SwordGuard(holder, action),
                Source: "易气澄心转出剑意");
            if (qi == 0) GiveSwordQi(target, CalmSwordSkill, 1, "易气澄心转换资源");
            else _swordQiEvidence[target] = new(_round, CalmSwordSkill, 1);
        }
    }

    private bool SwordHealing(SpiritState holder, AttackResInfo action, out int rate, out int flat)
    {
        rate = ResourceHealingEvidence.StablePercent(action.MyDetreat, holder.HealingRate) ?? 0;
        int? baseFlat = ResourceHealingEvidence.FlatReduction(holder, _healingFrame, action);
        int frostFlat = SwordHealingReduction(action);
        if (baseFlat is null && frostFlat <= 0) { flat = -1; return false; }
        flat = (baseFlat ?? 0) + frostFlat;
        return rate > 0 && flat >= 0 && !FlatHealingMechanics.MayChangeBeforeHealing(model, _healingFrame, action);
    }

    // 裁芒窗口内，带剑气的对手每次回复减少 20+10×剑气层数。
    private int SwordHealingReduction(AttackResInfo action)
    {
        var healer = new Pet(action.OffenseId, action.OffenseIndex);
        if (SwordQi(healer) is not int qi || qi <= 0) return 0;
        uint foeSide = healer.Uin == model.MyUin ? model.RivalUin : model.MyUin;
        var foe = new Pet(foeSide, _field.GetValueOrDefault(foeSide));
        if (Find(foe) is not { Id: FrostJudge }) return 0;
        return _frostWindows.TryGetValue(foe, out uint end) && end > Math.Max(_round, _decision)
            ? 20 + 10 * qi : 0;
    }

    // 定额减疗和倍率先后未知，两种次序均纳入，保底回1不反推。
    private static bool SwordHealMatches(int raw, int rate, int flat, int actual) =>
        actual > 1 && (raw * rate / 100 - flat == actual || (raw - flat) * rate / 100 == actual);

    private static bool SwordGuard(SpiritState holder, AttackResInfo action) =>
        (action.MyImbuff & 0x8000) != 0 && BloodRules.HasAwakenedTalent(holder, SwordTalent);

    private void PublishSwordGuard()
    {
        uint now = Math.Max(_round, _decision);
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
        foreach (var spirit in team)
        {
            if (spirit.Id != FrostJudge) continue;
            var pet = new Pet(uid, (byte)spirit.Index);
            if (_field.GetValueOrDefault(uid) != pet.Index || spirit.Died || _hp.GetValueOrDefault(pet, 1) <= 0
                || !_swordGuard.TryGetValue(pet, out var guard) || now >= guard.Until)
            {
                if (spirit.GuardEffects.ContainsKey(SwordGuardSource)) spirit.RemoveGuard(SwordGuardSource);
                continue;
            }
            var effect = spirit.GuardFor(SwordGuardSource);
            effect.Turns = (int)(guard.Until - now);
            effect.Skill = "审判剑气";
            effect.Source = GuardSource.Inferred;
            effect.StartedAtRound = guard.Until - 5;
            spirit.ProjectGuard();
        }
    }

    private void ObserveSwordStrike(Pet caster, SpiritState holder, AttackResInfo action)
    {
        // 只认首段自身唯一一笔正回复。镇煞续段也可能是 type 1，曙光本身不能证明剑意。
        if (!Known(action.DefenseId) || caster.Uin == action.DefenseId ||
            _field.GetValueOrDefault(action.DefenseId) != action.DefenseIndex ||
            !action.AttackAffects.Any(f => f.Id == action.DefenseId && f.Index == action.DefenseIndex &&
                (f.IsPp || f.HpVar is { HitTimes: > 0, HpV: < 0 }))) return;
        HpVar? heal = null;
        foreach (var f in action.AttackAffects)
        {
            if (f.Id != caster.Uin || f.Index != caster.Index || f.HpVar.HitTimes == 0) continue;
            if (f.HpVar.HpV < 0 && heal is null) return;
            if (f.HpVar.HpV <= 0) continue;
            if (heal is not null || f.HpVar.HitTimes != 1) return;
            heal = f.HpVar;
        }
        if (heal is null) return;
        // 仅预约检查，不预先判定一定有第三段。224419 R3 裁芒后还有镇煞结算。
        _swordSecond.Remove(caster);
        _swordThirdRound[caster] = _round + 2;
        if (!ResourceHealingEvidence.HasUnclippedAmount(_hp.GetValueOrDefault(caster), holder.MaxHp, heal)
            || !SwordHealing(holder, action, out int rate, out int flat)) return;
        int? layers = null;
        for (int n = 0; n <= SwordCap; n++)
        {
            if (!SwordHealMatches(80 + 10 * n, rate, flat, heal.HpV)) continue;
            if (layers.HasValue) return;
            layers = n;
        }
        if (layers is null) return;
        bool guard = SwordGuard(holder, action);
        _swordIntentEvidence[caster] = new(_round, SwordStrikeSkill, layers, guard);
    }

    private void ObserveSwordDrains(AttackResInfo action, Pet caster, Pet target)
    {
        // 164401 R61：先扣场上165，再扣2/5/6号60/60/100，最后合并回220。
        var losses = new Dictionary<Pet, (int Loss, bool Reduced)>();
        if (action.AttackAffects.Count(f => f.Id == caster.Uin && f.Index == caster.Index
            && f.HpVar is { HitTimes: > 0, HpV: > 0 }) != 1) return;
        int? frontHp = null;
        foreach (var part in action.AttackAffects)
        {
            var pet = new Pet(part.Id, part.Index);
            var hp = part.HpVar;
            if (pet == caster && hp is { HitTimes: 1, HpV: > 0 })
            {
                if (losses.Count == 0 || Find(caster) is not { } holder ||
                    (hp.HpLeft == holder.MaxHp && _hp.GetValueOrDefault(caster) + hp.HpV == holder.MaxHp) ||
                    !SwordHealing(holder, action, out int rate, out int flat)) return;
                // 场下完整扣血是等式，前排减伤和场下保底1血只能给出下界。
                // 全队最多6层，枚举所有合法分配。只发布各解间一致的槽位数字。
                var entries = losses.ToArray();
                var path = new int[entries.Length];
                var masks = new int[entries.Length];
                void Match(int i, int total)
                {
                    if (i == entries.Length)
                    {
                        if (!SwordHealMatches(40 * i + 20 * total, rate, flat, hp.HpV)) return;
                        for (int j = 0; j < i; j++) masks[j] |= 1 << path[j];
                        return;
                    }
                    var (loss, reduced) = entries[i].Value;
                    for (int n = 1; n <= SwordCap - total - (entries.Length - i - 1); n++)
                    {
                        int raw = 40 + 20 * n;
                        if (reduced ? raw < loss : raw != loss) continue;
                        path[i] = n;
                        Match(i + 1, total + n);
                    }
                }
                Match(0, 0);
                if (masks[0] == 0) return;
                _swordTeamKnown.Add(target.Uin);
                foreach (var old in _swordQiEvidence.Keys.Where(p => p.Uin == target.Uin && !losses.ContainsKey(p)).ToArray())
                    _swordQiEvidence.Remove(old);
                for (int i = 0; i < entries.Length; i++)
                {
                    int mask = masks[i];
                    int? layers = (mask & (mask - 1)) == 0 ? System.Numerics.BitOperations.Log2((uint)mask) : null;
                    _swordQiEvidence[entries[i].Key] = new(_round, SwordEdgeSkill, layers);
                }
                return;
            }
            if (part.Id != target.Uin) continue;
            if (pet == target)
            {
                if (hp.HitTimes == 0) continue;
                if (hp.HitTimes != 1 || hp.HpV > 0) return;
                if (frontHp is null) { frontHp = hp.HpLeft; continue; }
                if (hp.HpV >= 0 || hp.HpLeft == 0 || frontHp + hp.HpV != hp.HpLeft ||
                    !losses.TryAdd(target, (-hp.HpV, true))) return;
                continue;
            }
            if (!part.HasAllHp) continue;
            if (frontHp is null || pet.Index is < 1 or > 6 || part.AllSpiritsHp.Count != 6 ||
                hp.HitTimes != 0 || Find(pet) is not { Id: > 0, Died: false } ||
                !_hp.TryGetValue(pet, out int before)) return;
            int after = part.AllSpiritsHp[pet.Index - 1];
            if (after <= 0 || before <= after || !losses.TryAdd(pet, (before - after, after == 1))) return;
        }
    }

    private static bool ConfirmedSwordDomain(AttackResInfo action, Pet target)
    {
        if (!action.IsHurt) return false;
        // 164559 R47：先命中、再吸PP，接着同一目标剩余各技能减1并受固伤。
        // 额外删PP与固伤都出现，才能确认霜刺有剑意且该目标有剑气。
        var receipts = action.AttackAffects.Where(a => a.Id == target.Uin && a.Index == target.Index
            && (a.IsPp || a.HpVar.HitTimes > 0 && a.HpVar.HpV != 0)).Take(4).ToArray();
        if (receipts.Length != 4 || receipts[0].HpVar is not { HitTimes: 1, HpV: < 0, HpLeft: > 0 } hit
            || receipts[1] is not { IsPp: true, HpVar.HitTimes: 0, PpVar.Length: 4 }
            || receipts[2] is not { IsPp: true, HpVar.HitTimes: 0, PpVar.Length: 4 }
            || receipts[3].HpVar is not { HitTimes: 1, HpV: < 0, HpLeft: > 0 } extra
            || hit.HpLeft + extra.HpV != extra.HpLeft) return false;
        var firstPp = receipts[1].PpVar;
        return firstPp.Any(p => p > 0) && firstPp.Zip(receipts[2].PpVar)
            .All(pair => pair.Second == Math.Max(0, pair.First - 1));
    }

    private void PublishSwordEvidence()
    {
        // 有首招回执时按五回合窗口显示；中途接入只采用当回合实证。
        foreach (var (pet, evidence) in _swordIntentEvidence)
        {
            if (_field.GetValueOrDefault(pet.Uin) != pet.Index ||
                Find(pet) is not { Died: false } holder || _hp.GetValueOrDefault(pet, 1) <= 0 ||
                evidence.Layers == 0 && !evidence.Current)
            {
                _swordIntentEvidence.Remove(pet);
                continue;
            }
            string label = "剑意";
            string detail = evidence.Source ?? evidence.Skill switch
            {
                SwordStrikeSkill => "镇煞折锐回复精力",
                SwordDomainSkill => "霜锋净域追加删PP和固伤",
                CalmSwordSkill when evidence.Layers == 1 => "易气澄心转入剑意",
                CalmSwordSkill => "易气澄心确认剑意",
                _ => "剑意裁芒召唤曙光"
            };
            if (evidence.Layers is int layers)
            {
                string value = $"剑意{layers}/{SwordCap}";
                if (evidence.Current) label = value;
                if (evidence.Guard) value += $"·减伤{Math.Min(50, 30 + 5 * layers)}%";
                detail += $"，结算时{value}";
                uint now = Math.Max(_round, _decision);
                if (evidence.Current && _swordGuard.TryGetValue(pet, out var guard) && now < guard.Until)
                {
                    label += $"·减伤{Math.Min(50, 30 + 5 * layers)}%";
                    detail += $"。首招防控剩余{guard.Until - now}回合";
                }
                else if (evidence.Current && evidence.Round == now) label = value;
                uint rival = pet.Uin == model.MyUin ? model.RivalUin : model.MyUin;
                var foe = new Pet(rival, _field.GetValueOrDefault(rival));
                if (evidence.Current && Find(foe) is { Died: false } && _hp.GetValueOrDefault(foe, 1) > 0 &&
                    SwordQi(foe) is int qi)
                {
                    if (holder.SkillIds.Contains((ushort)SwordDomainSkill))
                        detail += layers > qi ? "。净域按当前层数回复60并必闪1回合" : "。净域按当前层数清除环境";
                    if (holder.SkillIds.Contains((ushort)SwordStrikeSkill))
                        detail += layers <= qi ? "。镇煞第三段按当前层数给自身剑意" : "。镇煞第三段按当前层数给对手剑气";
                }
            }
            string strikeTip = evidence.Skill == SwordStrikeSkill || holder.SkillIds.Contains((ushort)SwordStrikeSkill)
                ? "\n镇煞折锐首段遇对手技能基础速度≥12时，额外发动1回合，召唤曙光4回合，自身全技能各回1PP。"
                : "";
            holder.TalentDisplayMarks[PetMarkDefinition.SwordIntent.Key] =
                PetMarkDefinition.SwordIntent.Create($"第{evidence.Round}回合，{detail}。换下失效。" + strikeTip, label, origin: MarkOrigin.Self) with { ResourceLayers = evidence.Current ? evidence.Layers : null };
        }
        foreach (var (target, evidence) in _swordQiEvidence)
        {
            if (Find(target) is not { Died: false } holder || _hp.GetValueOrDefault(target, 1) <= 0)
            {
                _swordQiEvidence.Remove(target);
                continue;
            }
            string detail = evidence.Source ?? evidence.Skill switch
            {
                SwordDomainSkill => "霜锋净域追加删PP和固伤",
                CalmSwordSkill => "易气澄心转换资源",
                _ => "剑意裁芒吸取精力"
            };
            if (evidence.Layers is int layers)
            {
                detail += $"，结算时剑气{layers}/{SwordCap}";
                uint sourceSide = target.Uin == model.MyUin ? model.RivalUin : model.MyUin;
                var source = new Pet(sourceSide, _field.GetValueOrDefault(sourceSide));
                if (evidence.Current && Find(source) is { Id: FrostJudge, Died: false } &&
                    _frostWindows.GetValueOrDefault(source) > Math.Max(_round, _decision))
                    detail += $"。裁芒期间每次回复减少{20 + 10 * layers}点";
            }
            string? count = evidence.Current ? evidence.Layers?.ToString() : null;
            holder.TalentDisplayMarks[PetMarkDefinition.SwordQi.Key] = PetMarkDefinition.SwordQi.Create(
                $"第{evidence.Round}回合，{detail}。换下保留。", count is null ? "剑气" : $"剑气{count}/{SwordCap}",
                count, origin: MarkOrigin.Enemy);
        }
    }

    private void PublishFrostWindows()
    {
        uint round = Math.Max(_decision, _round);
        foreach (var (pet, end) in _frostWindows)
        {
            if (round >= end || _field.GetValueOrDefault(pet.Uin) != pet.Index || Find(pet) is not { Died: false } holder
                || _hp.TryGetValue(pet, out int hp) && hp == 0)
                continue;
            var mark = holder.Id == FrostDragon ? PetMarkDefinition.FrostVeil : PetMarkDefinition.SwordEdge;
            string summary = $"{mark.Name}{end - round}回合";
            string tip = "持有剑意时所受负面强化减半，向下取整。持有剑气的对手每次回复精力减少20＋10×其剑气层数点。";
            if (holder.Id == FrostDragon)
            {
                tip = "防控期间免疫异常，每次固伤减少70。";
                var team = pet.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits;
                int ice = 0;
                bool complete = true;
                foreach (var mate in team)
                {
                    if (mate.Id == 0 || mate.Index == holder.Index) continue;
                    if (IsIce(mate) is not bool icy) complete = false;
                    else if (icy) ice++;
                }
                if (ice >= 4 || complete && ice > 0)
                    tip += $"按场下冰属性队友数，克制技能威力降低{Math.Min(40, 10 * ice)}点。";
                else if (!complete) tip += "按场下冰属性队友数，每名降低克制技能威力10点，最多40点。";
                tip += "\n防控期间对手每项正负面强化上限为2级。"
                    + "\n被动：主动使用威力技能时，每层霜契基础回复10点精力。";
            }
            holder.TalentDisplayMarks[mark.Key] = mark.Create(holder.Id == FrostDragon ? tip : summary + "\n" + tip, summary);
        }
    }
    private bool? HasFrostGuard(SpiritState pet)
    {
        if (pet.SkillIds.Any(id => id != 0 && FrostSkillName(id) == FrostGuard)) return true;
        return pet.SkillIds.Any(id => id == 0 || string.IsNullOrEmpty(FrostSkillName(id)))
            ? null : false;
    }

    private bool? IsIce(SpiritState pet) => pet.Id == FrostDragon ? true
        : _catalog?.Spirit(pet.Id)?.Features is { Length: > 0 } elements ? elements.Contains(IceElement) : null;

    private bool? WithoutWeather(int id)
    {
        if (id is 0 or 21 or 100) return true;
        string? name = _catalog?.Weather(id)?.Tooltip.Split('：')[0];
        if (name?.EndsWith("环境", StringComparison.Ordinal) == true) return true;
        if (name?.EndsWith("天气", StringComparison.Ordinal) == true || id == 3) return false;
        return null;
    }

    private void ObserveFrostAction(Pet actor, AttackResInfo action, bool active, bool uncertain, bool executed)
    {
        int before = _frostWeather;
        if (action.Weather != 0 && _effects.Add($"frost-weather/{Header(action)}/{action.Weather}/{action.SkillBgFlag}"))
            _frostWeather = action.SkillBgFlag == 0 ? 0 : action.Weather;
        if (action.SkillType is not (1 or 5) || Find(actor) is not { } caster) return;
        string? name = FrostSkillName(action.SkillId);
        var skill = _catalog?.Skill(action.SkillId);
        bool? power = name switch {
            FrostGuard or FrostJade => false, FrostMirror or FrostPeak or FrostRime => true,
            _ => skill?.DamageType switch { 1 or 2 => true, 3 => false, _ => null }
        };
        // 同轮重投不重复记账。独立的空结算头不能作为主动使用技能的证明。
        // 120311 R25、122637 R22：衔溟之后的裂镜续段仍是类型 1。
        bool mirrorSegment = name == FrostMirror && executed && !action.IsMiss;
        bool used = active || action.SkillType == 1 && action.IsHurt || mirrorSegment;
        if (used && _effects.Add($"frost-use/{Header(action)}"))
        {
            if (active && !uncertain && power == true && skill is { PowerValue: > 0 }
                && actor.Uin != action.DefenseId
                && _frostPacts.TryGetValue(new(action.DefenseId, action.DefenseIndex), out var defender)
                && _field.GetValueOrDefault(action.DefenseId) == action.DefenseIndex)
                defender.NotePower(_round, skill.PowerValue);
            bool confirmed = active && !uncertain && !action.IsMiss;
            if (_frostPacts.TryGetValue(actor, out var pact))
            {
                bool continuation = name == FrostMirror && (pact.InMirror(_round) ||
                    _effects.Contains($"frost-empty-jade/{actor}"));
                pact.ObserveMove(_round, name == FrostMirror, active && !continuation && !uncertain, power, mirrorSegment);
                if (confirmed || mirrorSegment)
                    ApplyFrostSkill(pact, actor, action, name);
                else if (name == FrostJade) pact.UnconfirmedJade(_hp.GetValueOrDefault(actor));
                else if (name == FrostPeak || string.IsNullOrEmpty(name))
                    pact.LoseSkillEvidence();
                else if (name == FrostRime) { pact.NextMirror = null; pact.Gain(0, 2); }
                else if (name == FrostMirror && pact.NextMirror != false) { pact.NextMirror = null; pact.Gain(0, 1); }

                bool? guard = HasFrostGuard(caster);
                bool? dry = WithoutWeather(before);
                if (dry != WithoutWeather(_frostWeather)) dry = null;
                if (active && !continuation && power != false && guard != false && dry != false)
                {
                    pact.Gain(confirmed && power == true && guard == true && dry == true ? 2 : 0, 2);
                }
                if (name == FrostJade && !executed) _effects.Add($"frost-empty-jade/{actor}");
            }
            if (active && power != false && IsIce(caster) != false && (skill?.Property is null or 0 or IceElement))
                foreach (var (holder, reserve) in _frostPacts)
                {
                    if (holder.Uin != actor.Uin || holder == actor || Find(holder) is not { } dragon) continue;
                    bool alive = _hp.TryGetValue(holder, out int hp) && hp > 0;
                    if (!alive && (dragon.Died || dragon.MaxHp > 0 && _hp.ContainsKey(holder))) continue;
                    bool certain = alive && confirmed && power == true && IsIce(caster) == true && skill?.Property == IceElement;
                    reserve.Gain(certain ? 2 : 0, 2);
                }
        }
    }

    private void ApplyFrostSkill(FrostPact pact, Pet actor, AttackResInfo action, string? name)
    {
        var team = actor.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits;
        if (string.IsNullOrEmpty(name)) { pact.LoseSkillEvidence(); return; }
        if (name == FrostJade)
        {
            int depleted = 0, possible = 0;
            foreach (var mate in team)
            {
                if (mate.Index == actor.Index || mate.Id == 0 || IsIce(mate) == false) continue;
                var key = new Pet(actor.Uin, (byte)mate.Index);
                if (_hp.TryGetValue(key, out int life) && life == 0 && mate.MaxHp > 0) continue;
                if (!_pps.TryGetValue(key, out var pp)) { possible++; continue; }
                bool empty = mate.SkillIds.Where((id, i) => id != 0 && i < pp.Length && pp[i] == 0).Any();
                if (empty && life > 0 && IsIce(mate) == true) depleted++;
                if (empty || pp.Length < mate.SkillIds.Length || mate.SkillIds.Contains((ushort)0)) possible++;
            }
            pact.Jade(_round, depleted, possible);
            int hp = _hp.GetValueOrDefault(actor);
            var hpReadings = action.AttackAffects.Where(f => f.Id == actor.Uin && f.Index == actor.Index
                && (f.HasHpReceipt())).Select(f => (int)f.HpVar.HpLeft).Prepend(hp);
            int finalHp = hpReadings.Last();
            if (finalHp is > 0 and <= 200) pact.Gain(2, 2);
            else if (finalHp == 0 && Find(actor)?.MaxHp == 0) pact.Gain(0, 2);
        }
        else if (name == FrostMirror)
        {
            if (pact.NextMirror != false) pact.Gain(pact.NextMirror == true ? 1 : 0, 1);
            pact.NextMirror = false;
        }
        else if (name == FrostRime)
        {
            pact.NextMirror = true;
            var allies = team.Where(p => p.Id != 0 && p.Index != actor.Index && IsIce(p) != false).ToArray();
            if (allies.Length == 0) return;
            if (allies.Any(p => IsIce(p) == true && _hp.GetValueOrDefault(new(actor.Uin, (byte)p.Index)) > 0)) return;
            bool allFallen = allies.Any(p => IsIce(p) == true) && allies.All(p => p.MaxHp > 0
                && _hp.TryGetValue(new(actor.Uin, (byte)p.Index), out int hp) && hp == 0);
            int knownIce = allies.Count(p => IsIce(p) == true);
            pact.Gain(allFallen ? FallenIceGain(knownIce) : 0, FallenIceGain(allies.Length));
        }
        else if (name == FrostPeak)
        {
            var hits = action.AttackAffects.Where(f => f.Id == action.DefenseId && f.Index == action.DefenseIndex).ToArray();
            bool immune = action.IsHurt && (action.OtherImbuff & 0x8008) != 0 || hits.Any(f => f.ImmunityVars.Any(i => i.TypeId == 4));
            // 断岳先造成威力伤害，随后才有追加固伤。后段的相克码不能补证首段。
            var powerHit = hits.FirstOrDefault(f => f.HpVar.HitTimes > 0 && f.HpVar.HpV <= 0);
            bool resisted = powerHit?.RestrainType is -3 or -2 && powerHit.HpVar.HpV < 0;
            bool normalOrStrong = powerHit?.RestrainType is 1 or 2 or 3;
            bool frozen = hits.Any(f => f.BuffVars.Any(b => b.Id == 4 && b.BuffType == 1));
            int min = (frozen ? 2 : 0) + (resisted ? 2 : 0);
            int max = (frozen || !immune ? 2 : 0) + (normalOrStrong ? 0 : 2);
            pact.Gain(min, max);
            // 只计本招明细中与“降至1级”相符的实际降幅，不能仅凭对面有强化就加层。
            var drops = new int[8];
            foreach (var hit in hits)
            {
                var p = hit.ProVars;
                int[] delta = [p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp, p.Crit];
                for (int i = 0; i < drops.Length; i++) drops[i] += Math.Max(0, -delta[i]);
            }
            if (drops.Any(n => n > 0))
            {
                var before = StagesBeforeAction(new(action.DefenseId, action.DefenseIndex), action);
                int known = 0, possible = 0;
                for (int i = 0; i < drops.Length; i++)
                {
                    if (drops[i] == 0) continue;
                    if (before is not null && i != 7 && before[i] == drops[i] + 1) known += drops[i];
                    possible += drops[i];
                }
                pact.Gain(known, possible);
            }
            pact.SpendOverflow(HasPeakOverflow(action));
        }
    }

    // 152617 R28：同目标两段伤害后紧接自身、目标两份PP回执。R30 致死截断不采用。
    // 新版满额150，旧回放180。单独的满额伤害、普通删PP或首格被动回PP都不能确认溢出。
    private static bool HasPeakOverflow(AttackResInfo a)
    {
        var parts = a.AttackAffects;
        if (parts.Count < 4 || a.OffenseId == a.DefenseId) return false;
        bool Target(AttackAffect f) => f.Id == a.DefenseId && f.Index == a.DefenseIndex;
        static bool Pp(AttackAffect f) => f.IsPp && f.PpVar.Length == 4 && f.HpVar.HitTimes == 0;
        return Target(parts[0]) && parts[0].HpVar is { HitTimes: 1, HpV: < 0 } &&
            Target(parts[1]) && parts[1].HpVar is { HitTimes: 1, HpV: -150 or -180, HpLeft: > 0 } &&
            parts[0].HpVar.HpLeft == parts[1].HpVar.HpLeft - parts[1].HpVar.HpV &&
            Pp(parts[2]) && parts[2].Id == a.OffenseId && parts[2].Index == a.OffenseIndex &&
            Pp(parts[3]) && Target(parts[3]);
    }

    private static bool PositiveBoost(SpiritProps change) =>
        change.Pa > 0 || change.Pd > 0 || change.Ma > 0 || change.Md > 0 ||
        change.Ve > 0 || change.Sp > 0 || change.Dp > 0 || change.Crit > 0;

    private void ObserveFrostBoost(Pet target, SpiritProps change, string receipt)
    {
        if (!_frostPacts.TryGetValue(target, out var pact) || Find(target) is not { } holder
            || !PositiveBoost(change) || HasFrostGuard(holder) == false) return;
        if (!_effects.Add($"frost-boost/{target}/{receipt}/{change}")) return;
        int[] delta = [change.Pa, change.Pd, change.Ma, change.Md, change.Ve, change.Sp, change.Dp, change.Crit];
        int levels = delta.Sum(n => Math.Max(0, n));
        bool certain = HasFrostGuard(holder) == true && change.Crit <= 0 &&
            !delta.Where((n, i) => n > 0 && holder.Stages[i] < 0).Any();
        pact.Gain(certain ? levels : 0, levels);
    }

    private void ObserveFrostBoosts(AttackResInfo action)
    {
        // 144440 R22、153442 R43：裂镜末段自身魔攻+1、重置队友强化、再+1。
        // 同招内等值的两笔分开计，同轮重发仍使用相同序号。无关的 PP / 伤害段不占号。
        Dictionary<(Pet, SpiritProps), int>? occurrences = null;
        foreach (var part in action.AttackAffects)
        {
            var target = new Pet(part.Id, part.Index);
            if (!_frostPacts.ContainsKey(target)) continue;
            var change = part.ProVars;
            if (!PositiveBoost(change)) continue;
            occurrences ??= new();
            var key = (target, change);
            int ordinal = occurrences[key] = occurrences.GetValueOrDefault(key) + 1;
            ObserveFrostBoost(target, change, $"{Header(action)}/{ordinal}");
        }
    }
}
