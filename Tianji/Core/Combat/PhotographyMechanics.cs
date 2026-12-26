using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

/// <summary>
/// 姝绒·拍照大师的只读展示推断。只发布TalentDisplayMarks，不修改HP、PP、技能、防控或发送数据。
/// 用户提供的详细解析优先：第4张完美照片立即获得2残影；满幅威力技先判技能阈值再消费残影。
/// </summary>
public sealed class PhotographyMechanics
{
    public const uint Species = 3432, Compose = 3968, Focus = 3969, Snapshot = 3970, Cheese = 3971;
    public const ushort Talent = 131;
    private const string SelfKey = "photography/self", Prefix = "photography/";
    private readonly CombatModel _model;
    private readonly record struct Pet(uint Uin, byte Index);
    private readonly record struct ActionKey(uint Uin, byte Index, byte Type, uint Skill);
    private sealed class Picture
    {
        public readonly HashSet<uint> Skills;
        public int Unknown, Shadows;
        public bool Full;
        public int Count => Skills.Count + Unknown;
        public Picture(IEnumerable<uint>? skills = null, int unknown = 0, int shadows = 0, bool full = false)
        { Skills = skills is null ? new() : new(skills); Unknown = unknown; Shadows = shadows; Full = full; }
        public Picture Copy() => new(Skills, Unknown, Shadows, Full);
        public string Key => string.Join(',', Skills.Order()) + $"/{Unknown}/{Shadows}/{Full}";
    }
    private sealed class Camera
    {
        public int Paper = 10;
        public List<Picture> Pictures = new() { new() };
        public uint CheeseStarted, CheeseCertainUntil, CheesePossibleUntil;
    }
    private sealed record Shot(Pet Target, bool HasPaper);
    private sealed record Debuff(Pet Target, uint Until, string Key);
    private readonly Dictionary<Pet, Camera> _cameras = new();
    private readonly Dictionary<uint, byte> _field = new();
    private readonly Dictionary<uint, AttackResInfo> _choices = new();
    private readonly HashSet<uint> _used = new();
    private readonly HashSet<string> _blocks = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, Shot> _shots = new();
    private readonly HashSet<Pet> _ambiguousCheese = new();
    private readonly Dictionary<(Pet Pet, uint Skill), (uint Start, uint Round, int Phase, int Length)> _chains = new();
    private readonly Dictionary<Pet, (uint Start, uint Until)> _cheeseAll = new();
    private readonly Dictionary<string, Debuff> _debuffs = new(StringComparer.Ordinal);
    // 效果补帧仍处理；同一动作头只校正一次在场位，续段不能让离场宠返场。
    private readonly HashSet<string> _entryHeads = new(StringComparer.Ordinal);
    private readonly Dictionary<Pet, uint> _explicitLeft = new();
    private CombatCatalog? _catalog;
    private uint _round, _decisionRound;
    private int _weather;

    public PhotographyMechanics(CombatModel model) => _model = model;
    private bool Known(uint uid) => uid != 0 && (uid == _model.MyUin || uid == _model.RivalUin);
    private SpiritState? Find(Pet pet) => pet.Uin == _model.MyUin ? BattleState.Find(_model.MySpirits, pet.Index)
        : pet.Uin == _model.RivalUin ? BattleState.Find(_model.RivalSpirits, pet.Index) : null;
    private bool Eligible(Pet pet) => Find(pet) is { } sp && (BloodRules.HasAwakenedTalent(sp, Talent)
        || pet.Uin == _model.RivalUin && sp.Id == Species && sp.TalentId == 0);
    private bool Assumed(Pet pet) => Find(pet) is { TalentId: 0 } && pet.Uin == _model.RivalUin;

