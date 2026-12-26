using System.Text.Json;

namespace Tianji.Core.Combat;

/// <summary>按自然轮保留已读块。整块重发不二算，同一包中的等值块仍各有独立位置。</summary>
internal sealed class MarkRoundReceipts
{
    private readonly Dictionary<(byte Tag, string Body), int> _seen = new();
    private uint _round;

    public void Reset()
    {
        _seen.Clear();
        _round = 0;
    }

    public IEnumerable<(FightBlock Block, int Order)> Read(FightResult result)
    {
        if (result.Round < _round) yield break;
        if (result.Round != _round)
        {
            _seen.Clear();
            _round = result.Round;
        }

        var occurrences = new Dictionary<(byte, string), int>();
        int order = 0;
        foreach (var block in result.Blocks)
        {
            if (block.Value is AttackResInfo) order++;
            else if (block.Value is not BuffAffect) continue;
            var key = (block.Tag, JsonSerializer.Serialize(block.Value));
            int n = occurrences[key] = occurrences.GetValueOrDefault(key) + 1;
            if (_seen.GetValueOrDefault(key) >= n) continue;
            _seen[key] = n;
            yield return (block, order);
        }
    }
}
