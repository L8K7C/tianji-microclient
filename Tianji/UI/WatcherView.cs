using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// 标记数据：自身资源仅进血脉悬停，目标状态保留图标。
/// 可见图标的Count非空时在右下角叠层数（例如层岚和正负强化）。
/// </summary>
internal sealed record BadgeVm(
    string Text,
    Color Back,
    string? Icon = null,
    string Tip = "",
    string? Count = null,
    string? Key = null,
    Color? CountColor = null,
    bool HoverOnly = false,
    string? Summary = null)
{
    private static readonly Color Fallback = Color.FromArgb(0x8A, 0x4B, 0x08);
    public bool ActualStatus { get; init; }
    public MarkOrigin Origin { get; init; }
    public int Priority => BattleMarkOrder.ConfiguredPriority(Key, HoverOnly, ActualStatus, Program.Config);

    /// <summary>按 MarkIcons 的 key 造标记：有图就只画图，没图退回单字 chip。</summary>
    public static BadgeVm Mark(string key, string label, string? count = null,
        Color? countColor = null, string? tip = null, bool hoverOnly = false, string? summary = null)
    {
        var icon = MarkIcons.PathOf(key);
        var name = tip ?? (label.Length > 0 ? label : MarkIcons.NameOf(key));
        return new BadgeVm(label, icon is null ? Fallback : Color.Transparent, icon, name, CompactMarkText.ConfirmedCount(count), key, countColor,
            hoverOnly || MarkDisplayPolicy.IsSelfResource(key), summary);
    }

    public bool ShowIcon => !HoverOnly && BattleMarkGroups.IconVisible(Key, Program.Config.MarkGroupVisibility) &&
        (Icon is not null || !string.IsNullOrEmpty(Text) || !string.IsNullOrEmpty(Tip));

    public static BadgeVm IconOnly(string? icon, string tip) =>
        new("", icon is null ? Fallback : Color.Transparent, icon, tip);

    /// <summary>缺图兜底用的文字 chip（画第一个字）。</summary>
    public static BadgeVm TextChip(string text, Color back, string? tip = null) =>
        new(text, back, null, tip ?? text);
}

/// <summary>一张卡要显示的内容。null 列表 = 不在战斗中，只画空框。</summary>
internal sealed class CardVm
{
    public string Title = "";
    public int SlotIndex;
    public string PetName = "";
    public string MarkSummary = "";
    public List<(string? Category, string Text)> SummaryParts = new();
    public TimeWheelProgress? TimeWheel;
    public int GuardTurns;
    public string GuardSummary = "";
    public string TitleTip = "";
    public string[] Skill = new string[4];
    public string[] Pp = new string[4];
    public bool[] PpRed = new bool[4];
    public string Hp = "";
    public string? CorpseDrainText;
    public int Pct;
    public string? BattleIconFile;
    public string? BattleSkinIconFile;
    private string? _icon;
    public string? Icon
    {
        get => (BattleSkinIconFile is { } skin ? IconStore.GetReady(skin) : null)
            ?? (BattleIconFile is { } file ? IconStore.GetReady(file) : _icon);
        set => _icon = value;
    }
    public string?[] Equips = new string?[3];

    /// <summary>装备悬停详情（名字 + 基础/特殊属性，来自 EquipText.Describe）。</summary>
    public string[] EquipTips = new string[3];

    /// <summary>血脉候选（多血脉时 >1；帧里带值就是单条）。</summary>
    public ushort[] TalentIds = Array.Empty<ushort>();

    /// <summary>物种 id（血脉"无/未知"提示要用）。</summary>
    public uint SpeciesId;

    /// <summary>宝典明确该物种没有血脉（用于把"无"和"未知"分开）。</summary>
    public bool TalentKnownNone;

    /// <summary>血脉悬停详情（名字；按物种记录会注明）。</summary>
    public string TalentTip = "";
    public BloodlineIconState BloodlineState = BloodlineIconState.KnownNone;
    public bool TalentInactive;
    public string TalentResourceTip = "";

