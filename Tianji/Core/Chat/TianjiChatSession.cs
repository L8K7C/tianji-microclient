using Tianji.Core.Server;

namespace Tianji.Core.Chat;

/// <summary>
/// 一局对战内共用一个收件游标。收起聊天窗后仍可收信，退出战斗或关闭聊天设置时离房。
///
/// 硬约束（AGENTS.md 第 1 节）：这里只有 Http 请求，没有 SocketTap / InjectFrame / 任何游戏帧；
/// 失败一律静默（最多自动重试一次），不弹框、不阻塞 UI 线程。
/// </summary>
internal sealed class TianjiChatSession : IDisposable
{
    private readonly uint _me;
    private readonly uint _peer;
    private readonly long _battleAt;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    public ChatHistory History { get; } = new();
    private readonly ChatRateGate _rate = new();
    private readonly SemaphoreSlim _pollRequested = new(0, 1);
    private volatile ChatReceiveMode _mode = ChatReceiveMode.Paused;
    private long _roomId;
    private string _status = "正在连接…";
    private bool _online;
    private bool _receiveStopped;
    private bool _disposed;

    public TianjiChatSession(uint me, uint peer, string peerNickname, string maskedQq, long battleAt)
    {
        _me = me;
        _peer = peer;
        _battleAt = battleAt;
        PeerNickname = string.IsNullOrWhiteSpace(peerNickname) ? "天机用户" : peerNickname.Trim();
        MaskedQq = maskedQq;
    }

    public uint PeerUin => _peer;
    public string PeerNickname { get; private set; }
    public string MaskedQq { get; private set; }

    /// <summary>后台线程触发；订阅方自己 BeginInvoke 到 UI 线程。</summary>
    public event Action? Changed;

    public bool IsOpen
    {
        get { lock (_gate) return _roomId > 0; }
    }

    public string Status
    {
        get { lock (_gate) return _status; }
    }

    public bool PeerOnline
    {
        get { lock (_gate) return _online; }
    }

