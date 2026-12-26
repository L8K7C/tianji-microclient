using System.Text.Json;
using Tianji.Core.Pet;

namespace Tianji.Core.Combat;

// 与 BattleWatcher 的状态锁同序。提交后立即停提示，拒绝恢复，迟到回执不跨轮。
internal sealed class BattleSubmission
{
    private uint? _pending, _accepted, _ready;
    internal void Ready(uint round) => _ready = round;
    internal bool CanDecide(uint round) => _ready == round && !Submitted(round);
    internal void Sent(uint round) => _pending = round;
    internal bool Submitted(uint round) => _pending == round || _accepted == round;
    internal void Reply(uint round, bool success)
    {
        if (_pending != round) return;
        _pending = null;
        if (success) _accepted = round;
    }
    internal void Reset() => _pending = _accepted = _ready = null;
}

/// <summary>只输出本机当前对战。一个写线程、一个待写槽，不持有游戏对象或网络接口。</summary>
internal sealed class BattleStateExporter : IDisposable
{
    private sealed record Job(BattleSnapshot? Snapshot, CombatCatalog? Catalog, bool Submitted, bool Ready, long Version, long At,
        string? StartPath = null, string? ReplayFile = null, long? BattleStartedAtMs = null);
    private readonly string _path;
    private readonly string _directory;
    private readonly string _session = Guid.NewGuid().ToString("N");
    private readonly object _gate = new();
    private readonly Thread _writer;
    private Job? _latest;
    private long _version;
    private int _writeRetries;
    internal int WriteRetries => Volatile.Read(ref _writeRetries);
    private bool _closed;
    private string? _replayFile;
    private long? _battleStartedAtMs;
    private bool _startPending;
    private bool _holdStart;
    private long _startRequestedAt;
    internal BattleSubmission Action { get; } = new();

