using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tianji.Core.Replay;

namespace Tianji.Core.Combat;

/// <summary>Offline managed reference for the Rust rules regression. Inputs and observations are separate.</summary>
internal static class RuleMarkDump
{
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static int Run(string[] args)
    {
        if (args.Length != 3)
        {
            Console.Error.WriteLine("--dump-marks | --check-rule-display <replay> <output.jsonl>, --dump-rule-catalog <data directory> <output.json>");
            return 2;
        }
        try
        {
            string source = Path.GetFullPath(args[1]), output = Path.GetFullPath(args[2]);
            if (StringComparer.OrdinalIgnoreCase.Equals(source, output))
                throw new IOException("回放与输出不能是同一个文件");
            if (args[0] == "--dump-rule-catalog")
            {
                WriteCatalog(source, output);
                return 0;
            }
            DirectoryInfo? root = Directory.GetParent(source);
            while (root != null && !Directory.Exists(Path.Combine(root.FullName, "protocol", "combat", "data")))
                root = root.Parent;
            string data = Path.Combine(root?.FullName ?? Environment.CurrentDirectory, "protocol", "combat", "data");
            Codex.Load(data);
            var catalog = CombatCatalog.Load(data);
            if (catalog.SkillRows == 0 || catalog.SpiritRows == 0)
                throw new InvalidDataException($"缺战斗资料表 {data}");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            string temp = output + "." + Guid.NewGuid().ToString("N") + ".partial";
            int count;
            using (var writer = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(false)))
                count = Export(source, writer, catalog, args[0] == "--check-rule-display");
            if (count == 0) throw new InvalidDataException("无可导出的结算");
            File.Move(temp, output, overwrite: true);
            Console.WriteLine($"dump-marks {Path.GetFileName(source)} settlements={count}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }

    // Shared static knowledge only. No replay, roster, outcome or per-round counters enter this file.
    private static void WriteCatalog(string directory, string output)
    {
        var catalog = CombatCatalog.Load(directory);
        if (catalog.SkillRows == 0) throw new InvalidDataException("技能表为空");
        var guards = new SortedDictionary<uint, object>();
        var possibleCarries = new SortedSet<uint>();
        foreach (var skill in catalog.AllSkills)
        {
            if (skill.Id is 2434 or 3268 or 3491 or 3768 or 3911 or 3971 ||
                ReviewedGuardRules.Continuation(skill.Id) == 0 &&
                (skill.Description.Contains("连续",StringComparison.Ordinal) ||
                 skill.Description.Contains("额外发动",StringComparison.Ordinal)))
                possibleCarries.Add(skill.Id);
            var rule = RuleBook.Skill(skill.Id);
            bool verified = rule is { GuardTurns: > 0, Source: SourceMark.Verified or SourceMark.Server,
                GuardKnowledgeSource.Length: 0 };
            int turns = verified || rule is { GuardTurns: > 0, GuardKnowledgeSource.Length: > 0 }
                ? rule!.GuardTurns : GuardKnowledgeData.RequiresSpecialRule(skill.Id) ? 0 : ControlGuard.SpecifiedTurns(skill.Description);
            int? reviewed = ReviewedGuardRules.Turns(skill.Id);
            bool formula = GuardFormulaObserver.Supports(skill.Id);
            if (turns == 0 && !formula) continue;
            guards[skill.Id] = new { turns, source = verified ? rule!.Source.ToString() : "Inferred",
                scope = formula ? GuardFormulaObserver.Scope(skill.Id) : rule?.GuardKnowledgeScope ?? "AllAbnormal",
                window = formula ? GuardFormulaObserver.MaximumObservationWindow(skill.Id) : 0,
                formula, reviewed, zeroPpTurns = rule?.Effect(SkillEffectKind.Guard)?.Value ?? 0,
                pauseMiss = ControlGuard.PausesAfterMiss(skill.Id), pauseKo = ControlGuard.PausesWhenInterrupted(skill.Id) };
        }
        var continuations = ContinuationKnowledge.BySkill.ToDictionary(p => p.Key, p => new {
            length = p.Value.FixedLength, max = p.Value.MaximumLength, clock = p.Value.Clock.ToString(),
            firstMiss = p.Value.FirstMiss.ToString(), p.Value.RetainOnSwap, p.Value.OffField, p.Value.EmptyStart });
        var weather = Enumerable.Range(0,256).Where(id => catalog.Weather(id)?.Tooltip?.Split('：')[0]
            .EndsWith("天气", StringComparison.Ordinal) == true).ToArray();
        var json = JsonSerializer.Serialize(new { guards, continuations, possibleCarries, weather }, Json);
        File.WriteAllText(output, json + Environment.NewLine, new UTF8Encoding(false));
    }


    internal static int Export(string file, TextWriter writer, CombatCatalog catalog, bool checkDisplay)
    {
        int count = 0, game = 0, ordinal = 0;
        long clock = 0;
        BattleReplay? replay = null;
        var frames = new List<object>();
        var display = checkDisplay ? NativeRuleDisplay.Create() ?? throw new InvalidDataException("请设 TIANJI_NATIVE_RULES=shadow 或 1") : null;
        var steps = new List<ReplayPlan.Step>();
        var plan = new ReplayPlan(steps);
        FightResult? applied = null;
        int previousResume = 0;
        long? previousTs = null;
        long? clockBase = null;
        foreach (var row in ReplayArchive.Read(file))
        {
            ordinal = row.Ordinal;
            uint cmd = row.Cmd;
            var body = row.Body;
            bool sent = row.Sent;
            long? ts = row.Timestamp;
            try
            {
                clock = ts ?? 0; // Untimed archives cannot provide elapsed-time observations.
                object? start = null;
                if (!sent && cmd == CombatCodec.TReqStart)
                {
                    var decoded = CombatCodec.DecodeStartResponse(body);
                    if (decoded.Code.Code != 0 || decoded.IsEmptySuccess) continue;
                    game++;
                    replay = new BattleReplay(display) { Catalog = catalog, Clock = () => clock };
                    replay.Rules.SettlementObserver = result => applied = result;
                    replay.Broadcast.ShowExtras = replay.Broadcast.ShowHits = true;
                    steps.Clear();
                    previousResume = 0;
                    previousTs = null;
                    clockBase = ts;
                    start = new { mine = Team(decoded.MyInfo), rival = Team(decoded.RivalInfo) };
                }
                if (replay == null) continue;
                frames.Add(new { ordinal, ts, cmd, sent, body = Convert.ToHexString(body), start });
                long before = replay.SnapshotVersion;
                applied = null;
                long? precedingTs = previousTs;
                if (!sent && (replay.InBattle || start != null))
                {
                    steps.Add(new ReplayPlan.Step(checked((int)((ts ?? 0)-(clockBase ?? 0))),cmd,body));
                    previousTs = ts;
                }
                replay.Feed(cmd, body, sent);
                if (cmd != CombatCodec.TResFight || sent || replay.SnapshotVersion == before) continue;
                var state = replay.Snapshot!.State;
                if (display != null && (display.Checks != count + 1 || display.Mismatches != 0))
                    throw new InvalidDataException($"round={state.Round} checks={display.Checks} mismatches={display.Mismatches} {display.LastFailure}");
                if (display != null && NativeRuleDisplay.Mode == RuleDisplayMode.Native)
                {
                    var snapshot = replay.Snapshot;
                    foreach (var (owner, team) in new[] { (state.MyUin, state.MySpirits), (state.RivalUin, state.RivalSpirits) })
                        foreach (var pet in team)
                        {
                            var card = snapshot.CardPet(owner, pet);
                            if (ReferenceEquals(card, pet) ||
                                JsonSerializer.Serialize(Pet(replay.Rules, owner, card), Json) != JsonSerializer.Serialize(Pet(replay.Rules, owner, pet), Json))
                                throw new InvalidDataException($"round={state.Round} owner={owner} index={pet.Index} 卡片读数不同");
                        }
                }
                var fight = CombatCodec.DecodeFightResult(body);
                var settled = applied?.Round == fight.Round ? applied : null;
                var attacks = settled?.Blocks.Select(b => b.Value).OfType<AttackResInfo>().ToArray() ?? [];
                var casts = (settled == null ? [] : CombatEventCollector.FromRound(settled)).OfType<SkillCastEvent>()
                    .ToDictionary(c => c.Order,c => replay.Rules.Continuations.WithReadout(c));
                var actions = attacks.Select((a, i) => new
                {
                    order = i + 1, skill = a.SkillId, owner = a.OffenseId, index = a.OffenseIndex,
                    hits = CombatEventCollector.HitsOf(a),
                    confirmedCarry = replay.Rules.Continuations.IsConfirmedContinuation(a, i + 1),
                    carryPhase = casts.TryGetValue(i+1,out var c) && c.ImplicitContinuation && !c.ContinuationPhaseUnknown && c.ImplicitPhase > 0
                        ? c.ImplicitPhase : null,
                    fixedDamage = FixedDamage(a)
                });
                var pets = state.MySpirits.Select(p => Pet(replay.Rules, state.MyUin, p))
                    .Concat(state.RivalSpirits.Select(p => Pet(replay.Rules, state.RivalUin, p)));
                var step = steps[^1];
                int position = steps.Count-1;
                int resume = plan.ResumeAfterRound(step);
                var timeline = new { game, start = plan.FirstStart(), position, resume,
                    nextRound = plan.NextRound(previousResume), finished = ReplayPlan.IsFinish(step,
                        bytes => CombatCodec.DecodeFightResult(bytes).CombatResInfo is { Finished: not 0 }),
                    delayMs = ts.HasValue && precedingTs.HasValue ? (int?)plan.DelayBefore(position) : null };
                previousResume = resume;
                var expected = new { round = state.Round, inBattle = replay.InBattle,
                    mine = state.MyActiveIndex, rival = state.RivalActiveIndex, pets, actions, timeline };
                writer.WriteLine(JsonSerializer.Serialize(new { game, round = fight.Round, frames, expected }, Json));
                frames.Clear();
                count++;
            }
            catch (Exception ex) { throw new InvalidDataException($"{file} record={ordinal} cmd=0x{cmd:X}", ex); }
        }
        if (display != null) Console.WriteLine($"rounds={count} checks={display.Checks} mismatches={display.Mismatches}");
        return count;
    }


    private static object Team(ObjCombatInfo team) => new { owner = team.Id, active = team.CIndex,
        pets = team.Spirits.Select(p => new { index = p.Index, species = p.Id, hp = p.CurHp, maxHp = p.MaxHp,
            skills = p.Skills.Select(s => new { id = s.Id, pp = s.PpLeft }) }),
        talents = team.Talents.Select(t => new { id = t.Type, level = t.Level }) };

    // The mechanics identify these segments by skill and target order. An unclassified
    // negative HP reading may include normal damage, recoil or several effects.
    private static int? FixedDamage(AttackResInfo a)
    {
        if (a.IsMiss || a.SkillType is not (1 or 5)) return null;
        var hits = a.AttackAffects.Where(f => f.Id == a.DefenseId && f.Index == a.DefenseIndex &&
            f.HpVar.HitTimes > 0 && f.HpVar.HpV <= 0).ToArray();
        if (hits.Length == 0) return null;
        return a.SkillId switch {
            ContinuationMechanics.IceAndSnow when hits.Length == 1 && a.OffenseId != a.DefenseId => -(int)hits[0].HpVar.HpV,
            3641 => hits.Sum(f => -(int)f.HpVar.HpV),
            CraneResonanceMechanics.Oar when hits.Length >= 2 || hits[0].HpVar.HpLeft == 0 => -(int)hits[0].HpVar.HpV,
            CraneResonanceMechanics.Lift when hits.Length == 2 => -(int)hits[1].HpVar.HpV,
            _ => null
        };
    }

    private static object? Resource(CombatRules rules, uint owner, SpiritState p, string key, TalentDisplayMark mark)
    {
        if (RuleMarkDumpHealing.Read(rules,owner,p,key) is { } healing) return healing;
        if (RuleMarkDumpPetOne.Read(rules,owner,p,key) is { } petReadout) return petReadout;
        if (key == "sea/self")
        {
            var (rage,will) = rules.Sea.ConfirmedResources(owner,(byte)p.Index);
            return rage.HasValue || will.HasValue ? new { rage, will } : null;
        }
        if (key == "moon/self" && rules.MoonFlux.Read(owner,(byte)p.Index) is { } moon)
        {
            int? power = moon.PowerMin == moon.PowerMax ? moon.PowerMin : null;
            int? solid = moon.SolidMin == moon.SolidMax ? moon.SolidMin : null;
            int? heal = moon.HealMin == moon.HealMax ? moon.HealMin : null;
            return power.HasValue || solid.HasValue || heal.HasValue ? new { power, solid, heal } : null;
        }
        return RuleMarkDumpPetTwo.Read(rules, owner, p, key, mark);
    }

    internal static JsonElement DisplayPets(CombatRules rules, BattleState state) => JsonSerializer.SerializeToElement(
        state.MySpirits.Select(p => Pet(rules, state.MyUin, p))
            .Concat(state.RivalSpirits.Select(p => Pet(rules, state.RivalUin, p))), Json);

    private static object Pet(CombatRules rules, uint owner, SpiritState p) => new { owner, index = p.Index,
        shield = p.FieldStatusKnown ? (int?)p.Shield : null, healingRate = p.HealingRate,
        healCap = RuleMarkDumpHealing.ReadCap(rules, owner, p),
        healingWindows = rules.HealingRateWindow.ReadWindows(owner, p.Index),
        guards = p.Guards.Where(g => g.Active).OrderBy(g => g.SkillId).Select(g => new {
            skill = g.SkillId, source = g.Source.ToString(), permanent = g.Permanent,
            remaining = g.CountdownUnknown || g.Permanent ? (int?)null : g.Turns }),
        marks = p.TalentDisplayMarks.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => new {
            key = m.Key, name = m.Value.Key,
            readout = Resource(rules,owner,p,m.Key,m.Value),
            value = m.Key switch {
                "moon/self" => rules.MoonFlux.Read(owner,(byte)p.Index) is { } moon && moon.MoonMin == moon.MoonMax ? moon.MoonMin : (int?)null,
                "crane/self" => rules.Crane.ConfirmedResonance(owner,(byte)p.Index),
                "night_king/self" => rules.NightKing.ConfirmedLayers(owner,(byte)p.Index),
                "lies/self" => rules.Lies.ConfirmedLayers(owner,(byte)p.Index),
                "dragon_soul/self" => rules.DragonSoul.Read(owner,(byte)p.Index) is { } d && d.Min == d.Max ? d.Min : (int?)null,
                _ => int.TryParse(m.Value.Count, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? (int?)n : null
            },
            source = m.Value.HealingSourceUin == 0 ? (uint?)null : m.Value.HealingSourceUin,
            sourceIndex = m.Value.HealingSourceUin == 0 ? (byte?)null : m.Value.HealingSourceIndex,
            expiresAfterAction = m.Value.HealingExpiresAfterSourceAction == 0 ? (uint?)null : m.Value.HealingExpiresAfterSourceAction
        }) };
}
