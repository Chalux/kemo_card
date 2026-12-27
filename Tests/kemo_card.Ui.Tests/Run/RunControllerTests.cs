using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Adventure;
using KemoCard.Mod.Run.Debug;
using KemoCard.Mod.Run.Events;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

[TestFixture]
public sealed class RunControllerTests
{
    [Test]
    public void LoadRun_restores_the_full_character_definition()
    {
        // 存档只记 definitionId / definitionCardIds；读档若不按 id 取回完整定义，
        // 角色会退化成"无名无元素、无能量保底"的空壳（队伍编辑界面上就是空白条目）。
        var definition = new CharacterDto
        {
            Id = "hero_full",
            DisplayNameId = "char.hero_full.name",
            Element = EElement.Blue,
            Race = ERace.Animal,
            Cards = [CombatSimulationTestBuilder.PartyHpCardId],
            MaxEnergy = 7,
            InitialEnergy = 4,
        };
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        CombatTestHelper.RebuildInto(
            registry,
            cards: new Dictionary<string, CardDto>
            {
                [CombatSimulationTestBuilder.PartyHpCardId] = new()
                {
                    Id = CombatSimulationTestBuilder.PartyHpCardId,
                    Stats = new CardStatBlockDto { HpCap = 10 },
                },
            },
            characters: new Dictionary<string, CharacterDto> { [definition.Id] = definition });

        var source = new RunController(new RunMod());
        source.CreateRun("story_a", new HostRng(11, "load"), []);
        source.AddToCharacterPool(new CharacterInstance(definition, "inst-full"));
        var saved = source.State.ToDto();
        source.Dispose();

        var restored = new RunController(
            new RunMod(),
            characterDefinitionResolver: id =>
                registry.Store.TryGetCharacter(id, out var dto) ? dto : null);
        restored.LoadRun(saved);

        var character = restored.State.CharacterPool.Single();
        Assert.That(character.Definition, Is.Not.Null);
        Assert.That(character.Definition!.DisplayNameId, Is.EqualTo("char.hero_full.name"));
        Assert.That(character.Definition.Element, Is.EqualTo(EElement.Blue));
        Assert.That(character.Definition.MaxEnergy, Is.EqualTo(7));
        Assert.That(character.Definition.InitialEnergy, Is.EqualTo(4));

        // 角色级能量保底必须随定义一起回来（此前读档后会整块丢失）。
        var attributes = character.ComputeAttributeMap(registry);
        Assert.That(attributes["MaxEnergy"], Is.GreaterThanOrEqualTo(7f));
    }

    [Test]
    public void LoadRun_without_a_resolver_still_falls_back_to_the_saved_snapshot()
    {
        var source = new RunController(new RunMod());
        source.CreateRun("story_a", new HostRng(12, "load"), []);
        source.AddToCharacterPool(RunTestHelper.CreateCharacterWithHp(0));
        var saved = source.State.ToDto();
        source.Dispose();

        var restored = new RunController(new RunMod());
        restored.LoadRun(saved);

        var character = restored.State.CharacterPool.Single();
        Assert.That(character.DefinitionId, Is.EqualTo("hero_0"));
        Assert.That(character.Definition, Is.Not.Null, "取不到定义时退回存档内最小快照");
        Assert.That(
            character.Definition!.Cards,
            Is.EquivalentTo(new[] { CombatSimulationTestBuilder.PartyHpCardId }));
        Assert.That(character.StarterCardIds, Is.Not.Empty, "角色初始卡组仍然可用");
    }

    [Test]
    public void CreateRun_fixes_story_id_and_uses_host_rng_seed()
    {
        var controller = new RunController(new RunMod());
        var rng = new HostRng(42, "story_select");

        var dto = controller.CreateRun("base-rogue", rng, []);

        Assert.That(dto.StoryId, Is.EqualTo("base-rogue"));
        Assert.That(dto.RunSeed, Is.EqualTo(42));
        Assert.That(dto.Phase, Is.EqualTo(ERunPhase.Event));
        Assert.That(dto.CurrentRing, Is.EqualTo(1));
        Assert.That(dto.RunId, Is.Not.Empty);
        Assert.That(controller.State.StoryId, Is.EqualTo("base-rogue"));
    }

