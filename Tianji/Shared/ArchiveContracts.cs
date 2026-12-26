using System.Reflection;

namespace Tianji.Huiying;

[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveSkill(uint Id, string Name, int? Pp);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchivePet(uint Species, string Name, int Level, int Slot = 0,
    uint? Instance = null, int? Hp = null, int? MaxHp = null, ArchiveSkill[]? Skills = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveMove(uint Round, string Side, int Slot, string Action, int? StateSequence = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchivePp(uint Id, int? Pp, int ObservedSequence);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchivePetState(int Slot, int? Hp, int? MaxHp, int HpObservedSequence, ArchivePp[] Skills);
/// <summary>原始结算包之后的绝对观测值；沿用值带独立的观测序号，不冒充本次实值。</summary>
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveStatePoint(int Sequence, uint Round, string Phase, int MyActiveSlot, int RivalActiveSlot,
    ArchivePetState[] Mine, ArchivePetState[] Rival);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveDexEntry(uint Species, string Name, int State);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveFlashFrame(uint Command, string BodyHex, uint? Round = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveFlashReplay(int Version, ArchiveFlashFrame[] Frames, uint[]? SpiritIds = null, uint[]? SkillIds = null)
{
    public const int MaxFrames = 1024, MaxFrameBytes = 256 * 1024, MaxTotalBytes = 1024 * 1024;
    public const int MaxSnapshotBytes = 16 * 1024 * 1024;

    // Rendering input only. No ADF header, outgoing command, login ticket or Socket data.
    public static bool IsValid(ArchiveFlashReplay? replay)
    {
        if (replay is not { Version: 1, Frames.Length: >= 2 and <= MaxFrames } ||
            replay.Frames[0]?.Command != 0x0B0001 || replay.Frames[^1]?.Command != 0x0B0004 ||
            replay.SpiritIds is not { Length: > 0 and <= 64 } spirits || spirits.Any(id => id is 0 or > 100000) || spirits.Distinct().Count() != spirits.Length ||
            replay.SkillIds is not { Length: <= 512 } skills || skills.Any(id => id is 0 or > 65535) || skills.Distinct().Count() != skills.Length) return false;
        int bytes = 0;
        uint previous = 0;
        for (int i = 0; i < replay.Frames.Length; i++)
        {
            var frame = replay.Frames[i];
            if (frame is null || frame.Command is not (0x0B0001 or 0x0B0004 or 0x0B0007) ||
                i > 0 && frame.Command == 0x0B0001 || frame.BodyHex is not { Length: > 0 } hex ||
                (hex.Length & 1) != 0 || hex.Length > MaxFrameBytes * 2 || !hex.All(Uri.IsHexDigit)) return false;
            bytes += hex.Length / 2;
            if (bytes > MaxTotalBytes || frame.Command == 0x0B0001 && hex.Length < 16 ||
                frame.Command == 0x0B0004 && hex.Length < 8 || frame.Command == 0x0B0007 && hex.Length < 20) return false;
            if (frame.Command == 0x0B0004)
            {
                uint round = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(Convert.FromHexString(hex[..8]));
                if (round < previous || frame.Round is { } labelled && labelled != round) return false;
                previous = round;
            }
            else if (frame.Round is { } boundaryRound && boundaryRound != previous) return false;
        }
        return true;
    }
}
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveBattle(string Id, DateTimeOffset? OpenedAt, int Mode, int? Result,
    string MyName, uint Opponent, string OpponentName, ArchivePet[] Mine, ArchivePet[] Rival, ArchiveMove[] Moves,
    ArchiveStatePoint[]? StatePoints = null, int TimelineVersion = 0, bool TimelineComplete = true,
    ArchiveFlashReplay? FlashReplay = null);

[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveIdentity(string Nickname, int RoleLevel, int TrainerLevel, uint TrainerExp,
    uint GuardianPetId, uint GuardianPetLevel, DateTimeOffset ObservedAt, string Source);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveLadder(int RankLevel, DateTimeOffset ObservedAt, string Source, int? Wins = null,
    DateTimeOffset? WinsObservedAt = null)
{
    // 0514 只有段位，0631 才有胜场。各取最新观测，不能让一次段位刷新抹掉胜场或刷新其时间。
    public static ArchiveLadder? Merge(ArchiveLadder? before, ArchiveLadder? incoming)
    {
        if (before is null) return incoming;
        if (incoming is null) return before;
        var rank = incoming.ObservedAt >= before.ObservedAt ? incoming : before;
        var wins = incoming.Wins is not null && (before.Wins is null ||
            (incoming.WinsObservedAt ?? incoming.ObservedAt) >= (before.WinsObservedAt ?? before.ObservedAt)) ? incoming : before;
        return rank with { Wins = wins.Wins, WinsObservedAt = wins.Wins is null ? null : wins.WinsObservedAt ?? wins.ObservedAt };
    }
}
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveElementBest(int Rank, int SmallRank, int Star, DateTimeOffset ObservedAt, string Source,
    int? Wins = null, int? Fights = null, bool HasRank = true, DateTimeOffset? StatisticsObservedAt = null)
{
    public static ArchiveElementBest? Merge(ArchiveElementBest? before, ArchiveElementBest? incoming)
    {
        if (before is null) return incoming;
        if (incoming is null) return before;
        var rank = incoming.ObservedAt >= before.ObservedAt ? incoming : before;
        var stats = incoming.Wins is not null && incoming.Fights is not null && (before.Wins is null || before.Fights is null ||
            (incoming.StatisticsObservedAt ?? incoming.ObservedAt) >= (before.StatisticsObservedAt ?? before.ObservedAt)) ? incoming : before;
        return rank with { Wins = stats.Wins, Fights = stats.Fights,
            StatisticsObservedAt = stats.Wins is null || stats.Fights is null ? null : stats.StatisticsObservedAt ?? stats.ObservedAt };
    }
}
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveRoleDetails(uint BirthTime, uint Stamina, uint Wisdom, uint Charm, int TitleId, int TitleLevel,
    DateTimeOffset ObservedAt, string Source);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveProfile(ArchiveIdentity? Identity = null, ArchiveLadder? Ladder = null,
    ArchiveElementBest? ElementBest = null, ArchiveRoleDetails? Details = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveCollectionInfo(int Count, bool Complete, DateTimeOffset ObservedAt,
    int? Caught = null, int? Seen = null, int? Released = null, int? Unknown = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveBattleTotals(int Count, int Wins, int Losses, int Escapes);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveMe(uint Account, DateTimeOffset ExpiresAt, ArchiveProfile? Profile,
    ArchiveCollectionInfo? Bag, ArchiveCollectionInfo? Warehouse, ArchiveCollectionInfo? Pokedex, ArchiveBattleTotals Battles,
    int? CloudRetentionDays = null);

/// <summary>仅包含展示资料。未知或未收齐的列表不冒充完整快照。</summary>
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveSnapshot(uint Account, string Kind, DateTimeOffset ObservedAt, bool Complete,
    string Source, ArchivePet[] Pets, uint[] Species, ArchiveBattle? Battle = null, int SchemaVersion = 1,
    ArchiveDexEntry[]? Pokedex = null, ArchiveProfile? Profile = null, DateTimeOffset? CloudExpiresAt = null);

[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveLineupPet(uint Species, string Name, int Slot);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveSummary(string Id, string Kind, DateTimeOffset ObservedAt, bool Complete,
    string Source, int Count, string? OpponentName, uint? Opponent, int? Result, DateTimeOffset? OpenedAt,
    int? Mode = null, ArchiveLineupPet[]? Mine = null, ArchiveLineupPet[]? Rival = null, uint? RecordedRound = null,
    int? TimelineVersion = null, DateTimeOffset? CloudExpiresAt = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveRetentionPolicy(int RetentionDays, DateTimeOffset ServerTime, bool SupportsRestore = true);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveUploadReceipt(bool Ok = true, string? Id = null, bool? Stored = null,
    string? Reason = null, DateTimeOffset? CloudExpiresAt = null);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchivePairing(string Code, DateTimeOffset ExpiresAt);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveSession(string Token, uint Account, DateTimeOffset ExpiresAt);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveConsentRequest(uint Account, bool Enabled);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveAccountRequest(uint Account);
[Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed record ArchiveRedeemRequest(string Code);
