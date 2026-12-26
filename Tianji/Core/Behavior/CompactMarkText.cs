using System.Globalization;
using System.Text.RegularExpressions;
using Tianji.Core.Combat;

namespace Tianji.Core.Behavior;

/// <summary>展示摘要：只保留已发布的标记数值，不由说明文字推导新的战斗状态。</summary>
internal static class CompactMarkText
{
    private const string RewoundSummaryPrefix = "被回溯·";
    private static readonly Regex SummaryColon = new(@"[ \t　]*[:：][ \t　]*", RegexOptions.Compiled);

    private static readonly Regex UncertainReading = new(
        @"[?？~～≈≥≤]|待确认|未确认|待核实|待核对|未知|未定|不确定|未明确|不唯一|可能|候选|范围|未记录|未公开"
        + @"|[\d%％]\s*[-–—−至到]\s*[-−]?\d|\d\s*或|\d+(?:\s*/\s*\d+){2,}"
        + @"|\d\s*(?:以上|以下|起|\+(?![A-Za-z\u4e00-\u9fff]))|(?:^|[:：])\s*(?:约|至少(?:剩)?|最多(?:剩)?|至多(?:剩)?)\s*\d",
        RegexOptions.Compiled);
    private static readonly Regex ExactExecuteComparison = new(@"(?<=斩杀)≤(?=[0-9]+血(?:$|[（；·]))", RegexOptions.Compiled);
    private static readonly Regex YakRageRange = new(@"(?:^|(?<=[\n·；]))[ \t]*怒火(?:值)?[ ：:]*[0-9]+～[0-9]+/[1-9][0-9]*(?=[ \t\r]*(?:$|[\n·；]))", RegexOptions.Compiled);
    private static readonly Regex DeerShieldBand = new(@"(?:^|(?<=[\n·；]))灵气(?:0|[1-6]00)\+·增威[0-9]{1,3}(?:~[0-9]{1,3})?点(?=[\r\n·；]|$)", RegexOptions.Compiled);
    private static readonly Regex SaturatedWheel = new(@"(?:^|(?<=[\n·；]))时轮值[:：]667\+(?=[\r\n·；]|$)", RegexOptions.Compiled);

    // 标准状态已有独立图标，血脉文字只列专属标记和资源。
    internal static bool IncludeInSummary(string? key) => key?.StartsWith("status_", StringComparison.Ordinal) != true
        && key?.StartsWith("stat_", StringComparison.Ordinal) != true && key != "suoqiang" && key != HealingBlockMechanics.Icon;

    // 螣岚的「威力易伤」是另一类，不参与光狐「所有伤害易伤」的乘算合并。
    private static readonly Regex VulnerabilityField = new(@"(?<!威力)易伤(?<value>\d+(?:\.\d+)?)%", RegexOptions.Compiled);

