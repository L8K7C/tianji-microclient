using System.Text.Json.Nodes;

namespace Tianji.Core.Combat;

/// <summary>
/// （protocol/combat/native_events.csv；docs/NATIVE_AUTOMATION.md §3）。
/// ToNativeJson() 的键名对齐 protocol/combat/native_json_schema.json，便于与原版逐字段比对。
/// </summary>
public abstract class CombatEventArgs : EventArgs
{
    public uint CmdId { get; init; }
    public abstract string NativeName { get; }
    public abstract JsonObject ToNativeJson();
}

public sealed class CombatStartedEvent : CombatEventArgs
{
    public override string NativeName => "combatStarted";
    public required StartResponse Start { get; init; }

    public override JsonObject ToNativeJson() => new()
    {
        ["combatType"] = Start.CombatType,
        ["canCombat"] = Start.CanCombat,
        ["selfInfo"] = CombatJson.ObjInfo(Start.MyInfo),
        ["rivalInfo"] = CombatJson.ObjInfo(Start.RivalInfo),
    };
}

public sealed class CombatResourceLoadedEvent : CombatEventArgs
{
    public override string NativeName => "combatResourceLoaded";
    public required ResLoadedAck Ack { get; init; }

    public override JsonObject ToNativeJson() => new()
    {
        ["code"] = Ack.Code.Code,
        ["message"] = Ack.Code.Message,
    };
}

public sealed class CombatActionSelectedEvent : CombatEventArgs
{
    public override string NativeName => "combatActionSelected";
    public required FightAck Ack { get; init; }

    public override JsonObject ToNativeJson() => new()
    {
        ["reqType"] = Ack.ReqType,
        ["spiritIndex"] = Ack.SpiritIndex,
        ["skillIndex"] = Ack.SkillIndex,
        ["ppLeft"] = Ack.PpLeft,
    };
}

public sealed class CombatRoundSettledEvent : CombatEventArgs
{
    public override string NativeName => "combatRoundSettled";
    public required FightResult Result { get; init; }
    public required CombatModel Model { get; init; }

    public override JsonObject ToNativeJson() => CombatJson.Round(Result, Model);
}

public sealed class CombatSpiritSummonedEvent : CombatEventArgs
{
    public override string NativeName => "combatSpiritSummoned";
    public required ReplaceSpirit Spirit { get; init; }

    public override JsonObject ToNativeJson()
    {
        var buffs = new JsonArray();
        foreach (var b in Spirit.BuffVars)
            buffs.Add(new JsonObject { ["id"] = b.Id, ["buffType"] = b.BuffType, ["cause"] = b.Cause });
        return new JsonObject
        {
            ["uin"] = Spirit.Id,
            ["id"] = Spirit.Id,
            ["type"] = Spirit.Type,
            ["oldIndex"] = Spirit.OldIndex,
            ["newIndex"] = Spirit.NewIndex,
            ["canCombat"] = Spirit.CanCombat,
            ["buffs"] = buffs,
        };
    }
}

public sealed class CombatAllMovieEndedEvent : CombatEventArgs
{
    public override string NativeName => "combatAllMovieEnded";
    public uint Flag { get; init; }

    public override JsonObject ToNativeJson() => new() { ["flag"] = Flag };
}

/// <summary>原生 JSON 形态（字段名/嵌套与 native_json_schema.json 一致）。</summary>
public static class CombatJson
{
    public static JsonObject ObjInfo(ObjCombatInfo info)
    {
        var spirits = new JsonArray();
        foreach (var s in info.Spirits) spirits.Add(Spirit(s));
        var talents = new JsonArray();
        foreach (var t in info.Talents)
            talents.Add(new JsonObject { ["type"] = t.Type, ["level"] = t.Level });
        return new JsonObject
        {
            ["type"] = info.Type,
            ["id"] = info.Id,
            ["nickName"] = info.NickName,
            ["cIndex"] = info.CIndex,
            ["combatSPType"] = info.CombatSpType,
            ["combatEFType"] = info.CombatEfType,
            ["spirits"] = spirits,
            ["talents"] = talents,
            ["guardianPet"] = new JsonObject
            {
                ["energy"] = info.Guardian.Energy,
                ["attack"] = info.Guardian.Attack,
                ["defend"] = info.Guardian.Defend,
                ["ma"] = info.Guardian.MagicAttack,
                ["md"] = info.Guardian.MagicDefend,
            },
        };
    }

