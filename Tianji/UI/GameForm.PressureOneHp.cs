using Tianji.Core.Combat;
using Tianji.Huiying;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private async Task<(string Message, bool Ok)> RunOneHpPressureAsync(CustomPveBattle fight,
        PressureDialog.Selection[] selected, CancellationToken ct)
    {
        var original = CustomPlanTeam();
        if (original.Length == 0 || original.Any(p => p.CatchTime == 0) || selected.Length == 0)
            throw new InvalidOperationException("请先刷新背包并勾选需要压1血的宠物");
        var roster = new OneHpRoster(this, fight, original);
        var done = new List<OneHpPetKey>();
        var missingSkills = new HashSet<(int Species, ushort Skill)>();
        var ppProblems = new HashSet<string>();
        bool lackedRevive = false;
        string ReviveHint() => lackedRevive ? "\n有候选辅助为0血且缺小瓶HP药剂，已跳过。" : "";
        OneHpPetKey[] helpers = [];
        string PpHint() => ppProblems.Count == 0 ? "" : "\n\nPP准备未完成：\n" + string.Join("\n", ppProblems.Take(5)) +
            "\n请补充普通PP泉水/巫医PP药，或在游戏中补好辅助技能PP后重试。";
        void NotePp(TeamPet pet, ushort skill, int minimum) => ppProblems.Add(
            $"{CustomSpeciesLabel(pet.Species)}【{fight.Watcher.Catalog?.Skill(skill)?.Name ?? "技能"}】剩余{pet.Skills.First(s => s.Id == skill).Pp}PP，需要{minimum}PP");
        string ManualSkillHint()
        {
            if (missingSkills.Count == 0) return "";
            string SkillName(ushort id) => fight.Watcher.Catalog?.Skill(id)?.Name ?? (id switch
            {
                PressureOneHp.Drain => "压榨", PressureOneHp.Armor => "金铠破阵",
                PressureOneHp.Spring => "春暖花开", _ => "引商和弦",
            });
            return "\n\n检测到以下辅助尚未携带对应技能：\n" +
                string.Join("\n", missingSkills.Take(5).Select(p => $"{CustomSpeciesLabel(p.Species)} →【{SkillName(p.Skill)}】")) +
                "\n请在游戏【宠物 → 技能配置】中，为其中任意一只手动配置对应技能，再重新点击【压1血】。未到学习等级时，请先升级或换一只辅助。";
        }
        string? failure = null;
        try
        {
            if (await roster.ResumeRecovery(ct)) return ("已恢复上次中断任务的原阵容，请重新勾选压血目标。", false);
            var freshTeam = await roster.Read(ct);
            if (!PressureOneHp.HasExactRoster(freshTeam, original.OrderBy(p => p.Slot).Select(OneHpPetKey.Of).ToArray()))
                throw new InvalidOperationException("切场后背包阵容已变化，请刷新后重选。");
            var goals = selected.Select(s => OneHpPetKey.Of(s.Pet)).ToArray();
            var originalPets = freshTeam.ToDictionary(OneHpPetKey.Of);
            if (goals.Distinct().Count() != goals.Length || goals.Any(k => !originalPets.ContainsKey(k)))
                throw new InvalidOperationException("目标实例已变化，请刷新后重选");
            done.AddRange(goals.Where(key => originalPets[key].BagHp == 1));
            if (done.Count == goals.Length) return ($"已核对背包，勾选的{done.Count}只宠物都已是裸1血。", true);
            SetStatus("压1血 · 正在收齐仓库列表…");
            var warehouse = await roster.Warehouse(ct);
            var pool = freshTeam.Select(p => new ArchivePet((uint)p.Species, CustomSpeciesLabel(p.Species), p.Level, Instance: p.CatchTime))
                .Concat(warehouse).DistinctBy(p => (p.Species, p.Instance)).Where(p => p.Instance is > 0).ToArray();
            int[]? Features(int id) => fight.Watcher.Catalog?.Spirit((uint)id)?.Features;
            OneHpPetKey Key(ArchivePet pet) => new((int)pet.Species, pet.Instance!.Value);

            foreach (var goal in goals.Except(done).ToArray())
            {
                missingSkills.Clear();
                ppProblems.Clear();
                lackedRevive = false;
                ct.ThrowIfCancellationRequested();
                // 满6只也先腾位；上一轮三辅助留在包中，本轮只换目标，最后统一恢复原队伍。
                var placed = await roster.Set(helpers.Length == 3 ? [helpers[0], goal, helpers[1], helpers[2]] : [goal], ct);
                var target = placed.Single(p => OneHpPetKey.Of(p) == goal);
                if (target.BagHp == 1) { done.Add(goal); continue; }
                await roster.ReviveTarget(goal, ct);
                SetStatus($"压1血 · {CustomSpeciesLabel(goal.Species)} · 自动查找压血宠…");
                TeamPet? drain = null;
                ushort drainSkill = 0;
                foreach (var candidate in pool.Where(p => PressureOneHp.DrainSpecies.Contains((int)p.Species) && !goals.Contains(Key(p)))
                    .OrderBy(p => helpers.Length == 3 && Key(p) == helpers[0] ? 0 : 1)
                    .ThenByDescending(p => originalPets.TryGetValue(Key(p), out var pet) && pet.BagHp is > 0 && PressureOneHp.DrainSkill(pet) != 0)
                    .ThenByDescending(p => originalPets.ContainsKey(Key(p))).ThenByDescending(p => p.Level))
                {
                    var key = Key(candidate); roster.Allow(key);
                    var team = await roster.Set(new[] { key, goal }.Concat(helpers.Skip(1)).Distinct().ToArray(), ct);
                    var current = team.Single(p => OneHpPetKey.Of(p) == key);
                    ushort wanted = PressureOneHp.DrainSkill(current);
                    if (wanted == 0) wanted = PressureOneHp.DrainSkill(current, minimumPp: 0);
                    if (wanted == 0)
                    {
                        missingSkills.Add((key.Species, key.Species is 2330 or 2604 ? PressureOneHp.Armor : PressureOneHp.Drain));
                        continue;
                    }
                    var pet = PressureOneHp.HasSkill(current, wanted, 3) ? current : await roster.EnsurePp(key, wanted, 3, ct);
                    if (pet is null) { NotePp(current, wanted, 3); continue; }
                    drain = await roster.PrepareLivingPet(pet, ct);
                    if (drain is null) { lackedRevive = true; continue; }
                    drainSkill = wanted; break;
                }
                if (drain is null) throw new InvalidOperationException("压血辅助未准备完成。" + PpHint() + ManualSkillHint() + ReviveHint() +
                    (ppProblems.Count == 0 && missingSkills.Count == 0 && !lackedRevive ? "\n仓库需准备一只携带【压榨】或【金铠破阵】的非目标辅助。" : ""));
                var drainKey = OneHpPetKey.Of(drain);
                missingSkills.Clear();
                ppProblems.Clear();
                lackedRevive = false;

                // 只借仓库中的非原队伍低等级宠，避免随机牺牲玩家未勾选的原队友。
                TeamPet? reserve = null;
                foreach (var candidate in warehouse.Where(p => !originalPets.ContainsKey(Key(p)) && Key(p) != drainKey &&
                    p.Level is >= 1 and <= 20 && !PressureOneHp.IsGrass(Features((int)p.Species)) &&
                    !PressureOneHp.DrainSpecies.Contains((int)p.Species) && !PressureOneHp.HealerSpecies.Contains((int)p.Species))
                    .OrderBy(p => helpers.Length == 3 && Key(p) == helpers[2] ? 0 : 1)
                    .ThenBy(p => p.Level).ThenBy(_ => Random.Shared.Next()))
                {
                    var key = Key(candidate); roster.Allow(key);
                    var team = await roster.Set(new[] { drainKey, goal }.Concat(helpers.Skip(1).Take(1).Where(k => k != key)).Append(key).Distinct().ToArray(), ct);
                    reserve = await roster.PrepareLivingPet(team.Single(p => OneHpPetKey.Of(p) == key), ct);
                    if (reserve is not null) break;
                    lackedRevive = true;
                }
                if (reserve is null) throw new InvalidOperationException("没有可用的1～20级非草过渡宠（不挑原队伍或辅助）。" + ReviveHint());
                var reserveKey = OneHpPetKey.Of(reserve);
                lackedRevive = false;

                OneHpHealer? healer = null;
                foreach (var candidate in pool.Where(p => PressureOneHp.HealerSpecies.Contains((int)p.Species) &&
                    !goals.Contains(Key(p)) && Key(p) != drainKey && Key(p) != reserveKey)
                    .OrderBy(p => helpers.Length == 3 && Key(p) == helpers[1] ? 0 : 1)
                    .ThenByDescending(p => originalPets.TryGetValue(Key(p), out var pet) && pet.BagHp is > 0 &&
                        PressureOneHp.HasSkill(pet, p.Species == 3244 ? PressureOneHp.Chord : PressureOneHp.Spring))
                    .ThenBy(p => p.Species == 3244 ? 1 : 0)
                    .ThenByDescending(p => originalPets.ContainsKey(Key(p))).ThenByDescending(p => p.Level))
                {
                    var key = Key(candidate);
                    if (key.Species != 3244 && PressureOneHp.IsGrass(Features(goal.Species))) continue;
                    roster.Allow(key);
                    var team = await roster.Set([drainKey, goal, key, reserveKey], ct);
                    ushort wanted = key.Species == 3244 ? PressureOneHp.Chord : PressureOneHp.Spring;
                    var current = team.Single(p => OneHpPetKey.Of(p) == key);
                    if (!PressureOneHp.HasSkill(current, wanted, 0))
                    {
                        missingSkills.Add((key.Species, wanted));
                        continue;
                    }
                    SetStatus($"压1血 · 核对补50宠 {CustomSpeciesLabel(key.Species)}…");
                    if (key.Species == 3244 && (current.BagMaxHp is not { } max || PressureOneHp.ChordAmount(max + PressureOneHp.GuardianHp) != 50)) continue;
                    var pet = PressureOneHp.HasSkill(current, wanted) ? current : await roster.EnsurePp(key, wanted, 1, ct);
                    if (pet is null) { NotePp(current, wanted, 1); continue; }
                    pet = await roster.PrepareLivingPet(pet, ct);
                    if (pet is null) { lackedRevive = true; continue; }
                    healer = PressureOneHp.SelectHealer(pet, team, Features);
                    if (healer is not null) break;
                }
                if (healer is null) throw new InvalidOperationException("仓库中没有可用的固定补50宠：需已携带春暖花开且场下无草/神草，或俄尔普斯的15%回复量恰好为50。" + PpHint() + ManualSkillHint() + ReviveHint());
                var healerKey = OneHpPetKey.Of(healer.Pet);
                OneHpPetKey[] expectedRoster = [drainKey, goal, healerKey, reserveKey];
                var battleTeam = await roster.Set(expectedRoster, ct);
                helpers = [drainKey, healerKey, reserveKey];
                fight.TrackPlanRoster(battleTeam);
                SetStatus($"压1血 · {CustomSpeciesLabel(drainKey.Species)} → {CustomSpeciesLabel(goal.Species)} → {CustomSpeciesLabel(healerKey.Species)}");
                await fight.StartAsync(PressureOneHp.Boss, ct);
                if (fight.State.MyGuardian != PressureOneHp.GuardianHp)
                    throw new InvalidOperationException($"本局守护加成是{fight.State.MyGuardian}，当前固定补50方案仅适用守护加50");
                if (fight.State.MySpirits.Any(p => p.Hp == 0) || fight.Pet(4, reserveKey.Species).TalentId != 0)
                    throw new InvalidOperationException("辅助入场状态异常，或低级过渡宠有未知血脉，未继续压血");
                if (healer.Kind == OneHpHealKind.Spring && battleTeam.Where(p => p.Slot != 3).Any(p => PressureOneHp.IsGrass(Features(p.Species))))
                    throw new InvalidOperationException("实际阵容含场下草/神草，春暖不能固定补50");
                if (healer.Kind == OneHpHealKind.Chord && PressureOneHp.ChordAmount(fight.Pet(3, healerKey.Species).MaxHp) != 50)
                    throw new InvalidOperationException("俄尔普斯实际战斗精力上限不满足固定补50");

                // 最多三只场下存活宠：按技能实际选中者逐步确认，而非固定重放三次。
                for (int cast = 0; cast < 3; cast++)
                {
                    var bench = fight.State.MySpirits.Where(p => p.Index != 1).Select(p => (Slot: p.Index, Hp: (int)p.Hp)).ToArray();
                    int next = PressureOneHp.NextDrainSlot(drainSkill, bench);
                    if (next == 0) break;
                    await fight.UseSkillAsync(1, drainKey.Species, drainSkill, ct);
                    if (fight.Pet(next, battleTeam.Single(p => p.Slot == next).Species).Hp != 1 ||
                        fight.State.MySpirits.Any(p => p.Index != 1 && p.Hp == 0))
                        throw new InvalidOperationException("压血结算与预期不符，已停止继续出招");
                }
                if (fight.State.MySpirits.Where(p => p.Index != 1).Any(p => p.Hp != 1))
                    throw new InvalidOperationException("没有确认目标、奶宠与过渡宠均到战内1血");

                SetStatus("压1血 · 切低级过渡宠，等待阵亡后免费换入奶宠…");
                await fight.SwitchAsync(4, reserveKey.Species, ct);
                for (int attempt = 0; fight.Pet(4, reserveKey.Species).Hp > 0 && attempt < 2; attempt++)
                {
                    var pet = fight.Pet(4, reserveKey.Species);
                    ushort skill = pet.SkillIds.FirstOrDefault(id => id != 0 && SafeOneHpReserveSkill(fight, id));
                    if (skill == 0) throw new InvalidOperationException("过渡宠未阵亡且无合适普通攻击，已停止，请改用更低级的过渡宠");
                    await fight.UseSkillAsync(4, reserveKey.Species, skill, ct);
                }
                if (fight.Pet(4, reserveKey.Species).Hp != 0) throw new InvalidOperationException("过渡宠仍未阵亡，未冒险换入1血奶宠");
                await fight.SwitchAsync(3, healerKey.Species, ct);
                if (fight.Pet(2, goal.Species).Hp != 1) throw new InvalidOperationException("补血前目标已不为1血");
                SetStatus("压1血 · 补50并核对目标51血…");
                await fight.UseSkillAsync(3, healerKey.Species, healer.Skill, ct);
                if (fight.Pet(2, goal.Species).Hp != 51) throw new InvalidOperationException("补血后目标不是51血，可能有回血修正或技能条件变化；未标记成功");
                await fight.CloseAsync();
                var hp = await PressureOneHp.ReadSettledHpAsync(goal, expectedRoster, roster.Read, ct);
                if (hp != 1) throw new InvalidOperationException($"退战目标为{hp?.ToString() ?? "未知"}血，未通过裸1血验收");
                done.Add(goal);
                SetStatus($"压1血 · 已完成 {done.Count}/{goals.Length}，{(done.Count == goals.Length ? "正在归还辅助…" : "继续处理下一只…")}");
            }
        }
        catch (Exception error)
        {
            failure = ct.IsCancellationRequested ? "已停止压1血" : error.Message;
        }
        finally
        {
            try { await fight.CloseOneHpAsync(); await roster.Restore(); }
            catch (Exception error) { failure = (failure is null ? "" : failure + "\n") + "未完成原阵容恢复：" + error.Message + "。恢复单已保留，下次点压1血会先恢复。"; }
        }
        if (failure is not null) return ($"已确认{done.Count}只裸1血。{failure}", false);
        var final = await roster.Read(ct);
        if (!PressureOneHp.HasExactRoster(final, original.OrderBy(p => p.Slot).Select(OneHpPetKey.Of).ToArray()) ||
            done.Any(key => final.Single(p => OneHpPetKey.Of(p) == key).BagHp != 1))
            return ("归还后血量或原队伍未通过最终核对，请检查背包。", false);
        return ($"已完成{done.Count}只压1血；已归还借出的辅助，并恢复原来的宠物和顺序。辅助配招保留。", true);
    }

    private static bool SafeOneHpReserveSkill(CustomPveBattle fight, ushort id)
    {
        var skill = fight.Watcher.Catalog?.Skill(id);
        return skill is { PowerValue: > 0, Speed: <= 8 } &&
            !new[] { "回复", "吸取", "护盾", "闪避", "免疫", "反弹", "连续", "回合", "场下", "波及", "自爆", "牺牲", "天气", "环境" }
                .Any(word => skill.Description.Contains(word, StringComparison.Ordinal));
    }
}
