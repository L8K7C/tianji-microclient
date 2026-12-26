namespace Tianji.Core.Combat;

// ---------------------------------------------------------------------------
// wire 模型（字段顺序 = 原版读写顺序；证据见 docs/COMBAT.md §5 与
// game_swf/combat_as/scripts/com/QQ/angel/plugs/Combat/net/protocol/*.as）
// ---------------------------------------------------------------------------

public sealed record ReturnCode(int Code, string Message);

public sealed record SpiritSkillInfo(ushort Id, byte PpLeft, byte IsHeredity);

public sealed record EquipInfo(uint ServerId, byte BaseAttr, byte BaseValue, byte SpecialAttr, byte SpecialValue);

public sealed class SpiritInfo
{
    public int Index { get; set; }               // 1-based
    public uint Id { get; set; }                 // 精灵（species）id
    public byte Level { get; set; }
    public byte Sex { get; set; }
    public ushort CurHp { get; set; }
    public ushort MaxHp { get; set; }
    public byte Closeness { get; set; }          // pack & 0x7f
    internal IntimacyReading? Intimacy { get; set; }
    public byte Affiliation { get; set; }        // (pack >> 7) & 7
    public List<SpiritSkillInfo> Skills { get; } = new();
    public List<EquipInfo> Equips { get; } = new();
}

public sealed record GuardianPetStats(ushort Energy, ushort Attack, ushort Defend, ushort MagicAttack, ushort MagicDefend);

public sealed record TalentInfo(ushort Type, ushort Level);

public sealed record EquipSlotRef(int Slot, ushort ItemId, int Kind = 0);

public sealed class ObjCombatInfo
{
    public byte Type { get; set; }
    public uint Id { get; set; }
    public string NickName { get; set; } = "";
    public byte ModeData { get; set; }
    public int CIndex { get; set; }
    public int CombatSpType { get; set; }
    public int CombatEfType { get; set; }
    public int CombatSpMsgType { get; set; }
    public List<SpiritInfo> Spirits { get; } = new();
    public GuardianPetStats Guardian { get; set; } = new(0, 0, 0, 0, 0);
    public List<TalentInfo> Talents { get; } = new();
    public List<ushort> Skins { get; } = new();
    public List<EquipSlotRef> EquipSlots { get; } = new();
}

public sealed class StartResponse
{
    public ReturnCode Code { get; set; } = new(0, "");
    public byte CombatType { get; set; }
    public byte CanCombat { get; set; }
    public ObjCombatInfo MyInfo { get; set; } = new();
    public ObjCombatInfo RivalInfo { get; set; } = new();
    public SpiritInfo? MyCurSpirit { get; set; }
    public SpiritInfo? RivalCurSpirit { get; set; }
    public int Trailing { get; set; }

    public bool IsEmptySuccess => Code.Code == 0 && CombatType == 0 &&
        MyInfo.Spirits.Count == 0 && RivalInfo.Spirits.Count == 0;
}

public sealed record HpVar(byte HitTimes, short HpV, ushort HpLeft);

/// <summary>攻击/buff 段的 8 项属性：i16（PReadHelp.readSpiritProperties）。</summary>
public sealed record SpiritProps(short Pa, short Pd, short Ma, short Md, short Ve, short Sp, short Dp, short Crit);

/// <summary>结算段的基础属性：i8（FightResultP.as:98-117）。坑：与攻击段宽度不同。</summary>
public sealed record SpiritProps8(sbyte Pa, sbyte Pd, sbyte Ma, sbyte Md, sbyte Ve, sbyte Sp, sbyte Dp, sbyte Crit);

public sealed record ImmunityInfo(byte ImmunityType, byte DefiniteId, ushort TypeId);

/// <summary>异常/控制类 buff。Cause 是服务端原始字节，原版未证明它代表剩余回合。</summary>
public sealed record BuffInfo(byte Id, byte BuffType, byte Cause)
{
    /// <summary>来源：帧里带的恒为 <see cref="SourceMark.Server"/>；规则层推的（例如防控 buff 候选）要显式标。</summary>
    public SourceMark Source { get; init; } = SourceMark.Server;
}

