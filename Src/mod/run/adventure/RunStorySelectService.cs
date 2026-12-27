using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Run.Adventure;

/// <summary>故事选择列表的一行：故事定义 + 按全局持久条件求出的可玩状态 + 归属 Mod。</summary>
public sealed record RunStoryEntry(string Id, StoryDto Story, bool Playable, string ModId);

/// <summary>
/// 故事选择界面的数据服务：把故事列表、解锁条件求值与归属 Mod 解析收口到功能侧，
/// 界面只消费结果，不直接访问 <c>AppRoot.Services</c> 或内容注册表。
/// </summary>
public sealed class RunStorySelectService
{
    private readonly GameDefinitionRegistry _registry;
    private readonly IPersistentCondContext _conditionContext;

    public RunStorySelectService(GameDefinitionRegistry registry, IPersistentCondContext conditionContext)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(conditionContext);
        _registry = registry;
        _conditionContext = conditionContext;
    }

    public IReadOnlyList<RunStoryEntry> ListStories()
    {
        var entries = new List<RunStoryEntry>();
        foreach (var (id, story) in _registry.Store.Stories.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var playable = EvaluatePlayable(story);
            var modId = _registry.TryGetOwnerModId(EContentCategory.Story, id, out var owner) ? owner : "?";
            entries.Add(new RunStoryEntry(id, story, playable, modId));
        }

        return entries;
    }

    private bool EvaluatePlayable(StoryDto story)
    {
        if (story.Unlock is not { } unlock || unlock.ValueKind == JsonValueKind.Null)
            return true;

        var registry = ConditionDomains.Persistent;
        if (!ConditionParser.TryParse<IPersistentCondContext>(
                unlock, registry, $"story:{story.Id}", out var expr, out _) || expr is null)
        {
            return false;
        }

        return ConditionEvaluator.Pass(expr, _conditionContext, registry);
    }
}
