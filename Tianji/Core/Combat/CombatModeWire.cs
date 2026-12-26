using Tianji.Core;

namespace Tianji.Core.Combat;

/// <summary>一次上行改写的結果。</summary>
public readonly record struct OutgoingRewrite(
    bool Changed,
    byte[] Bytes,
    int Replaced,
    int FollowUps,
    string? Notice);

/// <summary>
/// 对战模式的「线上」实现：把 <see cref="CombatModeFilter"/> 用在一段真实字节流上。
///
///  - 我们最初也把桩包发给服务器，实测会被断线，所以 **CombatUpstream 默认 false**：
///    现在只替换**下行回包**（0x0B0515 活动、0x0E0001 任务），并丢弃 0x030024。
///  - 只处理「整段都是完整 ADF 帧」的缓冲区；半帧/非 ADF（比如 TLS）一律原样放行。
/// </summary>
public static class CombatModeWire
{
    /// <summary>
    /// 对战模式开启时用它替换服务端真正的活动回包 → 活动组件/剧院视频没有数据可播。
    /// </summary>
    public static readonly byte[] EmptyActivity = Convert.FromHexString(
        "0a3d08ffffffffffffffffff011230c4e3b2bbd4dac5c5d0d0b0f1d6d0a3acb8cfbdf4c8a5b2cebcd3c5c5cebbd5bdb6b7bdf8c8ebc5c5d0d0b0f1b0c9a1a3");

    /// <summary>
    /// 「就地」：把服务端推来的某个场景的 0x030004/0x030003/0x030005 整帧丢掉，
    /// 客户端就不会切图（背景、UI 都保持原样），但服务端已经把你当成那个场景。
    /// </summary>
    public static bool TryDropScene(ReadOnlySpan<byte> input, ushort scene, out byte[] output)
    {
        output = input.ToArray();
        if (scene == 0) return false;
        int start = 0;
        while (start + 1 < input.Length && !(input[start] == 0x95 && input[start + 1] == 0x27)) start++;
        if (start + Adf.HeadLen > input.Length) return false;
        if (!TryParseAll(input[start..], out var frames)) return false;

        var keep = new List<Adf.Frame>(frames.Count);
        bool dropped = false;
        foreach (var f in frames)
        {
            ushort sc = f.Head.CmdId switch
            {
                0x030004 or 0x030003 => f.Body.Length >= 8 ? (ushort)(f.Body[6] << 8 | f.Body[7]) : (ushort)0,
                0x030005 => f.Body.Length >= 2 ? (ushort)(f.Body[0] << 8 | f.Body[1]) : (ushort)0,
                _ => (ushort)0,
            };
            if (sc == scene && f.Head.CmdId is 0x030004 or 0x030003 or 0x030005) { dropped = true; continue; }
            keep.Add(f);
        }
        if (!dropped) return false;

        int total = start;
        foreach (var f in keep) total += Adf.HeadLen + f.Body.Length;
        var buf = new byte[total];
        input[..start].CopyTo(buf);
        int off = start;
        foreach (var f in keep) { var b = f.ToBytes(); b.CopyTo(buf, off); off += b.Length; }
        output = buf;
        return true;
    }







    /// <summary>
    /// 天机自己注入的逐只回血 0x0B000F（serial = <paramref name="injSerial"/>，MXFZ）的**失败**回包（code≠0）整帧丢掉。
    /// 实测 10-31 19:57 / 20:00：满血的宠回 code 0x7F，客户端没发过这个请求，收到失败码就弹「系统错误」。
    /// 成功回包（code 0）原样放行（游戏用它刷新血量）。整段完整 ADF 才动手；返回丢了几帧。
    /// </summary>
    public static int TryDropInjectedHealErrors(ReadOnlySpan<byte> input, uint injSerial, out byte[] output)
    {
        output = input.ToArray();
        int start = 0;
        while (start + 1 < input.Length && !(input[start] == 0x95 && input[start + 1] == 0x27)) start++;
        if (start + Adf.HeadLen > input.Length) return 0;
        if (!TryParseAll(input[start..], out var frames)) return 0;
        var keep = new List<Adf.Frame>(frames.Count);
        int dropped = 0;
        foreach (var f in frames)
        {
            if (f.Head.CmdId == 0x0B000F && f.Head.Serial == injSerial
                && (f.Body.Length < 4 || (f.Body[0] | f.Body[1] | f.Body[2] | f.Body[3]) != 0)) { dropped++; continue; }
            keep.Add(f);
        }
        if (dropped == 0) return 0;
        int total = start;
        foreach (var f in keep) total += Adf.HeadLen + f.Body.Length;
        var buf = new byte[total];
        input[..start].CopyTo(buf);
        int off = start;
        foreach (var f in keep) { var b = f.ToBytes(); b.CopyTo(buf, off); off += b.Length; }
        output = buf;
        return dropped;
    }