    internal BattleStateExporter(string directory)
    {
        _path = Path.Combine(directory, "battle-state.json");
        _directory = directory;
        _latest = Idle(0);
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "Tianji local battle state" };
        _writer.Start();
    }

    private static Job Idle(long version) => new(null, null, false, false, version, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    /// <summary>
    /// 新对局开始时绑定本局回放（相对回放根目录；未录到则 null），并安排一次开局快照。
    /// 只读：不打开回放、不改录制、不发包。
    /// </summary>
    internal void BeginBattle(string? replayFile, bool holdStart = false)
    {
        lock (_gate)
        {
            _replayFile = string.IsNullOrWhiteSpace(replayFile) ? null : replayFile;
            _battleStartedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _startPending = true;
            _holdStart = holdStart;
            _startRequestedAt = Environment.TickCount64;
            Monitor.Pulse(_gate);
        }
    }

    private static string StartSnapshotPath(string directory, string? replayFile)
    {
        string stem = string.IsNullOrWhiteSpace(replayFile)
            ? "battle-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmssfff")
            : Path.GetFileNameWithoutExtension(replayFile);
        if (string.IsNullOrWhiteSpace(stem)) stem = "battle-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmssfff");
        return Path.Combine(directory, "battle-snapshots", stem + ".team-snapshot.json");
    }

    internal void Publish(BattleSnapshot snapshot, CombatCatalog? catalog, bool live)
    {
        lock (_gate)
        {
            if (_closed || snapshot.Version <= _version) return;
            _version = snapshot.Version;
            if (!live || !snapshot.InBattle || snapshot.State.Finished != 0)
            {
                Action.Reset();
                _replayFile = null;
                _battleStartedAtMs = null;
                _startPending = false;
                _holdStart = false;
                _latest = Idle(_version);
            }
            else
            {
                string? startPath = null;
                if (_startPending)
                {
                    bool trainingReady = snapshot.State.MySpirits.Count > 0 &&
                        snapshot.State.MySpirits.All(p => p.OwnTraining?.Nature != null && p.OwnTraining?.Effort != null);
                    bool hold = _holdStart && !trainingReady && Environment.TickCount64 - _startRequestedAt < 2500;
                    if (!hold)
                    {
                        _startPending = false;
                        _holdStart = false;
                        startPath = StartSnapshotPath(_directory, _replayFile);
                    }
                }
                _latest = new(snapshot, catalog, Action.Submitted(snapshot.State.Round), Action.CanDecide(snapshot.State.Round), _version,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), startPath, _replayFile, _battleStartedAtMs);
            }
            Monitor.Pulse(_gate);
        }
    }

    // 只读我方当前决策位。未知槽和纯被动不开放，含被动效果的主动技能仍可用。
    private static bool Usable(SpiritState pet, int slot, CombatSkill? skill)
    {
        // 参见 CombatRules.cs 的 BuffNames：1 睡眠、4 冰冻、8 恐惧，均阻止当前主动出招。
        if (pet.Id == 0 || pet.Hp == 0 || pet.MaxHp == 0 || pet.SealTurns > 0 ||
            pet.Buffs.Any(b => b.Id is 1 or 4 or 8) || pet.KnownPpAt(slot) is not > 0 ||
            skill is not { Id: > 0, PpMax: > 0, AttackType: 1 or 2, DamageType: 1 or 2 or 3 } ||
            pet.SkillIds[slot] != skill.Id) return false;
        var text = skill.Description.TrimStart();
        return !text.StartsWith("被动技能", StringComparison.Ordinal) &&
            !text.Contains("无法主动使用", StringComparison.Ordinal) &&
            !text.Contains("不可主动使用", StringComparison.Ordinal) &&
            !text.Contains("不能主动使用", StringComparison.Ordinal);
    }

    private static IEnumerable<object> Marks(SpiritState pet, SpiritReadout readout)
    {
        // 字典内部键可能包含来源账号。仅导出图标 ID，绝不序列化说明或来源。
        var layers = new Dictionary<string, int?>(StringComparer.Ordinal);
        HashSet<string>? conflicts = null;
        void Add(string key, int? reading)
        {
            if (conflicts?.Contains(key) == true) return;
            if (reading < 0) reading = null;
            if (!layers.TryGetValue(key, out var prior) || prior is null) layers[key] = reading;
            else if (reading.HasValue && reading != prior)
            {
                // A、B、A 三来源仍有冲突，不能让最后一条重新变成确定值。
                (conflicts ??= new(StringComparer.Ordinal)).Add(key);
                layers[key] = null;
            }
        }
        if (readout.Bud.Present) Add("bud", readout.Bud.Nourish);
        if (readout.Bud.Harvested) Add("bud_done", 1);
        if (readout.Bud.Harvests > 0) Add("bud_self", readout.Bud.Harvests);
        if (readout.Layer > 0) Add("layer", readout.Layer);
        if (pet.GangA >= 0) Add("gangqi", pet.GangA);
        if (pet.GangB > 0) Add("gangqi_b", pet.GangB);
        if (BloodRules.HasAwakenedTalent(pet, CombatModel.RuinTalent)) Add("ruin_qi", pet.RuinQi);
        if (BloodRules.HasAwakenedTalent(pet, CombatModel.PhoenixTalent)) Add("fire_feathers", pet.FireFeathers);
        if (pet.HeavenFire > 0) Add("heaven_fire", pet.HeavenFire);
        if (pet.QingFu > 0) Add("qingfu_target", pet.QingFu);
        if (pet.PandoraShadow) Add("pandora_shadow", 1);
        if (pet.WuShengMarked) Add("demon", 1);
        if (pet.YouHun) Add("youhun", 1);
        if (pet.Charmed) Add("charm", 1);
        if (MedeaMechanics.IsMedea(pet.Id)) Add("medea", pet.MedeaMarks);
        if (pet.LingYaGiven) Add("lingya", 1);
        if (pet.LingLu > 0) Add("linglu", pet.LingLu);
        if (pet.LingNeng > 0)
        {
            Add("lingneng", pet.LingNeng);
            Add("lingneng_count", pet.LingNengCount);
        }
        if (!string.IsNullOrEmpty(pet.BloodKey))
            Add(pet.BloodKey, pet.BloodCount);
        if (pet.BloodKey == "salem")
            Add("salem_melody", pet.Melody);
        var passive = RuleBook.PassiveFor(pet)?.Kind;
        if (passive == PassiveKind.YinYang && !pet.Died && (pet.Yang > 0 || pet.Yin > 0))
        {
            Add("yinyang_yang", pet.Yang);
            Add("yinyang_yin", pet.Yin);
        }
        if (passive == PassiveKind.KuangShi)
        {
            Add("baiduo", pet.BaiDuo);
            Add("douqi", pet.DouQi);
        }
        if (passive == PassiveKind.Demon) Add("pandora_demon", pet.Demon);
        if (pet.ZhanYeStates != 0)
            Add("zhanye", pet.ZhanYeStates switch { 1 => 0, 2 => 1, 4 => 2, 8 => 3, 16 => 4, _ => null });
        foreach (var mark in pet.TalentDisplayMarks.Values)
        {
            if (string.IsNullOrEmpty(mark.Key)) continue;
            int? value = mark.ResourceLayers;
            // 同一 UI 图标可以对应不同单位。限伤按点数输出，不把目标写成导弹持有者。
            if (mark is { Key: "garuru_missiles", DamageCap: int cap })
            {
                Add("garuru_axe_limit", cap);
                continue;
            }
            switch (mark.Key)
            {
                case "garuru_missiles":
                    Add("garuru_axes", mark.SecondaryLayers);
                    Add("garuru_spent", mark.TertiaryLayers);
                    break;
                case "mirror_phoenix": Add("mirror_phoenix_revives", mark.SecondaryLayers); break;
                case "sea_fury": Add("sea_will", mark.SecondaryLayers); break;
                case "yak_rage": Add("yak_flames", mark.SecondaryLayers); break;
                case "time_rewind": Add("time_harmony", mark.SecondaryLayers); break;
                case "refraction": Add("refraction_times", mark.SecondaryLayers); break;
                case "morpheus_energy": Add("morpheus_colors", mark.SecondaryLayers); break;
                case "moon_flux" when mark.MoonResources is { } moon:
                    Add("moon_power", moon.Power);
                    Add("moon_solid", moon.Solid);
                    Add("moon_heal_down", moon.HealDown);
                    break;
                case "photography":
                    Add("photography_perfect", mark.SecondaryLayers);
                    Add("photography_shadows", mark.TertiaryLayers);
                    break;
                case "panlong" when mark.Panlong is { } pair:
                    value = pair.AttackMin == pair.AttackMax ? pair.AttackMin : null;
                    Add("panlong_defense", pair.DefenseMin == pair.DefenseMax ? pair.DefenseMin : null);
                    break;
            }
            if (mark.TimeWheel is { } wheel && wheel.Min == wheel.Max && wheel.Min is >= 0 and <= int.MaxValue)
                value = (int)wheel.Min;
            // 只有明确为层数的图标才读 Count。禁疗等计时、区间及提示文字不能当层数。
            if (mark.Key == "brave_seed") value = 1;
            if ((mark.Key is "frost_sword_qi" or "xuanwu_reversal") &&
                int.TryParse(mark.Count, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int n))
                value = n;
            Add(mark.Key, value);
        }
        foreach (var entry in layers)
        {
            if (entry.Key == "garuru_axe_limit")
                yield return new { id = entry.Key, layers = (int?)null, damageCap = entry.Value };
            else yield return new { id = entry.Key, layers = entry.Value };
        }
    }

    internal static byte[] Encode(BattleSnapshot? snapshot, CombatCatalog? catalog, bool submitted, bool ready,
        string session, long version, long at, string? replayFile = null, long? battleStartedAtMs = null, string? snapshotKind = null)
    {
        var state = snapshot?.State;
        bool open = ready && !submitted && state is { Bar.CanAttack: true, RivalActive.Hp: > 0 };
        object Side(List<SpiritState> pets, int activeIndex, int alive, bool mine) => new
        {
            activeIndex, alive, total = pets.Count,
            pets = pets.Select(p => snapshot!.CardPet(mine ? state!.MyUin : state!.RivalUin, p)).Select(p => new
            {
                index = p.Index, id = p.Id, name = catalog?.Spirit(p.Id)?.Name, level = p.Level,
                hp = p.Hp, maxHp = p.MaxHp, dead = p.Died,
                // 等级、血脉天赋、异常/控制 buff 由开局/结算帧确认；对手只输出可见状态，不导出隐藏配置。
                talent = mine && (p.TalentId != 0 || p.TalentLevel != 0)
                    ? new { id = p.TalentId, level = p.TalentLevel, name = Codex.TalentDesc(p.TalentId)?.Name } : null,
                blood = mine && !string.IsNullOrEmpty(p.BloodKey)
                    ? new { key = p.BloodKey, count = p.BloodCount >= 0 ? (int?)p.BloodCount : null } : null,
                buffs = p.Buffs.Select(b => new
                {
                    id = b.Id, type = b.BuffType, cause = b.Cause, source = b.Source.ToString().ToLowerInvariant()
                }),
                equips = (mine ? p.Equips.AsEnumerable() : Enumerable.Empty<EquipInfo>()).Select(e => new
                {
                    serverId = e.ServerId, baseAttr = e.BaseAttr, baseValue = e.BaseValue,
                    specialAttr = e.SpecialAttr, specialValue = e.SpecialValue
                }),
                effort = mine ? p.OwnTraining?.Effort : null,
                nature = mine ? p.OwnTraining?.Nature : null,
                ivs = mine ? p.OwnTraining?.Ivs : null,
                closeness = (mine ? p.ObservedIntimacy : p.Intimacy)?.Closeness,
                affiliation = (mine ? p.ObservedIntimacy : p.Intimacy)?.Affiliation,
                addPlan = (mine ? p.ObservedIntimacy : p.Intimacy)?.AddPlan,
                addPoints = mine && p.ObservedIntimacy.AddPlan is { } addType && AddTypeTable.Points(addType) is { } add
                    ? new { hp = add.Hp, atk = add.Atk, def = add.Def, ma = add.Ma, md = add.Md } : null,
                natureName = mine && p.OwnTraining?.Nature is { } nature ? NatureLabel.Describe(nature) : null,
                trainingFresh = mine ? p.OwnTraining?.Fresh : null,
                trainingObservedAtMs = mine ? p.OwnTraining?.ObservedAtMs : null,
                stages = new
                {
                    atk = p.Stages[0], def = p.Stages[1], spa = p.Stages[2], spd = p.Stages[3],
                    spe = p.Stages[4], acc = p.Stages[5], eva = p.Stages[6], crit = p.Stages[7]
                },
                guardTurns = p.Guard.Permanent || p.Guard.CountdownUnknown ? (int?)null : p.Guard.Turns,
                guardPermanent = p.Guard.Permanent, guardSource = p.Guard.Mark.ToString().ToLowerInvariant(),
                marks = Marks(p, snapshot!.ReadoutOf(mine, p.Index)), shield = p.FieldStatusKnown ? (int?)p.Shield : null,
                skills = p.SkillIds.Select((id, i) => new
                {
                    id, pp = p.KnownPpAt(i),
                    usable = mine && open && p.Index == activeIndex && Usable(p, i, catalog?.Skill(id))
                })
            })
        };
        var rivals = state?.RivalSpirits;
        bool identified = rivals is { Count: > 0 } && rivals.All(p => p.Id != 0);
        // 仅序列化白名单，避免账号、昵称、报文以及展示层缓存落盘。
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, session, version, updatedAtMs = at,
            snapshotKind = snapshotKind ?? "live",
            replayFile, replayBound = !string.IsNullOrEmpty(replayFile), battleStartedAtMs,
            // 窗口会话内的局号。重启更换 GUID，避免代次从头计数时与旧局碰撞。
            battleId = snapshot is null ? null : $"{session}-{snapshot.BroadcastGeneration}",
            inBattle = state != null, actionSubmitted = state != null && submitted,
            combatType = state?.CombatType, round = state?.Round,
            weather = state is null ? null : new { id = state.WeatherId, remaining = state.WeatherLeft },
            field = (object?)null, // 模型共用同一个天气/场地槽，不能独立判断场地。
            dataQuality = state is null ? null : new
            {
                mineLevelKnown = state.MySpirits.Count > 0 && state.MySpirits.All(p => p.Level > 0),
                mineEquipsKnown = state.MySpirits.Count > 0 && state.MySpirits.All(p => p.Equips.Count == 3),
                mineTalentKnown = state.MySpirits.Count > 0 && state.MySpirits.All(p => p.TalentId != 0),
                mineEffortKnown = state.MySpirits.Count > 0 && state.MySpirits.All(p => p.OwnTraining?.Effort != null),
                mineNatureKnown = state.MySpirits.Count > 0 && state.MySpirits.All(p => p.OwnTraining?.Nature != null),
                mineIvsKnown = state.MySpirits.Count > 0 && state.MySpirits.All(p => p.OwnTraining?.Ivs != null),
                mineTrainingFresh = state.MySpirits.Count > 0 && state.MySpirits.All(p => p.OwnTraining?.Fresh == true),
                rivalEquipsKnown = false, rivalEffortKnown = false, rivalNatureKnown = false, rivalIvsKnown = false,
                rivalPpKnown = identified && rivals!.All(p => p.PpKnown),
                rivalMaxHpKnown = identified && rivals!.All(p => p.MaxHp > 0),
                rivalBenchKnown = identified && state.RivalActiveIndex is >= 1 and <= 6 &&
                    state.RivalSpirits.Count == 6 && state.RivalSpirits.All(p => p.Index is >= 1 and <= 6) &&
                    state.RivalSpirits.Select(p => p.Index).Distinct().Count() == 6,
                weatherFieldShared = true, stages = "tracked", marks = "inferred", buffs = "observed",
                shield = "observed", usable = "inferred"
            },
            mine = state is null ? null : Side(state.MySpirits, state.MyActiveIndex, snapshot!.Insight.Mine.Alive, true),
            rival = state is null ? null : Side(state.RivalSpirits, state.RivalActiveIndex, snapshot!.Insight.Rival.Alive, false)
        });
    }

    private void WriteLoop()
    {
        string temp = _path + ".tmp";
        while (true)
        {
            Job job;
            lock (_gate)
            {
                while (_latest is null && !_closed) Monitor.Wait(_gate);
                if (_latest is null) return;
                job = _latest;
                _latest = null;
            }
            try
            {
                byte[] json = Encode(job.Snapshot, job.Catalog, job.Submitted, job.Ready, _session, job.Version, job.At,
                    job.ReplayFile, job.BattleStartedAtMs, job.StartPath is null ? "live" : "battle-start");
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                for (int attempt = 0; ; attempt++)
                {
                    lock (_gate) if (_latest != null) break;
                    try
                    {
                        File.WriteAllBytes(temp, json);
                        lock (_gate) if (_latest != null) break;
                        File.Move(temp, _path, overwrite: true);
                        break;
                    }
                    // 临时文件也可能被短暂占用。Windows 替换目标时还可能返回拒绝访问。
                    // 只在写线程限次重试，新版本到来或关闭时立即放弃过时快照。
                    catch (Exception ex) when (attempt < 4 && (ex is IOException or UnauthorizedAccessException))
                    {
                        Interlocked.Increment(ref _writeRetries);
                        lock (_gate)
                            if (_latest == null && !_closed) Monitor.Wait(_gate, 15 << attempt);
                    }
                }
                if (job.StartPath is { } startPath)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(startPath)!);
                    string startTemp = startPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllBytes(startTemp, json);
                        File.Move(startTemp, startPath, overwrite: true);
                    }
                    finally { try { File.Delete(startTemp); } catch { } }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Battle export failed: {ex.GetType().Name}");
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _latest = Idle(++_version);
            Monitor.Pulse(_gate);
        }
        _writer.Join(350);
    }
}
