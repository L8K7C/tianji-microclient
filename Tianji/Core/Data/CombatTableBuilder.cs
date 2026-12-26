using System.Globalization;
using System.Text.RegularExpressions;

namespace Tianji.Core.Data;

/// <summary>
/// 把 AngelConfigReader 产出的 26 份 XML 转成战斗表。
/// 行解析刻意与 tools/export_combat_data.mjs 同语义：轻量正则、属性原文、
/// 技能/精灵/道具不实体解码；只有 skill_desc 的 description 解码 &lt; &gt; &amp;。
/// </summary>
public static class CombatTableBuilder
{
    private static readonly Regex SkillTagRe = new(
        @"<SpiritSkillDes\b([^>]*)>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpiritTagRe = new(
        @"<SpiritDes\b([^>]*)>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TalentTagRe = new(
        @"<talentDes\b([^>]*)>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WeatherTagRe = new(
        @"<Weather\b([^>]*)>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ItemBlockRe = new(
        @"<Item>([\s\S]*?)</Item>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ItemFieldRe = new(
        @"<([A-Za-z_][\w.-]*)>([\s\S]*?)</\1>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RootTagRe = new(
        @"<([A-Za-z_][\w.:-]*)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// <paramref name="documents"/> 是 26 份 XML；<paramref name="combatConfigXml"/> 可为 null
    /// （此时天气表为空）。不写文件、不缓存、不校验 schema。
    /// </summary>
    public static CombatTables Build(IReadOnlyList<string> documents, string? combatConfigXml = null)
    {
        ArgumentNullException.ThrowIfNull(documents);

        string? skillXml = null, spiritXml = null, itemXml = null;
        foreach (var doc in documents)
        {
            switch (RootName(doc))
            {
                case "SpiritSkillConfig":
                    skillXml = doc;
                    break;
                case "SpiritConfig":
                    spiritXml = doc;
                    break;
                case "ItemConfig":
                    itemXml = doc;
                    break;
            }
        }

        if (skillXml is null) throw new InvalidDataException("Angel.config 缺少 spiritSkill_conf");
        if (spiritXml is null) throw new InvalidDataException("Angel.config 缺少 spirit_conf");
        if (itemXml is null) throw new InvalidDataException("Angel.config 缺少 ItemConfig");

        var skills = ParseSkills(skillXml, out var skillDescriptions);
        var talents = ParseTalents(skillXml);
        var spirits = ParseSpirits(spiritXml);
        var items = ParseItems(itemXml);
        var weathers = ParseWeathers(combatConfigXml);

        return new CombatTables(skills, spirits, items, weathers, skillDescriptions, talents);
    }

    private static CombatSkillRow[] ParseSkills(string xml, out CodexSkillRow[] descriptions)
    {
        var rows = new List<CombatSkillRow>(4096);
        var descById = new Dictionary<uint, CodexSkillRow>(4096);
        var attrs = new Dictionary<string, string>(24, StringComparer.Ordinal);

        foreach (Match match in SkillTagRe.Matches(xml))
        {
            ParseAttributes(match.Groups[1].Value, attrs);
            var id = UInt(attrs, "id");
            if (id == 0) continue;

            var name = Text(attrs, "name");
            var description = Text(attrs, "description");
            var description2 = Text(attrs, "description2");

            rows.Add(new CombatSkillRow
            {
                Id = id,
                Name = name,
                Property = Int(attrs, "property"),
                AttackType = Int(attrs, "attackType"),
                DamageType = Int(attrs, "damageType"),
                Power = Text(attrs, "power"),
                PpMax = Int(attrs, "ppMax"),
                Speed = Int(attrs, "speed"),
                CatchRate = Int(attrs, "catchRate"),
                SuperFormId = Int(attrs, "superFormID"),
                SuperFormSrc = Text(attrs, "superFormSrc"),
                Src = Text(attrs, "src"),
                Description = description,
                Description2 = description2,
            });

            // skill_desc 的语义与 /tools/_extract_desc.py 一致：只解码 description。
            descById[id] = new CodexSkillRow
            {
                Id = id,
                Name = name,
                Description = DecodeSkillDescription(description),
                Description2 = description2,
            };
        }

        // OrderBy 是稳定排序：重复 id 保持文件顺序，下游“后写覆盖”才能对上 188=60。
        descriptions = descById.Values.OrderBy(static r => r.Id).ToArray();
        return rows.OrderBy(static r => r.Id).ToArray();
    }

    private static CodexTalentRow[] ParseTalents(string xml)
    {
        var byId = new Dictionary<int, CodexTalentRow>(140);
        var attrs = new Dictionary<string, string>(8, StringComparer.Ordinal);

        foreach (Match match in TalentTagRe.Matches(xml))
        {
            ParseAttributes(match.Groups[1].Value, attrs);
            if (!attrs.TryGetValue("id", out var idText) || idText.Length == 0) continue;

            var id = IntText(idText);
            byId[id] = new CodexTalentRow
            {
                Id = id,
                Name = Text(attrs, "name"),
                Des = Text(attrs, "des"),
            };
        }

        return byId.Values.OrderBy(static r => r.Id).ToArray();
    }

    private static CombatSpiritRow[] ParseSpirits(string xml)
    {
        var rows = new List<CombatSpiritRow>(6500);
        var attrs = new Dictionary<string, string>(40, StringComparer.Ordinal);

        foreach (Match match in SpiritTagRe.Matches(xml))
        {
            ParseAttributes(match.Groups[1].Value, attrs);
            var id = UInt(attrs, "id");
            if (id == 0) continue;

            var mSpeed = Int(attrs, "mSpeed");
            if (mSpeed == 0) mSpeed = 2;   // 与 export 的 num(...) || 2 一致

            rows.Add(new CombatSpiritRow
            {
                Id = id,
                Name = Text(attrs, "name"),
                MType = Text(attrs, "mType") == "2" ? 2 : 0,
                MtypeXml = Int(attrs, "Mtype"),
                MSpeed = mSpeed,
                MspeedXml = Int(attrs, "mspeed"),
                Catchrate = Int(attrs, "catchrate"),
                Stats = new CombatStats(
                    Double(attrs, "sm"),
                    Double(attrs, "wg"),
                    Double(attrs, "fy"),
                    Double(attrs, "mg"),
                    Double(attrs, "mk"),
                    Double(attrs, "sd")),
                Features = IntList(Text(attrs, "features")),
                Group = IntList(Text(attrs, "group")),
                Evolution = Text(attrs, "evolution"),
                EvolutionFormId = Int(attrs, "EvolutionFormID"),
                Src = Text(attrs, "src"),
                IconSrc = Text(attrs, "iconSrc"),
                PreviewSrc = Text(attrs, "previewSrc"),
                Description = Text(attrs, "description"),
                GetForm = Text(attrs, "getForm"),
            });
        }

        return rows.OrderBy(static r => r.Id).ToArray();
    }

    private static CombatItemRow[] ParseItems(string xml)
    {
        var rows = new List<CombatItemRow>(7600);
        var fields = new Dictionary<string, string>(8, StringComparer.Ordinal);

        foreach (Match match in ItemBlockRe.Matches(xml))
        {
            ParseItemFields(match.Groups[1].Value, fields);
            var id = UIntText(FieldText(fields, "ID"));
            if (id == 0) continue;

            rows.Add(new CombatItemRow
            {
                Id = id,
                Name = FieldText(fields, "Name"),
                Price = IntText(FieldText(fields, "Price")),
                Desc = FieldText(fields, "Desc"),
                Unique = IntText(FieldText(fields, "Unique")),
                Type = (int)(id >> 24),
                SubType = (int)((id >> 16) & 0x0F),
            });
        }

        return rows.ToArray();
    }

    private static CombatWeatherRow[] ParseWeathers(string? xml)
    {
        if (string.IsNullOrEmpty(xml)) return Array.Empty<CombatWeatherRow>();

        var rows = new List<CombatWeatherRow>(32);
        var attrs = new Dictionary<string, string>(4, StringComparer.Ordinal);
        foreach (Match match in WeatherTagRe.Matches(xml))
        {
            ParseAttributes(match.Groups[1].Value, attrs);
            rows.Add(new CombatWeatherRow
            {
                Id = Int(attrs, "id"),
                Tooltip = Text(attrs, "tooltip"),
            });
        }

        return rows.OrderBy(static r => r.Id).ToArray();
    }

    private static string RootName(string xml)
    {
        var match = RootTagRe.Match(xml);
        return match.Success ? match.Groups[1].Value : "";
    }

    /// <summary>解析 key="value" 属性串；values 原样保留（不做实体解码）。</summary>
    private static void ParseAttributes(string text, Dictionary<string, string> into)
    {
        into.Clear();
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == '/')) i++;
            if (i >= text.Length) break;

