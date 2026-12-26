namespace Tianji.Core.Combat;

/// <summary>
/// 战斗 wire 编解码。逐字段对照 tools/combat_codec.mjs（该脚本 selftest 全绿），
/// 字段顺序来自 game_swf/combat_as/.../net/protocol/*.as 与 FightResultP.as。
/// </summary>
public static class CombatCodec
{
    public const uint TReqStart = 0x0B0001;   // 720897
    public const uint TResLoad = 0x0B0002;    // 720898
    public const uint TReqFight = 0x0B0003;   // 720899
    public const uint TResFight = 0x0B0004;   // 720900
    public const uint TReqCsskill = 0x0B0005; // 720901
    public const uint TReqMvend = 0x0B0006;   // 720902
    public const uint TResCs = 0x0B0007;      // 720903
    public const uint TReqAllMvend = 0x0B0008;
    public const uint TSpiritUpgrade = 0x0B001F;

    public const uint TSwapSpirits = 0x0B000C;     // ADFCmdsType.T_SWAP_SPIRITS
    public const uint TSpiritUseItem = 0x0B000F;   // ADFCmdsType.T_SPIRIT_USE_ITEM

    // ---- 基础块 ----

    public static ReturnCode ReadReturnCode(CombatReader r) => new(r.I32(), r.Str());

    public static SpiritSkillInfo ReadSkill(CombatReader r) =>
        new(r.U16(), r.U8(), r.U8());

    public static SpiritInfo ReadSpiritInfo(CombatReader r, int index, bool withEquip)
    {
        var s = new SpiritInfo
        {
            Index = index + 1,
            Id = r.U32(),
            Level = r.U8(),
            Sex = r.U8(),
            CurHp = r.U16(),
            MaxHp = r.U16(),
        };

        var pack = r.U16();
        s.Intimacy = IntimacyReading.Decode(pack);
        s.Closeness = (byte)(pack & 0x7f);
        s.Affiliation = (byte)((pack >> 7) & 7);

        var n = r.U16();
        for (int i = 0; i < n; i++) s.Skills.Add(ReadSkill(r));

        if (withEquip)
        {
            var ids = new uint[3];
            for (int i = 0; i < 3; i++) ids[i] = r.U32();
            for (int i = 0; i < 3; i++)
            {
                var v = r.U32();
                s.Equips.Add(new EquipInfo(
                    ids[i],
                    (byte)(v & 0xff),
                    (byte)((v >> 8) & 0xff),
                    (byte)((v >> 16) & 0xff),
                    (byte)(v >> 24)));
            }
        }
        return s;
    }

    public static ObjCombatInfo ReadObjCombatInfo(CombatReader r)
    {
        var o = new ObjCombatInfo
        {
            Type = r.U8(),
            Id = r.U32(),
            NickName = r.Str(),
            ModeData = r.U8(),
        };
        o.CIndex = o.ModeData & 7;
        o.CombatSpType = ((o.ModeData >> 3) & 3) + 1;
        o.CombatEfType = ((o.ModeData >> 5) & 3) + 1;
        o.CombatSpMsgType = ((o.ModeData >> 7) & 1) + 1;

        var n = r.U16();
        for (int i = 0; i < n; i++) o.Spirits.Add(ReadSpiritInfo(r, i, true));

        o.Guardian = new GuardianPetStats(r.U16(), r.U16(), r.U16(), r.U16(), r.U16());
        return o;
    }

    public static HpVar ReadHpVar(CombatReader r) => new(r.U8(), r.I16(), r.U16());

    public static SpiritProps ReadProps16(CombatReader r) =>
        new(r.I16(), r.I16(), r.I16(), r.I16(), r.I16(), r.I16(), r.I16(), r.I16());

    public static SpiritProps8 ReadProps8(CombatReader r) =>
        new(r.I8(), r.I8(), r.I8(), r.I8(), r.I8(), r.I8(), r.I8(), r.I8());

    public static BuffInfo ReadBuff(CombatReader r) => new(r.U8(), r.U8(), r.U8());

