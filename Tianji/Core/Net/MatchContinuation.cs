using Tianji.Core.Combat;

namespace Tianji.Core.Net;

#if TIANJI_LEGACY_RELAY_TESTS
// 历史中继状态机只在测试工程构建。客户端只读取现有的匹配回执和通用字段。
internal sealed class MatchContinuation(Func<uint, uint, int> generation, InboundHoldQueue timeout, Action<string>? notice)
#else
internal static class MatchContinuation
#endif
{
    internal const uint Ladder = 0x0B0519;
    internal const uint ElementTeam = 0x0B0651;
#if TIANJI_LEGACY_RELAY_TESTS
    private const uint Match = 0x0B0652;
    private const uint Challenge = 0x0B0514;
    private const uint ChallengeSerial = 0x4D585042;
    private const uint RetrySerial = 0x4D58465A;
    private const int ChallengeWaitMs = 1500;
    private Adf.Frame? _manual;
    private int _generation;
    private uint _challengeAccount;

    public static bool Handles(uint cmd) =>
        cmd is Ladder or Match or Challenge or ElementTeam or 0x0B0517 or 0x0B0653 or 0x0B0001 or 0x030001 or 0x030004 or 0x030005;

    public RelayDecision? Decide(bool fromClient, Adf.Frame frame)
    {
        var head = frame.Head;
        switch (head.CmdId)
        {
            case 0x0B0517 or 0x0B0653 or 0x0B0001 or 0x030001 or 0x030004 or 0x030005:
                Reset();
                return null;
            case Challenge:
                if (!fromClient && head.Uin != 0 && head.Uin == _challengeAccount && head.Serial == ChallengeSerial)
                {
                    _challengeAccount = 0;
                    if (_generation != 0 && _generation == generation(head.Uin, Ladder) &&
                        TryLadderKey(frame.Body, head.Uin, out uint key) && timeout.DiscardPending())
                        return Retry(Adf.Create(Ladder, head.Uin, RetrySerial, LadderBody(key)));
                    timeout.FlushEarly();
                    return RelayDecision.Drop;
                }
                return null;
            case Ladder or Match when fromClient:
                bool replacing = _manual.HasValue || timeout.HasPending;
                Reset();
                _generation = generation(head.Uin, head.CmdId);
                if (!replacing && head.Uin != 0 && head.Version == 0 && head.CheckSum == 0 &&
                    _generation != 0 && IsManualMatch(frame))
                    _manual = frame;
                return null;
            case Ladder or Match:
                if (_manual is not { } original || original.Head.CmdId != head.CmdId || original.Head.Uin != head.Uin)
                    return null;
                _manual = null;
                if (_generation == 0 || _generation != generation(head.Uin, head.CmdId) || !IsMatchTimeout(frame.Body)) return null;
                if (head.CmdId == Match)
                    return Retry(Adf.Create(Match, head.Uin, RetrySerial, original.Body));
                if (_challengeAccount != 0 || !timeout.Hold(frame.ToBytes(), ChallengeWaitMs)) return null;
                _challengeAccount = head.Uin;
                return new RelayDecision(false, null, [Adf.Create(Challenge, head.Uin, ChallengeSerial, [])]);
            default:
                return null;
        }
    }

    private void Reset()
    {
        _manual = null;
        _generation = 0;
        timeout.DiscardPending();
    }

    private RelayDecision Retry(Adf.Frame request)
    {
        notice?.Invoke("匹配超时，已自动续排一次。");
        return new RelayDecision(false, null, [request]);
    }

    private static bool IsManualMatch(Adf.Frame frame)
    {
        ReadOnlySpan<byte> body = frame.Body;
        if (!TakeField(ref body, out ulong field, out ulong value, out _) || field != 8 || value is 0 or > uint.MaxValue)
            return false;
        if (frame.Head.CmdId == Match) return value == frame.Head.Uin && body.IsEmpty;
        return TakeField(ref body, out field, out value, out _) && field == 16 && value == 0 && body.IsEmpty;
    }

    // 仅在明确匹配超时时续排。
    internal static bool IsMatchTimeout(ReadOnlySpan<byte> body) =>
        TryReturnInfo(body, out _, out bool timedOut) && timedOut;
#endif

    // 天梯/巅峰取消回包直接返回 RetInfo，和匹配回包的嵌套结构不同。
    internal static bool IsLadderCancelSuccess(ReadOnlySpan<byte> body) =>
        TakeField(ref body, out ulong tag, out ulong code, out _) && tag == 8 && code == 0 &&
        TakeField(ref body, out tag, out _, out _) && tag == 18 && body.IsEmpty;

#if TIANJI_LEGACY_RELAY_TESTS
    internal static bool TryLadderKey(ReadOnlySpan<byte> body, uint uin, out uint key)
    {
        key = 0;
        if (!TryReturnInfo(body, out int code, out _) || code != 0) return false;
        uint? a = null, b = null, c = null;
        while (!body.IsEmpty)
        {
            if (!TakeField(ref body, out ulong tag, out ulong value, out _)) return false;
            if (value > uint.MaxValue) continue;
            switch (tag)
            {
                case 24: a = (uint)value; break;
                case 72: b = (uint)value; break;
                case 160: c = (uint)value; break;
            }
        }
        if (a is not uint field3 || b is not uint field9 || c is not uint field20) return false;
        uint mixed = unchecked(((((field3 & 1023) << 4) + (field9 & 15)) << 6) + ((field20 << 13) ^ uin));
        mixed ^= mixed >> 16;
        key = mixed ^ (mixed >> 13);
        return key != 0;
    }

    internal static byte[] LadderBody(uint key)
    {
        var bytes = new List<byte>(8) { 8 };
        while (key >= 128)
        {
            bytes.Add((byte)((key & 127) | 128));
            key >>= 7;
        }
        bytes.Add((byte)key);
        bytes.Add(16);
        bytes.Add(0);
        return bytes.ToArray();
    }

#endif
    internal static bool TryElementLadderLock(ReadOnlySpan<byte> body, out bool locked)
    {
        locked = false;
        if (!TryReturnInfo(body, out int code, out _) || code != 0) return false;
        ulong count = 0;
        while (!body.IsEmpty)
        {
            if (!TakeField(ref body, out ulong tag, out _, out var pet)) return false;
            if (tag != 34) continue;
            while (!pet.IsEmpty)
            {
                if (!TakeField(ref pet, out ulong field, out ulong value, out _)) return false;
                if (field != 48) continue;
                if (value > uint.MaxValue) return false;
                count += value + 1;
            }
        }
        locked = count == 6;
        return true;
    }

#if TIANJI_LEGACY_RELAY_TESTS
    internal const string LadderLockedMessage = "您正处于系别赛模式，天梯匹配为锁定状态。";

    internal static Adf.Frame LockedLadderReply(Adf.Frame request)
    {
        var message = CombatText.Encode(LadderLockedMessage);
        // ReturnInfo { int32 code = -1; bytes message }。
        byte[] result = [8, 255, 255, 255, 255, 15, 18, (byte)message.Length, .. message];
        byte[] body = [10, (byte)result.Length, .. result];
        return Adf.Create(Ladder, request.Head.Uin, request.Head.Serial, body);
    }

#endif
    internal static bool TryReturnInfo(ReadOnlySpan<byte> body, out int code, out bool timedOut)
    {
        code = 0;
        timedOut = false;
        if (!TakeField(ref body, out ulong tag, out _, out var result) || tag != 10 ||
            !TakeField(ref result, out tag, out ulong value, out _) || tag != 8)
            return false;
        code = unchecked((int)value);
        if (result.IsEmpty) return code == 0;
        if (!TakeField(ref result, out tag, out _, out var message) || tag != 18 || !result.IsEmpty) return false;
        timedOut = code == -1 && (CombatText.Decode(message).Contains("匹配不到", StringComparison.Ordinal) ||
            System.Text.Encoding.UTF8.GetString(message).Contains("匹配不到", StringComparison.Ordinal));
        return true;
    }

    internal static bool TakeField(ref ReadOnlySpan<byte> data, out ulong tag, out ulong value, out ReadOnlySpan<byte> bytes)
    {
        value = 0;
        bytes = default;
        if (!ReadVarint(ref data, out tag) || (tag >> 3) == 0) return false;
        if ((tag & 7) == 0) return ReadVarint(ref data, out value);
        ulong count;
        switch (tag & 7)
        {
            case 1: count = 8; break;
            case 2: if (!ReadVarint(ref data, out count)) return false; break;
            case 5: count = 4; break;
            default: return false;
        }
        if (count > (ulong)data.Length) return false;
        bytes = data[..(int)count];
        data = data[(int)count..];
        return true;
    }

    internal static bool ReadVarint(ref ReadOnlySpan<byte> data, out ulong value)
    {
        value = 0;
        for (int shift = 0; shift <= 63 && !data.IsEmpty; shift += 7)
        {
            byte next = data[0];
            data = data[1..];
            if (shift == 63 && next > 1) return false;
            value |= (ulong)(next & 127) << shift;
            if (next < 128) return true;
        }
        return false;
    }
}
