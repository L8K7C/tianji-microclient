namespace Tianji.Core.Combat;

/// <summary>
/// 装备属性的显示逻辑（纯函数，便于单测）：和原版 PlayerInfoUILogic.equipTips 同口径 ——
/// 第一行装备名，第二行基础属性「暴击：3」，第三行特殊属性（specialValue=0 不写）。
/// 属性名/装备名来自 <see cref="EquipCatalog"/>（23_spiritEquipment_conf.xml 生成）。
/// </summary>
public static class EquipText
{
    /// <summary>serverID 低 20 位 = 装备 id（SpiritEquipmentInfo.getIdByServerId）。</summary>
    public static int IdOf(uint serverId) => (int)(serverId & ((1u << 20) - 1));

    /// <summary>(serverID &gt;&gt; 20) &amp; 7 = 装备类型（SpiritEquipmentInfo.getTypeByServerId）。</summary>
    public static int TypeOf(uint serverId) => (int)((serverId >> 20) & 7);

    /// <summary>(serverID &gt;&gt; 23) &amp; 7 = 品质（getQualityByServerId；只影响价格，界面暂不显示）。</summary>
    public static int QualityOf(uint serverId) => (int)((serverId >> 23) & 7);

    public static string AttrName(int attrId) => EquipCatalog.AttrName(attrId);

    public static string NameOf(uint serverId) => EquipCatalog.Name(TypeOf(serverId), IdOf(serverId));

    /// <summary>悬停文案：名字 + 基础属性 + 特殊属性；没有可用信息返回空串。</summary>
    public static string Describe(EquipInfo e)
    {
        if (e.ServerId == 0 && e.BaseAttr == 0 && e.SpecialAttr == 0) return "";
        var lines = new List<string>(3);
        var name = NameOf(e.ServerId);
        if (name.Length > 0) lines.Add(name);
        var baseName = AttrName(e.BaseAttr);
        if (baseName.Length > 0) lines.Add(baseName + "：" + e.BaseValue);
        var specialName = AttrName(e.SpecialAttr);
        if (specialName.Length > 0 && e.SpecialValue > 0) lines.Add(specialName + "：" + e.SpecialValue);
        return string.Join("\n", lines);
    }

    /// <summary>一行摘要（调试/日志用，例如 "暴击3/闪避2"）。</summary>
    public static string Summary(EquipInfo e)
    {
        var parts = new List<string>(2);
        if (AttrName(e.BaseAttr) is { Length: > 0 } b) parts.Add(b + e.BaseValue);
        if (e.SpecialValue > 0 && AttrName(e.SpecialAttr) is { Length: > 0 } s) parts.Add(s + e.SpecialValue);
        return string.Join("/", parts);
    }
}
