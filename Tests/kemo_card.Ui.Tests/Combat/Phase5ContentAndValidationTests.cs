using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Gas.Executions;
using KemoCard.Frame.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>Phase 5（T12–T13）回归：内容准入校验加固、级联剔除、出货内容修复（药水/负面标签/cardPhaseOnly/卡面字段）。</summary>
[TestFixture]
public sealed class Phase5ContentAndValidationTests
{
    private static readonly string[] FixedDebuffIds =
    [
        "cupid_peace",
        "perseus_battle_pressure",
        "perseus_mirror_weakness",
        "perseus_valor_debuff",
        "perseus_valor_empowered",
        "reinhardt_normal_attack_vulnerable",
        "turing_attack_down",
        "turing_damage_taken_up",
        "turing_magic_def_down",
        "turing_radix_weaken",
        "kagi_roar_weakness",
    ];

    private static readonly string[] CardPhaseOnlyActiveSkillIds =
    [
        "alpha_centauri_centaur_alpha",
        "einstein_myriad_grace",
        "einstein_charge_one",
        "anubis_tomb_officiant",
        "betelgeuse_orion_alpha",
    ];

    [OneTimeSetUp]
    public void OneTimeSetUp() => BaseGameContent.RegisterBuiltinConditions();

    [Test]
    public void Registry_rebuild_cascades_removal_from_invalid_effect_to_skill_card_and_character()
    {
        var bundle = ModDefinitionsBundle.Empty with
        {
            Effects = new Dictionary<string, EffectDto>
            {
                ["eff.bad"] = new() { Id = "eff.bad", Kind = EEffectKind.ModifyStat },
            },
            Skills = new Dictionary<string, SkillDto>
            {
                ["skill.uses_bad"] = new()
                {
                    Id = "skill.uses_bad",
                    EffectRefs = [new EffectRefDto { EffectId = "eff.bad" }],
                },
            },
            Cards = new Dictionary<string, CardDto>
            {
                ["card.uses_bad"] = new()
                {
                    Id = "card.uses_bad",
                    SkillRefs = [new SkillRefDto { SkillId = "skill.uses_bad" }],
                },
            },
            Characters = new Dictionary<string, CharacterDto>
            {
                ["char.uses_bad"] = new()
                {
                    Id = "char.uses_bad",
                    Cards = ["card.uses_bad"],
                },
            },
        };

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", bundle)], out var report);

        Assert.That(registry.Contains(EContentCategory.Effect, "eff.bad"), Is.False);
        Assert.That(registry.Contains(EContentCategory.Skill, "skill.uses_bad"), Is.False);
        Assert.That(registry.Contains(EContentCategory.Card, "card.uses_bad"), Is.False);
        Assert.That(registry.Contains(EContentCategory.Character, "char.uses_bad"), Is.False);
        Assert.That(report.RemovedValidationErrors.Select(e => e.Category), Does.Contain(EContentCategory.Character));
        Assert.That(new ContentDefinitionValidator().Validate(registry.Store), Is.Empty);
    }

    [Test]
    public void Validator_rejects_dangling_active_skill_chain_and_invalid_cooldown()
    {
        var store = new GameDefinitionStore();
        store.SkillsMutable["skill.ok"] = new SkillDto { Id = "skill.ok" };
        store.CharactersMutable["char.bad_chain"] = new CharacterDto
        {
            Id = "char.bad_chain",
            ActiveSkillChain =
            [
                new ActiveSkillChainEntryDto { SkillId = "skill.missing", Cooldown = 2 },
                new ActiveSkillChainEntryDto { SkillId = "skill.ok", Cooldown = 0 },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.Category == EContentCategory.Character && e.Message.Contains("skill.missing")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Character && e.Message.Contains("cooldown")), Is.True);
    }

