using Tianji.Core.Combat;
using Tianji.Core.Diag;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private IReadOnlyList<EmergencyPet> EmergencyPets()
    {
        var b = _battle;
        return b is null ? Array.Empty<EmergencyPet>() : EmergencyPets(b.Snapshot?.State ?? b.Model.State, b.Catalog);
    }

    private static IReadOnlyList<EmergencyPet> EmergencyPets(BattleState state, CombatCatalog? cat) =>
        state.MySpirits.Select(s => new EmergencyPet(
            s.Index,
            cat?.Spirit(s.Id)?.Name ?? s.Id.ToString(),
            s.SkillIds.Select(id => new EmergencySkill(id, cat?.Skill(id)?.Name ?? "")).ToList())).ToList();

    /// <summary>
    /// 应急操作：人工在战斗里补一帧换宠/技能（救卡模）。
    /// 这是「战斗中不能发封包」的**唯一例外**（用户手工兜底），所以走 InjectRaw 而不是 InjectRoutine，
    /// 不要把它抄成例程。见 AGENTS.md。
    /// </summary>
    private void EmergencySkillNow(int idx, ushort skill) => EmergencySkillNow(idx, (ushort?)skill);

    private void EmergencySkillNow(int idx, ushort? skill)
    {
        var b = _battle;
        var snapshot = b?.Snapshot;
        long request = BeginEmergencyUiRequest(skill is null ? "swap" : "skill", idx, skill, snapshot);
        if (b is null || !b.InBattle) { SetEmergencyFeedback("应急操作：当前不在战斗", request); return; }
        if (skill is not { } skillId)
        {
            RequestEmergencySwap(b, idx, request);
            return;
        }
        if (snapshot is null || !ReferenceEquals(b, _battle) || Replaying || _routineBusy)
        { SetEmergencyFeedback("应急操作：当前无法应急出招", request); return; }
        int generation = snapshot.BroadcastGeneration;
        try
        {
            // 不再走「点游戏按钮」那条会报「游戏已关闭选招」的路径。
            SetEmergencyFeedback("应急操作：正在提交所选技能", request);
            string result = b.SendEmergencySkill(idx, skillId, snapshot, request);
            if (ReferenceEquals(b, _battle) && generation == b.Snapshot?.BroadcastGeneration)
                SetEmergencyFeedback("应急操作：" + result, request);
        }
        catch (Exception ex)
        {
            ClientDiagnostics.RecordException(ex, "emergency_skill", fatal: false);
            if (ReferenceEquals(b, _battle) && generation == b.Snapshot?.BroadcastGeneration)
                SetEmergencyFeedback("应急操作：提交失败，请查看诊断记录", request);
        }
    }

    private void ShowEmergencyPanel(string reason)
    {
        if (IsDisposed) return;
        SetStatus("应急操作：检测到 " + reason + "，已弹出应急面板");
        long now = Environment.TickCount64;
        if (now - _emergencyPopupAt < 8000) return;
        _emergencyPopupAt = now;
        // 在游戏区旁打开应急面板，保持当前标签页。
        ShowEmergencyPopup(reason);
    }

    /// <summary>
    /// 应急操作：仅本地尚未建立对局时人工强进；已有对局不得反复重开，不要抄进例程。
    /// </summary>
    private void ForceEnterMatch()
    {
        long request = BeginEmergencyUiRequest("force_enter");
        var b = _battle;
        if (b is null) { SetEmergencyFeedback("应急操作：连接尚未准备好", request); return; }
        if (b.InBattle)
        {
            SetEmergencyFeedback("应急操作：当前对局已建立，请使用出招或换宠，不要重复开战", request);
            return;
        }
        if (!CanEmergencyForceEnter()) { SetEmergencyFeedback("应急操作：当前无法强进对局", request); return; }
        long now = Environment.TickCount64;
        if (now < _nextEmergencyEnterAt)
        {
            SetEmergencyFeedback("应急操作：强进请求刚提交，请等待回执", request);
            return;
        }
        _nextEmergencyEnterAt = now + 1500;
        uint rival = b.Model.RivalUin != 0 ? b.Model.RivalUin : EnergySuppressPlan.Rival;
        byte type = b.Model.RivalUin != 0 ? (byte)1 : (byte)2;
        var body = new byte[9]
        {
            type,
            (byte)(rival >> 24), (byte)(rival >> 16), (byte)(rival >> 8), (byte)rival,
            0, 0, 0, 0
        };
        bool ok = b.InjectRaw(0x0B0001, body, 0,"manual_force_enter");
        LogB($"emergency force-enter type={type} rival=0x{rival:X} sent={ok}");
        SetEmergencyFeedback(ok ? "应急操作：强进请求已发送，等待回执" : "应急操作：强进请求发送失败", request);
    }
}
