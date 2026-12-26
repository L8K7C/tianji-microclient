using System.Drawing;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Sniff;

namespace Tianji.UI;

/// <summary>
/// 应急操作快捷入口。
/// 玩家战斗中显示「应急」打开人工兜底面板；清圈入口由左上工具栏独立提供。
/// </summary>
public sealed partial class GameForm
{
    private Button? _emergencyBtn;
    private EmergencyPopup? _emergencyPopup;
    private long _nextEmergencySwapAt;
    private long _nextEmergencyEnterAt;
    private long _emergencyUiRequest;
    private int _emergencyPopupGeneration = int.MinValue;
    private bool _emergencyPopupWasInBattle;
    private string? _emergencyStatusText;
    private long _emergencyStatusUntil;
    private int _emergencyStatusGeneration;
    private uint _emergencyStatusRound;
    private sealed record ReservedAction(BattleWatcher Owner, int Battle, uint AfterRound, int Index, ushort Skill, string Name,
        int SwapIndex = 0, uint TargetSpecies = 0)
    {
        public bool ReportedClosedBar { get; set; }
    }
    private ReservedAction? _reservedAction;
    private bool _clickingGameButton;

    private void ReserveEmergencySkill(int index, ushort skill)
    {
        var battle = _battle;
        if (!CanOpenCombatEmergency() || battle is null ||
            battle.ReadEmergencyActionWindow(index, skill) is not { } window)
        {
            FinishReservation("只能预约当前存活出战宠物的技能");
            return;
        }
        _reservedAction = null;
        if (_flash?.SupportsReservedSkill() != true)
        {
            FinishReservation("当前游戏画面不支持预约执行");
            return;
        }
        uint afterRound = window.Ready ? window.Round + 1 : window.Round;
        string name = battle.Catalog?.Skill(skill)?.Name ?? $"#{skill}";
        _reservedAction = new(battle, window.Battle, afterRound, index, skill, name);
        SetEmergencyFeedback($"应急操作：已预约第 {afterRound + 1} 回合【{name}】");
    }

    private void ReserveEmergencySwap(int active, int target)
    {
        var battle = _battle;
        if (!CanOpenCombatEmergency() || battle is null ||
            battle.ReadEmergencyActionWindow(active, 0, target) is not { } window)
        {
            FinishReservation("只能预约换上仍然存活的后排宠物");
            return;
        }
        _reservedAction = null;
        if (_flash?.SupportsReservedSwap() != true)
        {
            FinishReservation("当前游戏画面不支持预约换宠");
            return;
        }
        // 开场动画也属于第 1 回合，此时预约换宠最早在第 2 回合执行。
        uint afterRound = window.Ready || window.Round == 0 ? window.Round + 1 : window.Round;
        string name = $"换上 {target} 号 · {battle.Catalog?.Spirit(window.TargetSpecies)?.Name ?? window.TargetSpecies.ToString()}";
        _reservedAction = new(battle, window.Battle, afterRound, active, 0, name, SwapIndex: target, TargetSpecies: window.TargetSpecies);
        SetEmergencyFeedback($"应急操作：已预约第 {afterRound + 1} 回合【{name}】");
    }

    private void FinishReservation(string message)
    {
        _reservedAction = null;
        _emergencyPopup?.ResetReservation();
        SetEmergencyFeedback("应急操作：" + message);
    }