            var keyStart = i;
            while (i < text.Length && text[i] != '=' && !char.IsWhiteSpace(text[i])) i++;
            var keyEnd = i;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] != '=') break;
            i++;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length || text[i] != '"') break;
            i++;

            var valueStart = i;
            while (i < text.Length && text[i] != '"') i++;
            var valueEnd = i;
            if (i < text.Length) i++;

            if (keyEnd > keyStart)
                into[text.Substring(keyStart, keyEnd - keyStart)] = text.Substring(valueStart, valueEnd - valueStart);
        }
    }

    private static void ParseItemFields(string body, Dictionary<string, string> into)
    {
        into.Clear();
        foreach (Match match in ItemFieldRe.Matches(body))
            into[match.Groups[1].Value] = match.Groups[2].Value;
    }

    private static string Text(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var value) ? value : "";

    /// <summary>Item 子标签文本：去 &lt;![CDATA[…]]&gt; 壳再 trim（与 export 的 get 一致）。</summary>
    private static string FieldText(Dictionary<string, string> map, string key)
    {
        if (!map.TryGetValue(key, out var value)) return "";
        if (value.StartsWith("<![CDATA[", StringComparison.Ordinal)) value = value.Substring(9);
        if (value.EndsWith("]]>", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 3);
        return value.Trim();
    }

    private static uint UInt(Dictionary<string, string> map, string key) => UIntText(Text(map, key));
    private static int Int(Dictionary<string, string> map, string key) => IntText(Text(map, key));
    private static double Double(Dictionary<string, string> map, string key) => DoubleText(Text(map, key));

    private static uint UIntText(string raw)
    {
        if (raw.Length == 0) return 0;
        return uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static int IntText(string raw)
    {
        if (raw.Length == 0) return 0;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static double DoubleText(string raw)
    {
        if (raw.Length == 0) return 0;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static int[] IntList(string raw)
    {
        if (raw.Length == 0) return Array.Empty<int>();
        var parts = raw.Split(',');
        var result = new int[parts.Length];
        var count = 0;
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;   // JS .filter(Boolean)
            result[count++] = IntText(part);
        }

        if (count != result.Length) Array.Resize(ref result, count);
        return result;
    }

    /// <summary>与 tools/_extract_desc.py 的 description 解码顺序一致。</summary>
    private static string DecodeSkillDescription(string value)
    {
        if (value.IndexOf('&') < 0) return value;
        return value
            .Replace("&lt;", "<")
            .Replace("&gt;", ">")
            .Replace("&amp;", "&");
    }
}
