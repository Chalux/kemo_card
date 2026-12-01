using Godot;

namespace KemoCard.Mod.Run.Ui;

/// <summary>独立于玩法内容的冒险地图与战场背景配置。</summary>
[GlobalClass]
public partial class RunBackdropSet : Resource
{
    [Export] public Texture2D? DefaultMap { get; set; }
    [Export] public Texture2D? DefaultBattle { get; set; }
    [Export] public Godot.Collections.Dictionary<int, Texture2D> MapByRing { get; set; } = new();
    [Export] public Godot.Collections.Dictionary<string, Texture2D> BattleById { get; set; } = new();

    public Texture2D? GetMap(int ring) =>
        MapByRing.TryGetValue(ring, out var texture) ? texture ?? DefaultMap : DefaultMap;

    public Texture2D? GetBattle(string? battleId) =>
        battleId is not null && BattleById.TryGetValue(battleId, out var texture)
            ? texture ?? DefaultBattle
            : DefaultBattle;
}