    public static JsonObject Spirit(SpiritInfo s)
    {
        var pps = new JsonArray();
        foreach (var k in s.Skills) pps.Add(k.PpLeft);
        return new JsonObject
        {
            ["index"] = s.Index,
            ["id"] = s.Id,
            ["level"] = s.Level,
            ["hpLeft"] = s.CurHp,
            ["maxHp"] = s.MaxHp,
            ["pps"] = pps,
            ["died"] = s.CurHp == 0,
        };
    }

    /// <summary>回合落地后的内存模型（HP 已结算）。</summary>
    public static JsonObject Spirit(SpiritState s)
    {
        var pps = new JsonArray();
        foreach (var pp in s.Pps) pps.Add(pp);
        return new JsonObject
        {
            ["index"] = s.Index,
            ["id"] = s.Id,
            ["level"] = s.Level,
            ["hpLeft"] = s.Hp,
            ["maxHp"] = s.MaxHp,
            ["pps"] = pps,
            ["died"] = s.Died,
        };
    }

    public static JsonObject Round(FightResult res, CombatModel model)
    {
        var attacks = new JsonArray();
        foreach (var block in res.Blocks)
        {
            if (block.Kind != FightBlockKind.Attack || block.Value is not AttackResInfo a) continue;
            var affects = new JsonArray();
            foreach (var af in a.AttackAffects)
            {
                var buffs = new JsonArray();
                foreach (var b in af.BuffVars)
                    buffs.Add(new JsonObject
                    {
                        ["buffType"] = b.BuffType,
                        ["cause"] = b.Cause,
                        ["flag"] = b.Id,
                    });
                affects.Add(new JsonObject
                {
                    ["id"] = af.Id,
                    ["type"] = af.Type,
                    ["index"] = af.Index,
                    ["hpV"] = af.HpVar.HpV,
                    ["hpLeft"] = af.HpVar.HpLeft,
                    ["buffs"] = buffs,
                    ["isRemoved"] = false,
                });
            }
            attacks.Add(new JsonObject
            {
                ["offenseID"] = a.OffenseId,
                ["offenseType"] = a.OffenseType,
                ["offenseIndex"] = a.OffenseIndex,
                ["defenseID"] = a.DefenseId,
                ["defenseType"] = a.DefenseType,
                ["defenseIndex"] = a.DefenseIndex,
                ["skillType"] = a.SkillType,
                ["skillID"] = a.SkillId,
                ["layer"] = a.SuperformType,   // 原生模型这两个字段由表现层派生，wire 无对应项
                ["cIndex"] = 0,
                ["superformType"] = a.SuperformType,
                ["weather"] = a.Weather,
                ["isShaut"] = a.IsShaut ? 1 : 0,
                ["isMiss"] = a.IsMiss ? 1 : 0,
                ["imbuff"] = a.MyImbuff,
                ["usePP"] = a.MyUsePp,
                ["attackAffects"] = affects,
            });
        }

        var items = new JsonArray();
        if (res.CombatResInfo is { } cr)
            foreach (var it in cr.ObtainItems)
                items.Add(new JsonObject { ["id"] = it.Id, ["count"] = it.Count });

        var mine = new JsonArray();
        foreach (var s in model.MySpirits) mine.Add(Spirit(s));
        var rival = new JsonArray();
        foreach (var s in model.RivalSpirits) rival.Add(Spirit(s));

        return new JsonObject
        {
            ["round"] = res.Round,
            ["isFinished"] = res.CombatResInfo?.Finished ?? 0,
            ["canCombat"] = res.CombatResInfo?.CanCombat ?? model.CanCombat,
            ["resultType"] = model.ResultType,
            ["selfInfo"] = new JsonObject { ["id"] = model.MyUin, ["spirits"] = mine },
            ["rivalInfo"] = new JsonObject { ["id"] = model.RivalUin, ["spirits"] = rival },
            ["attackList"] = attacks,
            ["obtainItems"] = items,
        };
    }
}