    public string Status = "";
    public string Mark = "";
    public List<BadgeVm> Badges = new();
    public bool Highlight;
    public bool Died;     // 已阵亡：整卡压暗 + 盖"阵亡"
    public bool Milk;     // 奶位高亮：被治疗的目标（名字深蓝）
    public bool Healed;   // 本回合精力增加（包括自奶），不能据此判断奶位
    public ushort TalentId;
    public string TalentChar = "";
    public Image? TalentIcon;
    public string? TalentResourceIcon;
    public string TalentCount = "";
    public BadgeVm? PortraitMark;
    public BadgeVm? TalentMark;
    public IEnumerable<BadgeVm> AllMarks => Badges.Concat(new[] { PortraitMark, TalentMark }.OfType<BadgeVm>());
    public bool HasHoverOnlyMarks => AllMarks.Any(badge => badge.HoverOnly) || TalentResourceTip.Length > 0;
    public bool HasTalentAnchor => MarkDisplayPolicy.ShowTalentAnchor(TalentKnownNone,
        TalentIcon is not null || TalentResourceIcon is not null || TalentChar.Length > 0, HasHoverOnlyMarks);
    public string TalentHoverText => TalentTip.Length > 0 ? TalentTip : MarkDisplayPolicy.HoverText("",
        AllMarks.OrderBy(b => b.Priority).Select(BadgePaint.TipOf).Append(TalentResourceTip));

    /// <summary>技能是威力还是变化；威力技能带数值。</summary>
    public bool[] SkillIsPower = new bool[4];
    public int[] SkillPower = new int[4];
    public string[] SkillTip = new string[4];
    /// <summary>每个技能已确认的抓瞎剩余次数；无可显示读数时为0。</summary>
    public int[] SkillBlindRemaining = new int[4];
    /// <summary>每个技能已确认的抓瞎剩余回合（回合型）；无可显示读数时为0。</summary>
    public int[] SkillBlindRounds = new int[4];

    /// <summary>抓瞎展示读数：回合型优先（两种同时存在时括号显示回合数，悬停里两条都给）。</summary>
    public int SkillBlindSlot(int slot, out SkillBlindKind kind)
    {
        kind = slot >= 0 && slot < SkillBlindRounds.Length && SkillBlindRounds[slot] > 0
            ? SkillBlindKind.Rounds : SkillBlindKind.Uses;
        return kind == SkillBlindKind.Rounds ? SkillBlindRounds[slot] : SkillBlindRemaining[slot];
    }

    /// <summary>强控技能（睡眠/冰冻/恐惧…让对手无法行动）：技能名标红（SkillTraits.IsHardControl）。</summary>
    public bool[] SkillHardControl = new bool[4];

    /// <summary>能回复怅语别吟 PP 的阵亡队友，整张卡的 PP 数字统一标紫。</summary>
    public bool HighlightConversionPp;

    public List<BadgeVm> AvatarStatus = new();

    /// <summary>没进战斗时的占位卡：头像空框 + 右下角血脉小格 + 3 个空装备格。</summary>
    public bool Placeholder;

    /// <summary>没进战斗时 6 张卡统一画这张。</summary>
    public static readonly CardVm Empty = new()
    {
        Title = "♂  [关系] 宠物名称",
        Skill = new[] { "技能名称", "技能名称", "技能名称", "技能名称" },
        Pp = new[] { "0/0", "0/0", "0/0", "0/0" },
        Hp = "0",
        Pct = 100,
        Placeholder = true,
    };
}

/// <summary>
/// 计数助手页：6 张 SpiritFrame 卡。坐标来自 TjLayout（UIA），配色来自参考截图采样。
/// </summary>
internal sealed class WatcherView
{
    private static bool FrostUi => !LiquidGlassTheme.Active && WinterSkin.FrostScroll;
    private static readonly ColorMatrix InactiveTalentMatrix = new(new[]
    {
        new[] { .299f, .299f, .299f, 0f, 0f }, new[] { .587f, .587f, .587f, 0f, 0f },
        new[] { .114f, .114f, .114f, 0f, 0f }, new[] { 0f, 0f, 0f, 1f, 0f }, new[] { 0f, 0f, 0f, 0f, 1f },
    });
    private static readonly Dictionary<string, Image> ImageCache = new();
    private readonly List<(Rectangle Rect, string Tip)> _badgeHits = new();
    private readonly List<(Rectangle Rect, string Tip)> _equipHits = new();
    private readonly List<(Rectangle Rect, string Tip)> _talentHits = new();
    private readonly List<(Rectangle Rect, string Tip)> _skillHits = new();

