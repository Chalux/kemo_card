namespace KemoCard.Frame.Condition;

public static class ConditionEvaluator
{
    private const int MaxDepth = 64;

    /// <summary>仅判断通过与否，短路求值，不生成提示和叶子报告。</summary>
    public static bool Pass<TContext>(ConditionNode root, TContext context, ConditionRegistry<TContext> registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return EvalNode(root, context, registry, null, 0);
    }

    public static ConditionEvalResult Evaluate<TContext>(
        ConditionNode root,
        TContext context,
        ConditionRegistry<TContext> registry)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(registry);

        var leaves = new List<LeafResult>();
        var passed = EvalNode(root, context, registry, leaves, depth: 0);
        return new ConditionEvalResult { Passed = passed, Leaves = leaves };
    }

    private static bool EvalNode<TContext>(
        ConditionNode node,
        TContext context,
        ConditionRegistry<TContext> registry,
        List<LeafResult>? leaves,
        int depth)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (depth > MaxDepth)
        {
            throw new InvalidOperationException($"条件树深度超过上限 {MaxDepth}（可能存在循环引用）。");
        }

        switch (node)
        {
            case AndNode and:
            {
                ArgumentNullException.ThrowIfNull(and.Children);
                var ok = true;
                for (int i = 0; i < and.Children.Count; i++)
                {
                    if (!EvalNode(and.Children[i], context, registry, leaves, depth + 1))
                    {
                        if (leaves is null) return false;
                        ok = false;
                    }
                }

                return ok;
            }
            case OrNode or:
            {
                ArgumentNullException.ThrowIfNull(or.Children);
                var ok = false;
                for (int i = 0; i < or.Children.Count; i++)
                {
                    if (EvalNode(or.Children[i], context, registry, leaves, depth + 1))
                    {
                        if (leaves is null) return true;
                        ok = true;
                    }
                }

                return ok;
            }
            case LeafNode leaf:
            {
                if (!registry.TryGet(leaf.CondType, out var handler) || handler is null)
                {
                    throw new InvalidOperationException($"未注册的 CondType: {leaf.CondType}");
                }

                var data = handler.Check(leaf.Args, context);
                leaves?.Add(new LeafResult
                {
                    CondType = handler.Id,
                    Passed = data.Passed,
                    ShortTipKey = handler.ShortTipKey,
                    LongTipKey = handler.LongTipKey,
                    Fill = data.Fill,
                    Progress = data.Progress,
                    Refs = data.Refs,
                });
                return data.Passed;
            }
            default:
                throw new InvalidOperationException($"未知条件节点: {node.GetType().Name}");
        }
    }
}
