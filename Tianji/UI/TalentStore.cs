using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 血脉天赋图标 + 宠物→天赋对照表。
/// 本局缺血脉编号时，从历史记录和宝典资料补充候选。
/// </summary>
internal static class TalentStore
{
    private const string FileName = "pet_talents.json";
    private static readonly string Dir = AppConfig.OwnDir;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly TalentIconCache Icons = new(Path.Combine(Dir, "talents"),
        id => typeof(TalentStore).Assembly.GetManifestResourceStream($"Tianji.Bloodline.talent_{id}.png"),
        id => Http.GetByteArrayAsync($"https://res.17roco.qq.com/res/talent/{id}_small.png"),
        // These bundled originals supersede the early CDN/cache images for the same ids.
        id => id is 136 or 137, () => GameData.IconEpochUtc);
    private static readonly PetSkillCache Learned = new(Load, Save);

    static TalentStore() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Learned.Shutdown(200);

    private static Dictionary<uint, ushort[]> Load() =>
        PetHistoryFile.Load(AppConfig.OwnPath(FileName), static () => Path.Combine(AppConfig.Dir, FileName), Parse);

    private static Dictionary<uint, ushort[]> Parse(string text)
    {
        var saved = JsonSerializer.Deserialize<Dictionary<uint, ushort>>(text)
            ?? throw new InvalidDataException("血脉缓存内容为空，保留文件等待恢复。");
        return saved.Where(entry => TalentPolicy.IsCarriedId(entry.Value))
            .ToDictionary(entry => entry.Key, entry => new[] { entry.Value });
    }

    private static void Save(IReadOnlyDictionary<uint, ushort[]> snapshot)
    {
        var map = snapshot.ToDictionary(entry => entry.Key, entry => entry.Value[0]);
        PetHistoryFile.Save(AppConfig.OwnPath(FileName), JsonSerializer.Serialize(map));
    }

    public static Task<bool> EnsureLoadedAsync(CancellationToken cancellationToken) => Learned.EnsureLoadedAsync(cancellationToken);
    public static void Learn(uint petId, ushort talentId)
    {
        if (TalentCatalog.CanLearnSingle(petId, talentId)) Learned.LearnSingle(petId, talentId);
    }

    /// <summary>只供展示和查询。兼容旧缓存，多血脉不因曾见过某一项而丢失其他候选。</summary>
    public static IReadOnlyList<ushort> KnownCandidates(uint petId) =>
        TalentCatalog.DisplayCandidates(petId, Learned.KnownSingle(petId));

    /// <summary>后台逐个预热血脉图标，与对战卡片共享同一次加载。</summary>
    public static void Prefetch(IEnumerable<int> ids)
    {
        _ = Task.Run(async () =>
        {
            foreach (var id in ids.Distinct())
            {
                if (id <= 0) continue;
                await Icons.Request(id, null, out _);
                await Task.Delay(40);
            }
        });
    }

    public static Bitmap? TryGet(int id, Action onReady)
    {
        if (id <= 0) return null;
        _ = Icons.Request(id, onReady, out var image);
        return image;
    }
}
