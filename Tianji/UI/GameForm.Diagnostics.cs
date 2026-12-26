using Tianji.Core.Combat;
using Tianji.Core.Diag;
using static Tianji.Core.Diag.ClientDiagnostics;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private int? _lastOwnCardDiagnostic, _lastRivalCardDiagnostic;
    private long _boundBattleUiVersion;

    private void RecordBattlePresentation()
    {
        if (!ClientDiagnostics.Enabled || _battle is not { ReplayActive: false } ||
            _snap is not { } snapshot || (!snapshot.InBattle && !snapshot.Urgent) ||
            snapshot.Version != _boundBattleUiVersion ||
            _liveBroadcast is not { Visible: true } report || _liveLineup is not { Visible: true }) return;
        var displayed = report.DisplayedPosition;
        Record("battle_live_ui", Fields(("snapshot", snapshot.Version), ("generation", snapshot.BroadcastGeneration),
            ("round", snapshot.State.Round), ("reportRevision", snapshot.BroadcastRevision),
            ("shownReportGeneration", displayed.Generation), ("shownReportRevision", displayed.Revision),
            ("snapshotToUpdateMs", Math.Max(0L, Environment.TickCount64 - snapshot.CapturedAtMs))));
    }

    private void RecordCardDiagnostics(BattleSnapshot snapshot, CardVm[] mine, CardVm[]? rival)
    {
        if (!ClientDiagnostics.Enabled || SnapshotMode || _battle is not { ReplayActive: false }) return;
        if (!snapshot.InBattle && !(snapshot.Urgent && snapshot.State.Finished != 0))
        {
            _lastOwnCardDiagnostic = _lastRivalCardDiagnostic = null;
            return;
        }
        try
        {
            RecordSide(mine, snapshot.State.MySpirits, 1, ref _lastOwnCardDiagnostic);
            if (rival is not null) RecordSide(rival, snapshot.State.RivalSpirits, 2, ref _lastRivalCardDiagnostic);
        }
        catch { /* Diagnostics cannot block a display refresh. */ }

        void RecordSide(CardVm[] cards, List<SpiritState> spirits, int side, ref int? last)
        {
            var hash = new HashCode();
            var avatars = new string?[cards.Length];
            hash.Add(snapshot.BroadcastGeneration);
            hash.Add(snapshot.State.Round);
            for (int i = 0; i < cards.Length; i++)
            {
                var card = cards[i];
                avatars[i] = card.Icon;
                hash.Add(spirits[i].Id);
                hash.Add(avatars[i], StringComparer.Ordinal);
                hash.Add(card.Hp, StringComparer.Ordinal);
                hash.Add(card.Highlight);
                hash.Add(card.AvatarStatus.Count);
                foreach (var item in card.AvatarStatus) hash.Add(item.Icon, StringComparer.Ordinal);
                foreach (string pp in card.Pp) hash.Add(pp, StringComparer.Ordinal);
                foreach (var badge in card.Badges)
                {
                    hash.Add(badge.Key, StringComparer.Ordinal);
                    hash.Add(badge.Count, StringComparer.Ordinal);
                    hash.Add(badge.Icon, StringComparer.Ordinal);
                    hash.Add(badge.HoverOnly);
                }
            }
            int signature = hash.ToHashCode();
            if (last == signature) return;
            last = signature;
            var display = cards.Select((card, index) =>
            {
                var badges = card.Badges.Take(24).Select(badge => Fields(
                    ("key", SafeMarkKey(badge.Key, badge.Icon)), ("count", badge.Count), ("iconReady", badge.Icon is not null),
                    ("hoverOnly", badge.HoverOnly), ("standalone", badge.ShowIcon))).ToArray();
                uint species = spirits[index].Id;
                string? avatar = avatars[index];
                return Fields(("slot", spirits[index].Index), ("species", species <= ushort.MaxValue ? species : 0),
                    ("hp", spirits[index].Hp), ("maxHp", spirits[index].MaxHp),
                    ("highlighted", card.Highlight), ("ppText", card.Pp.ToArray()),
                    ("avatarReady", avatar is not null), ("avatarFile", SafeAvatarFile(avatar)), ("badges", badges),
                    ("avatarStatus", card.AvatarStatus.Select(x => SafeMarkKey(null, x.Icon)).ToArray()));
            }).ToArray();
            Record("battle_cards", Fields(("generation", snapshot.BroadcastGeneration), ("round", snapshot.State.Round),
                ("snapshot", snapshot.Version), ("side", side), ("cards", display)));
        }
    }

    private static string? SafeAvatarFile(string? path)
    {
        var file = Path.GetFileName(path);
        if (file is null || !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        var stem = file.AsSpan(0, file.Length - 4);
        if (stem.EndsWith("-", StringComparison.Ordinal)) stem = stem[..^1];
        return uint.TryParse(stem, System.Globalization.NumberStyles.None, null, out _) ? file : null;
    }

    private static string? SafeMarkKey(string? key, string? icon)
    {
        if (key is null && icon is not null) key = Path.GetFileNameWithoutExtension(icon);
        return key is not null && MarkIcons.All.ContainsKey(key) ? key : null;
    }
}
