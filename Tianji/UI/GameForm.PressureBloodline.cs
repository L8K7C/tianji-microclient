using Tianji.Core.Combat;
using Tianji.Core.Pet;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private sealed class PressureBloodlineScope : IDisposable
    {
        private readonly GameForm _host;
        private readonly CustomPveBattle _fight;
        private readonly TeamPet _pet;
        private readonly uint _account;
        private readonly ushort _scene;
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private readonly PressureBloodlinePause _pause = new();
        private BloodGiftReadStatus _lastReadStatus = BloodGiftReadStatus.Success;
        private bool _readRetryUsed;
        private bool _credentialsUnavailable;

        public PressureBloodlineScope(GameForm host, CustomPveBattle fight, TeamPet pet)
        {
            _host = host; _fight = fight; _pet = pet;
            _account = fight.Watcher.MyUin; _scene = fight.Watcher.Scene;
            // 不缓存旧CGI凭证；每次查询/换装按同一账号读取最新的已成功官方续签。
        }

        private bool StillTarget() => _account != 0 && _pet.CatchTime != 0 &&
            _fight.Connected && _fight.CanManageBag && !_host.Replaying &&
            _fight.Watcher.MyUin == _account && _fight.Watcher.Scene == _scene &&
            _host.CustomPlanTeam().Any(p => p.Slot == _pet.Slot && SamePressurePet(p, _pet));

        private async Task<bool> RefreshTargetAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!StillTarget()) return false;
            await _fight.ReadPressureBagPetAsync(_pet);
            return StillTarget();
        }

        private async Task<uint?> ReadAsync(CancellationToken ct)
        {
            if (!await RefreshTargetAsync(ct)) { _lastReadStatus = BloodGiftReadStatus.InvalidTarget; return null; }
            var client = _host.SpiritClient(expectedUin: _account, http: _http);
            _credentialsUnavailable = client is null;
            if (client is null) { _lastReadStatus = BloodGiftReadStatus.RequestFailed; return null; }
            var result = await client.ReadEquippedBloodGiftAsync(_account, _pet.Slot, StillTarget, ct);
            _lastReadStatus = result.Status;
            if (result.Index.HasValue || result.Status == BloodGiftReadStatus.InvalidTarget || _readRetryUsed || !StillTarget())
                return result.Index;

            // 只读失败后，只有凭证确实更新才重查一次；不重发卸下/恢复，不把失败当没装备。
            var refreshed = _host.SpiritClient(expectedUin: _account, http: _http);
            if (refreshed is null || client.UsesSameCredentialsAs(refreshed)) return null;
            if (!await RefreshTargetAsync(ct)) { _lastReadStatus = BloodGiftReadStatus.InvalidTarget; return null; }
            _readRetryUsed = true;
            result = await refreshed.ReadEquippedBloodGiftAsync(_account, _pet.Slot, StillTarget, ct);
            _lastReadStatus = result.Status;
            return result.Index;
        }

        private async Task<bool> ChangeAsync(uint expected, uint desired, CancellationToken ct)
        {
            if (!await RefreshTargetAsync(ct)) return false;
            var client = _host.SpiritClient(expectedUin: _account, http: _http);
            return client is not null &&
                await client.ChangeBloodGiftAsync(_account, _pet.Slot, desired, StillTarget, ct, expectedIndex: expected);
        }

        public async Task PauseAsync(CancellationToken ct)
        {
            _host.SetStatus("自定义压血 · 正在确认目标血脉装备状态…");
            if (!await _pause.PauseAsync(ReadAsync, ChangeAsync, ct))
                throw new InvalidOperationException(_pause.OriginalIndex is null ? _credentialsUnavailable
                    ? "当前游戏登录凭证不可用，请重新扫码登录后再试；未卸下血脉，也未开战"
                    : _lastReadStatus switch
                {
                    BloodGiftReadStatus.InvalidTarget => "账号、场景或目标宠物已变化，未采用血脉读数、未修改血脉，也未开战",
                    BloodGiftReadStatus.LoginRequired => "血脉查询的游戏登录验证未通过，请重新扫码登录后再试；未卸下血脉，也未开战",
                    _ => "未能读取血脉装备信息，可能是登录会话失效或查询失败；请重新扫码登录后再试。未把查询失败当作没带血脉，也未开战"
                } : "未能确认目标血脉已临时卸下，未继续开战；将按实际状态核对恢复");
            if (_pause.OriginalIndex == PressureBloodlinePause.Unequipped)
                _host.SetStatus("自定义压血 · 已确认目标未装备血脉，直接继续压血");
            LogB($"custom pressure blood pause species={_pet.Species} slot={_pet.Slot} original={_pause.OriginalIndex} changed={_pause.NeedsRestore}");
        }

        public async Task<string?> RestoreAsync()
        {
            if (!_pause.NeedsRestore) return null;
            try
            {
                if (!_host.IsDisposed && !_host.Disposing)
                    _host.SetStatus("自定义压血 · 正在恢复目标原血脉…");
                if (await _pause.RestoreAsync(ReadAsync, ChangeAsync))
                {
                    LogB($"custom pressure blood restored species={_pet.Species} slot={_pet.Slot} original={_pause.OriginalIndex}");
                    return null;
                }
            }
            catch { /* 仍须归位；不记录可能带URL／凭证的HTTP异常。 */ }
            LogB($"custom pressure blood restore UNCONFIRMED species={_pet.Species} slot={_pet.Slot} original={_pause.OriginalIndex}");
            return $"未确认本次目标宠物的原血脉（第{_pause.OriginalIndex + 1}项）已恢复；请回到原账号脱战后核对血脉及背包位置";
        }

        public void Dispose() => _http.Dispose();
    }
}
