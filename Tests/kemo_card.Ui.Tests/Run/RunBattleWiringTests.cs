using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.StateMachine;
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
}