    public static AttackAffect ReadAttackAffect(CombatReader r)
    {
        var a = new AttackAffect
        {
            Id = r.U32(),
            Type = r.U8(),
            Index = r.U8(),
            IsPp = r.U8() == 1,
        };
        a.PpVar = r.Bytes(4);
        a.HpVar = ReadHpVar(r);
        a.ProVars = ReadProps16(r);
        a.HasAllHp = r.U8() == 1;
        for (int i = 0; i < 6; i++)
        {
            var hp = r.U16();
            if (a.HasAllHp) a.AllSpiritsHp.Add(hp); // 总是读 6 个，仅 hasAllHp=1 才保存
        }
        a.RestrainType = r.I8();
        a.ImmunityNum = r.U16();
        for (int i = 0; i < a.ImmunityNum; i++)
            a.ImmunityVars.Add(new ImmunityInfo(r.U8(), r.U8(), r.U16()));
        a.BuffNum = r.U16();
        for (int i = 0; i < a.BuffNum; i++) a.BuffVars.Add(ReadBuff(r));
        return a;
    }

    public static AttackResInfo ReadAttackResInfo(CombatReader r) => ReadAttackResInfo(r, null);

    private static AttackResInfo ReadAttackResInfo(CombatReader r, Action<int>? affectOffset)
    {
        var o = new AttackResInfo
        {
            OffenseId = r.U32(),
            OffenseType = r.U8(),
            OffenseIndex = r.U8(),
            DefenseId = r.U32(),
            DefenseType = r.U8(),
            DefenseIndex = r.U8(),
            SkillType = r.U8(),
            SkillId = r.U32(),
            SuperformType = r.U8(),
            Weather = r.U8(),
            SkillBgFlag = r.U8(),
            IsHurt = r.U8() == 1,
            IsShaut = r.U8() == 1,
            IsMiss = r.U8() == 1,
        };

        var proxy = r.U32();
        o.MyProxy = (ushort)(proxy & 0xffff);
        o.OtherProxy = (ushort)((proxy >> 16) & 0xffff);

        var det = r.U16();
        o.MyDetreat = (byte)(det & 0xff);
        o.OtherDetreat = (byte)(det >> 8);

        var it = r.U16();
        o.MyIntensify = (byte)(it & 0xff);
        o.OtherIntensify = (byte)(it >> 8);

        var imb = r.U32();
        o.MyImbuff = (ushort)(imb & 0xffff);
        o.OtherImbuff = (ushort)((imb >> 16) & 0xffff);

        var f = r.U32();
        o.FlagsRaw = f;
        o.MyImdebuff = (byte)(f & 1);
        o.OtherImdebuff = (byte)((f >> 16) & 1);
        o.MyUsePp = (byte)((f >> 1) & 1);
        o.OtherUsePp = (byte)((f >> 17) & 1);
        o.MyImexpel = (byte)((f >> 2) & 1);
        o.OtherImexpel = (byte)((f >> 18) & 1);
        // 6 个技能位各 2 bit：我方 bit3..14，对方 bit19..30（FightResultP.as:242-261）
        var mySp = new byte[6];
        var otherSp = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            mySp[i] = (byte)((f >> (3 + i * 2)) & 3);
            otherSp[i] = (byte)((f >> (19 + i * 2)) & 3);
        }
        o.MySpState = mySp;
        o.OtherSpState = otherSp;

