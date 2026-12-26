using System.IO.Compression;
using System.Security.Cryptography;

namespace Tianji.Core.Media;

/// <summary>安装供天机各实例共用的已验证插帧组件。</summary>
internal static class RifeComponent
{
    private const long PackageSize = 22_541_156;
    private const string PackageHash = "B2CC39DFED8A590068DDD4768F59883E30C6928D7B08EE2619F693B02A0D7A54";
    private static readonly (string Path, string Hash)[] RequiredFiles =
    [
        ("TianjiRifeDisplay.dll", "6B314F7368E5B81B728BCD65304D091D9D01DC7176134DE4A8FD5D4A68933ECE"),
        ("TianjiRife.dll", "626B491BB4E871439A215A6B114182C354F44376BF13D4D18039A5651691E5D2"),
        ("ncnn.dll", "539B53BCE53C662123B0737708068796201EEC233F7857AC244C1F96C84457DA"),
        ("rife-v4.6/flownet.bin", "F334ED2260149CE0188A6DCF049844E8B0CDD912E01CBCFB63553157D2508958"),
        ("rife-v4.6/flownet.param", "28DF14D57A225725EE5386F52EBA422488450D37C9F40800ED4F62E8BA846692"),
        ("rife-v4.22-lite/flownet.bin", "792DA5D62937199886BF8BB781AB8E0EDDF663854D57E4A43CD7B32E4E81B29B"),
        ("rife-v4.22-lite/flownet.param", "091119E19A5891A5477DE8F90B3C9E979BAECE5EE57C27D4E4138A6CC2552CC3"),
    ];

    private static readonly string BaseDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tianji", "rife-components-v1");
    private static readonly string Root = Path.Combine(BaseDirectory, PackageHash);
    private static readonly string Marker = Root + ".enabled";
    private static readonly string LeasePath = Root + ".use";

    internal static bool Installed => File.Exists(Marker);

    internal static void Install(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length != PackageSize || Convert.ToHexString(SHA256.HashData(input)) != PackageHash)
            throw new InvalidDataException("组件包与当前天机版本不匹配，或文件已损坏。");

        Directory.CreateDirectory(BaseDirectory);
        using var change = LockChanges();
        if (!File.Exists(LeasePath))
        {
            using var createLease = File.Create(LeasePath);
        }
        if (!VerifyInstalledFiles())
        {
            using var unused = File.Open(LeasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var staging = Path.Combine(BaseDirectory, ".install-" + Guid.NewGuid().ToString("N"));
            try
            {
                input.Position = 0;
                using var zip = new ZipArchive(input, ZipArchiveMode.Read);
                zip.ExtractToDirectory(staging);
                if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
                Directory.Move(staging, Root);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        if (!Installed) File.WriteAllText(Marker, "");
    }

    internal static string? Acquire(out FileStream? lease)
    {
        lease = null;
        if (!Installed) return null;
        var use = File.Open(LeasePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!Installed || !VerifyInstalledFiles()) return null;
            lease = use;
            return Root;
        }
        finally
        {
            if (lease is null) use.Dispose();
        }
    }

    internal static bool Remove()
    {
        if (!Directory.Exists(BaseDirectory)) return true;
        using var change = LockChanges();
        File.Delete(Marker);
        return TryDeleteUnusedFiles();
    }

    internal static void CleanAfterRestart()
    {
        if (!Directory.Exists(Root) || Installed) return;
        try
        {
            using var change = LockChanges();
            if (!Installed) TryDeleteUnusedFiles();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static FileStream LockChanges() => File.Open(Path.Combine(BaseDirectory, "change.lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private static bool TryDeleteUnusedFiles()
    {
        if (!Directory.Exists(Root)) return true;
        try
        {
            using var unused = File.Open(LeasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Directory.Delete(Root, recursive: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool VerifyInstalledFiles()
    {
        foreach (var (name, hash) in RequiredFiles)
        {
            var path = Path.Combine(Root, name);
            if (!File.Exists(path)) return false;
            using var stream = File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(stream)) != hash) return false;
        }
        return true;
    }
}
