namespace Tianji.Core.Combat;

/// <summary>
/// 改模助手的「皮肤」「其他形态」查表。
/// 数据在 RemodelCatalog.g.cs（从游戏配置 19_spirit_conf.xml 生成），第一次用时解析一次。
/// </summary>
internal static partial class RemodelCatalog
{
    /// <summary>一个皮肤：外观序号（1 起，0 = 原始外观）+ 游戏里的名字（如「祝卦·乾镜双凤」）。</summary>
    public readonly record struct Skin(int N, string Name);

    // 只限制界面候选，不改变旧规则、手填编号和实际模型映射。
    // 普通编号段还混有测试BOSS1、测试花瓶2。不要一概排除共用模型的正常宠物。
    internal static bool NormalId(uint id) => id is > 0 and < 10000 and not (1801 or 1803);

    internal static CombatSpirit[] NormalPets(IEnumerable<CombatSpirit> pets) =>
        pets.Where(p => NormalId(p.Id) && !string.IsNullOrWhiteSpace(p.Name))
            .OrderBy(p => p.Id).DistinctBy(p => p.Name.Trim(), StringComparer.Ordinal).ToArray();

    private static Dictionary<uint, Skin[]>? _skins;
    private static Dictionary<uint, uint[]>? _forms;
    private static Dictionary<uint, uint>? _alias;
    private static readonly object Gate = new();

    private static void Ensure()
    {
        if (_skins is not null) return;
        lock (Gate)
        {
            if (_skins is not null) return;
            var skins = new Dictionary<uint, List<Skin>>();
            foreach (var part in SkinData.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int c = part.IndexOf(':');
                if (c <= 0 || !uint.TryParse(part[..c], out var id) || id < 100000) continue;
                uint pet = (id - 100000) / 10;
                int n = (int)((id - 100000) % 10) + 1;
                if (!skins.TryGetValue(pet, out var list)) skins[pet] = list = new List<Skin>();
                list.Add(new Skin(n, part[(c + 1)..]));
            }

            var forms = new Dictionary<uint, uint[]>();
            foreach (var grp in FormData.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var ids = grp.Split(',').Select(x => uint.TryParse(x, out var v) ? v : 0).Where(v => v != 0).ToArray();
                foreach (var id in ids) forms[id] = ids;
            }

            var alias = new Dictionary<uint, uint>();
            foreach (var part in AliasData.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int c = part.IndexOf(':');
                if (c > 0 && uint.TryParse(part[..c], out var a) && uint.TryParse(part[(c + 1)..], out var b)) alias[a] = b;
            }

            _forms = forms;
            _alias = alias;
            _skins = skins.ToDictionary(k => k.Key, k => k.Value.OrderBy(s => s.N).ToArray());
        }
    }

    /// <summary>BOSS / 活动副本编号 → 它用的模型编号（皮肤、形态都按模型编号查）。</summary>
    public static uint ModelOf(uint id)
    {
        Ensure();
        return _alias!.TryGetValue(id, out var m) ? m : id;
    }

    /// <summary>这只宠在游戏配置里有名字的皮肤（不含原始外观）；没有返回空。</summary>
    public static Skin[] SkinsOf(uint pet)
    {
        Ensure();
        return _skins!.TryGetValue(ModelOf(pet), out var s) ? s : Array.Empty<Skin>();
    }

    /// <summary>有皮肤的宠物编号（外观规则的宠物下拉用）。</summary>
    public static IReadOnlyCollection<uint> PetsWithSkins
    {
        get { Ensure(); return _skins!.Keys; }
    }

    /// <summary>同一只宠的其他形态（进化链 / 同名不同模型），不含自己；没有返回空。</summary>
    public static uint[] FormsOf(uint pet)
    {
        Ensure();
        var m = ModelOf(pet);
        return _forms!.TryGetValue(m, out var g) ? g.Where(x => x != m).ToArray() : Array.Empty<uint>();
    }

    /// <summary>外观序号 → 显示名：0 = 原始外观；有名字用名字；否则「外观 n」。</summary>
    public static string SkinLabel(uint pet, int n)
    {
        if (n <= 0) return "原始外观";
        foreach (var s in SkinsOf(pet)) if (s.N == n) return s.Name;
        return "外观 " + n;
    }
}
