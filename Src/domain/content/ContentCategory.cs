using KemoCard.Frame.Content;
namespace KemoCard.Domain.Content;

public enum EContentCategory
{
    Character,
    Enemy,
    Battle,
    Event,
    Card,
    Item,
    Skill,
    Buff,
    Effect,
    SkillAction,
    Attribute,
    GameplayEffect,
    GameplayTag,
    Story,
    /// <summary>充能球类型（内建 6 种 + Mod 特殊球注册）。</summary>
    OrbType,
}