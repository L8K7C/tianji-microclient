namespace Tianji.Core.Combat;

/// <summary>确认本次结算中的战败。只有在场宠物战败才截断续段，动作序号与播报采集层一致。</summary>
internal sealed class ContinuationCutoff
{
    internal readonly record struct Death(int Block, int Order, AttackResInfo? Action, BuffAffect? Buff, uint Uin, byte Index, bool OnField = true);
    private readonly record struct Receipt(object Effect, int Slot, bool Team);
    private HashSet<Receipt>? _revived;
    private Death? _first;
    private List<Death>? _defeats;
    internal IReadOnlyList<Death> Defeats => _defeats is null ? Array.Empty<Death>() : _defeats;
    internal int? TeamDefeatOrder { get; private set; }
    internal bool TeamDefeated => TeamDefeatOrder.HasValue;
    private HashSet<int>? _unreachedHeads;
    internal bool UnreachedHead(int order) => _unreachedHeads?.Contains(order) == true;
    private (uint Owner, byte Index, uint ActiveSkill, ushort[] Skills, int ActiveOrder, int LastSlot)? _panel;
    private HashSet<(uint Owner, byte Index)>? _actedBeforeStatus;
    internal bool ActedBeforeFinalStatus(uint owner, byte index) => _actedBeforeStatus?.Contains((owner, index)) == true;

    // 同一在场宠的主动招之后，独立持续效果按面板从左到右结算。
    // 只有致死续段和待结算来源均有唯一槽位时才据此补缺头。
    internal bool? BeforeLethalSlot(uint owner, byte index, uint skill)
    {
        if (_panel is not { } panel || owner != panel.Owner || index != panel.Index || skill == panel.ActiveSkill)
            return null;
        int slot = SpiritState.PanelSkillSlot(panel.Skills, skill);
        return slot < 0 || slot == panel.LastSlot ? null : slot < panel.LastSlot;
    }

    internal bool Interrupted => _first.HasValue;
    internal bool Recovered(object effect, int slot, bool team = false) =>
        _revived?.Contains(new(effect, slot, team)) == true;

    internal bool AllowsCast(int order, uint owner, byte slot, uint skill) =>
        !UnreachedHead(order) && (_first is not { } end || order < end.Order || end.Block > 0 && order == end.Order &&
        end.Action is { } action && owner == action.OffenseId && slot == action.OffenseIndex && skill == action.SkillId);

    internal bool AllowsNotice(ContinuationEffectNotice notice)
    {
        if (notice.AfterOrder >= TeamDefeatOrder)
        {
            // 191641 R8：武圣自身的般若回血与对手全灭在同一招内，播在战败行之前。
            return notice.SkillId is 3697 or TimedEffectBroadcastPolicy.FlowerSeeking && notice.AfterOrder == TeamDefeatOrder
                && _first is { Action: { } hit } defeat && defeat.Order == notice.AfterOrder
                && defeat.Uin != notice.OwnerUin && ReferenceEquals(notice.CutoffCause, hit)
                && (notice.SkillId != TimedEffectBroadcastPolicy.FlowerSeeking || hit.OffenseId == notice.OwnerUin
                    && hit.OffenseIndex == notice.SourceIndex);
        }
        // 离场虚弱和亡灵续曲只跟随施放者本次真实阵亡；普通阵亡尾不进入播报和扣次。
        if (notice.OnDeath)
            return !TeamDefeated && notice.SkillId is (TimedEffectBroadcastPolicy.FireWeakness
                or TimedEffectBroadcastPolicy.ShirleyFog or ContinuationMechanics.Requiem)
                && _first is { Block: > 0 } first && notice.AfterOrder == first.Order
                && Defeats.Any(d => d.OnField && d.Order == notice.AfterOrder && d.Uin == notice.OwnerUin && d.Index == notice.SourceIndex);
        if (_first is not { } end || notice.Permanent) return true;
        if (_panel is { } panel && notice.AfterOrder >= panel.ActiveOrder && notice.AfterOrder <= end.Order
            && notice.ReceiptBuff is null && notice.CutoffCause is null && notice.CutoffTarget is null
            && !notice.IsExpiry && notice.Kind == BroadcastContinuationKind.ImplicitSettlement
            && BeforeLethalSlot(notice.OwnerUin, notice.SourceIndex, notice.SkillId) is bool reached)
            return reached;
        if (notice.AfterOrder < end.Order) return true;
        if (end.Block == 0 || notice.AfterOrder != end.Order) return false;
        if (notice.ReceiptBuff is { } receipt) return ReferenceEquals(receipt, end.Buff) || _priorBuffs?.Contains(receipt) == true;
        // 结算正是由这一块（致死块/同一异常块）触发的，属于“致死当块已结算”，保留这一次。
        if (notice.CutoffCause is { } cause) return ReferenceEquals(cause, end.Action) || ReferenceEquals(cause, end.Buff);
        // 绑定原目标的窗口：原目标在当块真正阵亡，这一轮的到期结算保留。
        if (notice.CutoffTarget is { } bound) return bound.Uin == end.Uin && bound.Index == end.Index;
        if (ActedBeforeFinalStatus(notice.OwnerUin, notice.SourceIndex)) return true;
        return AllowsCast(notice.AfterOrder, notice.OwnerUin, notice.SourceIndex, notice.SkillId);
    }

