using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Tianji.Core.Chat;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using Tianji.Core.Server;

namespace Tianji.UI;

/// <summary>
/// 只读战斗快照，聊天单独走 HTTPS。收件和展示分开，玩家打开聊天时才创建窗口。
/// </summary>
public sealed partial class GameForm
{
    private TianjiChatSession? _chatSession;
    private TianjiChatWindow? _chatWindow;
    private TianjiChatEntry? _chatEntry;
    private uint _chatPeerUin;
    private uint _chatMeUin;
    private long _chatBattleToken;
    private string _chatPeerNick = "";
    private string _chatPeerMasked = "";
    private bool _chatPeerFound;
    private int _chatProbeSerial;
    private int _chatRefreshQueued;
    private Point _chatAnchor;
    private bool _chatAnchorSet;

    private int TitleToolsLeft
    {
        get
        {
#if TIANJI_FLASH_PROBE
            if (!SnapshotMode) return Math.Min(LiveToggleRect.Left, VisualProbeTitleRect.Left);
#endif
            return LiveToggleRect.Left;
        }
    }
    private Rectangle ChatEntryRect => new(TitleToolsLeft - 76, 4, 70, 22);

    private void InitTianjiChat()
    {
        var entry = new TianjiChatEntry(_ui) { Visible = false, Bounds = S(ChatEntryRect) };
        _chatEntry = entry;
        entry.Click += (_, _) => OnChatEntryClick();
        Controls.Add(entry);
        _basicSettings.TianjiChatChanged += OnTianjiChatSettingChanged;
        Move += (_, _) => FollowTianjiChatWindows();
        SizeChanged += (_, _) => { entry.Bounds = S(ChatEntryRect); UpdateChatPolling(); };
        VisibleChanged += (_, _) => UpdateChatPolling();
    }

    private void UpdateChatPolling()
    {
        if (_chatSession is null) return;
        var mode = !Visible || WindowState == FormWindowState.Minimized ? ChatReceiveMode.Paused
            : _chatWindow?.Visible == true ? ChatReceiveMode.Conversation : ChatReceiveMode.Notifications;
        if (_chatSession.SetReceiveMode(mode) && mode == ChatReceiveMode.Conversation)
            QueueChatRefresh();
    }

    /// <summary>每份战斗快照都会走到这里；只在「开战 / 脱战」两种转折上真正做事。</summary>
    private void SyncTianjiChat(BattleSnapshot snapshot)
    {
        if (IsDisposed || SnapshotMode) return;
        if (!snapshot.InBattle || Replaying || _battle is not { InBattle: true, ReplayActive: false, CurrentBattleByRoutine: false })
        {
            if (_chatPeerUin != 0) StopTianjiChat("battle-end");
            return;
        }

        var state = snapshot.State;
        long token = _battle?.BattleStartedAt ?? 0;
        uint rival = state.RivalUin;
        uint me = state.MyUin;
        if (!ChatText.IsSupportedBattle(state.CombatType) || !ChatText.IsSupportedRival(me, rival))
        {
            if (_chatPeerUin != 0) StopTianjiChat("not-pvp");
            return;
        }
        if (token == _chatBattleToken && rival == _chatPeerUin && me == _chatMeUin) return;

        StopTianjiChat("new-battle");
        _chatBattleToken = token;
        _chatPeerUin = rival;
        _chatMeUin = me;
        _chatPeerNick = state.RivalName ?? "";
        _chatPeerMasked = ChatText.MaskQq(rival);
        int serial = ++_chatProbeSerial;
        string localName = _chatPeerNick;
        _ = Task.Run(() => ProbeTianjiPeerAsync(me, rival, token, serial, localName));
    }