    public void Reset()
    {
        foreach (var sp in _model.MySpirits.Concat(_model.RivalSpirits))
            foreach (string key in sp.TalentDisplayMarks.Keys.Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToArray())
                sp.TalentDisplayMarks.Remove(key);
        _entryHeads.Clear(); _explicitLeft.Clear(); _cameras.Clear(); _field.Clear(); _choices.Clear(); _used.Clear(); _blocks.Clear();
        _shots.Clear(); _ambiguousCheese.Clear(); _chains.Clear(); _cheeseAll.Clear(); _debuffs.Clear();
        _round = _decisionRound = 0; _weather = 0; _catalog = null;
    }
    public void Begin()
    {
        Enter(_model.MyUin, (byte)_model.MyActiveIndex);
        Enter(_model.RivalUin, (byte)_model.RivalActiveIndex);
        PublishAll();
    }
    private void Enter(uint uid, byte index)
    {
        var pet = new Pet(uid, index);
        if (!Known(uid) || index is < 1 or > 6 || Find(pet) is not { Id: > 0 }) return;
        byte old = _field.GetValueOrDefault(uid);
        if (old == index) return;
        if (old > 0)
        {
            var leaving = new Pet(uid, old);
            foreach (var key in _chains.Keys.Where(k => k.Pet == leaving).ToArray()) _chains.Remove(key);
            if (_cameras.TryGetValue(leaving, out var previous)) previous.CheeseCertainUntil = 0;
        }
        _field[uid] = index;
        if (!Eligible(pet)) return;
        if (!_cameras.TryGetValue(pet, out var camera)) _cameras[pet] = camera = new();
        camera.Paper = 10; // 只在真实进入不同在场位时重置；照片不清空。
    }
    private bool DepartedAction(AttackResInfo a) => a.SkillType != 2
        && _explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))
        && _field.GetValueOrDefault(a.OffenseId) != a.OffenseIndex;
    private void ExplicitEnter(uint uid, byte oldIndex, byte newIndex)
    {
        if (!Known(uid) || newIndex is < 1 or > 6 || Find(new(uid, newIndex)) is not { Id: > 0 }) return;
        // Replace通知可能早于该自然轮首帧；至少覆盖当前/下一自然轮，不能在首帧到达时清掉。
        if (oldIndex != newIndex) _explicitLeft[new(uid, oldIndex)] = Math.Max(_round, _model.Round) + 1;
        _explicitLeft.Remove(new(uid, newIndex));
        Enter(uid, newIndex);
    }
    public void OnReplace(ReplaceSpirit cs)
    {
        if (!_field.ContainsKey(cs.Id) && cs.OldIndex > 0) _field[cs.Id] = cs.OldIndex;
        ExplicitEnter(cs.Id, cs.OldIndex, cs.NewIndex);
        PublishAll();
    }
    internal byte FieldIndex(uint uid) => _field.GetValueOrDefault(uid);
    public bool BeginDecision(uint round)
    {
        if (round > _decisionRound) _decisionRound = round;
        bool changed = Expire(round);
        return PublishAll() || changed;
    }
    private bool Expire(uint round)
    {
        bool changed = false;
        foreach (var pair in _debuffs.Where(p => p.Value.Until <= round).ToArray())
        {
            if (Find(pair.Value.Target) is { } target) changed |= target.TalentDisplayMarks.Remove(pair.Value.Key);
            _debuffs.Remove(pair.Key);
        }
        return changed;
    }
    private static bool HasExecution(AttackResInfo a) => a.IsMiss || a.AttackAffects.Count > 0;
    private static ActionKey Key(AttackResInfo a) => new(a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId);
    private bool Continuing(AttackResInfo a, uint round)
    {
        var pet = new Pet(a.OffenseId, a.OffenseIndex);
        if (a.SkillId == Cheese && _cheeseAll.TryGetValue(pet, out var cheese)
            && cheese.Start < round && cheese.Until >= round) return true;
        return _chains.TryGetValue((pet, a.SkillId), out var c) && c.Start < round
            && (c.Round == round && c.Phase > 1 || c.Round + 1 == round && c.Phase < c.Length);
    }
    private void TrackActiveChain(AttackResInfo a, uint round)
    {
        int length = a.SkillId switch { 2434 => 4, 3491 or 3911 => 3,
            3268 => Math.Clamp(2 + (a.OffenseId == _model.MyUin ? _model.RivalSpirits : _model.MySpirits).Sum(s => s.GangB), 2, 5), _ => 1 };
        if (length == 1 && _catalog?.Skill(a.SkillId)?.Description is { } text)
        {
            var match = Regex.Match(text, @"连续([2-9二三四五六七八九])回合发动");
            if (match.Success)
            { char n = match.Groups[1].Value[0]; length = char.IsAsciiDigit(n) ? n - '0' : "〇一二三四五六七八九".IndexOf(n); }
        }
        if (length > 1) _chains[(new(a.OffenseId, a.OffenseIndex), a.SkillId)] = (round, round, 1, length);
    }
    private void AdvanceContinuation(AttackResInfo a, uint round)
    {
        var key = (new Pet(a.OffenseId, a.OffenseIndex), a.SkillId);
        if (_chains.TryGetValue(key, out var c) && c.Round + 1 == round)
            _chains[key] = (c.Start, round, Math.Min(c.Length, c.Phase + 1), c.Length);
    }
    private void FinishUnresolved()
    {
        foreach (var pair in _shots)
            if (_cameras.TryGetValue(pair.Key, out var camera)) camera.Pictures = TakePhoto(camera.Pictures, null, pair.Value.HasPaper);
        foreach (var pet in _ambiguousCheese)
            if (_cameras.TryGetValue(pet, out var camera))
            {
                // 只有茄子头时，不能判定是自动续段还是主动重开；保留两种残影消费可能。
                camera.Pictures = Compact(camera.Pictures.Concat(PowerUse(camera.Pictures)));
                camera.CheesePossibleUntil = Math.Max(camera.CheesePossibleUntil, _round + 2);
                _cheeseAll[pet] = (camera.CheeseStarted, camera.CheesePossibleUntil);
            }
        _shots.Clear(); _ambiguousCheese.Clear();
    }
    public void ObserveRound(FightResult result, CombatCatalog? cat, Action<string>? trace = null)
    {
        if (result.Round < _round || result.Round < _model.Round) return;
        if (_cameras.Count == 0 && _debuffs.Count == 0 && !_model.MySpirits.Concat(_model.RivalSpirits).Any(s => s.TalentId == Talent || s.Id == Species || s.SkillIds.Any(id => (uint)id is >= Compose and <= Cheese))) return;
        _catalog = cat;
        if (_field.Count == 0) Begin();
        if (_round != result.Round)
        {
            FinishUnresolved();
            _entryHeads.Clear();
            foreach (var departed in _explicitLeft.Where(x => x.Value < result.Round).Select(x => x.Key).ToArray()) _explicitLeft.Remove(departed);
            _round = result.Round; _choices.Clear(); _used.Clear(); _blocks.Clear();
            _weather = _model.State.WeatherEndRound > result.Round ? _model.State.WeatherId : 0;
        }
        Expire(Math.Max(_round, _decisionRound));
        // 茄子等确认的续段先排除，再选择该侧真正的正式动作；续段不抢占主动位置。
        foreach (var a in result.Blocks.Select(b => b.Value).OfType<AttackResInfo>())
        {
            if (!Known(a.OffenseId) || DepartedAction(a) || a.SkillType is < 1 or > 4 || a.SkillType == 1 && Continuing(a, _round)) continue;
            if (_choices.TryAdd(a.OffenseId, a)) continue;
            var old = _choices[a.OffenseId];
            if (Key(old) == Key(a) && !HasExecution(old) && HasExecution(a)) _choices[a.OffenseId] = a;
        }
        foreach (var pair in _shots.ToArray())
            if (TryResolve(pair.Value.Target, out uint? targetSkill))
            {
                if (_cameras.TryGetValue(pair.Key, out var camera)) camera.Pictures = TakePhoto(camera.Pictures, targetSkill, pair.Value.HasPaper);
                _shots.Remove(pair.Key);
            }
        foreach (var block in result.Blocks)
        {
            if (block.Value is not AttackResInfo a || !Known(a.OffenseId) || !_blocks.Add(JsonSerializer.Serialize(a))) continue;
            if (a.SkillType != 5 && _entryHeads.Add(JsonSerializer.Serialize(new {
                a.OffenseId, a.OffenseIndex, a.SkillType, a.SkillId, a.DefenseId, a.DefenseIndex })))
            {
                if (a.SkillType == 2)
                { if (a.SkillId is >= 1 and <= 6) ExplicitEnter(a.OffenseId, a.OffenseIndex, (byte)a.SkillId); }
                else if (!_explicitLeft.ContainsKey(new(a.OffenseId, a.OffenseIndex))) Enter(a.OffenseId, a.OffenseIndex);
                if (!_explicitLeft.ContainsKey(new(a.DefenseId, a.DefenseIndex))) Enter(a.DefenseId, a.DefenseIndex);
            }
            var pet = new Pet(a.OffenseId, a.OffenseIndex);
            bool continued = a.SkillType is 1 or 5 && a.SkillId != 0 && HasExecution(a) && Continuing(a, _round);
            if (continued)
            {
                AdvanceContinuation(a, _round);
                if (!DepartedAction(a) && a.SkillType == 1 && a.SkillId == Cheese && !_used.Contains(a.OffenseId) && Eligible(pet)) _ambiguousCheese.Add(pet);
            }
            bool first = !DepartedAction(a) && _choices.TryGetValue(a.OffenseId, out var chosen) && Key(chosen) == Key(a);
            if (first && a.SkillType is >= 2 and <= 4)
            { _used.Add(a.OffenseId); _ambiguousCheese.Remove(pet); }
            if (first && a.SkillType == 1 && a.SkillId != 0 && HasExecution(a) && !continued && _used.Add(a.OffenseId))
            {
                _ambiguousCheese.Remove(pet);
                TrackActiveChain(a, _round);
                if (a.SkillId == Cheese && _weather == 0) _cheeseAll[pet] = (_round, _round + 2);
                if (Eligible(pet) && _cameras.TryGetValue(pet, out var camera))
                    Active(camera, pet, a, trace);
            }
            if (a.Weather != 0) _weather = a.Weather;
        }
        PublishAll();
    }
    private bool TryResolve(Pet target, out uint? skill)
    {
        skill = null;
        if (!_choices.TryGetValue(target.Uin, out var a)) return false;
        if (a.SkillType != 1 || a.OffenseIndex != target.Index) { skill = 0; return true; }
        if (!HasExecution(a) || a.SkillId == 0) return false;
        skill = a.SkillId; return true;
    }
    private void Active(Camera camera, Pet owner, AttackResInfo a, Action<string>? trace)
    {
        bool power = a.SkillId is Snapshot or Cheese || _catalog?.Skill(a.SkillId) is { DamageType: 1 or 2, PowerValue: > 0 };
        bool change = a.SkillId is Compose or Focus || _catalog?.Skill(a.SkillId)?.DamageType == 3;
        if (!power && !change && _catalog?.Skill(a.SkillId) is null)
        {
            camera.Paper = -1;
            camera.Pictures = Compact(camera.Pictures.Concat(PowerUse(camera.Pictures)).Concat(TakePhoto(camera.Pictures, null, paper: false)));
            trace?.Invoke($"photography unknown-skill round={_round} index={owner.Index} skill={a.SkillId}");
            return;
        }
        // 抓拍阈值读取消费前照片；不在消耗后用3张错过原有4张的减疗分支。
        if (a.SkillId == Snapshot && !a.IsMiss && camera.Pictures.All(p => p.Shadows >= 4)) AddHealingDown(owner, a);
        if (power) camera.Pictures = PowerUse(camera.Pictures);
        if (change)
        {
            bool paper = camera.Paper > 0;
            if (camera.Paper > 0) camera.Paper--;
            var target = new Pet(owner.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin,
                _field.GetValueOrDefault(owner.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin));
            if (TryResolve(target, out uint? targetSkill)) camera.Pictures = TakePhoto(camera.Pictures, targetSkill, paper);
            else if (paper && camera.Pictures.All(p => p.Full)) camera.Pictures = Compact(camera.Pictures.Select(p => AddShadow(p, 2)));
            else _shots[owner] = new(target, paper);
        }
        if (a.SkillId == Cheese && _weather == 0)
        {
            camera.CheeseStarted = _round;
            camera.CheeseCertainUntil = a.IsMiss ? 0 : _round + 2;
            camera.CheesePossibleUntil = _round + 2;
        }
        trace?.Invoke($"photography round={_round} index={owner.Index} skill={a.SkillId} paper={camera.Paper} candidates={camera.Pictures.Count}");
    }
    private static Picture AddShadow(Picture p, int n) { var c = p.Copy(); c.Shadows = Math.Min(6, c.Shadows + n); return c; }
    private static Picture AddNew(Picture p, uint? skill)
    {
        var c = p.Copy();
        if (skill is { } id && id > 0) c.Skills.Add(id); else c.Unknown++;
        if (c.Count >= 4) { c.Full = true; c.Shadows = Math.Min(6, c.Shadows + 2); }
        return c;
    }
    private static List<Picture> TakePhoto(IEnumerable<Picture> states, uint? skill, bool paper)
    {
        var result = new List<Picture>();
        foreach (var p in states)
        {
            if (!paper) result.Add(p.Copy()); // 无相纸是否仍拍摄未明确，不能强填一个分支。
            if (p.Full) { result.Add(AddShadow(p, 2)); continue; }
            if (skill == 0) { result.Add(p.Copy()); continue; } // 已确认对方换宠／道具，无技能可拍。
            if (skill is { } id)
            {
                if (p.Skills.Contains(id)) result.Add(AddShadow(p, 1));
                else
                {
                    result.Add(AddNew(p, id));
                    if (p.Unknown > 0)
                    {
                        var matched = AddShadow(p, 1); matched.Unknown--; matched.Skills.Add(id); result.Add(matched);
                    }
                }
            }
            else
            {
                result.Add(p.Copy()); // 未公开时可能根本没有用技能。
                if (p.Count < 4) result.Add(AddNew(p, null));
                if (p.Count > 0) result.Add(AddShadow(p, 1));
            }
        }
        return Compact(result);
    }
    private static List<Picture> PowerUse(IEnumerable<Picture> states) => Compact(states.Select(p =>
    { var c = p.Copy(); if (c.Full && c.Shadows > 0) c.Shadows--; return c; }));
    private static List<Picture> Compact(IEnumerable<Picture> states)
    {
        var unique = states.GroupBy(p => p.Key, StringComparer.Ordinal).Select(g => g.First()).ToList();
        if (unique.Count <= 128) return unique;
        var confirmed = new HashSet<uint>(unique[0].Skills);
        foreach (var p in unique.Skip(1)) confirmed.IntersectWith(p.Skills);
        // 合并只会扩大未知技能身份，不会凭空把未确认照片说成确定；候选规模有上界。
        return unique.Select(p => new Picture(confirmed, p.Count - confirmed.Count, p.Shadows, p.Full))
            .GroupBy(p => p.Key, StringComparer.Ordinal).Select(g => g.First()).ToList();
    }
    private void AddHealingDown(Pet source, AttackResInfo a)
    {
        uint opponent = source.Uin == _model.MyUin ? _model.RivalUin : _model.MyUin;
        // 换宠通知可以先于旧动作的补帧到达。减疗只跟随本次抓拍的实际目标。
        if (!Known(opponent) || a.DefenseId != opponent || a.DefenseIndex is < 1 or > 6) return;
        var target = new Pet(a.DefenseId, a.DefenseIndex);
        if (_decisionRound > _round || Find(target) is not { Id: > 0 } sp) return;
        string key = $"photography/healing/{source.Uin}/{source.Index}";
        if (_debuffs.TryGetValue(key, out var previous) && previous.Target != target && Find(previous.Target) is { } old)
            old.TalentDisplayMarks.Remove(previous.Key);
        string tip = "抓拍：回复效果降低40%\n剩余1回合（至本回合结束）\n来源：拍照大师·姝绒（按公开动作推断）";
        if (Assumed(source)) tip += "\n对方血脉未公开，仅按拍照大师候选推断。";
        sp.TalentDisplayMarks[key] = new("healing_down", tip, "1", HoverOnly: false);
        _debuffs[key] = new(target, _round + 1, key);
    }
    private static string Range(IEnumerable<int> values)
    { int min = values.Min(), max = values.Max(); return min == max ? min.ToString() : $"{min}～{max}"; }
    private bool PublishAll()
    {
        bool changed = false;
        foreach (var pair in _cameras)
        {
            var pet = pair.Key; var camera = pair.Value; var sp = Find(pet);
            if (sp is null) continue;
            if (!Eligible(pet)) { changed |= sp.TalentDisplayMarks.Remove(SelfKey); continue; }
            var sb = new StringBuilder("拍照大师·相机\n");
            if (Assumed(pet)) sb.Append("对方血脉未公开，以下按拍照大师候选推断。\n");
            sb.Append("相纸：").Append(camera.Paper < 0 ? "待确认" : camera.Paper.ToString()).Append("/10（登场重置）\n");
            bool pending = _shots.ContainsKey(pet);
            sb.Append("完美照片：").Append(pending ? "待确认" : Range(camera.Pictures.Select(p => p.Count))).Append("/4\n");
            sb.Append("残影照片：").Append(pending || _ambiguousCheese.Contains(pet) ? "待确认" : Range(camera.Pictures.Select(p => p.Shadows))).Append("/6\n");
            sb.Append("满幅：").Append(pending ? "待确认" : camera.Pictures.All(p => p.Full) ? "已进入" : camera.Pictures.Any(p => p.Full) ? "待确认" : "未进入");
            var known = new HashSet<uint>(camera.Pictures[0].Skills);
            foreach (var p in camera.Pictures.Skip(1)) known.IntersectWith(p.Skills);
            if (known.Count > 0) sb.Append("\n已确认完美照片：").AppendJoin("、", known.Order().Select(id => _catalog?.Skill(id)?.Name ?? "#" + id));
            if (camera.Pictures.Any(p => p.Unknown > 0) || camera.Pictures.Any(p => !p.Skills.SetEquals(known))) sb.Append("\n部分照片的技能记录未公开。");
            uint displayRound = Math.Max(_round, _decisionRound);
            int offset = _decisionRound > _round ? 1 : 0;
            int maxExtra = Math.Max(0, (int)camera.CheesePossibleUntil - (int)displayRound + offset);
            int minExtra = Math.Max(0, (int)camera.CheeseCertainUntil - (int)displayRound + offset);
            if (maxExtra > 0) sb.Append("\n茄子额外回合：").Append(minExtra == maxExtra ? maxExtra.ToString() : $"{minExtra}～{maxExtra}");
            if (camera.Pictures.All(p => p.Full && p.Shadows > 0)) sb.Append("\n下次主动威力技能：消耗1残影，威力+100并回复其他技能1PP。");
            string summary = (Assumed(pet) ? "携带时·" : "") + "相纸" + (camera.Paper < 0 ? "未记录" : camera.Paper.ToString()) + "/10"
                + "·完美" + CounterValueText.Fraction(camera.Pictures.Select(p => p.Count), 4) + (pending ? "（结算前）" : "")
                + "·残影" + CounterValueText.Fraction(camera.Pictures.Select(p => p.Shadows), 6) + (pending || _ambiguousCheese.Contains(pet) ? "（结算前）" : "")
                + (maxExtra > 0 ? "·茄子额外" + CounterValueText.Bounds(minExtra, maxExtra) + "回合" : "");
            if (!pending && camera.Pictures.All(p => p.Full)) summary += "·满幅";
            var mark = new TalentDisplayMark("photography", sb.ToString(), HoverOnly: true, Summary: summary)
            {
                ResourceLayers = camera.Paper >= 0 ? camera.Paper : null,
                SecondaryLayers = pending ? null : TalentDisplayMark.Consensus(camera.Pictures.Select(p => (int)p.Count)),
                TertiaryLayers = pending || _ambiguousCheese.Contains(pet) ? null :
                    TalentDisplayMark.Consensus(camera.Pictures.Select(p => (int)p.Shadows))
            };
            if (!sp.TalentDisplayMarks.TryGetValue(SelfKey, out var old) || old != mark) { sp.TalentDisplayMarks[SelfKey] = mark; changed = true; }
        }
        return changed;
    }
    internal (int Paper, int PerfectMin, int PerfectMax, int ShadowMin, int ShadowMax, bool Full, bool Pending)? Read(uint uid, byte index)
    {
        var pet = new Pet(uid, index);
        if (!_cameras.TryGetValue(pet, out var camera)) return null;
        return (camera.Paper, camera.Pictures.Min(p => p.Count), camera.Pictures.Max(p => p.Count),
            camera.Pictures.Min(p => p.Shadows), camera.Pictures.Max(p => p.Shadows), camera.Pictures.All(p => p.Full), _shots.ContainsKey(pet));
    }
}
