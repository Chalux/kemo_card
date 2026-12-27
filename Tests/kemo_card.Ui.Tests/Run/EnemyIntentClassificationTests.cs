using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

[TestFixture]
public sealed class EnemyIntentClassificationTests
{
    private static GameDefinitionStore BuildStore(
        IEnumerable<EffectDto>? effects = null,
        IEnumerable<SkillActionDto>? actions = null)
    {
        var store = new GameDefinitionStore();
        foreach (var effect in effects ?? [])
            store.EffectsMutable[effect.Id] = effect;
        foreach (var action in actions ?? [])
            store.SkillActionsMutable[action.Id] = action;
        return store;
    }

    [Test]
    public void Awaiting_life_bar_takes_priority()
    {
        var store = BuildStore();
        var skill = new SkillDto { Id = "s1", EffectRefs = [new EffectRefDto { EffectId = "dmg" }] };

        Assert.That(EnemyIntentRuntime.ClassifyIntent(skill, awaitingLifeBar: true, store), Is.EqualTo(EEnemyIntentKind.LifeBar));
    }

    [Test]
    public void Classifies_attack_multi_attack_shield_heal_buff_debuff_summon_and_special()
    {
        var store = BuildStore(
            effects:
            [
                new EffectDto { Id = "e_dmg", Kind = EEffectKind.Damage },
                new EffectDto { Id = "e_heal", Kind = EEffectKind.Heal },
                new EffectDto { Id = "e_shield", Kind = EEffectKind.GainShield },
                new EffectDto { Id = "e_buff", Kind = EEffectKind.ApplyBuff, TargetOverride = new TargetSpecDto { Side = ETargetSide.Self } },
                new EffectDto { Id = "e_debuff", Kind = EEffectKind.ApplyBuff, TargetOverride = new TargetSpecDto { Side = ETargetSide.Enemy } },
                new EffectDto { Id = "e_chain", Kind = EEffectKind.ChainEffects, EffectRefs = [new EffectRefDto { EffectId = "e_dmg" }, new EffectRefDto { EffectId = "e_dmg" }] },
            ],
            actions:
            [
                new SkillActionDto { Id = "a_summon", Kind = ESkillActionKind.SummonEnemy },
            ]);

        Assert.That(EnemyIntentRuntime.ClassifyIntent(null, false, store), Is.EqualTo(EEnemyIntentKind.None));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", EffectRefs = [new EffectRefDto { EffectId = "e_dmg" }] }, false, store), Is.EqualTo(EEnemyIntentKind.Attack));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", EnemyRandomTargetRepeats = 3, EffectRefs = [new EffectRefDto { EffectId = "e_dmg" }] }, false, store), Is.EqualTo(EEnemyIntentKind.MultiAttack));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", EffectRefs = [new EffectRefDto { EffectId = "e_chain" }] }, false, store), Is.EqualTo(EEnemyIntentKind.MultiAttack));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", ActionRefs = [new SkillActionRefDto { ActionId = "a_summon" }] }, false, store), Is.EqualTo(EEnemyIntentKind.Summon));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", EffectRefs = [new EffectRefDto { EffectId = "e_heal" }] }, false, store), Is.EqualTo(EEnemyIntentKind.Heal));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", EffectRefs = [new EffectRefDto { EffectId = "e_shield" }] }, false, store), Is.EqualTo(EEnemyIntentKind.Defend));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", EffectRefs = [new EffectRefDto { EffectId = "e_debuff" }] }, false, store), Is.EqualTo(EEnemyIntentKind.Debuff));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s", EffectRefs = [new EffectRefDto { EffectId = "e_buff" }] }, false, store), Is.EqualTo(EEnemyIntentKind.Buff));
        Assert.That(EnemyIntentRuntime.ClassifyIntent(new SkillDto { Id = "s_unknown" }, false, store), Is.EqualTo(EEnemyIntentKind.Special));
    }

    [Test]
    public void Intent_event_does_not_expose_any_ally_target_field()
    {
        var propertyNames = typeof(EnemyIntentChangedEvent).GetProperties().Select(p => p.Name).ToList();

        Assert.That(propertyNames, Does.Not.Contain("Target"));
        Assert.That(propertyNames, Does.Not.Contain("Targets"));
        Assert.That(propertyNames, Does.Not.Contain("TargetCharacterIndex"));
        Assert.That(propertyNames, Does.Not.Contain("AllyIndex"));
    }
}