    [Test]
    public void CreateRun_uses_story_max_ring_and_disables_next_ring_for_single_ring_story()
    {
        var controller = new RunController(new RunMod());

        var singleRing = controller.CreateRun("combat-tutorial", new HostRng(7, "ring"), [], maxRing: 1);
        Assert.That(singleRing.MaxRing, Is.EqualTo(1));
        Assert.That(controller.HasNextRing(), Is.False, "单环教程故事不应再提供下一环");

        var defaultRings = controller.CreateRun("base-rogue", new HostRng(8, "ring"), []);
        Assert.That(defaultRings.MaxRing, Is.EqualTo(RunConstants.DefaultMaxRings));
        Assert.That(controller.HasNextRing(), Is.True);
    }

    [Test]
    public void AddToCharacterPool_adds_character()
    {
        var controller = new RunController(new RunMod());
        var character = new CharacterInstance(
            new CharacterDto { Id = "test", Cards = [] }, "inst-1");

        var result = controller.AddToCharacterPool(character);

        Assert.That(result, Is.True);
        Assert.That(controller.State.CharacterPool, Has.Count.EqualTo(1));
        Assert.That(controller.State.CharacterPool[0].InstanceId, Is.EqualTo("inst-1"));
    }

    [Test]
    public void AddToCharacterPool_auto_deploys_into_the_first_empty_slot()
    {
        var controller = new RunController(new RunMod());

        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            controller.AddToCharacterPool(new CharacterInstance(
                new CharacterDto { Id = $"test-{i}", Cards = [] }, $"inst-{i}"));

            Assert.That(
                controller.State.PlayerStates[i].ActiveCharacter?.InstanceId,
                Is.EqualTo($"inst-{i}"),
                "获得角色时应自动补进第一个空槽");
        }

        controller.AddToCharacterPool(new CharacterInstance(
            new CharacterDto { Id = "test-overflow", Cards = [] }, "inst-overflow"));

