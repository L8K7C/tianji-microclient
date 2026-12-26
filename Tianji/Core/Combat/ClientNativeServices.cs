using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tianji.Core.Combat;

internal static class ClientNativeServices
{
    internal static bool Enabled(string feature) =>
        (Environment.GetEnvironmentVariable("TIANJI_NATIVE_" + feature)
            ?? Environment.GetEnvironmentVariable("TIANJI_NATIVE_RULES"))?.Trim().ToLowerInvariant()
            is null or "" or "1" or "native" or "shadow";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Init([MarshalAs(UnmanagedType.LPUTF8Str)] string config);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Lookup([MarshalAs(UnmanagedType.LPUTF8Str)] string table, uint key,
        NativeCoreReader.Bytes output, int capacity);
    private static readonly Lazy<Init?> Initialize = new(() => NativeCoreReader.Bind<Init>("tjc_init"));
    private static readonly Lazy<Lookup?> LookupRow = new(() => NativeCoreReader.Bind<Lookup>("tjc_table_lookup"));
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static long TableHits, ReplayHits, ConfigHits;
    private static readonly Lazy<NativeCoreReader.Transform?> Diagnostics = new(() =>
        NativeCoreReader.Bind<NativeCoreReader.Transform>("tjc_diagnostics"));

    private static object DiagnosticCounters()
    {
        var (success,failure) = NativeRuleDisplay.Totals;
        return new { tableHits=Interlocked.Read(ref TableHits), replayHits=Interlocked.Read(ref ReplayHits),
            configHits=Interlocked.Read(ref ConfigHits), rulesSuccess=success, rulesFailure=failure };
    }

    internal static string DiagnosticSummary()
    {
        var counters = DiagnosticCounters();
        var native = Enabled("DIAGNOSTICS") ? Transform(Diagnostics.Value,JsonSerializer.SerializeToUtf8Bytes(counters)) : null;
        return native == null ? JsonSerializer.Serialize(new {schema=1,counters}) : System.Text.Encoding.UTF8.GetString(native);
    }

    internal static byte[] DiagnosticArchive()
    {
        var counters = DiagnosticCounters();
        if (Enabled("DIAGNOSTICS") && Transform(Diagnostics.Value,
            JsonSerializer.SerializeToUtf8Bytes(new { format="zip", counters })) is {} archive) return archive;
        using var result = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(result,System.IO.Compression.ZipArchiveMode.Create,true))
        using (var member = zip.CreateEntry("core-summary.json").Open())
            JsonSerializer.Serialize(member, new { schema=1, counters });
        return result.ToArray();
    }

    internal static bool OpenTables(string dir) => Enabled("TABLES") && LookupRow.Value != null &&
        Initialize.Value?.Invoke(JsonSerializer.Serialize(new { dataDir = Path.GetFullPath(dir) })) == 0;

    internal static unsafe T ReadRow<T>(string table, uint key, T fallback)
    {
        // Preserve custom charts and hot-reloaded managed generations when the
        // process-wide native catalog still belongs to an earlier generation.
        var lookup = LookupRow.Value!;
        var bytes = ReadOutput((dest, cap) => lookup(table, key, dest, cap), 4096);
        if (bytes == null) return fallback;
        try
        {
            var row = JsonSerializer.Deserialize<T>(bytes, Json);
            if (row is null || !JsonNode.DeepEquals(JsonSerializer.SerializeToNode(row,Json),
                    JsonSerializer.SerializeToNode(fallback,Json))) return fallback;
            Interlocked.Increment(ref TableHits);
            return row;
        }
        catch (JsonException) { return fallback; }
    }

    internal static unsafe byte[]? ReadOutput(Func<NativeCoreReader.Bytes,int,int> write, int initial=65536, bool allowEmpty=false)
    {
        for (int cap=initial; cap<=64*1024*1024; cap*=2)
        {
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(cap);
            try {
                int n;
                fixed (byte* ptr=buffer) n=write(new((nint)ptr,cap),cap);
                if (n == -2) continue;
                if (n == 0 && allowEmpty) return Array.Empty<byte>();
                return n > 0 && n <= cap ? buffer.AsSpan(0,n).ToArray() : null;
            } finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        }
        return null;
    }

    internal static unsafe byte[]? Transform(NativeCoreReader.Transform? fn, byte[] input, bool allowEmpty=false)
    {
        if (fn == null) return null;
        fixed (byte* src=input) {
            var span = new NativeCoreReader.Bytes((nint)src,input.Length);
            return ReadOutput((dst,cap)=>fn(span,dst,cap), allowEmpty:allowEmpty);
        }
    }
}
