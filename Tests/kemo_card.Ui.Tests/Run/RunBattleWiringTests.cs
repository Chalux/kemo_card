using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run.Ui.CombatUi;
using KemoCard.Mod.Run;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

/// <summary>
/// Run 进入战斗必须走内容 + <c>CombatSimulationFactory</c> + BattleStart 管线，
/// 不得再退回硬编码敌人 / 空规则表 / <c>initialPhase: Player</c> 的占位构造。
/// </summary>
[TestFixture]
public sealed class RunBattleWiringTests
{
    [Test]
    public void StartBattle_applies_all_deployed_passives_in_definition_order()
    {
        var (controller, registry, rng) = BuildReadyRun();
        string[] passives = ["passive.z", "passive.a"];
        var character = controller.State.ActiveParty[1]!;
        foreach (var id in passives)
        {
            registry.Store.BuffsMutable[id] = new() { Id = id, DurationType = EBuffDurationType.Permanent };
            character.Definition!.Passives.Add(new() { BuffId = id });
        }

        using var simulation = controller.StartBattle(registry, rng, runSeed: 1);
        var party = simulation.PlayerTeam.Characters;
        Assert.That(party[1].Buffs.All.Select(buff => buff.Def.Id), Is.EqualTo(passives));
        Assert.That(party[0].Buffs.Find(passives[0]), Is.Null);
    }

    [Test]
    public void StartBattle_mounts_only_passives_unlocked_by_character_stars()
    {
        string[] passives = ["passive.1a", "passive.1b", "passive.2a", "passive.2b"];
        int[] stars = [1, 1, 2, 2];

        IReadOnlyList<string> MountForStars(int characterStars)
        {
            var (controller, registry, rng) = BuildReadyRun();
            var character = controller.State.ActiveParty[1]!;
            for (var i = 0; i < passives.Length; i++)
            {
                var id = passives[i];
                registry.Store.BuffsMutable[id] = new() { Id = id, DurationType = EBuffDurationType.Permanent };
                character.Definition!.Passives.Add(new() { BuffId = id, RequiredStars = stars[i] });
            }

            for (var s = 0; s < characterStars; s++)
                character.TryAddStars(1);

            using var simulation = controller.StartBattle(registry, rng, runSeed: 1);
            return simulation.PlayerTeam.Characters[1].Buffs.All.Select(b => b.Def.Id).ToArray();
        }

        Assert.That(MountForStars(0), Is.Empty, "0 星时 1/2 星被动均不生效");
        Assert.That(MountForStars(1), Is.EqualTo(new[] { "passive.1a", "passive.1b" }), "1 星时前两个被动生效");
        Assert.That(MountForStars(2), Is.EqualTo(passives), "2 星时全部 4 个被动生效");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void StartBattle_merges_role_card_pool_into_matching_role_character(bool owned)
    {
        var (controller, registry, rng) = BuildReadyRun(firstRole: ERole.Attack);
        registry.Store.CardsMutable["reward"] = new() { Id = "reward", Role = ERole.Attack, Stats = new() { HpCap = 10 } };
        if (owned)
            controller.State.AddCard("reward", ERole.Attack);

        using var sim = controller.StartBattle(registry, rng, runSeed: 1);

        Assert.That(sim.PlayerTeam.Characters[0].OwnedCardIds,
            owned ? Does.Contain("reward") : Does.Not.Contain("reward"));
    }

    [Test]
    public void StartBattle_comes_from_content_battle_definition()
    {
        var (controller, registry, rng) = BuildReadyRun();

        using var simulation = controller.StartBattle(registry, rng, runSeed: 1);

        Assert.That(simulation.Battle, Is.Not.Null, "必须挂上内容里的 BattleDto（波次 / 奖励来源）");
        Assert.That(simulation.Battle!.Id, Is.EqualTo(RunTestHelper.TestBattleId));
        Assert.That(simulation.WaveCount, Is.EqualTo(1));
        Assert.That(
            simulation.EnemyTeam.Enemies[0].DefinitionId,
            Is.EqualTo(RunTestHelper.TestEnemyId),
            "敌人必须来自内容定义，而不是硬编码的占位敌人");
    }

    /// <summary>
    /// BattleStart 管线（规格 §6.1）必须真的跑过：开局抽满手牌是它的可观测副作用之一。
    /// 旧实现以 <c>initialPhase: Player</c> 直接起手，手牌全空。
    /// </summary>
    [Test]
    public void StartBattle_runs_battle_start_pipeline_and_draws_opening_hand()
    {
        var (controller, registry, rng) = BuildReadyRun();

        using var simulation = controller.StartBattle(registry, rng, runSeed: 1);

        var cardsInHand = simulation.PlayerTeam.Characters.Sum(c => c.HandSlots.Count(s => !s.IsEmpty));
        Assert.That(cardsInHand, Is.GreaterThan(0), "BattleStart 开局抽牌未执行");
        Assert.That(simulation.Phase, Is.EqualTo(ECombatPhase.Player), "BattleStart 结束后应停在首个玩家阶段");
        Assert.That(simulation.IsFirstPlayerPhase, Is.False, "开战管线已消费首阶段标记");
    }

    [Test]
    public void StartBattle_fills_shared_hp_ledger()
    {
        var (controller, registry, rng) = BuildReadyRun();

        using var simulation = controller.StartBattle(registry, rng, runSeed: 1);

        Assert.That(simulation.PlayerTeam.SharedHp, Is.EqualTo(simulation.PlayerTeam.MaxHp));
    }

    [Test]
    public void StartBattle_throws_when_content_has_no_battle()
    {
        var (controller, _, rng) = BuildReadyRun();
        var emptyRegistry = CombatTestHelper.CreateFullRegistry();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            controller.StartBattle(emptyRegistry, rng, runSeed: 1));

        Assert.That(ex!.Message, Does.Contain("战斗定义"));
    }

