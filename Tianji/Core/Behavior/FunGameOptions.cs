namespace Tianji.Core.Behavior;

/// <summary>原生角色本地飞行开关的固定返回格式；不保存服务器或战斗状态。</summary>
internal readonly record struct FunFlightState(bool Flying, bool CanChange)
{
    internal static bool TryParseCallback(string? value, out FunFlightState state)
    {
        state = default;
        if (value is not { Length: 24 } || !value.StartsWith("<string>1|1|", StringComparison.Ordinal)
            || !value.EndsWith("</string>", StringComparison.Ordinal)
            || value[13] != '|' || value[12] is not ('0' or '1') || value[14] is not ('0' or '1')) return false;
        state = new(value[12] == '1', value[14] == '1');
        return true;
    }
}
