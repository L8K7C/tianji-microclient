using System.Drawing;
using System.Text.Json;
using Tianji.Core.Combat;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private (string Summary, string Details) InspectMicroPreparation()
    {
        if (_battle is not { SceneReady: true, MyUin: > 10000 } battle || CurrentGameAccount() != battle.MyUin)
            return ("请先登录并进入场景", "");
        if (Replaying || battle.ReplayActive) return ("回放中，暂不检查", "");
        if (_routineBusy || RoutineSettling) return ("等待战前准备结束", "");
        if (battle.InBattle) return ("对局中，暂不检查", "");

        var team = battle.ObservedTeamPets(battle.MyUin);
        if (team is null) return ("等待背包快照", "打开游戏背包可更新阵容和剩余 PP。");
        if (team.Length == 0) return ("背包快照没有宠物", "");

        int empty = team.Sum(pet => pet.Skills.Count(skill => skill.Pp == 0));
        int unknown = team.Count(pet => pet.Skills.Count == 0);
        string summary = $"背包 {team.Length} 只 · 0 PP 技能 {empty} 项";
        if (unknown > 0) summary += $" · {unknown} 只缺技能数据";
        string details = string.Join(Environment.NewLine, team.OrderBy(pet => pet.Slot).Select(pet =>
        {
            string skills = pet.Skills.Count == 0 ? "无技能数据" : string.Join("  ", pet.Skills.Select(skill =>
            {
                var entry = battle.Catalog?.Skill(skill.Id);
                string name = entry?.Name ?? $"#{skill.Id}";
                return entry is { PpMax: > 0 } ? $"{name} {skill.Pp}/{entry.PpMax} PP" : $"{name} {skill.Pp} PP";
            }));
            return $"{pet.Slot}. {SpeciesName(pet.Species)}　{skills}";
        }));
        return (summary, details + Environment.NewLine + "以最近一次背包快照为准，打开游戏背包可更新。");
    }

    private RoutineForm? _routineForm;
    private bool _skillPressureRunning;

    /// <summary>战前微操面板。每次只执行当前选择，窗口由用户关闭。</summary>
    private async void ShowRoutineDialog()
    {
        if (_routineForm is { IsDisposed: false } existing)
        {
            existing.Activate();
            await existing.RefreshTeamAsync();
            return;
        }
        if (_skillPressureRunning) { SetStatus("压技能：请等本次执行结束。"); return; }
        var b = _battle;
        if (b is null) { SetStatus("战前微操：嗅探还没接上"); return; }
        if (!await EnsureIntimacyTeamReadyAsync("战前微操") || !ReferenceEquals(b, _battle)
            || IsDisposed || Disposing || _routineForm is { IsDisposed: false } || _skillPressureRunning) return;
        var identity = (b.MyUin, b.Room);
        var ticket = _ticket;
        int loadRequest = _loadGameRequest;
        bool SameSession() => !IsDisposed && !Disposing && ReferenceEquals(b, _battle) &&
            ReferenceEquals(ticket, _ticket) && loadRequest == _loadGameRequest && identity == (b.MyUin, b.Room);
        async Task<bool> RefreshTeamAsync()
        {
            long startedAt = b.BattleStartedAt;
            bool Idle() => SameSession() && b.SceneReady && !b.InBattle && b.MatchRequestAt == 0 &&
                b.BattleStartedAt == startedAt && !_routineBusy && !Replaying && !b.ReplayActive;
            // 已送出全队恢复时，优先等到回执，避免先读到恢复前的 PP。
            long deadline = Environment.TickCount64 + 2500;
            while (Idle() && _vipHealFor != 0 && b.RecoverOkAt < _vipHealSentAt && Environment.TickCount64 < deadline)
                await Task.Delay(40);
            return Idle() && (_vipHealFor == 0 || b.RecoverOkAt >= _vipHealSentAt) && await RequestPetBagAsync(b);
        }
        var preferences = Program.Config.SkillPressurePreferences ??= new();
        RoutinePreferences? remembered = null;
        if (identity.MyUin != 0 && preferences.TryGetValue(identity.MyUin, out var stored))
        {
            try { remembered = stored.Deserialize<RoutinePreferences>(); }
            catch (JsonException) { }
        }
        var f = new RoutineForm(() => SameSession() ? BuildRoutinePets() : Array.Empty<RoutinePet>(),
            RefreshTeamAsync, remembered, ExecuteSelectionAsync);
        UiScaling.ApplyForm(f, _ui);
        TjTheme.DarkForm(f);   // 为战前微操弹窗应用深色主题，避免整窗白底。
        f.HandleCreated += (_, _) => AppearanceTheme.ApplyTitleBar(f, TjTheme.Dark);
        // 打开时不画键盘焦点虚线框（和以前的包一样）；用 Tab 键操作后系统会自己再显示（WM_CHANGEUISTATE / UIS_SET + UISF_HIDEFOCUS）
        f.Shown += (_, _) => SendMessage(f.Handle, 0x0127, (IntPtr)((1 << 16) | 1), IntPtr.Zero);
        var anchor = _chrome.PointToScreen(S(new Rectangle(340, 360, 0, 0)).Location);   // 逻辑 → 物理坐标
        f.StartPosition = FormStartPosition.Manual;
        f.Location = new Point(Math.Max(0, anchor.X - f.Width / 2), Math.Max(0, anchor.Y));
        _routineForm = f;
        f.FormClosed += (_, _) => _routineForm = null;
        f.Show(this);
        await f.RefreshTeamAsync();

        async Task ExecuteSelectionAsync(RoutineForm dialog)
        {
            if (!SameSession())
            {
                SetStatus("微操助手：账号或场景连接已变化，请重新打开。");
                return;
            }
            if (_skillPressureRunning || _routineBusy)
            {
                SetStatus("压技能：请等当前例程结束。");
                return;
            }
            if (dialog.SpecialSelection is null && dialog.Preferences.Common is { } selection &&
                RoutinePet.FindInstance(BuildRoutinePets(), selection.Species, selection.CatchTime)?.Slot != dialog.Slot)
            {
                SetStatus("压技能：队伍已变化，请重新选择宠物。");
                return;
            }

            _skillPressureRunning = true;
            try
            {
                if (identity.MyUin != 0)
                {
                    preferences[identity.MyUin] = JsonSerializer.SerializeToElement(dialog.Preferences);
                    if (!Program.Config.TrySave()) SetStatus("压技能：设置只记在本次打开的天机里。");
                }
                if (dialog.SpecialSelection is { } special)
                    await RunSpecialMicroAsync(special);
                else
                    await RunMicro(dialog.Slot, dialog.Species, dialog.Skill, dialog.Rounds, dialog.CancelBloodline);

                if (!dialog.IsDisposed && !dialog.Disposing) await RefreshTeamAsync();
            }
            catch (Exception ex) { SetStatus("压技能：" + ex.Message); }
            finally { _skillPressureRunning = false; }
        }
    }

    /// <summary>
    /// 面板数据：0xB061A 的队伍快照（槽位 / 物种 / 等级 / 技能 / 当前 PP）优先——进游戏就有，不用先打一场。
    /// 快照还没到时退回最近一局开战帧的我方队伍，再退回 PetSkillStore 学到的技能表（PP 显示 ?）。
    /// </summary>
    private IReadOnlyList<RoutinePet> BuildRoutinePets()
    {
        var b = _battle;
        if (b is null) return Array.Empty<RoutinePet>();
        var cat = b.Catalog;

        var pets = new List<RoutinePet>();

        // 1) 0xB061A 背包快照：技能与剩余 PP 都是当前值
        var snap = b.ObservedTeamPets(b.MyUin) ?? [];
        if (snap.Length > 0)
        {
            foreach (var p in snap)
            {
                var skills = p.Skills
                    .Select(s =>
                    {
                        var sk = cat?.Skill(s.Id);
                        return new RoutineSkill(s.Id, sk?.Name ?? $"0x{s.Id:X}", s.Pp, sk?.PpMax ?? 0);
                    })
                    .ToArray();
                pets.Add(new RoutinePet(p.Slot, SpeciesName(p.Species), skills, p.Species, p.CatchTime));
            }
            return pets;
        }

        // 2) 最近一局开战帧的我方队伍（快照没到时的兜底）
        var bySpecies = new Dictionary<uint, SpiritState>();
        foreach (var sp in b.Model.MySpirits) bySpecies[sp.Id] = sp;

        RoutineSkill[] SkillsOf(SpiritState? sp, uint species)
        {
            var list = new List<RoutineSkill>();
            if (sp is not null)
                for (int i = 0; i < 4; i++)
                {
                    var id = sp.SkillIds[i];
                    if (id == 0) continue;
                    var sk = cat?.Skill(id);
                    list.Add(new RoutineSkill(id, sk?.Name ?? $"0x{id:X}", sp.Pps[i], sk?.PpMax ?? 0));
                }
            if (list.Count == 0)
                foreach (var id in PetSkillStore.Known(species))
                {
                    if (id == 0) continue;
                    var sk = cat?.Skill(id);
                    list.Add(new RoutineSkill(id, sk?.Name ?? $"0x{id:X}", -1, sk?.PpMax ?? 0));
                }
            return list.ToArray();
        }

        foreach (var sp in b.Model.MySpirits)
            pets.Add(new RoutinePet(sp.Index, SpeciesName((int)sp.Id), SkillsOf(sp, sp.Id), (int)sp.Id));
        return pets;
    }

    /// <summary>战前微操：开 0xC4340 → 换到指定槽 → 技能×N → 逃跑（参数化版）。</summary>
    private async Task RunMicro(int slot, int species, ushort skill, int rounds, bool cancelBloodline)
    {
        var b = _battle;
        if (b is null) return;
        if (_routineBusy) { SetStatus("战前微操：已有例程在跑"); return; }
        if (!await EnsureIntimacyTeamReadyAsync("战前微操") || _routineBusy || !ReferenceEquals(b, _battle)) return;
        if (!b.SceneReady) { SetStatus("战前微操：还没进场景"); return; }
        if (Replaying || b.MatchRequestAt != 0)
        {
            SetStatus("战前微操：请等当前匹配或回放结束");
            return;
        }
        // 铁律：战斗中不能发封包（AGENTS.md）。
        if (b.InBattle)
        {
            LogB("micro refused: inBattle");
            SetStatus("战前微操：请在当前对局结束后执行");
            return;
        }
        bool xikeliDance = MicroSkillPolicy.IsXikeliDance(species, skill);
        using var presentation = BeginRoutinePresentation(xikeliDance);
        using var lease = b.TakeRoutineBattleLease();
        var recovery = new RoutineVipPause(this, b);
        var routineTicket = _ticket;
        var routineIdentity = (b.MyUin, b.Room);
        ushort fallbackReturnScene = 0;
        try
        {
            LogB($"micro slot={slot} skill=0x{skill:X} rounds={rounds} cancelBlood={cancelBloodline}");
            SetStatus($"战前微操：开战 0xC4340 → 槽{slot} 技能0x{skill:X}×{rounds}"
                      + (cancelBloodline ? "（取消血脉·本地开关）" : ""));
            if (!await EnsureNotInTheaterAsync(CancellationToken.None))
            {
                SetStatus("战前微操：在大剧院里开不了战，自动切图失败（先手动点一次「跳转」）");
                return;
            }
            await recovery.PauseAsync();
            if (xikeliDance)
            {
                await RunXikeliMicroAsync(b, slot, species, skill, rounds);
                return;
            }
            await BattleOnce(0xC4340u, 0, 0, 0);
            if (!b.InBattle && b.LastStartCode == BattleRecovery.ServerBusyCode)
            {
                LogB($"micro busy-0xA scene={b.Scene} → {BattleFallbackScene}");
                fallbackReturnScene = b.Scene;
                if (!await JumpToAsync(BattleFallbackScene, CancellationToken.None))
                {
                    SetStatus("战前微操：服务端拒绝开战，备用场景切换失败，已停止");
                    return;
                }
                await BattleOnce(0xC4340u, 0, 0, 0);
            }
            if (!b.InBattle) { SetStatus("战前微操：" + RoutineStartRefusal(b)); return; }
            bool ok = await ActStage(slot, skill, rounds);
            SetStatus("战前微操" + (ok
                ? $"：完成（ack={b.ActionAcks}）"
                : $"：失败 ack={b.ActionAcks} last={b.LastActionCode}"));
        }
        catch (Exception ex) { SetStatus("战前微操：异常 " + ex.Message); }
        finally
        {
            try
            {
                if (await recovery.RestoreAsync() is { } warning) SetStatus("战前微操：" + warning);
                if (routineIdentity == (b.MyUin, b.Room))
                    await RestoreRoutineFallbackSceneAsync("战前微操", b, routineTicket, fallbackReturnScene);
            }
            finally { presentation.Dispose(); }
        }
    }

    private async Task RunXikeliMicroAsync(BattleWatcher battle, int slot, int species, ushort skill, int rounds)
    {
        using var fight = new CustomPveBattle(this, battle, CustomPveBattle.OpenGapMs, pressure: false);
        var petInBag = battle.TeamPetsSnapshot().FirstOrDefault(p => p.Slot == slot && p.Species == species);
        var ct = CancellationToken.None;
        int casts = 0;
        int? pp = null;
        try
        {
            await fight.StartAsync(0xC4340u, ct);
            await fight.SwitchAsync(slot, species, ct);
            for (; casts < rounds; casts++)
            {
                var result = await fight.UseSkillAsync(slot, species, skill, ct);
                var pet = fight.Pet(slot, species);
                int index = Array.IndexOf(pet.SkillIds, skill);
                pp = MicroSkillPolicy.SettledPp(result, battle.MyUin, slot, index);
                LogB($"xikeli-micro cast={casts + 1} round={fight.State.Round} settledPP={pp?.ToString() ?? "unknown"}");
            }
        }
        finally { await fight.CloseAsync(); }

        bool bagConfirmed = petInBag is { CatchTime: not 0 } && fight.Connected && await RequestPetBagAsync(battle);
        if (bagConfirmed)
        {
            var latest = battle.TeamPetsSnapshot().FirstOrDefault(p => p.CatchTime == petInBag!.CatchTime && p.Species == species);
            var bagSkill = latest?.Skills.FirstOrDefault(s => s.Id == skill);
            bagConfirmed = bagSkill is { Id: not 0 };
            if (bagConfirmed) pp = bagSkill!.Value.Pp;
        }
        string source = bagConfirmed ? "背包" : "回合结算，背包未确认";
        SetStatus(pp is null ? "战前微操：未能确认妙舞凝睇的剩余 PP"
            : rounds == 3 && pp != 0 ? $"战前微操：已施放 {casts} 次，妙舞凝睇剩余 {pp} PP（{source}）"
            : $"战前微操：完成，妙舞凝睇剩余 {pp} PP（{source}）");
    }

    private string SpeciesName(int species)
    {
        var name = _battle?.Catalog?.Spirit((uint)species)?.Name;
        return string.IsNullOrEmpty(name) ? "#" + species : name;
    }

    /// <summary>发一帧动作并等它的 ack（最多 1.6 秒）。</summary>
    private async Task<bool> SendActionOnce(byte[] body, uint serial = 0)
    {
        var b = _battle;
        if (b is not { InBattle: true, RoutineBattleLease: true } ||
            !RoutineAutoEscape.MayEscape(b.CurrentBattleByRoutine, b.CurrentCombatType)) return false;
        long before = b.ActionAcks, startedAt = b.BattleStartedAt;
        if (!b.InjectRoutine(CombatCodec.TReqFight, body, serial) ||
            !b.InjectRoutine(CombatCodec.TReqMvend, CombatCodec.EncodeMovieEnd(), serial)) return false;
        long deadline = Environment.TickCount64 + 900;
        while (ReferenceEquals(b, _battle) && b.BattleStartedAt == startedAt && b.InBattle
            && b.ActionAcks == before && Environment.TickCount64 < deadline)
            await Task.Delay(15);
        return ReferenceEquals(b, _battle) && b.BattleStartedAt == startedAt && b.ActionAcks > before;
    }
}
