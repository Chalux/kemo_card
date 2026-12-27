using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>弃牌范围、选牌和抽牌修正。</summary>
[TestFixture]
public sealed class DiscardChannelTests
{
    private static readonly IReadOnlyList<CombatTargetRef> Self0 = [new CombatTargetRef(ECombatSide.Player, 0)];

    [Test]
    public void ModifyDrawCount_still_adds_draw_modifiers()
    {
        using var sim = BuildDiscardSim(includeModifyDraw: true);
        var character = sim.PlayerTeam.Characters[0];

        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "action.modify_draw" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            Self0);

        Assert.That(character.ComputeDrawCount(), Is.EqualTo(3), "基准 1 + 最大增益 2");
        Assert.That(sim.BlockedMidDrawCount, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Selected_discard_accepts_another_owner_only_if_the_effect_targets_that_owner(bool shared)
    {
        using var sim = BuildDiscardSim();
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var ally = new CombatTargetRef(ECombatSide.Player, 1);
        var owner = sim.PlayerTeam.Characters[1];
        var card = new HandCardChoice(1, owner.HandSlots[0].RuntimeInstanceId!);
        sim.Definitions.Store.SkillActionsMutable["action.chosen"] = new()
        {
            Id = "action.chosen", Kind = ESkillActionKind.Discard,
            Params = new Dictionary<string, object> { ["count"] = 1 }
        };
        var action = new SkillActionRefDto { ActionId = "action.chosen" };
        var skill = new SkillDto { Id = "skill.chosen", ActionRefs = [action] };
        var targets = new[] { shared ? CombatTargetRef.PlayerTeam : ally };
        Assert.That(DiscardSelection.BuildPlan(sim, skill, 0, targets)!.TryAssign([card], out _), Is.True);
        Assert.That(DiscardSelection.BuildPlan(sim, skill, 0, Self0)!.TryAssign([card], out _), Is.False);

        sim.SetDiscardChannel(EDiscardChannel.ActiveSkill);
        sim.SelectedDiscardCards = [card];
        sim.EffectExecutor.ExecuteSkillActionRef(action, sim, source, targets);

        Assert.That(owner.Graveyard.Single().RuntimeInstanceId, Is.EqualTo(card.RuntimeInstanceId));
        Assert.That(sim.PlayerTeam.CardPiles.Graveyard.Single().CharacterIndex, Is.EqualTo(card.CharacterIndex));
    }

    [Test]
    public void Per_owner_quotas_cannot_be_met_by_cards_from_only_one_owner()
    {
        using var sim = BuildDiscardSim();
        sim.Definitions.Store.SkillActionsMutable["action.chosen"] = new()
        {
            Id = "action.chosen", Kind = ESkillActionKind.Discard
        };
        var skill = new SkillDto { Id = "skill.chosen", ActionRefs = [new() { ActionId = "action.chosen" }] };
        CombatTargetRef[] targets = [new(ECombatSide.Player, 0), new(ECombatSide.Player, 1)];
        var plan = DiscardSelection.BuildPlan(sim, skill, 0, targets)!;
        var first = new HandCardChoice(0, sim.PlayerTeam.Characters[0].HandSlots[0].RuntimeInstanceId!);
        var sameOwner = new HandCardChoice(0, sim.PlayerTeam.Characters[0].HandSlots[1].RuntimeInstanceId!);
        var otherOwner = new HandCardChoice(1, sim.PlayerTeam.Characters[1].HandSlots[0].RuntimeInstanceId!);

        Assert.That(plan.Limits, Is.EqualTo(new DiscardSelection(2, 2)));
        Assert.That(plan.TryAssign([first, sameOwner], out _), Is.False);
        Assert.That(plan.TryAssign([otherOwner, first], out var assigned), Is.True);
        Assert.That(assigned[0].Cards, Is.EqualTo(new[] { first }));
        Assert.That(assigned[1].Cards, Is.EqualTo(new[] { otherOwner }));
    }

    [Test]
    public void Random_team_discard_draws_one_card_from_the_combined_pool()
    {
        using var sim = BuildDiscardSim(includeDiscardAction: true);
        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "action.discard" }, sim, Self0[0], [CombatTargetRef.PlayerTeam]);

