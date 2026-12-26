using System.Text.Json;
using Tianji.Core.Replay;

namespace Tianji.Core.Combat;

public static class HtmlClientState
{
    public sealed record Recording(string Name, long Bytes);

    public static JsonElement Read(bool? signedIn, BattleSnapshot? snapshot, IEnumerable<Recording> recordings)
    {
        object Pet(SpiritState pet) => new
        {
            slot = pet.Index, species = pet.Id,
            hp = pet.MaxHp == 0 ? (ushort?)null : pet.Hp,
            maxHp = pet.MaxHp == 0 ? (ushort?)null : pet.MaxHp,
            pp = Enumerable.Range(0,4).Select(pet.KnownPpAt).ToArray(),
            healingRate = pet.HealingRate
        };
        return JsonSerializer.SerializeToElement(new
        {
            schema = 1, login = new {signedIn},
            team = snapshot?.State.MySpirits.Select(p => Pet(snapshot.CardPet(snapshot.State.MyUin, p))),
            battle = snapshot == null ? null : new {snapshot.Version,snapshot.InBattle,snapshot.State.Round,
                opponentTeam = snapshot.State.RivalSpirits.Select(p => Pet(snapshot.CardPet(snapshot.State.RivalUin, p)))},
            replays = recordings.Select(r=>new {name = Path.GetFileName(r.Name),bytes = r.Bytes})
        }, ClientNativeServices.Json);
    }

    internal static JsonElement FromArchive(string path)
    {
        var replay = new BattleReplay();
        var recording = new FileInfo(path);
        foreach (var frame in ReplayArchive.Read(recording.FullName))
        {
            replay.Clock = () => frame.Timestamp ?? frame.Ordinal;
            replay.Feed(frame.Cmd,frame.Body,frame.Sent);
        }
        var files = recording.Directory!.EnumerateFiles().Where(f =>
            f.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase) ||
            f.Extension.Equals(".tjr", StringComparison.OrdinalIgnoreCase)).OrderBy(f=>f.Name,StringComparer.Ordinal)
            .Select(f=>new Recording(f.Name,f.Length));
        return Read(null,replay.Snapshot,files);
    }
}
