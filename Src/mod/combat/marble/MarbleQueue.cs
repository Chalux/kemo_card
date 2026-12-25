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
            _items[i] = current.WithColor(color);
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
        _items[0] = first.WithPoints(nextPoints);
        return true;
    }

    /// <summary>为队首或全部待发弹珠追加可扩展效果。</summary>
    internal bool AddEffectToQueued(IMarbleBallEffect effect, bool all = false)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (_items.Count == 0)
            return false;
        var limit = all ? _items.Count : 1;
        for (var i = 0; i < limit; i++)
            _items[i] = _items[i].WithAddedEffect(effect);
        return true;
    }

    /// <summary>替换（或清除）队首弹珠的指定类型效果。</summary>
    internal bool ReplaceFirstBallEffect<TEffect>(TEffect? effect)
        where TEffect : class, IMarbleBallEffect
    {
        if (_items.Count == 0)
            return false;

        _items[0] = _items[0].WithReplacedEffect(effect);
        return true;
    }

    /// <summary>为队首或全部待发弹珠附加连锁规格。</summary>
    internal bool AddChainToQueued(MarbleChainSpec chain, bool all = false)
    {
        ArgumentNullException.ThrowIfNull(chain);
        return AddEffectToQueued(new MarbleBallChainEffect(chain), all);
    }

    /// <summary>给待发弹珠追加 / 覆盖特殊改造与生命周期（虚无 / 幽体等）。</summary>
    internal int ApplyTraits(MarbleBallTraits traits, float? lifetimeSeconds, bool replace = false)
    {
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");

        for (var i = 0; i < _items.Count; i++)
            _items[i] = _items[i].WithTraits(traits, lifetimeSeconds, replace);
        return _items.Count;
    }

    /// <summary>仅给队首（下一颗待发）弹珠追加特殊改造与可选生命周期。</summary>
    internal bool ApplyTraitsToFirst(MarbleBallTraits traits, float? lifetimeSeconds = null, bool replace = false)
    {
        if (_items.Count == 0)
            return false;
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");

        _items[0] = _items[0].WithTraits(traits, lifetimeSeconds, replace);
        return true;
    }

    /// <summary>给队列前 <paramref name="maxCount"/> 颗待发弹珠追加 / 覆盖特殊改造与可选生命周期。</summary>
    internal int ApplyTraitsToNext(int maxCount, MarbleBallTraits traits, float? lifetimeSeconds = null, bool replace = false)
    {
        if (maxCount <= 0 || _items.Count == 0)
            return 0;
        if (!MarbleBallTraitsRules.IsValid(traits))
            throw new ArgumentOutOfRangeException(nameof(traits), "弹珠特殊改造包含未定义标志。");
        if (lifetimeSeconds is { } lifetime && (!float.IsFinite(lifetime) || lifetime <= 0f))
            throw new ArgumentOutOfRangeException(nameof(lifetimeSeconds), "弹珠生命周期必须为正有限值。");

        var limit = Math.Min(maxCount, _items.Count);
        for (var i = 0; i < limit; i++)
            _items[i] = _items[i].WithTraits(traits, lifetimeSeconds, replace);
        return limit;
    }

    /// <summary>乘算队首（下一颗待发）弹珠的 Count 计数倍率。</summary>
    internal bool MultiplyFirstBallCountScale(float factor)
    {
        if (_items.Count == 0 || !float.IsFinite(factor) || factor <= 0f)
            return false;
        var first = _items[0];
        _items[0] = first.WithCountMultiplier(first.CountMultiplier * factor);
        return true;
    }

    /// <summary>按比例缩放全部待发弹珠半径（夹紧在 [minRadius, maxRadius]）。</summary>
    internal void ScaleAllRadius(float multiplier, float minRadius, float maxRadius)
    {
        if (!float.IsFinite(multiplier) || multiplier <= 0f)
            return;
        var upper = MathF.Min(_maxBallRadius, maxRadius);
        for (var i = 0; i < _items.Count; i++)
        {
            var current = _items[i];
            var nextRadius = Math.Clamp(current.Radius * multiplier, minRadius, upper);
            _items[i] = current.WithRadius(nextRadius);
        }
    }

    /// <summary>为队首或全部待发弹珠附加浪潮规格（水族机制）。</summary>
    internal bool AddWaveToQueued(MarbleWaveSpec wave, bool all = false)
    {
        ArgumentNullException.ThrowIfNull(wave);
        return AddEffectToQueued(new MarbleBallWaveEffect(wave), all);
    }

    /// <summary>为队首弹珠设置 / 清除「首次物理撞钉时生成特殊碰撞物」的一次性附魔。</summary>
    internal bool SetFirstBallFirstHitSpawn(MarblePegSpawnSpec? spec)
    {
        var effect = spec is null ? null : new MarbleBallFirstHitSpawnEffect(spec);
        return ReplaceFirstBallEffect(effect);
    }
}