    [Test]
    public void StartBattle_throws_when_battle_id_unknown()
    {
        var (controller, registry, rng) = BuildReadyRun();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            controller.StartBattle(registry, rng, runSeed: 1, battleId: "battle.nope"));

        Assert.That(ex!.Message, Does.Contain("battle.nope"));
    }

    private static (RunController Controller, GameDefinitionRegistry Registry, HostRng Rng) BuildReadyRun(
        ERole firstRole = ERole.None)
    {
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        var mod = new RunMod { Phase = ERunPhase.Event };
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var character = new CharacterInstance(
                new CharacterDto
                {
                    Id = $"hero_{i}",
                    Role = i == 0 ? firstRole : ERole.None,
                    Cards = [CombatSimulationTestBuilder.PartyHpCardId],
                },
                $"inst-{i}");
            mod.AddToCharacterPool(character);
            mod.PlayerStates[i].SetActiveCharacter(character);
        }

        return (new RunController(mod), registry, new HostRng(1, "battle"));
    }

    [Test]
    public void Shared_modifiers_inject_into_battle_decrement_on_victory_and_restore_on_defeat()
    {
        var modBuff = new BuffDto
        {
            Id = "buff.shared_mod_bonus",
            DurationType = EBuffDurationType.Permanent,
            ApplyScope = EBuffApplyScope.AllAllies,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 15f },
                },
            ],
        };
        var applyEff = new EffectDto
        {
            Id = "eff.shared_mod",
            Kind = EEffectKind.ApplyBuff,
            Params = new() { ["buffId"] = modBuff.Id },
        };
        var modSkill = new SkillDto
        {
            Id = "skill.shared_mod",
            TargetOverride = new TargetSpecDto { Side = ETargetSide.Self, Scope = ETargetScope.All },
            EffectRefs = [new EffectRefDto { EffectId = applyEff.Id }],
        };
        var noopSkill = new SkillDto { Id = "skill.noop" };
        var card = new CardDto
        {
            Id = "card.strike",
            DisplayNameId = "card.strike",
            Cost = 1,
            Stats = new CardStatBlockDto { HpCap = 10 },
        };
        var enemy = new EnemyDto { Id = "enemy.slime", DisplayNameId = "enemy.slime", MaxHp = 50, SkillRefs = [new SkillRefDto { SkillId = noopSkill.Id }] };
        var battle = new BattleDto
        {
            Id = "battle_r1",
            DisplayNameId = "battle_r1",
            Waves = [new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = enemy.Id, Count = 1 }] }],
        };
        var bundle = new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with
        {
            Attributes = new Dictionary<string, AttributeDefDto>(StringComparer.Ordinal)
            {
                [AttributeIds.MaxHealth] = new() { Id = AttributeIds.MaxHealth, DefaultBase = 0f, AllowNegative = false },
                [AttributeIds.Health] = new() { Id = AttributeIds.Health, DefaultBase = 0f, AllowNegative = false },
                [AttributeIds.Attack] = new() { Id = AttributeIds.Attack, DefaultBase = 0f, AllowNegative = true },
                [AttributeIds.MaxEnergy] = new() { Id = AttributeIds.MaxEnergy, DefaultBase = 5f, AllowNegative = false },
                [AttributeIds.InitialEnergy] = new() { Id = AttributeIds.InitialEnergy, DefaultBase = 3f, AllowNegative = false },
            },
            Cards = new Dictionary<string, CardDto>(StringComparer.Ordinal) { [card.Id] = card },
            Effects = new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [applyEff.Id] = applyEff },
            Buffs = new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [modBuff.Id] = modBuff },
            Skills = new Dictionary<string, SkillDto>(StringComparer.Ordinal)
            {
                [modSkill.Id] = modSkill,
                [noopSkill.Id] = noopSkill,
            },
            Enemies = new Dictionary<string, EnemyDto>(StringComparer.Ordinal) { [enemy.Id] = enemy },
            Battles = new Dictionary<string, BattleDto>(StringComparer.Ordinal) { [battle.Id] = battle },
        });
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out _);

        using var controller = new RunController(new RunMod());
        controller.CreateRun("story_test", new HostRng(100, "run"), []);
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var charDef = new CharacterDto
            {
                Id = $"hero_{i}",
                DisplayNameId = $"hero_{i}",
                MaxEnergy = 5,
                InitialEnergy = 3,
                Cards = [card.Id],
            };
            var inst = new CharacterInstance(charDef, $"inst_{i}");
            controller.AddToCharacterPool(inst);
            controller.SetActiveCharacter(i, i);
        }

        controller.State.AddSharedModifier(new RunSharedModifierDto { SkillId = modSkill.Id, Charges = 0 }); // 常驻
        controller.State.AddSharedModifier(new RunSharedModifierDto { SkillId = noopSkill.Id, Charges = 1 }); // 1 次消耗
        controller.State.AddSharedModifier(new RunSharedModifierDto { SkillId = noopSkill.Id, Charges = 2 }); // 2 次消耗

        // 开战验证共享修饰生效，随后战败回滚验证次数完整恢复。
        var sim1 = controller.StartBattle(registry, new HostRng(100, "b1"), 100, battle.Id);
        // 1 张卡提供 1 物攻 + 共享修饰 +15 物攻 = 16。
        Assert.That(sim1.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.GreaterThanOrEqualTo(15f),
            "Run 共享修饰应在 StartBattle 时作为 battleStartSkills 注入生效");
        Assert.That(controller.EndBattle(won: false), Is.True);
        Assert.That(controller.State.SharedModifiers.Select(m => m.Charges).ToArray(), Is.EqualTo(new[] { 0, 1, 2 }),
            "战败回滚后消耗型修饰次数必须完整恢复");

        // 再次开战并胜利：常驻保留，1 次移除，2 次减为 1，同时写入 TurnsUsed 与 ExperiencedBattles。
        _ = controller.StartBattle(registry, new HostRng(100, "b2"), 100, battle.Id);
        controller.EndBattle(won: true);
        Assert.That(controller.State.SharedModifiers.Select(m => m.Charges).ToArray(), Is.EqualTo(new[] { 0, 1 }),
            "胜利后 Charges==1 移除、Charges==2 减为 1、Charges<=0 常驻不变");
        Assert.That(controller.State.BattleHistory.Single().TurnsUsed, Is.GreaterThanOrEqualTo(1));
        Assert.That(controller.State.ExperiencedBattles, Does.Contain(battle.Id));
    }
}
