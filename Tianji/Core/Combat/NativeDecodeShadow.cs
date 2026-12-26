using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>
/// 2026-12-04：战斗结算解码的影子对拍。
/// C# <see cref="CombatCodec.DecodeFightResult(byte[])"/> 解出结果后，再用原生 tjc_combat_decode
/// 解同一份 body，逐项比较 round / blocks 数量 / 每块 kind / attack 块的
/// offenseID·defenseID·skillID。不一致只计数写日志，C# 结果始终原样返回。
/// 原生库缺省取 AppContext.BaseDirectory\tianji_core.dll；缺失或加载失败静默禁用。
/// </summary>
internal static class NativeDecodeShadow
{
    private const int MaxLogEntries = 20;
    private const int BodyPrefixBytes = 64;
    private const int JsonCapacity = 1 << 20;
    private static readonly string[] DllFileNames = { "tianji_native.dll", "tianji_core.dll" };
    private const string LogFileName = "tianji_decode_shadow.log";

    private static readonly object InitGate = new();
    private static readonly object LogGate = new();

    private static NativeCombatDecode? _decode;
    private static volatile bool _initialized;
    private static string? _explicitDllPath;

    private static long _checked;
    private static long _mismatches;
    private static int _logEntries;

    /// <summary>原生解码器是否可用（首次访问时尝试加载，失败则本进程内禁用）。</summary>
    public static bool NativeAvailable
    {
        get
        {
            EnsureInitialized();
            return _decode is not null;
        }
    }

    /// <summary>(已对拍次数, 不一致次数)。</summary>
    public static (long Checked, long Mismatches) Stats() =>
        (Interlocked.Read(ref _checked), Interlocked.Read(ref _mismatches));

    /// <summary>
    /// CLI/本地验证入口：指定影子对拍用的原生库路径，并立即尝试加载。
    /// 仅影响本进程；加载失败返回 false（之后静默禁用）。
    /// </summary>
    public static bool UseDll(string dllPath)
    {
        lock (InitGate)
        {
            _explicitDllPath = dllPath;
            _decode = null;
            _initialized = false;
        }
        EnsureInitialized();
        return _decode is not null;
    }

