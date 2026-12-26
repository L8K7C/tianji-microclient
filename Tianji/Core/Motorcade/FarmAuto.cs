using System;

namespace Tianji.Core.Motorcade;

/// <summary>
/// 农场：一条查询 + 16 块地逐个动作。
/// 种还是收由服务端判断，客户端不区分。
/// </summary>
public sealed class FarmAuto
{
    public delegate bool InjectHandler(uint cmdId, byte[] body, uint serial);
    public delegate void LogHandler(int color, string text);

    public const uint CmdQuery = 0x00120002;
    public const uint CmdPlot  = 0x00120004;
    public const int PlotCount = 16;

    private readonly InjectHandler _inject;
    private readonly LogHandler _log;
    private readonly int _intervalMs;

    private uint _serial;
    private long _nextAt;
    private byte _plot;
    private bool _running;
    private uint _uin;

    public bool Running => _running;
    public byte CurrentPlot => _plot;

    public FarmAuto(InjectHandler inject, LogHandler? log = null, int intervalMs = 1000)
    {
        _inject = inject ?? throw new ArgumentNullException(nameof(inject));
        _log = log ?? ((_, _) => { });
        _intervalMs = intervalMs < 100 ? 100 : intervalMs;
    }

    /// <summary>开始一轮：先查，再逐块。</summary>
    public void Start(uint uin, long nowMs)
    {
        _uin = uin;
        _plot = 0;
        _running = true;
        _nextAt = nowMs;

        var body = new byte[4];
        body[0] = (byte)(uin >> 24);
        body[1] = (byte)(uin >> 16);
        body[2] = (byte)(uin >> 8);
        body[3] = (byte)uin;

        if (_inject(CmdQuery, body, ++_serial))
        {
            _log(0, "农场查询已发送");
        }
        else
        {
            _running = false;
            _log(0xFF, "农场查询发送失败");
            return;
        }
        _nextAt = nowMs + _intervalMs;
    }

    /// <summary>主循环，外部按 200ms 左右驱动。</summary>
    public void Tick(long nowMs)
    {
        if (!_running || nowMs < _nextAt) return;

        if (_plot >= PlotCount)
        {
            _running = false;
            _log(0x80FF, "农场一轮结束：" + PlotCount + " 块");
            return;
        }

        var body = new byte[] { 0x06, 0x01, 0x00, 0x80, _plot };
        if (_inject(CmdPlot, body, ++_serial))
        {
            _log(0, "地块 " + _plot);
        }
        else
        {
            _log(0xFF, "地块 " + _plot + " 发送失败");
        }

        _plot++;
        _nextAt = nowMs + _intervalMs;
    }

    public void Stop(string reason)
    {
        if (!_running) return;
        _running = false;
        _log(0xFF, "农场中止：" + reason);
    }
}
