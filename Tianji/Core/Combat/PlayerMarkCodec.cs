namespace Tianji.Core.Combat;

/// <summary>
/// 玩家段位/昵称缓存条目。来源只有三条被动帧：
/// <list type="bullet">
/// <item><c>0x030003</c> 场景角色列表（10 B 头 + N×181 B）</item>
/// <item><c>0x03000D</c> 角色进场景（181 B 定长，ProtocolHelper.ReadRoleData）</item>
/// <item><c>0x030015</c> 玩家详情（312 B 定长，RoleDetailProcessor.as）</item>
/// </list>
/// 这里的 <c>trainerLevel</c> 是角色成长等级，按 Title_Conf 的 id=level-1 对应成长称号。
/// 游戏个人页的训练师段位另取 0x0B0631.rankLevel，不能把两个字段混用。
/// </summary>
public sealed class PlayerProfile
{
    public uint Uin { get; init; }
    public string Nickname { get; init; } = "";
    public ushort Level { get; init; }
    public byte TrainerLevel { get; init; }
    public uint TrainerExp { get; init; }
    public byte LadderLevel { get; init; }
    public uint GuardianPetId { get; init; }
    public uint GuardianPetLevel { get; init; }
    // 仅 0x030015 带完整个人资料；场景角色条目缺省为 null，不能把缺字段当成 0 覆盖。
    public PlayerRoleDetails? Details { get; init; }
    public string Source { get; init; } = "";
    /// <summary>解码消耗到的字节数（校验/日志用）。</summary>
    public int Bytes { get; init; }
}

public sealed record PlayerRoleDetails(uint BirthTime, uint Stamina, uint Wisdom, uint Charm, byte TitleId, byte TitleLevel);

/// <summary>训练师段位文案（原生 rank 模块：未定级/见习/初级/中级/高级/大师）。</summary>
public static class TrainerRank
{
    private static readonly string[] Tiers = { "", "见习", "初级", "中级", "高级", "大师" };

    /// <summary>19 → "高级训练师4段"；0 → "未定级"；&gt;25 → "未知段位"。</summary>
    public static string Text(int trainerLevel)
    {
        if (trainerLevel <= 0) return "未定级";
        int tier = (trainerLevel + 4) / 5;
        if (tier < 1 || tier >= Tiers.Length) return "未知段位";
        int seg = (trainerLevel - 1) % 5 + 1;
        return Tiers[tier] + "训练师" + seg + "段";
    }
}

/// <summary>
/// 0x030015 / 0x03000D 的只读解码。字段顺序照 AS 源码逐字段读，不做“按偏移猜”。
/// 解析失败（帧太短/ReturnCode 非 0）返回 null，调用方丢弃这一帧。
/// </summary>
public static class PlayerMarkCodec
{
    public const uint TRoleList = 0x030003;     // 场景角色列表（10 B 头 + N×181 B）
    public const uint TRoleEnter = 0x03000D;    // 角色进场景（单条 181 B）
    public const uint TUserDetail = 0x030015;   // 查询他人角色详情（312 B）

