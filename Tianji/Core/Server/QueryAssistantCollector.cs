using Tianji.Core.Combat;
using Tianji.Core.Replay;

namespace Tianji.Core.Server;

internal sealed class QueryAssistantCollector
{
    private readonly object _gate = new();
    private readonly Dictionary<uint, (uint Account, uint Target, long At, uint? Season)> _rankRequests = new();
    private readonly Dictionary<(uint Account, uint Target), (QueryRank Rank, long At)> _localRanks = new();
    private uint _observedAccount;
    private LadderProfile? _ladderProfile;
    private (uint Account, uint? Season, long At) _ladderSeason;
    private (uint Account, int Level, long At) _ownLadderRank;
    private long _lastLadderSeenAt, _ladderBackoffUntil;
    internal Action<string>? RankUploadTrace { get; set; }
    public void ResetConnection()
    {
        lock (_gate)
        {
            _rankRequests.Clear();
            _localRanks.Clear();
            _ladderProfile = null;
            _ladderSeason = default;
            _ownLadderRank = default;
        }
    }

    public QueryLadder[] LocalLadder => [];

    /// <summary>最近一次 0x0B0514 个人战绩（算天梯匹配 key 用）。</summary>
    public LadderProfile? CurrentLadderProfile
    {
        get { lock (_gate) return _ladderProfile; }
    }

    /// <summary>
    /// 现在能不能自己发 0x0B0515：60 秒内已经收到过榜回包（说明游戏刚自己查过）就不发，
    /// 上一次回包是失败（例如"未上榜"）就退避，免得跟游戏自己的榜单请求抢回包。
    /// </summary>
    public bool LadderQuerySafe(long now) =>
        now >= Volatile.Read(ref _ladderBackoffUntil) &&
        now - Volatile.Read(ref _lastLadderSeenAt) >= 60_000;
    private const long RankFreshnessMs = 600_000;

    public QueryRank? LocalRank(uint account, uint target, long battleStartedAt)
    {
        if (account == 0 || account != target) return null;
        lock (_gate)
        {
            return _localRanks.TryGetValue((account, target), out var rank) && rank.At >= battleStartedAt - RankFreshnessMs
                ? rank.Rank : null;
        }
    }

    public int? LocalLadderRank(uint account, uint target, long battleStartedAt)
    {
        if (account == 0 || account != target) return null;
        lock (_gate)
        {
            if (_ownLadderRank.Account == account && _ownLadderRank.At >= battleStartedAt - RankFreshnessMs)
                return _ownLadderRank.Level;
            return LocalRank(account, target, battleStartedAt)?.RankLevel;
        }
    }
    public void ForgetRankRequest(uint account, uint serial)
    {
        lock (_gate)
            if (_rankRequests.TryGetValue(serial, out var request) && request.Account == account)
                _rankRequests.Remove(serial);
    }

    public void ObserveSent(Adf.Frame frame)
    {
        // 只读帧头确认账号切换；不读取、保存或复用进房 token。
        if (frame.Head.CmdId is LiveProto.CmdLoginRoom or LiveProto.CmdDirRecommend && frame.Head.Uin != 0)
        {
            lock (_gate)
            {
                if (_observedAccount != frame.Head.Uin) ResetConnection();
                _observedAccount = frame.Head.Uin;
                _rankRequests.Clear();
            }
            return;
        }
        if (frame.Head.CmdId == QueryAssistantWire.CmdRank && frame.Head.Uin != 0)
        {
            var target = QueryAssistantWire.DecodeRankTarget(frame.Body);
            if (target == 0 || target != frame.Head.Uin) return;
            lock (_gate)
            {
                if (_rankRequests.Count >= 128) _rankRequests.Clear();
                _rankRequests[frame.Head.Serial] = (frame.Head.Uin, target, Environment.TickCount64, RecentSeason(frame.Head.Uin));
            }
        }
    }

