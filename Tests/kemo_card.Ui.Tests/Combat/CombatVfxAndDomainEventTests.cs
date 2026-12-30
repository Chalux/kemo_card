using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CombatVfxAndDomainEventTests
{
    private static readonly IReadOnlyList<CombatTargetRef> Enemy0 = [new CombatTargetRef(ECombatSide.Enemy, 0)];

    [Test]
    public void CastActiveSkill_emits_ActiveSkillCastEvent_only_on_success()
    {
        using var sim = BuildActiveSkillSim(characterId: "bach", tierCount: 2);
        var ch = sim.PlayerTeam.Characters[0];
        sim.Presentation.Clear();

        // Not enough counter -> rejected, no event
        for (var i = 0; i < 2; i++) ch.TickSkillCounter();
        var failed = sim.TryApply(new CastActiveSkillCommand(0, Enemy0));
        Assert.That(failed.Success, Is.False);
        Assert.That(sim.Presentation.Drain().OfType<ActiveSkillCastEvent>(), Is.Empty);

        // Enough for tier 1 (cumulative 4 + 6 = 10)
        for (var i = 0; i < 8; i++) ch.TickSkillCounter();
        var ok = sim.TryApply(new CastActiveSkillCommand(0, Enemy0));
        Assert.That(ok.Success, Is.True, ok.Error);

        var evt = sim.Presentation.Drain().OfType<ActiveSkillCastEvent>().Single();
        Assert.That(evt.CharacterIndex, Is.EqualTo(0));
        Assert.That(evt.CharacterId, Is.EqualTo("bach"));
        Assert.That(evt.Element, Is.EqualTo(EElement.Green));
        Assert.That(evt.SkillId, Is.EqualTo("test_active_1"));
        Assert.That(evt.TierIndex, Is.EqualTo(1));
        Assert.That(evt.TierCount, Is.EqualTo(2));
        Assert.That(evt.Targets, Is.EqualTo(Enemy0));
        Assert.That(evt.AnimationId, Is.EqualTo("bach.t2"));
        Assert.That(evt.SfxId, Is.EqualTo("sfx.bach.t2"));
    }

    [Test]
    public void NormalAttackStrikeEvent_includes_owner_and_followup_character_ids()
    {
        using var sim = CombatSimulationTestBuilder.PlayerPhaseWithHand(cost: 1, energy: 5, handSize: 1);
        var owner = sim.PlayerTeam.Characters[0];
        sim.Presentation.Clear();

        sim.NormalAttacks.SettleMarbles(sim, count: 5, focusedEnemyIndex: 0);

        var strikes = sim.Presentation.Drain().OfType<NormalAttackStrikeEvent>().ToList();
        Assert.That(strikes, Is.Not.Empty);
        Assert.That(strikes[0].IsOwnerStrike, Is.True);
        Assert.That(strikes[0].CharacterId, Is.EqualTo(owner.DefinitionId));
    }

    [Test]
    public void Domain_expand_replace_and_expire_emit_merged_DomainChangedEvents()
    {
        using var sim = BuildDomainSim();
        sim.Presentation.Clear();

        Assert.That(sim.DomainManager.TrySetPlayerDomain("domain_a", parameters: null, turns: 2), Is.True);
        var first = sim.Presentation.Drain().OfType<DomainChangedEvent>().Single();
        Assert.That(first.Side, Is.EqualTo(ECombatSide.Player));
        Assert.That(first.PreviousDomainId, Is.Null);
        Assert.That(first.CurrentDomainId, Is.EqualTo("domain_a"));
        Assert.That(sim.DomainManager.ResolveDisplayDomainId(), Is.EqualTo("domain_a"));

        // Replacing same side merges into ONE event with no null flicker
        Assert.That(sim.DomainManager.TrySetPlayerDomain("domain_b", parameters: null, turns: 1), Is.True);
        var replaceEvents = sim.Presentation.Drain().OfType<DomainChangedEvent>().ToList();
        Assert.That(replaceEvents, Has.Count.EqualTo(1));
        Assert.That(replaceEvents[0].PreviousDomainId, Is.EqualTo("domain_a"));
        Assert.That(replaceEvents[0].CurrentDomainId, Is.EqualTo("domain_b"));
        Assert.That(replaceEvents[0].Revision, Is.GreaterThan(first.Revision));

        // Enemy domain takes display priority while active
        Assert.That(sim.DomainManager.TrySetEnemyDomain("domain_enemy", turns: 2), Is.True);
        var enemyEvt = sim.Presentation.Drain().OfType<DomainChangedEvent>().Single();
        Assert.That(enemyEvt.Side, Is.EqualTo(ECombatSide.Enemy));
        Assert.That(enemyEvt.CurrentDomainId, Is.EqualTo("domain_enemy"));
        Assert.That(sim.DomainManager.ResolveDisplayDomainId(), Is.EqualTo("domain_enemy"));

        // Clearing enemy domain falls back to surviving player domain
        sim.DomainManager.ClearEnemyDomain();
        var clearEnemy = sim.Presentation.Drain().OfType<DomainChangedEvent>().Single();
        Assert.That(clearEnemy.PreviousDomainId, Is.EqualTo("domain_enemy"));
        Assert.That(clearEnemy.CurrentDomainId, Is.Null);
        Assert.That(sim.DomainManager.ResolveDisplayDomainId(), Is.EqualTo("domain_b"));

        // Turn end expires player domain (turns = 1)
        sim.DomainManager.FireTurnEndHooks();
        var expired = sim.Presentation.Drain().OfType<DomainChangedEvent>().Single();
        Assert.That(expired.Side, Is.EqualTo(ECombatSide.Player));
        Assert.That(expired.PreviousDomainId, Is.EqualTo("domain_b"));
        Assert.That(expired.CurrentDomainId, Is.Null);
        Assert.That(sim.DomainManager.ResolveDisplayDomainId(), Is.Null);
    }

    [Test]
    public void Recasting_same_domain_reclaims_display_priority_and_events_keep_their_own_backdrops()
    {
        using var sim = BuildDomainSim();
        sim.DomainManager.TrySetPlayerDomain("domain_a");
        sim.DomainManager.TrySetEnemyDomain("domain_enemy");
        sim.DomainManager.TrySetPlayerDomain("domain_a");
        sim.DomainManager.ClearPlayerDomain();
        sim.DomainManager.ClearEnemyDomain();
        var changes = sim.Presentation.Drain().OfType<DomainChangedEvent>().ToArray();
        Assert.That(changes.Select(e => e.DisplayDomainId), Is.EqualTo(
            new string?[] { "domain_a", "domain_enemy", "domain_a", "domain_enemy", null }));
    }

    private static CombatSimulation BuildActiveSkillSim(string characterId, int tierCount)
    {
        var skills = new Dictionary<string, SkillDto>(StringComparer.Ordinal);
        var chain = new List<ActiveSkillChainEntryDto>();
        for (var i = 0; i < tierCount; i++)
        {
            var id = $"test_active_{i}";
            skills[id] = new SkillDto
            {
                Id = id,
                AnimationId = $"bach.t{i + 1}",
                SfxId = $"sfx.bach.t{i + 1}",
                TargetOverride = new TargetSpecDto { Side = ETargetSide.Enemy, Scope = ETargetScope.Single, TargetCount = 1 },
            };
            chain.Add(new ActiveSkillChainEntryDto { SkillId = id, Cooldown = i == 0 ? 4 : 6 });
        }

        var defs = CombatTestHelper.CreateFullRegistry(skills: skills);
        var attributes = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.InitialEnergy] = 5f,
            [AttributeIds.MaxEnergy] = 5f,
        };
        var character = CharacterBattleInstance.CreateForTests(characterId, attributes, activeSkillChain: chain, element: EElement.Green);
        return new CombatSimulation(
            new PlayerTeamState([character], sharedMaxHp: 100),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 100)]),
            new CombatRuleEngine([]),
            defs,
            ECombatPhase.Player);
    }

    private static CombatSimulation BuildDomainSim()
    {
        var gameplayEffects = new Dictionary<string, GameplayEffectDefDto>(StringComparer.Ordinal)
        {
            ["domain_a"] = new() { Id = "domain_a" },
            ["domain_b"] = new() { Id = "domain_b" },
            ["domain_enemy"] = new() { Id = "domain_enemy" },
        };
        var defs = CombatTestHelper.CreateFullRegistry(gameplayEffects: gameplayEffects);
        var attributes = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.InitialEnergy] = 5f,
            [AttributeIds.MaxEnergy] = 5f,
        };
        var character = CharacterBattleInstance.CreateForTests("carter", attributes);
        return new CombatSimulation(
            new PlayerTeamState([character], sharedMaxHp: 100),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 100)]),
            new CombatRuleEngine([]),
            defs,
            ECombatPhase.Player);
    }
}
