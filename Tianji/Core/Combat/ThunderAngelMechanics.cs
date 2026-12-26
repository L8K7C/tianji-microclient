using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>钧霆奥德诺的只读标记观察；不接入基础奥德诺例程，不修改真实HP、PP、强化、防控或天气。</summary>
public sealed class ThunderAngelMechanics(CombatModel model)
{
    public const uint Species = 3220, Guardian = 3383, Lance = 3384, Sun = 3385, Thunder = 3386, Galaxy = 3387;
    public const ushort Talent = 92;
    private const byte No = 1, Yes = 2, Maybe = 3;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Candidate(bool Blood, int Bright, int Yuhua, bool Transfer, int ChainLeft, bool GodKill);
    private sealed class State
    {
        public HashSet<Candidate> Values = new();
        public Pet? Target;
        public uint LastThunder, GuardianEndMin, GuardianEndMax, NegativeEnd, HalfRound;
        public byte HalfUsed = No, GodImmune = No, GuardCarried;
        public bool NegativeUncertain, HalfCertain;
        public string LastPower = "", LastConversion = "";
        public readonly HashSet<Pet> SeenTargets = new();
    }
    private sealed class Shadow
    {
        public int Hp, MaxHp, Shield;
        public byte[]? Pps;
        public int[] Stages = new int[8];
        public readonly HashSet<byte> Statuses = new();
    }
    private readonly Dictionary<Pet, State> _states = new();
    private readonly Dictionary<Pet, Shadow> _shadow = new();
    private readonly Dictionary<uint, byte> _active = new();
    private readonly Dictionary<Pet, uint> _retired = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _acted = new();
    private readonly HashSet<(uint Uin, byte Index, byte Type, uint Skill)> _synced = new();
    private readonly HashSet<Pet> _segments = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal), _effects = new(StringComparer.Ordinal);
    private uint _round, _decision;
    private bool _begun, _fromStart;
    private CombatCatalog? _catalog;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;
    private List<SpiritState> Team(uint uid) => uid == model.MyUin ? model.MySpirits : model.RivalSpirits;
    private SpiritState? Find(Pet p) => Known(p.Uin) ? BattleState.Find(Team(p.Uin), p.Index) : null;
    private static bool Angel(SpiritState? sp) => sp is { Id: Species } || sp?.TalentId == Talent;
    private static IEnumerable<bool> Options(byte mask)
    { if ((mask & No) != 0) yield return false; if ((mask & Yes) != 0) yield return true; }
    private byte Blood(SpiritState sp, uint uid) => sp.TalentId != 0
        ? BloodRules.HasAwakenedTalent(sp, Talent) ? Yes : No : uid == model.MyUin ? No : Maybe;
    private byte Carried(SpiritState sp, uint uid) => sp.SkillIds.Contains((ushort)Guardian) ? Yes
        : sp.SkillIds.All(id => id != 0) || uid == model.MyUin && sp.PpKnown ? No : Maybe;
    private State? Ensure(Pet p)
    {
        var sp = Find(p); if (!Angel(sp)) return null;
        byte blood = Blood(sp!, p.Uin);
        if (!_states.TryGetValue(p, out var s))
        {
            s = new() { GuardCarried = Carried(sp!, p.Uin) };
            foreach (bool b in Options(blood))
            foreach (int light in _fromStart ? new[] { 0 } : Enumerable.Range(0, 4))
            foreach (int yuhua in _fromStart ? new[] { 0 } : Enumerable.Range(0, 4))
            foreach (bool kill in _fromStart || !b ? new[] { false } : new[] { false, true })
                s.Values.Add(new(b, light, yuhua, yuhua > 0, 0, kill));
            if (!_fromStart) s.HalfUsed = Maybe;
            _states[p] = s;
        }
        else
        {
            var narrowed = s.Values.Where(v => (blood & (v.Blood ? Yes : No)) != 0).ToHashSet();
            if (narrowed.Count > 0) s.Values = narrowed;
            else s.Values = s.Values.SelectMany(v => Options(blood).Select(b => v with { Blood = b, GodKill = b && v.GodKill })).ToHashSet();
            byte carried = Carried(sp!, p.Uin);
            if (carried != Maybe) s.GuardCarried = carried;
        }
        return s;
    }
    public void Reset()
    {
        _states.Clear(); _shadow.Clear(); _active.Clear(); _retired.Clear(); _choices.Clear(); _acted.Clear(); _synced.Clear(); _segments.Clear();
        _seen.Clear(); _effects.Clear(); _round = _decision = 0; _begun = _fromStart = false; ClearPublished();
    }
    public void Begin()
    {
        _begun = true; _fromStart = model.Round == 0;
        _active[model.MyUin] = (byte)model.MyActiveIndex; _active[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) Ensure(new(uid, (byte)sp.Index));
        Publish();
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_begun) Begin();
        if (!_active.ContainsKey(cs.Id)) _active[cs.Id] = cs.OldIndex;
        Switch(cs.Id, cs.NewIndex, explicitChange: true); Publish();
    }
    private bool Retired(uint uid, byte index) => _retired.TryGetValue(new(uid, index), out uint end) && _round <= end;
    private void Switch(uint uid, byte index, bool explicitChange = false)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _active.GetValueOrDefault(uid); if (old == index) return;
        if (explicitChange)
        {
            _retired.Remove(new(uid, index));
            if (old > 0) _retired[new(uid, old)] = Math.Max(_round, model.Round) + 1;
        }
        var leaving = new Pet(uid, old);
        // 明光明确规定任一方换下失效；不把自身瑜华同步成对手明光。
        foreach (var (pet, state) in _states)
        {
            state.Values = state.Values.Select(v => v with { Bright = 0 }).ToHashSet();
            if (pet != leaving) continue;
            state.Values = state.Values.Select(v => v with { Yuhua = 0, Transfer = false, ChainLeft = 0 }).ToHashSet();
            state.LastThunder = state.HalfRound = 0; state.HalfUsed = No; state.GodImmune = No;
            state.LastConversion = "自身换下：瑜华及待转移清除。";
            if (state.NegativeEnd > Math.Max(_round, _decision)) state.NegativeUncertain = true;
        }
        if (_shadow.TryGetValue(leaving, out var sh)) sh.Shield = 0;
        _active[uid] = index;
        if (Ensure(new(uid, index)) is { } entered) { entered.HalfUsed = No; entered.HalfRound = 0; }
    }
    private void BeginRound(uint round)
    {
        _round = round; _decision = Math.Max(_decision, round); _choices.Clear(); _acted.Clear(); _synced.Clear();
        foreach (var p in _retired.Keys.Where(p => _retired[p] < round).ToArray()) _retired.Remove(p);
        _segments.Clear(); _seen.Clear(); _effects.Clear(); _shadow.Clear();
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
            {
                var sh = new Shadow { Hp = sp.Hp, MaxHp = sp.MaxHp, Shield = sp.Shield,
                    Pps = sp.PpKnown ? (byte[])sp.Pps.Clone() : null, Stages = (int[])sp.Stages.Clone() };
                foreach (var b in sp.Buffs.Where(b => b.BuffType == 1)) sh.Statuses.Add(b.Id);
                _shadow[new(uid, (byte)sp.Index)] = sh;
            }
        foreach (var state in _states.Values.Where(s => s.LastThunder != 0 && round > s.LastThunder + 1))
        {
            int missed = (int)Math.Min(4u, round - state.LastThunder - 1);
            // 漏掉的末段是否命中不可补成确定加层；只留下有限候选。
            state.Values = state.Values.SelectMany(v => v.ChainLeft > 0 && v.ChainLeft <= missed
                ? new[] { v with { ChainLeft = 0 }, v with { ChainLeft = 0, Bright = Math.Min(3, v.Bright + 1) } }
                : new[] { v with { ChainLeft = Math.Max(0, v.ChainLeft - missed) } }).ToHashSet();
            state.LastThunder = round - 1;
        }
    }
    // 150335 R16/R20：踆乌真实主动段有伤害结算标记，但只回 PP；不能拦掉这种主动段。
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0
        && (!CombatModel.IsPpOnlySupplement(a) || a.SkillType == CombatSession.SkillTypeSkill && a.IsHurt);
    private static bool Same(AttackResInfo a, AttackResInfo b) => a.OffenseId == b.OffenseId && a.OffenseIndex == b.OffenseIndex
        && a.SkillId == b.SkillId && a.SkillType == b.SkillType;
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (_states.Count == 0 && !model.MySpirits.Any(Angel) && !model.RivalSpirits.Any(Angel)
            && !result.Blocks.Any(b => b.Value is AttackResInfo { SkillId: Guardian or Lance or Sun or Thunder or Galaxy })) return;
        if (!_begun) Begin(); _catalog = cat ?? _catalog;
        if (result.Round < _round || result.Round < model.Round) return;
        if (result.Round != _round || _shadow.Count == 0) BeginRound(result.Round);
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
            if (Known(a.OffenseId) && a.SkillType is >= 1 and <= 4
                && (a.SkillType != CombatSession.SkillTypeSkill || Executed(a))
                && (a.SkillType == CombatSession.SkillTypeChangeSpirit || !Retired(a.OffenseId, a.OffenseIndex)))
                _choices.TryAdd(a.OffenseId, a);
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect b) { UpdateBuff(b); if (b.Other is { } other) UpdateBuff(other); continue; }
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_seen.Add(JsonSerializer.Serialize(a))) continue;
            bool chosen = _choices.TryGetValue(a.OffenseId, out var c) && Same(c, a);
            bool retired = a.SkillType != CombatSession.SkillTypeChangeSpirit && Retired(a.OffenseId, a.OffenseIndex);
            if ((chosen && (a.SkillType != CombatSession.SkillTypeSkill || Executed(a))
                || a.SkillType == CombatSession.SkillTypeChangeSpirit) && !retired
                && _synced.Add((a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId)))
            {
                if (Known(a.DefenseId) && !Retired(a.DefenseId, a.DefenseIndex)) Switch(a.DefenseId, a.DefenseIndex);
                if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
                { if (a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, (byte)a.SkillId, explicitChange: true); }
                else if (a.SkillType is >= 1 and <= 4) Switch(a.OffenseId, a.OffenseIndex);
            }
            if (retired) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool primary = chosen && !retired && a.SkillType == CombatSession.SkillTypeSkill && a.SkillId != 0 && Executed(a) && _acted.Add(a.OffenseId);
            bool thunder = !retired && a.SkillId == Thunder && a.SkillType is 1 or 5 && Executed(a) && _segments.Add(pet);
            if (Ensure(pet) is { } state && (primary || thunder))
            {
                if (a.SkillId == Guardian) state.GuardCarried = Yes;
                Use(pet, state, a, primary, thunder, cat);
                trace?.Invoke($"thunder round={result.Round} index={pet.Index} skill={a.SkillId} states={state.Values.Count}");
            }
            ObserveEffects(a, cat);
            bool swap = a.SkillType == CombatSession.SkillTypeChangeSpirit && a.SkillId is >= 1 and <= 6;
            if (!swap && _shadow.TryGetValue(pet, out var off)) off.Shield = a.MyProxy;
            if (_shadow.TryGetValue(new(a.DefenseId, a.DefenseIndex), out var def)) def.Shield = a.OtherProxy;
        }
        Publish();
    }
    private byte ForceAngel(Pet pet, State s, AttackResInfo? a = null)
    {
        var sp = Find(pet); if (sp is null || s.GuardCarried == No) return No;
        int slot = Array.IndexOf(sp.SkillIds, (ushort)Guardian);
        if (slot < 0) return s.GuardCarried == Yes ? Maybe : s.GuardCarried;
        var pp = a?.AttackAffects.LastOrDefault(af => af.Id == pet.Uin && af.Index == pet.Index && af.IsPp)?.PpVar
            ?? _shadow.GetValueOrDefault(pet)?.Pps ?? (sp.PpKnown ? sp.Pps : null);
        return pp is { Length: >= 4 } ? pp[slot] == 0 ? Yes : No : Maybe;
    }
    private byte God(Pet target, CombatCatalog? cat)
    {
        var sp = Find(target); var features = sp is null ? null : cat?.Spirit(sp.Id)?.Features;
        return features is not { Length: > 0 } ? Maybe : features.Any(p => p is 19 or 20 or 21) ? Yes : No;
    }
    private static bool EnemySkill(AttackResInfo a) => a.SkillId is Lance or Sun or Thunder or Galaxy
        || a.AttackAffects.Any(af => af.Id == a.DefenseId && af.Index == a.DefenseIndex
            && (af.HpVar.HpV < 0 || af.BuffVars.Any(b => b.BuffType == 1)));
    private void Use(Pet pet, State s, AttackResInfo a, bool primary, bool thunder, CombatCatalog? cat)
    {
        var target = new Pet(Enemy(pet.Uin), _active.GetValueOrDefault(Enemy(pet.Uin)));
        if (s.Target != target) { s.Target = target; s.Values = s.Values.Select(v => v with { Bright = 0 }).ToHashSet(); }
        var self = _shadow.GetValueOrDefault(pet);
        byte power = cat?.Skill(a.SkillId) is { } skill ? skill.PowerValue > 0 && skill.DamageType is 1 or 2 ? Yes : No : Maybe;
        if (a.SkillId is Lance or Sun or Thunder) power = Yes;
        if (a.SkillId is Guardian or Galaxy) power = No;
        byte angel = ForceAngel(pet, s, a);
        bool follows = thunder && s.LastThunder + 1 == _round;
        bool dirty = self is not null && (self.Statuses.Count > 0 || self.Stages.Any(n => n < 0));
        bool cleanKnown = self is not null;
        var next = new HashSet<Candidate>(); var converted = new HashSet<int>(); var fullConsumption = new HashSet<bool>();
        bool activePower = false;
        foreach (var old in s.Values)
        {
            bool continuation = thunder && follows && old.ChainLeft > 0;
            bool active = primary && !continuation;
            var prepared = new List<Candidate> { old };
            if (active)
            {
                if (a.SkillId == Galaxy)
                {
                    int light = Math.Min(3, old.Bright + 1);
                    prepared = new() { old with { Bright = light, Yuhua = light, Transfer = true } };
                    // 旧效果写“下一次主动任意技”，本次星河又先清旧瑜华；缺服务器顺序证据，保留两种。
                    if (old.Transfer && old.Yuhua > 0)
                    {
                        int before = Math.Min(3, old.Bright + old.Yuhua + 1);
                        prepared.Add(old with { Bright = before, Yuhua = before, Transfer = true });
                    }
                }
                else if (old.Transfer)
                { converted.Add(old.Yuhua); prepared = new() { old with { Bright = Math.Min(3, old.Bright + old.Yuhua), Yuhua = 0, Transfer = false } }; }
            }
            foreach (var v in prepared)
            foreach (bool isPower in Options(power))
            foreach (bool force in Options(angel))
            {
                var n = v;
                if (active && isPower)
                {
                    activePower = true;
                    bool full = n.Blood && n.Bright == 3; fullConsumption.Add(full);
                    if (full) n = n with { Bright = 0 };
                }
                if (active && a.SkillId == Sun && force && !a.IsMiss) n = n with { Bright = Math.Min(3, n.Bright + 1) };
                if (thunder)
                {
                    if (continuation)
                    {
                        int left = Math.Max(0, n.ChainLeft - 1);
                        n = n with { ChainLeft = left, Bright = left == 0 && !a.IsMiss ? Math.Min(3, n.Bright + 1) : n.Bright };
                    }
                    else if (active)
                    {
                        int afterConsumption = 1 + (int)Math.Ceiling(n.Bright * .5);
                        n = n with { ChainLeft = 1 + (int)Math.Ceiling(v.Bright * .5) };
                        if (!a.IsMiss && dirty) n = n with { Bright = Math.Min(3, n.Bright + 1) };
                        else if (!a.IsMiss && !cleanKnown)
                        {
                            next.Add(n with { Bright = Math.Min(3, n.Bright + 1) });
                            next.Add(n with { Bright = Math.Min(3, n.Bright + 1), ChainLeft = afterConsumption });
                        }
                        // 满光消费与连续长度取值的先后未由帧证明，保留两个有界长度。
                        next.Add(n with { ChainLeft = afterConsumption });
                    }
                    else continue;
                }
                next.Add(n);
            }
        }
        if (next.Count > 0) s.Values = next;
        if (converted.Count > 0) s.LastConversion = "下一次主动技能已转换瑜华：" + Numbers(converted) + "层；瑜华清除，明光仍以上限3层结算。";
        if (thunder) s.LastThunder = _round;
        if (primary && a.SkillId == Guardian)
        {
            // 状态只认携带槽的服务端PP；不知道PP就同时保留5/9回合，不以普通PP0猜力天使。
            s.GuardianEndMin = _round + (angel == Yes ? 9u : 5u);
            s.GuardianEndMax = _round + (angel == No ? 5u : 9u);
        }
        if (primary && a.SkillId == Galaxy && s.Values.Any(v => v.Yuhua >= 2))
        { s.NegativeEnd = _round + 4; s.NegativeUncertain = s.Values.Any(v => v.Yuhua < 2); }
        if (activePower)
        {
            s.LastPower = self is { Shield: > 0 } && s.Values.Any(v => v.Blood)
                ? "出手前有已见护盾：本次可消耗40点护盾、增加40点威力（血脉生效时，推断）。" : "出手前未见可用血脉护盾，不推算原始溢出治疗。";
            if (fullConsumption.Contains(true)) s.LastPower += fullConsumption.Count == 1
                ? " 满3层明光已触发清除（推断）；追加固伤和护盾以服务端读数为准。"
                : " 满3层明光可能触发清除；追加固伤和护盾以服务端读数为准。";
        }
        if (primary && EnemySkill(a))
        {
            byte god = God(target, cat);
            if (god != No && s.Values.Any(v => v.Blood)) s.GodImmune = god == Yes && s.Values.All(v => v.Blood) ? Yes : Maybe;
            bool repeat = !s.SeenTargets.Add(target);
            if (power != No && angel != No) s.LastPower += repeat ? " 力天使再次攻击已见目标：伤害前可召雷暴3回合。" : " 本次是首次已见敌方目标，不据此强推重复目标雷暴。";
        }
    }
    private void ObserveEffects(AttackResInfo a, CombatCatalog? cat)
    {
        foreach (var af in a.AttackAffects)
        {
            if (!_effects.Add(JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId,
                af.Id, af.Index, af.IsPp, af.HpVar, af.ProVars, af.BuffVars, af.HasAllHp, af.AllSpiritsHp })))
            {
                // 绝对PP补帧允许刷新槽位读数，不重放伤害与被动。
                if (af.IsPp && _shadow.TryGetValue(new(af.Id, af.Index), out var ppShadow)) ppShadow.Pps = (byte[])af.PpVar.Clone();
                continue;
            }
            var pet = new Pet(af.Id, af.Index); var sh = _shadow.GetValueOrDefault(pet);
            if (sh is not null && af.HpVar.HitTimes > 0 && af.HpVar.HpV < 0 && !a.IsMiss)
            {
                ObserveHalf(pet, af.HpVar);
                var source = new Pet(a.OffenseId, a.OffenseIndex);
                if (source.Uin != pet.Uin && a.SkillType is 1 or 5 && a.SkillId != 0 && sh.Hp > 0 && af.HpVar.HpLeft == 0
                    && Ensure(source) is { } killer && God(pet, cat) != No)
                {
                    byte god = God(pet, cat);
                    killer.Values = killer.Values.SelectMany(v => !v.Blood ? new[] { v }
                        : god == Yes ? new[] { v with { GodKill = true } } : new[] { v, v with { GodKill = true } }).ToHashSet();
                }
            }
            UpdateAffect(af);
        }
    }
    private void ObserveHalf(Pet pet, HpVar hp)
    {
        var sh = _shadow.GetValueOrDefault(pet);
        if (hp.HpV >= 0 || sh is not { MaxHp: > 0 } || hp.HpLeft == 0 || hp.HpLeft * 2 >= sh.MaxHp
            || Ensure(pet) is not { } hit || !hit.Values.Any(v => v.Blood) || hit.HalfUsed == Yes) return;
        hit.HalfRound = _round; hit.HalfCertain = hit.HalfUsed == No && hit.Values.All(v => v.Blood);
        hit.HalfUsed = hit.Values.All(v => v.Blood) ? Yes : Maybe;
    }
    private void UpdateAffect(AttackAffect af)
    {
        if (!_shadow.TryGetValue(new(af.Id, af.Index), out var sh)) return;
        if (af.IsPp) sh.Pps = (byte[])af.PpVar.Clone();
        if (af.HasHpReceipt()) sh.Hp = af.HpVar.HpLeft;
        var p = af.ProVars;
        int[] changes = { p.Pa, p.Pd, p.Ma, p.Md, p.Ve, p.Sp, p.Dp, p.Crit };
        for (int i = 0; i < changes.Length; i++) sh.Stages[i] = Math.Clamp(sh.Stages[i] + changes[i], -6, 6);
        foreach (var b in af.BuffVars) { if (b.BuffType == 1) sh.Statuses.Add(b.Id); else if (b.BuffType == 2) sh.Statuses.Remove(b.Id); }
        if (af.HasAllHp)
            for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++)
                if (_shadow.TryGetValue(new(af.Id, (byte)(i + 1)), out var other)) other.Hp = af.AllSpiritsHp[i];
    }
    private void UpdateBuff(BuffAffect b)
    {
        if (!_effects.Add(JsonSerializer.Serialize(new { Kind = "buff", b.Id, b.Index, b.HpVar, b.ProVars, b.BuffId, b.IsRemove }))) return;
        ObserveHalf(new(b.Id, b.Index), b.HpVar);
        var af = new AttackAffect { Id = b.Id, Index = b.Index, HpVar = b.HpVar, ProVars = b.ProVars };
        if (b.BuffId != 0) af.BuffVars.Add(new(b.BuffId, b.IsRemove == 1 ? (byte)2 : (byte)1, 0));
        UpdateAffect(af);
    }
    public bool BeginDecision(uint round)
    {
        if (round <= _decision) return false;
        _decision = round;
        // 常驻资源不扣层；只由真实技能/换宠事件更新。
        if (_states.Count == 0) return false;
        Publish(); return true;
    }
    private static string Numbers(IEnumerable<int> values)
    { var a = values.Distinct().Order().ToArray(); return a.Length == 1 ? a[0].ToString() : string.Join('/', a) + "（候选）"; }
    private static string Flag(byte mask, string yes = "已生效", string no = "未生效") => mask == Yes ? yes : mask == No ? no : "待确认";
    private void ClearPublished()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits))
            foreach (var key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith("thunder/", StringComparison.Ordinal)).ToArray()) sp.TalentDisplayMarks.Remove(key);
    }
    private void Publish()
    {
        ClearPublished(); uint now = Math.Max(_round, _decision);
        foreach (var (pet, s) in _states)
        {
            var sp = Find(pet); if (sp is null || s.Values.Count == 0) continue;
            byte blood = s.Values.All(v => v.Blood) ? Yes : s.Values.Any(v => v.Blood) ? Maybe : No;
            byte angel = ForceAngel(pet, s);
            string tip = "神霄苍雷：" + Flag(blood) + "（推断；基础奥德诺不套用）";
            tip += "\n瑜华：" + Numbers(s.Values.Select(v => v.Yuhua)) + " / 3（自身换下清除）";
            byte pending = s.Values.All(v => v.Transfer) ? Yes : s.Values.Any(v => v.Transfer) ? Maybe : No;
            tip += "\n下一次主动技能转移瑜华：" + Flag(pending, "已准备", "无") + "；未主动出招不转移。";
            tip += "\n力天使：" + Flag(angel) + "；仅携带【震引明光】且该槽真实PP为0时成立。";
            int shield = _shadow.GetValueOrDefault(pet)?.Shield ?? sp.Shield;
            tip += $"\n已见护盾：{shield}；本血脉转化护盾总上限200。原始溢出治疗未公开，不倒推精确转化量。";
            tip += "\n对当前对手的明光：" + Numbers(s.Values.Select(v => v.Bright)) + " / 3；明光3层在主动威力技能时清除。";
            tip += "\n精力回复提升：+" + Numbers(s.Values.Where(v => v.Blood).Select(v => 5 * v.Bright).DefaultIfEmpty(0)) + "%（血脉生效时）";
            tip += "\n本次登场半血保护：" + Flag(s.HalfUsed, "已触发", "尚未触发");
            if (s.HalfRound == now && s.HalfRound != 0) tip += s.HalfCertain ? "，本回合免疫后续伤害（推断）。" : "，本回合保护待确认。";
            tip += "\n精力已低于50%时：每次任意伤害上限max(最大精力10%,60)，先扣护盾；回复不超过50%，溢出才转盾。";
            tip += "\n对神系目标伤害+15%；对神系使用敌方目标技能后免异常至退场：" + Flag(s.GodImmune);
            tip += "\n击败神系后的全局增伤：+" + Numbers(s.Values.Select(v => v.GodKill ? 20 : 0)) + "%（全局仅触发一次，换下保留）。";
            if (s.GuardianEndMax > now)
            {
                uint lo = s.GuardianEndMin > now ? s.GuardianEndMin - now : 0, hi = s.GuardianEndMax - now;
                tip += $"\n震引明光状态：还剩{(lo == hi ? lo.ToString() : lo + "–" + hi + "（范围）")}回合；主动威力+30点、固伤-30点，换下计时继续。";
            }
            if (s.NegativeEnd > now) tip += $"\n星河负面强化减半：还剩{s.NegativeEnd - now}回合" + (s.NegativeUncertain ? "（是否生效/退场存续待确认）。" : "。");
            if (s.Values.Any(v => v.ChainLeft > 0)) tip += "\n列缺后续已知待结算：" + Numbers(s.Values.Select(v => v.ChainLeft)) + "段；每段独立命中，末段命中才增加明光。";
            if (s.LastConversion.Length > 0) tip += "\n" + s.LastConversion;
            if (s.LastPower.Length > 0) tip += "\n" + s.LastPower;
            string summary = "瑜华" + CounterValueText.Fraction(s.Values.Select(v => v.Yuhua), 3)
                + (blood == Yes ? "" : blood == Maybe ? "（血脉候选）" : "（未携带）") + (angel == No ? "" : "·力天使" + (angel == Yes ? "" : "（携带且PP0时）"));
            sp.TalentDisplayMarks["thunder/self"] = new("thunder_angel", tip, HoverOnly: true, Summary: summary)
                { ResourceLayers = TalentDisplayMark.Consensus(s.Values.Select(v => (int)v.Yuhua)) };
            if (s.Target is not { } target || Find(target) is not { } enemy || !s.Values.Any(v => v.Bright > 0)) continue;
            var light = s.Values.Select(v => v.Bright).Distinct().Order().ToArray();
            enemy.TalentDisplayMarks[$"thunder/bright/{pet.Uin}/{pet.Index}"] = new("bright_light",
                "明光：" + Numbers(light) + " / 3（钧霆奥德诺，推断）\n场上任一方换下即失效；满3层会被来源的主动威力技能清除。",
                CounterValueText.Set(light), HoverOnly: false, Summary: "明光" + CounterValueText.Fraction(light, 3))
                { ResourceLayers = light.Length == 1 ? light[0] : null };
        }
    }
}
