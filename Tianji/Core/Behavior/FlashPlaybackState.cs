using System.Globalization;

namespace Tianji.Core.Behavior;

/// <summary>随包桥的播放时钟读回。StageRate 是时钟目标，实际吞吐量仍由独立 FPS 采样给出。</summary>
public readonly record struct FlashPlaybackState(int BattleState, decimal BaseRate, decimal StageRate,
    decimal SceneFactor, decimal BattleFactor, int LadderPhase = 0)
{
    public bool NativeLadder48 => LadderPhase == 2;
    public decimal EffectiveFactor => NativeLadder48 ? StageRate / 48m : BaseRate > 0 ? StageRate / BaseRate : 1m;
    public bool BattleSpeedApplied(decimal expected) => BattleState == 1 &&
        Math.Abs((LadderPhase > 0 ? 1m : BattleFactor) - expected) < 0.001m &&
        Math.Abs(EffectiveFactor - expected) < 0.01m;

    public static bool TryParse(string? value, out FlashPlaybackState state)
    {
        state = default;
        if (value is null || value.Length > 192) return false;
        var fields = value.Split('|');
        if (fields.Length is not (6 or 7) || fields[0] != "1" ||
            !int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int battle) ||
            battle is < -1 or > 1) return false;
        var numbers = new decimal[4];
        for (int i = 0; i < numbers.Length; i++)
            if (!decimal.TryParse(fields[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i])) return false;
        if (numbers[0] is < 1 or > 240 || numbers[1] is < 1 or > 960 ||
            numbers[2] is < 1 or > 4 || numbers[3] is < 1 or > 4) return false;
        int ladderPhase = 0;
        if (fields.Length == 7 &&
            (!int.TryParse(fields[6], NumberStyles.None, CultureInfo.InvariantCulture, out ladderPhase) ||
             ladderPhase is < 0 or > 2 || (ladderPhase != 0 && battle != 1))) return false;
        state = new FlashPlaybackState(battle, numbers[0], numbers[1], numbers[2], numbers[3], ladderPhase);
        return true;
    }
}
