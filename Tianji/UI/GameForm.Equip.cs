using Tianji.Core.Combat;
using Tianji.Core.Pet;

namespace Tianji.UI;

/// <summary>
/// 宠物助手 → 阵容操作 → 装备管理。协议 / 流程见 Core/Pet/EquipManager.cs。
/// 和阵容管理共用一把「忙」锁（_teamCts），战斗中一律不做。
/// </summary>
public sealed partial class GameForm
{
    private EquipForm? _equipForm;

    private void OpenEquipManager()
    {
        if (_equipForm is null || _equipForm.IsDisposed)
        {
            _equipForm = new EquipForm();
            _equipForm.WearRequested += (idx, wish) => _ = RunEquipAsync("立即穿戴", async (r, bag, ct) =>
            {
                if (idx < 0 || idx >= bag.Count) return "目标宠物不在背包里了，请重新选择";
                var t = bag[idx];
                if (t.CatchTime == 0) return "没读到这只宠物的捕获时间，请先点「刷新背包」";
                return await r.WearBestAsync(t.Slot - 1, t.Species, t.CatchTime, wish,
                    bag.Select(p => (p.Species, p.CatchTime)).ToList(), ct);
            });
            _equipForm.BagOffRequested += () => _ = RunEquipAsync("背包全卸", (r, bag, ct) =>
                r.TakeOffAllAsync(bag.Select(p => (p.Species, p.CatchTime)).ToList(), fromBag: true, ct));
            _equipForm.StorageOffRequested += () => _ = RunEquipAsync("仓库全卸", (r, bag, ct) =>
                r.TakeOffAllAsync(bag.Select(p => (p.Species, p.CatchTime)).ToList(), fromBag: false, ct));
        }
        RefreshEquipPets();
        if (!_equipForm.Visible) _equipForm.Show(this);
        _equipForm.Activate();
    }

    private List<TeamPet> EquipBag() =>
        _battle?.TeamPetsSnapshot().OrderBy(t => t.Slot).ToList() ?? new List<TeamPet>();

    /// <summary>
    /// 背包宠物 + 物攻 / 魔攻倾向：种族魔攻 &gt; 种族物攻 = 魔攻宠（spirits.json stats）。
    /// 查不到种族值的按物攻。
    /// </summary>
    private void RefreshEquipPets() => _equipForm?.SetPets(EquipBag().Select(t =>
    {
        var st = _battle?.Catalog?.Spirit((uint)t.Species)?.Stats;
        return (PetName(t.Species), st is { } s && s.Ma > s.Atk);
    }).ToList());

    private async Task RunEquipAsync(string what, Func<EquipRunner, List<TeamPet>, CancellationToken, Task<string>> body)
    {
        var b = _battle;
        var form = _equipForm;
        void Say(string s)
        {
            if (_windowRefreshStopped || IsDisposed || Disposing || _loginMode) return;
            SetStatus("装备管理：" + s);
            if (form is { IsDisposed: false, Disposing: false }) form.SetStatus(s);
        }
        if (_customRoutineOwnsMute) { Say("请等自定义例程结束后再操作"); return; }
        if (b is null) { Say("尚未连接游戏"); return; }
        if (b.InBattle) { Say(TeamCarryRunner.InBattleText); return; }
        using var operation = TryBeginTeamOperation();
        if (operation is null) { Say("上一个操作还没结束"); return; }
        var view = CaptureTeamView(b);
        bool Current() => operation.IsCurrent && IsCurrentTeamView(b, view);
        try
        {
            if (form is { IsDisposed: false, Disposing: false }) form.SetBusy(true);
            _petAssistant.SetTeamBusy(true);
            if (!Current()) return;
            var runner = new EquipRunner(new BattleTeamLink(b), m => Trace(m));
            var msg = await body(runner, EquipBag(), operation.Token);
            if (Current()) Say(msg);
            Trace($"equip {what}: {msg}");
        }
        catch (OperationCanceledException) { if (Current()) Say(what + "已取消"); }
        catch (Exception ex) { if (Current()) Say($"{what}失败（{ex.Message}）"); }
        finally
        {
            try { if (form is { IsDisposed: false, Disposing: false }) form.SetBusy(false); }
            finally { if (!IsDisposed && !Disposing) _petAssistant.SetTeamBusy(false); }
        }
    }
}
