using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Behavior;

namespace Tianji.UI;

/// <summary>
/// 宠物（物种 id）→ 4 个技能 id：只从我方开战帧里学（0x0B0001 的 myInfo.spirits[i].skills），
/// 落盘到 %APPDATA%\Tianji\pet_skills.json。
/// 原版「更新列表」读的是宠物插件内存；我们没有那条链，只能用"见过的"补背包快照里缺的技能。
/// </summary>
internal static class PetSkillStore
{
    private const string FileName = "pet_skills.json";
    private static readonly PetSkillCache Cache = new(Load, Save);

    static PetSkillStore()
    {
        // 多个GameForm共享缓存，关闭其中一个窗口不能停止其它窗口的学习。
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cache.Shutdown(200);
    }

    public static void Warm() => Cache.Warm();
    public static Task<bool> EnsureLoadedAsync(CancellationToken cancellationToken = default) =>
        Cache.EnsureLoadedAsync(cancellationToken);
    public static void Learn(uint species, ushort[] skillIds) => Cache.Learn(species, skillIds);
    public static ushort[] Known(uint species) => Cache.Known(species);

    private static Dictionary<uint, ushort[]> Load() =>
        PetHistoryFile.Load(AppConfig.OwnPath(FileName), static () => Path.Combine(AppConfig.Dir, FileName), Parse);

    private static Dictionary<uint, ushort[]> Parse(string text) =>
        JsonSerializer.Deserialize<Dictionary<uint, ushort[]>>(text)
        ?? throw new InvalidDataException("技能缓存内容为空，保留文件等待恢复。");

    private static void Save(IReadOnlyDictionary<uint, ushort[]> snapshot) =>
        PetHistoryFile.Save(AppConfig.OwnPath(FileName), JsonSerializer.Serialize(snapshot));
}
