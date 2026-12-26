using System.Text.Json;

namespace Tianji.Core.Replay;

/// <summary>把开局己方队伍快照附加到回放上传负载，绑定在同一个回放文件里。</summary>
internal static class TeamSnapshotUpload
{
    internal static string? SnapshotPath(string replayPath, string windowDirectory)
    {
        string stem = Path.GetFileNameWithoutExtension(replayPath);
        if (string.IsNullOrWhiteSpace(stem)) return null;
        string path = Path.Combine(windowDirectory, "battle-snapshots", stem + ".team-snapshot.json");
        return File.Exists(path) ? path : null;
    }

    internal static byte[] AttachForReplay(byte[] payload, string replayPath, string windowDirectory)
    {
        string? snapshot = SnapshotPath(replayPath, windowDirectory);
        return snapshot is null ? payload : Attach(payload, snapshot);
    }

    internal static byte[] Attach(byte[] payload, string snapshotPath)
    {
        byte[] snapshot;
        try { snapshot = File.ReadAllBytes(snapshotPath); }
        catch { return payload; }
        try
        {
            using var doc = JsonDocument.Parse(snapshot);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return payload;
            using var output = new MemoryStream(payload.Length + snapshot.Length + 128);
            output.Write(payload);
            if (payload.Length == 0 || payload[^1] != (byte)'\n') output.WriteByte((byte)'\n');
            using (var writer = new Utf8JsonWriter(output))
            {
                writer.WriteStartObject();
                writer.WriteString("t", "team-snapshot");
                writer.WriteNumber("schemaVersion", 1);
                writer.WritePropertyName("snapshot");
                doc.RootElement.WriteTo(writer);
                writer.WriteEndObject();
            }
            output.WriteByte((byte)'\n');
            return output.ToArray();
        }
        catch { return payload; }
    }
}