    // 首回合可能尚未收到选招就绪通知。手动点击只在这一刻尝试游戏按钮一次。
    private bool TryOpeningSkillNow(BattleWatcher battle, BattleSnapshot snapshot, int index, ushort skill, long request)
    {
        if (battle.ReadEmergencyActionWindow(index, skill) is not { Round: 0 } window) return false;
        if (ClientDiagnostics.Enabled)
            ClientDiagnostics.Record("emergency_opening_click", new { request, window.Battle, window.Round,
                window.Ready, window.Allowed, window.ActionChosen, skill, clickInProgress = _clickingGameButton });
        if (window.Battle != snapshot.BroadcastGeneration)
        {
            SetEmergencyFeedback("应急操作：对局已变化，这次点选未提交。", request);
            return true;
        }
        if (_clickingGameButton)
        {
            SetEmergencyFeedback("应急操作：正在处理上一次点选，请等这次结果。", request);
            return true;
        }
        if (!window.Allowed)
        {
            SetEmergencyFeedback("应急操作：本回合还不能出招，这次点选未提交。", request);
            return true;
        }
        if (window.Ready) return false; // 交给普通应急入口核对已选行动及换宠后的出招资格。
        if (window.ActionChosen)
        {
            SetEmergencyFeedback("应急操作：本回合已选过行动，等待游戏结算。", request);
            return true;
        }
        _clickingGameButton = true;
        try
        {
            var outcome = _flash?.Ready == true
                ? _flash.ClickReservedAction(window.Mine, window.Rival, 1, index, skill, 0, 0)
                : ReservedSkillResult.Waiting;
            if (ClientDiagnostics.Enabled)
                ClientDiagnostics.Record("emergency_opening_button", new { request, result = outcome.ToString() });
            if (!ReferenceEquals(_battle, battle) || battle.Snapshot is not { } current ||
                current.BroadcastGeneration != window.Battle || current.State.Round != window.Round) return true;
            string name = battle.Catalog?.Skill(skill)?.Name ?? $"#{skill}";
            string message = outcome switch
            {
                ReservedSkillResult.Clicked => $"已点选【{name}】，等待游戏结算。",
                ReservedSkillResult.ActionChosen => "本回合已选过行动，等待游戏结算。",
                ReservedSkillResult.SelectionBarClosed => "游戏已关闭选招，这次点选未提交。",
                ReservedSkillResult.Waiting => "游戏技能栏还没开放，请在可以选招时再点。",
                _ => "当前无法点选这个技能，这次点选未提交。"
            };
            SetEmergencyFeedback("应急操作：" + message, request);
        }
        finally { _clickingGameButton = false; }
        return true;
    }

    private void CheckReservation()
    {
        if (_reservedAction is not { } pending || _clickingGameButton) return;
        if (!ReferenceEquals(pending.Owner, _battle) || !CanOpenCombatEmergency() ||
            pending.Owner.ReadEmergencyActionWindow(pending.Index, pending.Skill, pending.SwapIndex) is not { } window ||
            window.Battle != pending.Battle || window.TargetSpecies != pending.TargetSpecies)
        {
            FinishReservation("预约已取消，对局或所选宠物已变化");
            return;
        }
        if (window.Round > pending.AfterRound)
        {
            FinishReservation("预约的回合已结束");
            return;
        }
        if (window.Round < pending.AfterRound) return;
        if (window.ActionChosen) { FinishReservation("本回合已选行动，预约已取消"); return; }
        if (!window.Ready) return;
        if (!window.Allowed)
        {
            if (pending.SwapIndex != 0) FinishReservation("本回合不能换宠，预约已取消");
            return;
        }

        _clickingGameButton = true;
        try
        {
            var outcome = _flash?.ClickReservedAction(window.Mine, window.Rival, pending.AfterRound + 1,
                pending.Index, pending.Skill, pending.SwapIndex, pending.TargetSpecies);
            if (!ReferenceEquals(_reservedAction, pending) || outcome == ReservedSkillResult.Waiting) return;
            if (outcome == ReservedSkillResult.SelectionBarClosed)
            {
                if (!pending.ReportedClosedBar)
                {
                    pending.ReportedClosedBar = true;
                    SetEmergencyFeedback("应急操作：游戏已关闭选招，本回合重开时会补点");
                }
                return;
            }
            if (outcome == ReservedSkillResult.ActionChosen)
            {
                FinishReservation("本回合已选过行动，等待游戏结算");
                return;
            }
            FinishReservation(outcome == ReservedSkillResult.Clicked
                ? $"已点选【{pending.Name}】" : $"【{pending.Name}】当前不可用，本次点选已取消");
        }
        finally { _clickingGameButton = false; }
    }

    private void TrackEmergencyStatus(string text)
    {
        _emergencyStatusText = text.StartsWith("应急操作：", StringComparison.Ordinal)
            || text.StartsWith("应急换宠：", StringComparison.Ordinal) ? text : null;
        if (_emergencyStatusText is null) return;
        _emergencyStatusUntil = Environment.TickCount64 + 8000;
        _emergencyStatusGeneration = _battle?.Snapshot?.BroadcastGeneration ?? int.MinValue;
        _emergencyStatusRound = _battle?.Snapshot?.State.Round ?? 0;
    }