    private HashSet<BuffAffect>? _priorBuffs;

    internal static ContinuationCutoff Read(BattleState state, FightResult frame, CombatModel? model = null)
    {
        var cutoff = new ContinuationCutoff();
        if (!frame.Blocks.Any(block => block.Value switch
            {
                AttackResInfo head => head.AttackAffects.Any(f =>
                    f.HpVar.HpLeft == 0 && (f.HasHpReceipt())
                    || f.HasAllHp && f.AllSpiritsHp.Contains((ushort)0)),
                BuffAffect buff => HasZero(buff),
                _ => false
            })) return cutoff;
        var fields = new Dictionary<uint, int> { [state.MyUin] = state.MyActiveIndex, [state.RivalUin] = state.RivalActiveIndex };
        var hp = new Dictionary<(uint, int), int>();
        var pending = new Dictionary<(uint, int), (Death Death, List<Receipt> Zeros)>();
        Dictionary<uint, int>? lastKnockouts = frame.CombatResInfo is { Finished: not 0 } ? new() : null;
        foreach (var pet in state.MySpirits) if (pet.Id != 0) hp[(state.MyUin, pet.Index)] = pet.Hp;
        foreach (var pet in state.RivalSpirits) if (pet.Id != 0) hp[(state.RivalUin, pet.Index)] = pet.Hp;
        int order = 0, block = 0;
        AttackResInfo? action = null;

        void Commit(Death death)
        {
            (cutoff._defeats ??= []).Add(death);
            if (!death.OnField) return;
            if (cutoff._first is not { } first || death.Block < first.Block) cutoff._first = death;
        }
        void Observe(uint uid, int index, int value, object effect, bool team = false)
        {
            var key = (uid, index);
            if (!hp.TryGetValue(key, out int before)) return;
            if (!team && model?.DedupDeath == true && before == 0 &&
                effect is AttackAffect { HpVar: { HitTimes: > 0, HpV: <= 0 } }) return;
            hp[key] = value;
            if (lastKnockouts is not null && before > 0 && value == 0) lastKnockouts[uid] = order;
            if (value > 0)
            {
                if (pending.Remove(key, out var alive) && alive.Death.OnField)
                    (cutoff._revived ??= []).UnionWith(alive.Zeros);
                return;
            }
            if (before > 0)
                pending[key] = (new(block, order, action, effect as BuffAffect, uid, (byte)index, fields[uid] == index),
                    [new(effect, index, team)]);
            else if (pending.TryGetValue(key, out var dead))
                dead.Zeros.Add(new(effect, index, team));
        }
        void Buff(BuffAffect buff)
        {
            if (buff.HasHpReceipt())
                Observe(buff.Id, buff.Index, buff.HpVar.HpLeft, buff);
            if (buff.Other is { } other) Buff(other);
        }
        void Field(AttackResInfo head, uint uid)
        {
            int current = fields[uid];
            int next = model?.AttackActiveIndex(head, uid, current) ??
                (head.OffenseId == uid ? head.SkillType == 2 ? (int)head.SkillId : head.OffenseIndex :
                    head.DefenseId == uid ? head.DefenseIndex : current);
            if (current == next || !hp.ContainsKey((uid, next))) return;
            if (pending.Remove((uid, current), out var replaced)) Commit(replaced.Death);
            fields[uid] = next;
        }
        foreach (var item in frame.Blocks)
        {
            block++;
            if (item.Value is BuffAffect buff) { Buff(buff); continue; }
            if (item.Value is not AttackResInfo head) continue;
            action = head;
            order++;
            Field(head, state.MyUin);
            Field(head, state.RivalUin);
            foreach (var effect in head.AttackAffects)
            {
                if (effect.HasHpReceipt())
                    Observe(effect.Id, effect.Index, effect.HpVar.HpLeft, effect);
                if (effect.HasAllHp && effect.AllSpiritsHp.Count >= 6)
                    for (int i = 0; i < 6; i++) Observe(effect.Id, i + 1, effect.AllSpiritsHp[i], effect, team: true);
            }
        }
        foreach (var dead in pending.Values) Commit(dead.Death);
        if (cutoff._defeats is { Count: > 1 } defeats)
            cutoff._defeats = defeats.OrderBy(d => d.Block).ToList();
        if (lastKnockouts is not null)
            foreach (var (uid, at) in lastKnockouts)
                if (!hp.Any(kv => kv.Key.Item1 == uid && kv.Value > 0))
                    cutoff.TeamDefeatOrder = Math.Min(cutoff.TeamDefeatOrder ?? at, at);
        if (cutoff._first is { Buff: null, Action: { } killer } kill
            && killer.DefenseId == kill.Uin && killer.DefenseIndex == kill.Index && killer.OffenseId != kill.Uin)
        {
            var pet = BattleState.Find(killer.OffenseId == state.MyUin ? state.MySpirits : state.RivalSpirits, killer.OffenseIndex);
            int lastSlot = pet?.PanelSkillSlot(killer.SkillId) ?? -1;
            if (lastSlot >= 0 && pet is not null)
            {
                // 对方行动、换宠或独立异常均打断本组，不能把上一组的主动认作本次起点。
                var group = frame.Blocks.Take(kill.Block).Reverse().TakeWhile(b => b.Value is AttackResInfo a
                    && a.SkillType is 1 or 5 && a.OffenseId == killer.OffenseId && a.OffenseIndex == killer.OffenseIndex
                    && a.DefenseId == kill.Uin && a.DefenseIndex == kill.Index).Reverse().ToArray();
                if (group.Length >= 2 && group[0].Value is AttackResInfo { SkillType: 1 } first
                    && first.SkillId != killer.SkillId && pet.PanelSkillSlot(first.SkillId) >= 0
                    && !frame.Blocks.Take(kill.Block - group.Length).Any(b =>
                        b.Value is AttackResInfo { SkillType: >= 1 and <= 4 } earlier && earlier.OffenseId == first.OffenseId)
                    && (first.OffenseId != state.MyUin ||
                        model?.ContinuationActions.ConfirmedOtherSkill(frame.Round, first.OffenseIndex, first.SkillId) != true))
                {
                    int startOrder = kill.Order - group.Length + 1;
                    cutoff._panel = (killer.OffenseId, killer.OffenseIndex, first.SkillId,
                        (ushort[])pet.SkillIds.Clone(), startOrder, lastSlot);
                    // 无执行明细的同侧通知可提前到达。保留原序号供其它回执定位，但不据它推进右侧技能。
                    for (int i = 1; i < group.Length - 1; i++)
                        if (group[i].Value is AttackResInfo { SkillType: 5, IsMiss: false, AttackAffects.Count: 0 } head
                            && cutoff.BeforeLethalSlot(head.OffenseId, head.OffenseIndex, head.SkillId) == false)
                            (cutoff._unreachedHeads ??= []).Add(startOrder + i);
                }
            }
        }
        if (cutoff._first is { Buff: not null } boundary)
        {
            foreach (var earlier in frame.Blocks.Take(boundary.Block - 1))
                if (earlier.Value is BuffAffect b) (cutoff._priorBuffs ??= []).Add(b);
            // 实收的回合末烧伤、中毒、剧毒、寄生等扣血在技能之后。其后的换宠不算另一招。
            if (boundary.Buff is { BuffId: 3 or 5 or 6 or 9 or 10 or 12, HpVar.HpV: < 0 }
                && frame.CombatResInfo is not null && !frame.Blocks.Skip(boundary.Block).Any(b =>
                    b.Value is AttackResInfo { SkillType: 1 or 5 }))
                cutoff._actedBeforeStatus = frame.Blocks.Take(boundary.Block - 1).Select(b => b.Value)
                    .OfType<AttackResInfo>().Where(a => a.SkillType == 1).Select(a => (a.OffenseId, a.OffenseIndex)).ToHashSet();
        }
        return cutoff;
    }

    private static bool HasZero(BuffAffect buff) =>
        buff.HpVar.HpLeft == 0 && buff.HpVar.HitTimes > 0
        || buff.Other is { } other && HasZero(other);

    internal void AfterPreviousKnockout()
    {
        _first = new(0, 0, null, null, 0, 0);
        _panel = null;
        _unreachedHeads = null;
        _actedBeforeStatus = null;
    }

    internal FightResult ForContinuations(FightResult frame)
    {
        if (_first is not { } end) return frame;
        var view = frame.CopyMetadata();
        view.Blocks.AddRange(frame.Blocks.Take(end.Block));
        // 离场仍须结束原受术者的窗口。同包先换下又换回也不能续上旧效果。
        view.Blocks.AddRange(frame.Blocks.Skip(end.Block).Where(b =>
            b.Value is AttackResInfo { SkillType: CombatSession.SkillTypeChangeSpirit }));
        return view;
    }
}
