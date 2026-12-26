using Tianji.Core.Combat;
using Tianji.Core.Pet;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private async Task RunSpecialMicroAsync(SpecialRoutineSelection selection)
    {
        string title = selection.Option.Name;
        try
        {
            if (_routineBusy || Replaying || _teamCts is not null ||
                _battle is not { InBattle: false, MatchRequestAt: 0 } battle)
            {
                SetStatus(title + "：请等当前对局、匹配或例程结束。");
                return;
            }
            var identity = (battle.MyUin, battle.Room);
            var ticket = _ticket;
            int loadRequest = _loadGameRequest;
            bool SameSession() => !IsDisposed && !Disposing && ReferenceEquals(_battle, battle) &&
                ReferenceEquals(_ticket, ticket) && _loadGameRequest == loadRequest && identity == (battle.MyUin, battle.Room);
            if (!await RequestPetBagAsync(battle) || !SameSession() || _teamCts is not null || _routineBusy || Replaying ||
                battle.InBattle || battle.MatchRequestAt != 0)
            {
                SetStatus(title + "：未能确认当前队伍，请刷新后重试。");
                return;
            }
            var original = CustomPlanTeam();
            var matches = original.Where(p => p.Species == selection.Pet.Species &&
                p.CatchTime == selection.Pet.CatchTime && p.CatchTime != 0).ToArray();
            if (matches.Length != 1)
            {
                RefuseRoutine(title, "所选宠物已不在当前队伍，请回微操助手重新选择。");
                return;
            }
            var target = matches[0];
            var fresh = new RoutinePet(target.Slot, selection.Pet.Name,
                target.Skills.Select(s => new RoutineSkill(s.Id, "", s.Pp, 0)).ToArray(), target.Species, target.CatchTime);
            if (selection.Option.BlockReason(fresh) is { } reason)
            {
                RefuseRoutine(title, reason);
                return;
            }
            switch (selection.Option.Kind)
            {
                case SpecialRoutineKind.NogeOne:
                    await RunCustomPlanAsync(SpecialPpPlans.NogeOne(target));
                    break;
                case SpecialRoutineKind.Aodenuo:
                    await RunCustomBattleAsync("奥德诺压防控",
                        (fight, ct) => RunAodenuoSuppressionAsync(fight, OneHpPetKey.Of(target), ct),
                        theaterDestination: 355, toolbarPressure: true);
                    break;
                case SpecialRoutineKind.NogeZero:
                    await RunRoutine("压防控", 0xC4340, selection.Option.Skill, OneHpPetKey.Of(target));
                    break;
                case SpecialRoutineKind.Elena:
                {
                    using var operation = TryBeginTeamOperation();
                    if (operation is null) return;
                    bool BagReady() => SameSession() && !Replaying && !_roomChangeInProgress &&
                        _intimacyCts is null && !_intimacyTeamRefreshing && !battle.InBattle &&
                        battle.MatchRequestAt == 0 && !battle.ServerBattleStuck;
                    var selected = OneHpPetKey.Of(target);
                    TeamPet? SelectedLead() => CustomPlanTeam().FirstOrDefault(p => p.Slot == 1 && OneHpPetKey.Of(p) == selected);
                    bool LeadReady() => BagReady() && SelectedLead() is not null;
                    var runner = new TeamCarryRunner(new BattleTeamLink(battle, BagReady));
                    if (target.Slot != 1) SetStatus($"压技能：正在将 {target.Slot} 号伊莱娜换到 1 号位。");
                    await runner.WithTemporaryLeadAsync(original, target, async () =>
                    {
                        if (!BagReady() || !await RequestPetBagAsync(battle) || !BagReady() ||
                            SelectedLead()?.Skills.Any(s => s.Id == selection.Option.Skill && s.Pp > 0) != true)
                            throw new InvalidOperationException("未能确认所选伊莱娜在 1 号位且壁立长云有 PP，已停止。");
                        await RunRoutine("压防控", 0xC4340, selection.Option.Skill, selected, LeadReady);
                    }, operation.Token);
                    break;
                }
            }
        }
        catch (Exception ex) { SetStatus(title + "：" + ex.Message); }
    }
}
