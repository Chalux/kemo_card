using System.Globalization;
using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class TeamDomainManagerTests
{
    [Test]
    public void SetDomain_replaces_existing_domain_on_same_team()
    {
        var gameplayEffects = new Dictionary<string, GameplayEffectDefDto>
        {
            ["domain_a"] = new()
            {
                Id = "domain_a",
                DurationPolicy = EDurationPolicy.Infinite,
                StackingPolicy = EStackingPolicy.None,
            },
            ["domain_b"] = new()
            {
                Id = "domain_b",
                DurationPolicy = EDurationPolicy.Infinite,
                StackingPolicy = EStackingPolicy.None,
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(gameplayEffects: gameplayEffects);
        var enemy = new EnemyUnit("e", "slime", 10);
        var sim = CombatSimulationTestBuilder.Minimal(enemy, registry);
        var manager = new TeamDomainManager(sim);

        Assert.That(manager.TrySetPlayerDomain("domain_a"), Is.True);
        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo("domain_a"));
        Assert.That(sim.PlayerTeam.Asc.ActiveEffects, Has.Count.EqualTo(1));

        Assert.That(manager.TrySetPlayerDomain("domain_b"), Is.True);
        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo("domain_b"));
        Assert.That(sim.PlayerTeam.Asc.ActiveEffects, Has.Count.EqualTo(1));
    }

    [Test]
    public void Player_and_enemy_domains_do_not_conflict()
    {
        var registry = CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
        {
            ["d1"] = new() { Id = "d1", DurationPolicy = EDurationPolicy.Infinite, StackingPolicy = EStackingPolicy.None },
            ["d2"] = new() { Id = "d2", DurationPolicy = EDurationPolicy.Infinite, StackingPolicy = EStackingPolicy.None },
        });
        var sim = CombatSimulationTestBuilder.Minimal(new EnemyUnit("e", "slime", 10), registry);
        var manager = new TeamDomainManager(sim);

        manager.TrySetPlayerDomain("d1");
        manager.TrySetEnemyDomain("d2");

        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo("d1"));
        Assert.That(sim.EnemyTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo("d2"));
    }

    #region P1：域 GE 的 Hooks 必须真的派发

    [Test]
    public void Combat_lifecycle_installs_hook_dispatcher_on_all_ascs()
    {
        var sim = CombatSimulationTestBuilder.Minimal(
            new EnemyUnit("e", "slime", 10),
            CombatTestHelper.CreateFullRegistry());

        Assert.That(sim.PlayerTeam.Asc.HookDispatcher, Is.Not.Null);
        Assert.That(sim.EnemyTeam.Asc.HookDispatcher, Is.Not.Null);
        Assert.That(sim.PlayerTeam.Characters.All(character => character.Asc.HookDispatcher is not null), Is.True);
        Assert.That(sim.EnemyTeam.Enemies.All(enemy => enemy.Asc.HookDispatcher is not null), Is.True);
    }

    [Test]
    public void Turn_start_hook_executes_declared_skill_action()
    {
        var host = new RecordingScriptHost();
        var registry = CombatTestHelper.CreateFullRegistry(
            skillActions: new Dictionary<string, SkillActionDto>
            {
                ["action.marker"] = new()
                {
                    Id = "action.marker",
                    Kind = ESkillActionKind.ExecuteScript,
                    ScriptPath = "effects/marker.js",
                    ScriptEntry = "execute",
                },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                ["domain_hooked"] = new()
                {
                    Id = "domain_hooked",
                    DurationPolicy = EDurationPolicy.Infinite,
                    StackingPolicy = EStackingPolicy.None,
                    Hooks = new GameplayEffectHooksDto
                    {
                        OnTurnStart = [new SkillActionRefDto { ActionId = "action.marker" }],
                    },
                },
            });
        var sim = BuildSimulation(registry, host);
        var manager = new TeamDomainManager(sim);

        Assert.That(manager.TrySetPlayerDomain("domain_hooked"), Is.True);
        manager.FireTurnStartHooks();

        Assert.That(host.Invocations, Does.Contain("effects/marker.js"), "域 GE 的 onTurnStart 钩子必须被执行");
    }

    [Test]
    public void Domain_without_hooks_does_not_invoke_script_host()
    {
        var host = new RecordingScriptHost();
        var registry = CombatTestHelper.CreateFullRegistry(
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                ["domain_plain"] = new()
                {
                    Id = "domain_plain",
                    DurationPolicy = EDurationPolicy.Infinite,
                    StackingPolicy = EStackingPolicy.None,
                },
            });
        var sim = BuildSimulation(registry, host);
        var manager = new TeamDomainManager(sim);

        manager.TrySetPlayerDomain("domain_plain");
        manager.FireTurnStartHooks();

        Assert.That(host.Invocations, Is.Empty);
    }

    private static CombatSimulation BuildSimulation(
        GameDefinitionRegistry registry,
        IContentEffectScriptHost host)
    {
        var character = CharacterBattleInstance.CreateForTests(
            "c0",
            new CharacterAttributes(10, 0, 0, 0, 0, 0, 0, 0));
        var player = new PlayerTeamState([character], sharedMaxHp: 10);
        var enemyTeam = new EnemyTeamState([new EnemyUnit("e", "slime", 10)]);
        return new CombatSimulation(
            player,
            enemyTeam,
            new CombatRuleEngine([]),
            registry,
            scriptHost: host,
            modId: "test.mod");
    }

    private sealed class RecordingScriptHost : IContentEffectScriptHost
    {
        public List<string> Invocations { get; } = [];

        public bool TryExecute(
            string modId,
            string scriptPath,
            string scriptEntry,
            IReadOnlyDictionary<string, object>? context,
            out IReadOnlyList<Dictionary<string, object>> proposedEffects)
        {
            Invocations.Add(scriptPath);
            proposedEffects = [];
            return false;
        }
    }

    #endregion

    [Test]
    public void Domain_failure_preserves_previous_domain_and_external_ge_removal_clears_domain_state()
    {
        var domainBuff = new BuffDto { Id = "test.dom_buff", DurationType = EBuffDurationType.Permanent };
        var domA = new GameplayEffectDefDto
        {
            Id = "ge.dom_a",
            DurationPolicy = EDurationPolicy.Infinite,
            GrantedTags = ["domain.a"],
            DomainBuffRefs = [new BuffRefDto { BuffId = domainBuff.Id }],
        };
        var domBlocked = new GameplayEffectDefDto
        {
            Id = "ge.dom_blocked",
            DurationPolicy = EDurationPolicy.Infinite,
            ApplicationRequiredTags = ["missing.required.tag"],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [domainBuff.Id] = domainBuff },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>(StringComparer.Ordinal)
            {
                [domA.Id] = domA,
                [domBlocked.Id] = domBlocked,
            });
        using var sim = NewDomainAlignSim(registry);

        Assert.That(sim.DomainManager.TrySetPlayerDomain(domA.Id), Is.True);
        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo(domA.Id));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(domainBuff.Id), Is.Not.Null);

        // 新领域不满足准入标签：必须失败且保留旧领域与领域 Buff。
        Assert.That(sim.DomainManager.TrySetPlayerDomain(domBlocked.Id), Is.False);
        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo(domA.Id), "新领域准入失败不得误拆旧领域");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(domainBuff.Id), Is.Not.Null);

        // 外部直接移除队伍 ASC 上的领域 GE：必须自动清空 ActiveDomain 并卸除领域 Buff。
        sim.PlayerTeam.Asc.RemoveActiveEffect(sim.PlayerTeam.ActiveDomain!.ActiveEffectHandle);
        Assert.That(sim.PlayerTeam.ActiveDomain, Is.Null, "领域 GE 被外部移除时必须同步清空 ActiveDomain");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(domainBuff.Id), Is.Null, "领域 Buff 必须随外部移除一并卸除");
    }


    private static CombatSimulation NewDomainAlignSim(
        GameDefinitionRegistry registry,
        int playerCount = 1,
        float playerMaxHp = 100f,
        float enemyMaxHp = 100f)
    {
        var characters = Enumerable.Range(0, playerCount).Select(i => CharacterBattleInstance.CreateForTests(
            $"c{i}",
            new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.MaxHealth] = playerMaxHp,
                [AttributeIds.Attack] = 10f,
                [AttributeIds.MaxEnergy] = 10f,
                [AttributeIds.InitialEnergy] = 10f,
            })).ToArray();
        var enemies = new[] { new EnemyUnit("e0", "slime", (int)enemyMaxHp) };
        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: (int)(playerCount * playerMaxHp)),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 42);
    }

    [Test]
    public void Team_hp_clamp_should_use_effective_max_including_domain()
    {
        var domain = new GameplayEffectDefDto
        {
            Id = "domain", DurationPolicy = EDurationPolicy.Infinite,
            Modifiers = [Add(AttributeIds.MaxHealth, 100)]
        };
        using var sim = BuildAuditDomainSim(CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [domain.Id] = domain },
            attributes: new Dictionary<string, AttributeDefDto> { [AttributeIds.MaxHealth] = new() { Id = AttributeIds.MaxHealth } }));
        Assert.That(sim.DomainManager.TrySetPlayerDomain(domain.Id), Is.True);
        sim.PlayerTeam.HealShared(50);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.MaxHealth, 35);
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(210));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(150));
    }

    [Test]
    public void Domain_turn_start_hook_may_replace_domain_without_collection_exception()
    {
        var action = new SkillActionDto
        {
            Id = "replace", Kind = ESkillActionKind.SetDomain,
            Params = new() { ["gameplayEffectId"] = "new" }
        };
        var old = new GameplayEffectDefDto
        {
            Id = "old", DurationPolicy = EDurationPolicy.Infinite,
            Hooks = new() { OnTurnStart = [new() { ActionId = action.Id }] }
        };
        var next = new GameplayEffectDefDto { Id = "new", DurationPolicy = EDurationPolicy.Infinite };
        using var sim = BuildAuditDomainSim(CombatTestHelper.CreateFullRegistry(skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [old.Id] = old, [next.Id] = next }));
        Assert.That(sim.DomainManager.TrySetPlayerDomain(old.Id), Is.True);
        Assert.DoesNotThrow(() => sim.DomainManager.FireTurnStartHooks());
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Domain_hook_replacement_preserves_the_new_slot_and_its_full_duration(bool applyHook)
    {
        var action = new SkillActionDto
        {
            Id = "replace", Kind = ESkillActionKind.SetDomain,
            Params = new() { ["gameplayEffectId"] = "new", ["turns"] = 1 }
        };
        var hooks = new GameplayEffectHooksDto
        {
            OnApply = applyHook ? [new() { ActionId = action.Id }] : [],
            OnTurnEnd = applyHook ? [] : [new() { ActionId = action.Id }],
        };
        var old = new GameplayEffectDefDto { Id = "old", DurationPolicy = EDurationPolicy.Infinite, Hooks = hooks };
        var next = new GameplayEffectDefDto { Id = "new", DurationPolicy = EDurationPolicy.Infinite };
        using var sim = BuildAuditDomainSim(CombatTestHelper.CreateFullRegistry(
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [old.Id] = old, [next.Id] = next },
            skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action }));
        Assert.That(sim.DomainManager.TrySetPlayerDomain(old.Id, null, turns: 5), Is.True);
        if (!applyHook)
            sim.DomainManager.FireTurnEndHooks();
        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo(next.Id));
        Assert.That(sim.PlayerTeam.Asc.ActiveEffects.Single().Def.Id, Is.EqualTo(next.Id));
        sim.DomainManager.FireTurnEndHooks();
        Assert.That(sim.PlayerTeam.ActiveDomain, Is.Null);
        Assert.That(sim.PlayerTeam.Asc.ActiveEffects, Is.Empty);
    }

    [Test]
    public void Self_side_team_scope_still_resolves_to_the_shared_ledger()
    {
        using var sim = BuildAuditDomainSim(CombatTestHelper.CreateFullRegistry());
        var targets = CombatTargeting.ResolvePlayerTargets(sim, ETargetSide.Self, ETargetScope.Team, 1, 0, [], out _);
        Assert.That(targets, Is.EqualTo(new[] { KemoCard.Mod.Combat.Runtime.CombatTargetRef.PlayerTeam }));
    }



    private static CombatSimulation BuildAuditDomainSim(GameDefinitionRegistry registry, int enemyCount = 1,
        IReadOnlyList<ICombatRule>? rules = null, BattleDto? battle = null,
        IContentEffectScriptHost? scriptHost = null, string modId = "test.mod")
    {
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            $"c{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 25,
                [AttributeIds.Attack] = 10,
                [AttributeIds.InitialEnergy] = 5,
                [AttributeIds.MaxEnergy] = 5,
            }, activeSkillChain: [new() { SkillId = "active", Cooldown = 1 }])).ToArray();
        foreach (var c in characters)
        {
            c.RefillAvailableEnergy();
            c.TickSkillCounter();
        }
        return new CombatSimulation(new PlayerTeamState(characters, 100),
            new EnemyTeamState(Enumerable.Range(0, enemyCount).Select(i => new EnemyUnit($"e{i}", "slime", 100))),
            new CombatRuleEngine(rules ?? []), registry, initialPhase: ECombatPhase.Player, battle: battle,
            scriptHost: scriptHost, modId: modId);
    }

    private static AttributeModifierDefDto Add(string attribute, float amount) => new()
    {
        AttributeId = attribute,
        Operation = EAttributeModifierOp.Add,
        Magnitude = new() { Kind = EMagnitudeKind.Scalar, Scalar = amount },
    };
}
