namespace KemoCard.Mod.Combat.Marble;

/// <summary>盘面上的一枚撞钉（支持运行期膨胀、增点、单份附加效果与重叠合并，规格 §12.5）。</summary>
public sealed class MarblePeg
{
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
}