    /// <summary>0x030015 s2c：ReturnCode + uin + 16 B GBK 昵称 + 属性块（按 RoleDetailProcessor.as 读）。</summary>
    public static PlayerProfile? DecodeUserDetail(byte[] body)
    {
        var r = new CombatReader(body);
        var code = CombatCodec.ReadReturnCode(r);
        if (code.Code != 0) return null;

        var un = r.U32();
        var nick = FixedString(r, 16);
        var birthTime = r.U32();   // RoleDetailProcessor.as: birthDate（Unix 秒）
        var level = r.U16();
        r.Skip(3 * 4);             // exp / maxExp / honor
        var stamina = r.U32();     // atkp → 本人资料卡体能
        var wisdom = r.U32();      // intp → 智慧
        var charm = r.U32();       // chmp → 魅力
        r.Skip(4);                 // coin
        r.Skip(2);                 // avatarVersion
        r.Skip(9 * 4);             // avatar[9]
        r.Skip(3);                 // emblems + isVip + vipLevel
        r.Skip(3 * 4);             // magicValue / vipExpireDate / vipExpiringDays
        r.Skip(6 * 4);             // pvpJWin..pvpZEscape
        r.Skip(1);                 // pvpZConfig
        r.Skip(2);                 // bossInfoBraveMode + skyTowerMaxFloorNum
        var trainer = r.U8();
        var trainerExp = r.U32();
        var titleId = r.U8();
        var titleLevel = r.U8();
        r.Skip(2 * 4);             // avatarTransformID + avatarEffectID
        r.Skip(4);                 // diamondNum
        var guardId = r.U32();
        var guardLv = r.U32();
        r.Skip(3 * 4);             // honourPoint + fakeMedal1 + fakeMedal2
        r.Skip(3);                 // qualifyEmblem + newAdventureLastPoint + selectedMedal
        r.Skip(4);                 // footprintID
        var ladder = r.U8();
        // 可选的装扮块：namebg/paopao（8B）→ dazzle(1B)+29×u32；短包就停在 ladder。
        if (r.Remaining >= 8) r.Skip(8);
        if (r.Remaining >= 1)
        {
            r.Skip(1);
            if (r.Remaining >= 29 * 4) r.Skip(29 * 4);
        }
        return new PlayerProfile
        {
            Uin = un,
            Nickname = nick,
            Level = level,
            TrainerLevel = trainer,
            TrainerExp = trainerExp,
            LadderLevel = ladder,
            GuardianPetId = guardId,
            GuardianPetLevel = guardLv,
            Details = new(birthTime, stamina, wisdom, charm, titleId, titleLevel),
            Source = "0x030015",
            Bytes = r.Position,
        };
    }

    /// <summary>0x03000D s2c：RoleData（181 B），读到 guardianPetLv 为止。</summary>
    public static PlayerProfile? DecodeRoleData(byte[] body)
    {
        var r = new CombatReader(body);
        return ReadRoleData(r);
    }

    /// <summary>
    /// 0x030003 s2c 场景角色列表：u32 0 + u16 0 + u16 场景 + u16 条数 + N×RoleData(181 B)。
    /// </summary>
    public static List<PlayerProfile> DecodeRoleList(byte[] body)
    {
        var list = new List<PlayerProfile>();
        if (body.Length < 10) return list;
        var r = new CombatReader(body);
        r.Skip(8);
        int count = r.U16();
        for (int i = 0; i < count && r.Remaining >= 181; i++)
        {
            var p = ReadRoleData(r);
            if (p is not null) list.Add(p);
        }
        return list;
    }

    private static PlayerProfile ReadRoleData(CombatReader r)
    {
        var un = r.U32();
        var nick = FixedString(r, 16);
        var level = r.U16();
        r.Skip(76);                // skinType .. pkState（见 ProtocolHelper.ReadRoleData:65-97）
        var trainer = r.U8();
        var trainerExp = r.U32();
        r.Skip(2);                 // achieveId + titleLevel
        r.Skip(2 * 4);             // avatarTransformID + avatarEffectID
        var guardId = r.U32();
        var guardLv = r.U32();
        if (r.Remaining >= 60) r.Skip(60);   // fishingState..daPopup（凑满 181 B，列表才能对齐下一条）
        return new PlayerProfile
        {
            Uin = un,
            Nickname = nick,
            Level = level,
            TrainerLevel = trainer,
            TrainerExp = trainerExp,
            GuardianPetId = guardId,
            GuardianPetLevel = guardLv,
            Source = "0x03000D",
            Bytes = r.Position,
        };
    }

    private static string FixedString(CombatReader r, int size) =>
        CombatText.Decode(r.Bytes(size)).TrimEnd('\0');
}