    public int ExtraHeight;
    public static int RequiredExtraHeight(CardVm[]? cards) => Program.Config.FixedMarkBarHeight
        ? CardBadgeLayout.ExtraHeight(0, fixedExpanded: true) : cards is {Length:>0}
        ? cards.Max(c=>CardBadgeLayout.ExtraHeight(c.Badges.Count(VisibleBadge))) : CardBadgeLayout.DefaultExtraHeight;
    private static bool VisibleBadge(BadgeVm b) => b.ShowIcon;
    private Rectangle Expanded(Rectangle r) => new(r.X, r.Y, r.Width, r.Height + ExtraHeight);

    public int HoverIndex = -1;
    public int PercentIndex = -1;
    public bool UseSpecHover;

    /// <summary>当前要渲染的 6 张卡；null = 空态。</summary>
    public CardVm[]? Items;

    public int Hovered(int i) => UseSpecHover ? (TjLayout.Cards[i].Hover ? i : -1) : HoverIndex;

    internal static string Readout(string? text, bool showPercent)
    {
        if (text is null) return "";
        int slash = showPercent ? text.IndexOf('/') : -1;
        if (slash < 0 || !int.TryParse(text.AsSpan(0, slash), out int current) || current < 0
            || !int.TryParse(text.AsSpan(slash + 1), out int max) || max <= 0)
            return text;
        double percent = 100.0 * current / max;
        if (percent is > 0 and < 1) return "<1%";
        if (percent is > 99 and < 100) return ">99%";
        return Math.Round(percent, MidpointRounding.AwayFromZero) + "%";
    }

    /// <summary>6 张卡的矩形：默认取主窗布局；本阵点兵浮窗会换成 2×3 网格。</summary>
    public Rectangle[] Rects { get; set; } =
        TjLayout.Cards.Select(c => c.Rect.R).ToArray();

    public int HitTest(Point p)
    {
        for (int i = 0; i < Rects.Length; i++)
            if (Expanded(Rects[i]).Contains(p)) return i;
        return -1;
    }

    /// <summary>悬停在某个标记图标上时返回它的全名；没有就 null。</summary>
    public string? BadgeTipAt(Point p)
    {
        foreach (var (rect, tip) in _badgeHits)
            if (rect.Contains(p)) return tip;
        return null;
    }

    /// <summary>装备详情的命中（名字 + 暴击/命中/闪避/抗暴…）。</summary>
    public string? EquipTipAt(Point p)
    {
        foreach (var (rect, tip) in _equipHits)
            if (rect.Contains(p)) return tip;
        return null;
    }

    /// <summary>血脉图标的命中（悬停看全名）。</summary>
    public string? TalentTipAt(Point p)
    {
        foreach (var (rect, tip) in _talentHits)
            if (rect.Contains(p)) return tip;
        return null;
    }

    /// <summary>任意卡面悬停：标记 → 装备 → 血脉（互不重叠，顺序只决定优先级）。</summary>
    public string? SkillTipAt(Point p)
    {
        foreach (var (rect, tip) in _skillHits)
            if (rect.Contains(p)) return tip;
        return null;
    }

    public string? TipAt(Point p) => BadgeTipAt(p) ?? EquipTipAt(p) ?? TalentTipAt(p) ?? SkillTipAt(p);

    /// <summary>每次重画前清空命中表（浮窗直接调 PaintCardAt，不走 Paint）。</summary>
    public void BeginPaint()
    {
        _badgeHits.Clear();
        _equipHits.Clear();
        _talentHits.Clear();
        _skillHits.Clear();
    }

    public void Paint(Graphics g, Rectangle clip)
    {
        BeginPaint();
        for (int i = 0; i < Rects.Length; i++)
        {
            if (!Expanded(Rects[i]).IntersectsWith(clip)) continue;
            PaintCard(g, i);
        }
    }

    /// <summary>按当前 Graphics 变换画单张卡（浮窗 2×3 用；文字走 GDI+ 才认变换）。</summary>
    public void PaintCardAt(Graphics g, int index) => PaintCard(g, index);

    private void PaintCard(Graphics g, int index)
    {
        // 阵亡不再压暗整张卡（2026-10-31 用户要求）：血量显示 0 / 精力条 0% 就够了，卡面照常看得清。
        PaintCardBody(g, index);
    }

