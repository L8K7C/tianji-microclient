namespace Tianji.Core.Combat;

/// <summary>
/// 指令条可用掩码：<c>T_RES_CS.canCombat</c>（0x0B0007）与 <c>CombatResultInfo.canCombat</c>（0x0B0004 tag3）
/// 是同一个字节，原版直接写进 <c>CombatResType.BAR_CAN_COMBAT</c>（CombatPlugin.as:333 / CombatPlayFightState.as:35）。
///
/// 逐位语义来自原生改写版 <c>CombatStateUtil.controllCombatBar</c>（CombatStateUtil.as:16-75），
/// 位序来自 <c>CombatDefault.readNumBit</c>（CombatDefault.as:39-42，LSB 起算）。
///
/// 实测（live_out/live_20261025_2239*.log）：我方换宠通知恒 <c>0x5D</c> = 攻击+道具+换宠+逃跑、捕捉禁用；
/// 对手换宠通知恒 <c>0x00</c>，对应原生 <c>setHandlerEnabled(false)</c>（整条不可操作，与对手无关）。
/// </summary>
public readonly record struct CombatBar(byte Raw)
{
    public static CombatBar From(int raw) => new((byte)raw);

    /// <summary>位 0：换宠（CombatControlBarCommands.SPIRIT=3）。</summary>
    public bool CanChangeSpirit => (Raw & 1) != 0;

    /// <summary>位 1：捕捉（CATCH=4）。实战对面不可捕捉时为 0。</summary>
    public bool CanCatch => (Raw & 2) != 0;

    /// <summary>位 2：道具（ITEM=2）。</summary>
    public bool CanUseItem => (Raw & 4) != 0;

    /// <summary>位 3：逃跑（ESCAPE=5）。原生存的是反码：<c>IS_ESCAPE = !bit3</c>（CombatStateUtil.as:61-70）。</summary>
    public bool CanEscape => (Raw & 8) != 0;

    /// <summary>位 4：攻击（ATTACK=1）。</summary>
    public bool CanAttack => (Raw & 16) != 0;

    /// <summary>位 5-7：逃跑档位 0-7（CombatDefault.readEscapeNumBit，CombatDefault.as:44-50）。</summary>
    public int EscapeRatio => (Raw >> 5) & 7;

    /// <summary>原生 <c>param1 == 0</c> 直接 <c>setHandlerEnabled(false)</c>：整条指令栏不可点。</summary>
    public bool AllDisabled => Raw == 0;

    /// <summary>P_ReqFight 的 skillType（1 技能 / 2 换宠 / 3 道具 / 4 逃跑）在当前掩码下是否合法。</summary>
    public bool Allows(byte skillType) => skillType switch
    {
        1 => CanAttack,
        2 => CanChangeSpirit,
        3 => CanUseItem,
        4 => CanEscape,
        _ => true,
    };

    public override string ToString() =>
        $"0x{Raw:X2}[attack={CanAttack} item={CanUseItem} spirit={CanChangeSpirit} escape={CanEscape} catch={CanCatch} ratio={EscapeRatio}]";
}
