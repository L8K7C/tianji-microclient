using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tianji.Core.Combat;

internal enum RuleDisplayMode { Managed, Shadow, Native }

// Per battle owner. Record and Publish are called on the same serialized state path.
internal sealed class NativeRuleDisplay(RuleDisplayMode mode)
{
    internal static readonly RuleDisplayMode Mode = ParseMode(Environment.GetEnvironmentVariable("TIANJI_NATIVE_RULES"));
    internal static RuleDisplayMode ParseMode(string? value) => value?.Trim().ToLowerInvariant() switch {
        null or "1" or "native" => RuleDisplayMode.Native, "shadow" => RuleDisplayMode.Shadow, _ => RuleDisplayMode.Managed };
    private static readonly System.Diagnostics.Metrics.Meter Meter = new("Tianji.Rules");
    private static readonly System.Diagnostics.Metrics.Counter<long> Comparisons =
        Meter.CreateCounter<long>("tianji.rules.comparisons");
    private static long successes, failures;
    internal static (long Success,long Failure) Totals =>
        (Interlocked.Read(ref successes),Interlocked.Read(ref failures));
    private void Count(bool ok)
    {
        if (ok) Interlocked.Increment(ref successes);
        else Interlocked.Increment(ref failures);
        Comparisons.Add(1,new KeyValuePair<string,object?>("mode",mode.ToString()),
            new KeyValuePair<string,object?>("result",ok ? "success":"failure"));
    }
    internal static NativeRuleDisplay? Create() => Mode == RuleDisplayMode.Managed ? null : new(Mode);
    private readonly List<object> frames = [];
    private JsonElement? checkpoint;
    private bool active, settlement;
    private int queuedBytes;
    private long ordinal, settledOrdinal;
    internal int Checks { get; private set; }
    internal int Mismatches { get; private set; }
    internal string? LastFailure { get; private set; }
    internal IReadOnlyDictionary<(uint, int), JsonElement>? Cards { get; private set; }

    internal void Record(uint cmd, byte[] body, bool sent, long? ts)
    {
        if (!BattleReplay.IsBattleFrame(cmd)) return;
        if (!sent && cmd == CombatCodec.TReqStart && body.Length > 6 &&
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(body) == 0)
        {
            active = true;
            Clear();
            ordinal = 0;
        }
        if (!active) return;
        Cards = null;
        if (body.Length > ushort.MaxValue || frames.Count >= 512 || queuedBytes + body.Length > 1_048_576)
        {
            Fail("待结算帧超限");
            return;
        }
        frames.Add(new { cmd, sent, ts, ordinal = ++ordinal, body = Convert.ToHexString(body) });
        queuedBytes += body.Length;
    }

    internal void MarkSettled()
    {
        settlement = true;
        settledOrdinal = ordinal;
    }

    internal void Publish(BattleSnapshot snapshot, CombatRules rules)
    {
        if (!active || !settlement) { Cards = null; return; }
        try
        {
            var native = NativeCoreReader.Rules.Value ?? throw new InvalidDataException("缺少 tjc_rules_eval");
            byte[] input = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, state = checkpoint, frames });
            using var result = Evaluate(native, input);
            var reply = result.RootElement;
            if (reply.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("快照协议版本");
            var rounds = reply.GetProperty("rounds");
            if (rounds.GetArrayLength() != 1 || rounds[0].GetProperty("ordinal").GetInt64() != settledOrdinal)
                throw new InvalidDataException($"结算帧不匹配 ordinal={settledOrdinal} rounds={rounds.GetArrayLength()}");
            var row = rounds[0].GetProperty("snapshot");
            var state = snapshot.State;
            var pets = row.GetProperty("pets");
            if (row.GetProperty("round").GetUInt32() != state.Round ||
                row.GetProperty("inBattle").GetBoolean() != snapshot.InBattle ||
                row.GetProperty("mine").GetInt32() != state.MyActiveIndex ||
                row.GetProperty("rival").GetInt32() != state.RivalActiveIndex ||
                !JsonNode.DeepEquals(JsonNode.Parse(pets.GetRawText()), JsonNode.Parse(RuleMarkDump.DisplayPets(rules,state).GetRawText())))
                throw new InvalidDataException($"round={state.Round} 显示快照不同");
            if (mode == RuleDisplayMode.Native)
                Cards = pets.EnumerateArray().ToDictionary(
                    p => (p.GetProperty("owner").GetUInt32(), p.GetProperty("index").GetInt32()), p => p.Clone());
            Advance(reply);
            Checks++;
            Count(true);
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private void Advance(JsonElement reply)
    {
        checkpoint = reply.GetProperty("state").Clone();
        frames.Clear();
        queuedBytes = 0;
        settlement = false;
    }

    private static JsonDocument Evaluate(NativeCoreReader.Transform native, byte[] input)
    {
        for (int capacity = 65536; capacity <= 8 * 1024 * 1024; capacity *= 2)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(capacity);
            try
            {
                int n = NativeCoreReader.Call(native, input, buffer.AsSpan(0,capacity));
                if (n == -2) continue;
                if (n <= 0 || n > capacity) throw new InvalidDataException($"tjc_rules_eval={n}");
                using var stream = new MemoryStream(buffer,0,n,false);
                return JsonDocument.Parse(stream);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        throw new InvalidDataException("原生快照超过容量");
    }

    private void Clear()
    {
        checkpoint = null; Cards = null; frames.Clear(); queuedBytes = 0; settlement = false;
    }
    private void Fail(string message)
    {
        LastFailure = message; Mismatches++; active = false; Clear();
        Count(false);
        System.Diagnostics.Trace.WriteLine("native rules display: " + message);
    }
}