    private void PaintCardBody(Graphics g, int index)
    {
        var layout = TjLayout.Cards[index];   // 卡内子格位仍用原始布局
        var r = Expanded(layout.Rect.R);
        bool hover = Hovered(index) == index;
        var vm = Items is not null && index < Items.Length ? Items[index] : null;
        vm ??= CardVm.Empty;
        var fill = hover ? TjTheme.CardHover : TjTheme.Card;
        var border = hover ? TjTheme.CardHoverBorder : TjTheme.CardBorder;
        if (vm.Highlight)
        {
            // 当前登场色独立于鼠标悬停，选色后移开鼠标或换宠仍按Highlight跟随。
            fill = TjTheme.CardActive;
            border = TjTheme.Dark ? Color.FromArgb(0x9B, 0x86, 0x4E) : Color.FromArgb(0xD4, 0xB4, 0x6A);
            if (FrostUi)
            {
                border = WinterSkin.Gold;
            }
        }

        if (LiquidGlassTheme.Active)
        {
            fill = vm.Highlight ? TjTheme.CardActive : hover ? LiquidGlassTheme.Selected : LiquidGlassTheme.Card;
            border = vm.Highlight ? LiquidGlassTheme.Accent : LiquidGlassTheme.Edge;
        }
        // 卡片状态仍取原vm，凝光只换真实卡面与边框。
        var outer = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
        if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(g, outer, vm.Highlight ? fill : TjTheme.AF(fill), TjTheme.CardRadius);
        else TjTheme.RoundFill(g, fill, outer, TjTheme.CardRadius, applyTheme: !vm.Highlight);
        if (!LiquidGlassTheme.Active && !vm.Highlight)
            WinterSkin.PaintMotif(g, new Rectangle(r.X + 3, r.Y + 3, r.Width - 7, 23));
        if (!LiquidGlassTheme.Active && !FrostUi)
            TjTheme.RoundEdge(g, Color.White, Rectangle.Inflate(outer, -1, -1), TjTheme.CardRadius - 1);
        TjTheme.RoundEdge(g, border, outer, TjTheme.CardRadius);


        bool showPercent = PercentIndex == index && !vm.Placeholder;

        var nTitle = TjTheme.Nudge["cardTitle"];
        var titleRect = layout.TitleRect.R;
        if (vm.TitleTip.Length > 0) _badgeHits.Add((titleRect, vm.TitleTip));
        if (vm.Milk)
        {
            var (prefix, name) = CardTitle.SplitGender(vm.Title);
            TjTheme.TextPair(g, prefix, name, titleRect, Color.Black,
                TjTheme.MilkName, true, nTitle.X, nTitle.Y);
        }
        else
        {
            TjTheme.Text(g, vm.Title, titleRect, Color.Black, true, nTitle.X, nTitle.Y);
        }

        var nSkill = TjTheme.Nudge["skill"];
        var nPp = TjTheme.Nudge["pp"];
        var convertInk = TjTheme.Dark || FrostUi
            ? Color.FromArgb(0xDB, 0x9D, 0xFF) : Color.FromArgb(0x73, 0x1F, 0xA5);
        for (int j = 0; j < 4 && j < layout.Skills.Length; j++)
        {
            var slot = layout.Skills[j];
            var skillRect = CardBadgeLayout.SkillRow(layout.Rect.R, slot.Rect.R, j);
            var ppRect = CardBadgeLayout.SkillRow(layout.Rect.R, slot.PpRect.R, j);
            // 去掉技能名左缘的类型细条，只靠技能名颜色区分；完整类型/威力在悬停提示里
            if (!string.IsNullOrEmpty(vm.Skill[j]))
            {
                if (!string.IsNullOrEmpty(vm.SkillTip[j]))
                    _skillHits.Add((skillRect, vm.SkillTip[j]));
            }
            var skillInk = vm.SkillHardControl[j] ? (FrostUi ? Color.FromArgb(0xFF, 0x90, 0x89) : TjTheme.HardControl)
                : vm.SkillIsPower[j] ? Color.FromArgb(0x8A, 0x2B, 0x12)
                : Color.FromArgb(0x1E, 0x4F, 0x8A);
            int blind = vm.SkillBlindSlot(j, out var blindKind);
            if (blind != 0)
                SkillBlindPaint.Draw(g, vm.Skill[j] ?? "", blind, skillRect,
                    skillInk, nSkill.X, nSkill.Y, kind: blindKind);
            else TjTheme.Text(g, vm.Skill[j] ?? "", skillRect, skillInk, false, nSkill.X, nSkill.Y);
            var ppColor = vm.HighlightConversionPp ? convertInk
                : vm.PpRed[j] ? TjTheme.PpLow : Color.Black;
            TjTheme.Text(g, Readout(vm.Pp[j], showPercent), ppRect, ppColor, true, nPp.X, nPp.Y, bold: vm.HighlightConversionPp);
        }

        var b = layout.BarRect.R;
        // 精力条：2px 圆角
        TjTheme.RoundFill(g, TjTheme.BarTrack, b, 2);
        int cw = (int)Math.Round(b.Width * Math.Clamp(vm.Pct, 0, 100) / 100.0);
        if (cw > 0)
        {
            if (LiquidGlassTheme.Active)
                LiquidGlassTheme.SemanticPill(g, new Rectangle(b.X, b.Y, Math.Max(cw, 5), b.Height), TjTheme.BarA);
            else
            {
            Color barStart = FrostUi ? Color.FromArgb(0x27, 0x5A, 0x62) : TjTheme.BarA;
            Color barEnd = FrostUi ? Color.FromArgb(0x36, 0x6D, 0x73) : TjTheme.BarB;
            using var lg = new LinearGradientBrush(new Rectangle(b.X, b.Y, b.Width, 1), barStart, barEnd, LinearGradientMode.Horizontal);
            var oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var barPath = TjTheme.Rounded(new Rectangle(b.X, b.Y, Math.Max(cw, 5), b.Height), 2))
                g.FillPath(lg, barPath);
            g.SmoothingMode = oldSm;
            }
        }
        TjTheme.RoundEdge(g, TjTheme.BarBorder, b, 2);
        // 血量条只留百分比文字：心形血量图标（玩家说的"心跳"）已去掉，计数助手/本阵点兵共用这一处
        var nBar = TjTheme.Nudge["bar"];
        TjTheme.Text(g, vm.Pct + "%", new Rectangle(b.X + 2, b.Y, b.Width - 2, b.Height),
            Color.Black, true, nBar.X, nBar.Y);

