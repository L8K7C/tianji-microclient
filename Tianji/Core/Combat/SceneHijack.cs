namespace Tianji.Core.Combat;

/// <summary>
/// 「跳转地图」的安全实现：不自己造包，而是改写客户端自己发出的 T_ChangeScene(0x030004) 里的目标场景。
/// 包由 Flash 自己组、serial/uin/会话状态全部合法，服务端不会像对待外来的单帧那样断线。
/// 只在缓冲区全是完整 ADF 帧时改写，其它一律放行。
/// </summary>
public static class SceneHijack
{
    public const uint CmdChangeScene = 0x030004;

    /// <summary>把对目标场景的 from→to 改成 from→<paramref name="target"/>；返回是否改到了。</summary>
    private static int IndexOfMagic(ReadOnlySpan<byte> s)
    {
        for (int i = 0; i + 1 < s.Length; i++)
            if (s[i] == 0x95 && s[i + 1] == 0x27) return i;
        return -1;
    }

    public static bool TryRewrite(ReadOnlySpan<byte> input, ushort target, out byte[] output)
    {
        output = input.ToArray();
        if (input.Length < Adf.HeadLen) return false;

        // 上行可能带 "tgw_l7_forward\r\nHost: ...\r\n\r\n" 网关前缀（实测），
        // 帧头不一定从 0 开始：找到第一个 0x9527 再解析，前缀原样保留。
        int start = IndexOfMagic(input);
        if (start < 0) return false;
        if (!CombatModeWire.TryParseAll(input[start..], out var frames)) return false;

        bool changed = false;
        var list = new List<Adf.Frame>(frames.Count);
        foreach (var f in frames)
        {
            if (f.Head.CmdId == CmdChangeScene && f.Body.Length >= 4)
            {
                var body = (byte[])f.Body.Clone();
                body[2] = (byte)(target >> 8);
                body[3] = (byte)target;
                list.Add(new Adf.Frame(f.Head with { Length = (ushort)body.Length }, body));
                changed = true;
            }
            else
            {
                list.Add(f);
            }
        }
        if (!changed) return false;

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
}