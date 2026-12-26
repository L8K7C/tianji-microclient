using System.Buffers.Binary;

namespace Tianji.Core.Combat;

/// <summary>
/// 换宠卡模自愈的服务端视角（BattleWatcher 在入站帧处理完后发布，SocketTap 在发送钩子里读）。
/// <para><see cref="Active"/>：服务端认定的我方出战位（1-based，来自 0xB0001 / 0xB0007 / 回合帧）。</para>
/// <para><see cref="Prev"/>：上一次换宠前的出战位；<see cref="ChangedAt"/>：换上的时刻（TickCount64）。</para>
/// <para><see cref="Skills"/>：出战位 → 4 个技能 id（下标就是 1-based 位，0 号不用）。</para>
/// </summary>
public sealed record SwapFixView(int Active, int Prev, long ChangedAt, ushort[][] Skills,
    uint Account = 0, long Connection = 0, long BattleStartedAt = 0, int Generation = 0);

/// <summary>一次校正的结果（只给日志 / 提示用）。</summary>
public readonly record struct SwapFixHit(int Type, int FlashIdx, int RealIdx, uint OldValue, uint NewValue);

/// <summary>
/// 换宠卡模自愈。
///
/// 现象：换宠后画面没跟上——旧宠还站在场上不动（对面那只也跟着不动），但服务端已经换上了新宠。
/// 此时 Flash 以为出战的还是旧宠，下一发 0xB0003 就带着旧宠的位置和旧宠的技能 id 上去，
/// 服务端不认，回合就卡死。
///
/// 当前用户规则：只校正合法原生请求的出战位，技能及换宠目标完全保留。
/// 技能必须属于实际出战宠；目标已经在场的换宠请求不反转换回旧宠。
/// 不主动产生请求，不重发，不改变包长、帧头或类型。
/// 资料绑定本局账号、连接及generation；缓冲必须从首字节起由完整ADF帧组成。
/// </summary>
public static class SwapFix
{
    // 2026-11-16最新纠正覆盖上方11-03历史：自愈只改位号，不映射技能、不反转换宠目标。
    public const uint CmdAction = 0x0B0003;

    /// <summary>只采用本局账号/连接发布的纠偏资料；未知或回放保持玩家原请求。</summary>
    public static bool MatchesConnection(SwapFixView? view, uint account, long connection, bool replay) =>
        !replay && view is { Account: > 0, BattleStartedAt: > 0, Generation: > 0 }
        && account == view.Account && connection != 0 && connection != -1 && connection == view.Connection;

    public static bool MatchesRoster(SwapFixView? view, IReadOnlyList<SpiritState> spirits,
        uint account, long connection, long startedAt, int generation)
    {
        if (view is null || !MatchesConnection(view, account, connection, false) || view.BattleStartedAt != startedAt
            || view.Generation != generation) return false;
        foreach (var spirit in spirits)
            if (spirit.Index <= 0 || spirit.Index >= view.Skills.Length
                || !spirit.SkillIds.AsSpan().SequenceEqual(view.Skills[spirit.Index])) return false;
        return true;
    }

    /// <summary>校正完整ADF缓冲；先验证全部边界，不能在未知前缀或半帧中搜索并改写。</summary>
    public static bool TryPatch(Span<byte> data, SwapFixView? view, long now, out SwapFixHit hit,Action<SwapFixHit>? observe=null)
    {
        hit = default;
        if (view is null || view.Active is < 1 or > 6 || view.Account == 0) return false;

        int boundary = 0;
        while (boundary < data.Length)
        {
            if (data.Length - boundary < Adf.HeadLen || data[boundary] != 0x95 || data[boundary + 1] != 0x27)
                return false;
            int size = Adf.HeadLen + BinaryPrimitives.ReadUInt16BigEndian(data[(boundary + 18)..]);
            if (size > data.Length - boundary) return false;
            boundary += size;
        }

        bool any = false;
        int off = 0;
        while (off + Adf.HeadLen <= data.Length)
        {
            int len = BinaryPrimitives.ReadUInt16BigEndian(data[(off + 18)..]);
            if (off + Adf.HeadLen + len > data.Length) break;
            uint cmd = BinaryPrimitives.ReadUInt32BigEndian(data[(off + 4)..]);
            if (cmd == CmdAction && len == 6
                && BinaryPrimitives.ReadUInt32BigEndian(data[(off + 8)..]) == view.Account
                && PatchBody(data.Slice(off + Adf.HeadLen, len), view, out var h))
            {
                hit = h;
                any = true;
                try{observe?.Invoke(h);}catch { }
            }
            off += Adf.HeadLen + len;
        }
        return any;
    }

    /// <summary>
    /// body = [type u8][idx u8][value u32 BE]；仅改合法idx，不动value和长度。
    /// idx 位于完整帧 +21（u8）；6字节包体的尾4字节是 value，不是 u16 宠位。
    /// 原生 seek(-1) 回写 idx；读完 value 后 seek(-4) 回写技能/目标，均相对当前游标。
    /// </summary>
    public static bool PatchBody(Span<byte> body, SwapFixView view, out SwapFixHit hit)
    {
        hit = default;
        if (body.Length != 6 || view.Active is < 1 or > 6) return false;
        int type = body[0], idx = body[1];
        if (idx is < 1 or > 6) return false;
        if (idx == view.Active) return false;   // idx-1 == 真实位：同步，不改
        uint value = BinaryPrimitives.ReadUInt32BigEndian(body[2..]);
        if (type == 1)
        {
            // 11-16用户纠正：不能替玩家换成另一只宠同槽的技能。
            // 只在所选技能本来属于实际在场宠时校正位号，否则原样交回游戏处理。
            var real = SkillsOf(view, view.Active);
            if(real is null||value>ushort.MaxValue||!real.Contains((ushort)value))return false;
        }
        else if (type == 2)
        {
            // 已在场目标不能反转成换回旧宠，其他合法目标也绝不改写。
            if(value is <1 or >6||value==(uint)view.Active)return false;
        }
        else return false;

        body[1] = (byte)view.Active;
        hit = new SwapFixHit(type, idx, view.Active, value, value);
        return true;
    }

    private static ushort[]? SkillsOf(SwapFixView v, int idx) =>
        idx > 0 && idx < v.Skills.Length && v.Skills[idx] is { Length: > 0 } a ? a : null;
}