        var h = layout.HpRect.R;
        if (LiquidGlassTheme.Active) LiquidGlassTheme.SemanticPill(g, h, Color.FromArgb(0x17, 0x69, 0xAA));
        else TjTheme.RoundFill(g, FrostUi ? Color.FromArgb(0x26, 0x51, 0x5F) : TjTheme.Hp, h, 2);
        var nHp = TjTheme.Nudge["hp"];
        TjTheme.TextFit(g, vm.CorpseDrainText ?? Readout(vm.Hp, showPercent), h, Color.White, true, nHp.X, nHp.Y);

        var portraitFrame = Rectangle.Inflate(layout.Icon.Rect.R, -2, -2);
        if (vm.Icon is { } portraitFile && Load(portraitFile) is { } bmp)
            AvatarPaint.Draw(g, portraitFrame, portraitFile, bmp, vm.Died);
        if (vm.Icon is not null || vm.Placeholder)
        {
            var ink = TjTheme.AL(LiquidGlassTheme.Active ? LiquidGlassTheme.Edge : Color.Black);
            TjTheme.SlotBorder(g, portraitFrame, ink, vm.Placeholder ? 18 : 0);
        }

        // 控制与掉血异常固定在头像左上角，溢出时在第二格查看其余异常。
        var portrait = Rectangle.Inflate(layout.Icon.Rect.R, -4, -4);
        if (vm.AvatarStatus.Count > 0)
        {
            int shown = vm.AvatarStatus.Count <= 2 ? vm.AvatarStatus.Count : 1;
            for (int k = 0; k < shown; k++)
            {
                var slot = new Rectangle(portrait.X + k * 19, portrait.Y, 18, 18);
                var badge = vm.AvatarStatus[k];
                BadgePaint.Draw(g, slot, badge, badge.Icon is { } file ? Load(file) : null);
                _badgeHits.Add((slot, BadgePaint.TipOf(badge)));
            }
            if (vm.AvatarStatus.Count > shown)
            {
                var slot = new Rectangle(portrait.X + 19, portrait.Y, 18, 18);
                BadgePaint.DrawOverflow(g, slot, vm.AvatarStatus.Count - shown);
                _badgeHits.Add((slot, string.Join("\n", vm.AvatarStatus.Skip(shown).Select(b => b.Tip))));
            }
        }

