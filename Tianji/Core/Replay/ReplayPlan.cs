using Tianji.Core.Combat;

namespace Tianji.Core.Replay;

/// <summary>
/// 回放助手的播放计划（纯逻辑，单测可测）：把 BattleRecorder 的录制（ReplayFeed）变成 (时间, cmd, body) 列表，
/// 并给出回合快进位置以及普通战报的播放范围。
/// </summary>
public sealed class ReplayPlan
{
    private static readonly Lazy<NativeCoreReader.Transform?> NativePlan = new(() =>
        NativeCoreReader.Bind<NativeCoreReader.Transform>("tjc_replay_plan"));
    private int[]? nativeDelays;
    private int? nativeFirstStart;
    private int[]? nativeRoundSteps;
    /// <summary>Uin = 录制时的帧头 uin（游戏内回放换账号用；旧调用不传就是 0）。</summary>
    public readonly record struct Step(int Ts, uint Cmd, byte[] Body, uint Uin = 0);

    public IReadOnlyList<Step> Steps { get; }

    public ReplayPlan(IReadOnlyList<Step> steps) => Steps = steps;

    public const uint CmdStart = 0x0B0001;
    public const uint CmdRound = 0x0B0004;

    /// <summary>从录制文件读：只要服务端下发的帧，去掉 20 字节帧头。</summary>
    public static ReplayPlan Load(string file)
    {
        if (ClientNativeServices.Enabled("REPLAY") && NativePlan.Value is { } plan && File.Exists(file) && new FileInfo(file).Length <= 32*1024*1024)
        {
            var json = ClientNativeServices.Transform(plan,File.ReadAllBytes(file));
            if (json != null)
            {
                try {
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    var rows = doc.RootElement.GetProperty("steps");
                    var steps = new Step[rows.GetArrayLength()];
                    var delays = new int[steps.Length];
                    var firstStart = doc.RootElement.GetProperty("firstStart").GetInt32();
                    var rounds = doc.RootElement.GetProperty("roundSteps").EnumerateArray().Select(r => r.GetInt32()).ToArray();
                    int round = 0;
                    bool sawStart = false;
                    int i = 0;
                    foreach (var row in rows.EnumerateArray()) {
                        steps[i] = new(row.GetProperty("ts").GetInt32(),row.GetProperty("cmd").GetUInt32(),
                            Convert.FromHexString(row.GetProperty("body").GetString()!),row.GetProperty("uin").GetUInt32());
                        if (!sawStart && steps[i].Cmd == CmdStart)
                        {
                            if (i != firstStart) throw new FormatException("回放开局索引不一致。");
                            sawStart = true;
                        }
                        if (steps[i].Cmd == CmdRound && (round >= rounds.Length || rounds[round++] != i))
                            throw new FormatException("回放结算索引不一致。");
                        int delay = row.GetProperty("delayMs").GetInt32();
                        if (delay is < 0 or > 3000) throw new FormatException("回放等待时间超出范围。");
                        delays[i++] = delay;
                    }
                    if ((!sawStart && firstStart != -1) || round != rounds.Length)
                        throw new FormatException("回放时间轴索引超出步骤范围。");
                    Interlocked.Increment(ref ClientNativeServices.ReplayHits);
                    return new ReplayPlan(steps) { nativeDelays = delays, nativeFirstStart = firstStart, nativeRoundSteps = rounds };
                } catch (Exception e) when(e is System.Text.Json.JsonException or InvalidOperationException or
                    KeyNotFoundException or FormatException or ArgumentException) { }
            }
        }
        return LoadManaged(file);
    }

