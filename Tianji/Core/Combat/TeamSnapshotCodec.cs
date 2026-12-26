namespace Tianji.Core.Combat;

// 开战 SpiritInfo +10、背包条目 +42 均为同一大端字。方案从 1 起，见 AddTypeTable。
internal readonly record struct IntimacyReading(byte? Closeness, byte? Affiliation, byte? AddPlan)
{
    internal static IntimacyReading Decode(ushort word)
    {
        int closeness = word & 127, affiliation = (word >> 7) & 7, plan = word >> 10;
        return new(closeness <= 100 ? (byte)closeness : null,
            affiliation is >= 1 and <= 6 ? (byte)affiliation : null,
            plan is >= 1 and <= 51 ? (byte)plan : null);
    }
}

/// <summary>0xB061A 队伍快照里的一只宠：服务端槽位 / 物种 / 等级 / 技能与当前 PP / 捕获时间（实例 UID）。</summary>
public sealed record TeamPet(int Slot, int Species, int Level, IReadOnlyList<TeamSkill> Skills, uint CatchTime = 0)
{
    /// <summary>攻击 / 防御 / 魔攻 / 魔抗 / 速度 / 精力。空列表表示未确认。</summary>
    public IReadOnlyList<ushort> Talents { get; init; } = Array.Empty<ushort>();
    /// <summary>已分配努力值，顺序与天赋相同。空列表表示未确认。</summary>
    public IReadOnlyList<byte> Efforts { get; init; } = Array.Empty<byte>();
    public ushort? EffortAvailable { get; init; }
    public byte? NatureId { get; init; }
    internal IntimacyReading Intimacy { get; init; }
    public byte? Closeness => Intimacy.Closeness;
    public byte? Affiliation => Intimacy.Affiliation;
    public byte? AddPlan => Intimacy.AddPlan;
    public ushort? BagHp { get; init; }
    public ushort? BagMaxHp { get; init; }
    /// <summary>本人背包下发的面板能力；不是种族值或战内强化后能力。null 表示未确认。</summary>
    public ushort? PanelAttack { get; init; }
    public ushort? PanelDefense { get; init; }
    public ushort? PanelMagic { get; init; }
    public ushort? PanelMagicDefense { get; init; }
    public ushort? PanelSpeed { get; init; }
}

/// <summary>技能 id + 当前剩余 PP（0xB061A 每技能 4 B：u16 id + u8 pp + u8 0）。</summary>
public readonly record struct TeamSkill(ushort Id, int Pp);

/// <summary>
/// 0xB061A 队伍/背包快照解码。纯函数，便于单测。
/// 每只长度为 80 + 4×技能数。4 技能为 96 B，3 技能为 92 B，2 技能为 88 B。
/// 同帧里 0xDA5 皓彩泽芳出现过 9/12，证明该字节是"当前 PP"而不是上限。
/// </summary>
public static class TeamSnapshotCodec
{
    public const int EntrySize = 96;
    public const int SkillOffset = 72;
    public const int SkillSize = 4;
    public const int SpeciesOffset = 23;
    public const int LevelOffset = 25;
    private const int TalentOffset = 58;
    private const int TalentCount = 6;
    private const int EffortOffset = 64;
    private const int NatureOffset = 30; // 官方 SpiritDataReader.temper，性格 ID 从 1 开始。
    // 每只记录的 +21 开始是 P_BagSpiritData，其中 maxHP +23，当前 HP +35。
    private const int MaxHpOffset = 44;
    // 官方 P_BagSpiritData.read：maxHP 后依次为 PA / PD / MA / MD / SP，均为 u16 BE。
    private const int PanelStatsOffset = 46;
    private const int HpOffset = 56;
    public const int SkillCountOffset = 71;
    public const int CatchTimeOffset = 32;
    private const int FixedEntryBytes = EntrySize - 4 * SkillSize;

    /// <summary>捕获时间看起来像 unix 秒（2005 ~ 2100）才收，防止偏移错位时存进垃圾。</summary>
    private static uint CatchAt(byte[] body, int off)
    {
        if (off < 0 || off + 4 > body.Length) return 0;
        uint v = (uint)((body[off] << 24) | (body[off + 1] << 16) | (body[off + 2] << 8) | body[off + 3]);
        return v >= 1104537600u && v <= 4102444800u ? v : 0;
    }