        Assert.That(sim.PlayerTeam.CardPiles.Graveyard, Has.Count.EqualTo(1));
    }

    [Test]
    public void Soft_fail_does_not_stop_remaining_actions_in_chain()
    {
        using var sim = BuildDiscardSim(includeDiscardThenGain: true, handSize: 0);
        var character = sim.PlayerTeam.Characters[0];
        character.RefillAvailableEnergy();
        var energyBefore = character.AvailableEnergy;

        sim.SetDiscardChannel(EDiscardChannel.Other);
        sim.EffectExecutor.ExecuteSkillActionRef(
            new SkillActionRefDto { ActionId = "action.discard_then_gain" },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            Self0);

        Assert.That(character.Graveyard.Count, Is.Zero);
        Assert.That(character.AvailableEnergy, Is.EqualTo(energyBefore + 2), "弃牌软失败后后续动作仍执行");
    }

    private static CombatSimulation BuildDiscardSim(
        bool includeDiscardAction = false,
        bool includeModifyDraw = false,
        bool includeDiscardThenGain = false,
        int seed = 1,
        int handSize = 3)
    {
        var skillActions = new Dictionary<string, SkillActionDto>(StringComparer.Ordinal);
        if (includeDiscardAction)
        {
            skillActions["action.discard"] = new()
            {
                Id = "action.discard",
                Kind = ESkillActionKind.Discard,
                Params = new Dictionary<string, object> { ["count"] = 1, ["random"] = true },
            };
        }

        if (includeModifyDraw)
        {
            skillActions["action.modify_draw"] = new()
            {
                Id = "action.modify_draw",
                Kind = ESkillActionKind.ModifyDrawCount,
                Params = new Dictionary<string, object> { ["amount"] = 2 },
            };
        }

        if (includeDiscardThenGain)
        {
            skillActions["action.discard"] = new()
            {
                Id = "action.discard",
                Kind = ESkillActionKind.Discard,
                Params = new Dictionary<string, object> { ["count"] = 1, ["random"] = true },
            };
            skillActions["action.gain"] = new()
            {
                Id = "action.gain",
                Kind = ESkillActionKind.GainResource,
                Params = new Dictionary<string, object> { ["amount"] = 2 },
            };
            skillActions["action.discard_then_gain"] = new()
            {
                Id = "action.discard_then_gain",
                Kind = ESkillActionKind.ChainActions,
                ActionRefs =
                [
                    new SkillActionRefDto { ActionId = "action.discard" },
                    new SkillActionRefDto { ActionId = "action.gain" },
                ],
            };
        }

        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                [CombatSimulationTestBuilder.MarkableCardId] = new()
                {
                    Id = CombatSimulationTestBuilder.MarkableCardId,
                    CostType = ECostType.Energy,
                    Cost = 1,
                    TargetSide = ETargetSide.Enemy,
                    TargetScope = ETargetScope.Single,
                    TargetCount = 1,
                    SkillRefs = [new SkillRefDto { SkillId = "skill.markable" }],
                },
            },
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.markable"] = new() { Id = "skill.markable" },
            },
            skillActions: skillActions);

        var attrs = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 10f,
            [AttributeIds.MaxEnergy] = 5f,
            [AttributeIds.InitialEnergy] = 5f,
        };
        var characters = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"c{i}",
                attrs,
                Enumerable.Range(0, Math.Max(handSize, 1))
                    .Select(slot => new CardRuntimeEntry(
                        CombatSimulationTestBuilder.MarkableCardId,
                        $"rt-c{i}-{slot}"))))
            .ToArray();
        foreach (var character in characters)
        {
            if (handSize > 0)
                character.DrawCards(handSize);
            character.RefillAvailableEnergy();
        }

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 40),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 100)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: seed);
    }

    #region 嵌套选牌弃置

    [TestCase("review.chain")]
    [TestCase("review.discard")]
    public void Inactive_conditional_discard_does_not_require_or_reserve_a_card(string gatedEffect)
    {
        using var sim = BuildDiscardReviewSim();
        var skill = AddNestedDiscard(sim, useActions: false);
        sim.Definitions.Store.EffectsMutable[gatedEffect].Conditions.Add(new()
        {
            Kind = "CardPlayedThisTurn", Params = new() { ["count"] = 1 }
        });
        sim.Definitions.Store.EffectsMutable["review.random"] = new()
        {
            Id = "review.random", Kind = EEffectKind.Discard, Params = new() { ["random"] = true }
        };
        skill.EffectRefs.Insert(0, new() { EffectId = "review.random" });
        sim.Definitions.Store.SkillsMutable[skill.Id] = skill;
        var character = sim.PlayerTeam.Characters[0];
        character.GainSkillCounter(5);

        Assert.That(DiscardSelection.Resolve(sim, skill, 0), Is.Null);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(character.Graveyard.Count, Is.EqualTo(1));
    }

    [Test]
    public void Random_ally_discard_reuses_the_preview_targets_at_submission()
    {
        using var sim = BuildDiscardReviewSim();
        var skill = new SkillDto
        {
            Id = "review.skill",
            TargetOverride = new() { Side = ETargetSide.Ally, Scope = ETargetScope.RandomN, TargetCount = 2 },
            ActionRefs = AddNestedDiscard(sim, useActions: true).ActionRefs
        };
        sim.Definitions.Store.SkillsMutable[skill.Id] = skill;
        foreach (var member in sim.PlayerTeam.Characters)
            member.DrawCards(1);
        sim.PlayerTeam.Characters[0].GainSkillCounter(5);

        var targets = CombatTargeting.ResolveActiveSkillTargets(sim, skill, 0, [], out _)!;
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.False);
        Assert.That(CombatTargeting.ResolveActiveSkillTargets(sim, skill, 0, [], out _), Is.EqualTo(targets));
        Assert.That(sim.RandomTargetSkillCasts, Is.Zero);
        var cards = targets.Select(target => new HandCardChoice(target.Index,
            sim.PlayerTeam.Characters[target.Index].HandSlots[0].RuntimeInstanceId!)).ToArray();
        Assert.That(cards, Has.Length.EqualTo(2));
        Assert.That(DiscardSelection.BuildPlan(sim, skill, 0, targets)!.TryAssign(cards, out _), Is.True);

        var result = sim.TryApply(new CastActiveSkillCommand(0, targets, DiscardCards: cards));
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(sim.RandomTargetSkillCasts, Is.EqualTo(1));
        foreach (var card in cards)
            Assert.That(sim.PlayerTeam.CardPiles.Graveyard.Single(entry => entry.CharacterIndex == card.CharacterIndex).RuntimeInstanceId,
                Is.EqualTo(card.RuntimeInstanceId));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Nested_discard_must_accept_selected_slot(bool useActions)
    {
        using var sim = BuildDiscardReviewSim();
        var skill = AddNestedDiscard(sim, useActions);
        sim.Definitions.Store.SkillsMutable[skill.Id] = skill;
        sim.PlayerTeam.Characters[0].GainSkillCounter(5);

        var result = sim.TryApply(new CastActiveSkillCommand(0, [], [0]));

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(sim.PlayerTeam.Characters[0].HandSlots[0].IsEmpty, Is.True);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Nested_required_discard_must_reject_missing_selection_before_spending_cooldown(bool useActions)
    {
        using var sim = BuildDiscardReviewSim();
        var skill = AddNestedDiscard(sim, useActions);
        sim.Definitions.Store.SkillsMutable[skill.Id] = skill;
        var character = sim.PlayerTeam.Characters[0];
        character.GainSkillCounter(5);

        var result = sim.TryApply(new CastActiveSkillCommand(0, []));

        Assert.That(result.Success, Is.False);
        Assert.That(character.SkillCounter, Is.EqualTo(5));
        Assert.That(character.HandSlots[0].IsEmpty, Is.False);
    }

    [Test]
    public void Discard_selection_must_count_repeated_leaves_merge_each_reference_and_ignore_random_discards()
    {
        using var sim = BuildDiscardReviewSim();
        sim.PlayerTeam.Characters[0].DrawCards(4);
        sim.Definitions.Store.SkillActionsMutable["review.discard"] = new()
        {
            Id = "review.discard", Kind = ESkillActionKind.Discard,
            Params = new() { ["count"] = 5, ["random"] = true }
        };
        sim.Definitions.Store.SkillActionsMutable["review.chain"] = new()
        {
            Id = "review.chain", Kind = ESkillActionKind.ChainActions,
            ActionRefs =
            [
                new() { ActionId = "review.discard", Params = new() { ["count"] = 1, ["random"] = false } },
                new() { ActionId = "review.discard", Params = new() { ["count"] = 2, ["random"] = false, ["allowFewer"] = true } },
                new() { ActionId = "review.discard" }
            ]
        };
        var skill = new SkillDto { Id = "review.skill", ActionRefs = [new() { ActionId = "review.chain" }] };

        Assert.That(DiscardSelection.Resolve(sim, skill, 0), Is.EqualTo(new DiscardSelection(1, 3)));
    }

    [Test]
    public void Discard_selection_cycle_guard_must_preserve_noncyclic_sibling()
    {
        using var sim = BuildDiscardReviewSim();
        var skill = AddNestedDiscard(sim, useActions: true);
        sim.Definitions.Store.SkillActionsMutable["review.chain"].ActionRefs.Insert(0, new() { ActionId = "review.chain" });

        Assert.That(DiscardSelection.Resolve(sim, skill, 0), Is.EqualTo(new DiscardSelection(1, 1)));
    }

    #endregion

    private static CombatSimulation BuildDiscardReviewSim()
    {
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests($"c{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 40
            },
            drawPile: Enumerable.Range(0, 5).Select(j => new CardRuntimeEntry("xuanyu_thunder_raid", $"card{i}.{j}")),
            activeSkillChain: [new() { SkillId = "review.skill", Cooldown = 5 }], element: EElement.Red)).ToArray();
        characters[0].DrawCards(1);
        var enemies = new[] { new EnemyUnit("e", "unknown", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 1000 }) };
        return new(new PlayerTeamState(characters, 1000), new EnemyTeamState(enemies), new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(), initialPhase: ECombatPhase.Player);
    }

    private static SkillDto AddNestedDiscard(CombatSimulation sim, bool useActions)
    {
        if (useActions)
        {
            sim.Definitions.Store.SkillActionsMutable["review.discard"] = new()
            {
                Id = "review.discard", Kind = ESkillActionKind.DiscardAndRecord, Params = new() { ["count"] = 1 }
            };
            sim.Definitions.Store.SkillActionsMutable["review.chain"] = new()
            {
                Id = "review.chain", Kind = ESkillActionKind.ChainActions, ActionRefs = [new() { ActionId = "review.discard" }]
            };
            return new() { Id = "review.skill", ActionRefs = [new() { ActionId = "review.chain" }] };
        }
        sim.Definitions.Store.EffectsMutable["review.discard"] = new()
        {
            Id = "review.discard", Kind = EEffectKind.Discard, Params = new() { ["count"] = 1 }
        };
        sim.Definitions.Store.EffectsMutable["review.chain"] = new()
        {
            Id = "review.chain", Kind = EEffectKind.ChainEffects, EffectRefs = [new() { EffectId = "review.discard" }]
        };
        return new() { Id = "review.skill", EffectRefs = [new() { EffectId = "review.chain" }] };
    }
}
