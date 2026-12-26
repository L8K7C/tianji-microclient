using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    /// <summary>开任何探测场之前分流；不再让奥德诺落入固定1/2号位、全队喂药的旧分支。</summary>
    private async Task<bool> TryRunAodenuoSuppressionAsync()
    {
        if (_battle is not { } battle || !await RequestPetBagAsync(battle) || !ReferenceEquals(_battle, battle) ||
            _routineBusy || Replaying || battle.InBattle || battle.MatchRequestAt != 0)
        {
            RefuseRoutine("压防控", "未能确认当前背包与脱战状态，未执行压防控，请刷新后重试。");
            return true;
        }
        var team = CustomPlanTeam();
        var target = AodenuoSuppression.SelectedTarget(team);
        if (target is null)
        {
            if (!team.Any(p => p.Species == AodenuoSuppression.Species)) return false;
            RefuseRoutine("压防控", "钧霆奥德诺未携带【震引明光】，请在游戏技能配置中手动更换后再执行。");
            return true;
        }
        if (!AodenuoSuppression.NeedsIsolation(target)) return false;
        var key = OneHpPetKey.Of(target);
        await RunCustomBattleAsync("奥德诺压防控", (fight, ct) => RunAodenuoSuppressionAsync(fight, key, ct),
            theaterDestination: 355, toolbarPressure: true);
        return true;
    }

    private async Task<(string Message, bool Ok)> RunAodenuoSuppressionAsync(CustomPveBattle fight,
        OneHpPetKey goal, CancellationToken ct)
    {
        var original = CustomPlanTeam();
        var gate = AodenuoSuppression.CheckTeam(original, goal);
        if (gate.Blocked) throw new InvalidOperationException(gate.Reason);
        var roster = new OneHpRoster(this, fight, original);
        string? failure = null;
        TeamPet? usedBefore = null;
        bool skipped = false;
        try
        {
            if (await roster.ResumeRecovery(ct))
                return ("已恢复上次压血任务的原阵容，请重新点击压防控。", false);
            var target = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
            skipped = AodenuoSuppression.Pp(target) == 0;
            if (!skipped)
            {
                var items = await fight.ReadPressureInventoryAsync(ct);
                // 先预留目标归零后的小瓶药；只用30血药，不使用全队恢复或回复满血的道具。
                if (items.GetValueOrDefault(PlanOp.SmallHpPotion) < 1)
                    throw new InvalidOperationException("需要一瓶小瓶HP药剂供奥德诺归零后复活，请先补充药剂。");
                if (target.BagHp is > 0)
                {
                    SetStatus("奥德诺压防控 · 暂存其他原队友，查找仓库替补…");
                    var originals = original.Select(OneHpPetKey.Of).ToHashSet();
                    var warehouse = await roster.Warehouse(ct);
                    fight.TrackPlanRoster(await roster.Set([goal], ct));
                    TeamPet? reserve = null;
                    foreach (var candidate in warehouse.Where(p => p.Instance is > 0 && p.Species > 0 && p.Level is >= 20 and <= 100 &&
                        !originals.Contains(new((int)p.Species, p.Instance!.Value)))
                        .OrderBy(p => p.Hp is > 0 ? 0 : p.Hp is null ? 1 : 2)
                        .ThenByDescending(p => p.Hp ?? 0).ThenByDescending(p => p.Level).Take(12))
                    {
                        var key = new OneHpPetKey((int)candidate.Species, candidate.Instance!.Value);
                        roster.Allow(key);
                        fight.TrackPlanRoster(await roster.Set([goal, key], ct));
                        var pet = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == key);
                        if (pet.BagHp is null || pet.BagMaxHp is null or 0 || pet.BagHp > pet.BagMaxHp) continue;
                        if (pet.BagHp == 0)
                        {
                            if (items.GetValueOrDefault(PlanOp.SmallHpPotion) < 2) continue;
                            await roster.ReviveTarget(key, ct);
                            pet = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == key);
                        }
                        reserve = pet;
                        break;
                    }
                    if (reserve is null)
                        throw new InvalidOperationException("未找到可借的20级以上存活替补；请先恢复一只仓库替补，不会拿原队友承伤。");
                    int stalled = 0;
                    for (int attempt = 1; attempt <= 6; attempt++)
                    {
                        ct.ThrowIfCancellationRequested();
                        target = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                        if (target.BagHp == 0) break;
                        SetStatus($"奥德诺压防控 · 仅压目标精力，第{attempt}场…");
                        await fight.StartAsync(EnergySuppressPlan.Rival, ct, pressureLead: target);
                        await fight.PressLeadAsync(goal.Species, ct);
                        await fight.ClosePressureAsync();
                        var after = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                        if (after.BagHp is null) throw new InvalidOperationException("未读到奥德诺退战精力，已停止。");
                        if (after.BagHp >= target.BagHp && ++stalled >= 2)
                            throw new InvalidOperationException("连续两场未压低奥德诺精力，已停止。");
                        if (after.BagHp < target.BagHp) stalled = 0;
                    }
                }
                fight.TrackPlanRoster(await roster.Set([goal], ct));
                target = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                if (target.BagHp != 0) throw new InvalidOperationException("奥德诺尚未实际归零，未继续补药和压防控。");
                SetStatus("奥德诺压防控 · 仅给奥德诺补一瓶30血药…");
                await roster.ReviveTarget(goal, ct);
                usedBefore = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                if (usedBefore.BagHp != Math.Min(30, (int)usedBefore.BagMaxHp!.Value))
                    throw new InvalidOperationException("奥德诺补药后的精力不符，已停止。");
                // 压PP也只带目标一只：震引明光的场下治疗不改变原队友已有的压血状态。
                SetStatus("奥德诺压防控 · 单独使用震引明光…");
                await fight.StartAsync(AodenuoSuppression.PpBoss, ct);
                await fight.UseSkillAsync(1, goal.Species, AodenuoSuppression.Skill, ct);
                await fight.ClosePressureAsync();
                target = (await roster.Read(ct)).Single(p => OneHpPetKey.Of(p) == goal);
                if (!AodenuoSuppression.UsedOnce(usedBefore, target))
                    throw new InvalidOperationException("未确认震引明光实际消耗1PP，未标记压防控成功。");
            }
        }
        catch (OperationCanceledException) { failure = "已停止奥德诺压防控。"; }
        catch (Exception error) { failure = error.Message; }
        finally
        {
            try { await fight.ClosePressureAsync(recover: true); }
            catch (Exception error) { failure = (failure is null ? "" : failure + "\n") + "收尾未确认：" + error.Message; }
            try { await roster.Restore(); }
            catch (Exception error)
            {
                failure = (failure is null ? "" : failure + "\n") + "原阵容未恢复：" + error.Message +
                    "。恢复单已保留，下次执行奥德诺压防控、压背包一血或光雪压90血会先恢复。";
            }
        }
        // 成功、失败、停止都回读核对原队友；不为掩盖掉血而给全队回血。
        try
        {
            using var verify = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var final = await roster.Read(verify.Token);
            if (!AodenuoSuppression.TeammatesUnchanged(original, final, goal))
                failure = (failure is null ? "" : failure + "\n") + "原队友的精力或队列发生变化，请核对背包，未标记成功。";
            if (failure is not null) return (failure, false);
            var result = final.Single(p => OneHpPetKey.Of(p) == goal);
            if (skipped && AodenuoSuppression.Pp(result) != 0)
                return ("震引明光的PP发生额外变化，请检查背包，未标记成功。", false);
            if (!skipped && (usedBefore is null || !AodenuoSuppression.UsedOnce(usedBefore, result)))
                return ("恢复后未确认奥德诺技能PP，请检查背包。", false);
            return (skipped ? "震引明光已经0PP，未压血或用药；其他队友精力保持原值。"
                : $"震引明光已使用1次，剩{AodenuoSuppression.Pp(result)}PP；原背包宠物和顺序已恢复，其他队友精力保持原值。", true);
        }
        catch (Exception error) { return ((failure is null ? "" : failure + "\n") + "未能核对原队友精力：" + error.Message, false); }
    }
}