    [Test]
    public void Validator_rejects_dangling_gameplay_effect_id_on_actions_effects_and_ref_overrides()
    {
        var store = new GameDefinitionStore();
        store.GameplayEffectsMutable["ge.existing"] = new GameplayEffectDefDto { Id = "ge.existing" };
        store.EffectsMutable["eff.domain_missing"] = new EffectDto
        {
            Id = "eff.domain_missing",
            Kind = EEffectKind.SetDomain,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.ghost" },
        };
        store.SkillActionsMutable["act.ge_missing"] = new SkillActionDto
        {
            Id = "act.ge_missing",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.ghost" },
        };
        store.SkillActionsMutable["act.domain_ok"] = new SkillActionDto
        {
            Id = "act.domain_ok",
            Kind = ESkillActionKind.SetDomain,
            Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.existing" },
        };
        store.SkillsMutable["skill.bad_override"] = new SkillDto
        {
            Id = "skill.bad_override",
            ActionRefs =
            [
                new SkillActionRefDto
                {
                    ActionId = "act.domain_ok",
                    Params = new Dictionary<string, object> { ["gameplayEffectId"] = "ge.ghost_override" },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.Category == EContentCategory.Effect && e.DefinitionId == "eff.domain_missing"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.SkillAction && e.DefinitionId == "act.ge_missing"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Skill && e.DefinitionId == "skill.bad_override"), Is.True);
    }

    [Test]
    public void Validator_rejects_non_finite_numeric_values_negative_card_cost_and_unsupported_ge_magnitude()
    {
        var store = new GameDefinitionStore();
        store.AttributesMutable[AttributeIds.Health] = new AttributeDefDto { Id = AttributeIds.Health };
        store.EnemiesMutable["enemy.nan"] = new EnemyDto
        {
            Id = "enemy.nan",
            MaxHp = 10,
            BaseAttributes = new Dictionary<string, float> { [AttributeIds.PhysicalAttack] = float.PositiveInfinity },
        };
        store.BattlesMutable["battle.nan"] = new BattleDto
        {
            Id = "battle.nan",
            Waves =
            [
                new BattleWaveDto
                {
                    EnemySpawns = [new EnemySpawnDto { EnemyId = "enemy.nan", HpScale = double.NaN }],
                },
            ],
        };
        store.OrbTypesMutable["orb.nan"] = new OrbTypeDto
        {
            Id = "orb.nan",
            DealsDamage = true,
            DamageKind = EDamageKind.Physical,
            PerOrbAmount = float.NaN,
        };
        store.CardsMutable["card.neg_cost"] = new CardDto
        {
            Id = "card.neg_cost",
            Cost = -1,
            TargetCount = 0,
        };
        store.GameplayEffectsMutable["ge.bad_mag"] = new GameplayEffectDefDto
        {
            Id = "ge.bad_mag",
            LifestealScale = float.NaN,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Health,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Custom },
                },
            ],
        };

        var errors = new ContentDefinitionValidator().Validate(store);

        Assert.That(errors.Any(e => e.Category == EContentCategory.Enemy && e.DefinitionId == "enemy.nan"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Battle && e.DefinitionId == "battle.nan"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.OrbType && e.DefinitionId == "orb.nan"), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Card && e.Message.Contains("cost")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.Card && e.Message.Contains("targetCount")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.GameplayEffect && e.Message.Contains("lifestealScale")), Is.True);
        Assert.That(errors.Any(e => e.Category == EContentCategory.GameplayEffect && e.Message.Contains("Custom")), Is.True);
    }

    [Test]
    public void CombatContentValidator_rejects_player_slot_heal_on_items_and_action_refs()
    {
        var healGe = new GameplayEffectDefDto
        {
            Id = "ge.heal_instant",
            DurationPolicy = EDurationPolicy.Instant,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Health,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 15f },
                },
            ],
        };
        var bundle = ModDefinitionsBundle.Empty with
        {
            Attributes = new Dictionary<string, AttributeDefDto> { [AttributeIds.Health] = new() { Id = AttributeIds.Health } },
            GameplayEffects = new Dictionary<string, GameplayEffectDefDto> { [healGe.Id] = healGe },
            SkillActions = new Dictionary<string, SkillActionDto>
            {
                ["act.heal"] = new()
                {
                    Id = "act.heal",
                    Kind = ESkillActionKind.ApplyGameplayEffect,
                    Params = new Dictionary<string, object> { ["gameplayEffectId"] = healGe.Id },
                },
            },
            Skills = new Dictionary<string, SkillDto>
            {
                ["skill.heal"] = new()
                {
                    Id = "skill.heal",
                    ActionRefs = [new SkillActionRefDto { ActionId = "act.heal" }],
                },
            },
            Items = new Dictionary<string, ItemDto>
            {
                ["item.bad_heal"] = new()
                {
                    Id = "item.bad_heal",
                    Kind = EItemKind.Consumable,
                    TargetSpec = new TargetSpecDto { Side = ETargetSide.Self, Scope = ETargetScope.Self },
                    UseSkillRefs = [new SkillRefDto { SkillId = "skill.heal" }],
                },
            },
        };
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", bundle)], out _);

        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var error), Is.False);
        Assert.That(error, Does.Contain("item.bad_heal"));
    }

    [Test]
    public void CombatContentValidator_TryValidateMarbleActiveSkills_passes_base_game_and_rejects_unmarked_skills()
    {
        var baseRegistry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.RemovedValidationErrors, Is.Empty);
        Assert.That(CombatContentValidator.TryValidateHealTargeting(baseRegistry, out var healError), Is.True, healError);
        Assert.That(CombatContentValidator.TryValidateMarbleActiveSkills(baseRegistry, out var marbleError), Is.True, marbleError);

        var badDiscardBundle = ModDefinitionsBundle.Empty with
        {
            SkillActions = new Dictionary<string, SkillActionDto>
            {
                ["act.discard"] = new()
                {
                    Id = "act.discard",
                    Kind = ESkillActionKind.Discard,
                    Params = new Dictionary<string, object> { ["count"] = 1 },
                },
            },
            Skills = new Dictionary<string, SkillDto>
            {
                ["skill.unmarked_discard"] = new()
                {
                    Id = "skill.unmarked_discard",
                    ActionRefs = [new SkillActionRefDto { ActionId = "act.discard" }],
                },
            },
            Characters = new Dictionary<string, CharacterDto>
            {
                ["char.test"] = new()
                {
                    Id = "char.test",
                    ActiveSkillChain = [new ActiveSkillChainEntryDto { SkillId = "skill.unmarked_discard", Cooldown = 1 }],
                },
            },
        };
        var badRegistry = new GameDefinitionRegistry();
        badRegistry.Rebuild([new ModContentBundle("test.mod", badDiscardBundle)], out _);

        Assert.That(CombatContentValidator.TryValidateMarbleActiveSkills(badRegistry, out var discardError), Is.False);
        Assert.That(discardError, Does.Contain("skill.unmarked_discard"));
    }

    [Test]
    public void Shipped_health_potion_always_heals_exact_20_hp_regardless_of_selected_character_scaling()
    {
        var registry = BaseGameContent.BuildRegistry();
        var sim = CreateShippedSimulation(registry);
        sim.Items.Restore([], ["health_potion"]);

        // 给 0 号角色叠高额回复量与 +50% 治疗输出；使用队伍消耗品治疗药水必须恒定回 20 点。
        var casterAsc = sim.PlayerTeam.Characters[0].Asc;
        casterAsc.SetBaseValue(AttributeIds.HealPower, 100f);
        casterAsc.SetBaseValue(AttributeIds.HealingDealtScale, 0.5f);

        sim.PlayerTeam.ApplySharedDamage(50f);
        var before = sim.PlayerTeam.SharedHpExact;

        var result = sim.TryApply(new UseConsumableCommand(0, "health_potion", 0, []));

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(sim.PlayerTeam.SharedHpExact - before, Is.EqualTo(20f).Within(0.001f));
    }

    [Test]
    public void Lifesteal_bypasses_healing_dealt_scale()
    {
        var lifestealGe = new GameplayEffectDefDto
        {
            Id = "ge.lifesteal_attack",
            DurationPolicy = EDurationPolicy.Instant,
            LifestealScale = 0.2f,
            Executions =
            [
                new ExecutionDefDto
                {
                    Kind = DamageExecution.DamageKind,
                    DamageType = "Physical",
                    AttackScale = 0f,
                },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            attributes: new Dictionary<string, AttributeDefDto>
            {
                [AttributeIds.Health] = new() { Id = AttributeIds.Health },
                [AttributeIds.MaxHealth] = new() { Id = AttributeIds.MaxHealth },
                [AttributeIds.PhysicalAttack] = new() { Id = AttributeIds.PhysicalAttack },
                [AttributeIds.PhysicalDefense] = new() { Id = AttributeIds.PhysicalDefense },
                [AttributeIds.HealingDealtScale] = new() { Id = AttributeIds.HealingDealtScale },
            },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>
            {
                [lifestealGe.Id] = lifestealGe,
            });
        var players = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"p{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 100f,
                [AttributeIds.Health] = 100f,
                [AttributeIds.PhysicalAttack] = 0f,
                [AttributeIds.HealingDealtScale] = i == 0 ? 1.0f : 0f,
            }))
            .ToArray();
        var enemy = new EnemyUnit("enemy-0", "dummy", new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 200f,
            [AttributeIds.Health] = 200f,
            [AttributeIds.PhysicalDefense] = 0f,
        });
        var sim = new CombatSimulation(
            new PlayerTeamState(players, sharedMaxHp: 300),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            runSeed: 42);
        sim.PlayerTeam.ApplySharedDamage(80f);
        var before = sim.PlayerTeam.SharedHpExact;

        var applicator = new GameplayEffectApplicator(registry);
        applicator.ApplyToTargets(
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0)],
            lifestealGe.Id,
            new Dictionary<string, object> { ["Amount"] = 100f });

        Assert.That(sim.PlayerTeam.SharedHpExact - before, Is.EqualTo(20f).Within(0.001f),
            "吸血应按实际生命损失的 20% 结算（20 点），绕过施法者的 HealingDealtScale（+100%）。");
    }

    [Test]
    public void Shipped_fixed_debuff_buffs_are_tagged_as_debuff_and_dispellable()
    {
        var registry = BaseGameContent.BuildRegistry();
        var sim = CreateShippedSimulation(registry);
        var target = new CombatTargetRef(ECombatSide.Player, 0);

        foreach (var buffId in FixedDebuffIds)
        {
            Assert.That(registry.Store.TryGetBuff(buffId, out var buff), Is.True, $"缺少 buff: {buffId}");
            Assert.That(buff.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag), Is.True, $"{buffId} 应包含可识别的负面标签");
            Assert.That(sim.Buffs.Apply(sim, target, buffId).Success, Is.True, $"施加 {buffId} 失败");
        }

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All.Count, Is.GreaterThanOrEqualTo(FixedDebuffIds.Length - 1));
        var removed = sim.Buffs.DispelDebuffs(sim, target);
        Assert.That(removed, Is.GreaterThan(0));

        foreach (var buffId in FixedDebuffIds)
            Assert.That(sim.PlayerTeam.Characters[0].Buffs.All.Any(b => b.Def.Id == buffId), Is.False, $"{buffId} 应被 DispelDebuffs 驱散");
    }

    [Test]
    public void Shipped_card_phase_only_active_skills_and_chalux_card_metadata_are_aligned()
    {
        var registry = BaseGameContent.BuildRegistry();

        foreach (var skillId in CardPhaseOnlyActiveSkillIds)
        {
            Assert.That(registry.Store.TryGetSkill(skillId, out var skill), Is.True, $"缺少主动技: {skillId}");
            Assert.That(skill.CardPhaseOnly, Is.True, $"{skillId} 必须声明 cardPhaseOnly: true");
        }

        Assert.That(registry.Store.TryGetCard("chalux_resplendent_path", out var chaluxCard), Is.True);
        Assert.That(chaluxCard.TargetCount, Is.EqualTo(1));

        // 真实进入弹珠阶段，验证第 1 档主动技 betelgeuse_orion_alpha（cooldown=6）被命令层拒绝
        var sim = CreateShippedSimulation(registry, partyCharacterIds: ["betelgeuse", "chalux", "einstein"]);
        var betelgeuse = sim.PlayerTeam.Characters[0];
        betelgeuse.GainSkillCounter(Math.Max(0, 6 - betelgeuse.SkillCounter));
        var tier = betelgeuse.ResolveCastableTier();
        Assert.That(tier, Is.EqualTo(0));
        Assert.That(betelgeuse.ActiveSkillChain[tier].SkillId, Is.EqualTo("betelgeuse_orion_alpha"));
        var endCardResult = sim.TryApply(new EndTurnCommand());
        Assert.That(endCardResult.Success, Is.True, endCardResult.Error);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));

        var castResult = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(castResult.Success, Is.False);
        Assert.That(castResult.Error, Is.EqualTo("UI_COMBAT_MARBLE_ACTION_INVALID"));
    }

    private static CombatSimulation CreateShippedSimulation(
        GameDefinitionRegistry registry,
        string[]? partyCharacterIds = null)
    {
        var ids = partyCharacterIds ?? ["chalux", "einstein", "betelgeuse"];
        var party = ids.Select(id => new CharacterInstance(registry.Store.Characters[id])).ToArray();
        var battle = registry.Store.Battles.Values.First();
        var sim = CombatSimulationFactory.TryCreate(
            battle,
            party,
            registry,
            new HostRng(42, "phase5-test"),
            runSeed: 42,
            runRuleIds: null,
            scriptHost: null,
            modId: "base.game",
            catalog: new CombatRuleCatalog(),
            out var error);
        Assert.That(sim, Is.Not.Null, error);
        sim!.AdvancePhase();
        return sim;
    }
}