    private void ExpireEmergencyStatus(BattleSnapshot? snapshot = null)
    {
        if (_emergencyStatusText is null || _status != _emergencyStatusText) return;
        bool progressed = snapshot is not null && (snapshot.BroadcastGeneration != _emergencyStatusGeneration
            || snapshot.State.Round > _emergencyStatusRound || snapshot.State.Finished != 0);
        if (!progressed && Environment.TickCount64 < _emergencyStatusUntil) return;
        // 只收起本条临时提示，不取消请求、不重发动作，也不清除后来出现的其他提示。
        _emergencyStatusText = null;
        SetStatus("");
    }
    private bool CanOpenCombatEmergency() => _battle is { InBattle: true } b && !_routineBusy && !b.CurrentBattleByRoutine && !Replaying;

    /// <summary>1秒一拍：仅在符合原人工兜底条件时显示战斗应急。</summary>
    private void UpdateEmergencyButton()
    {
        ExpireEmergencyStatus();
        if (_chrome is null || _chromeOnly || IsDisposed) return;
        CheckReservation();
        bool want = CanOpenCombatEmergency();
        if (_emergencyBtn is null)
        {
            if (!want) return;
            _emergencyBtn = new Button
            {
                Text = "应急", FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                BackColor = Color.FromArgb(0xC8, 0x5A, 0x00), ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold), TabStop = false,
            };
            _emergencyBtn.FlatAppearance.BorderSize = 0;
            _emergencyBtn.Click += (_, _) => ShowEmergencyPopup(null);
            ClientToolTips.Attach(new ToolTip()).SetToolTip(_emergencyBtn, "应急操作：补出招、换宠、强进对局");
            _chrome.Controls.Add(_emergencyBtn);
        }
        if (want)
        {
            var ga = S(TjLayout.GameArea);
            int w = (int)Math.Round(52 * _ui), h = (int)Math.Round(26 * _ui), pad = (int)Math.Round(8 * _ui);
            _emergencyBtn.SetBounds(ga.Left + pad, ga.Bottom - h - pad, w, h);
            _emergencyBtn.Visible = true;
            _emergencyBtn.BringToFront();
        }
        else if (_emergencyBtn.Visible)
        {
            _emergencyBtn.Visible = false;
            if (_emergencyPopup is { Visible: true } p && !(_battle?.InBattle ?? false)) p.Hide();   // 战斗结束顺手收起
        }
    }

    private void ShowEmergencyPopup(string? reason)
    {
        if (IsDisposed) return;
        _emergencyPopup ??= new EmergencyPopup(
            EmergencyPopupData,
            EmergencySkillNow,
            index => EmergencySkillNow(index, null),
            ForceEnterMatch,
            ReserveEmergencySkill, ReserveEmergencySwap, () => FinishReservation("已取消预约"));
        Point anchor;
        if (_emergencyBtn is { Visible: true } btn) anchor = btn.PointToScreen(Point.Empty);
        else { var ga = GameArea; anchor = new Point(ga.Left + 8, ga.Bottom - 8); }
        _emergencyPopupGeneration = _battle?.Snapshot?.BroadcastGeneration ?? int.MinValue;
        _emergencyPopupWasInBattle = _battle?.InBattle == true;
        _emergencyPopup.SetMatchState(_emergencyPopupWasInBattle, CanEmergencyForceEnter());
        _emergencyPopup.RefreshLiveData(resetSelection: true);
        _emergencyPopup.ShowAt(anchor, this, reason);
        if (_reservedAction is { } pending)
            _emergencyPopup.SetFeedback($"已预约第 {pending.AfterRound + 1} 回合【{pending.Name}】");
        else _emergencyPopup.ResetReservation();
    }

    private void ClearMiniLoadingCircle()
    {
        string message = _flash is not { Ready: true } ? "游戏画面尚未就绪。"
            : _flash.TryClearMiniLoading() ? "已执行清除本地加载圈，正在等待的请求仍由游戏处理。"
            : "当前游戏资源暂不支持清圈，请更新客户端后重试。";
        SetStatus(message);
        _emergencyPopup?.SetFeedback(message);
    }

    private void RefreshEmergencyPopup(BattleSnapshot snapshot)
    {
        ExpireEmergencyStatus(snapshot);
        CheckReservation();
        if (_emergencyPopup is not { Visible: true, IsDisposed: false } popup) return;
        // 卡匹配时本来就在战斗外，保留人工强进入口；只在已有对局结束后收起。
        if (_emergencyPopupWasInBattle && !snapshot.InBattle) { popup.Hide(); _emergencyPopupWasInBattle = false; return; }
        _emergencyPopupWasInBattle = snapshot.InBattle;
        bool changedBattle = _emergencyPopupGeneration != snapshot.BroadcastGeneration;
        _emergencyPopupGeneration = snapshot.BroadcastGeneration;
        popup.SetMatchState(snapshot.InBattle, CanEmergencyForceEnter());
        popup.RefreshLiveData(resetSelection: changedBattle);
    }

    private bool CanEmergencyForceEnter() => _battle is { InBattle: false, CanInject: true } battle
        && !_routineBusy && !battle.RoutineBattleLease && !Replaying && !battle.ReplayActive;

    private long BeginEmergencyUiRequest(string action, int index = 0, ushort? skill = null, BattleSnapshot? snapshot = null)
    {
        long request = Interlocked.Increment(ref _emergencyUiRequest);
        if (ClientDiagnostics.Enabled)
        {
            snapshot ??= _battle?.Snapshot;
            // 点击路径只记已缓存的信息。Flash 事件独立由慢回放诊断采样。
            ClientDiagnostics.Record("emergency_ui", new
            {
                action, request, index, skill, generation = snapshot?.BroadcastGeneration,
                round = snapshot?.State.Round, active = snapshot?.State.MyActiveIndex,
                inBattle = _battle?.InBattle == true,
                replay = Replaying, routine = _routineBusy,
                playbackBridge = _playbackMovie is { PlaybackEnabled: true },
            });
        }
        return request;
    }

    private void SetEmergencyFeedback(string text, long request = 0)
    {
        if (IsDisposed || request != 0 && request != Volatile.Read(ref _emergencyUiRequest)) return;
        SetStatus(text);
        if (_emergencyPopup is { IsDisposed: false } popup) popup.SetFeedback(text);
        if (ClientDiagnostics.Enabled)
            ClientDiagnostics.Record("emergency_ui_result", new { request, text });
    }

    private (IReadOnlyList<EmergencyPet>, int, IReadOnlySet<int>, bool) EmergencyPopupData()
    {
        var b = _battle;
        if (b?.Snapshot is not { } snapshot) return (Array.Empty<EmergencyPet>(), 0, new HashSet<int>(), false);
        var state = snapshot.State;
        var dead = state.MySpirits.Where(s => s.Died || s.Hp == 0).Select(s => s.Index).ToHashSet();
        return (EmergencyPets(state, b.Catalog), state.MyActiveIndex, dead, CanEmergencySwap(b, snapshot));
    }

    private bool CanEmergencySwap(BattleWatcher battle, BattleSnapshot snapshot) =>
        battle.InBattle && snapshot.InBattle && battle.CanInject && !_routineBusy &&
        !battle.CurrentBattleByRoutine && !battle.RoutineBattleLease && !Replaying && !battle.ReplayActive &&
        snapshot.State.MyActiveIndex is >= 1 and <= 6 && snapshot.State.Bar.CanChangeSpirit;

    private void RequestEmergencySwap(BattleWatcher battle, int index, long request = 0)
    {
        if (battle.Snapshot is not { } snapshot || !CanEmergencySwap(battle, snapshot))
        {
            SetEmergencyFeedback("应急换宠：当前无法换宠", request);
            return;
        }

        var state = snapshot.State;
        if (index == state.MyActiveIndex || index is < 1 or > 6 ||
            BattleState.Find(state.MySpirits, index) is not { Id: > 0, Hp: > 0, Died: false })
        {
            SetEmergencyFeedback("应急换宠：请选择存活的后排宠物", request);
            return;
        }

        long now = Environment.TickCount64;
        if (now < _nextEmergencySwapAt)
        {
            SetEmergencyFeedback("应急换宠：请求刚提交，请等待游戏确认", request);
            return;
        }
        _nextEmergencySwapAt = now + 700;
        if (_reservedAction is not null) FinishReservation("已选换宠，预约已取消");
        SetEmergencyFeedback("应急换宠：" + battle.SendEmergencySwap(index, request), request);
    }
}
