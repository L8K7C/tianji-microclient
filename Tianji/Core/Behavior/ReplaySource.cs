using System.Text;
using System.Text.Json.Nodes;

namespace Tianji.Core.Behavior;

// 只接受录制时声明。mixed 是整局汇总，不能作为开局声明。
internal sealed class ReplaySource
{
    internal static string Parse(IEnumerable<string> args)
    {
        const string prefix = "--replay-source=";
        var values = args.Where(a => a.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        return values.Length == 1 && values[0][prefix.Length..] is "human" or "auto"
            ? values[0][prefix.Length..] : "unknown";
    }

    internal string Initial { get; }
    internal string Current { get; private set; }
    internal int Segment { get; private set; } = 1;
    internal string Summary => Segment == 1 ? Initial : "mixed";
    internal ReplaySource(string source) => Current = Initial = Normalize(source);
    private static string Normalize(string source) => source is "auto" or "human" ? source : "unknown";
    internal void Declare(string source)
    {
        source = Normalize(source);
        if (Current == source) return;
        Current = source;
        Segment++;
    }

    // 后台写线程关闭流后调用。首行汇总与逐帧来源分开，切换不回填此前帧。
    internal void Publish(string path)
    {
        string staging = path + ".tmp";
        if (Segment > 1)
        {
            string revised = path + ".mixed.tmp";
            using (var input = File.OpenText(staging))
            using (var output = new StreamWriter(new FileStream(revised, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false)))
            {
                var meta = JsonNode.Parse(input.ReadLine()!)!.AsObject();
                meta["source"] = Summary;
                output.WriteLine(meta.ToJsonString());
                while (input.ReadLine() is { } line) output.WriteLine(line);
            }
            File.Move(revised, staging, true);
        }
        string manifest = Path.Combine(Path.GetDirectoryName(path)!, "manifest.tsv");
        using var guard = new Mutex(false, "Local\\TianjiReplayManifestV1");
        try { if (!guard.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("manifest busy"); }
        catch (AbandonedMutexException) { }
        try
        {
            string temp = manifest + ".tmp";
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                if (File.Exists(manifest))
                    foreach (var line in File.ReadLines(manifest)) writer.WriteLine(line);
                else writer.WriteLine("file\tsource\tsegments");
                writer.WriteLine($"{Path.GetFileName(path)}\t{Summary}\t{Segment}");
            }
            File.Move(staging, path);
            File.Move(temp, manifest, true);
        }
        finally { guard.ReleaseMutex(); }
    }
}
