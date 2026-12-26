using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

internal enum BloodlineIconState { Recorded, Unpublished, NotCarried, Unawakened, KnownNone }

/// <summary>只决定卡片图标与提示；物种候选不等于本局携带，对方0也不等于未携带。</summary>
internal static class BloodlineIconPolicy
{
    internal static BloodlineIconState Resolve(bool ownSide, ushort frameTalent, ushort level, bool knownNone) =>
        frameTalent == TalentPolicy.Unequipped ? BloodlineIconState.NotCarried :
        TalentPolicy.IsCarriedId(frameTalent) ? level > 0 ? BloodlineIconState.Recorded : BloodlineIconState.Unawakened :
        knownNone ? BloodlineIconState.KnownNone : ownSide ? BloodlineIconState.NotCarried : BloodlineIconState.Unpublished;

    internal static ushort IconTalent(BloodlineIconState state, ushort frameTalent, IReadOnlyList<ushort> candidates) => state switch
    {
        BloodlineIconState.Recorded or BloodlineIconState.Unawakened => frameTalent,
        BloodlineIconState.Unpublished when candidates.Count > 0 => candidates[0],
        _ => 0,
    };

    internal static bool Gray(BloodlineIconState state) => state == BloodlineIconState.Unawakened;

    internal static bool ShowsEffect(BloodlineIconState state, ushort frameTalent, IReadOnlyList<ushort> candidates, ushort effectTalent) =>
        state == BloodlineIconState.Recorded && frameTalent == effectTalent
        || state == BloodlineIconState.Unpublished && candidates.Contains(effectTalent);

    internal static string Note(BloodlineIconState state) => state switch
    {
        BloodlineIconState.NotCarried => "本局未携带血脉。",
        BloodlineIconState.Unawakened => "本局已携带血脉，尚未觉醒。",
        BloodlineIconState.KnownNone => "",
        BloodlineIconState.Unpublished => "对方血脉未公开。物种记录仅供参考。",
        _ => "本局已觉醒并携带。",
    };
}