    /// <summary>
    /// 仅供 --shot-chat 截图：往没有房间的会话里塞几行样例，走同一套渲染；
    /// 不发任何请求，也不参与真实聊天。
    /// </summary>
    internal void PreviewSeed(string peerNickname, IReadOnlyList<(bool Mine, string Body)> lines)
    {
        if (!string.IsNullOrWhiteSpace(peerNickname)) PeerNickname = peerNickname.Trim();
        lock (_gate)
        {
            foreach (var (mine, body) in lines)
                History.Append(new ChatLine(History.Cursor + 1, mine, body, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            _status = "已连接 · 对方在线（预览）";
        }
    }

    /// <summary>进房并拉起轮询。失败只改状态文本，不外抛。</summary>
    public async Task<bool> StartAsync()
    {
        try
        {
            var join = await TianjiChatClient.JoinAsync(_me, _peer, _battleAt, _cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed)
                {
                    _ = TianjiChatClient.LeaveAsync(join.RoomId, _me, CancellationToken.None);
                    return false;
                }
                _roomId = join.RoomId;
                _online = join.PeerOnline;
                _status = join.PeerOnline ? "已连接 · 对方在线" : "已连接 · 对方不在线";
                if (_mode != ChatReceiveMode.Paused) RequestPollLocked();
                if (!string.IsNullOrWhiteSpace(join.PeerNickname)) PeerNickname = join.PeerNickname!.Trim();
                if (!string.IsNullOrWhiteSpace(join.MaskedQq)) MaskedQq = join.MaskedQq;
            }
            Notify();
            _ = PumpAsync(_cts.Token);
            return true;
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            lock (_gate) _status = DescribeStartFailure(ex);
            Notify();
            return false;
        }
    }

    /// <summary>发一条。成功返回 null，失败返回给玩家看的一句话（窗口状态行显示，不弹框）。</summary>
    public async Task<string?> SendAsync(string text)
    {
        var body = ChatText.Normalize(text, int.MaxValue);
        if (body is null) return "不能发送空白消息";
        if (ChatText.Count(body) > ChatText.MaxChars) return "每条消息最多 " + ChatText.MaxChars + " 字";
        if (Tianji.Chat.ChatContentFilter.IsBlocked(body)) return "消息含有辱骂或违禁词，请修改后再发送";
        long room;
        lock (_gate)
        {
            if (_receiveStopped) return _status;
            room = _roomId;
        }
        if (room <= 0) return "聊天还没连上";
        if (!_rate.TryTake(Environment.TickCount64))
            return "每分钟最多 " + ChatText.PerMinute + " 条，稍等一下";
        try
        {
            await TianjiChatClient.SendAsync(room, _me, body, _cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                // 由同一条轮询按服务端顺序追加。发送回执不能跨过对方尚未拉到的消息。
                RequestPollLocked();
            }
            return null;
        }
        catch (TianjiChatException ex)
        {
            return ex.Code switch
            {
                "BLOCKED_TEXT" => "消息含有辱骂或违禁词，请修改后再发送",
                "RATE_LIMITED" => "服务端限速：每分钟最多 " + ChatText.PerMinute + " 条",
                "ROOM_CLOSED" => "房间已关闭",
                _ => "发送失败（" + ex.Code + "）",
            };
        }
        catch (OperationCanceledException)
        {
            return "已离开对局，消息没发出去";
        }
        catch (Exception)
        {
            return "发送失败（网络）";
        }
    }

    // 同一房间始终只有一个拉取循环。还原主窗、打开聊天或发送后可提前唤醒。
    public bool SetReceiveMode(ChatReceiveMode mode)
    {
        lock (_gate)
        {
            var previous = _mode;
            if (mode == previous) return false;
            _mode = mode;
            if (mode > previous && _roomId > 0) RequestPollLocked();
            return true;
        }
    }

    private void RequestPollLocked()
    {
        if (!_disposed && _pollRequested.CurrentCount == 0) _pollRequested.Release();
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && IsOpen)
            {
                await _pollRequested.WaitAsync(ChatText.PollDelay(_mode), ct).ConfigureAwait(false);
                if (_mode == ChatReceiveMode.Paused || await PollOnceAsync(ct).ConfigureAwait(false)) continue;
                await Task.Delay(1000, ct).ConfigureAwait(false);
                if (_mode == ChatReceiveMode.Paused || await PollOnceAsync(ct).ConfigureAwait(false)) continue;
                lock (_gate)
                {
                    _status = "网络断了，聊天已停止（不影响对局）";
                    _receiveStopped = true;
                    _online = false;
                }
                Notify();
                return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<bool> PollOnceAsync(CancellationToken ct)
    {
        long room;
        lock (_gate) room = _roomId;
        if (room <= 0) return false;
        try
        {
            long after = History.Cursor;
            var reply = await TianjiChatClient.PollAsync(room, _me, after, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            bool added = false;
            foreach (var message in reply.Messages)
                added |= History.Append(new ChatLine(message.Id, message.Mine, message.Body, message.At));
            if (added) Notify();
            if (reply.Closed)
            {
                lock (_gate)
                {
                    if (added)
                    {
                        RequestPollLocked();
                        return true;
                    }
                    _roomId = 0;
                    _online = false;
                    _status = "对局已结束，聊天关闭";
                }
                Notify();
                return true;
            }
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string DescribeStartFailure(Exception ex) => ex switch
    {
        TianjiChatException { Code: "NO_SERVER" or "NO_LICENSE" or "HTTPS_REQUIRED" } chat => chat.Message,
        TianjiChatException { Code: "PEER_NOT_TIANJI" } => "对方不是天机用户",
        TianjiChatException { Code: "IDENTITY_MISMATCH" } => "当前授权和游戏账号对不上，聊天不可用",
        TianjiChatException { Code: "RATE_LIMITED" } => "请求太频繁，稍后再试",
        TianjiChatException chat => "聊天暂时不可用（" + chat.Code + "）",
        _ => "聊天暂时不可用（网络）",
    };

    private void Notify()
    {
        try { Changed?.Invoke(); } catch { /* 订阅方负责不抛 */ }
    }

    public void Dispose()
    {
        long room;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            room = _roomId;
            _roomId = 0;
            _status = "已离开对局，聊天关闭";
        }
        _cts.Cancel();
        if (room > 0) _ = TianjiChatClient.LeaveAsync(room, _me, CancellationToken.None);
    }
}
