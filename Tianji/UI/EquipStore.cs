using System.Net.Http;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 装备图标：AS3 里是 equipmentURL + type + "_" + id + ".png"（SpiritEqDesProxy.as:62），
/// 帧里的 serverID 拆成 slot=(id>>20)&0xF、item=id&0xFF。
/// </summary>
internal static class EquipStore
{
    private static readonly string Dir = Path.Combine(Tianji.Core.AppConfig.OwnDir, "equips");

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly Dictionary<(int Slot, int Item), string?> Cache = new();

    public static string? TryGet(uint serverId, int slot, Action onReady)
    {
        // 原版拆法：id=低 20 位、type=(>>20)&7（SpiritEquipmentInfo.getIdByServerId / getTypeByServerId）；
        // 以前用低 8 位当 item，id>255 的装备会去下 404 图。
        int type = EquipText.TypeOf(serverId);
        int item = EquipText.IdOf(serverId);
        if (item == 0) return null;
        if (Cache.TryGetValue((type, item), out var hit)) return hit;

        var local = Path.Combine(Dir, type + "_" + item + ".png");
        if (File.Exists(local)) { Cache[(type, item)] = local; return local; }

        Cache[(type, item)] = null;
        _ = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var bytes = await Http.GetByteArrayAsync(
                    "https://res.17roco.qq.com/res/combat/equipments/" + type + "_" + item + ".png");
                await File.WriteAllBytesAsync(local, bytes);
                Cache[(type, item)] = local;
                onReady();
            }
            catch { }
        });
        return null;
    }
}
