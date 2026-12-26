using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

internal sealed record BattleMarkGroup(string Key,string Name,string RepresentativeIconKey);

/// <summary>只开放天机计数内部排序；普通图标按固定类型整体参与排序。</summary>
internal static class BattleMarkGroups
{
    internal const string Counters="counters";
    internal const int PortraitGroupCount = 2;
    internal static readonly BattleMarkGroup[] Groups=[
        new("control","控制异常","status_sleep"),new("damage","掉血异常","status_poison"),new("healing","精力回复","healing_down"),
        new("stage_lock","锁强图标","suoqiang"),
        new("immune","免疫异常","status_immune"),new("debuff","免疫负面","status_immune_debuff"),new("expel","免疫驱逐","status_immune_expel"),
        new("shield","护盾图标","status_shield"),new("extra_pp","额外耗PP","status_extra_pp"),new(Counters,"天机计数","demon"),new("stages","强化图标","stat_atk")];
    internal static string GroupOf(string? key)=>key switch
    {
        // 按用户截图命名分组；不改变BuffNames.IsControl的游戏判定。
        "status_sleep" or "status_paralysis" or "status_freeze" or "status_confusion" or "status_fear"
            or "status_charm" or "status_bind" or "status_burn" or "status_nightmare"=>"control",
        "status_poison" or "status_toxic" or "status_parasite" or "status_curse"=>"damage",
        "stat_atk" or "stat_def" or "stat_spa" or "stat_spd" or "stat_spe" or "stat_hit" or "stat_eva" or "stat_crit"=>"stages",
        "suoqiang"=>"stage_lock",
        "status_immune"=>"immune","status_immune_debuff"=>"debuff","status_immune_expel"=>"expel",
        "status_shield"=>"shield","status_extra_pp"=>"extra_pp",
        "healing_block" or "healing_down" or "pandora_healing_flat" or "healing_rate_down" or "healing_rate_up"
            or "healing_rate_window" or "healing_stop" or "healing_invert"=>"healing",
        _=>Counters,
    };
    internal static string NameForKey(string? key)=>Groups.First(g=>g.Key==GroupOf(key)).Name;
    internal static string Name(string group)=>Groups.First(g=>g.Key==group).Name;
    internal static bool IsPortraitStatusGroup(string group) => group is "control" or "damage";
    private static readonly string[][] FixedOrder=[
        ["status_sleep","status_paralysis","status_freeze","status_confusion","status_fear","status_charm","status_bind","status_burn","status_nightmare"],
        ["status_poison","status_toxic","status_parasite","status_curse"],
        ["healing_block","healing_down","healing_rate_down","healing_rate_up","pandora_healing_flat","healing_rate_window","healing_stop","healing_invert"],
        ["suoqiang"],
        ["status_immune"],["status_immune_debuff"],["status_immune_expel"],["status_shield"],["status_extra_pp"],[],
        ["stat_atk","stat_def","stat_spa","stat_spd","stat_spe","stat_hit","stat_eva","stat_crit"]];
    private static int GroupIndex(string key)
    {for(int i=0;i<Groups.Length;i++)if(Groups[i].Key==key)return i;return -1;}
    internal static bool GroupVisible(string group,IReadOnlyDictionary<string,bool>? visibility)
    {
        if(GroupIndex(group)<0||visibility is null)return true;
        if(visibility.TryGetValue(group,out bool visible))return visible;
        // 旧版锁强和强化共用一组；拆开后缺省仍尊重原隐藏选择。
        return group!="stage_lock"||!visibility.TryGetValue("stages",out bool stages)||stages;
    }
    // 头像上的控制与掉血异常也受组显隐控制，独立血脉标记沿用自己的显隐设置。
    internal static bool IconVisible(string? key,IReadOnlyDictionary<string,bool>? visibility)
        =>string.IsNullOrEmpty(key)||BattleMarkOrder.IsBloodline(key)||GroupVisible(GroupOf(key),visibility);
    // 对话框只修改自己的副本；应用时才交给宿主保存，取消不触碰原配置。
    internal static Dictionary<string,bool> CopyVisibility(IReadOnlyDictionary<string,bool>? visibility)
    {
        var result=new Dictionary<string,bool>(StringComparer.Ordinal);
        if(visibility is not null)
            foreach(var pair in visibility)result[pair.Key]=pair.Value;
        foreach(var group in Groups)result.TryAdd(group.Key,GroupVisible(group.Key,visibility));
        return result;
    }
    internal static Dictionary<string,bool> RestoreVisibility(IReadOnlyDictionary<string,bool>? visibility)
    {
        var result=CopyVisibility(visibility);
        foreach(var group in Groups)result[group.Key]=true;
        return result;
    }
    internal static Dictionary<string,bool> ToggleVisibility(IReadOnlyDictionary<string,bool>? visibility,IEnumerable<string> selected)
    {
        var result=CopyVisibility(visibility);
        var keys=selected.Where(k=>GroupIndex(k)>=0).Distinct(StringComparer.Ordinal).ToArray();
        bool show=keys.Any(k=>!result[k]);
        foreach(string key in keys)result[key]=show;
        return result;
    }
    internal static string[] FixedKeys(string group)
    {int index=GroupIndex(group);return index>=0?FixedOrder[index]:Array.Empty<string>();}
    internal static IEnumerable<string> FixedNames(string group) => FixedKeys(group)
        .Select(MarkIcons.NameOf).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal);
    internal static List<string> ArrangeGroups(IReadOnlyList<string>? order,IReadOnlyList<string>? legacy=null)
    {
        var result=new List<string>(Groups.Length);
        ScanGroups(null,order,legacy,result);
        return result;
    }
    internal static BattleMarkOrderItem[] CounterItems(IReadOnlyList<string>? order)=>BattleMarkOrder.Arrange(order,false)
        .Where(i=>GroupOf(i.Key)==Counters&&i.Key is not ("guard_permanent" or "a101_guard" or "entry_immunity")).ToArray();
    internal static int Priority(string? key,AppConfig config)
    {
        string group=GroupOf(key);
        int groupRank=ScanGroups(group,config.MarkGroupDisplayOrder,config.MarkDisplayOrder,null);
        int inner;
        if(group==Counters)inner=BattleMarkOrder.Priority(key,false,config.TianjiCounterDisplayOrder??config.MarkDisplayOrder);
        else inner=Array.IndexOf(FixedKeys(group),key);
        return groupRank*512+Math.Clamp(inner,0,500);
    }
    // 编辑列表与实际绘图共用迁移口径；热路径只扫描小列表，不创建集合。
    private static int ScanGroups(string? target,IReadOnlyList<string>? order,IReadOnlyList<string>? legacy,List<string>? output)
    {
        var configured=order??legacy;
        bool insertLock=true;
        if(configured is not null)
            for(int i=0;i<configured.Count;i++)
                if((order is null?GroupOf(configured[i]):configured[i])=="stage_lock"){insertLock=false;break;}
        int seen=0,next=0,rank=-1;
        VisitGroup("control",target,output,ref seen,ref next,ref rank);
        VisitGroup("damage",target,output,ref seen,ref next,ref rank);
        if(output is null&&rank>=0)return rank;
        if(configured is not null)
            for(int i=0;i<configured.Count;i++)
            {
                string old=configured[i];
                string group=order is null?GroupOf(old):old;
                if(insertLock&&group=="immune")VisitGroup("stage_lock",target,output,ref seen,ref next,ref rank);
                VisitGroup(group,target,output,ref seen,ref next,ref rank);
                if(output is null&&rank>=0)return rank;
            }
        foreach(var group in Groups)
        {
            if(insertLock&&group.Key=="immune")VisitGroup("stage_lock",target,output,ref seen,ref next,ref rank);
            VisitGroup(group.Key,target,output,ref seen,ref next,ref rank);
            if(output is null&&rank>=0)return rank;
        }
        return rank;
    }
    private static void VisitGroup(string group,string? target,List<string>? output,ref int seen,ref int next,ref int rank)
    {
        int id=GroupIndex(group);
        if(id<0||(seen&(1<<id))!=0)return;
        seen|=1<<id;
        if(group==target)rank=next;
        output?.Add(group);next++;
    }
    internal static HashSet<string> QuickItems(IEnumerable<TeamPet>? team)
    {
        var pets=(team??[]).Where(p=>p.Slot is >=1 and <=6&&p.Species>0).ToArray();
        var keys=BattleMarkOrder.QuickTargets(pets);
        foreach(var pet in pets)
        {
            if(pet.Species==3407)keys.Add("pandora_shadow");
            if(pet.Species==3338)keys.Add("morpheus_sketch");
            if(pet.Species is 3159 or 12942 or 12966 or 12976 or 13027)keys.Add("youhun");
        }
        foreach(var item in BattleMarkOrder.Arrange(null,false))
            if(GroupOf(item.Key)!=Counters||item.SourcePet=="多宠物")keys.Add(item.Key);
        return keys;
    }
    internal static List<string> InsertSelection(IReadOnlyList<string> items,IEnumerable<int> selected,int oneBased)
        =>InsertVisibleSelection(items,items,selected,oneBased);
    internal static List<string> InsertGroupSelection(IReadOnlyList<string> groups, IEnumerable<int> selected, int oneBased)
        => InsertSelection(groups, selected.Where(i => i >= 0 && i < groups.Count && !IsPortraitStatusGroup(groups[i])),
            Math.Max(PortraitGroupCount + 1, oneBased));
    internal static List<string> InsertVisibleSelection(IReadOnlyList<string> items,IReadOnlyList<string> visible,
        IEnumerable<int> selected,int oneBased)
    {
        var indices=selected.Where(i=>i>=0&&i<visible.Count).Distinct().Order().ToArray();
        var chosen=indices.Select(i=>visible[i]).Where(k=>items.Contains(k)).Distinct(StringComparer.Ordinal).ToArray();
        if(chosen.Length==0)return items.ToList();
        var set=chosen.ToHashSet(StringComparer.Ordinal);var rest=items.Where(k=>!set.Contains(k)).ToList();
        var remainingVisible=visible.Where(k=>!set.Contains(k)).ToArray();
        int position=Math.Clamp(oneBased-1,0,remainingVisible.Length);
        int insert=position<remainingVisible.Length?rest.IndexOf(remainingVisible[position])
            :remainingVisible.Length>0?rest.IndexOf(remainingVisible[^1])+1
            :Math.Min(items.ToList().IndexOf(chosen[0]),rest.Count);
        rest.InsertRange(Math.Max(0,insert),chosen);return rest;
    }
    internal static List<string> Expand(IEnumerable<string> groups,IReadOnlyList<string> counters,IEnumerable<string> previous)
    {
        var keys=groups.SelectMany(g=>g==Counters?counters.Where(k=>GroupOf(k)==Counters&&!BattleMarkOrder.IsBloodline(k)):FixedKeys(g));
        return keys.Concat(previous).Where(k=>!string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal).ToList();
    }
}