public sealed class AttackAffect
{
    public uint Id { get; set; }
    public byte Type { get; set; }
    public byte Index { get; set; }
    public bool IsPp { get; set; }
    public byte[] PpVar { get; set; } = new byte[4];
    public HpVar HpVar { get; set; } = new(0, 0, 0);
    public SpiritProps ProVars { get; set; } = new(0, 0, 0, 0, 0, 0, 0, 0);
    public bool HasAllHp { get; set; }
    public List<ushort> AllSpiritsHp { get; } = new();
    public sbyte RestrainType { get; set; }
    public ushort ImmunityNum { get; set; }
    public List<ImmunityInfo> ImmunityVars { get; } = new();
    public ushort BuffNum { get; set; }
    public List<BuffInfo> BuffVars { get; } = new();
}

public sealed class AttackResInfo
{
    // 状态层处理本动作后确认的出战位，供按动作顺序结算的血脉使用。
    internal (int Mine, int Rival)? ActiveAfter { get; set; }
    internal bool? CoercionSealApplied { get; set; }
    internal (BuffInfo[]? Mine, BuffInfo[]? Rival) CarriedEntryBuffs { get; set; }
    public uint OffenseId { get; set; }
    public byte OffenseType { get; set; }
    public byte OffenseIndex { get; set; }
    public uint DefenseId { get; set; }
    public byte DefenseType { get; set; }
    public byte DefenseIndex { get; set; }
    public byte SkillType { get; set; }
    public uint SkillId { get; set; }
    public byte SuperformType { get; set; }
    public byte Weather { get; set; }
    public byte SkillBgFlag { get; set; }
    public bool IsHurt { get; set; }
    public bool IsShaut { get; set; }
    public bool IsMiss { get; set; }
    public ushort MyProxy { get; set; }
    public ushort OtherProxy { get; set; }
    public byte MyDetreat { get; set; }
    public byte OtherDetreat { get; set; }
    public byte MyIntensify { get; set; }
    public byte OtherIntensify { get; set; }
    internal const byte LockExceptMagicAttack = 0xfb;
    // 130459 R7–10：金玉自身锁持续时，雪莉四招的 0xfffb 与对手自己报告的零锁不符。
    // 这个组合只确认自身锁。对手已有的锁等待它的独立读数更新。
    internal byte? ConfirmedTargetLock => SkillType is 1 or 5 && SkillId is >= 2622 and <= 2625
        && MyIntensify == LockExceptMagicAttack && OtherIntensify == byte.MaxValue ? null : OtherIntensify;
    public ushort MyImbuff { get; set; }
    public ushort OtherImbuff { get; set; }
    public uint FlagsRaw { get; set; }
    public byte MyImdebuff { get; set; }
    public byte OtherImdebuff { get; set; }
    public byte MyUsePp { get; set; }
    public byte OtherUsePp { get; set; }
    public byte MyImexpel { get; set; }
    public byte OtherImexpel { get; set; }
    public byte[] MySpState { get; set; } = new byte[6];
    public byte[] OtherSpState { get; set; } = new byte[6];
    public List<AttackAffect> AttackAffects { get; } = new();

    // 原版换宠动画从最后一项取随入场宠携带的异常。224458 R45 的这项没有账号和位号。
    internal IEnumerable<BuffInfo> UnaddressedEntryStatuses() =>
        SkillType == CombatSession.SkillTypeChangeSpirit && SkillId is >= 1 and <= 6
        && AttackAffects.LastOrDefault() is { Id: 0, Type: 0, Index: 0 } entry
            ? entry.BuffVars.Where(b => b.BuffType == 1 && BuffNames.Status(b.Id).Length > 0)
            : Enumerable.Empty<BuffInfo>();
}

public sealed class BuffAffect
{
    public uint Id { get; set; }
    public byte Type { get; set; }
    public byte Index { get; set; }
    public byte BuffId { get; set; }
    public HpVar HpVar { get; set; } = new(0, 0, 0);
    public SpiritProps ProVars { get; set; } = new(0, 0, 0, 0, 0, 0, 0, 0);
    public byte IsRemove { get; set; }
    public bool IsOtherPro { get; set; }
    public BuffAffect? Other { get; set; }
}

