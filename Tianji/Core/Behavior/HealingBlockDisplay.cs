using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>禁疗使用独立开关；关闭血脉资源不连带关闭禁疗，反之亦然。</summary>
internal static class HealingBlockDisplay
{
    internal static bool Visible(TalentDisplayMark mark, bool blockEnabled, bool resourcesEnabled) =>
        !mark.HealingPreviewHidden && (mark.Key == HealingBlockMechanics.Icon ? blockEnabled : resourcesEnabled);
}
