using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Adventure;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

[TestFixture]
public sealed class RunBattleRestartTests
{
    private const string BattleId = "battle.restart_test";
    private const string EnemyId = "enemy.restart_dummy";
    private const string AttackCardId = "card.restart_strike";
    private const string StrikeSkillId = "skill.restart_strike";
    private const string StrikeEffectId = "effect.restart_strike";
    private const string PotionId = "item.restart_potion";
    private const string HealSkillId = "skill.restart_heal";
    private const string HealEffectId = "effect.restart_heal";

    [Test]
    public void CanRestartBattle_and_CanRestartTurn_are_false_outside_battle()
    {
        var (controller, registry, rng) = BuildReadyRun();
        Assert.That(controller.CanRestartBattle, Is.False);
        Assert.That(controller.CanRestartTurn, Is.False);

        controller.StartBattle(registry, rng, runSeed: 42, BattleId);
        Assert.That(controller.CanRestartBattle, Is.True);
        Assert.That(controller.CanRestartTurn, Is.True);

        controller.EndBattle(won: false);
        Assert.That(controller.CanRestartBattle, Is.False);
        Assert.That(controller.CanRestartTurn, Is.False);
    }

    [Test]
    public void RestartBattle_restores_initial_battle_state_and_keeps_battle_snapshot()
    {
        var (controller, registry, rng) = BuildReadyRun();
        var initialSim = controller.StartBattle(registry, rng, runSeed: 42, BattleId);
        var initialHand = SnapshotHands(initialSim);
        var initialEnergies = SnapshotEnergies(initialSim);
        var initialEnemyHp = initialSim.EnemyTeam.Enemies[0].CurrentHp;
        var initialSharedHp = initialSim.PlayerTeam.SharedHp;
        var initialConsumables = controller.State.Items.Consumables.ToArray();

        // 回合 1：出牌 + 喝药 + 进弹珠发射推进到回合 2
        PlayFirstCard(initialSim, 0);
        Assert.That(initialSim.TryApply(new UseConsumableCommand(0, PotionId, 0, [])).Success, Is.True);
        AdvanceToNextPlayerTurn(initialSim);

        Assert.That(initialSim.TurnNumber, Is.EqualTo(2));
        Assert.That(controller.State.Items.Consumables[0], Is.Null);
        Assert.That(initialSim.EnemyTeam.Enemies[0].CurrentHp, Is.LessThan(initialEnemyHp));

        var restartedSim = controller.RestartBattle();
        Assert.That(restartedSim, Is.Not.SameAs(initialSim));
        Assert.That(controller.Simulation, Is.SameAs(restartedSim));
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Battle));
        Assert.That(restartedSim.TurnNumber, Is.EqualTo(1));
        Assert.That(restartedSim.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(SnapshotHands(restartedSim), Is.EqualTo(initialHand));
        Assert.That(SnapshotEnergies(restartedSim), Is.EqualTo(initialEnergies));
        Assert.That(restartedSim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(initialEnemyHp));
        Assert.That(restartedSim.PlayerTeam.SharedHp, Is.EqualTo(initialSharedHp));
        Assert.That(controller.State.Items.Consumables.ToArray(), Is.EqualTo(initialConsumables));

        // 战前快照仍保留：放弃战斗可正常回滚到战前状态
        var rolledBack = controller.EndBattle(won: false);
        Assert.That(rolledBack, Is.True);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event));
        Assert.That(controller.State.Items.Consumables.ToArray(), Is.EqualTo(initialConsumables));
    }

    [Test]
    public void RestartTurn_on_turn_one_restores_turn_one_start_state()
    {
        var (controller, registry, rng) = BuildReadyRun();
        var sim = controller.StartBattle(registry, rng, runSeed: 7, BattleId);
        var initialHand = SnapshotHands(sim);
        var initialEnergies = SnapshotEnergies(sim);
        var initialEnemyHp = sim.EnemyTeam.Enemies[0].CurrentHp;
        var initialConsumables = controller.State.Items.Consumables.ToArray();

        PlayFirstCard(sim, 0);
        Assert.That(sim.TryApply(new UseConsumableCommand(0, PotionId, 0, [])).Success, Is.True);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.LessThan(initialEnemyHp));
        Assert.That(controller.State.Items.Consumables[0], Is.Null);

        var restarted = controller.RestartTurn();
        Assert.That(restarted.TurnNumber, Is.EqualTo(1));
        Assert.That(restarted.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(SnapshotHands(restarted), Is.EqualTo(initialHand));
        Assert.That(SnapshotEnergies(restarted), Is.EqualTo(initialEnergies));
        Assert.That(restarted.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(initialEnemyHp));
        Assert.That(controller.State.Items.Consumables.ToArray(), Is.EqualTo(initialConsumables));
    }

    [Test]
    public void RestartTurn_on_turn_two_restores_exact_turn_two_start_state_and_is_idempotent()
    {
        var (controller, registry, rng) = BuildReadyRun();
        var sim = controller.StartBattle(registry, rng, runSeed: 99, BattleId);

        // 回合 1：出牌、用掉 0 号消耗品、结束回合走完弹珠与敌方阶段进入回合 2
        PlayFirstCard(sim, 0);
        Assert.That(sim.TryApply(new UseConsumableCommand(0, PotionId, 0, [])).Success, Is.True);
        AdvanceToNextPlayerTurn(sim);

        Assert.That(sim.TurnNumber, Is.EqualTo(2));
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));

        var turn2Hand = SnapshotHands(sim);
        var turn2Energies = SnapshotEnergies(sim);
        var turn2EnemyHp = sim.EnemyTeam.Enemies[0].CurrentHp;
        var turn2SharedHp = sim.PlayerTeam.SharedHp;
        var turn2Consumables = controller.State.Items.Consumables.ToArray();
        var turn2PegCount = sim.Marble.Pegs.Count;
        Assert.That(turn2Consumables[0], Is.Null, "回合 1 消耗的 0 号药水在回合 2 开始时应已消耗");
        Assert.That(turn2Consumables[1], Is.EqualTo(PotionId), "1 号药水在回合 2 开始时仍可用");

        // 回合 2：出牌、用掉 1 号消耗品、进入弹珠阶段并发射弹珠
        PlayFirstCard(sim, 0);
        Assert.That(sim.TryApply(new UseConsumableCommand(1, PotionId, 0, [])).Success, Is.True);
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));
        Assert.That(sim.TryApply(new LaunchMarbleCommand(1.35f)).Success, Is.True);
        for (var i = 0; i < 20; i++)
            sim.StepMarble();

        var restarted1 = controller.RestartTurn();
        AssertTurn2Matches(restarted1, controller, turn2Hand, turn2Energies, turn2EnemyHp, turn2SharedHp, turn2Consumables, turn2PegCount);

        // 连续第二次回到回合开始（幂等性）
        var restarted2 = controller.RestartTurn();
        AssertTurn2Matches(restarted2, controller, turn2Hand, turn2Energies, turn2EnemyHp, turn2SharedHp, turn2Consumables, turn2PegCount);
    }

    private static void AssertTurn2Matches(
        CombatSimulation sim,
        RunController controller,
        string[] expectedHands,
        int[] expectedEnergies,
        int expectedEnemyHp,
        int expectedSharedHp,
        string?[] expectedConsumables,
        int expectedPegCount)
    {
        Assert.That(sim.TurnNumber, Is.EqualTo(2));
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(SnapshotHands(sim), Is.EqualTo(expectedHands));
        Assert.That(SnapshotEnergies(sim), Is.EqualTo(expectedEnergies));
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(expectedEnemyHp));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(expectedSharedHp));
        Assert.That(controller.State.Items.Consumables.ToArray(), Is.EqualTo(expectedConsumables));
        Assert.That(sim.Marble.Pegs.Count, Is.EqualTo(expectedPegCount));
    }

    [Test]
    public void RestartTurn_keeps_consumable_discarded_in_an_earlier_turn()
    {
        var (controller, registry, rng) = BuildReadyRun();
        var sim = controller.StartBattle(registry, rng, runSeed: 42, BattleId);
        Assert.That(controller.State.Items.Consumables[0], Is.EqualTo(PotionId));

        var service = new RunAdventureService(controller, registry);
        Assert.That(service.DiscardConsumable(0, PotionId), Is.True);
        Assert.That(controller.State.Items.Consumables[0], Is.Null);

        AdvanceToNextPlayerTurn(sim);
        Assert.That(sim.TurnNumber, Is.EqualTo(2));

        var restarted = controller.RestartTurn();
        Assert.That(restarted.TurnNumber, Is.EqualTo(2));
        Assert.That(controller.State.Items.Consumables[0], Is.Null, "earlier turn discard must survive turn restart");
        Assert.That(controller.State.Items.Consumables[1], Is.EqualTo(PotionId));
    }

    private static void PlayFirstCard(CombatSimulation sim, int characterIndex)
    {
        var slotIndex = -1;
        var character = sim.PlayerTeam.Characters[characterIndex];
        for (var i = 0; i < character.HandSlots.Count; i++)
        {
            if (!character.HandSlots[i].IsEmpty)
            {
                slotIndex = i;
                break;
            }
        }

        Assert.That(slotIndex, Is.GreaterThanOrEqualTo(0), "角色应有可打出的手牌");
        var runtimeId = character.HandSlots[slotIndex].RuntimeInstanceId;
        var result = sim.TryApply(new PlayCardCommand(
            characterIndex,
            slotIndex,
            [new CombatTargetRef(ECombatSide.Enemy, 0)],
            runtimeId));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void AdvanceToNextPlayerTurn(CombatSimulation sim)
    {
        var startTurn = sim.TurnNumber;
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        if (sim.Phase == ECombatPhase.Marble)
        {
            var guard = 0;
            while (sim.Phase == ECombatPhase.Marble && guard++ < 5000)
            {
                if (sim.Marble.ActiveBalls.Count == 0 && sim.Marble.Queue.Count > 0)
                    Assert.That(sim.TryApply(new LaunchMarbleCommand(1.35f)).Success, Is.True);
                sim.StepMarble();
            }
            Assert.That(sim.Phase, Is.Not.EqualTo(ECombatPhase.Marble), "弹珠阶段应在步数上限内结束");
        }

        sim.AdvanceAutomaticPhases();
        Assert.That(sim.TurnNumber, Is.EqualTo(startTurn + 1), $"Phase={sim.Phase}, EnemyHp={sim.EnemyTeam.Enemies[0].CurrentHp}");
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
    }

    private static string[] SnapshotHands(CombatSimulation sim) =>
        sim.PlayerTeam.Characters
            .SelectMany((ch, cIdx) => ch.HandSlots.Select((slot, sIdx) =>
                $"{cIdx}:{sIdx}:{slot.CardId ?? "-"}:{slot.RuntimeInstanceId ?? "-"}"))
            .ToArray();

    private static int[] SnapshotEnergies(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(c => c.AvailableEnergy).ToArray();

    private static (RunController Controller, GameDefinitionRegistry Registry, HostRng Rng) BuildReadyRun()
    {
        var cards = Enumerable.Range(0, 4).ToDictionary(
            i => $"{AttackCardId}_{i}",
            i => new CardDto
            {
                Id = $"{AttackCardId}_{i}",
                CostType = ECostType.Energy,
                Cost = 1,
                TargetSide = ETargetSide.Enemy,
                TargetScope = ETargetScope.Single,
                TargetCount = 1,
                Stats = new CardStatBlockDto { HpCap = 30, Attack = 5, InitialEnergy = 3, MaxEnergy = 5 },
                SkillRefs = [new SkillRefDto { SkillId = StrikeSkillId }],
            });

        var bundle = ModDefinitionsBundle.Empty with
        {
            Cards = cards,
            Skills = new Dictionary<string, SkillDto>
            {
                [StrikeSkillId] = new()
                {
                    Id = StrikeSkillId,
                    EffectRefs = [new EffectRefDto { EffectId = StrikeEffectId }],
                },
                [HealSkillId] = new()
                {
                    Id = HealSkillId,
                    TargetOverride = new TargetSpecDto { Side = ETargetSide.Ally, Scope = ETargetScope.Team },
                    EffectRefs = [new EffectRefDto { EffectId = HealEffectId }],
                },
            },
            Effects = new Dictionary<string, EffectDto>
            {
                [StrikeEffectId] = new()
                {
                    Id = StrikeEffectId,
                    Kind = EEffectKind.Damage,
                    Params = new Dictionary<string, object> { ["amount"] = 8 },
                },
                [HealEffectId] = new()
                {
                    Id = HealEffectId,
                    Kind = EEffectKind.Heal,
                    Params = new Dictionary<string, object> { ["amount"] = 10 },
                },
            },
            Items = new Dictionary<string, ItemDto>
            {
                [PotionId] = new()
                {
                    Id = PotionId,
                    Kind = EItemKind.Consumable,
                    TargetSpec = new TargetSpecDto { Side = ETargetSide.Ally, Scope = ETargetScope.Team },
                    UseSkillRefs = [new SkillRefDto { SkillId = HealSkillId }],
                },
            },
            Enemies = new Dictionary<string, EnemyDto>
            {
                [EnemyId] = new() { Id = EnemyId, MaxHp = 2000 },
            },
            Battles = new Dictionary<string, BattleDto>
            {
                [BattleId] = new()
                {
                    Id = BattleId,
                    Waves =
                    [
                        new BattleWaveDto
                        {
                            EnemySpawns = [new EnemySpawnDto { EnemyId = EnemyId, Count = 1 }],
                        },
                    ],
                },
            },
        };

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", bundle)], out var report);
        Assert.That(report.RemovedValidationErrors, Is.Empty);

        var mod = new RunMod { Phase = ERunPhase.Event };
        var potion = registry.Store.Items[PotionId];
        mod.Items.TryAdd(potion);
        mod.Items.TryAdd(potion);

        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var character = new CharacterInstance(
                new CharacterDto
                {
                    Id = $"hero_{i}",
                    Cards = cards.Keys.ToList(),
                },
                $"inst-{i}");
            mod.AddToCharacterPool(character);
            mod.PlayerStates[i].SetActiveCharacter(character);
        }

        return (new RunController(mod), registry, new HostRng(1, "battle"));
    }
}