    internal static ReplayPlan LoadManaged(string file)
    {
        var steps = new List<Step>();
        long? origin = null;
        foreach (var frame in ReplayArchive.Read(file, battleOnly: false, strict: false))
        {
            if (frame.Sent) continue;
            if (frame.Cmd == CmdStart && (frame.Body.Length < 4 ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(frame.Body) != 0)) continue;
            long ts = frame.Timestamp ?? 0;
            if (frame.WallClock) { origin ??= ts; ts -= origin.Value; }
            if (ts < int.MinValue || ts > int.MaxValue) continue;
            steps.Add(new((int)ts, frame.Cmd, frame.Body, frame.Uin));
        }
        // OrderBy is stable when several frames share the recorder's millisecond.
        steps = steps.OrderBy(step => step.Ts).ToList();
        return new ReplayPlan(steps);
    }

    /// <summary>第一帧开战帧的位置（录制前面可能带进场景的杂帧）；没有返回 -1。</summary>
    public int FirstStart() => nativeFirstStart ?? IndexOf(CmdStart, 0);

    internal bool HasRoundInBattleAt(int start)
    {
        if ((uint)start >= (uint)Steps.Count || Steps[start].Cmd != CmdStart) return false;
        for (int i = start + 1; i < Steps.Count; i++)
        {
            if (Steps[i].Cmd == CmdStart) break;
            if (Steps[i].Cmd == CmdRound) return true;
        }
        return false;
    }

    /// <summary>从 <paramref name="from"/> 起下一个回合结算帧；没有返回 -1。</summary>
    public int NextRound(int from)
    {
        if (nativeRoundSteps is null) return IndexOf(CmdRound, Math.Max(0, from));
        int position = Array.BinarySearch(nativeRoundSteps, from);
        if (position < 0) position = ~position;
        return position < nativeRoundSteps.Length ? nativeRoundSteps[position] : -1;
    }

    /// <summary>这一帧是不是整场结束的结算。</summary>
    public static bool IsFinish(Step s, Func<byte[], bool> finished) => s.Cmd == CmdRound && finished(s.Body);

    internal ReplayPlan ForBroadcast(int start)
    {
        var frames = new List<Step>();
        if ((uint)start >= (uint)Steps.Count || Steps[start].Cmd != CmdStart) return new ReplayPlan(frames);
        var delays = nativeDelays == null ? null : new List<int>();
        int elapsed = 0;
        for (int i = start; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if (i > start && step.Cmd == CmdStart) break;
            // Keep elapsed playback time across frames the report does not display.
            if (nativeDelays != null && i > start)
                elapsed = Math.Min(3000, elapsed + nativeDelays[i]);
            if (step.Cmd is CmdStart or 0x0B0002 or 0x0B0003 or CmdRound or 0x0B0007 or 0x0B0008)
            {
                frames.Add(step);
                delays?.Add(elapsed);
                elapsed = 0;
            }
            if (step.Cmd == CmdRound)
            {
                try
                {
                    if (CombatCodec.DecodeFightResult(step.Body).CombatResInfo is { Finished: not 0 }) break;
                }
                catch (CombatDecodeException) { /* 保留损坏帧坐标，普通战报记录缺口后继续。 */ }
            }
        }
        return new ReplayPlan(frames) { nativeDelays = delays?.ToArray() };
    }

    // Use the actual delivered frame. Split results can share a natural round.
    internal int ResumeAfterRound(Step? lastRound)
    {
        if (lastRound is null) return 0;
        for (int i = 0; i < Steps.Count; i++)
            if (Steps[i].Cmd == CmdRound && Steps[i] == lastRound.Value) return i + 1;
        return -1;
    }

    private int IndexOf(uint cmd, int from)
    {
        for (int i = from; i < Steps.Count; i++) if (Steps[i].Cmd == cmd) return i;
        return -1;
    }

    /// <summary>两帧之间等多久（毫秒）：按录制的时间差，单次最多等 3 秒（录制里长时间挂机不跟着空等）。</summary>
    public int DelayBefore(int index)
    {
        if (index <= 0 || index >= Steps.Count) return 0;
        if (nativeDelays is not null) return nativeDelays[index];
        long delay = (long)Steps[index].Ts - Steps[index - 1].Ts;
        return (int)Math.Clamp(delay, 0, 3000);
    }
}
