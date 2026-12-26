using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Tianji.Core.Media;

/// <summary>
/// 普通版从已导入的组件加载 RIFE。实验版可使用编译时显式内置的资源。
/// </summary>
internal static class RifeRuntime
{
    private const string Resource = "Tianji.RifeRuntime";
    private const string DllName = "TianjiRifeDisplay";
    private static string? _root;
    private static bool _resolverSet;
    // P/Invoke 会缓存 DLL，进程退出前保留租约，防止其他实例清理在用组件。
    private static FileStream? _componentLease;
    private static readonly Lazy<bool> BundledRuntime = new(() =>
    {
        using var stream = typeof(RifeRuntime).Assembly.GetManifestResourceStream(Resource);
        return stream is not null;
    });
    private static readonly Lazy<bool> BundledLite = new(() =>
    {
        try
        {
            using var stream = typeof(RifeRuntime).Assembly.GetManifestResourceStream(Resource);
            if (stream is null) return false;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            return zip.GetEntry("rife-v4.22-lite/flownet.bin") is not null &&
                zip.GetEntry("rife-v4.22-lite/flownet.param") is not null;
        }
        catch (InvalidDataException) { return false; }
    });

    internal static bool IsBundled => BundledRuntime.Value;
    internal static bool Available => IsBundled || RifeComponent.Installed;
    internal static bool HasLiteModel => IsBundled ? BundledLite.Value : RifeComponent.Installed;

    internal static void WriteDiagnostic(string details)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tianji", "rife-diagnostic.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {details}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static int RunInferenceWorker(string[] args)
    {
        if (args.Length != 3 || !uint.TryParse(args[2], out uint parentId) || parentId == 0 ||
            !args[1].StartsWith($@"Local\Tianji.Rife.{parentId}.", StringComparison.Ordinal)) return 2;
        try
        {
            SetErrorMode(0x0001 | 0x0002 | 0x8000);
            var root = Ensure();
            return root is null ? 3 : RunInferenceWorkerNative(args[1], parentId, root);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return 3;
        }
    }

    [DllImport(DllName + ".dll", EntryPoint = "rife_run_inference_worker", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RunInferenceWorkerNative(string key, uint parentId, string folder);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SetErrorMode(uint flags);

    /// <summary>系统里是否有 x64 版 VC++ 运行库（缺了补帧起不来，提示用户用环境管家装）。</summary>
    public static bool HasSystemVcRuntime()
    {
        try
        {
            var dir = Environment.SystemDirectory;
            foreach (var name in new[] { "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "vcomp140.dll" })
                if (!File.Exists(Path.Combine(dir, name))) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? Ensure()
    {
        if (_root is not null) return _componentLease is null || RifeComponent.Installed ? _root : null;
        try
        {
            using var stream = typeof(RifeRuntime).Assembly.GetManifestResourceStream(Resource);
            if (stream is null)
            {
                var component = RifeComponent.Acquire(out var lease);
                if (component is null) return null;
                try
                {
                    UseRoot(component);
                    _componentLease = lease;
                    return component;
                }
                finally { if (_componentLease is null) lease?.Dispose(); }
            }
            string identity = Convert.ToHexString(SHA256.HashData(stream));
            var baseDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tianji", "rife-runtime-v2");
            var root = Path.Combine(baseDir, identity);
            if (!Directory.Exists(root))
            {
                Directory.CreateDirectory(baseDir);
                var staging = Path.Combine(baseDir, ".extract-" + Guid.NewGuid().ToString("N"));
                try
                {
                    stream.Position = 0;
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    zip.ExtractToDirectory(staging);
                    if (!Complete(staging)) return null;
                    try { Directory.Move(staging, root); }
                    catch (IOException) when (Complete(root)) { } // Another instance finished first.
                }
                finally
                {
                    if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                }
            }
            if (!Complete(root)) return null;
            UseRoot(root);
            return root;
        }
        catch
        {
            return null;
        }
    }

    private static void UseRoot(string root)
    {
        if (!_resolverSet)
        {
            var dll = Path.Combine(root, DllName + ".dll");
            NativeLibrary.SetDllImportResolver(typeof(RifeRuntime).Assembly, (name, _, _) =>
                (string.Equals(name, DllName, StringComparison.OrdinalIgnoreCase)
                 || string.Equals(name, DllName + ".dll", StringComparison.OrdinalIgnoreCase))
                && File.Exists(dll)
                    ? NativeLibrary.Load(dll)
                    : IntPtr.Zero);
            _resolverSet = true;
        }
        _root = root;
    }

    private static bool Complete(string root) =>
        File.Exists(Path.Combine(root, DllName + ".dll")) &&
        File.Exists(Path.Combine(root, "TianjiRife.dll")) &&
        File.Exists(Path.Combine(root, "ncnn.dll")) &&
        File.Exists(Path.Combine(root, "rife-v4.6", "flownet.bin")) &&
        File.Exists(Path.Combine(root, "rife-v4.6", "flownet.param"));
}