public sealed class SpiritPropertysVar
{
    public byte Index { get; set; }
    public uint Exp { get; set; }
    public byte DLevel { get; set; }
    public byte CLevel { get; set; }
    public uint NextExp { get; set; }
    public ushort Deffort { get; set; }
    public ushort Pa { get; set; }
    public ushort Dpa { get; set; }
    public ushort Pd { get; set; }
    public ushort Dpd { get; set; }
    public ushort Ma { get; set; }
    public ushort Dma { get; set; }
    public ushort Md { get; set; }
    public ushort Dmd { get; set; }
    public ushort Ve { get; set; }
    public ushort Dve { get; set; }
    public ushort Sp { get; set; }
    public ushort Dsp { get; set; }
    public ushort Dp { get; set; }
    public ushort Ddp { get; set; }
    public List<SpiritSkillInfo> CurrentSkills { get; } = new();
    public List<SpiritSkillInfo> NewSkills { get; } = new();
    public ushort EvolveSpiritId { get; set; }
}

public sealed record ObtainItem(uint Id, ushort Count);

public sealed record CapturedSpirit(uint Id, byte Level, byte Disposition, ushort[] PropertyList, ushort[] FlairList);

public sealed class CombatResultInfo
{
    public byte CanCombat { get; set; }
    public byte Finished { get; set; }
    public uint Version { get; set; }
    public List<SpiritPropertysVar> SpiritPropsVar { get; } = new();
    public List<ObtainItem> ObtainItems { get; } = new();
    public List<CapturedSpirit> SpiritInfos { get; } = new();
    public uint TrainerExp { get; set; }
    public uint HonourPoint { get; set; }
    public uint NextLevelTrainerExp { get; set; }
    public byte MeetCondition { get; set; }
    public byte ExpAddBits { get; set; }
}

public enum FightBlockKind { Attack, Buff, Result }

public sealed record FightBlock(byte Tag, FightBlockKind Kind, object Value);

public sealed class FightResult
{
    internal FightResult CopyMetadata()
    {
        var copy = (FightResult)MemberwiseClone();
        copy.Blocks = [];
        copy.ReportCutoff = null;
        return copy;
    }
    internal ContinuationCutoff? ReportCutoff { get; set; }
    public uint Round { get; set; }
    public List<FightBlock> Blocks { get; private set; } = new();
    public CombatResultInfo? CombatResInfo { get; set; }
    public uint Spirit0Uid { get; set; }
    public SpiritProps8 Spirit0Base { get; set; } = new(0, 0, 0, 0, 0, 0, 0, 0);
    public uint Spirit0CaptureRatio { get; set; }
    public uint Spirit1Uid { get; set; }
    public SpiritProps8 Spirit1Base { get; set; } = new(0, 0, 0, 0, 0, 0, 0, 0);
    public uint Spirit1CaptureRatio { get; set; }
    public int Trailing { get; set; }
}

public sealed class FightAck
{
    public ReturnCode Code { get; set; } = new(0, "");
    public byte ReqType { get; set; }
    public byte SpiritIndex { get; set; }
    public byte SkillIndex { get; set; }
    public byte PpLeft { get; set; }
    public int Trailing { get; set; }
}

public sealed class ResLoadedAck
{
    public ReturnCode Code { get; set; } = new(0, "");
    public int Trailing { get; set; }
}

public sealed class ReplaceSpirit
{
    public uint Id { get; set; }
    public byte Type { get; set; }
    public byte CanCombat { get; set; }
    public byte OldIndex { get; set; }
    public byte NewIndex { get; set; }
    public ushort BuffNum { get; set; }
    public List<BuffInfo> BuffVars { get; } = new();
    public int Trailing { get; set; }
}

public sealed class ReplaceSkillAck
{
    public ReturnCode Code { get; set; } = new(0, "");
    public byte SpiritIndex { get; set; }
    public ushort NewSkill { get; set; }
    public int Trailing { get; set; }
}

public sealed class SpiritUpgrade
{
    public byte Type { get; set; }
    public uint Version { get; set; }
    public SpiritInfo Spirit { get; set; } = new();
    public SpiritPropertysVar PropsVar { get; set; } = new();
    public int Trailing { get; set; }
}