    private static bool TryReplaceBodyWhere(ReadOnlySpan<byte> input, int start, List<Adf.Frame> frames,
        Func<Adf.Frame, bool> match, byte[] stub, out byte[] output)
    {
        var list = new List<Adf.Frame>(frames.Count);
        foreach (var f in frames)
            list.Add(match(f) ? new Adf.Frame(f.Head with { Length = (ushort)stub.Length }, (byte[])stub.Clone()) : f);
        int total = start;
        foreach (var f in list) total += Adf.HeadLen + f.Body.Length;
        var buf = new byte[total];
        input[..start].CopyTo(buf);
        int off = start;
        foreach (var f in list)
        {
            var bytes = f.ToBytes();
            bytes.CopyTo(buf, off);
            off += bytes.Length;
        }
        output = buf;
        return true;
    }

    /// <summary>把 0x0B0515 的 body 换成空活动回包；返回是否改到。</summary>
    public static bool TryReplaceActivity(ReadOnlySpan<byte> input, byte[] stub, out byte[] output)
        => TryReplaceBody(input, CombatModeFilter.ActivitiesFollowUp1, stub, out output);

    /// <summary>把 0x0E0001 的 body 换成 [u32 -1][u16 0] 空任务回包；返回是否改到。</summary>
    public static bool TryReplaceTask(ReadOnlySpan<byte> input, byte[] stub, out byte[] output)
        => TryReplaceBody(input, CombatModeFilter.QueryTaskList, stub, out output);

    /// <summary>实验：把入站 0x0B0001 的 canCombat 改成指定掩码，让客户端动作条先亮起来。</summary>
    public static bool TryRewriteCanCombat(ReadOnlySpan<byte> input, byte mask, out byte[] output)
    {
        output = input.ToArray();
        int start = 0;
        while (start + 1 < input.Length && !(input[start] == 0x95 && input[start + 1] == 0x27)) start++;
        if (start + Adf.HeadLen > input.Length) return false;
        if (!TryParseAll(input[start..], out var frames)) return false;

        bool changed = false;
        var list = new List<Adf.Frame>(frames.Count);
        foreach (var f in frames)
        {
            if (f.Head.CmdId == 0x0B0001)
            {
                var body = (byte[])f.Body.Clone();
                if (CombatCodec.TrySetCanCombat(body, mask))
                {
                    list.Add(new Adf.Frame(f.Head with { Length = (ushort)body.Length }, body));
                    changed = true;
                    continue;
                }
            }
            list.Add(f);
        }
        if (!changed) return false;

        int total = start;
        foreach (var f in list) total += Adf.HeadLen + f.Body.Length;
        var buf = new byte[total];
        input[..start].CopyTo(buf);
        int off = start;
        foreach (var f in list) { var b = f.ToBytes(); b.CopyTo(buf, off); off += b.Length; }
        output = buf;
        return true;
    }

