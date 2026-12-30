using Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class CombatVfxCatalogTests
{
    private static readonly string[] EnabledCharacters =
    [
        "Kagi", "alpha_centauri", "anubis", "bach", "betelgeuse", "carter",
        "chalux", "cupid", "einstein", "eta_carinae", "enigma", "dracula",
        "crocell", "arion", "morpheus", "xuanming",
    ];

    [Test]
    public void All_16_enabled_characters_resolve_distinct_normal_and_active_specs()
    {
        foreach (var id in EnabledCharacters)
        {
            var normal = CombatVfxCatalog.Resolve(new CombatVfxRequest(
                id, null, null, null, EElement.None,
                IsActiveSkill: false, IsFollowUp: false, TierIndex: 0, TierCount: 1,
                Vector2.Zero, [new Vector2(100, 0)]));
            var active = CombatVfxCatalog.Resolve(new CombatVfxRequest(
                id, $"{id}_active", null, null, EElement.None,
                IsActiveSkill: true, IsFollowUp: false, TierIndex: 0, TierCount: 1,
                Vector2.Zero, [new Vector2(100, 0)]));

            Assert.That(normal.Id, Does.StartWith(id.ToLowerInvariant() + ".normal"));
            Assert.That(normal.Style, Is.Not.EqualTo(CombatVfxStyle.ScreenImpact), $"{id} 普攻不应触发全屏演出");
            Assert.That(active.Id, Does.StartWith(id.ToLowerInvariant() + ".active"));
        }
    }

    [Test]
    public void Active_skill_tiers_share_the_same_spec_unless_overridden_by_animation_id()
    {
        var t1 = CombatVfxCatalog.Resolve(new CombatVfxRequest(
            "enigma", "enigma_cipher_strike", null, null, EElement.Red,
            IsActiveSkill: true, IsFollowUp: false, TierIndex: 0, TierCount: 4,
            Vector2.Zero, [new Vector2(100, 0)]));
        var t4 = CombatVfxCatalog.Resolve(new CombatVfxRequest(
            "enigma", "enigma_charge_three", null, null, EElement.Red,
            IsActiveSkill: true, IsFollowUp: false, TierIndex: 3, TierCount: 4,
            Vector2.Zero, [new Vector2(100, 0)]));

        Assert.That(t1, Is.EqualTo(t4));
        Assert.That(t4.Style, Is.EqualTo(CombatVfxStyle.ScreenImpact));
        Assert.That(t4.ScreenEffect, Is.EqualTo(AttackVfx.DimensionSlash));
        Assert.That(t4.Palette, Is.EqualTo(SlashPalette.VoidNeon));

        var overrideSpec = new CombatVfxSpec("enigma.custom_t1", CombatVfxLayer.Front, CombatVfxStyle.ImpactBurst, SlashPalette.Amber);
        CombatVfxCatalog.Register(overrideSpec);
        var overridden = CombatVfxCatalog.Resolve(new CombatVfxRequest(
            "enigma", "enigma_cipher_strike", "enigma.custom_t1", null, EElement.Red,
            IsActiveSkill: true, IsFollowUp: false, TierIndex: 0, TierCount: 4,
            Vector2.Zero, [new Vector2(100, 0)]));
        Assert.That(overridden, Is.EqualTo(overrideSpec));
    }

    [Test]
    public void FollowUp_shares_the_exact_same_spec_as_normal_attack()
    {
        var owner = CombatVfxCatalog.Resolve(new CombatVfxRequest(
            "chalux", null, null, null, EElement.Blue,
            IsActiveSkill: false, IsFollowUp: false, TierIndex: 0, TierCount: 1,
            Vector2.Zero, [new Vector2(100, 0)]));
        var followUp = CombatVfxCatalog.Resolve(new CombatVfxRequest(
            "chalux", null, null, null, EElement.Blue,
            IsActiveSkill: false, IsFollowUp: true, TierIndex: 0, TierCount: 1,
            Vector2.Zero, [new Vector2(100, 0)]));

        Assert.That(followUp, Is.EqualTo(owner));
    }

    [Test]
    public void Unknown_character_falls_back_by_element_and_res_path_maps_to_sprite_clip()
    {
        var fallback = CombatVfxCatalog.Resolve(new CombatVfxRequest(
            "unknown_hero", null, null, null, EElement.Yellow,
            IsActiveSkill: false, IsFollowUp: false, TierIndex: 0, TierCount: 1,
            Vector2.Zero, [new Vector2(100, 0)]));
        Assert.That(fallback.Id, Is.EqualTo("element.normal.Yellow"));

        var clip = CombatVfxCatalog.Resolve(new CombatVfxRequest(
            "chalux", null, "res://Resource/Assets/Vfx/Characters/chalux/Normal/slash.tres", null, EElement.Blue,
            IsActiveSkill: false, IsFollowUp: false, TierIndex: 0, TierCount: 1,
            Vector2.Zero, [new Vector2(100, 0)]));
        Assert.That(clip.Style, Is.EqualTo(CombatVfxStyle.SpriteClip));
        Assert.That(clip.SpriteFramesPath, Is.EqualTo("res://Resource/Assets/Vfx/Characters/chalux/Normal/slash.tres"));
    }

    [Test]
    public void PreviewRoster_contains_all_enabled_characters_with_normal_and_active_actions()
    {
        var roster = CombatVfxCatalog.PreviewRoster;
        var enabled = BaseGameContent.Load().Characters.Values.Where(c => !c.Disabled);
        Assert.That(roster.Select(r => r.CharacterId), Is.EquivalentTo(enabled.Select(c => c.Id)));

        foreach (var entry in roster)
        {
            var actions = CombatVfxCatalog.ListActions(entry.CharacterId);
            Assert.That(actions, Has.Count.EqualTo(2));
            Assert.That(actions[0].Label, Is.EqualTo("普攻"));
            Assert.That(actions[1].Label, Is.EqualTo("主动技"));
            foreach (var action in actions)
            {
                var spec = CombatVfxCatalog.Resolve(new CombatVfxRequest(
                    entry.CharacterId,
                    action.SkillId,
                    null,
                    null,
                    entry.Element,
                    action.IsActiveSkill,
                    action.IsFollowUp,
                    action.TierIndex,
                    action.TierCount,
                    Vector2.Zero,
                    [new Vector2(200, 0)]));
                Assert.That(spec.Id, Is.Not.Empty);
            }
        }
    }
}
