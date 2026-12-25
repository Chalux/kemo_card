namespace KemoCard.Mod.Combat.Marble;

/// <summary>盘面上的一枚撞钉（支持运行期膨胀、增点、单份附加效果与重叠合并，规格 §12.5）。</summary>
public sealed class MarblePeg
{
    private HashSet<string>? _lineageIds;

    internal MarblePeg(MarblePegDefinition definition, int spawnOrder, MarbleColor resolvedColor)
        : this(definition.Id, definition.Position, definition.Radius, definition.Points, spawnOrder, definition.Effect, resolvedColor)
    {
    }

    internal MarblePeg(
        string id,
        MarbleVec position,
        float radius,
        int points,
        int spawnOrder,
        MarblePegEffect? attachedEffect = null,
        MarbleColor color = MarbleColor.None)
    {
        Id = id;
        Position = position;
        Radius = radius;
        Points = points;
        SpawnOrder = spawnOrder;
        AttachedEffect = attachedEffect;
        Color = color;
    }

    public string Id { get; }

    public MarbleVec Position { get; internal set; }

    public float Radius { get; internal set; }

    public int Points { get; internal set; }

    /// <summary>撞钉当前颜色。</summary>
    public MarbleColor Color { get; internal set; }

    /// <summary>生成序号：合并平手时按更早生成者取主钉。</summary>
    public int SpawnOrder { get; }

    /// <summary>该钉当前持有的唯一附加效果（无效果时为 null）。</summary>
    public MarblePegEffect? AttachedEffect { get; internal set; }

    /// <summary>合并产生的新钉是否已在触发去重集合中留有任一前身 ID（避免改 ID 绕过单球单次上限）。</summary>
    internal bool HasAnyLineageIdIn(HashSet<string> ids)
    {
        if (_lineageIds is null)
            return ids.Contains(Id);

        foreach (var lineageId in _lineageIds)
        {
            if (ids.Contains(lineageId))
                return true;
        }

        return false;
    }

    /// <summary>把本钉及其全部合并前身 ID 写入触发去重集合。</summary>
    internal void AddLineageIdsTo(HashSet<string> ids)
    {
        ids.Add(Id);
        if (_lineageIds is null)
            return;

        foreach (var lineageId in _lineageIds)
            ids.Add(lineageId);
    }

    /// <summary>合并时继承被合并钉的身份历史，使后续触发能识别已在前身钉上触发过的弹珠。</summary>
    internal void MergeLineageFrom(MarblePeg other)
    {
        if (ReferenceEquals(this, other))
            return;

        var lineage = _lineageIds ??= new HashSet<string>(StringComparer.Ordinal) { Id };
        lineage.Add(other.Id);
        if (other._lineageIds is not null)
        {
            foreach (var lineageId in other._lineageIds)
                lineage.Add(lineageId);
        }
    }
}