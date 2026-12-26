using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>镜影、复起与昏镜链接的只读展示；不改真实HP、PP、双防或伤害结算。</summary>
public sealed class MirrorPhoenixMechanics(CombatModel model, ContinuationMechanics continuations)
{
    public const uint Species = 2030, Guard = 2564, Mirror = 2565;
    public const ushort Talent = 27;
    public const string SelfKey = "mirror-phoenix/self", LinkKey = "mirror-phoenix/link";
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct Head(Pet Source, Pet Target, uint Skill);
    private sealed record HpFact(Pet Pet, HpVar Hp);
    private sealed record PpFact(Pet Pet, byte[] Pps);
    private sealed record AllFact(uint Uin, ushort[] Hp);
    private sealed class Own
    {
        public int Min, Max, RevivedMin, RevivedMax;
        public uint LastSkill;
        public Pet LastTarget;
        public int TargetEntry;
        public bool LinkAmbiguous;
        public Own Copy() => (Own)MemberwiseClone();
    }
    private sealed class Use(Head head)
    {
        public readonly Head Head = head;
        public bool Primary, Executed, OwnGuardEffect;
        public readonly List<object> Effects = new();
        public readonly Dictionary<string, int> Seen = new(StringComparer.Ordinal);
    }
    private readonly Dictionary<Pet, Own> _states = new(), _base = new();
    private readonly Dictionary<Pet, int> _hp = new(), _startHp = new();
    private readonly Dictionary<Pet, byte[]> _pps = new(), _startPps = new();
    private readonly Dictionary<uint, byte> _field = new(), _startField = new();
    private readonly Dictionary<uint, int> _entry = new(), _startEntry = new();
    private readonly Dictionary<Head, Use> _uses = new();
    private readonly List<object> _events = new();
    private readonly HashSet<string> _buffs = new(StringComparer.Ordinal);
    private readonly HashSet<(uint, byte, byte)> _swaps = new();
    private (Pet First, Pet Second)? _link, _startLink;
    private uint _round;
    private bool _begun, _complete;
    private bool Known(uint uid) => uid != 0 && (uid == model.MyUin || uid == model.RivalUin);
    private uint Enemy(uint uid) => uid == model.MyUin ? model.RivalUin : model.MyUin;
    private SpiritState? Find(Pet p) => !Known(p.Uin) ? null : BattleState.Find(p.Uin == model.MyUin ? model.MySpirits : model.RivalSpirits, p.Index);
    private IEnumerable<(Pet Pet, SpiritState Spirit)> Pets() => model.MySpirits.Select(s => (new Pet(model.MyUin, (byte)s.Index), s))
        .Concat(model.RivalSpirits.Select(s => (new Pet(model.RivalUin, (byte)s.Index), s)));
    private bool Eligible(Pet p) => Find(p) is { } s && (BloodRules.HasAwakenedTalent(s, Talent)
        || p.Uin == model.RivalUin && s.Id == Species && s.TalentId == 0);
    private int Cap(Pet p) => Find(p)?.MaxHp ?? 0;
    private Own Ensure(Pet p)
    {
        if (!_states.TryGetValue(p, out var s)) _states[p] = s = new() { Max = _complete ? 0 : Cap(p), RevivedMax = _complete ? 0 : 3 };
        return s;
    }
    private static bool RealHp(AttackAffect a) => a.HasHpReceipt();
    private static bool Executed(AttackResInfo a) => a.IsMiss || a.AttackAffects.Any(f => RealHp(f) || f.HasAllHp
        || f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0 || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
    public void Reset()
    {
        foreach (var (_, s) in Pets()) { s.TalentDisplayMarks.Remove(SelfKey); s.TalentDisplayMarks.Remove(LinkKey); s.TalentDisplayMarks.Remove(LinkKey + "/pending"); }
        _states.Clear(); _base.Clear(); _hp.Clear(); _startHp.Clear(); _pps.Clear(); _startPps.Clear(); _field.Clear(); _startField.Clear(); _entry.Clear(); _startEntry.Clear();
        _uses.Clear(); _events.Clear(); _buffs.Clear(); _swaps.Clear(); _link = _startLink = null; _round = 0; _begun = _complete = false;
    }
    public void Begin()
    {
        _begun = true; _complete = model.Round == 0;
        _field[model.MyUin] = (byte)model.MyActiveIndex; _field[model.RivalUin] = (byte)model.RivalActiveIndex;
        foreach (var (p, s) in Pets()) { _hp[p] = s.Hp; if (Eligible(p)) Ensure(p); }
        Publish();
    }
    private void Enter(uint uid, byte index)
    {
        if (!Known(uid) || index is < 1 or > 6 || Find(new(uid, index)) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid); if (old == index) return;
        if (_states.TryGetValue(new(uid, old), out var leaving)) leaving.LastSkill = 0;
        _field[uid] = index; _entry[uid] = _entry.GetValueOrDefault(uid) + 1;
        // 换下不清镜影、已复起次数或已形成的链接。
    }
    public void OnReplace(ReplaceSpirit c)
    {
        if (!_begun) Begin();
        if (_round == 0) Replace(c, null);
        else if (_swaps.Add((c.Id, c.OldIndex, c.NewIndex)))
        { _events.Add(new ReplaceSpirit { Id = c.Id, OldIndex = c.OldIndex, NewIndex = c.NewIndex }); Rebuild(); }
        Publish();
    }
    private void Replace(ReplaceSpirit change, HashSet<uint>? acted)
    {
        byte old = _field.GetValueOrDefault(change.Id);
        // type2回包可只带新位置（原录224323 R1为2→2），离场者要从动作前场上位置读取。
        bool livingEntry = old != change.NewIndex && _hp.GetValueOrDefault(new(change.Id, old)) > 0
            && _hp.GetValueOrDefault(new(change.Id, change.NewIndex)) > 0;
        Enter(change.Id, change.NewIndex);
        if (livingEntry && _field.GetValueOrDefault(change.Id) == change.NewIndex
            && (acted is null || acted.Add(change.Id))) Gain(new(change.Id, change.NewIndex), 30);
        // 死亡后的补位既不加30，也不消费新上场宠物的主动行动资格。
    }
    public void ObserveRound(FightResult result, Func<AttackResInfo, int, bool>? implicitCarry = null, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < model.Round) return;
        if (!_begun) Begin();
        if (result.Round != _round)
        {
            if (result.Round > _round + 1)
            {
                _complete = false; _link = null;
                foreach (var (p, s) in _states) { s.Min = 0; s.Max = Cap(p); s.RevivedMax = 3; s.LastSkill = 0; }
            }
            _round = result.Round; _base.Clear(); foreach (var (p, s) in _states) _base[p] = s.Copy();
            _startHp.Clear(); foreach (var (p, s) in Pets()) _startHp[p] = s.Hp;
            _startPps.Clear(); foreach (var (p, s) in Pets()) if (s.PpKnown) _startPps[p] = (byte[])s.Pps.Clone();
            _startField.Clear(); foreach (var pair in _field) _startField.Add(pair.Key, pair.Value);
            _startEntry.Clear(); foreach (var pair in _entry) _startEntry.Add(pair.Key, pair.Value);
            _startLink = _link; _uses.Clear(); _events.Clear(); _buffs.Clear(); _swaps.Clear();
        }
        int order = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is BuffAffect buff)
            { if (_buffs.Add(JsonSerializer.Serialize(buff))) _events.Add(buff); continue; }
            if (block.Value is not AttackResInfo a) continue;
            order++; if (!Known(a.OffenseId)) continue;
            if (a.SkillType == CombatSession.SkillTypeEscape && result.CombatResInfo is { Finished: not 0 }) break;
            if (a.SkillType == 2 && a.SkillId is >= 1 and <= 6)
            {
                if (model.AttackActiveIndex(a, a.OffenseId, _field.GetValueOrDefault(a.OffenseId)) == a.SkillId
                    && _swaps.Add((a.OffenseId, a.OffenseIndex, (byte)a.SkillId)))
                    _events.Add(new ReplaceSpirit { Id = a.OffenseId, OldIndex = a.OffenseIndex, NewIndex = (byte)a.SkillId });
            }
            if (a.SkillType is < 1 or > 5) continue;
            var head = new Head(new(a.OffenseId, a.OffenseIndex), new(a.DefenseId, a.DefenseIndex), a.SkillId);
            if (!_uses.TryGetValue(head, out var use)) { _uses[head] = use = new(head); _events.Add(use); }
            bool firstExecution = !use.Executed && Executed(a) && !CombatModel.IsPpOnlySupplement(a);
            use.Executed |= firstExecution;
            if (firstExecution) { _events.Remove(use); _events.Add(use); }
            use.Primary |= a.SkillType == 1
                && !continuations.IsConfirmedContinuation(a, order) && implicitCarry?.Invoke(a, order) != true;
            var occurrence = new Dictionary<string, int>(StringComparer.Ordinal);
            void Add(string kind, object fact)
            {
                string signature = kind + JsonSerializer.Serialize(fact, fact.GetType());
                int count = occurrence.GetValueOrDefault(signature) + 1; occurrence[signature] = count;
                if (count > use.Seen.GetValueOrDefault(signature)) { use.Seen[signature] = count; use.Effects.Add(fact); }
            }
            foreach (var f in a.AttackAffects)
            {
                var receiver = new Pet(f.Id, f.Index);
                use.OwnGuardEffect |= receiver == head.Source && !f.IsPp && (f.BuffVars.Count > 0 || f.ImmunityVars.Count > 0
                    || f.ProVars != new SpiritProps(0, 0, 0, 0, 0, 0, 0, 0));
                if (RealHp(f)) Add("hp", new HpFact(receiver, f.HpVar));
                if (f.IsPp && f.PpVar.Length >= 4) Add("pp", new PpFact(receiver, (byte[])f.PpVar.Clone()));
                if (f.HasAllHp) Add("all", new AllFact(f.Id, f.AllSpiritsHp.ToArray()));
            }
        }
        Rebuild(); Publish(); trace?.Invoke($"mirror-phoenix round={_round} holders={_states.Count}");
    }
    private void Gain(Pet p, int amount)
    {
        if (amount <= 0 || !Eligible(p)) return;
        var s = Ensure(p); int cap = Cap(p);
        s.Min = (int)Math.Min(cap, (long)s.Min + amount); s.Max = (int)Math.Min(cap, (long)s.Max + amount);
    }
    private void Health(Pet p, HpVar h, Dictionary<Pet, bool> pending, bool guardHeal)
    {
        if (!Known(p.Uin)) return;
        int before = _hp.GetValueOrDefault(p, Find(p)?.Hp ?? 0), cap = Cap(p);
        if (Eligible(p) && h.HpV < 0) pending[p] = h.HpLeft == 1 && before > 1;
        if (h.HpV > 0 && Eligible(p))
        {
            var s = Ensure(p);
            // 同一伤害动作内“受伤至1→按镜影额回血”是复起证据，排除这次回血的任何溢出。
            bool revival = pending.GetValueOrDefault(p) && before == 1 && s.RevivedMin < 3
                && h.HpV >= s.Min && h.HpV <= s.Max && h.HpLeft == Math.Min(cap, 1 + h.HpV);
            if (revival)
            {
                s.Min = s.Max = 0; s.RevivedMin = Math.Min(3, s.RevivedMin + 1); s.RevivedMax = Math.Min(3, s.RevivedMax + 1);
            }
            else if (h.HpLeft == Math.Min(cap, before + h.HpV))
            {
                Gain(p, Math.Max(0, h.HpV - Math.Max(0, h.HpLeft - before)));
                if (guardHeal && before * 5 < cap) Gain(p, h.HpV);
            }
            else { s.Min = 0; s.Max = cap; } // 缺少前置HP或合并结算，不能凭绝对HP伪造精确溢出。
            pending.Remove(p);
        }
        _hp[p] = h.HpLeft;
    }
    private void ApplyBuff(BuffAffect b, Dictionary<Pet, bool> pending)
    {
        if (b.HasHpReceipt()) Health(new(b.Id, b.Index), b.HpVar, pending, false);
        if (b.Other is { } other) ApplyBuff(other, pending);
    }
    private void Pp(PpFact fact, Dictionary<Pet, bool> pending)
    {
        var p = fact.Pet;
        if (pending.GetValueOrDefault(p) && Eligible(p) && _pps.TryGetValue(p, out var before))
        {
            var s = Ensure(p); int grant = s.RevivedMin == 0 ? 2 : 1;
            if (s.Min == 0 && s.Max == 0 && s.RevivedMin == s.RevivedMax && s.RevivedMin < 2
                && Enumerable.Range(0, 4).All(i => fact.Pps[i] - before[i] == grant))
            { s.RevivedMin++; s.RevivedMax++; pending.Remove(p); }
        }
        _pps[p] = fact.Pps;
    }
    private void Rebuild()
    {
        _states.Clear(); foreach (var (p, s) in _base) _states[p] = s.Copy();
        _hp.Clear(); foreach (var pair in _startHp) _hp.Add(pair.Key, pair.Value);
        _pps.Clear(); foreach (var pair in _startPps) _pps.Add(pair.Key, pair.Value);
        _field.Clear(); foreach (var pair in _startField) _field.Add(pair.Key, pair.Value);
        _entry.Clear(); foreach (var pair in _startEntry) _entry.Add(pair.Key, pair.Value);
        _link = _startLink;
        var acted = new HashSet<uint>();
        var pending = new Dictionary<Pet, bool>();
        void FinishPending()
        {
            foreach (var (candidate, possible) in pending)
                if (possible && Eligible(candidate))
                {
                    var s = Ensure(candidate);
                    if (s.RevivedMin < 3) { s.Min = 0; s.RevivedMax = Math.Min(3, s.RevivedMax + 1); }
                }
            pending.Clear();
        }
        foreach (var e in _events)
        {
            if (e is ReplaceSpirit c) { FinishPending(); Replace(c, acted); continue; }
            if (e is BuffAffect b) { ApplyBuff(b, pending); continue; }
            if (e is not Use use) continue;
            var p = use.Head.Source; var target = use.Head.Target;
            bool active = _field.GetValueOrDefault(p.Uin) == p.Index && _hp.GetValueOrDefault(p) > 0;
            int guardSlot = Find(p) is { } holder ? Array.IndexOf(holder.SkillIds, (ushort)Guard) : -1;
            bool guardProof = use.Head.Skill != Guard || use.OwnGuardEffect
                || use.Effects.OfType<HpFact>().Any(h => h.Pet == p && h.Hp.HpV > 0)
                || guardSlot >= 0 && _pps.TryGetValue(p, out var oldPp)
                    && use.Effects.OfType<PpFact>().Any(f => f.Pet == p && f.Pps[guardSlot] < oldPp[guardSlot]);
            // 鸾凤的六回合固伤也可能用type1发送；只有敌方固伤不足以证明又主动出招。
            bool primary = use.Primary && use.Executed && active && guardProof && acted.Add(p.Uin);
            if (primary) FinishPending(); // 下一次独立主动的普通治疗不能冒充上次复起。
            if (primary && (Eligible(p) || Find(p)?.Id == Species || use.Head.Skill == Mirror || _states.ContainsKey(p)))
            {
                var s = Ensure(p); Gain(p, 30);
                if (use.Head.Skill == Mirror && s.LastSkill == Mirror && s.LastTarget == target
                    && s.TargetEntry == _entry.GetValueOrDefault(target.Uin) && _field.GetValueOrDefault(target.Uin) == target.Index)
                {
                    var matches = Pets().Where(x => x.Pet.Uin == p.Uin && x.Spirit.Id > 0
                        && x.Spirit.Id == Find(target)?.Id && _hp.GetValueOrDefault(x.Pet) > 0).Select(x => x.Pet).ToArray();
                    if (matches.Length > 0) foreach (var value in _states.Values) value.LinkAmbiguous = false;
                    if (matches.Length == 1) { _link = (target, matches[0]); s.LinkAmbiguous = false; }
                    else if (matches.Length > 1) { _link = null; s.LinkAmbiguous = true; }
                }
                s.LastSkill = use.Head.Skill; s.LastTarget = target; s.TargetEntry = _entry.GetValueOrDefault(target.Uin);
            }
            foreach (var f in use.Effects)
            {
                if (f is HpFact h) Health(h.Pet, h.Hp, pending, primary && use.Head.Skill == Guard && h.Pet == p);
                if (f is PpFact pp) Pp(pp, pending);
                if (f is AllFact allHp)
                    for (int i = 0; i < Math.Min(6, allHp.Hp.Length); i++)
                    {
                        var all = new Pet(allHp.Uin, (byte)(i + 1)); int absolute = allHp.Hp[i];
                        if (_hp.GetValueOrDefault(all) != absolute && Eligible(all)) { var s = Ensure(all); s.Min = 0; s.Max = Cap(all); }
                        _hp[all] = absolute; // 只快照不猜治疗额度、溢出或复活。
                    }
            }
        }
        FinishPending();
    }
    private static string Range(int min, int max) => min == max ? min.ToString() : min + "–" + max;
    private void Publish()
    {
        foreach (var (p, spirit) in Pets())
        {
            spirit.TalentDisplayMarks.Remove(LinkKey);
            spirit.TalentDisplayMarks.Remove(LinkKey + "/pending");
            if (_states.TryGetValue(p, out var pending) && pending.LinkAmbiguous)
                spirit.TalentDisplayMarks[LinkKey + "/pending"] = new("phoenix_link", "昏镜已触发新链接；本方同种存活宠物不唯一，具体对象未确认，旧链接已撤下。", Summary: "镜链?") { Origin = MarkOrigin.Self };
            if (!Eligible(p)) { spirit.TalentDisplayMarks.Remove(SelfKey); continue; }
            var s = Ensure(p); string count = Range(s.Min, s.Max), revived = Range(s.RevivedMin, s.RevivedMax);
            string assumed = BloodRules.HasAwakenedTalent(spirit, Talent) ? "" : "对手血脉未公开，以下按镜影涅槃推算。\n";
            spirit.TalentDisplayMarks[SelfKey] = new("mirror_phoenix", assumed + $"镜影：{count}/{Cap(p)}；已复活{revived}/3次。\n"
                + "实际主动出招或非死亡换入＋30；死亡补位不计。普通回血溢出转镜影；鸾凤回血前低于20%精力时另获本次回复额度。\n"
                + "血脉复起清空镜影，其回血不再转镜影。每次复起双防能力值降低10%；第1/2次全技能回复2/1PP。\n"
                + "镜影与复起抗性下降换下保留；鸾凤防控外全PP为0且次数未尽时，受伤触发致命复起。"
                + (s.LinkAmbiguous ? "\n本次同种队友不唯一，链接对象未确认。" : ""), count,
                Summary: $"镜影{count}/{Cap(p)}·复活{revived}/3")
                { ResourceLayers = s.Min == s.Max ? s.Min : null,
                    SecondaryLayers = s.RevivedMin == s.RevivedMax ? s.RevivedMin : null };
        }
        if (_link is not { } link) return;
        foreach (var (p, other) in new[] { (link.First, link.Second), (link.Second, link.First) })
            if (Find(p) is { } spirit)
                spirit.TalentDisplayMarks[LinkKey] = new("phoenix_link", $"昏镜链接：{(other.Uin == model.MyUin ? "我方" : "对方")}#{other.Index}。\n双方精力回复效果降低20%；任一方原受伤害的20%转移给另一方。\n全场仅一对；重新链接替换旧关系。",
                    HoverOnly: false, Summary: "镜链")
                { Origin = p == link.First ? MarkOrigin.Enemy : spirit.Id == Species ? MarkOrigin.Self : MarkOrigin.Ally };
    }
    internal (int Min, int Max, int RevivedMin, int RevivedMax)? Read(uint uid, byte index) => _states.TryGetValue(new(uid, index), out var s)
        ? (s.Min, s.Max, s.RevivedMin, s.RevivedMax) : null;
}