        var portraitMark = vm.PortraitMark is { ShowIcon: true } ? vm.PortraitMark : null;
        var talentMark = vm.TalentMark is { ShowIcon: true } ? vm.TalentMark : null;
        if (portraitMark is { } mark)
        {
            int size = talentMark is null ? 16 : 10;
            var slot = new Rectangle(portrait.X, portrait.Bottom - size - 1, size, size);
            BadgePaint.Draw(g, slot, mark, mark.Icon is { } file ? Load(file) : null);
            _badgeHits.Add((slot, BadgePaint.TipOf(mark)));
        }
        if (talentMark is { } visibleTalentMark)
        {
            int size = portraitMark is null ? 16 : 10;
            int offset = vm.HasTalentAnchor ? 19 : 1;
            var slot = new Rectangle(portrait.Right - offset - size, portrait.Bottom - size - 1, size, size);
            BadgePaint.Draw(g, slot, visibleTalentMark, visibleTalentMark.Icon is { } file ? Load(file) : null);
            _badgeHits.Add((slot, BadgePaint.TipOf(visibleTalentMark)));
        }

        // 血脉图标和层数贴齐头像外框的右下角，不再以更小的内缩区域定位。
        if (vm.HasTalentAnchor)
        {
            bool qiwuAnchor = vm.SpeciesId == FlightDanceMechanics.Insect && vm.TalentId == 0;
            var image = vm.TalentIcon ?? (vm.TalentResourceIcon is { } path ? Load(path) : null);
            int size = image is null && vm.TalentResourceIcon is null && !qiwuAnchor ? 16 : 18;
            var c = new Rectangle(portraitFrame.Right - size, portraitFrame.Bottom - size, size, size);
            if (image is not null)
                TjTheme.Fill(g, Color.FromArgb(0x33, 0x33, 0x33), c);
            if (vm.TalentResourceIcon is not null && vm.TalentMark is { } resource)
                BadgePaint.Draw(g, c, resource with { HoverOnly = false }, image);
            else if (image is not null)
            {
                if (vm.TalentInactive)
                {
                    using var attributes = new ImageAttributes();
                    attributes.SetColorMatrix(InactiveTalentMatrix);
                    ImagePaint.Draw(g, image, c, attributes);
                }
                else ImagePaint.Draw(g, image, c);
            }
            else if (qiwuAnchor)
            {
                DrawQiwuResource(g, c);
            }
            else
            {
                TjTheme.Fill(g, vm.TalentInactive ? Color.FromArgb(0x78, 0x7E, 0x84) : TalentBadge, c);
                TjTheme.Text(g, vm.TalentChar.Length > 0 ? vm.TalentChar : "印", c, Color.White, true, 0, 0);
            }
            if (vm.TalentCount.Length > 0) BadgePaint.DrawCount(g, c, vm.TalentCount, Color.White);
            var talentTip = vm.TalentHoverText;
            if (qiwuAnchor) talentTip = "虹霞翼虫 · 起舞（技能自身标记）\n" + talentTip;
            if (talentTip.Length > 0) _talentHits.Add((c, talentTip));
        }
        for (int j = 0; j < 3 && j < layout.Equips.Length; j++)
        {
            var er = CardBadgeLayout.EquipmentSlot(r, layout.Equips[j].Rect.R, j);
            if (vm.Equips[j] is { } ef)
            {
                if (LiquidGlassTheme.Active)
                    LiquidGlassTheme.Material(g, Rectangle.Inflate(er, 1, 1), LiquidGlassTheme.Panel, 4);
                else TjTheme.Fill(g, EquipInner, Rectangle.Inflate(er, 1, 1));
                DrawImage(g, er, ef);
                if (!LiquidGlassTheme.Active)
                    TjTheme.SlotBorder(g, Rectangle.Inflate(er, 1, 1), TjTheme.AF(EquipEdge));
            }
            else if (vm.Placeholder)
            {
                // 占位卡的空装备格：灰色细框
                TjTheme.SlotBorder(g, er, TjTheme.AF(Color.FromArgb(0xA0, 0xA0, 0xA0)));
            }
            // 图标还没下下来也挂悬停：属性文本不依赖图片
            var etip = j < vm.EquipTips.Length ? vm.EquipTips[j] : null;
            if (!string.IsNullOrEmpty(etip)) _equipHits.Add((er, etip));
        }