        var n = r.U16();
        for (int i = 0; i < n; i++)
        {
            int offset = r.Position;
            o.AttackAffects.Add(ReadAttackAffect(r));
            affectOffset?.Invoke(offset);
        }
        return o;
    }

    public static BuffAffect ReadBuffAffect(CombatReader r)
    {
        var b = new BuffAffect
        {
            Id = r.U32(),
            Type = r.U8(),
            Index = r.U8(),
            BuffId = r.U8(),
        };
        b.HpVar = ReadHpVar(r);
        b.ProVars = ReadProps16(r);
        b.IsRemove = r.U8();
        b.IsOtherPro = r.U8() == 1;
        if (b.IsOtherPro)
        {
            var o = new BuffAffect
            {
                Id = r.U32(),
                Type = r.U8(),
                Index = r.U8(),
                BuffId = r.U8(),
            };
            o.HpVar = ReadHpVar(r);
            o.ProVars = ReadProps16(r);
            b.Other = o;
        }
        return b;
    }

    public static SpiritPropertysVar ReadSpiritPropsVar(CombatReader r)
    {
        var s = new SpiritPropertysVar
        {
            Index = r.U8(),
            Exp = r.U32(),
            DLevel = r.U8(),
            CLevel = r.U8(),
            NextExp = r.U32(),
            Deffort = r.U16(),
            Pa = r.U16(), Dpa = r.U16(), Pd = r.U16(), Dpd = r.U16(),
            Ma = r.U16(), Dma = r.U16(), Md = r.U16(), Dmd = r.U16(),
            Ve = r.U16(), Dve = r.U16(), Sp = r.U16(), Dsp = r.U16(),
            Dp = r.U16(), Ddp = r.U16(),
        };
        for (int i = 0; i < 4; i++) s.CurrentSkills.Add(ReadSkill(r));
        var n = r.U16();
        for (int i = 0; i < n; i++) s.NewSkills.Add(ReadSkill(r));
        s.EvolveSpiritId = r.U16();
        return s;
    }

    private static CombatResultInfo ReadCombatResultInfo(CombatReader r, FightResult owner)
    {
        var c = new CombatResultInfo
        {
            CanCombat = r.U8(),
            Finished = r.U8(),
            Version = r.U32(),
        };

        var n = r.U16();
        for (int i = 0; i < n; i++) c.SpiritPropsVar.Add(ReadSpiritPropsVar(r));

        n = r.U16();
        for (int i = 0; i < n; i++) c.ObtainItems.Add(new ObtainItem(r.U32(), r.U16()));

        n = r.U16();
        for (int i = 0; i < n; i++)
        {
            var id = r.U32();
            var level = r.U8();
            var disp = r.U8();
            var props = new ushort[6];
            var flair = new ushort[6];
            for (int k = 0; k < 6; k++) props[k] = r.U16();
            for (int k = 0; k < 6; k++) flair[k] = r.U16();
            c.SpiritInfos.Add(new CapturedSpirit(id, level, disp, props, flair));
        }

        c.TrainerExp = r.U32();
        c.HonourPoint = r.U32();
        c.NextLevelTrainerExp = r.U32();
        c.MeetCondition = r.U8();
        c.ExpAddBits = r.U8();

        owner.Spirit0Uid = r.U32();
        owner.Spirit0Base = ReadProps8(r);
        owner.Spirit0CaptureRatio = r.U32();
        owner.Spirit1Uid = r.U32();
        owner.Spirit1Base = ReadProps8(r);
        owner.Spirit1CaptureRatio = r.U32();
        return c;
    }

    /// <summary>T_RES_FIGHT：u32 round + tag 1 攻击 / 2 buff / 3 结算（读到 3 即终止）。</summary>
    public static FightResult DecodeFightResult(byte[] body)
    {
        var result = NativeReadPolicy.Fight(body);
        // Explicit legacy JSON diagnostic (--decode-shadow).
        try { NativeDecodeShadow.Observe(body, result); } catch { }
        return result;
    }

    internal static FightResult DecodeFightResult(byte[] body, Action<FightBlockKind, int>? blockOffset,
        Action<int>? affectOffset = null) => ReadFight(new CombatReader(body), blockOffset, affectOffset);

    internal static FightResult ReadFight(CombatReader r, Action<FightBlockKind, int>? blockOffset = null, Action<int>? affectOffset = null)
    {
        var res = new FightResult { Round = r.U32() };
        while (r.Remaining > 0)
        {
            byte tag = r.U8();
            if (tag == 1)
            {
                int offset = r.Position;
                var v = ReadAttackResInfo(r, affectOffset);
                blockOffset?.Invoke(FightBlockKind.Attack, offset);
                res.Blocks.Add(new FightBlock(tag, FightBlockKind.Attack, v));
            }
            else if (tag == 2)
            {
                var v = ReadBuffAffect(r);
                res.Blocks.Add(new FightBlock(tag, FightBlockKind.Buff, v));
            }
            else if (tag == 3)
            {
                int offset = r.Position;
                var v = ReadCombatResultInfo(r, res);
                blockOffset?.Invoke(FightBlockKind.Result, offset);
                res.CombatResInfo = v;
                res.Blocks.Add(new FightBlock(tag, FightBlockKind.Result, v));
            }
            else
            {
                throw new CombatDecodeException($"unknown fight tag {tag} at {r.Position - 1}");
            }
            if (tag == 3) break;
        }
        res.Trailing = r.Remaining;
        return res;
    }

    internal static byte[] FilterFightDisplay(byte[] body, bool hideCritical, bool hideChanges)
    {
        byte[]? output = null;
        try
        {
            DecodeFightResult(body, hideCritical ? (kind, offset) =>
            {
                if (kind == FightBlockKind.Attack && body[offset + 21] == 1) // FightResultP: isShaut
                    (output ??= (byte[])body.Clone())[offset + 21] = 0;
            } : null, hideChanges ? offset =>
            {
                // AttackAffect: the 8 signed property changes follow its PP and HP fields.
                var changes = body.AsSpan(offset + 16, 16);
                if (changes.IndexOfAnyExcept((byte)0) >= 0)
                    (output ??= (byte[])body.Clone()).AsSpan(offset + 16, 16).Clear();
            } : null);
            return output ?? body;
        }
        catch (CombatDecodeException) { return body; }
    }

    /// <summary>实验用：把开战回包里的 canCombat 改成指定掩码（只改客户端看到的字节，服务端校验不受影响）。</summary>
    public static bool TrySetCanCombat(byte[] body, byte value)
    {
        try
        {
            var r = new CombatReader(body);
            var code = ReadReturnCode(r);
            if (code.Code != 0) return false;
            r.U8();                       // combatType
            if (r.Remaining < 1) return false;
            body[r.Position] = value;
            return true;
        }
        catch { return false; }
    }

    /// <summary>T_REQ_START 回包：ReturnCode + combatType + canCombat + 双方 ObjCombatInfo + 天赋/皮肤/装备。</summary>
    public static StartResponse DecodeStartResponse(byte[] body)
    {
        var r = new CombatReader(body);
        var o = new StartResponse { Code = ReadReturnCode(r) };
        if (o.Code.Code != 0) { o.Trailing = r.Remaining; return o; }

        o.CombatType = r.U8();
        o.CanCombat = r.U8();
        o.MyInfo = ReadObjCombatInfo(r);
        o.RivalInfo = ReadObjCombatInfo(r);
        if (o.RivalInfo.Type is 3 or 9 or 17 or 21)
            o.RivalInfo.Id ^= o.MyInfo.Id;

        // 顺序照 ReqCombatStartP.as：我方天赋 → 对方天赋 → 我方皮肤 → 对方皮肤 →
        // 4 组装备（10002/10003/10004/10005，每组先我方 6 只、再对方 6 只）。
        ReadTalents(o.MyInfo);
        ReadTalents(o.RivalInfo);
        ReadSkins(o.MyInfo);
        ReadSkins(o.RivalInfo);
        for (int kind = 0; kind < 4; kind++)
        {
            int slot = kind switch { 0 => 0, 1 => 1, 2 => 1, 3 => 2, _ => 0 };
            ReadEquips(o.MyInfo, slot, 10002 + kind);
            ReadEquips(o.RivalInfo, slot, 10002 + kind);
        }

        o.MyCurSpirit = PickSpirit(o.MyInfo);
        o.RivalCurSpirit = PickSpirit(o.RivalInfo);
        o.Trailing = r.Remaining;
        return o;

        void ReadTalents(ObjCombatInfo side)
        {
            for (int i = 0; i < 6; i++) side.Talents.Add(new TalentInfo(r.U16(), r.U16()));
        }

        void ReadSkins(ObjCombatInfo side)
        {
            for (int i = 0; i < 6; i++) side.Skins.Add(r.U16());
        }

        void ReadEquips(ObjCombatInfo side, int slot, int kind)
        {
            for (int i = 0; i < 6; i++) side.EquipSlots.Add(new EquipSlotRef(slot, r.U16(), kind));
        }

        static SpiritInfo? PickSpirit(ObjCombatInfo info)
        {
            var idx = info.CIndex - 1;
            return idx >= 0 && idx < info.Spirits.Count ? info.Spirits[idx] : null;
        }
    }

    /// <summary>T_REQ_FIGHT ack：ReturnCode + reqType + spiritIndex + skillIndex + ppLeft。</summary>
    public static FightAck DecodeFightAck(byte[] body)
    {
        var r = new CombatReader(body);
        var a = new FightAck { Code = ReadReturnCode(r) };
        a.ReqType = r.U8();
        a.SpiritIndex = r.U8();
        a.SkillIndex = r.U8();
        a.PpLeft = r.U8();
        a.Trailing = r.Remaining;
        return a;
    }

    public static ResLoadedAck DecodeResLoadedAck(byte[] body)
    {
        var r = new CombatReader(body);
        return new ResLoadedAck { Code = ReadReturnCode(r), Trailing = r.Remaining };
    }

    /// <summary>T_RES_CS：u32 id + u8 type + u8 canCombat + u8 oldIndex + u8 newIndex + u16 buffNum + buffs。</summary>
    public static ReplaceSpirit DecodeReplaceSpirit(byte[] body)
    {
        var r = new CombatReader(body);
        var o = new ReplaceSpirit
        {
            Id = r.U32(),
            Type = r.U8(),
            CanCombat = r.U8(),
            OldIndex = r.U8(),
            NewIndex = r.U8(),
            BuffNum = r.U16(),
        };
        for (int i = 0; i < o.BuffNum; i++) o.BuffVars.Add(ReadBuff(r));
        o.Trailing = r.Remaining;
        return o;
    }

    /// <summary>T_REQ_CSSKILL ack：ReturnCode + u8 spiritIndex + u16 newSkill。</summary>
    public static ReplaceSkillAck DecodeReplaceSkill(byte[] body)
    {
        var r = new CombatReader(body);
        var a = new ReplaceSkillAck { Code = ReadReturnCode(r) };
        if (a.Code.Code != 0) { a.Trailing = r.Remaining; return a; }
        a.SpiritIndex = r.U8();
        a.NewSkill = r.U16();
        a.Trailing = r.Remaining;
        return a;
    }

    /// <summary>SPIRIT_UPGRADE：u8 type + u32 version + SpiritInfo(noEquip) + SpiritPropertysVar。</summary>
    public static SpiritUpgrade DecodeSpiritUpgrade(byte[] body)
    {
        var r = new CombatReader(body);
        var o = new SpiritUpgrade { Type = r.U8(), Version = r.U32() };
        o.Spirit = ReadSpiritInfo(r, 1, false);
        o.PropsVar = ReadSpiritPropsVar(r);
        o.Spirit.Index = o.PropsVar.Index;
        o.Trailing = r.Remaining;
        return o;
    }

    // ---- C2S 编码（字节数与 docs/COMBAT.md §5.4 一致）----

    /// <summary>P_ReqStart：u8 combatType + u32 rivalID + u32 catchTime = 9 B。</summary>
    public static byte[] EncodeReqStart(byte combatType, uint rivalId, uint catchTime = 0) =>
        new CombatWriter().U8(combatType).U32(rivalId).U32(catchTime).ToArray();

    /// <summary>P_ReqFight：u8 skillType + u8 spiritIndex + u32 skillID = 6 B。</summary>
    public static byte[] EncodeReqFight(byte skillType, byte spiritIndex, uint skillId) =>
        new CombatWriter().U8(skillType).U8(spiritIndex).U32(skillId).ToArray();

    /// <summary>P_ReqCSkill：u8 spiritIndex + i16 old + i16 new + u32 version = 9 B。</summary>
    public static byte[] EncodeReqCSkill(byte spiritIndex, short oldSkill, short newSkill, uint version) =>
        new CombatWriter().U8(spiritIndex).I16(oldSkill).I16(newSkill).U32(version).ToArray();

    /// <summary>P_UInt：T_RESLOAD（0 成功/1 失败）与 T_REQ_MVEND（0）共用 = 4 B。</summary>
    public static byte[] EncodeUInt(uint value) => new CombatWriter().U32(value).ToArray();

    public static byte[] EncodeResLoad(bool ok) => EncodeUInt(ok ? 0u : 1u);

    public static byte[] EncodeMovieEnd(uint flag = 0) => EncodeUInt(flag);

    /// <summary>T_SWAP_SPIRITS：u8 from+1 + u8 to+1。</summary>
    public static byte[] EncodeSwapSpirits(byte fromIndex, byte toIndex) =>
        new CombatWriter().U8((byte)(fromIndex + 1)).U8((byte)(toIndex + 1)).ToArray();

    /// <summary>
    /// T_SPIRIT_USE_ITEM：u32 **species id** + u8 petIndex+1 + u8 1 + u32 itemID + u16 1。
    /// </summary>
    public static byte[] EncodeSpiritUseItem(uint speciesId, byte petIndex, uint itemId) =>
        new CombatWriter().U32(speciesId).U8((byte)(petIndex + 1)).U8(1).U32(itemId).U16(1).ToArray();
}
