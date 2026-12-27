using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Events;
using KemoCard.Mod.Run.Team;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

/// <summary>
/// 队伍编辑的语义层：槽位/角色池视图、上阵（含自动迁移）与下阵、只读卡组预览、
/// 以及"战斗中禁止编队"的门闩。界面（RunTeamEditDlg / RunCharacterDeckDlg）只是它的绑定层。
/// </summary>
[TestFixture]
public sealed class RunTeamEditServiceTests
{
    private const string StoryId = "story.test";

    #region 门闩

    [Test]
    public void Editing_is_allowed_outside_battle_and_blocked_in_battle()
    {
        var (service, controller, _) = Build();

        Assert.That(service.CanEdit, Is.True, "事件/奖励/环间都允许编辑");
        Assert.That(service.EditBlockReasonKey, Is.Null);

        controller.State.Phase = ERunPhase.Battle;
        Assert.That(service.CanEdit, Is.False);
        Assert.That(service.EditBlockReasonKey, Is.EqualTo("UI_TEAM_EDIT_BLOCKED"));

        controller.State.Phase = ERunPhase.BattleEnd;
        Assert.That(service.CanEdit, Is.False);

        controller.State.Phase = ERunPhase.Finished;
        Assert.That(service.CanEdit, Is.False);

        controller.State.Phase = ERunPhase.Reward;
        Assert.That(service.CanEdit, Is.True);
    }

    [Test]
    public void Team_writes_are_rejected_during_battle()
    {
        var (service, controller, _) = Build();
        var instanceId = service.GetPoolEntries()[0].InstanceId;
        controller.State.Phase = ERunPhase.Battle;

        Assert.That(service.AssignToSlot(0, instanceId).Ok, Is.False);
        Assert.That(service.UnassignSlot(0).Ok, Is.False);
    }

    #endregion

    #region 上阵 / 下阵 / 自动迁移

    [Test]
    public void Slots_and_pool_reflect_assignment_state()
    {
        var (service, _, _) = Build(poolSize: 2);

        Assert.That(service.GetSlots().Select(s => s.InstanceId), Is.EqualTo(new[] { "inst-0", "inst-1", null }));

        var pool = service.GetPoolEntries();
        Assert.That(pool.Select(p => (p.InstanceId, p.AssignedSlotIndex, p.DeckSize)), Is.EqualTo(new[]
        {
            ("inst-0", (int?)0, 1),
            ("inst-1", (int?)1, 1),
        }));

        Assert.That(service.AssignToSlot(2, "inst-1").Ok, Is.True);
        Assert.That(service.GetSlots().Select(s => s.InstanceId), Is.EqualTo(new[] { "inst-0", null, "inst-1" }));
        Assert.That(service.IsDirty, Is.True, "写操作要标记待保存");
    }

    [Test]
    public void Assigning_a_character_already_in_another_slot_migrates_it()
    {
        var (service, _, _) = Build(poolSize: 1);

        Assert.That(service.AssignToSlot(0, "inst-0").Ok, Is.True);
        Assert.That(service.AssignToSlot(RunConstants.SlotCount - 1, "inst-0").Ok, Is.True, "同一实例迁到别的槽");

        var slots = service.GetSlots();
        Assert.That(slots[0].InstanceId, Is.Null, "原槽自动清空（同一实例不占多槽）");
        Assert.That(slots[RunConstants.SlotCount - 1].InstanceId, Is.EqualTo("inst-0"));
    }

    [Test]
    public void Assigning_to_the_same_slot_is_a_no_op_success()
    {
        var (service, _, _) = Build(poolSize: 1);
        service.AssignToSlot(1, "inst-0");

        var again = service.AssignToSlot(1, "inst-0");

        Assert.That(again.Ok, Is.True);
        Assert.That(again.MessageKey, Is.EqualTo("UI_TEAM_ALREADY_DEPLOYED"));
        Assert.That(service.GetSlots()[1].InstanceId, Is.EqualTo("inst-0"));
    }

    [Test]
    public void Assign_rejects_unknown_character_and_invalid_slot()
    {
        var (service, _, _) = Build(poolSize: 1);

        Assert.That(service.AssignToSlot(0, "inst.missing").Ok, Is.False);
        Assert.That(service.AssignToSlot(-1, "inst-0").Ok, Is.False);
        Assert.That(service.AssignToSlot(RunConstants.SlotCount, "inst-0").Ok, Is.False);
    }

    [Test]
    public void Unassign_clears_the_slot_and_reports_empty_slot()
    {
        var (service, _, _) = Build(poolSize: 1);
        service.AssignToSlot(0, "inst-0");

        Assert.That(service.UnassignSlot(0).Ok, Is.True);
        Assert.That(service.GetSlots()[0].InstanceId, Is.Null);
        Assert.That(service.UnassignSlot(0).MessageKey, Is.EqualTo("UI_TEAM_SLOT_ALREADY_EMPTY"));
    }

    #endregion

    #region 被动视图

