using System.Drawing;
using System.Text.Json;
using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    public void ShowPetAssistantDemo(int page = 0)
    {
        _petAssistant.SetPets(new[] { "1. 魔神武王", "2. 美狄亚", "3. 破晓凯瑞尔", "4. 寂夜魔王", "5. 织魔帅帅", "6. 华魇萌少" });
        _petAssistant.SelectPage(page);
        SwitchTab(PetTab);
    }

    /// <summary>把一份战斗读数喂给对战助手（截图/回放用；实时路径见 OnBattleChanged）。</summary>
    public void ApplyInsight(BattleInsight? insight) => _battleAssist.Bind(insight);

    /// <summary>截图/预览：直接打开应急操作页。</summary>
    public void ShowEmergencyPreview()
    {
        SwitchTab(BattleTab);
        _battleAssist.ShowEmergencyPreview();
    }

    public void PrepareSnapshot()
    {
        SnapshotMode = true;
        _watcher.UseSpecHover = true;
        _watcher.Items = TjLayout.Cards.Select(c => new CardVm
        {
            Title = c.Title,
            Skill = c.Skills.Select(s => s.Name).ToArray(),
            Pp = c.Skills.Select(s => s.Pp).ToArray(),
            PpRed = c.Skills.Select(s => s.PpRed).ToArray(),
            Hp = c.Hp,
            Pct = c.BarValue,
            Icon = c.Icon.File,
            Equips = c.Equips.Select(e => (string?)e.File).ToArray(),
        }).ToArray();
        DetachWatcherFeed();
        SelectTabForPreview();
        SyncBadgeExpansion();
        SetStatus(TjLayout.StatusMessage);
        ResetChromePointer();
        _checks[0] = _checks[1] = false;   // 参考图的瞬间状态：两个勾选框都是 Off
    }

    /// <summary>截图用：给前两张卡塞几个强化/弱化角标，检查图标尺寸。</summary>
    public void DemoStats()
    {
        if (_watcher.Items is null) return;
        // 卡片只有 68px 的标记位：4 个图标一行；第 2 张放 5 个，检查 +N
        _watcher.Items[0].Badges.Add(BadgeVm.Mark("dance", "舞伴 · 希柯莉"));
        _watcher.Items[0].Badges.Add(BadgeVm.Mark("yinyang", "阴阳：阳 1 · 阴 2"));
        _watcher.Items[0].Badges.Add(BadgeVm.Mark("demon", "魔障（武圣标记）"));
        _watcher.Items[0].Badges.Add(BadgeVm.Mark("douqi", "斗气 20", "20"));
        _watcher.Items[0].Milk = true;   // 截图里展示奶位名字高亮（不画图标）

        _watcher.Items[1].Badges.Add(BadgeVm.Mark("linglu", "灵露 3", "3"));
        _watcher.Items[1].Badges.Add(BadgeVm.Mark("salem", "塞勒姆：旋律 2 · 吟唱 1"));
        _watcher.Items[1].Badges.Add(BadgeVm.Mark("zhanye", "斩业之力 2", "2"));
        _watcher.Items[1].Badges.Add(BadgeVm.Mark("equation", "属性方程：御械女帝"));
        _watcher.Items[1].Badges.Add(BadgeVm.Mark("bud_2", "花蕾：滋养 2 次"));
        _watcher.Items[1].Badges.Add(BadgeVm.Mark("gangqi_b", "罡气：1 层"));

        _watcher.Items[2].Badges.Add(BadgeVm.Mark("status_sleep", "睡眠"));
        _watcher.Items[2].Badges.Add(BadgeVm.Mark("status_burn", "烧伤"));
        _watcher.Items[2].Badges.Add(BadgeVm.Mark("status_paralysis", "麻醉"));
        _watcher.Items[2].Badges.Add(BadgeVm.Mark("status_poison", "中毒"));

        _watcher.Items[3].Badges.Add(BadgeVm.Mark("status_freeze", "冰冻"));
        _watcher.Items[3].Badges.Add(BadgeVm.Mark("status_fear", "恐惧"));
        _watcher.Items[3].Badges.Add(BadgeVm.Mark("status_parasite", "寄生"));
        _watcher.Items[3].Badges.Add(BadgeVm.Mark("status_curse", "诅咒"));
    }

    /// <summary>自测：回放 protocol/combat/stream8_battle.json，验证 C# 解码 → 面板。</summary>
    internal void DemoBattle(string streamFile)
    {
        try
        {
            var json = File.ReadAllText(streamFile);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            foreach (var f in doc.RootElement.EnumerateArray())
            {
                if (!f.TryGetProperty("cmd", out var c) || !f.TryGetProperty("hex", out var h)) continue;
                var cmd = c.GetString();
                var hex = h.GetString();
                if (string.IsNullOrEmpty(cmd) || string.IsNullOrEmpty(hex)) continue;
                var id = Convert.ToUInt32(cmd.Replace("0x", ""), 16);
                var body = Convert.FromHexString(hex);
                // 回放只看战斗中的状态：碰到结算帧就停（否则面板会被结束清空逻辑清掉）
                if (id == 0x0B0004)
                {
                    var r = Tianji.Core.Combat.CombatCodec.DecodeFightResult(body);
                    if (r.CombatResInfo is { Finished: not 0 }) break;
                }
                _battle?.FeedRaw(id, body);
            }
            try
            {
                var m = _battle?.Model;
                if (m is not null)
                    foreach (var sp in m.RivalSpirits)
                        Trace("demo pp id=" + sp.Id + " hp=" + sp.Hp + "/" + sp.MaxHp + " pp=" + string.Join(",", sp.Pps));
            }
            catch { }
            Trace("demo battle replayed");
        }
        catch (Exception ex) { Trace("demo battle failed: " + ex.Message); }
    }
}
