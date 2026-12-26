using D = Tianji.Core.Combat.PetMarkDefinition;

namespace Tianji.Core.Combat;

// 论坛联动卡。技能编号尚未收录，用物种与正式技能名双重限定。
internal sealed partial class ForumMarks
{
    private bool _palaceEnabled;
    private CombatCatalog? _palaceCatalog;
    private readonly HashSet<SpiritState> _ridgePassive = new();
    private readonly HashSet<SpiritState> _pendingEntry = new();
    private readonly Dictionary<SpiritState, (uint Round, uint Skill, bool Empty)> _ridgeTail = new();
    private readonly Dictionary<SpiritState, int> _palaceShield = new();
    private readonly Dictionary<SpiritState, uint> _scaleWindow = new();
    private readonly HashSet<SpiritState> _unknownBlessing = new();

    // 12/17 官方表末两条 EH1、EH2 均为其他属性。仅处理新表中的占位行，
    // 不改公共技能名，不用相邻编号猜顺序。速度为面板先手 + 8。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CombatCatalog,
        System.Collections.Concurrent.ConcurrentDictionary<(uint Species, uint Id), string>> PalaceAliases = new();

    internal static string? PalaceName(uint species, CombatCatalog? catalog, uint id)
    {
        if (catalog?.Skill(id) is not { } row) return null;
        if (id <= 4011 || row.Name.Any(c => c > 127)) return row.Name;
        if (!row.Name.All(char.IsAsciiLetterOrDigit)) return null;
        var aliases = PalaceAliases.GetOrCreateValue(catalog);
        if (aliases.TryGetValue((species,id), out var known)) return known.Length == 0 ? null : known;
        string? Match(CombatSkill s) => (species, s.Property, s.DamageType, s.Power, s.PpMax, s.Speed) switch
        {
            (3457,15,3,"--" or "" or "0",6,15) => "凝彩拼鳞",
            (3457,4,1,"90",12,11) => "影壁藏雷",
            (3457,15,1,"135",10,9) => "尺木成璃",
            (3457,15,1,"100",12,10) => "升龙乘云",
            (3468,3,3,"--" or "" or "0",6,13) => "祈瑞布泽",
            (3468,3,1,"100",10,9) => "龙魂覆雨",
            (3468,3,1,"95",8,10) => "雨落归墟",
            _ => null
        };
        var candidate = Match(row);
        if (candidate != null && catalog.AllSkills.Any(s => s.Id != id &&
            (s.Name == candidate || s.Id > 4011 && !s.Name.Any(c => c > 127) && Match(s) == candidate))) candidate = null;
        aliases.TryAdd((species,id), candidate ?? "");
        return candidate;
    }

    internal static int? PalaceGuard(uint? species, string? name) => (species, name) switch
    {
        (3457, "凝彩拼鳞") => 6,
        (3468, "祈瑞布泽") => 5,
        _ => null
    };

    private void ResetPalace()
    {
        _palaceEnabled = false;
        _palaceCatalog = null;
        _ridgePassive.Clear();
        _pendingEntry.Clear();
        _ridgeTail.Clear();
        _palaceShield.Clear();
        _scaleWindow.Clear();
        _unknownBlessing.Clear();
    }

    private void BeginPalace(CombatCatalog? catalog)
    {
        _palaceEnabled = _slots.Values.Any(p => p.Id is 3457 or 3468);
        if (!_palaceEnabled) return;
        _palaceCatalog = catalog;
        foreach (var pet in _active.Values) PalaceEnter(pet);
    }

    private void PalaceEnter(SpiritState pet)
    {
        if (!_palaceEnabled) return;
        if (pet.Id == 3457) _palaceShield[pet] = pet.Shield;
        if (pet.Id != 3468) return;
        if (_ridgePassive.Contains(pet) || pet.SkillIds.Any(id => id != 0 && PalaceName(pet.Id, _palaceCatalog, id) == "祈瑞布泽"))
        {
            _ridgePassive.Add(pet);
            AddBlessing(pet, 1);
        }
        else _pendingEntry.Add(pet);
    }

    private void AddBlessing(SpiritState pet, int count)
    {
        if (_unknownBlessing.Contains(pet))
        {
            Put(pet, D.RidgeBlessing, D.RidgeBlessing.Description);
            return;
        }
        int n = Layers(pet, D.RidgeBlessing) + count;
        if (n > 0) Put(pet, D.RidgeBlessing, D.RidgeBlessing.Description, n);
        else Remove(pet, D.RidgeBlessing);
    }

    private void Rain(SpiritState pet) =>
        Put(pet, D.RidgeRain, D.RidgeRain.Description, Layers(pet, D.RidgeRain) + 1);