    /// <summary>
    /// 对一次刚完成的 C# 解码做原生对拍。所有异常在这里吞掉，主路径行为不受影响。
    /// 原生不可用时的开销只有一次已完成初始化的静态读。
    /// </summary>
    public static void Observe(byte[] body, FightResult csharp)
    {
        // The JSON diagnostic is enabled explicitly by --decode-shadow.
        if (_explicitDllPath is null) return;
        try
        {
            if (!_initialized) EnsureInitialized();
            NativeCombatDecode? decode = _decode;
            if (decode is null) return;

            Interlocked.Increment(ref _checked);
            DecodeAndCompare(decode, body, csharp);
        }
        catch (Exception ex)
        {
            RecordMismatch(body, $"shadow-exception {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void DecodeAndCompare(NativeCombatDecode decode, byte[] body, FightResult csharp)
    {
        byte[] output = ArrayPool<byte>.Shared.Rent(JsonCapacity);
        GCHandle bodyPin = default;
        GCHandle outputPin = default;
        try
        {
            bodyPin = GCHandle.Alloc(body, GCHandleType.Pinned);
            outputPin = GCHandle.Alloc(output, GCHandleType.Pinned);
            int written = decode(
                new TjcBytes { ptr = bodyPin.AddrOfPinnedObject(), len = body.Length },
                new TjcBytes { ptr = outputPin.AddrOfPinnedObject(), len = output.Length },
                output.Length);

            if (written <= 0 || written > output.Length)
            {
                RecordMismatch(body, $"native-decode failed ({written})");
                return;
            }

            using JsonDocument doc = JsonDocument.Parse(output.AsMemory(0, written));
            List<string> diffs = Compare(doc.RootElement, csharp);
            if (diffs.Count > 0) RecordMismatch(body, string.Join("; ", diffs));
        }
        catch (Exception ex)
        {
            RecordMismatch(body, $"native-decode exception {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (outputPin.IsAllocated) outputPin.Free();
            if (bodyPin.IsAllocated) bodyPin.Free();
            ArrayPool<byte>.Shared.Return(output);
        }
    }

    private static List<string> Compare(JsonElement root, FightResult csharp)
    {
        var diffs = new List<string>();

        string nativeRound = JsonU32(root, "round");
        if (!string.Equals(nativeRound, csharp.Round.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            diffs.Add($"round C#={csharp.Round} native={nativeRound}");

        JsonElement blocks = default;
        bool hasBlocks = root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("blocks", out blocks) &&
            blocks.ValueKind == JsonValueKind.Array;
        if (!hasBlocks)
        {
            diffs.Add("native JSON missing blocks array");
        }
        else
        {
            int nativeCount = blocks.GetArrayLength();
            if (nativeCount != csharp.Blocks.Count)
                diffs.Add($"blocks.count C#={csharp.Blocks.Count} native={nativeCount}");

            int pairs = Math.Min(csharp.Blocks.Count, nativeCount);
            for (int i = 0; i < pairs; i++)
            {
                FightBlock managedBlock = csharp.Blocks[i];
                JsonElement nativeBlock = blocks[i];

                string managedKind = managedBlock.Kind.ToString().ToLowerInvariant();
                string nativeKind = JsonString(nativeBlock, "kind");
                if (!string.Equals(managedKind, nativeKind, StringComparison.Ordinal))
                    diffs.Add($"blocks[{i}].kind C#={managedKind} native={nativeKind}");

                if (managedBlock.Kind != FightBlockKind.Attack || managedBlock.Value is not AttackResInfo attack)
                    continue;

                JsonElement value = nativeBlock.ValueKind == JsonValueKind.Object &&
                    nativeBlock.TryGetProperty("value", out JsonElement v) ? v : default;
                CheckU32(diffs, $"blocks[{i}].offenseID", attack.OffenseId, value, "offenseID");
                CheckU32(diffs, $"blocks[{i}].defenseID", attack.DefenseId, value, "defenseID");
                CheckU32(diffs, $"blocks[{i}].skillID", attack.SkillId, value, "skillID");
            }
        }

        return diffs;
    }

    private static void CheckU32(List<string> diffs, string name, uint managed, JsonElement obj, string nativeName)
    {
        string native = JsonU32(obj, nativeName);
        if (!string.Equals(native, managed.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            diffs.Add($"{name} C#={managed} native={native}");
    }

    private static string JsonU32(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out JsonElement v) ||
            v.ValueKind != JsonValueKind.Number || !v.TryGetUInt32(out uint n))
            return "?";
        return n.ToString(CultureInfo.InvariantCulture);
    }

    private static string JsonString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out JsonElement v) ||
            v.ValueKind != JsonValueKind.String)
            return "?";
        return v.GetString() ?? "?";
    }

    private static void RecordMismatch(byte[] body, string detail)
    {
        Interlocked.Increment(ref _mismatches);

        // 限频：每进程最多 20 条；写日志失败也吞掉。
        lock (LogGate)
        {
            if (_logEntries >= MaxLogEntries) return;
            _logEntries++;
            try
            {
                string prefix = Convert.ToHexString(body.AsSpan(0, Math.Min(BodyPrefixBytes, body.Length)));
                string line =
                    $"{DateTimeOffset.UtcNow:O} pid={Environment.ProcessId} body={prefix} {detail}{Environment.NewLine}";
                File.AppendAllText(Path.Combine(Path.GetTempPath(), LogFileName), line);
            }
            catch
            {
                // 影子对拍永远不影响主路径：日志写不进去就放弃这一条。
            }
        }
    }

    private static string ResolveDefaultDll()
    {
        foreach (var name in DllFileNames)
        {
            string candidate = Path.Combine(AppContext.BaseDirectory, name);
            if (File.Exists(candidate)) return candidate;
        }
        return Path.Combine(AppContext.BaseDirectory, DllFileNames[0]);
    }

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        lock (InitGate)
        {
            if (_initialized) return;
            try
            {
                string dllPath = string.IsNullOrWhiteSpace(_explicitDllPath)
                    ? ResolveDefaultDll()
                    : _explicitDllPath;
                if (File.Exists(dllPath))
                {
                    IntPtr lib = NativeLibrary.Load(Path.GetFullPath(dllPath));
                    IntPtr fn = NativeLibrary.GetExport(lib, "tjc_combat_decode");
                    _decode = Marshal.GetDelegateForFunctionPointer<NativeCombatDecode>(fn);
                }
            }
            catch
            {
                // 缺失/加载失败静默禁用。
                _decode = null;
            }
            finally
            {
                _initialized = true;
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NativeCombatDecode(TjcBytes body, TjcBytes output, int outCap);

    [StructLayout(LayoutKind.Sequential)]
    private struct TjcBytes
    {
        public IntPtr ptr;
        public int len;
    }
}
