using System.Text;
using System.Text.RegularExpressions;

namespace Tianji.Core.Combat;

internal enum EntryAction { Unknown, Active, Passive }

[Flags]
internal enum BattleReportContent
{
    None = 0, Guard = 1, Count = 2, Implicit = 4, SkillBlind = 8, Status = 16, Delay = 32, Defeat = 64,
    All = Guard | Count | Implicit | SkillBlind | Status | Delay | Defeat,
}

/// <summary>
/// 战斗播报根据回合、出招及状态变化生成消息。
///
/// 展示层只接受采集层事件和状态快照。基础文案由回放逐行验证，扩展文案另有单测。
/// </summary>
public sealed partial class BattleBroadcast
{
    private const int MaxLines = 400;
    internal const int MaxDisplayLines = MaxLines * 2;
    private static readonly Regex StatusListRx = new(
        @"(?:陷入|携带|(?<=”))[\[【](?<names>[^\[\]【】\r\n]+)[\]】](?=状态(?:生效。)?$|异常，请留意）|[；）])"
        + @"|（携带(?<names>[\p{L}、]+)异常）$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BlindCountRx = new(
        @"^(?:\[Round-[0-9]+\] )?\[抓瞎\] .+[\[【][^\]】]+[\]】]剩余(?<number>[0-9]+)(?:次|回合)(?:，限制结束)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly List<string> _lines = new();
    private readonly List<int> _lineRounds = new();
    private readonly List<LineFormat> _lineFormats = new();
    private readonly List<(int Round, string Text)> _exportHistory = new();
    private readonly object _gate = new();
    private bool _exportFinished;

    internal sealed record ExportSnapshot((int Round, string Text)[] Rows, bool Finished);

    private readonly record struct TextRange(int Start, int Length);
    private readonly record struct LineFormat(BattleReportContent Section, TextRange Count, TextRange StatusSuffix,
        int PrefixLength)
    {
        internal string Apply(string line, BattleReportContent visible)
        {
            if ((visible & Section) != Section)
                return "";
            if (StatusSuffix.Length > 0 && (visible & BattleReportContent.Status) == 0)
                line = line.Remove(PrefixLength + StatusSuffix.Start, StatusSuffix.Length);
            if (Section == BattleReportContent.None && Count.Length > 0 && (visible & BattleReportContent.Count) == 0)
                line = line.Remove(PrefixLength + Count.Start, Count.Length);
            return line;
        }
    }

    /// <summary>原始事件文案（最多 <see cref="MaxLines"/> 行）。界面用 Read 获取按回合标注的播报。</summary>
    public IReadOnlyList<string> Lines => _lines;
    public string Rival { get; private set; } = "";
    public uint RivalId { get; private set; }
    public int Round { get; private set; }

    private int _total;          // 累计追加过的行数（单调递增，Clear 也不回退）
    private long _evicted;       // 因为超过 MaxLines 被丢掉的老行数

    /// <summary>
    /// 累计行数（单调递增）。展示层拿它当"读到第几行了"的位置。
    /// 以前展示层用 <c>Lines.Count</c> 当位置：行数到 400 封顶后 <c>Count</c> 不再增长，
    /// 播报就**永远停更**（症状：打到中后期播报缺行/不动）。
    /// </summary>
    public int Revision { get { lock (_gate) return _total; } }

    /// <summary>换局代号：<see cref="Clear"/> 时 +1，展示层看到变化就整块重画。</summary>
    public int Generation { get; private set; }

    /// <summary>被丢掉的老行数（诊断：非 0 说明这一局播报超过 400 行了）。</summary>
    public long Evicted { get { lock (_gate) return _evicted; } }

    /// <summary>当前缓冲区行数（加锁读；快照捕获用它记播报位置）。</summary>
    public int LineCount { get { lock (_gate) return _lines.Count; } }

    private uint _actionRound;
    private bool _firstAction = true;

    // 结算保留技能位和触发位置，用于排列播报行。先后手在实际动作到达时确定。
    private readonly record struct OrderSlot(bool Mine, bool Active = false, bool Show = true,
        SettlementSource? Skill = null, int SkillSlot = -1, bool AtEvent = false, bool AtDefeat = false,
        byte ItemIndex = 0, bool AfterCasterAction = false);
    private readonly HashSet<(int Round, bool Mine)> _activeOrderRows = new();
    // 非主动行（连段/结算等）也算这侧本回合有动作，用于「本回合未行动」判定（2026-11-29）。
    private readonly HashSet<(int Round, bool Mine)> _fallbackOrderRows = new();
    private readonly Dictionary<int, (int Round, OrderSlot Slot)> _orderRows = new();
    // 异常在本回合的行动确认后才写入。保留原行号供冻结快照使用，只在展示时移到施加方动作之后。
    private readonly Dictionary<int, (int Anchor, bool After)> _statusPlacement = new();

    private void RegisterOrder(int position, int round, OrderSlot slot)
    {
        _orderRows.Add(position, (round, slot));
        if (slot.Active) _activeOrderRows.Add((round, slot.Mine));
        else _fallbackOrderRows.Add((round, slot.Mine));
    }

    private string TakeActionOrder()
    {
        string order = _firstAction ? "先手" : "后手";
        _firstAction = false;
        return order;
    }

    /// <summary>有新行（socket 线程触发，UI 要 marshal；只做"来看一眼"，不要在这里重画）。</summary>
    public event Action? Changed;

    /// <summary>截图/预览用：直接追加一行。</summary>
    public void Append(string line) => Add(line);

    /// <summary>增量读游标：展示层各自持一个，互不影响。</summary>
    public sealed class BroadcastCursor
    {
        /// <summary>上次读到的代号；-1 = 还没读过（第一次会整块重画）。</summary>
        public int Generation = -1;
        /// <summary>上次读到的累计位置（= <see cref="Revision"/> 的快照）。</summary>
        public int Position;
        /// <summary>这次读到的内容与控件里已有的不一致（换局 / 老行被挤掉），调用方要清空控件。</summary>
        public bool Reset;
        internal int RetainedStart;
    }

    /// <summary>
    /// 把"游标之后新增的行"填进 <paramref name="into"/>（先清空）。
    /// 返回 true = 有变化（有新增行，或需要整块重画）。换局/超 400 行被挤掉时会置 <see cref="BroadcastCursor.Reset"/>，
    /// 调用方清空控件后照常追加 <paramref name="into"/> 即可，不会出现"整段播报消失"。
    /// </summary>
    public bool Read(BroadcastCursor cursor, List<string> into) => Read(cursor, into, null);

    /// <summary>整局导出使用本局的逐行记录，界面仍只增量读取尾部。</summary>
    internal ExportSnapshot? CaptureExport(int? expectedGeneration = null)
    {
        lock (_gate)
        {
            if (expectedGeneration is int generation && generation != Generation) return null;
            var rows = new (int Round, string Text)[_exportHistory.Count + _lines.Count];
            _exportHistory.CopyTo(rows);
            for (int i = 0; i < _lines.Count; i++)
                rows[_exportHistory.Count + i] = (_lineRounds[i], _lines[i]);
            int first = _total - rows.Length;
            return new(DisplayRows(first, _total).Select(position => rows[position - first - 1]).ToArray(), _exportFinished);
        }
    }

    internal bool Read(BroadcastCursor cursor, List<string> into, List<int>? rounds,
        (int Generation, int Revision)? through = null, bool boundedDisplay = false,
        BattleReportContent visible = BattleReportContent.All)
    {
        if (cursor is null) return false;
        into.Clear();
        rounds?.Clear();
        lock (_gate)
        {
            int first = _total - _lines.Count;
            if (through is { } limit && (limit.Generation != Generation || limit.Revision < first)) return false;
            int end = Math.Min(_total, through?.Revision ?? _total);
            cursor.Reset = false;
            if (cursor.Generation != Generation)
            {
                cursor.Generation = Generation;
                cursor.Position = 0;
                cursor.Reset = true;
            }

            if (cursor.Position < first) { cursor.Position = first; cursor.Reset = true; }
            if (cursor.Position > _total) { cursor.Position = _total; cursor.Reset = true; }
            if (cursor.Position > end) return false;

            if (cursor.Position > first && cursor.Position < end && RoundAt(cursor.Position) == RoundAt(cursor.Position + 1))
            {
                // 已显示的回合后来补到了技能、换宠或异常。本轮旧画面仍只用当时收到的行。
                int start = Math.Max(first, BeforeRound(cursor.Position));
                var prior = DisplayRows(start, cursor.Position);
                if (!prior.SequenceEqual(DisplayRows(start, end).Take(cursor.Position - start)))
                {
                    cursor.Position = first;
                    cursor.Reset = true;
                }
            }

            // UI及时增量读取时也会无限追加；越过显示预算后一次回收至源的400行。
            // 保留两个源窗口作缓冲，避免满400后每追加一行都重排整个RichEdit。
            if (boundedDisplay && (long)end - cursor.RetainedStart > MaxDisplayLines)
            {
                cursor.Position = first;
                cursor.Reset = true;
            }
            if (cursor.Reset) cursor.RetainedStart = cursor.Position;

            foreach (int position in DisplayRows(cursor.Position, end))
            {
                int i = position - first - 1;
                // 保留每个源行的游标位置，隐藏行在正文中占零字符。
                var format = _lineFormats[i];
                into.Add(visible == BattleReportContent.All ? _lines[i] : format.Apply(_lines[i], visible));
                rounds?.Add(_lineRounds[i]);
            }
            cursor.Position = end;
            return into.Count > 0 || cursor.Reset;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _lines.Clear();
            _lineRounds.Clear();
            _lineFormats.Clear();
            _exportHistory.Clear();
            _activeOrderRows.Clear();
            _fallbackOrderRows.Clear();
            _orderRows.Clear();
            _statusPlacement.Clear();
            _exportFinished = false;
            Generation++;          // 换局：读数整块重来；_total 不回退，游标靠代号对齐
        }
        Rival = "";
        RivalId = 0;
        Round = 0;
        _actionRound = 0;
        _firstAction = true;
        _seenLock.Clear();
        _cynthiaLockSource.Clear();
        _holyLockActions.Clear();
        _segments.Clear();
        _implicitCounts.Clear();
        _roundCombos.Clear();
        _shownCombos.Clear();
        _shownSharedSettlements.Clear();
        _pendingReportRows.Clear();
        _partialReport = false;
        _implicitMissLines.Clear();
        _timedEffects.Reset();
        _cutoff = null;
        _cutoffRound = 0;
        _roundInaction = null;
        _statusAppliers.Clear();
        _reportedSkills.Clear();
        _reportedUnknownTimedSkills.Clear();
        _reportedTriggers.Clear();
        _reportedParallelEffects.Clear();
        _reportedSealSettlements.Clear();
        _reportedSeaGuards.Clear();
        _reportedEffectExpiries.Clear();
        _renderedEntries.Clear();
        _reportedItems.Clear();
        _guardBefore.Clear(); _guardBeforeRound = 0;
        _actors.Clear();
        _decisionRound = null;
        _pendingGuardRound = _flushedGuardRound = null;
        _lastRenderedCaster = null;
        _pendingGuardLines.Clear();
        _pendingGuardReadout = null;
        _guardReadoutRound = _guardDeliveredRound = null;
        _guardDeliveredKey = null;
        _guardSawSymbol = false;
        _guardRound = 0;
        Changed?.Invoke();
    }

    private readonly Dictionary<(bool, int), byte> _seenLock = new();
    // 生息对已采撷目标的锁强持续到任一方离场，后续动作的零掩码不重新开启播报。
    private readonly Dictionary<(bool Mine, int Index), int> _cynthiaLockSource = new();

    private void LeaveCynthiaLock(bool mine, int oldIndex)
    {
        if (_cynthiaLockSource.Count == 0) return;
        foreach (var (target, source) in _cynthiaLockSource.ToArray())
            if ((mine == target.Mine ? target.Index : source) == oldIndex)
            {
                _cynthiaLockSource.Remove(target);
                _seenLock.Remove(target);
            }
    }
    private readonly HashSet<(uint Round,uint Uin,byte Index)> _holyLockActions = new();
    private readonly Dictionary<(uint Uin, byte Index, uint Skill), (uint Round, int Number)> _segments = new();
    private readonly Dictionary<(uint Uin, byte Index, uint Skill), (uint Round, int Number, bool Miss)> _implicitCounts = new();
    private readonly record struct SettlementSource(uint Owner, byte Index, uint Skill);
    private readonly HashSet<(uint Round, SettlementSource Source)> _roundCombos = new();
    private readonly HashSet<(uint Round, SettlementSource Source)> _shownCombos = new();
    private readonly HashSet<(uint Round, SettlementSource Source, string Text)> _shownSharedSettlements = new();
    private static bool CanHaveCombo(uint skill) => ContinuationKnowledge.BySkill.ContainsKey(skill)
        || (MultiTurnBroadcastKnowledge.Kinds(skill) & MultiTurnKinds.Continuous) != 0;
    private readonly Queue<(uint Round, SettlementSource? Source, Action<bool> Write)> _pendingReportRows = new();
    private bool _partialReport;

    internal void FinishPartialReport(BattleState? completedState = null, CombatCatalog? cat = null)
    {
        _partialReport = false;
        FlushConfirmedRows();
        if (completedState is not null)
            foreach (var notice in _timedEffects.FinishTargetActionNotices())
                RenderContinuationEffect(notice, completedState, cat);
        FlushItemSettlements();
    }

    private void FlushConfirmedRows()
    {
        while (_pendingReportRows.TryPeek(out var row))
        {
            bool covered = row.Source is { } combo && _roundCombos.Contains((row.Round, combo));
            if (!covered && row.Source is { } source && _partialReport &&
                (CanHaveCombo(source.Skill) || !_timedEffects.HasPrimarySkill(row.Round, source.Owner, source.Index)))
                break;
            _pendingReportRows.Dequeue();
            row.Write(covered || row.Source is { } skill && _timedEffects.IsPrimarySkill(row.Round, skill.Owner, skill.Index, skill.Skill));
        }
    }
    // 记下哪些隐式结算行是被闪避的：下一轮来源读数仍从 1 起算时，接在这些已播编号之后。
    private readonly HashSet<(uint Uin, byte Index, uint Skill, uint Round)> _implicitMissLines = new();
    private readonly TimedEffectBroadcastTracker _timedEffects = new();
    private ContinuationCutoff? _cutoff;
    private uint _cutoffRound;
    internal FightResult ContinuationFrame(CombatModel model, FightResult frame)
    {
        if (frame.Round != _cutoffRound) FinishPartialReport();
        var cutoff = ContinuationCutoff.Read(model.State, frame, model);
        if (_cutoff?.Interrupted == true)
        {
            if (_cutoffRound == frame.Round) cutoff.AfterPreviousKnockout();
            // 仅将恰好错过本轮的来源接到下一自然轮。已结算的来源保持原位置。
            else if (frame.Round == _cutoffRound + 1)
                foreach (var (key, previous) in _segments.ToArray())
                    if (previous.Round + 1 == _cutoffRound) _segments[key] = (_cutoffRound, previous.Number);
        }
        _cutoff = cutoff;
        _cutoffRound = frame.Round;
        frame.ReportCutoff = cutoff;
        var view = cutoff.ForContinuations(frame);
        view.ReportCutoff = cutoff;
        return view;
    }
    internal void ObserveTimedEffects(FightResult frame, CombatModel model, CombatCatalog? cat,
        Func<AttackResInfo,bool>? priorContinuation = null, Func<AttackResInfo,int?>? flameLayersAt = null,
        IReadOnlySet<uint>? interruptedGuardOwners = null, Func<AttackResInfo, bool>? a101Primary = null,
        GuardFormulaObserver? guardFormula = null, ControlledContinuationEvidence? control = null) =>
        _timedEffects.Observe(frame, model, cat, priorContinuation, flameLayersAt, interruptedGuardOwners, a101Primary, guardFormula, control);
    internal (int Percent, uint Start)? FlameReductionAt(AttackResInfo action) => _timedEffects.FlameReductionAt(action);
    internal bool IsTimedContinuation(uint round, int order, AttackResInfo action) =>
        _timedEffects.IsConfirmedContinuation(round, order, action)
        || _timedEffects.IsContinuationHead(round, order, action) && _guardBeforeRound == round
            && _guardBefore.TryGetValue((action.OffenseId, action.OffenseIndex, action.SkillId), out var guard)
            && guard.Active && guard.StartedAtRound > 0 && guard.StartedAtRound < round
            && TimedEffectBroadcastPolicy.HasConfirmedGuardWindow(guard);
    internal bool IsTimedStart(uint round, int order, AttackResInfo action) => _timedEffects.IsConfirmedStart(round, order, action);
    internal int? TimedCarryPhase(SkillCastEvent cast, BattleState state, out bool suppressed) =>
        _timedEffects.CarryPhase(cast, state, out suppressed);
    internal IEnumerable<ContinuationEffectNotice> TimedEffectNotices(uint round) => _timedEffects.EffectNotices(round);
    internal void ConfirmCoercionSeals(FightResult round) => _timedEffects.ConfirmCoercionSeals(round);
    internal ContinuationEffectNotice[] OrderNoticesForDisplay(FightResult frame, ContinuationEffectNotice[] notices) =>
        _timedEffects.OrderNoticesForDisplay(frame, notices);
    internal void ConfirmReportActions(FightResult frame, BattleState state, IEnumerable<SkillCastEvent> casts, bool partial,
        ContinuationMechanics? continuations = null)
    {
        _timedEffects.CompleteInductions(frame, state, casts, continuations);
        _partialReport = partial;
        _roundCombos.RemoveWhere(row => row.Round < frame.Round);
        _shownCombos.RemoveWhere(row => row.Round < frame.Round);
        _shownSharedSettlements.RemoveWhere(row => row.Round < frame.Round);
        if (!ShowExtras || !ShowHits) return;
        foreach (var cast in casts)
        {
            // 只用已确认的实收续段。单有减疗或防控窗口不能推测本回合发动了连段。
            if (!CanHaveCombo(cast.SkillId) || !AllowsCast(cast)) continue;
            // 0 表示主动、已屏蔽或重开；重开状态只由实际渲染入口消费一次。
            if (_timedEffects.CarryPhase(cast, state, out _) == 0) continue;
            var display = DisplayCast(_timedEffects.WithReadout(cast, state));
            if (display is { ImplicitContinuation: true, ImplicitPhase: > 1, ContinuationPhaseUnknown: false,
                    IsImplicitExpiry: false, SuppressContinuationCast: false }
                && TimedEffectBroadcastPolicy.KindOf(display) == BroadcastContinuationKind.ContinuousSkill)
                _roundCombos.Add((cast.Round, new(cast.CasterUin, cast.CasterIndex, cast.SkillId)));
        }
    }

    internal void ConfirmComboNotices(IEnumerable<ContinuationEffectNotice> notices)
    {
        foreach (var notice in notices)
            if (!notice.OnDeath && notice.Kind == BroadcastContinuationKind.ContinuousSkill && notice.Phase > 1)
                _roundCombos.Add((notice.Round, new(notice.OwnerUin, notice.SourceIndex, notice.SkillId)));
        FlushConfirmedRows();
    }

    internal bool AllowsSettlement(ContinuationEffectNotice notice) =>
        (notice.SettlesAfterKnockout || _cutoffRound != notice.Round || _cutoff?.AllowsNotice(notice) != false)
        && (notice.OnDeath || notice.Permanent || notice.Kind == BroadcastContinuationKind.ContinuousSkill
            || !_timedEffects.IsPrimarySkill(notice.Round, notice.OwnerUin, notice.SourceIndex, notice.SkillId)
            // 只有会被主动重施替换掉的持续窗口才在重施当轮吞掉旧结算。
            || !TimedEffectBroadcastPolicy.RecastSupersedesSettlement(notice.SkillId));
    internal bool AllowsCast(SkillCastEvent cast) => _cutoffRound != cast.Round
        || _cutoff?.AllowsCast(cast.Order, cast.CasterUin, cast.CasterIndex, cast.SkillId) != false;
    private readonly HashSet<(uint Round, uint Uin, byte Index, uint Skill)> _reportedSkills = new();
    // 同一回合的同一次换宠（旧位→新位）只播一行：分包时先到 0007 通知、后到 type2 确认，
    // 两条路径都会走到 RenderEntry，不去重就会出现「先手/后手切换」和一行无先后手的重复。
    private readonly HashSet<(uint Round, uint Uin, byte Old, byte New)> _renderedEntries = new();
    private readonly HashSet<(uint Round, uint Uin, byte Index, uint Skill)> _reportedUnknownTimedSkills = new();
    private readonly HashSet<(uint Round, uint Uin, byte Index, uint Skill)> _reportedTriggers = new();
    private readonly HashSet<(uint Round, uint Uin, byte Index, uint Skill)> _reportedParallelEffects = new();
    private readonly HashSet<(uint Round, uint Uin, byte Index, uint Skill)> _reportedSealSettlements = new();
    private readonly HashSet<(uint Round, uint Uin, byte Index, uint Skill)> _reportedSeaGuards = new();
    private readonly HashSet<(uint Round, uint Uin, byte Index, uint Skill)> _reportedEffectExpiries = new();
    public void RenderContinuationEffect(ContinuationEffectNotice notice, BattleState state, CombatCatalog? cat,
        bool afterOwnAction = false)
    {
        if (!AllowsSettlement(notice)) return;
        if(!ShowExtras||!ShowHits||notice.OwnerUin!=state.MyUin&&notice.OwnerUin!=state.RivalUin)return;
        bool earthGuard = notice.IsGuard && notice.SkillId == PermanentTargetMarkMechanics.EarthSkill;
        if (notice.IsGuard && !ShowGuard && !earthGuard) return;
        // 圣光祝福离场时仍转为永久增伤，此变化不单列战报。
        if (notice.Permanent) return;
        bool fogEnded = notice.OnDeath && notice.SkillId == TimedEffectBroadcastPolicy.ShirleyFog;
        if (notice.Phase <= 0 && !fogEnded) return;
        if (!notice.OnDeath && ContinuationSection(notice.Kind) == BattleReportContent.Implicit
            && _roundCombos.Contains((notice.Round, new(notice.OwnerUin, notice.SourceIndex, notice.SkillId)))) return;
        if (notice.Kind == BroadcastContinuationKind.ContinuousSkill && notice.Phase > 1)
        {
            var combo = (notice.Round, new SettlementSource(notice.OwnerUin, notice.SourceIndex, notice.SkillId));
            _roundCombos.Add(combo);
            if (!_shownCombos.Add(combo)) return;
        }
        else if (notice.SkillId == MorpheusMechanics.Sea || earthGuard)
        {
            var reported = notice.SkillId == MorpheusMechanics.Sea && notice.IsGuard ? _reportedSeaGuards : _reportedParallelEffects;
            reported.RemoveWhere(k => k.Round < notice.Round);
            if (!reported.Add((notice.Round, notice.OwnerUin, notice.SourceIndex, notice.SkillId))) return;
        }
        else if (notice.SkillId == PandoraTorrentMechanics.Skill || notice.IsExpiry || notice.OnDeath)
        {
            // 定额减疗和离场效果各自去重，不占同名连段的显示位置。
            _reportedEffectExpiries.RemoveWhere(k => k.Round < notice.Round);
            if (!_reportedEffectExpiries.Add((notice.Round, notice.OwnerUin, notice.SourceIndex, notice.SkillId))) return;
        }
        else if (notice.Kind == BroadcastContinuationKind.ConditionalSettlement)
        {
            _reportedTriggers.RemoveWhere(key => key.Round < notice.Round);
            if (!_reportedTriggers.Add((notice.Round, notice.OwnerUin, notice.SourceIndex, notice.SkillId))) return;
        }
        else if (notice.SettlesAfterKnockout)
        {
            // 重施未挂上禁锢时，旧效果的结算不能被同名主动行去重。
            _reportedSealSettlements.RemoveWhere(key => key.Round < notice.Round);
            if (!_reportedSealSettlements.Add((notice.Round, notice.OwnerUin, notice.SourceIndex, notice.SkillId))) return;
        }
        else if(!_reportedSkills.Add((notice.Round,notice.OwnerUin,notice.SourceIndex,notice.SkillId)))return;
        EnsureRound(notice.Round);
        string name=cat?.Skill(notice.SkillId)?.Name??$"0x{notice.SkillId:X}";
        if (fogEnded)
            Add($"{(notice.OwnerUin == state.MyUin ? "我方" : "对方")}技能“{name}”隐式结算终止", section: BattleReportContent.Implicit);
        else
        {
            if (notice.Phase > 0 && !notice.IsGuard && !notice.IsExpiry && !notice.OnDeath && notice.SkillId is not (PandoraTorrentMechanics.Skill or MorpheusMechanics.Sea)
                && notice.Kind == BroadcastContinuationKind.ImplicitSettlement)
                _implicitCounts[(notice.OwnerUin, notice.SourceIndex, notice.SkillId)] = (notice.Round, notice.Phase, false);
            // 鸣钟在已收到的第三段之后收尾。第二段偶尔是本轮唯一动作，不能拿它当新起点重算。
            bool bellClosing = notice.SkillId == 2997 && !notice.IsGuard
                && notice.Phase == TimedEffectBroadcastPolicy.FoxBellImplicitSettlements;
            bool qiYunGuard = notice.IsGuard && notice.SkillId == CombatRules.QiYunSkill;
            // 引雪的两种减疗各自编号。仅触发其中一种的新引雪不会重置另一种的编号。
            int number = notice.OnDeath || notice.Kind == BroadcastContinuationKind.ContinuousSkill || bellClosing || qiYunGuard
                || notice.SkillId == MoonFluxMechanics.Snow
                ? notice.Phase : _timedEffects.SettlementNumber(notice.Round, notice.OwnerUin, notice.SourceIndex, notice.SkillId, notice.Phase);
            Add(ContinuationLine(notice.OwnerUin == state.MyUin, name, number,
                notice.Kind, out var count, includeGuardLabel: notice.IsGuard && !qiYunGuard && notice.SkillId != ControlGuard.TimeReversal)
                + (notice.ObservedHead is { IsMiss: true } ? "[被闪避]" : notice.ObservedHead is { IsShaut: true } ? "[暴击]" : "")
                + (notice.SkillId == TimedEffectBroadcastPolicy.RabbitMaze && notice.Kind == BroadcastContinuationKind.ConditionalSettlement
                    ? "（魔防+1）" : ""),
                section: ContinuationSection(notice.Kind), count: count,
                orderSlot: new(notice.OwnerUin == state.MyUin, Skill: new(notice.OwnerUin, notice.SourceIndex, notice.SkillId),
                    SkillSlot: BattleState.Find(notice.OwnerUin == state.MyUin ? state.MySpirits : state.RivalSpirits,
                        notice.SourceIndex)?.PanelSkillSlot(notice.SkillId) ?? -1,
                    AfterCasterAction: notice.SkillId == MoonFluxMechanics.Snow && notice.AfterOrder == 0,
                    AtDefeat: notice.OnDeath || _cutoff?.Interrupted == true && (notice.CutoffCause is not null || notice.CutoffTarget is not null),
                    AtEvent: notice.FollowsTrigger || notice.OnDeath || notice.IsExpiry || notice.ReceiptBuff is not null ||
                        !notice.TargetActionConfirmsEffect && (notice.CutoffCause is not null || notice.CutoffTarget is not null)),
                settlement: !notice.OnDeath && ContinuationSection(notice.Kind) == BattleReportContent.Implicit
                    ? new(notice.OwnerUin, notice.SourceIndex, notice.SkillId) : null,
                panelSlot: afterOwnAction && notice.ReceiptBuff is null && !notice.IsExpiry && !notice.OnDeath
                    && (notice.CutoffCause is null && notice.CutoffTarget is null
                        || notice.TargetActionConfirmsEffect && _cutoff?.Interrupted != true)
                    ? PanelSlot(notice.OwnerUin, notice.SourceIndex, notice.SkillId) : -1);
        }
    }

    private readonly Dictionary<(uint Uin, byte Index, uint Skill), GuardState> _guardBefore = new();
    private uint _guardBeforeRound;
    internal void CaptureGuardSources(BattleState state, uint round)
    {
        if (_guardBeforeRound == round) return;
        _guardBeforeRound = round; _guardBefore.Clear();
        foreach (bool mine in new[] {true,false})
            foreach (var pet in mine ? state.MySpirits : state.RivalSpirits)
                foreach (var guard in pet.Guards)
                    _guardBefore[(mine ? state.MyUin : state.RivalUin,(byte)pet.Index,guard.SkillId)] = guard.Copy();
    }
    private readonly HashSet<uint> _actors = new();
    private readonly HashSet<(uint Owner, byte Index, uint Item)> _reportedItems = new();
    private uint _comboRound;
    private (uint Round, uint Uin, byte Index)? _lastRenderedCaster;
    private uint? _decisionRound;
    private uint? _pendingGuardRound, _flushedGuardRound;
    private sealed record GuardLine((uint Round, uint Uin, byte Index, uint Skill) Key, string Text,
        BattleReportContent Section = BattleReportContent.Guard, TextRange Count = default, OrderSlot? Order = null);
    private readonly List<GuardLine> _pendingGuardLines = new();
    private readonly record struct GuardReadout(string Mine, string Rival)
    {
        public bool Symbol => Mine is "永久" or "未定" || Rival is "永久" or "未定";
        public string Key => Mine + "/" + Rival;
    }
    private GuardReadout? _pendingGuardReadout;
    private uint? _guardReadoutRound, _guardDeliveredRound;
    private string? _guardDeliveredKey;
    private bool _guardSawSymbol;

    private void ResetContinuation(uint uin)
    {
        foreach (var key in _segments.Keys.Where(k => k.Uin == uin).ToArray()) _segments.Remove(key);
        foreach (var key in _implicitCounts.Keys.Where(k => k.Uin == uin).ToArray()) _implicitCounts.Remove(key);
        _actors.Remove(uin);
    }

    private void BeginActionRound(uint round)
    {
        if (_comboRound == round) return;
        _comboRound = round;
        _actors.Clear();
        _reportedItems.Clear();
        _reportedSkills.RemoveWhere(k => k.Round < round);
        _reportedSeaGuards.RemoveWhere(k => k.Round < round);
        _reportedUnknownTimedSkills.RemoveWhere(k => k.Round < round);
        _reportedTriggers.RemoveWhere(k => k.Round < round);
    }

    /// <summary>已播过0007的type2补帧仍在真实换宠位置清连段，不重复输出登场文字。</summary>
    internal void ResetEntryContinuation(uint uin)
    {
        _panelOrder?.EndAction();
        ResetContinuation(uin);
    }

    /// <summary>
    /// 只有出战位变化时补一行登场。动作顺序由回合编排层在确认换宠性质后提供。
    /// </summary>
    public void RenderEntry(BattleState state, bool mine, int oldIndex, int newIndex, uint round, CombatCatalog? cat,
        IReadOnlyList<BuffInfo>? incomingBuffs = null) =>
        RenderEntry(state, mine, oldIndex, newIndex, round, cat, incomingBuffs, EntryAction.Unknown, null);

    internal void RenderEntry(BattleState state, bool mine, int oldIndex, int newIndex, uint round, CombatCatalog? cat,
        IReadOnlyList<BuffInfo>? incomingBuffs, EntryAction action, bool? wasDead, bool expelled = false)
    {
        if (newIndex <= 0 || newIndex == oldIndex) return;
        var list = mine ? state.MySpirits : state.RivalSpirits;
        // 击倒后同招仍可驱逐：只有同帧被对方击倒并确认驱逐时才优先于离场宠的零血读数。
        bool dead = wasDead ?? (list.FirstOrDefault(x => x.Index == oldIndex) is { Died: true });
        bool replacement = dead && !(action == EntryAction.Passive && expelled);
        bool active = !replacement && action == EntryAction.Active;
        if (!ShowExtras && !active) return;
        EnsureRound(round);
        if (!_renderedEntries.Add((round, mine ? state.MyUin : state.RivalUin, (byte)oldIndex, (byte)newIndex))) return;
        LeaveCynthiaLock(mine, oldIndex);
        _panelOrder?.EndAction();
        string order = active ? TakeActionOrder() : action == EntryAction.Passive ? "被动" : "";
        if (!ShowExtras) return;
        uint owner = mine ? state.MyUin : state.RivalUin;
        BeginActionRound(round);
        ResetContinuation(owner);
        if (active) _actors.Add(owner);
        Add(EntryLine(list, mine, (byte)oldIndex, (byte)newIndex, cat, incomingBuffs, replacement, out var statusSuffix, order),
            statusSuffix: statusSuffix,
            // 被动/普通登场保留回合内的位置。
            orderSlot: oldIndex > 0 && !replacement
                ? new(mine, Active: active, Show: active)
                : null);
    }

    private static string EntryLine(IReadOnlyList<SpiritState> list, bool mine, byte oldIndex, byte newIndex, CombatCatalog? cat,
        IReadOnlyList<BuffInfo>? incomingBuffs, bool oldDead, out TextRange statusSuffix, string order = "")
    {
        string side = mine ? "我方" : "对方";
        string[] status = incomingBuffs?.Where(x => x.BuffType == 1)
            .Select(x => BuffNames.Status(x.Id)).Where(x => x.Length > 0).Distinct().ToArray()
            ?? Array.Empty<string>();
        string by = status.Length > 0 ? $"（携带{string.Join("、", status)}异常）" : "";
        string action = oldDead || oldIndex == 0
            ? $"{side}召唤{newIndex}宠“{PetName(list, newIndex, cat)}”替补登场！"
            : $"{side}{oldIndex}宠{order}切换为{newIndex}宠“{PetName(list, newIndex, cat)}”。";
        statusSuffix = new(action.Length, by.Length);
        return action + by;
    }

    private void RenderExtrasTail(BattleState state, CombatCatalog? cat)
    {
        foreach (bool mine in new[] { true, false })
        foreach (var sp in mine ? state.MySpirits : state.RivalSpirits)
        {
            if (state.HolyLocked(mine ? state.MyUin : state.RivalUin)) continue;
            var key = (mine, sp.Index);
            if (_cynthiaLockSource.ContainsKey(key)) continue;
            byte old = _seenLock.TryGetValue(key, out var value) ? value : (byte)0;
            if (sp.IntensifyLock != 0 && old == 0 && !sp.Died)
            {
                EnsureRound(state.Round);
                Add($"{(mine ? "我方" : "对方")}·{PetName(mine ? state.MySpirits : state.RivalSpirits, (byte)sp.Index, cat)} {LockText(sp.IntensifyLock)}");
            }
            _seenLock[key] = sp.IntensifyLock;
        }
    }

    private static string LockText(byte mask) => mask == AttackResInfo.LockExceptMagicAttack
        ? "锁定强化" : "被锁定强化";

    private void RenderCastLocks(SkillCastEvent cast, BattleState state, CombatCatalog? cat)
    {
        if (!ShowExtras) return;
        if (cast.HolyLock is {} holy)
        {
            if (!_holyLockActions.Add((cast.Round,cast.CasterUin,cast.CasterIndex))) return;
            EnsureRound(cast.Round);
            string reset = holy.ResetSides switch { 3=>"重置全场正负面成功，",1=>"重置我方正负面成功，",2=>"重置对方正负面成功，",_=>"" };
            string locked = holy.LockedSides switch { 3=>"双方",1=>"我方",2=>"对方",_=>"" };
            if (locked.Length>0) Add(reset+"本局永久锁定"+locked+"强化。");
            return;
        }
        void Update(uint uid, byte index, byte? mask)
        {
            if (mask is null || index == 0 || uid != state.MyUin && uid != state.RivalUin) return;
            if (state.HolyLocked(uid)) return;
            bool mine = uid == state.MyUin; var key = (mine, (int)index);
            if (_cynthiaLockSource.ContainsKey(key)) return;
            byte previous = _seenLock.GetValueOrDefault(key);
            _seenLock[key] = mask.Value;
            if (cast.CynthiaLocksTarget && uid == cast.TargetUin && mask == byte.MaxValue)
                _cynthiaLockSource[key] = cast.CasterIndex;
            if (mask.Value == 0 || previous != 0) return;
            var team = mine ? state.MySpirits : state.RivalSpirits;
            if (BattleState.Find(team, index) is not { Died: false }) return;
            EnsureRound(cast.Round);
            Add($"{(mine ? "我方" : "对方")}·{PetName(team, index, cat)} {LockText(mask.Value)}");
        }
        Update(cast.CasterUin, cast.CasterIndex, cast.CasterLock);
        Update(cast.TargetUin, cast.TargetIndex, cast.TargetLock);
    }

    public void Begin(StartResponse start)
    {
        Clear();
        Rival = start.RivalInfo.NickName ?? "";
        RivalId = start.RivalInfo.Id;
        Changed?.Invoke();
    }

    private uint _guardRound;

    /// <summary>控制原始战报中的防控来源记录和回合尾处理。</summary>
    public bool ShowGuard { get; set; } = true;

    /// <summary>离线基础格式兼容；在线使用带宠物/技能名的 RenderDecisionGuard。</summary>
    public void Guard(uint round, int mine, int theirs)
    {
        if (!ShowGuard) return;
        if (mine <= 0 && theirs <= 0) return;
        if (round == _guardRound) return;
        _guardRound = round;
        EnsureRound(round);
        Add($"[防控] 我方 {Math.Max(0, mine)}  ｜  对方 {Math.Max(0, theirs)}", section: BattleReportContent.Guard);
        DeliverGuardReadout(round, new(mine > 0 ? mine.ToString() : "无", theirs > 0 ? theirs.ToString() : "无"));
    }

    /// <summary>
    /// 天机扩展播报：额外出手、带出回合和防控到期提醒。
    /// 默认关：离线回放回归（replay_fixtures 逐行比对）照旧；在线播报由 GameForm 打开。
    /// </summary>
    public bool ShowExtras { get; set; }

    /// <summary>辅助功能「带出回合」开关（只在 <see cref="ShowExtras"/> 打开时起作用）。</summary>
    public bool ShowHits { get; set; } = true;

    private void EnsureRound(uint round)
    {
        if (_pendingGuardRound is { } pending && round > pending) FlushRoundTail();
        Round = (int)round;
        if (round == _actionRound) return;
        _actionRound = round;
        _firstAction = true;
        if (!ShowExtras) Add($"===Round:{round}===");
    }

    /// <summary>
    /// 按采集层事件出文本。只读 <paramref name="state"/> 里的快照（名字/当前位/暴击），不推断。
    /// 处理实际动作与结算；用道具和出招、主动换宠共用本回合顺位。
    /// </summary>
    public void Render(BattleEvent ev, BattleState state, CombatCatalog? cat) => Render(ev, state, cat, null);

    internal void Render(BattleEvent ev, BattleState state, CombatCatalog? cat, Action<int>? beforeCastLocks)
    {
        switch (ev)
        {
            case SkillBlindChangedEvent blind:
                RenderBlindChanged(blind, state, cat);
                break;
            case BattleItemUsedEvent item when item.Item != 0 && item.Owner != 0 && item.Index is >= 1 and <= 6
                && (item.Owner == state.MyUin || item.Owner == state.RivalUin)
                && (_cutoffRound != item.Round || _cutoff?.AllowsCast(item.Order, item.Owner, item.Index, item.Item) != false):
                RenderItem(item, state, cat);
                break;
            case SkillCastEvent cast:
                if (!AllowsCast(cast)) break;
                cast = DisplayCast(_timedEffects.WithReadout(cast, state));
                if (cast.SuppressContinuationCast) break;
                if (cast.IsImplicitExpiry) break;
                if (!ShowExtras && cast.SkillType == 5) break;
                RenderCast(cast, state, cat);
                beforeCastLocks?.Invoke(cast.Order);
                RenderCastLocks(cast, state, cat);
                break;
            case SpiritSwitchedEvent switched:
                RenderSwitch(switched, state, cat);
                break;
            case RoundEndedEvent end when end.Result is { Finished: not 0 }:
                if (_cutoffRound == end.Round && _cutoff?.TeamDefeated == true)
                {
                    _pendingGuardRound = null;
                    _pendingGuardLines.Clear();
                    _pendingGuardReadout = null;
                }
                else FlushRoundTail();
                EnsureRound(end.Round);
                Add($"历经{end.Round}回合，战斗结束。", completesBattle: true);
                break;
        }
    }

    private void RenderItem(BattleItemUsedEvent item, BattleState state, CombatCatalog? cat)
    {
        EnsureRound(item.Round);
        BeginActionRound(item.Round);
        if (!_reportedItems.Add((item.Owner, item.Index, item.Item))) return;
        _panelOrder?.EndAction();
        _actors.Add(item.Owner);
        bool mine = item.Owner == state.MyUin;
        string side = mine ? "我方" : "对方";
        string pet = PetName(mine ? state.MySpirits : state.RivalSpirits, item.Index, cat);
        string name = cat?.Item(item.Item)?.Name ?? $"道具{item.Item}";
        Add($"{side}{item.Index}宠“{pet}”{TakeActionOrder()}使用道具【{name}】",
            orderSlot: new(mine, Active: true, ItemIndex: item.Index));
    }

    private static SkillCastEvent DisplayCast(SkillCastEvent cast)
    {
        // 震天龙吟的额外耗 PP 与防控窗口各有自己的隐式时钟。
        if (cast.SkillId == 2415 && cast.ImplicitContinuation && cast.ImplicitPhase is > 1)
            return cast with { ImplicitPhase = cast.ImplicitPhase - 1, ContinuationKind = BroadcastContinuationKind.ImplicitSettlement };
        return TimedEffectBroadcastPolicy.UsesGuardClock(cast.SkillId)
            ? cast with { ImplicitPhase = null, ShowActivePhase = false, IsImplicitExpiry = false, SuppressContinuationCast = false }
            : cast;
    }

    /// <summary>共用计数状态的变更通知；只格式化，不依据命中、PP或回合数自行递减。</summary>
    private void RenderBlindChanged(SkillBlindChangedEvent blind, BattleState state, CombatCatalog? cat)
    {
        bool mine = state.MyUin != 0 && blind.OwnerUin == state.MyUin;
        if ((!mine && (state.RivalUin == 0 || blind.OwnerUin != state.RivalUin)) ||
            blind.Index is < 1 or > 6 || blind.SkillId == 0 || blind.Remaining < -1) return;
        if (SkillBlindAccuracy.HideBlindReport(blind.SkillId)) return;
        var spirits = mine ? state.MySpirits : state.RivalSpirits;
        string skill = cat?.Skill(blind.SkillId)?.Name ?? $"0x{blind.SkillId:X}";
        EnsureRound(blind.Round);
        // 次数型「剩余N次」保持原样；回合型每回合初递减，写「剩余N回合」。
        string remaining = blind.Remaining < 0 ? ""
            : (blind.Kind == SkillBlindKind.Rounds ? $"剩余{blind.Remaining}回合" : $"剩余{blind.Remaining}次")
                + (blind.Remaining == 0 ? "，限制结束" : "");
        Add($"[抓瞎] {(mine ? "我方" : "对方")}·{PetName(spirits, blind.Index, cat)}[{skill}]{remaining}", section: BattleReportContent.SkillBlind);
    }

    /// <summary>只将抓瞎提示里的剩余次数标红，不染技能名、宠物编号或整行。</summary>
    internal static IEnumerable<(int Start, int Length)> BlindHighlights(string line)
    {
        var match = BlindCountRx.Match(line);
        if (!match.Success) yield break;
        var number = match.Groups["number"];
        yield return (number.Index, number.Length);
    }

    /// <summary>一次出招：我方/对方 谁 使用什么；命中/暴击/闪避。</summary>
    private void RenderCast(SkillCastEvent cast, BattleState state, CombatCatalog? cat)
    {
        // 展诗独立回血和空 miss 通知都静默；防控的编号仍由原来源播报。
        if (ShowExtras && cast is { SkillId: FieldResourceMechanics.FoxDance, SkillType: 5 }
            && (cast.HasFriendlyRecovery || cast.IsMiss && !cast.HasAffects)) return;
        // 空type5只有通知，没有发生可播报的技能；内部未知起点不变成一行假带出。
        if (ShowExtras && cast.ContinuationPhaseUnknown && cast.SkillType == 5 && !cast.HasAffects && !cast.IsMiss) return;
        if (ShowExtras && TimedEffectBroadcastPolicy.IsUnnumberedSnapshot(cast)) return;
        EnsureRound(cast.Round);
        // 已经结算的本侧防控紧随本侧出招/连段；另一侧出招前补齐，不拖到全回合尾。
        // 只读规则层的LastSettledRound，击杀/逃跑打断的来源不会被此处凭空推进。
        if (ShowExtras && ShowGuard && _lastRenderedCaster is { } previous
            && previous.Round == cast.Round && previous.Uin != cast.CasterUin)
            foreach (var line in GuardMessages(state, cat, settledOnly: true).Where(g => g.Key.Uin == previous.Uin && g.Key.Index == previous.Index).ToArray())
                if (TryReportGuard(line)) AddGuardLine(line);
        _lastRenderedCaster = (cast.Round, cast.CasterUin, cast.CasterIndex);
        if (_panelOrder is { Source: { } last } currentPanel && (last.Owner != cast.CasterUin || last.Pet.Index != cast.CasterIndex))
            currentPanel.EndAction();
        BeginActionRound(cast.Round);
        bool settlement = cast.SkillType == 5;
        var spirits = cast.CasterUin == state.MyUin ? state.MySpirits : state.RivalSpirits;
        var caster = spirits.FirstOrDefault(s => s.Index == cast.CasterIndex);
        var guard = caster?.Guards
            .FirstOrDefault(g => g.SkillId == cast.SkillId && g.ElapsedTurns > 0);
        var key = (cast.CasterUin, cast.CasterIndex, cast.SkillId);
        // 本轮旧周期先结算、随后同招主动重开：前一块不能借最终模型倒填成新周期第1轮。
        if (ShowExtras && settlement && !_actors.Contains(cast.CasterUin)
            && guard?.StartedAtRound == cast.Round && _guardBeforeRound == cast.Round
            && _guardBefore.TryGetValue(key, out var prior) && prior.ElapsedTurns > 0)
        {
            guard = prior.Copy();
            guard.ElapsedTurns += ControlGuard.PausesWhenInterrupted(cast.SkillId) ? 1
                : (int)(cast.Round - prior.LastSettledRound);
        }
        // 183614/184119/184714：真正末轮头到达时，规则已清除到期Guard。
        // 仅从紧邻上轮“剩1”的已知来源恢复本次显示；空type1必须已有另一主动，
        // 不把新的空变化技能、重施、KO/换下或没有来源的空头当成持续结算。
        if (ShowExtras && guard is null && cast.ImplicitPhase is null
            && !TimedEffectBroadcastPolicy.KeepsCastPhase(cast.SkillId)
            && caster is { Died: false } && caster.Index == (cast.CasterUin == state.MyUin ? state.MyActiveIndex : state.RivalActiveIndex)
            && !cast.HasAffects && !cast.IsMiss
            && (settlement || cast.SkillType == 1 && _actors.Contains(cast.CasterUin))
            && _guardBeforeRound == cast.Round && _guardBefore.TryGetValue(key, out var ending)
            && ending is { Turns: 1, Permanent: false, CountdownUnknown: false, ElapsedTurns: > 0 }
            && ending.StartedAtRound < cast.Round && ending.LastSettledRound + 1 == cast.Round)
        {
            guard = ending.Copy();
            guard.ElapsedTurns++;
            guard.LastSettledRound = cast.Round;
        }
        // 杀戮律动免疫3轮已结束，随后额外PP窗口的残空头不冒充防控第4轮。
        int fixedGuardTurns = TimedEffectBroadcastPolicy.FixedGuardTurns(cast.SkillId, caster?.Id ?? 0);
        if (ShowExtras && settlement && guard is null && cast.ImplicitPhase is null
            && !TimedEffectBroadcastPolicy.KeepsCastPhase(cast.SkillId) && !cast.HasAffects && !cast.IsMiss
            && fixedGuardTurns > 0 && _segments.TryGetValue(key, out var completed) && completed.Number >= fixedGuardTurns) return;
        bool guardContinuation = guard is { StartedAtRound: > 0 } && guard.StartedAtRound < cast.Round;
        bool implicitCast = ShowExtras && (cast.ImplicitPhase.HasValue ? cast.ImplicitContinuation
            : settlement || guardContinuation || !_actors.Add(cast.CasterUin));
        bool iceCarryMiss = implicitCast && cast is
            { SkillId: ContinuationMechanics.IceAndSnow, IsMiss: true, ImplicitContinuation: true, ContinuationPhaseUnknown: false };
        if (ShowExtras && cast.ImplicitPhase.HasValue && !cast.ImplicitContinuation) _actors.Add(cast.CasterUin);
        // 霞明川静、甘茗涤虑和恶魔典籍只播主动出招。
        if (implicitCast && cast.SkillId is 3631 or 3849 or TimedEffectBroadcastPolicy.AnuraniBook) return;
        var reportKey = (cast.Round, cast.CasterUin, cast.CasterIndex, cast.SkillId);
        int segment = 0;
        if (iceCarryMiss)
            segment = 0; // 闪避线不占冰天雪地的命中段号。
        else if (ShowExtras && cast.ImplicitPhase is { } observedPhase)
        {
            segment = observedPhase;
            if (segment > 0) _segments[key] = (cast.Round, segment);
        }
        else if (ShowExtras && guard is not null)
        {
            segment = TimedEffectBroadcastPolicy.GuardPhase(guard);
            _segments[key] = (cast.Round, segment);
        }
        else if (ShowExtras && cast.SkillId == BudPolicy.SproutSkill)
        {
            if (!settlement)
            {
                if (implicitCast && _segments.TryGetValue(key, out var priorSprout) &&
                    cast.Round == priorSprout.Round + 1 && priorSprout.Number < 3)
                {
                    segment = priorSprout.Number + 1;
                    _segments[key] = (cast.Round, segment);
                }
                else if (!_segments.TryGetValue(key, out var current) || current.Round != cast.Round)
                {
                    implicitCast = false;
                    _segments[key] = (cast.Round, 1);
                }
            }
        }
        else if (ShowExtras && cast.SkillId == 3911)
        {
            // 湮沦暗涌连续3回合。续段可能是本轮首个type1，不能因此重置；空type5只是通知。
            bool executed = !settlement || cast.HasAffects;
            if (executed && _segments.TryGetValue(key, out var priorSink) &&
                cast.Round == priorSink.Round + 1 && priorSink.Number < 3)
            {
                segment = priorSink.Number + 1;
                implicitCast = true;
                _segments[key] = (cast.Round, segment);
            }
            else if (!implicitCast)
                _segments[key] = (cast.Round, 1);
            else if (_segments.TryGetValue(key, out var stale) && cast.Round > stale.Round + 1)
                _segments.Remove(key);
        }
        else if (ShowExtras)
        {
            // 从已见到的主动出招起数。同回合或紧接的下回合才沿用段数。
            if (!implicitCast)
                _segments[key] = (cast.Round, 1);
            else if (_segments.TryGetValue(key, out var priorSeg) &&
                cast.Round >= priorSeg.Round && cast.Round - priorSeg.Round <= 1)
            {
                if (!settlement || cast.HasAffects)
                {
                    segment = priorSeg.Number + (cast.Round > priorSeg.Round ? 1 : 0);
                    _segments[key] = (cast.Round, segment);
                }
            }
            else
                _segments.Remove(key);
        }
        bool mine = cast.CasterUin == state.MyUin;
        var continuationKind = TimedEffectBroadcastPolicy.KindOf(cast);
        if (guard is not null && !TimedEffectBroadcastPolicy.KeepsCastPhase(guard.SkillId)
            && continuationKind is not (BroadcastContinuationKind.ConditionalSettlement or BroadcastContinuationKind.DelayedSettlement))
            continuationKind = BroadcastContinuationKind.ImplicitSettlement;
        // 仅无专项读数的已审状态来源使用“首段之后”的显示偏移；内部起点及真正连段不变。
        if (implicitCast && continuationKind == BroadcastContinuationKind.ImplicitSettlement && guard is null
            && cast.ImplicitPhase is null && cast.ContinuationKind == BroadcastContinuationKind.Unspecified
            && TimedEffectBroadcastPolicy.Windows(cast.SkillId).Length == 0) segment = Math.Max(0, segment - 1);
        var list = mine ? state.MySpirits : state.RivalSpirits;
        string who = (mine ? "我方" : "对方") + "\"" + PetName(list, cast.CasterIndex, cat) + "\"";
        string skill = cat?.Skill(cast.SkillId)?.Name ?? $"0x{cast.SkillId:X}";
        if (ShowExtras && cast.ObservedDamageWithoutOrigin is int damage)
        {
            if (_reportedSkills.Add((cast.Round, cast.CasterUin, cast.CasterIndex, cast.SkillId)))
                Add($"{(mine ? "我方" : "对方")}技能“{skill}”使{(mine ? "对方" : "我方")}损失{damage}点精力"
                    + (cast.IsShaut ? "[暴击]" : ""), orderSlot: new(mine,
                        Skill: new(cast.CasterUin, cast.CasterIndex, cast.SkillId), SkillSlot: caster?.PanelSkillSlot(cast.SkillId) ?? -1));
            return;
        }
        string powerStack = cast.SkillId == 3696 && cast.WanxiangUses is int uses ? $"[{Math.Min(uses, 8)}/8]" : "";
        int namedNumber = ShowExtras ? _timedEffects.NamedDisplayNumber(cast) : 0;
        bool displayAsImplicit = implicitCast || namedNumber > 0;
        string order = displayAsImplicit || cast.ImplicitContinuation ? "" : TakeActionOrder();
        bool numberedSettlement = displayAsImplicit && (namedNumber > 0 || ContinuationSection(continuationKind) == BattleReportContent.Implicit);
        // 后续招式可引用乾坤倒转交换过的威力，不代表又带出了一段乾坤倒转。
        if (cast.SkillId == 3837 && implicitCast && !numberedSettlement) return;
        var source = new SettlementSource(cast.CasterUin, cast.CasterIndex, cast.SkillId);
        if (numberedSettlement && _roundCombos.Contains((cast.Round, source))) return;
        bool numberedCombo = implicitCast && !numberedSettlement && segment > 1 && continuationKind == BroadcastContinuationKind.ContinuousSkill;
        if (numberedCombo)
            _roundCombos.Add((cast.Round, source));
        // 主动重施打断旧隐式头只适用于会被重开的持续窗口；防控/保命/条件窗口仍各自编号。
        bool sameActive = numberedSettlement && TimedEffectBroadcastPolicy.RecastSupersedesSettlement(cast.SkillId)
            && _timedEffects.IsPrimarySkill(cast.Round, cast.CasterUin, cast.CasterIndex, cast.SkillId);
        // 已经过来源筛选的同名隐式头，即使没有伤害明细也可从紧邻轮的已知次数接续。
        // 2026-11-23 用户口径（A）：被闪避也算一次触发，闪避线同样接续编号；
        // 条件结算只在上一轮是闪避线时接续，其余仍以来源读数为准。
        bool hasPriorCount = _implicitCounts.TryGetValue(key, out var priorCount) && cast.SkillId != MorpheusMechanics.Sea;
        bool priorWasMissLine = hasPriorCount
            && _implicitMissLines.Contains((key.CasterUin, key.CasterIndex, key.SkillId, priorCount.Round));
        bool implicitChain = ShowExtras && settlement && implicitCast && segment == 0 && !cast.ContinuationPhaseUnknown
            && guard is null && hasPriorCount && priorCount.Round + 1 == cast.Round
            && (continuationKind == BroadcastContinuationKind.ImplicitSettlement
                || continuationKind == BroadcastContinuationKind.ConditionalSettlement && priorWasMissLine);
        if (implicitChain) segment = priorCount.Number + 1;
        // 来源自己已经给出段数（segment>0）但上一轮是闪避线时，同样要接在已播编号之后。
        if (ShowExtras && priorWasMissLine && priorCount.Round + 1 == cast.Round
            && continuationKind is BroadcastContinuationKind.ImplicitSettlement or BroadcastContinuationKind.ConditionalSettlement
            && segment <= priorCount.Number && (implicitCast || namedNumber > 0))
            segment = priorCount.Number + 1;
        // 来源读数仍从 1 起算时接在已播编号之后，避免同一窗口出现两个「第1次」。
        if (ShowExtras && namedNumber > 0 && priorWasMissLine
            && priorCount.Round + 1 == cast.Round && priorCount.Number >= namedNumber)
            namedNumber = priorCount.Number + 1;
        // 缺少编号的记录不占播报位置，同回合稍后仍可能收到带编号的结算。
        if (implicitCast && namedNumber <= 0 && segment <= 0 && !iceCarryMiss)
        {
            _reportedUnknownTimedSkills.Add(reportKey);
            return;
        }

        var sb = new StringBuilder();
        OrderSlot? orderSlot = ShowExtras ? new(mine) : null;
        TextRange count = default;
        bool repeatCast = false;
        if (ShowExtras)
        {
            // 同一来源在同轮的主段/补包不重复报，也不把多个包当成多个回合。
            bool unknownTimed = cast.ContinuationPhaseUnknown && TimedEffectBroadcastPolicy.Windows(cast.SkillId).Length > 0;
            bool conditionalTrigger = continuationKind == BroadcastContinuationKind.ConditionalSettlement;
            bool labeledGuard = implicitCast && namedNumber == 0 && cast.ImplicitPhase is null && guard is not null && segment > 0
                && cast.SkillId is NightKingMechanics.Flame or MorpheusMechanics.Sea or 2528;
            // 诡步只报主动，虚言另按回复时确认的两回合播报。补块仍可携带新的异常明细。
            // 同一轮同一来源已经播过带编号的隐式结算后，后到的补包不再重播（否则会退回来源的「第1次」）。
            bool emittedThisRound = _implicitCounts.TryGetValue(key, out var emittedCount)
                && emittedCount.Round == cast.Round && emittedCount.Number > 0;
            repeatCast = implicitCast && (emittedThisRound || !ShowHits || cast.SkillId is LieMarkMechanics.Puppet or LieMarkMechanics.Words
                || (conditionalTrigger ? _reportedTriggers : _reportedSkills).Contains(reportKey)
                || unknownTimed && _reportedUnknownTimedSkills.Contains(reportKey));
            // 先到的同名隐式补包不能占掉真正连段的显示位置。
            if (numberedCombo) repeatCast = !ShowHits || !_shownCombos.Add((cast.Round, source));
            if (namedNumber > 0)
            {
                // 原回合的行动顺序和各来源计数都已记录，只替换这一个实收块的显示与筛选类别。
                repeatCast = !ShowHits || !_timedEffects.FirstNamedDisplay(cast)
                    || cast.SkillId is 1636 or 1771 or 2038 && _implicitCounts.TryGetValue(key, out var delivered)
                        && delivered.Round == cast.Round && delivered.Number == namedNumber;
                sb.Append(ContinuationLine(mine, skill, _timedEffects.SettlementNumber(cast.Round, cast.CasterUin, cast.CasterIndex, cast.SkillId, namedNumber),
                    BroadcastContinuationKind.ImplicitSettlement, out count));
            }
            else if (iceCarryMiss)
                sb.Append(mine ? "我方" : "对方").Append("带出技能“").Append(skill).Append('”');
            else if (implicitCast)
            {
                int number = numberedSettlement ? _timedEffects.SettlementNumber(cast.Round, cast.CasterUin, cast.CasterIndex, cast.SkillId, segment) : segment;
                sb.Append(ContinuationLine(mine, skill, number, continuationKind, out count, labeledGuard));
            }
            else
            {
                sb.Append(mine ? "我方" : "对方").Append(cast.CasterIndex).Append("宠“")
                    .Append(PetName(list, cast.CasterIndex, cat)).Append('”');
                orderSlot = new(mine, Active: true);
                sb.Append(order).Append("使用【").Append(skill).Append('】');
            }
            if (cast.SkillId == MorpheusMechanics.Sea && numberedSettlement)
            {
                var reported = labeledGuard ? _reportedSeaGuards : _reportedParallelEffects;
                repeatCast = !ShowHits || labeledGuard && !ShowGuard || !reported.Add(reportKey);
            }
            if (!implicitCast || ShowHits)
            {
                // 主动行和独立回执沿用各自的去重键。
                if (unknownTimed) _reportedUnknownTimedSkills.Add(reportKey);
                else if (!(implicitCast && cast.SkillId == MorpheusMechanics.Sea)
                    && (implicitCast || !TimedEffectBroadcastPolicy.KeepsExtraPpWindowOnRepeat(cast.SkillId)))
                    (conditionalTrigger && implicitCast ? _reportedTriggers : _reportedSkills).Add(reportKey);
            }
            repeatCast |= sameActive;
        }
        else sb.Append(who).Append(order).Append("发动\"").Append(skill).Append("\"");
        sb.Append(powerStack);
        if (ShowExtras && !displayAsImplicit && cast.ShowActivePhase && cast.ImplicitPhase is > 1)
        {
            int start = sb.Length;
            sb.Append($"（第{cast.ImplicitPhase}回合）");
            count = new(start, sb.Length - start);
        }
        if (cast.IsMiss) sb.Append(ShowExtras ? "[被闪避]" : "被闪避!");
        else if (cast.IsShaut) sb.Append(ShowExtras ? "[暴击]" : "且暴击!");

        if (!repeatCast)
        {
            if (ShowExtras && cast.IsMiss && !iceCarryMiss)
                _implicitMissLines.Add((cast.CasterUin, cast.CasterIndex, cast.SkillId, cast.Round));
            int recordedNumber = namedNumber > 0 ? namedNumber : segment;
            if (ShowExtras && !displayAsImplicit) _implicitCounts[key] = (cast.Round, 0, cast.IsMiss);
            else if (ShowExtras && cast.SkillId != MorpheusMechanics.Sea && recordedNumber > 0 && (implicitCast || namedNumber > 0))
                _implicitCounts[key] = (cast.Round, recordedNumber, cast.IsMiss);
            Add(sb.ToString(), section: namedNumber > 0 ? BattleReportContent.Implicit
                : implicitCast ? ContinuationSection(continuationKind) : BattleReportContent.None,
                count: count,
                settlement: numberedSettlement ? new(cast.CasterUin, cast.CasterIndex, cast.SkillId) : null,
                panelSlot: implicitCast ? PanelSlot(cast.CasterUin, cast.CasterIndex, cast.SkillId) : -1,
                orderSlot: orderSlot is { } slot ? slot with { Skill = new(cast.CasterUin, cast.CasterIndex, cast.SkillId),
                    SkillSlot = caster?.PanelSkillSlot(cast.SkillId) ?? -1,
                    AtEvent = implicitCast && continuationKind == BroadcastContinuationKind.ConditionalSettlement } : null);
        }
        if (!implicitCast && _panelOrder is { } panel && caster is not null)
            panel.Source = (cast.CasterUin, caster, cast.SkillId);
    }

    /// <summary>异常名来自施加、结算或换宠携带列表。括号、分隔符和技能标签沿用正文颜色。</summary>
    internal static IEnumerable<(int Start, int Length)> StatusHighlights(string line)
    {
        foreach (Match match in StatusListRx.Matches(line))
        {
            var list = match.Groups["names"];
            int start = list.Index;
            foreach (string name in list.Value.Split('、'))
            {
                if (name.Length > 0) yield return (start, name.Length);
                start += name.Length + 1;
            }
        }
    }

    /// <summary>换宠：0x0B0007。</summary>
    internal void RenderSwitch(SpiritSwitchedEvent ev, BattleState state, CombatCatalog? cat, bool deferText = false,
        IReadOnlyList<BuffInfo>? carriedBuffs = null)
    {
        var cs = ev.Spirit;
        _timedEffects.Replace(cs, state);
        EnsureRound(ShowExtras ? ev.Round + 1 : ev.Round);
        _decisionRound = null;
        bool mine = cs.Id == state.MyUin;
        if (cs.OldIndex != cs.NewIndex && (mine || cs.Id == state.RivalUin))
            LeaveCynthiaLock(mine, cs.OldIndex);
        var list = mine ? state.MySpirits : state.RivalSpirits;
        string from = PetName(list, cs.OldIndex, cat);
        string to = PetName(list, cs.NewIndex, cat);
        if (ShowExtras)
        {
            if (cs.OldIndex != cs.NewIndex) ResetContinuation(cs.Id);
            if (deferText) return;
            Add(EntryLine(list, mine, cs.OldIndex, cs.NewIndex, cat, carriedBuffs ?? cs.BuffVars,
                list.FirstOrDefault(s => s.Index == cs.OldIndex) is { Died: true }, out var suffix), statusSuffix: suffix);
            return;
        }
        Add($"{(mine ? "我方" : "对方")}\"{from}\"切换为\"{to}\"宠");
    }

    public void RenderRoundTail(BattleState state, CombatCatalog? cat = null, bool immediateConfirmed = false)
    {
        var readout = ReadGuard(state);
        ObserveGuardReadout(state.Round, readout);
        if (ShowExtras)
        {
            RenderExtrasTail(state, cat);
            // 本包已确认的最后一侧结算立即跟随动作；同轮补包仍可增补未播过的来源。
            if (_pendingGuardRound is { } pending && state.Round > pending) FlushRoundTail();
            if (state.Round == 0) return;
            if (_flushedGuardRound is { } done && state.Round <= done)
            {
                if (state.Round == done)
                {
                    // 晚到的另一独立来源即使不改变最长读数，也应补它自己的结算行。
                    bool added = false;
                    if (ShowGuard)
                        foreach (var line in GuardMessages(state, cat).ToArray())
                            if (TryReportGuard(line)) { EnsureRound(state.Round); AddGuardLine(line); added = true; }
                    if (added && _guardDeliveredRound != state.Round) DeliverGuardReadout(state.Round,readout);
                    else UpdateGuardReadout(state.Round, readout, afterFlush: true);
                }
                return;
            }
            _pendingGuardRound = state.Round;
            _pendingGuardReadout = readout;
            _pendingGuardLines.Clear();
            if (ShowGuard) _pendingGuardLines.AddRange(GuardMessages(state, cat));
            if (immediateConfirmed) FlushRoundTail();
        }
        else if (UpdateGuardReadout(state.Round, readout, afterFlush: false)) return;
        else if (_guardDeliveredRound == state.Round && _guardDeliveredKey == readout.Key) return;
        else if (readout.Symbol)
        {
            if (!ShowGuard || state.Round == _guardRound) return;
            _guardRound = state.Round; EnsureRound(state.Round);
            Add($"[防控] 我方 {readout.Mine}  ｜  对方 {readout.Rival}", section: BattleReportContent.Guard);
            DeliverGuardReadout(state.Round, readout);
        }
        else Guard(state.Round, GuardTurns(state, true), GuardTurns(state, false));
    }

    /// <summary>只在本回合结算完整之后追加防控；不提前输出下一回合标题。</summary>
    internal bool FlushRoundTail()
    {
        if (_pendingGuardRound is not { } round) return false;
        _pendingGuardRound = null;
        var lines = _pendingGuardLines.ToArray();
        var readout = _pendingGuardReadout;
        _pendingGuardLines.Clear();
        _pendingGuardReadout = null;
        if (_flushedGuardRound is { } done && round <= done) return false;
        _flushedGuardRound = round;
        if (!ShowExtras || !ShowGuard) return false;
        // 空快照也已交付，防止“未定→无”在flush后重复冒出无意义更正。
        if (readout is { } current)
        {
            if (_guardDeliveredRound == round && _guardDeliveredKey == current.Key) return false;
            if (_guardDeliveredRound == round && UpdateGuardReadout(round, current, afterFlush: true)) return true;
            DeliverGuardReadout(round, current);
        }
        if (lines.Length == 0) return false;
        EnsureRound(round);
        bool added = false;
        foreach (var line in lines)
            if (TryReportGuard(line)) { AddGuardLine(line); added = true; }
        return added;
    }

    /// <summary>兼容显式调用的决策提示；在线编排改用FlushRoundTail，防控归属已结算回合的末尾。
    /// 不在玩家出招前断言本回合一定消耗或到期。
    /// </summary>
    public void RenderDecisionGuard(BattleState state, CombatCatalog? cat = null)
    {
        uint round = state.Round + 1;
        if (!ShowExtras || !ShowGuard || _decisionRound == round) return;
        _decisionRound = round;
        _pendingGuardRound = null;
        _pendingGuardLines.Clear();
        _pendingGuardReadout = null;
        foreach (var line in GuardMessages(state, cat))
        {
            if (!TryReportGuard(line)) continue;
            EnsureRound(state.Round);
            AddGuardLine(line);
        }
    }

    private static BattleReportContent ContinuationSection(BroadcastContinuationKind kind) => kind is
        BroadcastContinuationKind.ImplicitSettlement or BroadcastContinuationKind.ConditionalSettlement
        or BroadcastContinuationKind.DelayedSettlement ? BattleReportContent.Implicit : BattleReportContent.Count;

    private static string ContinuationLine(bool mine, string skill, int number, BroadcastContinuationKind kind,
        out TextRange count, bool includeGuardLabel = false)
    {
        string side = mine ? "我方" : "对方";
        var (prefix, ordinal, suffix) = kind switch
        {
            BroadcastContinuationKind.ImplicitSettlement or BroadcastContinuationKind.ConditionalSettlement or BroadcastContinuationKind.DelayedSettlement =>
                ($"{side}技能“{skill}”" + (includeGuardLabel ? "防控触发" : "触发"), $"第{number}次", "隐式结算"),
            _ => ($"{side}带出技能“{skill}”", $"第{number}回合", ""),
        };
        count = new(prefix.Length, ordinal.Length);
        return prefix + ordinal + suffix;
    }

    private void AddGuardLine(GuardLine line)
    {
        var source = new SettlementSource(line.Key.Uin, line.Key.Index, line.Key.Skill);
        // 103713 R40：防控计时与实际动作都指出睁眉的第3段，共用同一个播报位置。
        if (line.Section == BattleReportContent.Count && (_roundCombos.Contains((line.Key.Round, source))
            || !_shownCombos.Add((line.Key.Round, source)))) return;
        Add(line.Text, section: line.Section, count: line.Count, orderSlot: line.Order,
            settlement: line.Section == BattleReportContent.Implicit ? source : null,
            panelSlot: line.Count.Length > 0 ? PanelSlot(line.Key.Uin, line.Key.Index, line.Key.Skill) : -1);
    }

    private bool TryReportGuard(GuardLine line) =>
        (line.Key.Skill == MorpheusMechanics.Sea && line.Section == BattleReportContent.Implicit
            ? _reportedSeaGuards : _reportedSkills).Add(line.Key);

    internal void FinishPanelAction(BattleState state, CombatCatalog? cat)
    {
        if (_panelOrder is not { Source: { } source } panel) return;
        if (ShowGuard)
            foreach (var line in GuardMessages(state, cat, settledOnly: true))
                if (line.Key.Uin == source.Owner && line.Key.Index == source.Pet.Index
                    && PanelSlot(line.Key.Uin, line.Key.Index, line.Key.Skill) >= 0 && TryReportGuard(line))
                    AddGuardLine(line);
        panel.EndAction();
    }

    private IEnumerable<GuardLine> GuardMessages(BattleState state, CombatCatalog? cat, bool settledOnly = false)
    {
        foreach (bool mine in new[] { true, false })
        {
            var sp = state.ActiveOf(mine);
            if (sp is null || sp.Died) continue;
            foreach (var guard in sp.Guards.OrderBy(g => sp.PanelSkillSlot(g.SkillId) switch
                { -1 => int.MaxValue, var slot => slot }).ThenBy(g => g.SkillId))
            {
                // 鸣钟的连段和已收七控尾分别有专项证据，防控摘要仍独立读取原状态。
                // 气蕴的每次防控结算由规则层统一交付，包括归零的那次。
                // 审判剑气的血脉倒数只进防控摘要，不逐回合刷正文。
                if (guard.Permanent || guard.SkillId is 2997 or CombatRules.QiYunSkill or FieldResourceMechanics.SwordGuardSource) continue;
                var key = (state.Round, Owner: mine ? state.MyUin : state.RivalUin, Index: (byte)sp.Index, guard.SkillId);
                // 这一轮已收到该技能但段数未确认。防控剩余时间不能证明连段已发动。
                bool independentSeaGuard = guard.SkillId == MorpheusMechanics.Sea && guard.StartedAtRound > 0
                    && guard.StartedAtRound < state.Round && TimedEffectBroadcastPolicy.GuardPhase(guard) > 0;
                if (independentSeaGuard ? _reportedSeaGuards.Contains(key)
                    : _reportedSkills.Contains(key) || _reportedUnknownTimedSkills.Contains(key)) continue;
                // 只有本轮实际带出的来源才能跟随出招；旧快照的剩余读数仍在原回合尾交付。
                if (settledOnly && (guard.ElapsedTurns <= 0 || guard.Permanent)) continue;
                string side = mine ? "我方" : "对方";
                if (guard.ElapsedTurns > 0 && !guard.Permanent)
                {
                    // 被打断的来源本轮未结算，不能重复播上轮“第N回合”。
                    if (guard.LastSettledRound != state.Round) continue;
                    int phase = TimedEffectBroadcastPolicy.GuardPhase(guard);
                    if (phase > 0)
                    {
                        var kind = TimedEffectBroadcastPolicy.GuardUsesChainNumber(guard.SkillId)
                            ? BroadcastContinuationKind.ContinuousSkill : BroadcastContinuationKind.ImplicitSettlement;
                        if (kind == BroadcastContinuationKind.ImplicitSettlement)
                        {
                            if (!independentSeaGuard && _timedEffects.IsPrimarySkill(key.Round, key.Owner, key.Index, guard.SkillId)) continue;
                            phase = _timedEffects.SettlementNumber(key.Round, key.Owner, key.Index, guard.SkillId, phase);
                        }
                        string text = ContinuationLine(mine, guard.Skill, phase, kind, out var count,
                            includeGuardLabel: guard.SkillId is NightKingMechanics.Flame or MorpheusMechanics.Sea or 2528);
                        yield return new(key, text, ContinuationSection(kind), count,
                            new(mine, Skill: new(key.Owner, key.Index, key.SkillId), SkillSlot: sp.PanelSkillSlot(key.SkillId)));
                    }
                }
                // 旧快照缺起点时只保留真实读数，不从剩余回合反推第几轮。
                else if (guard.CountdownUnknown) yield return new(key, $"{side}{ControlGuard.ShortScopeLabel(guard.Scope)}{ControlGuard.DurationLabel(guard)}");
                else if (guard.Turns > 0) yield return new(key, $"{side}{ControlGuard.ShortScopeLabel(guard.Scope)}剩{guard.Turns}回合");
            }
        }
    }

    private static int GuardTurns(BattleState state, bool mine) => state.ActiveOf(mine)?.Guards
        .Where(g => !g.Permanent&&g.Scope!="NonControl").Select(g => g.Turns).DefaultIfEmpty(0).Max() ?? 0;

    private static GuardReadout ReadGuard(BattleState state)
    {
        static string Side(SpiritState? pet)
        {
            if (pet is null || pet.Died) return "无";
            var guard = pet.Guards.Where(g => !g.Permanent&&g.Scope!="NonControl").OrderByDescending(g => g.CountdownUnknown)
                .ThenByDescending(g => g.Turns).FirstOrDefault();
            return guard is null ? "无" : ControlGuard.DurationLabel(guard);
        }
        return new(Side(state.MyActive), Side(state.RivalActive));
    }
    private void ObserveGuardReadout(uint round, GuardReadout readout)
    {
        if (_guardReadoutRound is { } previous && round < previous) return;
        if (_guardReadoutRound != round) { _guardReadoutRound = round; _guardSawSymbol = false; }
        _guardSawSymbol |= readout.Symbol;
    }
    private void DeliverGuardReadout(uint round, GuardReadout readout)
    {
        _guardDeliveredRound = round; _guardDeliveredKey = readout.Key;
    }
    private bool UpdateGuardReadout(uint round, GuardReadout readout, bool afterFlush)
    {
        if (!ShowGuard || _guardReadoutRound != round || !_guardSawSymbol
            || _guardDeliveredRound is { } delivered && round < delivered
            || _guardDeliveredRound == round && _guardDeliveredKey == readout.Key
            || _guardDeliveredRound != round && !afterFlush) return false;
        // 只更正本轮已经涉及永久/计时未定的快照；旧纯有限回合仍保持一次输出与原时序。
        static string Label(string value) => value is "永久" or "未定" or "无" ? value : value + "回合";
        EnsureRound(round);
        Add($"{(ShowExtras ? "防控修正：" : "[防控更新] ")}我方 {Label(readout.Mine)}  ｜  对方 {Label(readout.Rival)}",
            roundPrefix: false, section: BattleReportContent.Guard);
        _guardRound = round;
        DeliverGuardReadout(round, readout);
        return true;
    }

    private static string PetName(IReadOnlyList<SpiritState> list, byte index, CombatCatalog? cat)
    {
        foreach (var s in list)
        {
            if (s.Index != index) continue;
            var name = cat?.Spirit(s.Id)?.Name;
            return string.IsNullOrEmpty(name) ? $"#{s.Id}" : name;
        }
        return $"#{index}";
    }

    public void DelayNotice(uint round, int count)
    {
        EnsureRound(round);
        Add($"[卡秒] 检测到对方卡秒（本局第 {count} 次）", section: BattleReportContent.Delay);
    }

    internal void DelaySummary(int count) => Add($"[卡秒] 本局累计 {count} 次", section: BattleReportContent.Delay);

    /// <summary>手工补一行（调试 / 系统提示用）。</summary>
    public void Note(string line)
    {
        if (!string.IsNullOrEmpty(line)) Add(line);
    }

    // 只在同一行动内排列已确认的结算行。对方出招、换宠和依赖特定事件的提示都是边界。
    private sealed class PanelOrder(BattleBroadcast report) : IDisposable
    {
        internal (uint Owner, SpiritState Pet, uint ActiveSkill)? Source;
        private readonly List<(int Slot, int Round, string Text, BattleReportContent Section, TextRange Count, TextRange StatusSuffix, OrderSlot? Order, SettlementSource? Settlement)> _lines = [];
        internal void Queue(int slot, string line, BattleReportContent section, TextRange count, TextRange statusSuffix, OrderSlot? order, SettlementSource? settlement) =>
            _lines.Add((slot, report.Round, line, section, count, statusSuffix, order, settlement));
        internal void Flush()
        {
            if (_lines.Count == 0) return;
            var lines = _lines.OrderBy(l => l.Slot).ToArray();
            _lines.Clear();
            foreach (var line in lines)
                report.Append(line.Round, line.Text, true, line.Section, line.Count, line.StatusSuffix, false, line.Order, line.Settlement);
        }
        internal void EndAction() { Source = null; Flush(); }
        public void Dispose()
        {
            report._panelOrder = null;
            Flush();
            if (!report._partialReport) report.FlushItemSettlements();
            report.FlushSkillReleases();
        }
    }
    private PanelOrder? _panelOrder;
    internal IDisposable? BeginPanelOrder() => _panelOrder = ShowExtras ? new(this) : null;
    private int PanelSlot(uint owner, byte index, uint skill) =>
        _panelOrder?.Source is { } source && source.Owner == owner && source.Pet.Index == index && source.ActiveSkill != skill
            ? source.Pet.PanelSkillSlot(skill) : -1;

    private void Add(string line, bool roundPrefix = true, BattleReportContent section = BattleReportContent.None,
        TextRange count = default, TextRange statusSuffix = default, bool completesBattle = false, int panelSlot = -1,
        OrderSlot? orderSlot = null, SettlementSource? settlement = null)
    {
        if (panelSlot >= 0 && _panelOrder is { } panel)
        {
            // 仅混合技能需要把来源带出面板排序队列，用于同回合连段覆盖。
            panel.Queue(panelSlot, line, section, count, statusSuffix, orderSlot,
                settlement is { } effect && CanHaveCombo(effect.Skill) ? effect : null);
            return;
        }
        _panelOrder?.Flush();
        Append(Round, line, roundPrefix, section, count, statusSuffix, completesBattle, orderSlot, settlement);
    }

    private void Append(int round, string line, bool roundPrefix, BattleReportContent section, TextRange count,
        TextRange statusSuffix, bool completesBattle, OrderSlot? orderSlot, SettlementSource? settlement = null)
    {
        if (settlement is { } source && _roundCombos.Contains(((uint)round, source))) return;
        // 分包先送旧结算时，只暂存播报行。主动到齐后按原顺序交付，宠物状态照常更新。
        if (_partialReport && (_pendingReportRows.Count > 0 || settlement is { } skill &&
            (CanHaveCombo(skill.Skill) || !_timedEffects.HasPrimarySkill((uint)round, skill.Owner, skill.Index))))
        {
            _pendingReportRows.Enqueue(((uint)round, settlement, hide =>
            {
                if (!hide) AppendConfirmed(round, line, roundPrefix, section, count, statusSuffix, completesBattle, orderSlot);
            }));
            return;
        }
        AppendConfirmed(round, line, roundPrefix, section, count, statusSuffix, completesBattle, orderSlot);
    }

    private void AppendConfirmed(int round, string line, bool roundPrefix, BattleReportContent section, TextRange count,
        TextRange statusSuffix, bool completesBattle, OrderSlot? orderSlot, int statusBefore = 0, int statusAfter = 0)
    {
        // 回合初可确定的引雪减疗保留格位，其他实收引雪回执保留原位。两者都不占出手顺位。
        if (section == BattleReportContent.Implicit && orderSlot is { Active: false, AfterCasterAction: false, Skill.Skill: MoonFluxMechanics.Snow })
            orderSlot = null;

        // 雪莉使用道具后的独立回执和补报都已定好次数，按技能格排列。
        if (section == BattleReportContent.Implicit && count.Length > 0 && orderSlot is { Skill: { } skill } order
            && _roundInaction is { } turn && turn.Round == round
            && (order.Mine ? turn.Mine : turn.Rival).ShirleyUsingItem is { } pet && pet.Index == skill.Index)
        {
            int slot = pet.PanelSkillSlot(skill.Skill);
            if (slot >= 0)
            {
                if (turn.ItemSettlements is { Count: > 0 } group && group[0].Order.Mine != order.Mine)
                    FlushItemSettlements();
                (turn.ItemSettlements ??= []).Add((slot, line, count, statusSuffix, order));
                return;
            }
        }
        FlushItemSettlements();
        WriteConfirmed(round, line, roundPrefix, section, count, statusSuffix, completesBattle, orderSlot, statusBefore, statusAfter);
    }

    private void FlushItemSettlements()
    {
        if (_roundInaction is not { ItemSettlements: { } lines } turn) return;
        turn.ItemSettlements = null;
        foreach (var row in lines.OrderBy(row => row.Slot))
            WriteConfirmed((int)turn.Round, row.Text, true, BattleReportContent.Implicit, row.Count, row.StatusSuffix, false, row.Order);
    }

    private void WriteConfirmed(int round, string line, bool roundPrefix, BattleReportContent section, TextRange count,
        TextRange statusSuffix, bool completesBattle, OrderSlot? orderSlot, int statusBefore = 0, int statusAfter = 0)
    {
        // 雪域的空技能头与望月回执、龙马的技能头与防控读数可报告同一笔。
        // 只合并本次已确认要显示的同宠、同轮和完全相同的文字，其他次数、效果和宠物各自保留。
        if (section == BattleReportContent.Implicit && count.Length > 0
            && orderSlot?.Skill is { Skill: MoonFluxMechanics.Oath or TimedEffectBroadcastPolicy.DragonHorse } source
            && !_shownSharedSettlements.Add(((uint)round, source, line))) return;
        int prefixLength = 0;
        if (ShowExtras && roundPrefix && round > 0)
        {
            string prefix = $"[Round-{round}] ";
            prefixLength = prefix.Length;
            line = prefix + line;
        }
        lock (_gate)
        {
            if (statusBefore > 0 && statusBefore <= _total) _statusPlacement.Add(_total + 1, (statusBefore, false));
            if (statusAfter > 0 && statusAfter <= _total) _statusPlacement.Add(_total + 1, (statusAfter, true));
            if (orderSlot is { AfterCasterAction: true } oldEffect)
                _orderRows.Add(_total + 1, (round, oldEffect)); // 只给面板排序，不能据此判定已行动或异常来源。
            else if (orderSlot is { } slot)
            {
                if (slot.Show) RegisterOrder(_total + 1, round, slot);
                if (_roundInaction is { Closed: false } turn && turn.Round == round)
                {
                    if (slot.Skill is { } skill) turn.SkillLines[skill] = _total + 1;
                    var side = slot.Mine ? turn.Mine : turn.Rival;
                    var other = slot.Mine ? turn.Rival : turn.Mine;
                    side.HasAction = true;
                    side.BeforeOpponent = 0;
                    if (other.HasAction && other.BeforeOpponent == 0) other.BeforeOpponent = _total + 1;
                }
            }
            _lines.Add(line);
            _lineRounds.Add(round);
            _lineFormats.Add(new(section, count, statusSuffix, prefixLength));
            if (completesBattle) _exportFinished = true;
            _total++;
            if (_lines.Count > MaxLines)
            {
                int drop = _lines.Count - MaxLines;
                for (int i = 0; i < drop; i++) _exportHistory.Add((_lineRounds[i], _lines[i]));
                _lines.RemoveRange(0, drop);
                _lineRounds.RemoveRange(0, drop);
                _lineFormats.RemoveRange(0, drop);
                _evicted += drop;
            }
        }
        Changed?.Invoke();
    }
}