    /// <summary>多个来源的易伤按乘算合并成一个读数：25% 与 25% → 56.25%，25% 与 56.25% → 95.31%。</summary>
    internal static string[] MergeVulnerability(string[] fields)
    {
        double factor = 1;
        int first = -1, count = 0;
        for (int i = 0; i < fields.Length; i++)
        {
            var match = VulnerabilityField.Match(fields[i]);
            if (!match.Success) continue;
            factor *= 1 + double.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture) / 100;
            if (first < 0) first = i;
            count++;
        }
        if (count <= 1) return fields;
        string total = ((factor - 1) * 100).ToString("0.##", CultureInfo.InvariantCulture);
        var merged = fields.Select((field, index) => index == first
            ? VulnerabilityField.Replace(field, "易伤" + total + "%", 1)
            : VulnerabilityField.IsMatch(field) ? "" : field).Where(field => field.Length > 0).ToArray();
        return merged;
    }

    internal static string Join(IEnumerable<string?> marks)
    {
        var fields = MergeVulnerability(marks.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim()).Distinct(StringComparer.Ordinal).ToArray());
        // 回溯与亡语各自保留角标，摘要只显示一次相同的易伤读数。
        var rewind = fields.FirstOrDefault(field => field.StartsWith("被回溯", StringComparison.Ordinal)
            || field.StartsWith("已回溯", StringComparison.Ordinal));
        if (rewind is null) return string.Join(" · ", fields);
        var vulnerability = rewind.Split('·').FirstOrDefault(part => part.StartsWith("易伤", StringComparison.Ordinal));
        return string.Join(" · ", fields.Where(field => field != vulnerability));
    }

    internal static string JoinSummary(IEnumerable<string?> fields) =>
        Join(fields.Select(text => text is not null && (text.Contains(':') || text.Contains('：'))
            ? SummaryColon.Replace(text, ":") : text)).Replace(" · ", "·", StringComparison.Ordinal);

    internal static string? ConfirmedCount(string? count) =>
        !string.IsNullOrWhiteSpace(count) && !UncertainReading.IsMatch(count) ? count : null;

    private static bool NeedsFilter(string text, string? key)
    {
        // 这条本身就是“永久防控状态无法确认”的提示；过滤掉会让整条标记消失。
        if (key == "guard_permanent") return false;
        return UncertainReading.IsMatch(key switch
        {
            "yak_rage" => YakRageRange.Replace(text, ""),
            "jade_deer" => DeerShieldBand.Replace(text, ""),
            "time_wheel" => SaturatedWheel.Replace(text, ""),
            _ => text
        });
    }

    internal static string ConfirmedTooltip(string text, string? key = null)
    {
        if (!NeedsFilter(text, key)) return text;
        return string.Join("\n", text.Split('\n').Select(line => KeepConfirmedFields(line, key, '；', '·'))
            .Where(line => line.Length > 0));
    }

    private static string KeepConfirmedFields(string text, string? key, params char[] separators)
    {
        if (!NeedsFilter(text, key)) return text;
        return string.Join(separators[0], text.Split(separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            // 斩杀精力线的比较符是确定的触发条件。仅忽略这处符号，候选、区间等其他信号继续过滤。
            .Select(field =>
            {
                string reading = field.Contains('≤') ? ExactExecuteComparison.Replace(field, "") : field;
                if (!NeedsFilter(reading, key)) return field;
                return field.StartsWith("回溯待触发", StringComparison.Ordinal) ? "回溯待触发" : "";
            })
            .Where(field => field.Length > 0));
    }

    private static bool HasOnlyCandidateMark(string? key, string? count, string? summary) =>
        ((key is "yidiao" or "zhuandiao") && count == "?")
        || summary?.StartsWith("携带时·", StringComparison.Ordinal) == true;

    internal static string ForBadgeTip(string? key, string tip, string? count, string? summary)
    {
        if (HasOnlyCandidateMark(key, count, summary)) return "";
        if (key is "earth_burst" or "star_dome" or "gravel" or "blood_hunt" or "lucifer_charm" or "night_lost" or "fox_flame" or "wing_flight" or "wing_void" or "shell_scar" or "vine_hook" or "sluggish" or "hera_root" or "pig_star" or "gear_lock" or "dark_team" or "light_next"
            or "duel_trap" or "death_seal" or "lotus_burn" or "bone_etch" or "surge_tide" or "drum_thunder" or "drum_fire" or "quanta_blade") return ConfirmedTooltip(tip.Trim(), key);
        if (key == XuanwuReversalMarks.Key || XiaoyuOutfitMarks.IsPiece(key) || key == PetMarkDefinition.SwordQi.Key
            || key is "purple_dust" or "spirit_lure" or "garbled_code" or "fire_dance" or "reincarnation_circle"
                or "healing_down" or "brave_seed" or "firelight_target" or "guardian_target" or "milk_confusion"
                or "ileana_lock" or "slaughter_shadow" or "phoenix_link" or "crystal_electron" or "bright_light"
                or "soul_ghost" or "healing_invert" or "time_weather" or "morpheus_color" or "morpheus_sketch")
            return ConfirmedTooltip(tip.Trim());
        if (key is "thunder_tail" or "jade_deer" or "crane_hunt" or TimedTargetMechanics.FuyingIcon or TimedTargetMechanics.FormationIcon or TimedTargetMechanics.HatredIcon or TimedTargetMechanics.IllusionIcon) return ConfirmedTooltip(tip.Trim(), key);
        string shown = KeepConfirmedFields(summary ?? "", key, '·', '；');
        if (summary is not null && shown.Length == 0) return Name(key);
        count = ConfirmedCount(count);
        if ((key is "time_departure" or "rewound") && count is null && shown.Length > 0)
            return Name(key) + "\n" + shown.Trim();
        string text = ConfirmedTooltip(Of(key, ConfirmedTooltip(tip, key), count, shown), key);
        return text.Length > 0 ? text : Name(key);
    }

    // 播报顶部及血脉摘要只写名称、数值和必要进度；不改变图标或资源计算。
    internal static string ForSummary(string? key, string tip, string? count = null, string? summary = null)
    {
        if (key == "frost_pact" && summary?.EndsWith("/15", StringComparison.Ordinal) == true)
            summary = summary[..^3];
        if (key == "frost_veil" && summary?.StartsWith("冰霜映魄", StringComparison.Ordinal) == true)
            summary = "防控" + summary[4..];
        if (HasOnlyCandidateMark(key, count, summary)) return "";
        string shown = KeepConfirmedFields(summary ?? "", key, '·', '；');
        // 自身计数器已建立但数值尚未收窄。仅保留名称，不扩展到可能未施加的目标状态。
        if (summary is not null && shown.Length == 0)
        {
            if (string.IsNullOrWhiteSpace(summary)) return "";
            return key switch
            {
                "data_computation" when summary.StartsWith("演算 ") => "演算",
                "crane_resonance" when summary.StartsWith("共鸣 ") => "共鸣",
                "twin_sonata" when summary.StartsWith("冰晶 ") => "冰晶",
                "moon_flux" when summary.StartsWith("望月 ") => "望月",
                "sand_gold" when summary.StartsWith("砂金 ") => "砂金",
                "sea_fury" when summary.StartsWith("怒气 ") && summary.Contains("战意 ") => "怒气·战意",
                "shadow_rewind" when summary.StartsWith("湮影 ") => "湮影",
                _ => ""
            };
        }
        return KeepConfirmedFields(BuildSummary(key, ConfirmedTooltip(tip, key), ConfirmedCount(count), summary is null ? null : shown), key, '·', '；');
    }

    private static string BuildSummary(string? key, string tip, string? count, string? summary)
    {
        string text = Of(key, tip, count, summary);
        if (text.Length == 0) return "";
        if (key == "pandora_shadow") return text; // 名单内是队友名字，不套用下方标记简称。
        if (key == "yinyang" && text.StartsWith("阴阳", StringComparison.Ordinal))
            text = text["阴阳".Length..].TrimStart(' ', ':', '：');
        if (key == "qingfu")
        {
            // 同一key也表示目标青蚨；只压短血脉鬻财的原文，不改目标层数。
            string resource = Of(null, tip, summary: summary).Replace(" ", "", StringComparison.Ordinal);
            foreach (string prefix in new[] { "鬻财：已回收青蚨", "鬻财:已回收青蚨", "鬻财已回收青蚨" })
                if (resource.StartsWith(prefix, StringComparison.Ordinal)) return "鬻财：" + resource[prefix.Length..];
            if (resource.StartsWith("鬻财：", StringComparison.Ordinal)) return resource;
        }
        if (key == "rewound" && text.StartsWith("回溯待触发", StringComparison.Ordinal))
        {
            string remaining = text["回溯待触发".Length..].Replace(" ", "", StringComparison.Ordinal);
            return "待回溯" + remaining;
        }
        if (key == "rewound" && (text.StartsWith("待回溯", StringComparison.Ordinal) || text.StartsWith("被回溯", StringComparison.Ordinal)
            || text.StartsWith("已回溯", StringComparison.Ordinal)))
            return text.Replace(" ", "", StringComparison.Ordinal);
        if (key == "rewound" && summary is not null && text.StartsWith("易伤", StringComparison.Ordinal))
            return RewoundSummaryPrefix + text;
        if (key is "healing_down" or "pandora_healing_flat")
            text = text.Replace("点 · ", "点", StringComparison.Ordinal).Replace("点·", "点", StringComparison.Ordinal);
        // 这些资源已提供完整短摘要，保留名字前的冒号和数值的小数点。
        if (key is "thunder_tail" or "jade_deer" or "time_wheel" or "soul_chain") return text;
        if (key == "zhanye" && string.IsNullOrWhiteSpace(summary))
        {
            var parts = new List<string>();
            foreach (string part in text.Split(" · ", StringSplitOptions.RemoveEmptyEntries))
            {
                int space = part.IndexOf(' ');
                string label = space < 0 ? part : part[..space];
                string value = space < 0 ? "" : part[(space + 1)..].Trim();
                if (label == "斩业")
                {
                    if (int.TryParse(count, out int layers) && layers is >= 0 and <= 4) value = layers + "/4";
                    else if (!(value.Length == 3 && value[0] is >= '0' and <= '4' && value.EndsWith("/4", StringComparison.Ordinal))) continue;
                }
                else
                {
                    if (value is not ("0" or "1")) continue;
                    if (label == "造成抵抗") label = "抵抗";
                    if (label == "受克制") label = "克制";
                }
                parts.Add(label + value);
            }
            return string.Join("·", parts);
        }
        if (key is "seal" or "suoqiang" && !string.IsNullOrEmpty(count))
            return (key == "seal" ? "禁锢" : "锁强") + count + "回合";
        if (key == "youhun") return "游魂";
        if (key == "lingya") return "灵芽✓";
        if (key == "chongneng")
        {
            string mode = tip.Contains("奇数回合登场", StringComparison.Ordinal) ? "减伤形态"
                : tip.Contains("偶数回合登场", StringComparison.Ordinal) ? "限伤形态" : "";
            return Join(new[] { mode, tip.Contains("\n永久免控：", StringComparison.Ordinal) ? "永久免控" : "" })
                .Replace(" · ", "·", StringComparison.Ordinal);
        }
        if (key == "demon") return "魔障";
        if (key == "demon_energy" && !string.IsNullOrEmpty(count)) return "魔能" + count;
        if (key == "dance")
        {
            if (count?.EndsWith("/3", StringComparison.Ordinal) == true) return "舞伴" + count;
            if (tip.StartsWith("舞伴（", StringComparison.Ordinal))
            {
                // 共舞在妙舞凝睇耗尽时改为回PP，图标用 + 表示，此时追加固伤为0。
                if (tip.Contains("按共舞推算", StringComparison.Ordinal)) return "舞伴";
                return "舞伴" + (count == "+" ? "0" : count);
            }
        }
        if (key is "dance" or "caihong" or "jinyu")
        {
            const string rosterPrefix = "当前舞伴：";
            var partner = tip.Split('\n').FirstOrDefault(line => line.StartsWith(rosterPrefix, StringComparison.Ordinal));
            string stance = key == "caihong" ? "裁虹" : key == "jinyu" ? "烬羽"
                : count == "0" ? "妙舞PP0" : "";
            if (partner is null) return stance;
            string names = partner[rosterPrefix.Length..].Replace("、敌方 ", "，(敌)", StringComparison.Ordinal);
            if (names.StartsWith("己方 ", StringComparison.Ordinal)) names = "(己)" + names[3..];
            else if (names.StartsWith("敌方 ", StringComparison.Ordinal)) names = "(敌)" + names[3..];
            return JoinSummary(new[] { stance, "舞伴[" + names + "]" });
        }
        foreach (var (full, brief) in new (string, string)[]
        {
            ("怒火值", "怒火"), ("完美照片", "完美"), ("残影照片", "残影"),
            ("茄子额外回合", "茄子额外"), ("剩余罡气", "罡气"), ("充能机甲", "充能"),
            ("塞勒姆·旋律", "旋律"), ("天火印记", "天火"), ("遗音印记", "遗音"),
            ("火羽印记", "火羽"), ("音阶·俄尔普斯", "音阶"), ("协奏·俄尔普斯", "协奏"),
            ("物攻增益", "物攻"), ("回溯印记 已确认", "回溯印记"),
            ("花蕾：已采撷", "花蕾已采"), ("花蕾：滋养", "花蕾"),
        }) text = text.Replace(full, brief, StringComparison.Ordinal);
        if (key == "equation") text = text.Replace(":", "", StringComparison.Ordinal);
        return text.Replace(" ", "", StringComparison.Ordinal).Replace("：", "", StringComparison.Ordinal);
    }

    internal static string Of(string? key, string tip, string? count = null, string? summary = null)
    {
        if (key == "demon") return "魔障";
        if (key == "pandora_shadow")
        {
            string team = (string.IsNullOrWhiteSpace(summary) ? tip : summary).Trim();
            string? names = team.StartsWith(MarkTipParser.AllyLabel, StringComparison.Ordinal)
                ? team[MarkTipParser.AllyLabel.Length..].TrimStart(' ', ':', '：')
                : team.StartsWith("厄影：", StringComparison.Ordinal) || team.StartsWith("厄影:", StringComparison.Ordinal)
                    ? team[3..].TrimStart() : null;
            if (names is not null)
                return names == "无" ? "厄影×" : MarkTipParser.ShortAllyPrefix +
                    names.Replace(" ", "", StringComparison.Ordinal).Replace('，', '、').Replace(',', '、') + "]";
        }
        if (!string.IsNullOrWhiteSpace(summary))
        {
            string text = summary.Trim();
            return key == "shiyuan" ? ShiYuanSummary(text) : text;
        }
        if (key == "shiyuan") return ConfirmedCount(count) is { } bonus ? $"增威{bonus}点" : "噬元";
        if (string.IsNullOrWhiteSpace(tip)) return "";
        string[] fields = key switch
        {
            "photography" => new[] { "相纸", "完美照片", "残影照片", "满幅", "茄子额外回合" },
            "data_computation" => new[] { "演算" },
            "crane_resonance" => new[] { "共鸣之势" },
            "sea_fury" => new[] { "怒气", "战意" },
            "twin_sonata" => new[] { "冰晶" },
            "yak_rage" => new[] { "怒火值", "焰影" },
            "time_rewind" => new[] { "回溯次数", "协律" },
            "shadow_rewind" => new[] { "回溯次数", "湮影" },
            "thunder_angel" => new[] { "瑜华", "力天使" },
            "refraction" => new[] { "光彩", "折射" },
            "moon_flux" => new[] { "望月", "无望月累计增幅", "血脉固伤", "血脉自身回复效果" },
            "zhanye" => new[] { "当前斩业", "行动次数", "受克制", "造成抵抗" },
            _ => Array.Empty<string>(),
        };
        if (fields.Length > 0)
        {
            var values = new List<string>();
            foreach (string field in fields)
            {
                var line = tip.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith(field + "：", StringComparison.Ordinal));
                if (line is null) continue;
                string label = field switch { "当前斩业" => "斩业", "行动次数" => "行动", "回溯次数" => "回溯", "共鸣之势" => "共鸣", "无望月累计增幅" => "增威", "血脉固伤" => "固伤层", "血脉自身回复效果" => "回复", _ => field };
                string rawValue = line[(field.Length + 1)..].Trim();
                string value = field == "冰晶" ? IceLayers(rawValue)
                    : key == "yak_rage" ? ResourceFraction(rawValue) : ResourceValue(rawValue);
                if (field == "力天使" && (value is "否" or "未生效") || field == "满幅" && value == "未进入") continue;
                if (field == "力天使" && (value is "是" or "已生效") || field == "满幅" && value == "已进入")
                { values.Add(label); continue; }
                values.Add(label + " " + value);
            }
            // 保留内部字段是否可读的信息，交给摘要和悬停入口判定。
            return values.Count > 0 ? Join(values) : Name(key) + " ?";
        }
        if (key == "status_immune") return tip.Contains("所有异常状态", StringComparison.Ordinal) ? "免异常"
            : tip.Replace("免疫异常：", "免疫 ", StringComparison.Ordinal).Split('\n')[0].Trim();
        if (key == "status_immune_debuff") return "免负面";
        if (key == "ice_mark") return "冰雪";
        if (key is "crane_hunt" or "bright_light")
            return (key == "crane_hunt" ? "狩猎 " : "明光 ")
                + (int.TryParse(count, out int layers) ? layers + "层" : "待确认");
        if (key == "healing_down" && count == "?") return "减疗 待确认";
        if (key == "healing_down") return Value(tip.Split('\n')[0]) + (string.IsNullOrEmpty(count) ? "" : " · " + count + "回合");
        if (key is not null && MarkDisplayPolicy.IsSelfResource(key) && !string.IsNullOrEmpty(count))
            return Name(key) + " " + count;
        return Value(tip.Split('\n')[0]);
    }

    // 旧快照只转换已保存的字段。没有记下当时的出招次数时，省略进度。
    private static string ShiYuanSummary(string text)
    {
        if (text.StartsWith("噬元", StringComparison.Ordinal))
        {
            int attributes = text.IndexOf("·属性:", StringComparison.Ordinal);
            if (attributes > 2 && int.TryParse(text.AsSpan(2, attributes - 2), out int bonus))
            {
                string names = text[(attributes + "·属性:".Length)..].Replace("恶魔", "恶魇", StringComparison.Ordinal);
                return $"增威{bonus}点·属性[{names}]";
            }

            int power = text.IndexOf("·增威", StringComparison.Ordinal);
            if (power >= 0 && text.EndsWith("点", StringComparison.Ordinal))
                text = text[(power + 1)..] + "·" + text[..power];
        }
        return text.Replace("噬元[]", "属性×", StringComparison.Ordinal)
            .Replace("噬元[", "属性[", StringComparison.Ordinal)
            .Replace("噬元×", "属性×", StringComparison.Ordinal)
            .Replace("护主", "噬元", StringComparison.Ordinal);
    }

    private static string Name(string? key) => key == "shiyuan" ? "噬元" : key == "salem" ? "吟唱" : key is null ? "标记"
        : MarkIcons.NameOf(key) is { Length: > 0 } name ? name : "标记";

    private static string IceLayers(string value)
    {
        // 原始文本只允许一个精确整数及可选“层”，不能先剥掉“可能/待确认”再冒充确定值。
        if (value.EndsWith("层", StringComparison.Ordinal)) value = value[..^1];
        return value.Length > 0 && value.All(c => c is >= '0' and <= '9') && int.TryParse(value, out int layers)
            ? layers + "层" : "待确认";
    }

    private static string ResourceValue(string value)
    {
        // 「80%（最多降至50%）」这类：括号里说的是上限，前面那个是确定值，不能因为出现"最多"就判成未知。
        int paren = value.IndexOfAny(new[] { '（', '(' });
        string head = paren > 0 ? value[..paren].Trim() : value;
        bool headIsNumber = head.Length > 0 && (char.IsDigit(head[0]) || head[0] == '+');
        bool capped = value.Contains("最多", StringComparison.Ordinal) || value.Contains("至多", StringComparison.Ordinal);
        if (new[] { "可能", "候选", "待确认", "未知", "范围" }.Any(word => value.Contains(word, StringComparison.Ordinal))
            || (capped && !headIsNumber)
            || value.Count(c => c == '/') > 1
            || System.Text.RegularExpressions.Regex.IsMatch(value, @"\d\s*[～~–]\s*\d")) return "待确认";
        return Value(value);
    }

    private static string ResourceFraction(string value)
    {
        string head = value.Split('（', '(')[0].Trim();
        // 怒火保留数值区间及分母，既不丢掉最大精力，也不把不确定区间伪装成0。
        return System.Text.RegularExpressions.Regex.IsMatch(head, @"^\d+(?:[～~–]\d+)?/\d+$")
            ? head : ResourceValue(value);
    }

    private static string Value(string value)
    {
        value = value.Split('（', '(', '；', ';')[0].Trim().Replace("可能为 ", "", StringComparison.Ordinal);
        if (value.Contains("待确认", StringComparison.Ordinal) || value.Contains("未知", StringComparison.Ordinal)) return "?";
        return value.Length == 0 ? "?" : value;
    }
}

