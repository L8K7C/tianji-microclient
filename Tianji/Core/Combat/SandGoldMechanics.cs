using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>安麦伦自身砂金的只读观察。原文：毒绞、瀚海重波、络月羁金、浊云蜃影；不写真实HP/PP/防控。</summary>
public sealed class SandGoldMechanics(CombatModel model)
{
    public const uint Species = 3226, Sea = 3402, Cloud = 3403, Wind = 3404, Plain = 3405, Moon = 3410;
    public const ushort PoisonTalent = 88; // 宝典b_id=87，游戏血脉ID=88。
    public const string SelfKey = "sand_gold/self";
    private readonly record struct Pet(uint Uin, byte Index);
    private sealed record EntryEvent(uint Round, ReplaceSpirit Change);
    private sealed class State
    {
        public HashSet<int> Values = new();
        public uint SoilEnd, CloudStart; // SoilEnd是瀚海技能效果窗口，与当前沃土天气是否存在分开。
        public bool SoilUncertain, CloudUncertain;
        public int CloudWeather = -1;
        public string Evidence = "";
        public State Copy() => new() { Values = Values.ToHashSet(), SoilEnd = SoilEnd, SoilUncertain = SoilUncertain, CloudStart = CloudStart, CloudUncertain = CloudUncertain,
            CloudWeather = CloudWeather, Evidence = Evidence };
    }
    private Dictionary<Pet, State> _states = new(), _baseline = new();
    private Dictionary<Pet, SpiritState> _pets = new(), _basePets = new();
    private Dictionary<uint, byte> _active = new(), _baseActive = new();
    private readonly List<object> _events = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly HashSet<Pet> _seenSea = new();
    private readonly HashSet<Pet> _retired = new();
    private uint _round, _decisionRound, _weatherEnd, _baseWeatherEnd;
    private int _weather = -1, _baseWeather = -1;
    private bool _begun;
    private CombatCatalog? _catalog;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;
    private SpiritState? Live(Pet p) => Known(p.Uin) ? BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index) : null;
    private static bool Relevant(SpiritState p) => p.Id == Species || p.TalentId == PoisonTalent;
    private static bool Weather(int id) => id is > 0 and < 100 && id != 21; // 21=锁定无天气，100=清除；0为无更新。
    private static int WeatherKey(int id) => Weather(id) ? id : 100;
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.Weather != 0
        || a.AttackAffects.Count > 0 && !CombatModel.IsPpOnlySupplement(a);
    private static int Clamp(int value) => Math.Clamp(value, 0, 5);
    private static void Map(State s, Func<int, IEnumerable<int>> f) => s.Values = s.Values.SelectMany(f).Select(Clamp).ToHashSet();
    private static IEnumerable<int> Maybe(int value, int next, bool? enabled) => enabled == true ? new[] { next }
        : enabled == false ? new[] { value } : new[] { value, next };
    private bool? CarriesSea(Pet p)
    {
        var sp = Live(p);
        if (_seenSea.Contains(p) || sp?.SkillIds.Contains((ushort)Sea) == true) return true;
        return sp is not null && sp.SkillIds.All(id => id != 0) ? false : null;
    }
    private bool? Poison(Pet p)
    {
        var sp = Live(p);
        return sp is null ? null : sp.TalentId != 0 ? sp.TalentId == PoisonTalent && sp.TalentLevel > 0
            : p.Uin == model.MyUin ? false : null;
    }
    private void Discover(bool opening = false)
    {
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team.Where(Relevant))
                _states.TryAdd(new(uid, (byte)sp.Index), new() { Values = opening ? new() { 0 } : Enumerable.Range(0, 6).ToHashSet(), SoilUncertain = !opening });
    }
    public void Reset()
    {
        foreach (var sp in model.MySpirits.Concat(model.RivalSpirits)) sp.TalentDisplayMarks.Remove(SelfKey);
        _states.Clear(); _baseline.Clear(); _pets.Clear(); _basePets.Clear(); _active.Clear(); _baseActive.Clear();
        _events.Clear(); _seen.Clear(); _seenSea.Clear(); _retired.Clear();
        _round = _decisionRound = _weatherEnd = _baseWeatherEnd = 0; _weather = _baseWeather = -1; _begun = false;
    }
    public void Begin()
    {
        if (_begun) return;
        _begun = true; Discover(model.Round == 0);
        _active[model.MyUin] = (byte)model.MyActiveIndex; _active[model.RivalUin] = (byte)model.RivalActiveIndex;
        _weather = model.State.WeatherId != 0 ? model.State.WeatherId : model.Round == 0 ? 100 : -1;
        _weatherEnd = model.State.WeatherEndRound;
        if (model.Round == 0)
            foreach (var (uid, index) in _active) Entry(new(uid, index));
        Publish();
    }
    private void StartRound(uint round)
    {
        if (!_begun) Begin();
        if (round == _round && _basePets.Count > 0) return;
        Discover();
        if (_round != 0 && round > _round + 1)
            foreach (var s in _states.Values) { s.Values = Enumerable.Range(0, 6).ToHashSet(); s.SoilEnd = s.CloudStart = 0; s.SoilUncertain = true; s.Evidence = "中间回合缺失，等待新的提示读数。"; }
        _round = round; _events.Clear(); _seen.Clear(); _retired.Clear();
        _baseline = _states.ToDictionary(p => p.Key, p => p.Value.Copy());
        _baseActive = new(_active); _baseWeather = _weather; _baseWeatherEnd = _weatherEnd;
        _basePets.Clear();
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team) _basePets[new(uid, (byte)sp.Index)] = sp.Copy();
    }
    public bool BeginDecision(uint round)
    {
        if (round < Math.Max(_round, _decisionRound)) return false;
        if (!_begun) Begin();
        _decisionRound = round;
        // 决策通知不提交上一轮基线；迟到的上一轮PP/提示回复仍能重放收窄。
        if (_basePets.Count > 0) Rebuild();
        return Publish();
    }
    public void OnReplace(ReplaceSpirit change)
    {
        if (!Known(change.Id) || change.OldIndex == change.NewIndex) return;
        if (_basePets.Count == 0) StartRound(Math.Max(1u, model.Round));
        // 当前仍在目标槽时是重发。中间确实换回旧槽后，相同通知代表又一次入场。
        if (_seen.Add("swap:" + JsonSerializer.Serialize(change))
            || change.OldIndex is >= 1 and <= 6 && _active.GetValueOrDefault(change.Id) == change.OldIndex)
            _events.Add(new EntryEvent(model.Round + 1, change));
        Rebuild(); Publish();
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        _catalog = cat ?? _catalog;
        StartRound(result.Round);
        foreach (var block in result.Blocks)
            if (block.Value is AttackResInfo or BuffAffect)
            {
                if (block.Value is AttackResInfo a && a.SkillId == Sea && Known(a.OffenseId)) _seenSea.Add(new(a.OffenseId, a.OffenseIndex));
                string key = block.Value.GetType().Name + JsonSerializer.Serialize(block.Value, block.Value.GetType());
                if (_seen.Add(key)) _events.Add(block.Value);
            }
        Rebuild(); Publish();
        trace?.Invoke($"sand-gold round={_round} pets={_states.Count}");
    }
    private void Entry(Pet p)
    {
        if (!_states.TryGetValue(p, out var s)) return;
        bool? gain = _weather < 0 ? null : Weather(_weather);
        if (Poison(p) == false) gain = false; else if (Poison(p) is null && gain == true) gain = null;
        Map(s, n => Maybe(n, n + 1, gain));
    }
    private void Switch(uint uid, byte next)
    {
        if (!Known(uid) || next is < 1 or > 6 || !_pets.TryGetValue(new(uid, next), out var incoming) || incoming.Id == 0) return;
        byte old = _active.GetValueOrDefault(uid); if (old == next) return;
        if (old != 0)
        {
            var leaving = new Pet(uid, old); _retired.Add(leaving);
            if (_states.TryGetValue(leaving, out var s)) { s.SoilEnd = s.CloudStart = 0; s.SoilUncertain = s.CloudUncertain = false; }
        }
        var entering = new Pet(uid, next); _retired.Remove(entering); _active[uid] = next;
        Entry(entering);
    }
    private void ChangeWeather(int next, uint end)
    {
        if (next == 0) return;
        // 原文明确消失/替换；无→有不据最终天气头自行推成一次获得。
        bool? changed = _weather < 0 ? null : Weather(_weather) && WeatherKey(next) != WeatherKey(_weather);
        if (changed != false)
            foreach (var (pet, s) in _states)
            {
                bool? gain = CarriesSea(pet) == false ? false : CarriesSea(pet) == true ? changed : null;
                // 原文未明确场下监听范围；只对场上确认，场下保留两个分支，后续提示读数可收窄。
                if (_active.GetValueOrDefault(pet.Uin) != pet.Index && gain == true) gain = null;
                Map(s, n => Maybe(n, n + 1, gain));
            }
        _weather = next; _weatherEnd = end;
    }
    private void Rebuild()
    {
        _states = _baseline.ToDictionary(p => p.Key, p => p.Value.Copy());
        _pets = _basePets.ToDictionary(p => p.Key, p => p.Value.Copy());
        _active = new(_baseActive); _weather = _baseWeather; _weatherEnd = _baseWeatherEnd; _retired.Clear();
        if (Weather(_weather) && _weatherEnd > 0 && _weatherEnd <= _round) ChangeWeather(100, 0);
        var acted = new HashSet<uint>(); var cloudDone = new HashSet<Pet>();
        var deltas = new HashSet<string>(StringComparer.Ordinal);
        var chosen = new Dictionary<Pet, uint>();
        // 下一自然轮的独立换宠通知始终在本轮迟到补包之后重放。
        var ordered = _events.Where(e => e is not EntryEvent entry || entry.Round <= _round)
            .Concat(_events.OfType<EntryEvent>().Where(e => e.Round > _round));
        foreach (var item in ordered)
        {
            if (item is EntryEvent entry)
            {
                if (Weather(_weather) && _weatherEnd > 0 && _weatherEnd <= entry.Round) ChangeWeather(100, 0);
                Switch(entry.Change.Id, entry.Change.NewIndex); continue;
            }
            if (item is BuffAffect buff) { UpdateBuff(buff); if (buff.Other is { } other) UpdateBuff(other); continue; }
            if (item is not AttackResInfo a || !Known(a.OffenseId)) continue;
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            if (a.SkillType == CombatSession.SkillTypeChangeSpirit)
            { if (a.SkillId is >= 1 and <= 6) Switch(a.OffenseId, (byte)a.SkillId); acted.Add(a.OffenseId); }
            else if (a.SkillType is >= 1 and <= 4 && !_retired.Contains(pet)) Switch(a.OffenseId, a.OffenseIndex);
            if (_retired.Contains(pet) && a.SkillType != CombatSession.SkillTypeChangeSpirit) continue;
            if (Known(a.DefenseId) && !_retired.Contains(new(a.DefenseId, a.DefenseIndex))) Switch(a.DefenseId, a.DefenseIndex);
            bool continuing = a.SkillId == Cloud && _states.TryGetValue(pet, out var running)
                && running.CloudStart > 0 && _round > running.CloudStart && _round <= running.CloudStart + 2 && CloudPpSpent(pet, a) != true;
            if (continuing && a.SkillType == 1 && CloudPpSpent(pet, a) is null) _states[pet].CloudUncertain = true;
            bool primary = a.SkillType == 1 && !continuing && Executed(a) && acted.Add(a.OffenseId);
            if (primary) chosen[pet] = a.SkillId;
            bool weatherHandled = false;
            // 平川清天气、嘶风召沃土均在威力前；变化先计入，再判断满5消费。
            if (primary && a.SkillId is Plain or Wind && a.Weather != 0)
            { ChangeWeather(a.Weather, _round + a.SkillBgFlag); weatherHandled = true; }
            if (_states.TryGetValue(pet, out var state))
            {
                if (primary) Use(pet, state, a);
                if (a.SkillId == Cloud && Executed(a) && cloudDone.Add(pet)) CloudSegment(pet, state, a, primary, chosen.GetValueOrDefault(pet));
                if (primary && a.SkillId == Moon && a.Weather != 0)
                { ChangeWeather(a.Weather, _round + a.SkillBgFlag); weatherHandled = true; }
                // 独立提示回复是当前技能资源结算后的读数，不能再从此数减一次络月/满5消耗。
                // 主动正文可先记录提示；同一在场位的后到瀚海尾头有自己的完整提示时再校正。
                if (primary && Hint(pet, a.SkillId) is { Count: > 0 } hints)
                {
                    state.Values = hints;
                    state.Evidence = a.SkillId == Sea ? "已按瀚海独立提示回复校准（召唤前）。" : "已按专属清PP/回PP及同额提示回复校准。";
                    if (a.Weather != 0 && !weatherHandled && a.SkillId != Sea)
                    {
                        // 其他技能未证明提示与天气的相对顺序，保留提示在变更前/后的两种值。
                        ChangeWeather(a.Weather, _round + a.SkillBgFlag); state.Values.UnionWith(hints); weatherHandled = true;
                    }
                }
                // 212618 R13、221222 R7、221555 R10：主动头与随后的瀚海被动报不同读数。
                // 必须是本轮同宠的主动后实收清PP、回PP与等额回复，不跨轮或给别的宠物读数。
                if (a is { SkillId: Sea, SkillType: 5, Weather: 0, IsMiss: false }
                    && chosen.TryGetValue(pet, out uint used) && used != Sea && CarriesSea(pet) == true)
                {
                    var tailHints = SeaPpHints(pet, a.AttackAffects).Distinct().ToArray();
                    if (tailHints.Length == 1)
                    {
                        state.Values = new() { tailHints[0] };
                        state.Evidence = "已按本轮瀚海尾段清PP、回PP和同额回复校准。";
                    }
                }
            }
            foreach (var af in a.AttackAffects)
            {
                string key = JsonSerializer.Serialize(new { a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, af.Id, af.Index, af.IsPp, af.HpVar, af.ProVars, af.PpVar, af.HasAllHp, af.AllSpiritsHp });
                if (deltas.Add(key)) Update(af);
            }
            if (a.Weather != 0 && !weatherHandled) ChangeWeather(a.Weather, _round + a.SkillBgFlag);
        }
        if (Weather(_weather) && _weatherEnd > 0 && _weatherEnd <= _decisionRound) ChangeWeather(100, 0);
    }
    private HashSet<int>? Hint(Pet pet, uint skill)
    {
        if (skill != Sea && CarriesSea(pet) != true) return null;
        var hints = new HashSet<int>();
        foreach (var a in _events.OfType<AttackResInfo>().Where(a => a.OffenseId == pet.Uin && a.OffenseIndex == pet.Index
            && a.SkillType == 1 && a.SkillId == skill))
        {
            var own = a.AttackAffects.Where(f => f.Id == pet.Uin && f.Index == pet.Index).ToArray();
            var heals = own.Where(f => f.HpVar.HitTimes > 0 && f.HpVar.HpV is >= 1 and <= 5).Select(f => (int)f.HpVar.HpV).ToHashSet();
            if (a.SkillId == Sea && a.SkillType == 1)
            {
                // 瀚海大回复后独立的1–5点提示段；只有小额普通治疗不能冒充提示。
                if (own.Count(f => f.HpVar.HitTimes > 0 && f.HpVar.HpV > 0) >= 2) hints.UnionWith(heals);
                continue;
            }
            hints.UnionWith(SeaPpHints(pet, own));
        }
        return hints.Count > 0 ? hints : null;
    }

    private IEnumerable<int> SeaPpHints(Pet pet, IEnumerable<AttackAffect> affects)
    {
        int slot = Array.IndexOf(Live(pet)?.SkillIds ?? Array.Empty<ushort>(), (ushort)Sea);
        if (slot < 0) yield break;
        bool cleared = false;
        int restored = 0;
        foreach (var af in affects.Where(f => f.Id == pet.Uin && f.Index == pet.Index))
        {
            if (af.IsPp && af.PpVar.Length > slot)
            {
                int pp = af.PpVar[slot];
                if (pp == 0) cleared = true;
                restored = cleared && pp is >= 1 and <= 5 ? pp : 0;
            }
            if (restored > 0 && af.HpVar.HitTimes > 0 && af.HpVar.HpV == restored)
                yield return restored;
        }
    }
    private void Use(Pet pet, State state, AttackResInfo a)
    {
        if (a.SkillId == Sea) { state.SoilEnd = _round + 6; state.SoilUncertain = false; }
        if (a.SkillId == Moon && !a.IsMiss)
        {
            var gain = DeadPpGains(Enemy(pet.Uin));
            bool purified = a.AttackAffects.Any(f => f.Id == pet.Uin && f.Index != pet.Index
                && f.BuffVars.Any(b => b.BuffType == 2 && b.Id is >= 1 and <= 13));
            Map(state, n =>
            {
                int left = n >= 3 ? n / 2 : n; // 消耗ceil(n/2)。
                bool? absent = a.Weather != 0 ? !Weather(a.Weather) : n >= 3 || purified ? true : _weather < 0 ? null : !Weather(_weather);
                return absent == false ? new[] { left } : absent == true ? gain.Select(g => left + g) : gain.Select(g => left + g).Append(left);
            });
        }
        if ((state.SoilEnd > _round || state.SoilUncertain) && _catalog?.Skill(a.SkillId) is { Property: 9, PowerValue: > 0, DamageType: 1 or 2 } && !a.IsMiss)
        {
            var sp = _pets.GetValueOrDefault(pet);
            int attack = sp?.Stages[0] ?? 0;
            var changes = a.AttackAffects.Where(f => f.Id == pet.Uin && f.Index == pet.Index).Select(f => (int)f.ProVars.Pa).ToArray();
            foreach (int delta in changes) attack = Math.Clamp(attack + delta, -6, 6);
            int reset = Clamp((int)Math.Ceiling(1 + attack * 0.5));
            int possible = Clamp((int)Math.Ceiling(1 + Math.Min(6, attack + 1) * 0.5));
            // 嘶风的倒置/减半与满5段可能分块交错；无专属提示时不拿最终物攻冒充消费时物攻。
            if (a.SkillId == Wind)
            { Map(state, n => n == 5 ? Enumerable.Range(0, state.SoilUncertain ? 6 : 5) : new[] { n }); return; }
            // 平川自己的前置物攻+1不证明瀚海满5段的+1已结算；无提示需保留两阶段。
            Map(state, n => n != 5 ? new[] { n } : (sp is not null && (sp.IntensifyLock & 1) != 0
                ? new[] { reset } : new[] { reset, possible }).Concat(state.SoilUncertain ? new[] { n } : Array.Empty<int>()));
        }
    }
    private int[] DeadPpGains(uint uid)
    {
        var team = _pets.Where(p => p.Key.Uin == uid && p.Key.Index != _active.GetValueOrDefault(uid)).Select(p => p.Value).ToArray();
        if (team.Any(p => p.Id == 0 || p.MaxHp == 0)) return new[] { 0, 1, 2 };
        var deadPets = team.Where(p => p.Hp == 0).ToArray();
        if (deadPets.Length == 0) return new[] { 0 };
        if (deadPets.Any(p => !p.PpKnown)) return new[] { 0, 1, 2 };
        int best = deadPets.Max(p => p.Pps.Sum(pp => (int)pp));
        var totals = new List<(int Left, int Max)>();
        // 已知总PP先完成选择；未被选中者的技能上限缺项不污染选中者的占比。
        foreach (var dead in deadPets.Where(p => p.Pps.Sum(pp => (int)pp) == best))
        {
            if (dead.SkillIds.Any(id => id == 0)) return new[] { 0, 1, 2 };
            int left = 0, max = 0;
            for (int i = 0; i < 4; i++)
            {
                if (PpImmunity.Contains(dead.SkillIds[i])) continue;
                int ppMax = _catalog?.Skill(dead.SkillIds[i])?.PpMax ?? 0;
                if (ppMax <= 0) return new[] { 0, 1, 2 };
                left += dead.Pps[i]; max += ppMax;
            }
            totals.Add((left, max));
        }
        if (totals.Count == 0) return new[] { 0 };
        // 先按全部剩余PP选阵亡目标；只有占比与清空的阶段排除免删技能。
        return totals.Select(p => p.Max == 0 ? 0 : p.Left * 2 >= p.Max ? 2 : p.Left * 5 >= p.Max ? 1 : 0).Distinct().ToArray();
    }
    private bool? CloudPpSpent(Pet pet, AttackResInfo a)
    {
        var actor = _pets.GetValueOrDefault(pet);
        int slot = actor is null ? -1 : Array.IndexOf(actor.SkillIds, (ushort)Cloud);
        if (actor is not { PpKnown: true } || slot < 0) return null;
        var pp = a.AttackAffects.FirstOrDefault(f => f.Id == pet.Uin && f.Index == pet.Index && f.IsPp && f.PpVar.Length >= 4)?.PpVar;
        if (pp is null) return null;
        if (pp[slot] >= actor.Pps[slot]) return false;
        // 全技能同步下降也可能是雷暴删PP，不能证明真正主动重施。
        return Enumerable.Range(0, 4).Where(i => i != slot).All(i => pp[i] >= actor.Pps[i]) ? true : null;
    }
    private void CloudSegment(Pet pet, State state, AttackResInfo a, bool primary, uint chosen)
    {
        bool freshPp = primary && CloudPpSpent(pet, a) == true;
        if (state.CloudStart == 0 || _round > state.CloudStart + 2 || freshPp)
        {
            if (!primary) { state.Values = Enumerable.Range(0, 6).ToHashSet(); state.CloudUncertain = true; state.Evidence = "浊云起始段缺失，保留砂金候选。"; return; }
            state.CloudStart = _round; state.CloudWeather = _weather; state.CloudUncertain = false;
            // 首段闪避附加的成功标志未公开，不能只凭技能名伪确认一次消费；提示读数可随后收窄。
            Map(state, n => n >= 3 ? new[] { n, n - 1 } : new[] { n });
            return;
        }
        if (state.CloudUncertain) { state.Values = Enumerable.Range(0, 6).ToHashSet(); state.Evidence = "浊云主动/续段身份未定，保留候选。"; return; }
        if (_round == state.CloudStart + 2)
        {
            bool? changed = state.CloudWeather < 0 || _weather < 0 ? null : Weather(state.CloudWeather) && WeatherKey(state.CloudWeather) != WeatherKey(_weather);
            Map(state, n => Maybe(n, n + 1, changed));
            var sp = _pets.GetValueOrDefault(pet);
            var observedHp = a.AttackAffects.Where(f => f.Id == pet.Uin && f.Index == pet.Index && f.HpVar.HitTimes > 0)
                .Select(f => (int)f.HpVar.HpLeft).Prepend(sp?.Hp ?? 0).ToArray();
            bool? low = sp is not { MaxHp: > 0 } ? null : observedHp.All(h => h <= 200) ? true : observedHp.All(h => h > 200) ? false : null;
            Map(state, n => n > 1 ? Maybe(n, n - 1, low) : new[] { n });
            bool? restore = false;
            if (chosen is not (0 or 204 or 205 or Cloud) && _catalog?.Skill(chosen) is { PowerValue: > 0, DamageType: 1 or 2 } power)
            {
                int powerSlot = sp is null ? -1 : Array.IndexOf(sp.SkillIds, (ushort)chosen);
                restore = sp is { PpKnown: true } && powerSlot >= 0 && power.PpMax > 0 ? sp.Pps[powerSlot] <= power.PpMax / 2 : null;
            }
            Map(state, n => n > 1 ? Maybe(n, n - 1, restore) : new[] { n });
            state.CloudStart = 0;
        }
        state.CloudWeather = _weather;
    }
    private void UpdateBuff(BuffAffect b)
    {
        if (_pets.TryGetValue(new(b.Id, b.Index), out var p) && (b.HasHpReceipt())) p.Hp = b.HpVar.HpLeft;
    }
    private void Update(AttackAffect af)
    {
        if (_pets.TryGetValue(new(af.Id, af.Index), out var p))
        {
            if (af.HasHpReceipt()) p.Hp = af.HpVar.HpLeft;
            if (af.IsPp && af.PpVar.Length >= 4)
            { af.PpVar.CopyTo(p.Pps, 0); p.PpKnown |= af.PpVar.Any(pp => pp > 0); }
            int[] delta = { af.ProVars.Pa, af.ProVars.Pd, af.ProVars.Ma, af.ProVars.Md, af.ProVars.Ve, af.ProVars.Sp, af.ProVars.Dp, af.ProVars.Crit };
            for (int i = 0; i < 8; i++) p.Stages[i] = Math.Clamp(p.Stages[i] + delta[i], i == 5 ? -12 : -6, 6);
        }
        if (af.HasAllHp)
            for (int i = 0; i < af.AllSpiritsHp.Count && i < 6; i++)
                if (_pets.TryGetValue(new(af.Id, (byte)(i + 1)), out var member)) member.Hp = af.AllSpiritsHp[i];
    }
    internal int? ConfirmedGold(uint owner, byte index) =>
        _states.TryGetValue(new(owner,index),out var state) && state.Values.Count == 1 ? state.Values.Single() : null;

    private bool Publish()
    {
        bool changed = false;
        foreach (var (uid, team) in new[] { (model.MyUin, model.MySpirits), (model.RivalUin, model.RivalSpirits) })
            foreach (var sp in team)
            {
                if (!Relevant(sp) || !_states.TryGetValue(new(uid, (byte)sp.Index), out var state))
                { changed |= sp.TalentDisplayMarks.Remove(SelfKey); continue; }
                string value = state.Values.Count == 1 ? state.Values.Single().ToString() : string.Join('/', state.Values.Order()) + "（候选）";
                int min = state.Values.Min(), max = state.Values.Max();
                string summary = min == max ? min.ToString() : state.Values.Count == max - min + 1 ? $"{min}–{max}" : string.Join("或", state.Values.Order());
                var mark = new TalentDisplayMark("sand_gold", $"砂金：{value} / 5\n自身全局资源，换下保留，本局结束清空。\n毒绞有天气入场、瀚海天气变更及专属技能可获得/消耗；未知PP不当0层。"
                    + (state.Evidence.Length > 0 ? "\n" + state.Evidence : ""), HoverOnly: true, Summary: "砂金 " + summary + "/5")
                    { ResourceLayers = min == max ? min : null };
                changed |= sp.TalentDisplayMarks.GetValueOrDefault(SelfKey) != mark;
                sp.TalentDisplayMarks[SelfKey] = mark;
            }
        return changed;
    }
}
