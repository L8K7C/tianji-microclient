using System.Security.Cryptography;
using System.Text.Json;
using Tianji.Core.Combat;
using Tianji.Core.Server;

namespace Tianji.Core.Data.Update;

internal static class SignedCatalogCache
{
    internal static string? Channel => Environment.GetEnvironmentVariable("TIANJI_DATA_CHANNEL")?.Trim() is {Length:>0} channel ? channel : null;
    private const string Receipt = "signed-manifest.json";
    private static FileStream? _inUse;

    internal static void Pin(string loaded)
    {
        var pin = File.Open(Path.Combine(loaded, Receipt), FileMode.Open, FileAccess.Read, FileShare.Read);
        Interlocked.Exchange(ref _inUse, pin)?.Dispose();
    }

    internal static void Prune(DataStore store, string channel, string loaded)
    {
        string root = CacheRoot(store);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return;
        using var lease = new FileStream(Path.Combine(root,"refresh.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string active = File.ReadAllText(Path.Combine(root,"active"));
        if (!string.Equals(Path.Combine(root, active), loaded, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            string id = Path.GetFileName(dir);
            if (id.Length != 64 || !id.All(char.IsAsciiHexDigit) || id.Equals(active,StringComparison.OrdinalIgnoreCase)
                || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            try
            {
                var bytes = File.ReadAllBytes(Path.Combine(dir,Receipt));
                if (Convert.ToHexString(SHA256.HashData(bytes)) != id) continue;
                var previous = TianjiUpdateClient.ParseManifest(System.Text.Encoding.UTF8.GetString(bytes));
                if (Valid(previous, channel, LicenseKeys.ManifestPublicKeyB64))
                    DataStore.RetireTables(dir, Receipt, signed:true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        }
    }
    private static string CacheRoot(DataStore store) => Path.Combine(store.Root,"signed-tables");
    internal static bool IsGeneration(DataStore store,string directory) =>
        string.Equals(Path.GetDirectoryName(directory), CacheRoot(store), StringComparison.OrdinalIgnoreCase);
    private static bool Matches(string directory, TianjiManifestFile file)
    {
        string path = Path.Combine(directory,file.Path);
        return new FileInfo(path).Length == file.Size &&
            TianjiUpdateClient.Sha256File(path).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase);
    }
    private static bool IsDelta(TianjiManifestFile file) => file.Path.StartsWith("deltas/",StringComparison.Ordinal);
    private static string DeltaPath(TianjiManifestFile file) => $"deltas/{file.Sha256.ToLowerInvariant()}.json";
    private static bool Valid(TianjiManifest m,string channel,string publicKey)
    {
        var tables = m.Files.Where(f => !IsDelta(f)).ToArray();
        var patchPaths = tables.Select(DeltaPath).ToHashSet(StringComparer.Ordinal);
        return
        m.Channel == channel && m.SchemaVersion == 1 && Version.TryParse(m.Version,out _) &&
        m.Files.Count == m.Files.Select(f=>f.Path).Distinct(StringComparer.Ordinal).Count() &&
        m.Files.All(f => f.Size is >0 and <= 64*1024*1024 && f.Sha256.Length == 64 && f.Sha256.All(char.IsAsciiHexDigit)) &&
        m.Files.Where(IsDelta).All(f => patchPaths.Contains(f.Path)) &&
        tables.Where(f=>f.Path!="attr_chart.json").Select(f=>f.Path).ToHashSet(StringComparer.Ordinal).SetEquals(CombatTableWriter.FileNames) &&
        TianjiUpdateClient.VerifyManifest(m,publicKey,out _);
    }

    internal static string? Resolve(DataStore store,string channel,string publicKey = LicenseKeys.ManifestPublicKeyB64)
    {
        try
        {
            string root = CacheRoot(store);
            string id = File.ReadAllText(Path.Combine(root,"active"));
            if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) return null;
            string dir = Path.Combine(root,id);
            byte[] receipt = File.ReadAllBytes(Path.Combine(dir,Receipt));
            if (Convert.ToHexString(SHA256.HashData(receipt)) != id) return null;
            var m = TianjiUpdateClient.ParseManifest(System.Text.Encoding.UTF8.GetString(receipt));
            if (!Valid(m,channel,publicKey)) return null;
            if (Directory.EnumerateFiles(dir).Select(Path.GetFileName)
                .Except(m.Files.Select(f=>f.Path).Append(Receipt),StringComparer.OrdinalIgnoreCase).Any()) return null;
            if (!m.Files.Where(f => !IsDelta(f)).All(f => Matches(dir,f))) return null;
            return dir;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    internal static Task<bool> RefreshAsync(DataStore store,string channel,CancellationToken ct) =>
        RefreshAsync(store, channel, LicenseKeys.ManifestPublicKeyB64,
            (version, token) => TianjiUpdateClient.FetchManifestAsync(channel, 1, token, version),
            TianjiUpdateClient.DownloadAsync, ct);

    internal static async Task<bool> RefreshAsync(DataStore store, string channel, string publicKey,
        Func<string, CancellationToken, Task<TianjiManifest>> fetch,
        Func<TianjiManifestFile, string, CancellationToken, Task<string>> download, CancellationToken ct)
    {
        var root = CacheRoot(store);
        Directory.CreateDirectory(root);
        using var lease = new FileStream(Path.Combine(root,"refresh.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        string? old = Resolve(store,channel,publicKey);
        var baseline = old == null ? null : TianjiUpdateClient.ParseManifest(await File.ReadAllTextAsync(Path.Combine(old,Receipt),ct));
        var manifest = await fetch(baseline?.Version ?? "0.0",ct);
        if (!Valid(manifest,channel,publicKey) || baseline != null && Version.Parse(manifest.Version)<Version.Parse(baseline.Version))
            throw new InvalidDataException("数据清单的版本、签名或文件列表无效。");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest,ClientNativeServices.Json);
        string id = Convert.ToHexString(SHA256.HashData(bytes));
        string dir = Path.Combine(root,id);
        if (dir == old) return false;
        Directory.CreateDirectory(dir);
        var inventory = baseline?.Files.Where(f => !IsDelta(f)).Select(f=>new TianjiUpdateClient.LocalFile(f.Path,f.Size,f.Sha256)).ToArray() ?? [];
        var diff = TianjiUpdateClient.NativeDecision(baseline?.Version ?? "0.0",channel,manifest,inventory);
        var reuse = diff?.GetProperty("unchanged").EnumerateArray().Select(e=>e.GetString()!).ToHashSet();
        var tables = manifest.Files.Where(f => !IsDelta(f)).ToArray();
        var patches = manifest.Files.Where(IsDelta).ToDictionary(f => f.Path,StringComparer.Ordinal);
        foreach (var f in tables)
        {
            bool same = reuse?.Contains(f.Path) ?? baseline?.Files.Any(prev=>prev.Path==f.Path && prev.Size==f.Size &&
                prev.Sha256.Equals(f.Sha256,StringComparison.OrdinalIgnoreCase)) == true;
            if (same && old != null) File.Copy(Path.Combine(old,f.Path),Path.Combine(dir,f.Path),true);
            else if (baseline != null && old != null && await TryDeltaAsync(root,old,dir,baseline.Version,manifest.Version,
                f,patches.GetValueOrDefault(DeltaPath(f)),download,ct)) continue;
            else await download(f,dir,ct);
        }
        if (!DataStore.ValidateJsonFiles(dir,out var error)) throw new InvalidDataException(error);
        if (!tables.All(f => Matches(dir,f)) || Directory.EnumerateFiles(dir).Select(Path.GetFileName)
            .Except(tables.Select(f=>f.Path).Append(Receipt),StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException("数据文件与签名清单不一致。");
        await File.WriteAllBytesAsync(Path.Combine(dir,Receipt),bytes,ct);
        string pointer = Path.Combine(root,"active.new");
        await File.WriteAllTextAsync(pointer,id,ct);
        ct.ThrowIfCancellationRequested();
        File.Move(pointer,Path.Combine(root,"active"),true);
        return true;
    }

    internal static async Task<bool> TryDeltaAsync(string root,string old,string next,string from,string to,
        TianjiManifestFile file,TianjiManifestFile? offered,Func<TianjiManifestFile,string,CancellationToken,Task<string>> download,
        CancellationToken ct)
    {
        if (!ClientNativeServices.Enabled("TABLES") || !File.Exists(Path.Combine(old,file.Path))) return false;
        var fn = NativeCoreReader.Bind<NativeCoreReader.Transform>("tjc_table_delta");
        if (fn == null) return false;
        try
        {
            var patch = new FileInfo(Path.Combine(root,DeltaPath(file)));
            if (offered != null && offered.Size < file.Size)
            {
                await download(offered,root,ct);
                if (!Matches(root,offered)) return false;
                patch.Refresh();
            }
            if (!patch.Exists || patch.Length>64*1024*1024) return false;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(patch.FullName));
            var input = JsonSerializer.SerializeToUtf8Bytes(new {op="apply",baseVersion=from,version=to,file.Sha256,
                @base=File.ReadAllBytes(Path.Combine(old,file.Path)),patch=doc.RootElement},ClientNativeServices.Json);
            var data = ClientNativeServices.Transform(fn,input);
            if (data == null || data.Length!=file.Size ||
                !Convert.ToHexString(SHA256.HashData(data)).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase)) return false;
            File.WriteAllBytes(Path.Combine(next,file.Path),data);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is (JsonException or IOException or
            UnauthorizedAccessException or TianjiUpdateException or HttpRequestException or OperationCanceledException)) { return false; }
    }
}