        Assert.That(
            controller.State.ActiveParty.Select(slot => slot?.InstanceId),
            Is.EqualTo(new[] { "inst-0", "inst-1", "inst-2" }),
            "满编时新角色只入池，不挤掉已上阵的角色");
    }

    [Test]
    public void AddToCharacterPool_does_not_deploy_while_team_editing_is_blocked()
    {
        var controller = new RunController(new RunMod());
        controller.State.Phase = ERunPhase.Battle;

        controller.AddToCharacterPool(new CharacterInstance(
            new CharacterDto { Id = "test", Cards = [] }, "inst-1"));

        Assert.That(controller.State.CharacterPool, Has.Count.EqualTo(1));
        Assert.That(controller.State.ActiveParty.All(slot => slot is null), Is.True);
    }

    [Test]
    public void AddToCharacterPool_duplicate_keeps_original_character_and_adds_one_star_up_to_two()
    {
        var controller = new RunController(new RunMod());
        var original = new CharacterInstance(new CharacterDto { Id = "test", Cards = [] }, "inst-1");
        controller.AddToCharacterPool(original);
        Assert.That(original.Stars, Is.Zero, "获得角色时默认为 0 星");

        Assert.That(controller.AddToCharacterPool(new CharacterInstance(new CharacterDto { Id = "test", Cards = [] }, "inst-2")), Is.False);
        Assert.That(controller.State.CharacterPool, Has.Count.EqualTo(1), "不入第二实例");
        Assert.That(original.Stars, Is.EqualTo(1));

        Assert.That(controller.AddToCharacterPool(new CharacterInstance(new CharacterDto { Id = "test", Cards = [] }, "inst-3")), Is.False);
        Assert.That(original.Stars, Is.EqualTo(2));

        Assert.That(controller.AddToCharacterPool(new CharacterInstance(new CharacterDto { Id = "test", Cards = [] }, "inst-4")), Is.False);
        Assert.That(original.Stars, Is.EqualTo(2), "最多 2 星满星");

        // 非局外成长：每一局新游戏都从 0 星开始。
        var freshRun = new RunController(new RunMod());
        var freshChar = new CharacterInstance(new CharacterDto { Id = "test", Cards = [] }, "inst-fresh");
        freshRun.AddToCharacterPool(freshChar);
        Assert.That(freshChar.Stars, Is.Zero);
    }


    [Test]
    public void SetActiveCharacter_updates_slot()
    {
        var controller = new RunController(new RunMod());
        var character = new CharacterInstance(
            new CharacterDto { Id = "test", Cards = [] }, "inst-1");
        controller.AddToCharacterPool(character);

        var result = controller.SetActiveCharacter(slotIndex: 0, poolIndex: 0);

        Assert.That(result, Is.True);
        Assert.That(controller.State.PlayerStates[0].ActiveCharacter, Is.SameAs(character));
    }

    [Test]
    public void SetActiveCharacter_fails_for_out_of_range_pool_index()
    {
        var controller = new RunController(new RunMod());

        var result = controller.SetActiveCharacter(slotIndex: 0, poolIndex: 99);

        Assert.That(result, Is.False);
    }

    [Test]
    public void UnsetActiveCharacter_clears_slot()
    {
        var controller = new RunController(new RunMod());
        var character = new CharacterInstance(
            new CharacterDto { Id = "test", Cards = [] }, "inst-1");
        controller.AddToCharacterPool(character);
        controller.SetActiveCharacter(0, 0);

        var result = controller.UnsetActiveCharacter(0);

        Assert.That(result, Is.True);
        Assert.That(controller.State.PlayerStates[0].ActiveCharacter, Is.Null);
    }

    [Test]
    public void Gold_operations_singleplayer_use_shared_gold()
    {
        var mod = new RunMod();
        var controller = new RunController(mod);

        controller.AddGold(100);
        var gold = controller.GetGold();

        Assert.That(gold, Is.EqualTo(100));
        Assert.That(controller.State.SharedGold, Is.EqualTo(100));
    }

    [Test]
    public void SpendGold_singleplayer_deducts_shared_gold()
    {
        var mod = new RunMod { SharedGold = 200 };
        var controller = new RunController(mod);

        var result = controller.SpendGold(50);

        Assert.That(result, Is.True);
        Assert.That(controller.State.SharedGold, Is.EqualTo(150));
    }

    [Test]
    public void SpendGold_fails_when_insufficient()
    {
        var mod = new RunMod { SharedGold = 30 };
        var controller = new RunController(mod);

        var result = controller.SpendGold(100);

        Assert.That(result, Is.False);
        Assert.That(controller.State.SharedGold, Is.EqualTo(30));
    }

    [Test]
    public void NextRing_advances_and_returns_has_next()
    {
        var mod = new RunMod { MaxRing = 3, CurrentRing = 1, Phase = ERunPhase.RingEnd };
        var controller = new RunController(mod);

        Assert.That(controller.HasNextRing(), Is.True);
        Assert.That(controller.NextRing(), Is.True);
        Assert.That(controller.State.CurrentRing, Is.EqualTo(2));
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event));
        Assert.That(controller.HasNextRing(), Is.True);

        mod.Phase = ERunPhase.RingEnd;
        Assert.That(controller.NextRing(), Is.True);
        Assert.That(controller.State.CurrentRing, Is.EqualTo(3));
        Assert.That(controller.HasNextRing(), Is.False);
    }

    [Test]
    public void NextRing_is_ignored_outside_ring_end()
    {
        var mod = new RunMod { MaxRing = 3, CurrentRing = 1, Phase = ERunPhase.Event };
        var controller = new RunController(mod);

        Assert.That(controller.NextRing(), Is.False);
        Assert.That(controller.State.CurrentRing, Is.EqualTo(1));
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event));
    }

    [TestCase(ERunPhase.Reward, true, ERunPhase.Event)]
    [TestCase(ERunPhase.Finished, false, ERunPhase.Finished)]
    [TestCase(ERunPhase.RingEnd, false, ERunPhase.RingEnd)]
    public void EnterExploration_only_advances_from_reward(
        ERunPhase initial, bool expectedResult, ERunPhase expectedPhase)
    {
        var mod = new RunMod { Phase = initial };
        var controller = new RunController(mod);

        Assert.That(controller.EnterExploration(), Is.EqualTo(expectedResult));
        Assert.That(mod.Phase, Is.EqualTo(expectedPhase));
    }

    [Test]
    public void AbandonRun_sets_phase_to_finished()
    {
        var mod = new RunMod { Phase = ERunPhase.Battle };
        var controller = new RunController(mod);

        var dto = controller.AbandonRun();

        Assert.That(dto.Phase, Is.EqualTo(ERunPhase.Finished));
    }

    [Test]
    public void StartBattle_rejects_an_empty_party()
    {
        var mod = new RunMod { Phase = ERunPhase.Event };
        var controller = new RunController(mod);

        Assert.Throws<InvalidOperationException>(() =>
            controller.StartBattle(CombatTestHelper.CreateFullRegistry(), new HostRng(1, "battle"), 1));
    }

    [Test]
    public void StartBattle_allows_a_single_deployed_character_and_uses_compact_indices()
    {
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        registry.Store.BuffsMutable["passive.solo"] = new()
        {
            Id = "passive.solo",
            DurationType = EBuffDurationType.Permanent,
        };
        var character = new CharacterInstance(new CharacterDto
        {
            Id = "solo",
            Cards = [CombatSimulationTestBuilder.PartyHpCardId],
            Passives = [new PassiveRefDto { BuffId = "passive.solo" }],
        }, "inst-solo");
        var mod = new RunMod { Phase = ERunPhase.Event };
        mod.PlayerStates[RunConstants.SlotCount - 1].SetActiveCharacter(character);
        var controller = new RunController(mod);

        using var simulation = controller.StartBattle(registry, new HostRng(1, "battle"), 1);

        Assert.That(simulation.PlayerTeam.Characters, Has.Count.EqualTo(1));
        Assert.That(simulation.PlayerTeam.Characters[0].Buffs.Find("passive.solo"), Is.Not.Null);
    }

    [Test]
    public void StartBattle_fails_outside_startable_phases()
    {
        var mod = new RunMod { Phase = ERunPhase.RingEnd };
        var controller = new RunController(mod);

        Assert.Throws<InvalidOperationException>(() =>
            controller.StartBattle(CombatTestHelper.CreateFullRegistry(), new HostRng(1, "battle"), 1));
    }

    [Test]
    public void StartBattle_rejects_a_second_battle_while_one_is_active()
    {
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        var mod = new RunMod { Phase = ERunPhase.Event };
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var character = RunTestHelper.CreateCharacterWithHp(i);
            mod.AddToCharacterPool(character);
            mod.PlayerStates[i].SetActiveCharacter(character);
        }

        var controller = new RunController(mod);
        using (controller.StartBattle(registry, new HostRng(1, "battle"), 1))
        {
            Assert.Throws<InvalidOperationException>(() =>
                controller.StartBattle(registry, new HostRng(2, "battle"), 1));
        }
    }

    [Test]
    public void Victory_clears_the_rollback_snapshot_before_next_ring()
    {
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        var mod = new RunMod { Phase = ERunPhase.Event };
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var character = RunTestHelper.CreateCharacterWithHp(i);
            mod.AddToCharacterPool(character);
            mod.PlayerStates[i].SetActiveCharacter(character);
        }

        var controller = new RunController(mod);
        using (controller.StartBattle(registry, new HostRng(1, "battle"), 1))
        {
            controller.EndBattle(won: true);
        }
        Assert.That(controller.NextRing(), Is.True);
        Assert.That(mod.CurrentRing, Is.EqualTo(2));

        // 第二环开战在快照之后失败；胜利快照必须已清空，不能把第一环当作回滚目标。
        registry.Store.BattlesMutable[RunTestHelper.TestBattleId] = new BattleDto
        {
            Id = RunTestHelper.TestBattleId,
            Waves = [],
        };
        var debug = new RunDebugService(controller, registry);
        Assert.That(debug.StartBattle(RunTestHelper.TestBattleId).Ok, Is.False);
        controller.ForceSetPhase(ERunPhase.Battle);
        Assert.That(controller.EndBattle(won: false), Is.False, "胜利后已无快照可回滚");

        Assert.That(mod.CurrentRing, Is.EqualTo(2), "胜利快照不得让后续回滚把当前环倒退");
    }

    [Test]
    public void EndBattle_defeat_rolls_back_to_event()
    {
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        var mod = new RunMod { Phase = ERunPhase.Event, SharedGold = 500 };
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var c = RunTestHelper.CreateCharacterWithHp(i);
            mod.AddToCharacterPool(c);
            mod.PlayerStates[i].SetActiveCharacter(c);
        }
        var controller = new RunController(mod);

        controller.StartBattle(registry, new HostRng(1, "battle"), 1);
        mod.SharedGold = 100;
        controller.EndBattle(won: false);

        Assert.That(mod.Phase, Is.EqualTo(ERunPhase.Event));
        Assert.That(mod.SharedGold, Is.EqualTo(500));
    }

    [Test]
    public void CreateRun_resets_state_left_by_a_reused_controller()
    {
        var controller = new RunController(new RunMod());
        controller.CreateRun("story_a", new HostRng(1, "first"), []);
        controller.AddToCharacterPool(RunTestHelper.CreateCharacterWithHp(0));
        controller.AddCard("card.old", ERole.Attack);
        controller.AddGold(120);
        controller.State.Map = new RunMapState { Ring = 1 };
        controller.State.ReservedEventIds.Add("event.old");
        controller.State.ExperiencedBattles.Add("battle.old");
        controller.State.AddBattleRecord(new BattleRecordDto { Ring = 1, BattleId = "battle.old", Won = true });
        controller.State.PlayerStates[0].AddModifier(new RunModifierDto { ModifierId = "old.mod" });
        controller.State.PlayerStates[0].SetEventFlag("old.flag", true);

        controller.CreateRun("story_b", new HostRng(2, "second"), []);

        var state = controller.State;
        Assert.That(state.StoryId, Is.EqualTo("story_b"));
        Assert.That(state.RunSeed, Is.EqualTo(2));
        Assert.That(state.CharacterPool, Is.Empty);
        Assert.That(state.ActiveParty.All(character => character is null), Is.True);
        Assert.That(state.CardCollection, Is.Empty);
        Assert.That(state.GetRoleCardPool(ERole.Attack), Is.Empty);
        Assert.That(state.SharedGold, Is.Zero);
        Assert.That(state.Map, Is.Null);
        Assert.That(state.ReservedEventIds, Is.Empty);
        Assert.That(state.ExperiencedBattles, Is.Empty);
        Assert.That(state.BattleHistory, Is.Empty);
        Assert.That(state.PlayerStates[0].Modifiers, Is.Empty);
        Assert.That(state.PlayerStates[0].EventFlags, Is.Empty);
    }

    [Test]
    public void RemoveFromCharacterPool_notifies_the_slot_left_behind()
    {
        var controller = new RunController(new RunMod { Phase = ERunPhase.Event });
        var character = RunTestHelper.CreateCharacterWithHp(0);
        controller.AddToCharacterPool(character);
        Assert.That(controller.State.PlayerStates[0].ActiveCharacter, Is.SameAs(character));
        var events = new List<RunCharacterAssignedPayload>();
        var listener = controller.State.OnRunCharacterAssigned((payload, _) => events.Add(payload));

        Assert.That(controller.RemoveFromCharacterPool(character.InstanceId), Is.True);
        listener.Off();

        Assert.That(controller.State.PlayerStates[0].ActiveCharacter, Is.Null);
        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(events[0].SlotIndex, Is.Zero);
        Assert.That(events[0].PreviousInstanceId, Is.EqualTo(character.InstanceId));
        Assert.That(events[0].CurrentInstanceId, Is.Null);
    }
}