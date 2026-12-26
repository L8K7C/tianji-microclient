using System.Globalization;
using System.Text;

namespace Tianji.Core.Combat;

public enum WpeStepKind { Frame, Scene, LoopStart, LoopEnd, Ignore }

/// <summary>一条 WPE 步骤：帧 / 场景 / 循环标记。</summary>
public sealed record WpeStep(
    WpeStepKind Kind,
    uint Cmd = 0,
    byte[]? Body = null,
    int IntervalMs = 0,
    int Count = 0,
    ushort Scene = 0,
    byte[]? Raw = null);

/// <summary>
/// GET/CMD_自动回复 等非 ADF 行忽略。
/// </summary>
public sealed class WpeScript
{
    public string Name { get; init; } = "";
    public ushort Scene { get; private set; }
    public List<WpeStep> Steps { get; } = new();

    public static WpeScript? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var s = new WpeScript { Name = Path.GetFileNameWithoutExtension(path) };
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith("System_进入场景(", StringComparison.Ordinal))
                {
                    int l = line.IndexOf('(') + 1, r = line.IndexOf(')', l);
                    if (r > l && ushort.TryParse(line[l..r], out var scene))
                    {
                        s.Scene = scene;
                        s.Steps.Add(new WpeStep(WpeStepKind.Scene, Scene: scene));
                    }
                    continue;
                }
                if (line.StartsWith("System_开始循环[", StringComparison.Ordinal))
                {
                    int l = line.IndexOf('[') + 1, r = line.IndexOf(']', l);
                    if (r > l && int.TryParse(line[l..r], out var n) && n > 0)
                        s.Steps.Add(new WpeStep(WpeStepKind.LoopStart, Count: Math.Min(n, 50)));
                    continue;
                }
                if (line.StartsWith("System_结束循环", StringComparison.Ordinal))
                {
                    s.Steps.Add(new WpeStep(WpeStepKind.LoopEnd));
                    continue;
                }
                if (!line.StartsWith("封包┆", StringComparison.Ordinal)) continue;

                var parts = line.Split('┆');
                if (parts.Length < 4) continue;
                var hex = parts[1].Trim();

                // 脚本里系统指令也是"封包┆System_xxx┆间隔┆0┆"这种写法，得先认出来
                if (hex.StartsWith("System_进入场景(", StringComparison.Ordinal))
                {
                    int l2 = hex.IndexOf('(') + 1, r2 = hex.IndexOf(')', l2);
                    if (r2 > l2 && ushort.TryParse(hex[l2..r2], out var sc2))
                    {
                        s.Scene = sc2;
                        s.Steps.Add(new WpeStep(WpeStepKind.Scene, Scene: sc2));
                    }
                    continue;
                }
                if (hex.StartsWith("System_开始循环[", StringComparison.Ordinal))
                {
                    int l2 = hex.IndexOf('[') + 1, r2 = hex.IndexOf(']', l2);
                    if (r2 > l2 && int.TryParse(hex[l2..r2], out var n2) && n2 > 0)
                        s.Steps.Add(new WpeStep(WpeStepKind.LoopStart, Count: Math.Min(n2, 50)));
                    continue;
                }
                if (hex.StartsWith("System_结束循环", StringComparison.Ordinal))
                {
                    s.Steps.Add(new WpeStep(WpeStepKind.LoopEnd));
                    continue;
                }
                if (!hex.All(Uri.IsHexDigit)) continue;   // CMD_自动回血 之类不是帧
                int interval = 0;
                if (parts.Length > 3) int.TryParse(parts[3], out interval);

                var b = TryHex(hex);
                if (b is null || b.Length < 20) continue;
                if (b[0] != 0x95 || b[1] != 0x27) continue;
                uint cmd = (uint)((b[4] << 24) | (b[5] << 16) | (b[6] << 8) | b[7]);
                int len = (b[18] << 8) | b[19];
                if (len < 0 || 20 + len > b.Length) continue;
                var body = new byte[len];
                Array.Copy(b, 20, body, 0, len);
                s.Steps.Add(new WpeStep(WpeStepKind.Frame, cmd, body, Math.Max(0, interval), Raw: b));
            }
            return s;
        }
        catch { return null; }
    }

    /// <summary>展开循环；返回可直接顺序执行的帧列表。</summary>
    public List<WpeStep> Expand()
    {
        var output = new List<WpeStep>();
        var loops = new Stack<(int Start, int Count)>();
        foreach (var step in Steps)
        {
            switch (step.Kind)
            {
                case WpeStepKind.LoopStart:
                    loops.Push((output.Count, Math.Max(0, step.Count)));
                    break;
                case WpeStepKind.LoopEnd:
                    if (loops.Count == 0) break;
                    var (start, count) = loops.Pop();
                    if (count <= 1 || output.Count <= start) break;
                    var block = output.GetRange(start, output.Count - start);
                    for (int i = 1; i < count; i++) output.AddRange(block);
                    break;
                case WpeStepKind.Frame:
                    output.Add(step);
                    break;
            }
        }
        return output;
    }

    private static byte[]? TryHex(string s)
    {
        try
        {
            if (s.Length == 0 || (s.Length & 1) != 0) return null;
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++)
                b[i] = byte.Parse(s.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return b;
        }
        catch { return null; }
    }
}
