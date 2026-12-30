using Godot;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

public enum CombatVfxLayer
{
    Front,
    Back,
    Screen,
}

public enum CombatVfxStyle
{
    Slash,
    Projectile,
    ImpactBurst,
    BuffAura,
    ScreenImpact,
    SpriteClip,
}

/// <summary>单条战斗攻击/技能特效的渲染规格（纯数据，不持有节点引用）。</summary>
public sealed record CombatVfxSpec(
    string Id,
    CombatVfxLayer Layer,
    CombatVfxStyle Style,
    SlashPalette Palette,
    AttackVfx? ScreenEffect = null,
    string? SpriteFramesPath = null,
    float Strength = 1.15f,
    float Speed = 1.0f,
    bool Flash = false,
    float ContactSeconds = 0.16f,
    float DurationSeconds = 0.34f,
    bool PerTarget = true,
    float Scale = 1.0f);

/// <summary>由 <c>CombatAnimator</c> 传给 <c>ICombatStageView</c> 的统一特效播放请求。</summary>
public sealed record CombatVfxRequest(
    string CharacterId,
    string? SkillId,
    string? AnimationId,
    string? SfxId,
    EElement Element,
    bool IsActiveSkill,
    bool IsFollowUp,
    int TierIndex,
    int TierCount,
    Vector2 CasterGlobal,
    IReadOnlyList<Vector2> TargetGlobals);