    public static List<TeamPet> Parse(byte[] body)
    {
        if (!TryReadHeader(body, out int count, out int e) || count == 0) return new List<TeamPet>();

        var pets = new List<TeamPet>(count);
        for (int i = 0; i < count; i++)
        {
            var pet = ParseEntry(body, e, i + 1, out int size);
            if (pet is null)
                return new List<TeamPet>(); // 整份无效，避免用错位/截断的数据覆盖已确认的队伍。
            pets.Add(pet);
            e += size;
        }
        return pets;
    }

    internal static TeamPet? ParseEntry(byte[] body, int e, int slot, out int size)
    {
        size = 0;
        if (e < 0 || body.Length - e < FixedEntryBytes) return null;
        int species = ReadU16(body, e + SpeciesOffset);
        int level = body[e + LevelOffset];
        int skillCount = ReadU16(body, e + SkillCountOffset - 1);
        size = FixedEntryBytes + skillCount * SkillSize;
        if (species == 0 || level is < 1 or > 100 || skillCount > 4 || body.Length - e < size) return null;

        var skills = new List<TeamSkill>(skillCount);
        for (int j = 0; j < skillCount; j++)
        {
            int off = e + SkillOffset + j * SkillSize;
            ushort id = ReadU16(body, off);
            if (id > 0) skills.Add(new TeamSkill(id, body[off + 2]));
        }
        var talentBytes = body.AsSpan(e + TalentOffset, TalentCount);
        ushort[] talents = Array.Empty<ushort>();
        if (talentBytes.IndexOfAnyExceptInRange((byte)0, (byte)31) < 0)
        {
            talents = new ushort[TalentCount];
            for (int j = 0; j < talents.Length; j++) talents[j] = talentBytes[j];
        }
        ushort maxHp = ReadU16(body, e + MaxHpOffset);
        byte nature = body[e + NatureOffset];
        return new TeamPet(slot, species, level, skills, CatchAt(body, e + CatchTimeOffset))
        {
            Talents = talents,
            Intimacy = IntimacyReading.Decode(ReadU16(body, e + 42)),
            // 官方 SpiritDataReader：记录以 surplus 开头，六维努力紧随天赋。
            EffortAvailable = ReadU16(body, e),
            Efforts = body.AsSpan(e + EffortOffset, TalentCount).ToArray(),
            NatureId = nature is >= 1 and <= 25 ? nature : null,
            BagHp = maxHp > 0 ? ReadU16(body, e + HpOffset) : null,
            BagMaxHp = maxHp > 0 ? maxHp : null,
            PanelAttack = maxHp > 0 ? ReadPositiveU16(body, e + PanelStatsOffset) : null,
            PanelDefense = maxHp > 0 ? ReadPositiveU16(body, e + PanelStatsOffset + 2) : null,
            PanelMagic = maxHp > 0 ? ReadPositiveU16(body, e + PanelStatsOffset + 4) : null,
            PanelMagicDefense = maxHp > 0 ? ReadPositiveU16(body, e + PanelStatsOffset + 6) : null,
            PanelSpeed = maxHp > 0 ? ReadPositiveU16(body, e + PanelStatsOffset + 8) : null,
        };
    }

    public static bool IsEmptySnapshot(byte[] body) => TryReadHeader(body, out int count, out _) && count == 0;

    private static ushort ReadU16(byte[] body, int offset) => (ushort)((body[offset] << 8) | body[offset + 1]);

    private static ushort? ReadPositiveU16(byte[] body, int offset)
    {
        ushort value = ReadU16(body, offset);
        return value > 0 ? value : null;
    }

    private static bool TryReadHeader(byte[]? body, out int count, out int position)
    {
        count = position = 0;
        if (body is not { Length: >= 9 }) return false;
        try
        {
            var reader = new CombatReader(body);
            if (CombatCodec.ReadReturnCode(reader).Code != 0) return false;
            reader.U8(); // 跟随宠物
            count = reader.U16();
            position = reader.Position;
            return count <= 6;
        }
        catch (CombatDecodeException) { return false; }
    }
}