    [Test]
    public void Passives_view_lists_all_descriptions_in_definition_order()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                [CombatSimulationTestBuilder.PartyHpCardId] = new()
                {
                    Id = CombatSimulationTestBuilder.PartyHpCardId,
                    Stats = new CardStatBlockDto { HpCap = 10 },
                },
            },
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal)
            {
                ["buff.p1"] = new() { Id = "buff.p1", DescId = "buff.p1.desc" },
                ["buff.p2"] = new() { Id = "buff.p2", DescId = "buff.p2.desc" },
            });

        var controller = new RunController(new RunMod { MaxRing = 5 });
        controller.CreateRun(StoryId, new HostRng(20260921, "test"), []);
        var hero = new CharacterInstance(
            new CharacterDto
            {
                Id = "hero_passive",
                Cards = [CombatSimulationTestBuilder.PartyHpCardId],
                Passives =
                [
                    new PassiveRefDto { BuffId = "buff.p1", RequiredStars = 1 },
                    new PassiveRefDto { BuffId = "buff.p2", RequiredStars = 2 },
                ],
            },
            "inst-passive");
        controller.AddToCharacterPool(hero);

        var service = new RunTeamEditService(controller, registry);

        Assert.That(service.GetPassiveViews("inst-passive"), Is.EqualTo(new[]
        {
            new TeamPassiveView("buff.p1.desc", 1, false),
            new TeamPassiveView("buff.p2.desc", 2, false),
        }));

        hero.TryAddStars(1);
        Assert.That(service.GetPassiveViews("inst-passive"), Is.EqualTo(new[]
        {
            new TeamPassiveView("buff.p1.desc", 1, true),
            new TeamPassiveView("buff.p2.desc", 2, false),
        }));
    }

    #endregion

    #region 只读卡组（初始卡 + 按定位卡池合并）

    [Test]
    public void Overview_lists_all_owners_first_and_each_shared_pool_only_once()
    {
        var (service, controller, _) = Build(
            poolSize: 2,
            role: ERole.Attack,
            extraCards: [("atk_card", ERole.Attack), ("def_card", ERole.Defense)]);
        Assert.That(service.UnassignSlot(1).Ok, Is.True);
        controller.State.AddCard("def_card", ERole.Defense);
        controller.State.AddCard("atk_card", ERole.Attack);

        var cards = service.GetDeckOverview();
        Assert.That(cards.Select(entry => entry.Owner?.InstanceId),
            Is.EqualTo(new[] { "inst-0", "inst-1", null, null }));
        Assert.That(cards.Take(2).Select(entry => entry.CardId),
            Is.All.EqualTo(CombatSimulationTestBuilder.PartyHpCardId));
        Assert.That(cards.Skip(2).Select(entry => entry.CardId),
            Is.EquivalentTo(new[] { "atk_card", "def_card" }));
    }

    [Test]
    public void Deck_view_merges_starter_cards_with_matching_role_pool()
    {
        var (service, controller, _) = Build(
            poolSize: 1,
            role: ERole.Attack,
            extraCards: [("atk_card", ERole.Attack), ("def_card", ERole.Defense)]);
        controller.State.AddCard("atk_card", ERole.Attack);
        controller.State.AddCard("def_card", ERole.Defense);

        Assert.That(service.GetDeck("inst-0")!.CardIds, Is.EqualTo(new[]
        {
            CombatSimulationTestBuilder.PartyHpCardId,
            "atk_card",
        }));
        Assert.That(service.GetPoolEntries()[0].DeckSize, Is.EqualTo(2));
        Assert.That(service.ComputeAttributeMap("inst-0")["MaxHealth"], Is.EqualTo(11f));
    }

    #endregion

    #region 事件广播（Run 功能内部总线）

    [Test]
    public void Assignment_and_unassignment_broadcast_on_the_run_bus()
    {
        var (service, controller, _) = Build(poolSize: 2);
        var captured = new List<RunCharacterAssignedPayload>();
        var listener = controller.State.OnRunCharacterAssigned((payload, _) => captured.Add(payload));

        Assert.That(service.AssignToSlot(2, "inst-1").Ok, Is.True);
        Assert.That(service.AssignToSlot(0, "inst-1").Ok, Is.True);
        Assert.That(service.UnassignSlot(0).Ok, Is.True);

        Assert.That(captured.Select(p => (p.SlotIndex, p.PreviousInstanceId, p.CurrentInstanceId)), Is.EqualTo(new[]
        {
            (1, "inst-1", (string?)null),
            (2, (string?)null, "inst-1"),
            (2, "inst-1", (string?)null),
            (0, "inst-0", "inst-1"),
            (0, "inst-1", (string?)null),
        }));
        listener.Off();
    }

    [Test]
    public void Role_pool_change_payload_carries_role()
    {
        var (_, controller, _) = Build(poolSize: 1);
        var captured = new List<RunDeckChangedPayload>();
        var listener = controller.State.OnRunDeckChanged((payload, _) => captured.Add(payload));

        controller.NotifyDeckChanged(ERole.Support);

        Assert.That(captured, Has.Count.EqualTo(1));
        Assert.That(captured[0].Role, Is.EqualTo(ERole.Support));

        listener.Off();
        Assert.That(controller.State.InternalBus.Has(RunModEventTable.RunDeckChanged), Is.False, "Off 后不再订阅");
    }

    #endregion

    #region 装配

    private static (RunTeamEditService Service, RunController Controller, GameDefinitionRegistry Registry) Build(
        int poolSize = 2,
        ERole role = ERole.None,
        IReadOnlyList<(string CardId, ERole Role)>? extraCards = null)
    {
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        foreach (var (cardId, cardRole) in extraCards ?? [])
        {
            registry.Store.CardsMutable[cardId] = new CardDto
            {
                Id = cardId,
                Role = cardRole,
                Stats = new CardStatBlockDto { HpCap = 1 },
            };
        }

        var controller = new RunController(new RunMod { MaxRing = 5 });
        controller.CreateRun(StoryId, new HostRng(20260921, "test"), []);

        for (var i = 0; i < poolSize; i++)
        {
            var character = new CharacterInstance(
                new CharacterDto
                {
                    Id = $"hero_{i}",
                    Role = role,
                    Cards = [CombatSimulationTestBuilder.PartyHpCardId],
                },
                $"inst-{i}");
            controller.AddToCharacterPool(character);
        }

        return (new RunTeamEditService(controller, registry), controller, registry);
    }

    #endregion
}
