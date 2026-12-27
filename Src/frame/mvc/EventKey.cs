namespace KemoCard.Frame.Mvc;

/// <summary>
/// 事件句柄：同时携带事件 ID 与载荷类型 TPayload。
/// 强类型事件键：将整型事件 ID 与载荷类型绑定在一起。
/// </summary>
public readonly struct EventKey<TPayload>(int id) : IEquatable<EventKey<TPayload>>
{
    public int Id { get; init; } = id;

    public bool Equals(EventKey<TPayload> other) => Id == other.Id;

    public override bool Equals(object? obj) => obj is EventKey<TPayload> other && Equals(other);

    public override int GetHashCode() => Id;

    public override string ToString() => $"EventKey<{typeof(TPayload).Name}>({Id})";

    public static bool operator ==(EventKey<TPayload> left, EventKey<TPayload> right) => left.Equals(right);

    public static bool operator !=(EventKey<TPayload> left, EventKey<TPayload> right) => !left.Equals(right);
}