    private void PalaceCast(SpiritState actor, SpiritState target, AttackResInfo a, CombatCatalog? cat)
    {
        if (actor.Id is not (3457 or 3468)) return;
        switch (actor.Id, PalaceName(actor.Id, cat ?? _palaceCatalog, a.SkillId))
        {
            case (3468, "祈瑞布泽"):
                // 首次揭示时只补无歧义的一次登场，已经历多次换场或消费时不猜层数。
                _ridgePassive.Add(actor);
                if (_pendingEntry.Remove(actor)) AddBlessing(actor, 1);
                bool weather = a.Weather != 0 ? a.SkillBgFlag > 0 : _weather != 0;
                AddBlessing(actor, weather ? 2 : 1);
                Rain(target);
                break;
            case (3468, "龙魂覆雨"):
                Rain(target);
                if (_pendingEntry.Contains(actor)) _unknownBlessing.Add(actor);
                if (_unknownBlessing.Contains(actor)) Remove(actor, D.RidgeBlessing);
                else AddBlessing(actor, -1);
                break;
            case (3468, "雨落归墟"):
                _ridgeTail[actor] = (_round + 1, a.SkillId, Layers(target, D.RidgeRain) == 0);
                Remove(target, D.RidgeRain);
                break;
            case (3457, "凝彩拼鳞"):
                _scaleWindow[actor] = _round + 6;
                break;
            case (3457, "影壁藏雷"):
                if (_palaceShield.TryGetValue(actor, out int before) && before < 100)
                    Put(actor, D.PalaceWood, D.PalaceWood.Description);
                break;
            case (3457, "升龙乘云"):
                // 九层消费后至少余三层。未明确获得量时保留状态，不显示推算数字。
                if (actor.TalentDisplayMarks.ContainsKey(D.PalaceScale.Key))
                    Put(actor, D.PalaceScale, D.PalaceScale.Description + " 九层时必中，额外获得物攻增幅。");
                break;
            case (3457, "尺木成璃"):
                if (_hurt.Contains(actor)) Put(actor, D.PalaceWood, D.PalaceWood.Description);
                else if (actor.TalentDisplayMarks.ContainsKey(D.PalaceWood.Key))
                {
                    Remove(actor, D.PalaceWood);
                    Put(actor, D.PalaceScale, D.PalaceScale.Description);
                }
                break;
        }
    }

    private void PalaceReceipt(AttackResInfo a, CombatCatalog? cat, Func<AttackResInfo, int, bool> carry,
        int order, bool unreachable)
    {
        if (_palaceCatalog is null && cat is not null)
        {
            _palaceCatalog = cat;
            foreach (var pet in _pendingEntry.ToArray())
                if (pet.SkillIds.Any(id => id != 0 && PalaceName(pet.Id, cat, id) == "祈瑞布泽"))
                {
                    _pendingEntry.Remove(pet);
                    _ridgePassive.Add(pet);
                    AddBlessing(pet, 1);
                }
        }
        if (unreachable || CombatModel.IsPpOnlySupplement(a)) return;
        if (!_slots.TryGetValue((a.OffenseId, a.OffenseIndex), out var actor)
            || !_slots.TryGetValue((a.DefenseId, a.DefenseIndex), out var target)) return;
        if (_ridgeTail.TryGetValue(actor, out var tail) && tail.Round == _round && tail.Skill == a.SkillId
            && !a.IsMiss && GuardFormulaObserver.Execution(a)
            && (a.SkillType == 5 || a.SkillType == 1 && carry(a, order))
            && _active.GetValueOrDefault(a.OffenseId) == actor && _active.GetValueOrDefault(a.DefenseId) == target)
        {
            _ridgeTail.Remove(actor);
            _pendingEntry.Remove(actor);
            if (tail.Empty) Rain(target);
            _unknownBlessing.Remove(actor);
            Remove(actor, D.RidgeBlessing);
        }
    }

    private void PalaceAfter(AttackResInfo a)
    {
        if (a.SkillType == 2 || CombatModel.IsPpOnlySupplement(a)) return;
        void Observe(uint uid, int slot, int shield)
        {
            if (!_active.TryGetValue(uid, out var pet) || pet.Id != 3457 || pet.Index != slot) return;
            if (shield == 0 && _palaceShield.GetValueOrDefault(pet) > 0 && _scaleWindow.GetValueOrDefault(pet) > _round)
                Put(pet, D.PalaceScale, D.PalaceScale.Description);
            _palaceShield[pet] = shield;
        }
        Observe(a.OffenseId, a.OffenseIndex, a.MyProxy);
        Observe(a.DefenseId, a.DefenseIndex, a.OtherProxy);
    }
}
