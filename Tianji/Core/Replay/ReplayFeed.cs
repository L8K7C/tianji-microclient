using System.Text.Json;

namespace Tianji.Core.Replay;

/// <summary>
/// 回放数据：读 BattleRecorder 写的 JSONL，按时间轴把服务端帧喂回 Flash。
/// 只做“播放”，不认识战斗语义；解析出 HP/PP 的是 CombatModel。
/// </summary>
public sealed class ReplayFeed
{
    public sealed record Item(int Ts, uint Cmd, byte[] Bytes);

    private readonly List<Item> _items;
    private int _index;
    private long _startedTick;
    private double _speed = 1.0;

    public string Path { get; }
    public int Count => _items.Count;
    public int Index => _index;
    public bool Finished => _index >= _items.Count;
    public int DurationMs => _items.Count == 0 ? 0 : _items[^1].Ts;
    public int PositionMs => _index == 0 ? 0 : _items[Math.Min(_index, _items.Count - 1)].Ts;

    private ReplayFeed(string path, List<Item> items)
    {
        Path = path;
        _items = items;
    }

    public static ReplayFeed Load(string file)
    {
        var items = new List<Item>();
        foreach (var line in File.ReadLines(file))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("cmd", out var cmdEl)) continue;
                if (!root.TryGetProperty("dir", out var dirEl)) continue;
                if (dirEl.GetString() != "r") continue;               // 只回放服务端下发的帧
                if (!root.TryGetProperty("hex", out var hexEl)) continue;

                // 录制里存的是 body（不含 20 字节帧头），回放时重新组帧
                var hex = hexEl.GetString() ?? "";
                var body = hex.Length == 0 ? Array.Empty<byte>() : Convert.FromHexString(hex);
                uint uin = root.TryGetProperty("uin", out var uinEl) ? uinEl.GetUInt32() : 0;
                uint serial = root.TryGetProperty("serial", out var serEl) ? serEl.GetUInt32() : 0;
                var cmdText = (cmdEl.GetString() ?? "").Replace("0x", "");
                uint cmd = cmdText.Length == 0 ? 0 : Convert.ToUInt32(cmdText, 16);
                var bytes = Tianji.Core.Adf.Create(cmd, uin, serial, body).ToBytes();

                int ts = root.TryGetProperty("ts", out var tsEl) ? tsEl.GetInt32() : 0;
                items.Add(new Item(ts, cmd, bytes));
            }
            catch { }
        }
        items.Sort((a, b) => a.Ts.CompareTo(b.Ts));
        return new ReplayFeed(file, items);
    }

    /// <summary>自检用：按顺序吐出解析好的帧。</summary>
    public IEnumerable<Item> ItemsForDump() => _items;

    public void Restart()
    {
        _index = 0;
        _startedTick = Environment.TickCount64;
    }

    public void SetSpeed(double speed) => _speed = speed <= 0 ? 1 : speed;

    public double Speed => _speed;

    /// <summary>把下一帧（如果到点了）拷进缓冲区；没有可发的返回 0，播完返回 -1。</summary>
    public int Fill(IntPtr buf, int capacity)
    {
        if (buf == IntPtr.Zero || capacity <= 0) return 0;
        // 第一帧立即发，建立战斗
        if (_index == 0 && _startedTick == 0) _startedTick = Environment.TickCount64;
        if (_startedTick == 0) _startedTick = Environment.TickCount64;

        long elapsed = (long)((Environment.TickCount64 - _startedTick) * _speed);
        while (_index < _items.Count && _items[_index].Ts <= elapsed)
        {
            var it = _items[_index];
            if (it.Bytes.Length <= capacity)
            {
                System.Runtime.InteropServices.Marshal.Copy(it.Bytes, 0, buf, it.Bytes.Length);
                _index++;
                return it.Bytes.Length;
            }
            _index++;   // 缓冲区放不下的帧直接跳过，别卡死
        }
        return Finished ? -1 : 0;
    }
}