    public uint ObserveReceived(Adf.Frame frame)
    {
        if (frame.Head.CmdId == QueryAssistantWire.CmdLadderProfile)
        {
            if (QueryAssistantWire.DecodeLadderProfile(frame.Body) is not { } profile) return 0;
            lock (_gate)
            {
                _ladderProfile = profile;
                if (frame.Head.Uin != 0)
                {
                if (_ladderSeason.Account == frame.Head.Uin && _ladderSeason.Season != profile.Season) _localRanks.Clear();
                    _ladderSeason = (frame.Head.Uin, profile.Season, Environment.TickCount64);
                }
            }
            if (frame.Head.Uin != 0 && profile.RankLevel is >= 0 and <= 25)
            {
                // 个人战绩的段位属于回包账号，榜单没有收录本人时也可以通过现有共享授权上报。
                ObserveOwnLadderRank(frame.Head.Uin, profile.RankLevel, profile.Season);
            }
            return frame.Head.Uin != 0 && profile.RankLevel is >= 0 and <= 25 ? frame.Head.Uin : 0;
        }
        if (frame.Head.CmdId == QueryAssistantWire.CmdLadder)
        {
            long seenAt = Environment.TickCount64;
            Volatile.Write(ref _lastLadderSeenAt, seenAt);
            var rows = QueryAssistantWire.DecodeLadder(frame.Body);
            if (rows.Length == 0)
            {
                // 失败/空回包（比如这个号本赛季没排位）：半小时内别再自己发榜请求。
                Volatile.Write(ref _ladderBackoffUntil, seenAt + 1_800_000);
                return 0;
            }
            foreach (var row in rows)
                if (frame.Head.Uin != 0 && row.Uin == frame.Head.Uin && row.RankLevel is >= 0 and <= 25)
                    ObserveOwnLadderRank(frame.Head.Uin, row.RankLevel.Value, null);
            return 0;
        }
        if (frame.Head.CmdId != QueryAssistantWire.CmdRank) return 0;
        lock (_gate)
        {
            long now = Environment.TickCount64;
            if (!_rankRequests.TryGetValue(frame.Head.Serial, out var request) || request.Account != frame.Head.Uin)
                return 0;
            _rankRequests.Remove(frame.Head.Serial);
            if (request.Target != frame.Head.Uin || now - request.At > 20_000 || QueryAssistantWire.DecodeRank(request.Target, frame.Body) is not { } rank)
                return 0;

            // 本地段位缓存只接收能与请求配对的官方回包。
            uint changedUin = 0;
            if (rank.RankLevel is >= 0 and <= 25 || rank.MaxStar is { } star && star.IsValid())
            {
                if (rank.Uin != request.Account) return 0;
                var key = (request.Account, rank.Uin);
                if (_localRanks.Count >= 256 && !_localRanks.ContainsKey(key))
                    _localRanks.Clear();
                _localRanks[key] = (rank, now);
                changedUin = rank.Uin;
            }
            return changedUin;
        }
    }

    private uint? RecentSeason(uint uin) => _ladderSeason.Account == uin &&
        Environment.TickCount64 - _ladderSeason.At <= RankFreshnessMs ? _ladderSeason.Season : null;

    private void ObserveOwnLadderRank(uint uin, int ladderLevel, uint? season)
    {
        lock (_gate) _ownLadderRank = (uin, ladderLevel, Environment.TickCount64);
    }
    // 这些通知仅用于原版私有采集；本地战斗状态由 CombatModel/CombatRules 维护。
    public void SetSharing(SharedDataPermit? permit) { }
    public void ClearBattle() { }
    public byte[]? RoomToken(uint uin) => null;
    public void ObservePlayer(PlayerProfile player, uint gameUin) { }
    public void StartBattle(StartResponse start, uint gameUin, bool delayMeasured) { }
    public void Settle(FightResult result, bool delayMeasured, int delayCount) { }
    public void TrySend() { }
}
