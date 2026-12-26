namespace Tianji.Core.Combat;

public sealed partial class BattleBroadcast
{
    private int RoundAt(int position)
    {
        int lastEvicted = _total - _lines.Count;
        return position > lastEvicted ? _lineRounds[position - lastEvicted - 1]
            : _exportHistory[position - lastEvicted + _exportHistory.Count - 1].Round;
    }

    private int BeforeRound(int position)
    {
        int first = _total - _lines.Count - _exportHistory.Count;
        int round = RoundAt(position);
        while (position > first + 1 && RoundAt(position - 1) == round) position--;
        return position - 1;
    }

    // first 为已读的源行位置。冻结画面和增量读取都不使用 end 之后才收到的动作。
    private IEnumerable<int> DisplayRows(int first, int end)
    {
        if (first >= end) yield break;
        int start = BeforeRound(first + 1);
        while (start < end)
        {
            int round = RoundAt(start + 1), last = start + 1;
            while (last < end && RoundAt(last + 1) == round) last++;
            var positions = OrderedSkills(start, last);
            if (_statusPlacement.Count > 0 && positions.Any(_statusPlacement.ContainsKey))
            {
                var ranks = positions.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i);
                positions = positions.OrderBy(p => _statusPlacement.TryGetValue(p, out var place)
                    ? ranks.GetValueOrDefault(place.Anchor, ranks[p]) : ranks[p])
                    .ThenBy(p => _statusPlacement.TryGetValue(p, out var place) ? (place.After ? 1 : -1) : 0).ToList();
            }
            foreach (int position in positions)
                if (position > first) yield return position;
            start = last;
        }
    }

    internal void RenderSealSettlement(ContinuationEffectNotice notice, BattleState state, CombatCatalog? cat)
    {
        _panelOrder?.Flush();
        FlushItemSettlements();
        lock (_gate)
        {
            int before = _total;
            RenderContinuationEffect(notice, state, cat);

            bool mine = notice.OwnerUin == state.MyUin;
            // 原施加者已离场或阵亡时，保留回合末的位置，等当前在场的替补技能结算完。
            if (_total != before + 1 || state.ActiveOf(mine) is not { Died: false } pet ||
                pet.Index != notice.SourceIndex) return;
            int slot = pet.PanelSkillSlot(notice.SkillId);
            if (slot < 0) return;

            var rows = OrderedSkills(BeforeRound(_total), before)
                .Where(position => _orderRows.TryGetValue(position, out var row) &&
                    row.Slot.Skill is { } skill && skill.Owner == notice.OwnerUin && skill.Index == notice.SourceIndex)
                .ToArray();
            int active = Array.FindLastIndex(rows, position => _orderRows[position].Slot.Active);
            int next = rows.Skip(active + 1).FirstOrDefault(position =>
                _orderRows[position].Slot.SkillSlot > slot && !_orderRows[position].Slot.AtDefeat);
            if (next > 0) _statusPlacement[_total] = (next, false);
            else if (rows.Length > 0) _statusPlacement[_total] = (rows[^1], true);
        }
    }

    private List<int> OrderedSkills(int first, int last)
    {
        var rows = new List<int>(last - first);
        List<int>? casterEffects = null;
        int run = first + 1;
        bool afterItem = false;
        (byte Pet, bool Active) mine = default, rival = default;
        for (int p = run; p <= last; p++)
        {
            // 用药后的实收动作和结算按位置显示，只允许下方调整同宠相邻结算的技能格顺序。
            if (!_orderRows.TryGetValue(p, out var row) || row.Slot.Skill is not { } skill || row.Slot.AtEvent
                || row.Slot.AfterCasterAction || afterItem)
            {
                if (row.Slot.AfterCasterAction) (casterEffects ??= []).Add(p);
                afterItem |= row.Slot.ItemIndex != 0;
                Flush(p); rows.Add(p); run = p + 1;
                continue;
            }
            ref var side = ref (row.Slot.Mine ? ref mine : ref rival);
            if (side.Pet != 0 && (side.Pet != skill.Index || side.Active && row.Slot.Active))
                Flush(p);
            side = (skill.Index, side.Active || row.Slot.Active);
        }
        Flush(last + 1);
        // 205121 R8：先报对手打击、中剧毒和白马用药，再按白马的技能格排列两条旧效果。
        // 只认同回合本侧的实际行动。换宠、换了施放者或本宠没行动时保留原位。
        if (casterEffects is not null)
            foreach (int effect in casterEffects)
            {
                var slot = _orderRows[effect].Slot;
                if (slot.Skill is not { } source) continue;
                int actionAt = rows.FindIndex(p => _orderRows.TryGetValue(p, out var row)
                    && row.Slot.Active && row.Slot.Mine == slot.Mine);
                int from = rows.IndexOf(effect);
                if (actionAt <= from) continue;
                var action = _orderRows[rows[actionAt]].Slot;
                if (action.Skill?.Index != source.Index && action.ItemIndex != source.Index) continue;
                rows.RemoveAt(from);
                rows.Insert(actionAt, effect);
            }
        // 绑定对方动作的结算不能跨过那次动作。已经并排、同属一只宠物的效果仍按本宠四格显示。
        // 击倒、未知技能格和新一次主动都结束这次排列。
        int group = 0;
        SettlementSource? previous = null;
        for (int i = 0; i <= rows.Count; i++)
        {
            SettlementSource? current = i < rows.Count && _orderRows.TryGetValue(rows[i], out var row)
                && row.Slot is { Active: false, AtDefeat: false, SkillSlot: >= 0 } ? row.Slot.Skill : null;
            if (current is null || previous?.Owner != current.Value.Owner || previous.Value.Index != current.Value.Index)
            {
                SortSlots(group, i);
                group = current is null ? i + 1 : i;
            }
            previous = current;
        }
        return rows;

        void Flush(int until)
        {
            if (until == run + 1) rows.Add(run);
            else if (until > run)
            {
                // 按已播的主动动作排技能；没有主动技能行的一侧保留结算位置和格位。
                var sides = Enumerable.Range(run, until - run).GroupBy(p => _orderRows[p].Slot.Mine);
                foreach (var side in sides.OrderBy(group =>
                    group.FirstOrDefault(p => _orderRows[p].Slot.Active, group.First())))
                {
                    rows.AddRange(side.Where(p => _orderRows[p].Slot.Active));
                    int pending = rows.Count;
                    foreach (int p in side.Where(p => !_orderRows[p].Slot.Active))
                    {
                        if (_orderRows[p].Slot.SkillSlot < 0)
                        {
                            SortSlots(pending, rows.Count);
                            rows.Add(p);
                            pending = rows.Count;
                        }
                        else rows.Add(p);
                    }
                    SortSlots(pending, rows.Count);
                }
            }
            run = until;
            mine = rival = default;
        }

        void SortSlots(int from, int until)
        {
            if (until - from < 2) return;
            // 同格可同时有连段和结算，保留该技能原有先后。格位缺失也保留实收位置。
            rows.Sort(from, until - from, Comparer<int>.Create((a, b) =>
            {
                int slot = _orderRows[a].Slot.SkillSlot.CompareTo(_orderRows[b].Slot.SkillSlot);
                return slot == 0 ? a.CompareTo(b) : slot;
            }));
        }
    }
}