        // 计数助手与本阵点兵共用：黄底配柔和细框，避免粗框抢走技能 / PP 的注意力。
        if (vm.Highlight)
        {
            TjTheme.RoundEdge(g, border,
                new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), TjTheme.CardRadius, 2);
        }

        // 按可见数量展开到一至三排；溢出保留完整提示。
        var items = vm.Badges.Where(VisibleBadge).OrderBy(b=>b.Priority).ToList();
        int directCount = CardBadgeLayout.DirectCount(items.Count);
        for (int i = 0; i < directCount; i++)
        {
            var slot = CardBadgeLayout.Slot(r, i, items.Count);
            var badge = items[i];
            BadgePaint.Draw(g, slot, badge, badge.Icon is { } f ? Load(f) : null);
            var tip = BadgePaint.TipOf(badge);
            if (tip.Length > 0) _badgeHits.Add((slot, tip));
        }
        int hiddenCount = CardBadgeLayout.HiddenCount(items.Count);
        if (hiddenCount > 0)
        {
            var slot = CardBadgeLayout.Slot(r, directCount, items.Count);
            BadgePaint.DrawOverflow(g, slot, hiddenCount);
            var hidden = items.Skip(directCount).Select(badge =>
            {
                string name = BadgePaint.TipOf(badge).Split('\n')[0].TrimEnd('\r');
                return string.IsNullOrEmpty(badge.Count) ? name : $"{name}  [{badge.Count}]";
            });
            _badgeHits.Add((slot, $"其余 {hiddenCount} 个标记：\n" + string.Join("\n", hidden)));
        }
    }


    private static readonly Color TalentBadge = Color.FromArgb(0x7A, 0x3F, 0x8F);
    private static readonly Color EquipEdge = Color.FromArgb(0x7F, 0x40, 0x00);
    private static readonly Color EquipInner = Color.FromArgb(0xFF, 0xC0, 0x7F);

    // 技能资源使用独立蝶翼符号，不把不存在的血脉伪装成已携带/已觉醒。
    private static void DrawQiwuResource(Graphics graphics, Rectangle box)
    {
        var saved = graphics.Save();
        try
        {
            graphics.TranslateTransform(box.X, box.Y);
            graphics.ScaleTransform(box.Width / 24f, box.Height / 24f);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var background = new SolidBrush(Color.FromArgb(39, 59, 85));
            using var left = new SolidBrush(Color.FromArgb(88, 215, 225));
            using var right = new SolidBrush(Color.FromArgb(224, 128, 239));
            using var edge = new Pen(Color.FromArgb(255, 220, 129), 1.2f);
            graphics.FillEllipse(background, 0, 0, 24, 24);
            graphics.FillEllipse(left, 2, 3, 9, 12); graphics.FillEllipse(left, 5, 12, 6, 8);
            graphics.FillEllipse(right, 13, 3, 9, 12); graphics.FillEllipse(right, 13, 12, 6, 8);
            graphics.DrawLine(edge, 12, 7, 12, 20);
            graphics.DrawLine(edge, 12, 8, 8, 3); graphics.DrawLine(edge, 12, 8, 16, 3);
            graphics.DrawEllipse(edge, 0.75f, 0.75f, 22.5f, 22.5f);
        }
        finally { graphics.Restore(saved); }
    }

    private static void DrawImage(Graphics g, Rectangle rect, string file)
    {
        var bmp = Load(file);
        if (bmp is null) return;
        // 源图 68x68 / 60x60，目标 48x43 / 24x24：缩小用高质量插值，否则满屏马赛克
        ImagePaint.Draw(g, bmp, rect);   // 按实际屏幕像素选插值：100% 同旧行为，高 DPI 用高质量双三次
    }

    private static Image? Load(string file)
    {
        if (MarkIconImages.TryLoad(file, out var mark)) return mark;
        if (ImageCache.TryGetValue(file, out var cached)) return cached;
        Image? im = null;
        try
        {
            var p = Path.Combine(AppContext.BaseDirectory, file.Replace('/', Path.DirectorySeparatorChar));
            using var input = File.OpenRead(p);
            using var decoded = Image.FromStream(input);
            im = new Bitmap(decoded);
        }
        catch { }
        if (im is not null) ImageCache[file] = im;
        return im;
    }
}
