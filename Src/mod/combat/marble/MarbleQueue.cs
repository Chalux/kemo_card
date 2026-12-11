using System.Collections.ObjectModel;

namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 待发弹珠队列（FIFO）：场上没有活跃球时，发射消耗队首 1 颗；
/// 通过效果新增的弹珠追加到队尾。界面按队列顺序展示每颗球的点数与半径。
/// </summary>
/// <remarks>
/// 入队本身校验属性（非 <c>default</c>、半径不超过盘面上限），且不向公开 API
/// 暴露追加入口；外部只能经 <see cref="MarbleRuntime.EnqueueBall"/> 入队。
/// </remarks>
public sealed class MarbleQueue
{
    private readonly float _maxBallRadius;
    private readonly List<MarbleBallSpec> _items = [];
    private readonly ReadOnlyCollection<MarbleBallSpec> _itemsView;

    public MarbleQueue() : this(MarblePhysicsConfig.Default.MaxBallRadius)
    {
    }

    internal MarbleQueue(float maxBallRadius)
    {
        if (!float.IsFinite(maxBallRadius) || maxBallRadius <= 0f)
            throw new ArgumentOutOfRangeException(nameof(maxBallRadius));

        _maxBallRadius = maxBallRadius;
        _itemsView = _items.AsReadOnly();
    }

    public int Count => _items.Count;

    public MarbleBallSpec this[int index] => _items[index];

    /// <summary>只读视图；不返回内部 <see cref="List{T}"/> 实例，避免绕过校验直接追加。</summary>
    public IReadOnlyList<MarbleBallSpec> Items => _itemsView;

    /// <summary>仅运行时在完成校验后追加；公开 API 不提供入队入口。</summary>
    internal void Enqueue(MarbleBallSpec spec)
    {
        if (!spec.IsValid || spec.Radius > _maxBallRadius)
            throw new ArgumentOutOfRangeException(nameof(spec), "弹珠属性无效或半径超过盘面上限。");
        _items.Add(spec);
    }

    internal bool TryDequeue(out MarbleBallSpec spec)
    {
        if (_items.Count == 0)
        {
            spec = default;
            return false;
        }

        spec = _items[0];
        _items.RemoveAt(0);
        return true;
    }

    internal void Clear() => _items.Clear();

    /// <summary>染色待发队列中的弹珠；<paramref name="onlyColorless"/> 为 true 时只染无色弹珠。</summary>
    internal int RecolorAll(MarbleColor color, bool onlyColorless = false)
    {
        MarbleColorRules.Validate(color, nameof(color));
        var count = 0;
        for (var i = 0; i < _items.Count; i++)
        {
            var current = _items[i];
            if (onlyColorless && current.Color != MarbleColor.None)
                continue;
            _items[i] = new MarbleBallSpec(
                current.Points,
                current.Radius,
                color,
                current.Chains,
                current.BombOnHit,
                current.Traits,
                current.LifetimeSeconds,
                current.FirstHitSpawn);
            count++;
        }
        return count;
    }

    /// <summary>修改队首弹珠的点数（不低于 0）。</summary>
    internal bool ModifyFirstBallPoints(int deltaPoints)
    {
        if (_items.Count == 0 || deltaPoints == 0)
            return false;
        var first = _items[0];
        var nextPoints = Math.Max(0, first.Points + deltaPoints);
        _items[0] = new MarbleBallSpec(
            nextPoints,
            first.Radius,
            first.Color,
            first.Chains,
            first.BombOnHit,
            first.Traits,
            first.LifetimeSeconds,
            first.FirstHitSpawn);
        return true;
    }

    /// <summary>为队首或全部待发弹珠附加连锁规格。</summary>
    internal bool AddChainToQueued(MarbleChainSpec chain, bool all = false)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (_items.Count == 0)
            return false;
        var limit = all ? _items.Count : 1;
        for (var i = 0; i < limit; i++)
        {
            var item = _items[i];
            var nextChains = item.Chains is null
                ? new List<MarbleChainSpec> { chain.Clone() }
                : [.. item.Chains.Select(c => c.Clone()), chain.Clone()];
            _items[i] = new MarbleBallSpec(
                item.Points,
                item.Radius,
                item.Color,
                nextChains,
                item.BombOnHit,
                item.Traits,
                item.LifetimeSeconds,
                item.FirstHitSpawn);
        }
        return true;
    }

    /// <summary>给待发弹珠追加 / 覆盖特殊改造与生命周期（虚无 / 幽体等）。</summary>
    internal int ApplyTraits(MarbleBallTraits traits, float? lifetimeSeconds, bool replace = false)
    {
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");

        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            _items[i] = new MarbleBallSpec(
                item.Points,
                item.Radius,
                item.Color,
                item.Chains,
                item.BombOnHit,
                replace ? traits : item.Traits | traits,
                lifetimeSeconds ?? item.LifetimeSeconds,
                item.FirstHitSpawn);
        }
        return _items.Count;
    }

    /// <summary>为队首弹珠设置 / 清除「首次物理撞钉时生成特殊碰撞物」的一次性附魔。</summary>
    internal bool SetFirstBallFirstHitSpawn(MarblePegSpawnSpec? spec)
    {
        if (_items.Count == 0)
            return false;

        var first = _items[0];
        _items[0] = new MarbleBallSpec(
            first.Points,
            first.Radius,
            first.Color,
            first.Chains,
            first.BombOnHit,
            first.Traits,
            first.LifetimeSeconds,
            spec);
        return true;
    }
}