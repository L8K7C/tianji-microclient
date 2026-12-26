namespace Tianji.Core.Net;

/// <summary>
/// 资源替换的常用分类：按游戏真实资源目录给出匹配模板，
/// 用户只要选类别 + 填编号，就能生成一条能命中的规则（不用记路径）。
/// 路径来自 res.17roco.qq.com 的 ver.config（13231 条）。
/// </summary>
internal static class MorphCatalog
{
    public readonly record struct Entry(string Name, string Example, Func<string, string> Build, string Hint);

    public static readonly Entry[] All =
    {
        new("宠物模型 · 战斗", "/res/combat/spirits/3432-.swf",
            id => $"/res/combat/spirits/{id}-.swf", "填宠物编号，例如 3432"),
        new("宠物形象 · 背包/图鉴", "/res/spirit/2805-.swf",
            id => $"/res/spirit/{id}-.swf", "填宠物编号，例如 2805"),
        new("宠物出场预览", "/res/combat/previews/2865-idle.swf",
            id => $"/res/combat/previews/{id}-idle.swf", "填宠物编号，例如 2865"),
        new("宠物图标 · 界面", "/res/combat/icons/3141-.png",
            id => $"/res/combat/icons/{id}-.png", "填宠物编号，例如 3141"),
        new("场景背景", "/res/scene/13/scene.swf",
            id => $"/res/scene/{id}/scene.swf", "填场景号，例如 13"),
        new("技能特效（整组）", "/h5\\/cdn\\/gaf\\/skill\\/4079\\//",
            id => $"/h5\\/cdn\\/gaf\\/skill\\/{id}\\//", "填技能编号，例如 4079（正则）"),
        new("自定义", "", _ => "", "自己写完整路径或正则"),
    };
}