    /// <summary>把指定 cmdID 的 body 换成桩；整段必须是完整 ADF 帧，否则原样返回 false。</summary>
    public static bool TryReplaceBody(ReadOnlySpan<byte> input, uint cmdId, byte[] stub, out byte[] output)
    {
        output = input.ToArray();
        int start = 0;
        while (start + 1 < input.Length && !(input[start] == 0x95 && input[start + 1] == 0x27)) start++;
        if (start + Adf.HeadLen > input.Length) return false;
        if (!TryParseAll(input[start..], out var frames)) return false;

        bool changed = false;
        var list = new List<Adf.Frame>(frames.Count);
        foreach (var f in frames)
        {
            if (f.Head.CmdId == cmdId)
            {
                list.Add(new Adf.Frame(f.Head with { Length = (ushort)stub.Length }, (byte[])stub.Clone()));
                changed = true;
            }
            else list.Add(f);
        }
        if (!changed) return false;

        int total = start;
        foreach (var f in list) total += Adf.HeadLen + f.Body.Length;
        var buf = new byte[total];
        input[..start].CopyTo(buf);
        int off = start;
        foreach (var f in list) { var b = f.ToBytes(); b.CopyTo(buf, off); off += b.Length; }
        output = buf;
        return true;
    }
    /// <summary>整段都能切成完整 ADF 帧才返回 true（半帧返回 false，调用方原样放行）。</summary>
    public static bool TryParseAll(ReadOnlySpan<byte> data, out List<Adf.Frame> frames)
    {
        frames = new List<Adf.Frame>();
        int off = 0;
        while (off < data.Length)
        {
            int used = Adf.TryRead(data[off..], out var frame);
            if (used <= 0) { frames.Clear(); return false; }
            frames.Add(frame);
            off += used;
        }
        return frames.Count > 0;
    }

    public static OutgoingRewrite RewriteOutgoing(ReadOnlySpan<byte> input, CombatModeFilter filter)
    {
        var unchanged = new OutgoingRewrite(false, input.ToArray(), 0, 0, null);
        if (!filter.Enabled || input.Length < Adf.HeadLen) return unchanged;
        if (!TryParseAll(input, out var frames)) return unchanged;

        int replaced = 0, followUps = 0;
        string? notice = null;
        var outFrames = new List<Adf.Frame>(frames.Count + 2);

        foreach (var frame in frames)
        {
            var r = filter.Intercept(frame.Head.CmdId);
            if (r.Decision != CombatModeDecision.Replace)
            {
                outFrames.Add(frame);
                continue;
            }

            replaced++;
            var body = r.Replacement ?? Array.Empty<byte>();
            outFrames.Add(FrameWith(frame, frame.Head.CmdId, body));

            if (r.FollowUps.Count > 0)
            {
                foreach (var (cmdId, followBody) in r.FollowUps)
                {
                    outFrames.Add(FrameWith(frame, cmdId, followBody));
                    followUps++;
                }
            }
            if (r.Notice is not null) notice = r.Notice;
        }

        if (replaced == 0) return unchanged;

        int total = 0;
        foreach (var f in outFrames) total += Adf.HeadLen + f.Body.Length;
        var buf = new byte[total];
        int off = 0;
        foreach (var f in outFrames)
        {
            var bytes = f.ToBytes();
            bytes.CopyTo(buf, off);
            off += bytes.Length;
        }
        return new OutgoingRewrite(true, buf, replaced, followUps, notice);
    }

    /// <summary>入站过滤：整段完整才动手，返回 false 表示原样放行。</summary>
    public static bool TryFilterIncoming(ReadOnlySpan<byte> input, CombatModeFilter filter,
        out byte[] output, out int dropped)
    {
        output = input.ToArray();
        dropped = 0;
        if (!filter.Enabled || input.Length < Adf.HeadLen) return false;
        if (!TryParseAll(input, out var frames)) return false;

        var kept = new List<Adf.Frame>(frames.Count);
        foreach (var f in frames)
        {
            if (filter.ShouldForward(f.Head.CmdId)) kept.Add(f);
            else dropped++;
        }
        if (dropped == 0) return false;

        int total = 0;
        foreach (var f in kept) total += Adf.HeadLen + f.Body.Length;
        var buf = new byte[total];
        int off = 0;
        foreach (var f in kept)
        {
            var bytes = f.ToBytes();
            bytes.CopyTo(buf, off);
            off += bytes.Length;
        }
        output = buf;
        return true;
    }

    private static Adf.Frame FrameWith(Adf.Frame source, uint cmdId, byte[] body) =>
        new(new Adf.Head(source.Head.Version, cmdId, source.Head.Uin, source.Head.Serial, 0, (ushort)body.Length),
            body);
}