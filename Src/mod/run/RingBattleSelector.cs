using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;

namespace KemoCard.Mod.Run;

/// <summary>按故事与环派生固定随机流；同种子读档/重试不会重抽战斗。</summary>
public static class RingBattleSelector
{
    public static BattleDto Select(
        GameDefinitionRegistry definitions,
        string storyId,
        int ring,
        int runSeed,
        IReadOnlySet<string>? experiencedBattleIds = null)
    {
        if (!definitions.Store.TryGetStory(storyId, out var story) || story.RingBattlePools.Count == 0)
            throw new InvalidOperationException($"故事 '{storyId}' 尚未配置环战斗池。");
        var pool = story.RingBattlePools.SingleOrDefault(pool => pool.Ring == ring);
        if (pool is null || pool.Battles.Count == 0)
            throw new InvalidOperationException($"故事 '{storyId}' 的第 {ring} 环没有战斗池。");
        var entries = pool.Battles.OrderBy(entry => entry.BattleId, StringComparer.Ordinal).ToArray();
        if (experiencedBattleIds is { Count: > 0 })
        {
            var fresh = entries.Where(entry => !experiencedBattleIds.Contains(entry.BattleId)).ToArray();
            if (fresh.Length > 0)
                entries = fresh;
        }
        var total = entries.Aggregate(0, (sum, entry) => checked(sum + entry.Weight));
        if (entries.Any(entry => entry.Weight < 1))
            throw new InvalidOperationException("战斗池权重必须大于零。");
        var roll = new HostRng(runSeed, $"run.battle.{storyId}.r{ring}").NextInt(0, total);
        foreach (var entry in entries)
        {
            roll -= entry.Weight;
            if (roll < 0)
                return definitions.Store.Battles[entry.BattleId];
        }
        throw new InvalidOperationException("战斗池抽取失败。");
    }
}