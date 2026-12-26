using System.Runtime.InteropServices;

namespace Tianji.Core.Combat;

// Process-lifetime bindings. A missing optional export also supports older installations.
internal static class NativeCoreReader
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Bytes(nint Pointer, int Length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Transform(Bytes input, Bytes output, int capacity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int Parse(Bytes input, out uint command, out Bytes body);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Version();

    private static readonly Lazy<nint> Library = new(Load);
    internal static readonly Lazy<Transform?> Rules = new(() => Bind<Transform>("tjc_rules_eval"));
    internal static readonly Lazy<Transform?> FightView = new(() => Bind<Transform>("tjc_combat_read_le"));
    internal static readonly Lazy<Parse?> Adf = new(() => Bind<Parse>("tjc_adf_parse"));

    private static nint Load()
    {
        foreach (string name in new[] { "tianji_native.dll", "tianji_core.dll" })
        {
            nint lib;
            try { if (!NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, name), out lib)) continue; }
            catch (Exception e) when (e is BadImageFormatException or DllNotFoundException or FileLoadException) { continue; }
            if (NativeLibrary.TryGetExport(lib, "tjc_version", out var version) &&
                Marshal.GetDelegateForFunctionPointer<Version>(version)() >> 16 == 1) return lib;
            NativeLibrary.Free(lib);
        }
        return 0;
    }

    internal static T? Bind<T>(string name) where T : Delegate =>
        Library.Value != 0 && NativeLibrary.TryGetExport(Library.Value, name, out var symbol)
            ? Marshal.GetDelegateForFunctionPointer<T>(symbol) : null;

    internal static unsafe int Call(Transform transform, ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* src = input, dst = output)
            return transform(new((nint)src, input.Length), new((nint)dst, output.Length), output.Length);
    }
}
