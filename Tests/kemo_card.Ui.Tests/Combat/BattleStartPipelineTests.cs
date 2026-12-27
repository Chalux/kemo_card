using System.Globalization;
using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run.Ui.CombatUi;
using KemoCard.Mod.Run;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>?? �6.1 / �1.2?BattleStart ???? ? ???? SharedHp ? ???? 5 ? ???????</summary>
[TestFixture]
public sealed class BattleStartPipelineTests
{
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
            return true;
        }
    }

    private sealed class LockProbeScriptHost : IContentEffectScriptHost
    {
        public PlayerTeamState? Team { get; set; }
        public List<bool> Observed { get; } = [];

        public bool TryExecute(
            string modId,
            string scriptPath,
            string scriptEntry,
            IReadOnlyDictionary<string, object>? context,
            out IReadOnlyList<Dictionary<string, object>> proposedEffects)
        {
            Observed.Add(Team?.SharedHpLocked ?? false);
            proposedEffects = [];
            return true;
        }
    }

    #region ????

    [Test]
    public void Injected_skills_execute_once_each_in_list_order()
    {
        var host = new RecordingScriptHost();
        using var sim = Build(
            [
                new BattleStartSkillEntry("skill.passive_a", 0),
                new BattleStartSkillEntry("skill.passive_b", 1),
                new BattleStartSkillEntry("skill.modifier", -1),
            ],
            scriptHost: host);

        sim.RunBattleStart();

        Assert.That(host.Invocations, Is.EqualTo(new[] { "passive_a.js", "passive_b.js", "modifier.js" }));
    }

    [Test]
    public void Unknown_skill_id_is_skipped_softly()
    {
        var host = new RecordingScriptHost();
        using var sim = Build(
            [
                new BattleStartSkillEntry("skill.does_not_exist", 0),
                new BattleStartSkillEntry("skill.passive_a", 0),
            ],
            scriptHost: host);

        sim.RunBattleStart();

        Assert.That(host.Invocations, Is.EqualTo(new[] { "passive_a.js" }));
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
    }

    #endregion

    #region SharedHp ???????

    [TestCase(false)]
    [TestCase(true)]
    public void Locked_shared_hp_blocks_writes_and_counts_the_attempt(bool heal)
    {
        using var sim = Build([]);
        var team = sim.PlayerTeam;
        if (heal)
            team.ApplySharedDamage(5);
        var before = team.SharedHp;

        team.SharedHpLocked = true;
        if (heal)
            team.HealShared(7);
        else
            team.ApplySharedDamage(7);

        Assert.That(team.SharedHp, Is.EqualTo(before), "锁定时任何写入都不生效");
        Assert.That(team.BlockedSharedHpWriteCount, Is.EqualTo(1));
    }

    [Test]
    public void Injected_slot_damage_is_blocked_end_to_end_by_the_write_lock()
    {
        using var sim = Build([new BattleStartSkillEntry("skill.shared_damage", 0)]);

        sim.RunBattleStart();

        Assert.That(
            sim.PlayerTeam.BlockedSharedHpWriteCount,
            Is.EqualTo(1),
            "??????????????????? �1.2 BattleStart ?????");
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp));
    }

    [Test]
    public void Injected_team_damage_and_heal_are_blocked_end_to_end_by_the_write_lock()
    {
        using var sim = Build(
            [
                new BattleStartSkillEntry("skill.team_damage", 0),
                new BattleStartSkillEntry("skill.team_heal", 0),
            ]);

        sim.RunBattleStart();

        Assert.That(sim.PlayerTeam.BlockedSharedHpWriteCount, Is.EqualTo(2), "Team ?????????????");
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp));
    }

    [Test]
    public void Shared_hp_is_locked_while_injected_skills_run()
    {
        var probe = new LockProbeScriptHost();
        using var sim = Build([new BattleStartSkillEntry("skill.passive_a", 0)], scriptHost: probe);
        probe.Team = sim.PlayerTeam;

        sim.RunBattleStart();

        Assert.That(probe.Observed, Is.EqualTo(new[] { true }), "????????????????");
        Assert.That(sim.PlayerTeam.SharedHpLocked, Is.False, "?????");
    }

    [Test]
    public void Shared_hp_lock_is_released_after_battle_start()
    {
        using var sim = Build([]);

        sim.RunBattleStart();
        sim.PlayerTeam.ApplySharedDamage(3);

        Assert.That(sim.PlayerTeam.SharedHpLocked, Is.False);
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp - 3));
    }

    [Test]
    public void Max_health_change_from_injection_is_reflected_before_the_fill()
    {
        using var sim = Build([new BattleStartSkillEntry("skill.buff_max_health", 0)]);
        var maxBefore = sim.PlayerTeam.MaxHp;

        sim.RunBattleStart();

        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(maxBefore + 20), "MaxSharedHp ???????");
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp), "?????????");
    }

    [Test]
    public void FreezeAndFillSharedHp_is_blocked_by_nothing_and_tops_up_to_max()
    {
        using var sim = Build([]);
        sim.PlayerTeam.ApplySharedDamage(10);

        sim.PlayerTeam.FreezeAndFillSharedHp();

        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp));
    }

    #endregion

    #region ???????????

    [Test]
    public void Opening_draw_fills_ten_shared_spaces_in_deck_order()
    {
        using var sim = Build([]);

        sim.RunBattleStart();

        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(10));
        Assert.That(sim.PlayerTeam.Characters[^1].HandSlots.Count(slot => !slot.IsEmpty), Is.EqualTo(8));
    }

    [Test]
    public void Battle_start_enters_player_phase_and_runs_the_first_phase_pipeline()
    {
        using var sim = Build([], initialEnergy: 2, maxEnergy: 5, skillCounterCap: 3);

        sim.RunBattleStart();

        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
        var character = sim.PlayerTeam.Characters[0];
        Assert.That(character.CurrentEnergy, Is.EqualTo(2), "???????? +1");
        Assert.That(character.AvailableEnergy, Is.EqualTo(2));
        Assert.That(character.SkillCounter, Is.EqualTo(1), "??? S ? +1");
        Assert.That(sim.IsFirstPlayerPhase, Is.False, "????????");
    }

    [Test]
    public void Opening_draw_does_not_consume_the_first_phase_shuffle_budget()
    {
        // ?? 5 ??????????????????? 5 ??????????????????
        using var sim = Build([], deckSize: 5);
        sim.RunBattleStart();
        foreach (var character in sim.PlayerTeam.Characters)
            DumpHandToGraveyard(character, 5);

        PlayerPhasePipeline.Run(sim, isFirstPlayerPhase: false);

        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(sim.PlayerTeam.Characters.Count));
    }

    [Test]
    public void Advance_from_battle_start_runs_the_full_pipeline()
    {
        using var sim = Build([], phase: ECombatPhase.BattleStart);

        sim.AdvancePhase();

        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(
            sim.PlayerTeam.CardPiles.HandCount,
            Is.EqualTo(CombatConstants.TeamHandLimit));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(sim.PlayerTeam.MaxHp));
    }

    #endregion

    private static void DumpHandToGraveyard(CharacterBattleInstance character, int count)
    {
        var dumped = 0;
        foreach (var slot in character.HandSlots)
        {
            if (dumped >= count || slot.IsEmpty) continue;
            character.MoveHandCardToGraveyard(slot.RuntimeInstanceId!);
            dumped++;
        }
    }

    private static CombatSimulation Build(
        IReadOnlyList<BattleStartSkillEntry> battleStartSkills,
        int initialEnergy = 0,
        int maxEnergy = 3,
        int deckSize = 8,
        int skillCounterCap = 0,
        int characterCount = 4,
        ECombatPhase phase = ECombatPhase.BattleStart,
        IContentEffectScriptHost? scriptHost = null)
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            skills: new Dictionary<string, SkillDto>
            {
                ["skill.passive_a"] = ScriptSkill("skill.passive_a", "passive_a.js"),
                ["skill.passive_b"] = ScriptSkill("skill.passive_b", "passive_b.js"),
                ["skill.modifier"] = ScriptSkill("skill.modifier", "modifier.js"),
                ["skill.shared_damage"] = new()
                {
                    Id = "skill.shared_damage",
                    EffectRefs = [new EffectRefDto { EffectId = "effect.shared_damage" }],
                    TargetOverride = new TargetSpecDto { Side = ETargetSide.Self, Scope = ETargetScope.Self },
                },
                ["skill.shared_heal"] = new()
                {
                    Id = "skill.shared_heal",
                    EffectRefs = [new EffectRefDto { EffectId = "effect.shared_heal" }],
                    TargetOverride = new TargetSpecDto { Side = ETargetSide.Self, Scope = ETargetScope.Self },
                },
                ["skill.team_damage"] = new()
                {
                    Id = "skill.team_damage",
                    EffectRefs = [new EffectRefDto { EffectId = "effect.shared_damage" }],
                    TargetOverride = new TargetSpecDto { Side = ETargetSide.Ally, Scope = ETargetScope.Team },
                },
                ["skill.team_heal"] = new()
                {
                    Id = "skill.team_heal",
                    EffectRefs = [new EffectRefDto { EffectId = "effect.shared_heal" }],
                    TargetOverride = new TargetSpecDto { Side = ETargetSide.Ally, Scope = ETargetScope.Team },
                },
                ["skill.buff_max_health"] = new()
                {
                    Id = "skill.buff_max_health",
                    ActionRefs = [new SkillActionRefDto { ActionId = "action.buff_max_health" }],
                },
            },
            effects: new Dictionary<string, EffectDto>
            {
                ["effect.shared_damage"] = new()
                {
                    Id = "effect.shared_damage",
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 7 },
                },
                ["effect.shared_heal"] = new()
                {
                    Id = "effect.shared_heal",
                    Kind = EEffectKind.Heal,
                    Params = new Dictionary<string, object> { ["amount"] = 7 },
                },
            },
            attributes: new Dictionary<string, AttributeDefDto>
            {
                [AttributeIds.MaxHealth] = new() { Id = AttributeIds.MaxHealth },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                ["ge.buff_max_health"] = new()
                {
                    Id = "ge.buff_max_health",
                    DurationPolicy = EDurationPolicy.Instant,
                    StackingPolicy = EStackingPolicy.None,
                    MaxStacks = 1,
                    Modifiers =
                    [
                        new AttributeModifierDefDto
                        {
                            AttributeId = AttributeIds.MaxHealth,
                            Operation = EAttributeModifierOp.Add,
                            Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 20f },
                        },
                    ],
                },
            },
            skillActions: new Dictionary<string, SkillActionDto>
            {
                ["action.buff_max_health"] = new()
                {
                    Id = "action.buff_max_health",
                    Kind = ESkillActionKind.ApplyGameplayEffect,
                    Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.buff_max_health" },
                },
                ["action.passive_a.js"] = ScriptAction("action.passive_a.js", "passive_a.js"),
                ["action.passive_b.js"] = ScriptAction("action.passive_b.js", "passive_b.js"),
                ["action.modifier.js"] = ScriptAction("action.modifier.js", "modifier.js"),
            });

        var characters = Enumerable.Range(0, characterCount)
            .Select(i => CharacterBattleInstance.CreateForTests(
                $"c{i}",
                new Dictionary<string, float>(StringComparer.Ordinal)
                {
                    [AttributeIds.MaxHealth] = 10f,
                    [AttributeIds.InitialEnergy] = initialEnergy,
                    [AttributeIds.MaxEnergy] = maxEnergy,
                },
                Enumerable.Range(0, deckSize).Select(n => new CardRuntimeEntry("test.card", $"rt-c{i}-{n}")),
                skillCounterCap))
            .ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: 10 * characterCount),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 100)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: phase,
            scriptHost: scriptHost,
            battleStartSkills: battleStartSkills);
    }

    private static SkillDto ScriptSkill(string id, string scriptPath) => new()
    {
        Id = id,
        ActionRefs = [new SkillActionRefDto { ActionId = $"action.{scriptPath}" }],
    };

    private static SkillActionDto ScriptAction(string id, string scriptPath) => new()
    {
        Id = id,
        Kind = ESkillActionKind.ExecuteScript,
        ScriptPath = scriptPath,
    };

    [Test]
    public void BattleStart_runs_passives_then_shared_modifiers_then_relics_then_freezes_shared_hp()
    {
        var order = new List<string>();
        var passiveBuff = new BuffDto
        {
            Id = "buff.passive_order",
            DurationType = EBuffDurationType.Permanent,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.MaxHealth,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 20f },
                },
            ],
            Hooks = new BuffEffectHooksDto
            {
                OnApply = [new EffectRefDto { EffectId = "eff.record_passive" }],
            },
        };
        var effPassive = new EffectDto { Id = "eff.record_passive", Kind = EEffectKind.ExecuteScript, ScriptPath = "s.lua", ScriptEntry = "passive" };
        var effMod = new EffectDto { Id = "eff.record_mod", Kind = EEffectKind.ExecuteScript, ScriptPath = "s.lua", ScriptEntry = "mod" };
        var effRelic = new EffectDto { Id = "eff.record_relic", Kind = EEffectKind.ExecuteScript, ScriptPath = "s.lua", ScriptEntry = "relic" };
        var skillMod = new SkillDto { Id = "skill.mod", EffectRefs = [new EffectRefDto { EffectId = effMod.Id }] };
        var skillRelic = new SkillDto { Id = "skill.relic", EffectRefs = [new EffectRefDto { EffectId = effRelic.Id }] };
        var relic = new ItemDto
        {
            Id = "item.relic_order",
            Kind = EItemKind.Relic,
            BattleStartSkillRefs = [new SkillRefDto { SkillId = skillRelic.Id }],
        };

        var bundle = new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with
        {
            Effects = new Dictionary<string, EffectDto>(StringComparer.Ordinal)
            {
                [effPassive.Id] = effPassive,
                [effMod.Id] = effMod,
                [effRelic.Id] = effRelic,
            },
            Buffs = new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [passiveBuff.Id] = passiveBuff },
            Skills = new Dictionary<string, SkillDto>(StringComparer.Ordinal)
            {
                [skillMod.Id] = skillMod,
                [skillRelic.Id] = skillRelic,
            },
            Items = new Dictionary<string, ItemDto>(StringComparer.Ordinal) { [relic.Id] = relic },
        });
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out _);

        var character = CharacterBattleInstance.CreateForTests("c0", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.MaxEnergy] = 5f,
            [AttributeIds.InitialEnergy] = 3f,
        });
        var host = new PhaseRecordingScriptHost(entry => order.Add(entry));
        using var sim = new CombatSimulation(
            new PlayerTeamState([character], sharedMaxHp: 100),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 50)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.BattleStart,
            scriptHost: host,
            battleStartSkills: [new BattleStartSkillEntry(skillMod.Id, -1)],
            initialBuffs: [new BattleStartBuffEntry(0, passiveBuff.Id)]);
        sim.Items.Restore([relic.Id], []);

        sim.RunBattleStart();

        Assert.That(order, Is.EqualTo(new[] { "passive", "mod", "relic" }),
            "开战管线必须严格按 被动(InitialBuffs) → 共享修饰(BattleStartSkills) → 遗物(Relics) 顺序执行");
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(120));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(120), "全部开战加成后统一冻结补满 SharedHp");
    }

    private sealed class PhaseRecordingScriptHost(Action<string> onCall) : IContentEffectScriptHost
    {
        public bool TryExecute(
            string modId,
            string scriptPath,
            string entryFunction,
            IReadOnlyDictionary<string, object>? context,
            out IReadOnlyList<Dictionary<string, object>> proposedEffects)
        {
            onCall(entryFunction);
            proposedEffects = [];
            return true;
        }
    }

    private sealed class CountStartRule : ICombatRule
    {
        public string Id => "count";
        public int Priority => 0;
        public int Count { get; private set; }
        public void OnTurnStart(CombatContext context) => Count++;
    }

    [Test]
    public void Rules_should_receive_first_and_subsequent_turn_start()
    {
        var rule = new CountStartRule();
        using var sim = BuildAuditStartSim(CombatTestHelper.CreateFullRegistry(), rules: [rule]);
        sim.RunBattleStart();
        sim.TransitionTo(ECombatPhase.Enemy);
        sim.AdvancePhase();
        Assert.That(rule.Count, Is.EqualTo(2));
    }

    [Test]
    public void Lethal_turn_start_hook_should_end_battle_before_player_input()
    {
        var damage = new EffectDto { Id = "fatal", Kind = EEffectKind.Damage, Params = new() { ["amount"] = 1000 } };
        var buff = new BuffDto
        {
            Id = "fatal", DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnTurnStart = [new() { EffectId = damage.Id, Params = new() { ["hookTargets"] = "team" } }] }
        };
        using var sim = BuildAuditStartSim(CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [damage.Id] = damage },
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }));
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
        sim.RunBattleStart();
        Assert.That(sim.PlayerTeam.IsDefeated, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
    }

    [Test]
    public void Terminal_turn_start_rejects_input_without_resource_refill()
    {
        var rule = new DefeatAtStartRule();
        using var sim = BuildAuditStartSim(CombatTestHelper.CreateFullRegistry(), rules: [rule]);
        sim.PlayerTeam.Characters[0].TryConsumeAvailableEnergy(3);
        sim.RunBattleStart();
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
        Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(2));
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.False);
    }

    private sealed class DefeatAtStartRule : ICombatRule
    {
        public string Id => "defeat";
        public int Priority => 0;
        public void OnTurnStart(CombatContext ctx) => ctx.Simulation.PlayerTeam.ApplySharedDamage(1000);
    }


    private static CombatSimulation BuildAuditStartSim(GameDefinitionRegistry registry, int enemyCount = 1,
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
