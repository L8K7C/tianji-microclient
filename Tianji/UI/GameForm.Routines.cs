using System.Drawing;
using Tianji.Core.Combat;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private async Task RunRoutine(string name, uint rival, ushort skill, OneHpPetKey? selectedTarget = null,
        Func<bool>? leadReady = null)
    {
        if (_battle is null) return;
        if (_routineBusy) { SetStatus(name + "：已有例程在跑"); return; }
        if (!await EnsureIntimacyTeamReadyAsync(name) || _routineBusy || _battle is null) return;
        if (Replaying || _battle.MatchRequestAt != 0)
        {
            SetStatus(name + "：请等当前匹配或回放结束");
            return;
        }
        // 铁律：战斗中不能发封包（AGENTS.md）。没有任何 60s 松口窗口，在战斗里就直接拒。
        if (_battle.InBattle)
        {
            LogB($"{name} refused: inBattle");
            SetStatus(name + "：请在当前对局结束后执行");
            return;
        }
        if (name == "压防控")
        {
            // 奥德诺须在任何探测场之前隔离原队友，不能落入旧固定1/2号位压血流程。
            if (selectedTarget is null && await TryRunAodenuoSuppressionAsync()) return;
            if (_routineBusy || Replaying || _battle is not { InBattle: false, MatchRequestAt: 0 }) return;
            // 用户 2026-10-29 定死：压防控只支持 诺格佩勒 / 圣湮伊莱娜 / 钧霆奥德诺。
            // 认法：队伍里有这三只（物种 id）或带着它们的招牌技能（0x0A7A / 0x0981 / 0x0D37）；
            // 不要求首发，例程会自己换到那一槽。
            var team0 = _battle.TeamPetsSnapshot();
            if (!SupportsFangKong(team0))
            {
                RefuseRoutine("压防控",
                    "压防控只支持「诺格佩勒 / 圣湮伊莱娜 / 钧霆奥德诺」。\n" +
                    "队伍里没有这三只（或它们的技能 0x0A7A / 0x0981 / 0x0D37）——其它宠物请用「战前微操」，或点「自定义压血」。");
                return;
            }
        }
        // 奥德诺已按实际目标分流；旧流程仍保留原首发等级/快照检查。
        if (RoutineGuard.CheckTeam(_battle.TeamPetsSnapshot()) is { Blocked: true } gate0)
        {
            RefuseRoutine(name, gate0.Reason);
            return;
        }
        int selectedSlot = 0;
        if (selectedTarget is { } selectedKey)
        {
            var selectedPets = _battle.TeamPetsSnapshot().Where(p => OneHpPetKey.Of(p) == selectedKey).ToArray();
            if (selectedPets.Length != 1 || !selectedPets[0].Skills.Any(s => s.Id == skill))
            {
                RefuseRoutine(name, "所选宠物或技能已变化，请回微操助手刷新队伍。");
                return;
            }
            selectedSlot = selectedPets[0].Slot;
        }
        _routineBusy = true;
        using var lease = _battle.TakeRoutineBattleLease();
        var recovery = new RoutineVipPause(this, _battle);
        var routineBattle = _battle;
        var routineTicket = _ticket;
        var routineIdentity = (routineBattle.MyUin, routineBattle.Room);
        ushort fallbackReturnScene = 0;
        void CheckSelectedLead()
        {
            if (leadReady is not null && !leadReady())
                throw new InvalidOperationException("未能确认伊莱娜仍在首发，已停止。");
        }
        try
        {
            if (name == "压防控" && !await ClearStuckBattleIfAny(name)) return;
            // 免时压：站在大剧院（144）开战必回 0x0A，先切到 446 再打。
            if (!await EnsureNotInTheaterAsync(CancellationToken.None))
            {
                SetStatus(name + "：在大剧院里开不了战，自动切图失败（先手动点一次「跳转」）");
                return;
            }

            await recovery.PauseAsync();

            CheckSelectedLead();
            // 第一场：C4340（不够再按宠物补）
            await BattleOnce(0xC4340u, skill, 0, 0);
            if (!_battle.InBattle && _battle.LastStartCode == BattleRecovery.ServerBusyCode)
            {
                fallbackReturnScene = _battle.Scene;
                if (!await JumpToAsync(BattleFallbackScene, CancellationToken.None))
                {
                    SetStatus(name + "：服务端拒绝开战，备用场景切换失败，已停止");
                    return;
                }
                LogB($"{name} busy-0xA scene={_battle.Scene} → {BattleFallbackScene} retry");
                CheckSelectedLead();
                await BattleOnce(0xC4340u, skill, 0, 0);
            }
            if (!_battle.InBattle)
            {
                SetStatus(name + "：" + RoutineStartRefusal(_battle));
                return;
            }

            if (selectedTarget is { } expected && !_battle.TeamPetsSnapshot().Any(p =>
                p.Slot == selectedSlot && OneHpPetKey.Of(p) == expected))
            {
                SetStatus(name + "：所选宠物的队伍位已变化，请刷新后重试");
                return;
            }
            // 开战后再找宠物（技能表来自 0xB0001 回包）
            (ushort Skill, int Rounds)[] allowed = { (0x0A7A, 3), (0x0D37, 1), (0x0981, 3) };
            int target = -1, rounds = 1; ushort useSkill = 0;
            for (int i = 0; i < _battle.Model.MySpirits.Count && target < 0; i++)
            {
                var candidate = _battle.Model.MySpirits[i];
                if (selectedTarget is { } chosen && (candidate.Index != selectedSlot || candidate.Id != chosen.Species)) continue;
                foreach (var sk in allowed)
                    if ((selectedTarget is null || sk.Skill == skill) && Array.IndexOf(candidate.SkillIds, sk.Skill) >= 0)
                    { target = i; useSkill = sk.Skill; rounds = sk.Rounds; break; }
            }

            if (target < 0)
            {
                SetStatus(name + "：所选宠物或技能与开战回包不一致，请刷新队伍后重试");
                return;
            }

            // 用服务端队伍位（Index），不是列表下标
            for (int i = 0; i < _battle.Model.MySpirits.Count; i++)
            {
                var s = _battle.Model.MySpirits[i];
                LogB($"spirit[{i}] idx={s.Index} species=0x{s.Id:X} skills=" + string.Join(",", s.SkillIds.Select(x => "0x" + x.ToString("X"))));
            }

            int slot = _battle.Model.MySpirits[target].Index;

            bool ok;
            int pp0 = -1;   // 诺格佩勒：这场开战回包里的"压之前 PP"（权威值）

            if (useSkill == 0x0A7A)
            {
                // 诺格佩勒：第一场就是这场，别再开探测场、也别多等回合 —— 多打一场/多走一轮都会多扣 1 PP
                // （实测 4 PP 被压到 0，就是探测场自己也挨了一轮）。压满 3 次立刻逃。
                pp0 = RemainingPp(_battle.Model, slot, useSkill);
                SetStatus(name + $"：诺格佩勒 槽{slot} 0x{useSkill:X}×3（压完立刻逃）");
                ok = _battle.InBattle && await ActStage(slot, useSkill, 3);
            }
            else if (useSkill == 0x0981)
            {
                // 伊莱娜：先把探测场逃掉，再按三场打
                if (!await ActStage(slot, 0, 0))
                {
                    SetStatus(name + "：探测场尚未确认结束");
                    return;
                }
                SetStatus(name + "：伊莱娜 第1场 C3FD6");
                CheckSelectedLead();
                await BattleOnce(0xC3FD6u, useSkill, slot, 0);
                ok = _battle.InBattle && await ActStage(slot, useSkill, 1);

                SetStatus(name + "：伊莱娜 第2场 C3FD6");
                CheckSelectedLead();
                await BattleOnce(0xC3FD6u, useSkill, slot, 0);
                ok &= _battle.InBattle && await ActStage(slot, useSkill, 1);

                SetStatus(name + "：伊莱娜 第3场 C4340");
                CheckSelectedLead();
                await BattleOnce(0xC4340u, useSkill, slot, 0);
                ok &= _battle.InBattle && await ActStage(slot, useSkill, 3);
            }
            else if (useSkill == 0x0D37)
            {
                // 预检后队伍发生变化：宁可收尾退出，也不能再跑旧的全队压血/用药分支。
                throw new InvalidOperationException("奥德诺队伍信息已变化，请刷新背包后重新执行安全压防控流程。");
            }
            else
            {
                SetStatus(name + $"：槽{slot} 技能0x{useSkill:X}×{rounds}");
                await BattleOnce(0xC4340u, useSkill, slot, 0);
                // 开战回包里的 PP 是压之前的权威值；回合结算里的 PP 字段会把 0 当"无数据"写回来，
                // 所以必须在这里读，不能在压完之后读。
                pp0 = RemainingPp(_battle.Model, slot, useSkill);
                ok = _battle.InBattle && await ActStage(slot, useSkill, rounds);
            }
            // 弹窗只报人话，ack/last 这些留给日志（用户 2026-10-29：别在弹窗里显示 ack=32 这种）
            SetStatus(name + (ok ? "：已压好" : "：没压成"));
            LogB($"fangkong done name={name} ok={ok} acks={_battle.ActionAcks} last={_battle.LastActionCode}");

            // 诺格佩勒：一场只压 3 PP（0x0A7A），还剩 PP 就提醒再点一次 —— 第二次才归 0。
            if (useSkill == 0x0A7A && ok)
            {
                // 读数来源（按可信度排）：
                //  1) 打完这场后模型里的 PP —— 和游戏面板同源（回合结算下发的值），实测压 3 次后就是 0；
                //  2) 开战回包里的 pp0 是"满 PP"，不是剩余值，只能兜底估；
                // 之前拿 pp0-3 去算，才会出现"面板明明 0/4、弹窗却说还剩 1"。
                int after = RemainingPp(_battle.Model, slot, useSkill);
                int left = after >= 0 ? after : (pp0 >= 0 ? Math.Max(0, pp0 - rounds) : -1);
                LogB($"fangkong nogeperle slot={slot} ppBefore={pp0} pressed={rounds} ppAfter={after} ppLeft={left}");
                if (left > 0)
                {
                    SetStatus($"{name}：诺格佩勒 还剩 {left} PP —— 再选「压技能 → 特殊宠物防控PP」归 0");
                    ShowDonePopup("天机 · 压防控",
                        $"诺格佩勒：本次压了 3 PP，技能还剩 {left} PP。\n" +
                        "再选「压技能 → 特殊宠物防控PP」，压到 0 PP 就行。", false);
                    return;
                }
                if (left == 0)
                {
                    ShowDonePopup("天机 · 压防控", "诺格佩勒：技能已 0 PP，收工。", true);
                    return;
                }
                if (left < 0)
                {
                    ShowDonePopup("天机 · 压防控",
                        "诺格佩勒：已按 3 次 0x0A7A 并逃跑（读数拿不到）。\n" +
                        "看一眼面板：没到 0/4 就再选「压技能 → 特殊宠物防控PP」。", false);
                    return;
                }
            }
            ShowDonePopup("天机 · " + name,
                ok ? $"{name}：压好了。"
                   : $"{name}：这次没压成（服务端拒绝码 0x{_battle.LastActionCode:X}）。\n再点一次；还不行就把日志发我。", ok);
        }
        catch (Exception ex) { SetStatus(name + "：异常 " + ex.Message); }
        finally
        {
            // 收尾只清本例程开的野怪场，等真实结算。
            try
            {
                if (MayAutoEscapeRoutineBattle(out _) && !await RoutineEscapeOrSkip(name))
                    SetStatus(name + "：未收到脱战结算");
            }
            catch { }
            if (await recovery.RestoreAsync() is { } warning) SetStatus(name + "：" + warning);
            if (routineIdentity == (routineBattle.MyUin, routineBattle.Room))
                await RestoreRoutineFallbackSceneAsync(name, routineBattle, routineTicket, fallbackReturnScene);
            _routineBusy = false;
        }
    }

    /// <summary>
    /// 压防控支持的三只：诺格佩勒(2962) / 圣湮伊莱娜(2810) / 钧霆奥德诺(3220)。
    /// 换形态/改 id 也能认：只要带着招牌技能 0x0A7A / 0x0981 / 0x0D37 就算。
    /// </summary>
    private static bool SupportsFangKong(IReadOnlyList<TeamPet>? team)
    {
        if (team is null) return false;
        foreach (var p in team)
        {
            if (p.Species is 2962 or 2810 or 3220 or 1654) return true;
            foreach (var k in p.Skills)
                if (k.Id is 0x0A7A or 0x0981 or 0x0D37) return true;
        }
        return false;
    }

    /// <summary>读某只某技能还剩多少 PP（来自 0xB0003 ack 的权威值）；读不到返回 -1。</summary>
    private static int RemainingPp(CombatModel model, int slot, ushort skillId)
    {
        var sp = model.MySpirits.FirstOrDefault(s => s.Index == slot) ?? model.MyActive;
        if (sp is null) return -1;
        for (int i = 0; i < 4 && i < sp.SkillIds.Length; i++)
            if (sp.SkillIds[i] == skillId) return sp.KnownPpAt(i) is byte pp ? pp : -1;
        return -1;
    }

    /// <summary>开一场（rounds=0 表示只开战不动作）。</summary>
    private async Task BattleOnce(uint rival, ushort skill, int slot, int rounds, int throttleAttempt = 0)
    {
        const uint S = 1297630810;
        var battle = _battle ?? throw new InvalidOperationException("游戏连接已变化，已停止开战");
        var startBody = new byte[9] { 2, (byte)(rival >> 24), (byte)(rival >> 16), (byte)(rival >> 8), (byte)rival, 0, 0, 0, 0 };
        long replyBefore = battle.LastStartReplyAt;
        bool started = battle.InjectRoutine(0x0B0001, startBody, 0);
        LogB($"start rival=0x{rival:X} sent={started} inBattle={battle.InBattle} scene={battle.Scene}");
        if (!started)
        {
            string reason = battle.InBattle ? "当前对局尚未结束" :
                battle.NativeOpeningPending ? "匹配或开战仍待确认，请先确认已退出匹配" :
                !battle.SceneReady ? "场景尚未就绪" :
                !battle.CanInject ? "游戏连接尚未就绪" : "开战请求未能发送，请导出诊断";
            throw new InvalidOperationException(reason);
        }
        // 但回包可能是 0x3D（服务端还在对局里），要等"回包到了"而不是干等 2.5s。
        // 成功回包先记 LastStartReplyAt，再建战斗快照；code=0 时继续等 InBattle，不能抢先判失败。
        for (int i = 0; i < 250 && ReferenceEquals(battle, _battle) && !battle.InBattle &&
            (battle.LastStartReplyAt == replyBefore || battle.LastStartCode == 0); i++)
            await Task.Delay(10);
        if (!ReferenceEquals(battle, _battle)) throw new InvalidOperationException("游戏连接已变化，已停止开战");
        if (!battle.InBattle)
        {
            if (battle.LastStartReplyAt == replyBefore)
            {
                LogB($"start: no reply scene={battle.Scene} rival=0x{rival:X}");
                throw new TimeoutException("开战请求已发出，但没有收到回包；等待游戏确认当前对局后再试");
            }
            LogB($"start: no battle code=0x{battle.LastStartCode:X} msg={battle.LastStartMessage}");
            if (battle.LastStartCode == 0)
                throw new InvalidOperationException("收到开战回包，但未能确认战斗状态，已停止");
            // 服务端限流（战斗频繁）：只在我们自己的例程里退避重试，普通对局不碰。
            if (RoutineThrottle.IsBusyMessage(battle.LastStartMessage) && throttleAttempt < 2)
            {
                var wait = RoutineThrottle.DelayFor(throttleAttempt, battle.LastStartMessage);
                SetStatus($"例程：服务端提示操作频繁，等 {wait / 1000} 秒再开");
                LogB($"throttle wait={wait}ms attempt={throttleAttempt + 1}");
                await Task.Delay(wait);
                if (!ReferenceEquals(battle, _battle)) throw new InvalidOperationException("游戏连接已变化，已停止开战");
                await BattleOnce(rival, skill, slot, rounds, throttleAttempt + 1);
            }
            return;
        }

        long readyBefore = battle.ReadyAcks;
        bool ready = battle.InjectRoutine(0x0B0002, new byte[4], S);
        LogB($"ready sent={ready}");
        // 固定等 150ms 会错过动作窗口（压防控技能能等，换宠/逃跑等不了）。
        for (int i = 0; i < 30 && ReferenceEquals(battle, _battle) && battle.ReadyAcks == readyBefore && battle.InBattle; i++)
            await Task.Delay(10);
    }

    private static string RoutineStartRefusal(BattleWatcher battle) =>
        battle.LastStartMessage.Length > 0
            ? $"开战被拒绝（0x{battle.LastStartCode:X}）：{battle.LastStartMessage}"
            : BattleRecovery.Hint(battle.LastStartCode);

    /// <summary>当前战斗里：换宠（如需）→ 技能×N（等 ack）→ 逃跑（重发到脱战）。</summary>
    private async Task<bool> ActStage(int slot, ushort skill, int rounds)
    {
        const uint S = 1297630810;
        var b = _battle!;
        long startedAt = b.BattleStartedAt;
        int curSlot = b.Model.MyActive?.Index ?? 1;
        if (curSlot != slot)
        {
            await SendActionOnce(new byte[6] { 2, (byte)curSlot, 0, 0, 0, (byte)slot }, S);
            long deadline = Environment.TickCount64 + BattleRecovery.ActionWaitMs;
            while (rounds > 0 && ReferenceEquals(b, _battle) && b.BattleStartedAt == startedAt && b.InBattle
                && b.Model.MyActive?.Index != slot && Environment.TickCount64 < deadline)
                await Task.Delay(15);
        }

        int done = 0;
        for (int round = 0; round < rounds && ReferenceEquals(b, _battle) && b.BattleStartedAt == startedAt
            && b.Model.MyActive?.Index == slot; round++)
        {
            var act = new byte[6] { 1, (byte)slot, (byte)(skill >> 24), (byte)(skill >> 16), (byte)(skill >> 8), (byte)skill };
            if (!await SendActionOnce(act, S)) break;
            done++;
            // 例程自己开的野怪场：发了动作 4 秒一条回包都没有 = 卡战斗，直接走脱战。
            // 玩家的天梯/自由/系别不会走到这里（闸门在 RoutineEscapeIfSilent 里）。
            if (await RoutineEscapeIfSilent("例程")) break;
        }
        LogB($"skills {done}/{rounds} acks={b.ActionAcks} last={b.LastActionCode}");

        for (int i = 0; i < 5 && ReferenceEquals(b, _battle) && b.BattleStartedAt == startedAt
            && b.InBattle && RoutineAutoEscape.MayEscape(b.CurrentBattleByRoutine, b.CurrentCombatType); i++)
        {
            int active = b.Model.MyActive?.Index ?? slot;
            await SendActionOnce(new byte[6] { 4, (byte)active, 0, 0, 0, 0 }, S);
            for (int w = 0; w < 8 && b.InBattle && b.BattleStartedAt == startedAt; w++) await Task.Delay(60);
        }
        return done == rounds && startedAt != 0 && b.SettledRoutineBattle == startedAt;
    }

    /// <summary>游戏区屏幕矩形（弹窗居中用）。</summary>
    private Rectangle GameArea
    {
        get
        {
            try { return _flash is null ? Bounds : _flash.RectangleToScreen(_flash.ClientRectangle); }
            catch { return Bounds; }
        }
    }

    /// <summary>例程前置检查没过：一帧都不发，只写日志 + 状态栏 + 游戏区居中弹窗。</summary>
    private void RefuseRoutine(string name, string reason)
    {
        LogB($"{name} refused: {reason}");
        SetStatus($"{name}：{reason}");
        try { GameDialog.Show(this, GameArea, reason, "天机 · " + name); } catch { }
    }

    /// <summary>
    /// 结果弹窗：居中到**游戏区**（不是窗口/屏幕中心）。MessageBox 会居中到窗口或屏幕，
    /// 压到下面面板上，所以统一走 GameDialog（同一个方法 RefuseRoutine 也在用）。
    /// </summary>
    private void ShowDonePopup(string title, string text, bool ok)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated || SnapshotMode) return;
            BeginInvoke(new Action(() =>
            {
                try { GameDialog.Show(this, GameArea, text, title); }
                catch { }
            }));
        }
        catch { }
    }

    private static void LogB(string line)
    {
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tianji_battle.log"), DateTime.Now.ToString("HH:mm:ss.fff ") + line + Environment.NewLine); } catch { }
    }
}