    /// <summary>每局查询一次对手身份，得到确认后显示聊天入口。</summary>
    private async Task ProbeTianjiPeerAsync(uint me, uint peer, long token, int serial, string localName)
    {
        ChatPeerReply reply;
        try
        {
            if (!TianjiServerLicense.Enabled) return;
            reply = await TianjiChatClient.PeerAsync(me, peer, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 断网 / 服务端没接这条接口 / 未授权：一律当成「不是天机用户」，不弹任何框。
            return;
        }
        if (ClientDiagnostics.Enabled)
            ClientDiagnostics.Record("tianji_chat_peer", ClientDiagnostics.Fields(("found", reply.Found),
                ("elapsedBattleMs", Environment.TickCount64 - token)));
        // 切换对局时已收起旧入口，查不到对手时无需刷新界面。
        if (!reply.Found || IsDisposed || Disposing || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() => ApplyTianjiPeer(me, peer, token, serial, localName, reply)));
        }
        catch (InvalidOperationException) { }
    }

    private void ApplyTianjiPeer(uint me, uint peer, long token, int serial, string localName, ChatPeerReply reply)
    {
        if (IsDisposed || Disposing || _chatEntry is not { } entry) return;
        if (token != _chatBattleToken || me != _chatMeUin || peer != _chatPeerUin || serial != _chatProbeSerial || Replaying
            || _battle is not { InBattle: true, ReplayActive: false } || _battle.BattleStartedAt != token) return;
        string nick = !string.IsNullOrWhiteSpace(reply.Nickname) ? reply.Nickname!.Trim() : localName;
        if (string.IsNullOrWhiteSpace(nick)) nick = "天机用户";
        _chatPeerNick = nick;
        _chatPeerMasked = string.IsNullOrWhiteSpace(reply.MaskedQq) ? ChatText.MaskQq(peer) : reply.MaskedQq;
        _chatPeerFound = true;
        entry.SetPeer(nick, _chatPeerMasked, Program.Config.TianjiChatEnabled);
        entry.Bounds = S(ChatEntryRect);
        entry.Visible = true;
        Invalidate(TitleBarClientRect);
        if (Program.Config.TianjiChatEnabled) StartChatSession();
    }

    private void StartChatSession()
    {
        if (_chatSession is not null) return;
        var session = new TianjiChatSession(_chatMeUin, _chatPeerUin, _chatPeerNick, _chatPeerMasked,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        _chatSession = session;
        session.Changed += QueueChatRefresh;
        UpdateChatPolling();
        _ = Task.Run(session.StartAsync);
    }

    private void QueueChatRefresh()
    {
        if (IsDisposed || Disposing || !IsHandleCreated || Interlocked.Exchange(ref _chatRefreshQueued, 1) != 0) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _chatRefreshQueued, 0);
                RefreshChatView();
            }));
        }
        catch (InvalidOperationException) { Interlocked.Exchange(ref _chatRefreshQueued, 0); }
    }

    private void RefreshChatView(bool opened = false)
    {
        if (_chatSession is not { } session || IsDisposed || Disposing) return;
        if (Visible && WindowState != FormWindowState.Minimized && _chatWindow is { Visible: true, IsDisposed: false } window)
        {
            if (window.Pull()) QueueChatRefresh();
            if (opened || window.ContainsFocus || Form.ActiveForm == window)
                session.History.MarkReadThrough(window.RenderedCount);
        }
        _chatEntry?.SetUnread(session.History.Unread);
    }

    private bool IsCurrentChatBattle => _chatPeerFound && !Replaying
        && _battle is { InBattle: true, ReplayActive: false } && _battle.BattleStartedAt == _chatBattleToken;

    private void OnChatEntryClick()
    {
        if (!IsCurrentChatBattle || _chatEntry is null) return;
        if (Program.Config.TianjiChatEnabled) { OpenTianjiChatWindow(); return; }

        int serial = _chatProbeSerial;
        _chatEntry.ShowEnableChoice(() =>
        {
            if (serial != _chatProbeSerial || !IsCurrentChatBattle) return;
            _basicSettings.EnableTianjiChat();
            OpenTianjiChatWindow();
        });
    }

    private void OpenTianjiChatWindow()
    {
        if (_chatSession is not { } session) return;
        long started = Stopwatch.GetTimestamp();
        if (_chatWindow is null)
        {
            _chatWindow = new TianjiChatWindow(session) { Owner = this };
            _chatWindow.VisibleChanged += (_, _) => UpdateChatPolling();
            _chatWindow.Activated += (_, _) => RefreshChatView(opened: true);
        }
        if (!_chatWindow.Visible)
        {
            PlaceTianjiChatWindow(_chatWindow);
            _chatWindow.Show();
            RecordChatUiTime("chat_window", started);
        }
        _chatWindow.Activate();
        _chatWindow.FocusComposer();
        RefreshChatView(opened: true);
    }

    private void RecordChatUiTime(string component, long started)
    {
        if (ClientDiagnostics.Enabled)
            ClientDiagnostics.Record("tianji_chat_ui", ClientDiagnostics.Fields(("component", component),
                ("elapsedBattleMs", Environment.TickCount64 - _chatBattleToken),
                ("durationMs", Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 2))));
    }

    private void CloseChatSession()
    {
        var session = _chatSession;
        _chatSession = null;
        if (session is not null)
        {
            session.Changed -= QueueChatRefresh;
            session.Dispose();
        }
        var window = _chatWindow;
        _chatWindow = null;
        if (window is { IsDisposed: false }) window.CloseFromOwner();
        _chatEntry?.SetUnread(0);
    }

    private void StopTianjiChat(string reason)
    {
        _chatProbeSerial++;
        CloseChatSession();
        if (_chatEntry is not null) _chatEntry.Visible = false;
        _chatPeerUin = 0;
        _chatMeUin = 0;
        _chatBattleToken = 0;
        _chatPeerFound = false;
        if (!Disposing && !IsDisposed) Invalidate(TitleBarClientRect);
        _ = reason;
    }

    private void OnTianjiChatSettingChanged()
    {
        if (IsDisposed || !IsCurrentChatBattle) return;
        _chatEntry?.SetPeer(_chatPeerNick, _chatPeerMasked, Program.Config.TianjiChatEnabled);
        if (Program.Config.TianjiChatEnabled) StartChatSession();
        else CloseChatSession();
    }

    private void PlaceTianjiChatWindow(TianjiChatWindow window)
    {
        var area = RectangleToScreen(ClientRectangle);
        var screen = Screen.FromControl(this).WorkingArea;
        int x = area.Right + window.Width <= screen.Right ? area.Right
            : area.Left - window.Width >= screen.Left ? area.Left - window.Width : area.Right - window.Width - 16;
        var point = new Point(x, area.Top + 48);
        window.Location = ClampToScreen(point, window.Size);
    }

    private static Point ClampToScreen(Point point, Size size)
    {
        var screen = Screen.FromPoint(point).WorkingArea;
        return new Point(
            Math.Clamp(point.X, screen.Left, Math.Max(screen.Left, screen.Right - size.Width)),
            Math.Clamp(point.Y, screen.Top, Math.Max(screen.Top, screen.Bottom - size.Height)));
    }

    private void FollowTianjiChatWindows()
    {
        if (WindowState == FormWindowState.Minimized || _animating || Left <= -10000) return;
        var now = Location;
        if (!_chatAnchorSet) { _chatAnchor = now; _chatAnchorSet = true; return; }
        int dx = now.X - _chatAnchor.X, dy = now.Y - _chatAnchor.Y;
        _chatAnchor = now;
        if (dx == 0 && dy == 0) return;
        if (_chatWindow is { IsDisposed: false, Visible: true } window)
            window.Location = new Point(window.Left + dx, window.Top + dy);
    }
}
