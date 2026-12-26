using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Sniff;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private long _autoSpellVisit;

    private Task AutoSpellFlyAsync(ushort scene)
    {
        return Task.CompletedTask;
    }

    private void FireSpellFly()
    {
        SetStatus("社区版不提供会员及施法模拟功能。");
    }

    private Task ForgeFlyInBattleAsync()
    {
        return Task.CompletedTask;
    }

    private Task ReflyAfterBattleAsync()
    {
        return Task.CompletedTask;
    }

    private Task<bool> FireSpellCoreAsync(bool announce, ushort? expectedScene = null)
    {
        return Task.FromResult(false);
    }

    private bool _vipImitateOn;      // 兼容旧设置同步；社区版始终关闭。

    private void RecordVipImitationSetting() => _vipImitateOn = Program.Config.VipImitation;

    private void CheckVipHint()
    {
    }
}
