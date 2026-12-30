namespace KemoCard.Mod.Combat.Commands;

/// <summary>
/// 结算回合开始时登记的可选交互弃牌（如母机 p2「弃置任意张手牌，然后抽 2 倍数量的牌」）。
/// </summary>
public sealed record ResolveTurnStartDiscardCommand(
    IReadOnlyList<HandCardChoice> DiscardCards,
    int CharacterIndex = -1) : ICombatCommand
{
    public IReadOnlyList<HandCardChoice> DiscardCards { get; } = Array.AsReadOnly(DiscardCards.ToArray());
}