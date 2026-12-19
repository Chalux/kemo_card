namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 弹珠或特殊碰撞物的生命周期值对象：封装时长、已存活年龄与“虚无默认生命周期”来源标记，
/// 避免外部修改时长时遗漏同步 <see cref="IsFromVoid"/>。
/// </summary>
public struct MarbleLifetime
{
    public MarbleLifetime(float? durationSeconds)
    {
        if (durationSeconds is { } value && (!float.IsFinite(value) || value <= 0f))
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "弹珠生命周期必须为正有限值。");

        DurationSeconds = durationSeconds;
        AgeSeconds = 0f;
        IsFromVoid = false;
    }

    /// <summary>总生命周期（秒）；<c>null</c> 表示不因时间自动消失。</summary>
    public float? DurationSeconds { get; private set; }

    /// <summary>已在场年龄（秒），随固定物理步累计。</summary>
    public float AgeSeconds { get; private set; }

    /// <summary>当前生命周期是否由虚无状态自动赋予。</summary>
    public bool IsFromVoid { get; private set; }

    public bool HasDuration => DurationSeconds is not null;

    /// <summary>剩余生命周期（秒）；无生命周期时为 <c>null</c>。</summary>
    public float? RemainingSeconds => DurationSeconds is { } duration
        ? MathF.Max(0f, duration - AgeSeconds)
        : null;

    /// <summary>是否已耗尽生命周期，应在当前物理步后回收。</summary>
    public bool IsExpired => DurationSeconds is { } duration && AgeSeconds >= duration;

    /// <summary>可继承给分裂子球的生命周期（忽略虚无临时赋予的默认值）。</summary>
    internal float? InheritableDurationSeconds => IsFromVoid ? null : DurationSeconds;

    internal void Advance(float deltaSeconds)
    {
        if (DurationSeconds is not { } duration || AgeSeconds >= duration)
            return;

        AgeSeconds = MathF.Min(duration, AgeSeconds + MathF.Max(0f, deltaSeconds));
    }

    /// <summary>应用或刷新虚无默认生命周期；不会覆盖内容显式指定的生命周期。</summary>
    internal void ApplyVoidDefault(float defaultSeconds)
    {
        if (!float.IsFinite(defaultSeconds) || defaultSeconds <= 0f)
            throw new ArgumentOutOfRangeException(nameof(defaultSeconds), "虚无状态下的弹珠生命周期必须为正有限值。");

        if (DurationSeconds is null || IsFromVoid)
        {
            DurationSeconds = defaultSeconds;
            IsFromVoid = true;
        }
    }

    /// <summary>关闭虚无时清除自动赋予的生命周期；显式生命周期保持不变。</summary>
    internal void ClearVoidDefault()
    {
        if (!IsFromVoid)
            return;

        DurationSeconds = null;
        IsFromVoid = false;
    }

    /// <summary>显式覆盖生命周期（视为非虚无来源）。</summary>
    internal void Override(float durationSeconds)
    {
        if (!float.IsFinite(durationSeconds) || durationSeconds <= 0f)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "弹珠生命周期必须为正有限值。");

        DurationSeconds = durationSeconds;
        IsFromVoid = false;
    }
}
