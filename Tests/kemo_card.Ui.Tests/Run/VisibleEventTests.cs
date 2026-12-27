using System.Text.Json;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Adventure;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

[TestFixture]
public sealed class VisibleEventTests
{
    #region 奖励结算

    [Test]
    public void Gold_is_claimed_once_and_visible_event_counts_toward_boss()
    {
        var service = Service(EVisibleEventKind.Gold);
        Assert.That(service.OpenNode(0, 2), Is.True);
        Assert.That(service.LeaveNode(), Is.False);
        Assert.That(service.ClaimVisibleReward(), Is.True);
        Assert.That(service.State.SharedGold, Is.EqualTo(150));
        Assert.That(service.ClaimVisibleReward(), Is.False);
        Assert.That(service.OpenNode(0, 2), Is.False);
        Assert.That(service.CanStartBoss, Is.False);
        service.OpenNode(0, 0); service.LeaveNode();
        Assert.That(service.CanStartBoss, Is.True);
    }

    [TestCase(EVisibleEventKind.RolePack, 5)]
    [TestCase(EVisibleEventKind.AllRolesPack, 5)]
    public void Packs_grant_every_card_without_duplicates_or_exclusives(EVisibleEventKind kind, int count)
    {
        var service = Service(kind);
        service.OpenNode(0, 2);
        var cards = service.CurrentVisibleReward!.CardIds.ToArray();
        Assert.That(cards.Length, Is.EqualTo(count));
        Assert.That(cards.Distinct().Count(), Is.EqualTo(count));
        Assert.That(cards.All(id => !service.Store.Cards[id].IsExclusive && service.Store.Cards[id].Rarity != ERarity.Exclusive), Is.True);
        Assert.That(cards.Contains("warrior_upgrade"), Is.False, "reward pools only use the lowest card in an upgrade group");
        if (kind == EVisibleEventKind.RolePack)
            Assert.That(cards.All(id => service.Store.Cards[id].Role == ERole.Attack), Is.True);
        Assert.That(service.ClaimVisibleReward(), Is.True);
        Assert.That(service.State.CardCollection, Is.EquivalentTo(cards));
        foreach (var role in Enum.GetValues<ERole>())
        {
            var expected = cards.Where(id => service.Store.Cards[id].Role == role).ToArray();
            Assert.That(service.State.GetRoleCardPool(role), Is.EquivalentTo(expected), $"role pool {role}");
        }
        Assert.That(service.ClaimVisibleReward(), Is.False);
    }

    [TestCase(EVisibleEventKind.RolePack)]
    [TestCase(EVisibleEventKind.AllRolesPack)]
    public void Packs_grant_available_cards_when_fewer_than_the_configured_size(EVisibleEventKind kind)
    {
        var service = Service(kind, cardsPerRole: 1, packSize: 4);
        service.OpenNode(0, 2);

        var cards = service.CurrentVisibleReward!.CardIds.ToArray();
        Assert.That(cards, Has.Length.EqualTo(kind == EVisibleEventKind.RolePack ? 1 : 3));
        Assert.That(service.CanSkipVisibleReward, Is.False);
        Assert.That(service.ClaimVisibleReward(), Is.True);
        Assert.That(service.State.CardCollection, Is.EquivalentTo(cards));
    }

    [Test]
    public void All_roles_pack_honors_the_configured_draw_size()
    {
        var service = Service(EVisibleEventKind.AllRolesPack, packSize: 2);
        service.OpenNode(0, 2);

        Assert.That(service.CurrentVisibleReward!.CardIds, Has.Count.EqualTo(2));
        Assert.That(service.ClaimVisibleReward(), Is.True);
    }

    [Test]
    public void Owned_upgradeable_cards_remain_in_pool_and_upgrade_role_pool_in_place()
    {
        var service = Service(EVisibleEventKind.RolePack);
        foreach (var id in new[] { "Attack_0", "Attack_1", "Attack_2" })
            service.State.AddCard(id, ERole.Attack);
        var characters = Enumerable.Range(0, 2).Select(index => new CharacterInstance(new CharacterDto
        { Id = $"hero{index}", Role = ERole.Attack, Cards = ["exclusive"] })).ToArray();
        foreach (var character in characters) service.State.AddToCharacterPool(character);
        service.OpenNode(0, 2);
        Assert.That(service.CurrentVisibleReward!.CardIds, Does.Contain("Attack_0"));
        Assert.That(service.CurrentVisibleReward.CardIds, Does.Not.Contain("Attack_1").And.Not.Contain("Attack_2"));
        Assert.That(service.ClaimVisibleReward(), Is.True);
        Assert.That(service.State.CardCollection, Does.Contain("warrior_upgrade").And.Not.Contain("Attack_0"));
        var rolePool = service.State.GetRoleCardPool(ERole.Attack);
        Assert.That(rolePool, Does.Contain("warrior_upgrade").And.Not.Contain("Attack_0"));
        foreach (var character in characters)
        {
            Assert.That(character.BuildDeckCardIds(rolePool), Is.EquivalentTo(new[] { "exclusive" }.Concat(rolePool)),
                "进入战斗时按定位卡池合并进角色卡组");
        }
        var rewards = new RunCardPackRewards(new RunController(service.State), service.Store);
        Assert.That(rewards.EligibleCards().Select(card => card.Id), Does.Not.Contain("Attack_0"));
    }

    [Test]
    public void Cards_that_become_ineligible_after_preparation_do_not_partially_grant_a_pack()
    {
        var service = Service(EVisibleEventKind.RolePack);
        service.OpenNode(0, 2);
        var blocked = service.CurrentVisibleReward!.CardIds.First(id => id != "Attack_0");
        service.State.AddCard(blocked, ERole.Attack);
        Assert.That(service.ClaimVisibleReward(), Is.False);
        Assert.That(service.State.CardCollection, Is.EquivalentTo(new[] { blocked }));
        Assert.That(service.State.Map!.NodeOpen, Is.True);
        Assert.That(service.CanSkipVisibleReward, Is.True);
    }

    [TestCase(EVisibleEventKind.RolePack)]
    [TestCase(EVisibleEventKind.AllRolesPack)]
    public void Empty_pools_allow_explicit_skip(EVisibleEventKind kind)
    {
        var service = Service(kind, completePools: false);
        service.OpenNode(0, 2);
        Assert.That(service.CanSkipVisibleReward, Is.True);
        Assert.That(service.ClaimVisibleReward(), Is.False);
        Assert.That(service.State.CardCollection, Is.Empty);
        Assert.That(service.State.Items.Relics, Is.Empty);
        Assert.That(service.LeaveNode(), Is.True);
        Assert.That(service.State.Map!.Nodes.Single(node => node.Step == 2).Completed, Is.True);
    }

    #endregion

    #region 生成与存档

    [Test]
    public void Reward_contents_survive_serialization_and_snapshots_are_independent()
    {
        var service = Service(EVisibleEventKind.AllRolesPack);
        service.OpenNode(0, 2);
        var snapshot = service.State.ToDto();
        var ids = service.CurrentVisibleReward!.CardIds.ToArray();
        var restored = new RunMod();
        restored.RestoreFrom(JsonSerializer.Deserialize<RunDto>(JsonSerializer.Serialize(snapshot))!.Normalize());
        var reloaded = new RunAdventureService(new RunController(restored), Definitions());
        reloaded.EnsureMap();
        Assert.That(reloaded.CurrentVisibleReward!.CardIds, Is.EqualTo(ids));
        service.CurrentVisibleReward.CardIds.Clear();
        Assert.That(snapshot.Map!.CurrentNode!.VisibleReward!.CardIds, Is.EqualTo(ids));
        Assert.That(reloaded.ClaimVisibleReward(), Is.True);
    }

    [Test]
    public void Three_reward_kinds_and_role_are_fixed_on_the_map_and_can_repeat_in_later_rings()
    {
        var service = new RunAdventureService(new RunController(new RunMod { StoryId = "empty", RunSeed = 123 }), Definitions());
        var kinds = new HashSet<EVisibleEventKind>();
        for (var ring = 1; ring <= 8; ring++)
        {
            service.State.CurrentRing = ring;
            service.EnsureMap();
            foreach (var branch in service.State.Map!.Nodes.GroupBy(node => node.Branch))
            {
                Assert.That(branch.Count(node => node.Kind == ERunNodeKind.Event), Is.EqualTo(1));
                var reward = branch.Single(node => node.Kind == ERunNodeKind.VisibleEvent).VisibleReward!;
                kinds.Add(reward.Kind);
                Assert.That(reward.Prepared, Is.False, "only the reward kind and role are revealed before entering");
                if (reward.Kind == EVisibleEventKind.RolePack) Assert.That(reward.Role, Is.Not.EqualTo(ERole.None));
            }
        }
        Assert.That(kinds, Is.EquivalentTo(new[] { EVisibleEventKind.RolePack, EVisibleEventKind.AllRolesPack, EVisibleEventKind.Gold }));
        Assert.That(service.State.ReservedEventIds, Is.Empty, "visible rewards are not subject to random event deduplication");
    }

    #endregion

    private static RunAdventureService Service(
        EVisibleEventKind kind, bool completePools = true, int cardsPerRole = 7,
        int packSize = RunConstants.DefaultAllRolesPackSize) =>
        new(new RunController(new RunMod
        {
            StoryId = "empty", RunSeed = 51, Map = new RunMapState
            {
                Ring = 1, SelectedBranch = 0, Nodes = [
                new() { Branch = 0, Step = 0, Kind = ERunNodeKind.Event },
                new() { Branch = 0, Step = 1, Kind = ERunNodeKind.Shop },
                new() { Branch = 0, Step = 2, Kind = ERunNodeKind.VisibleEvent, VisibleReward = new() { Kind = kind, Role = ERole.Attack } },
            ]
            }
        }), Definitions(completePools, cardsPerRole), packSize, packSize);

    private static GameDefinitionRegistry Definitions(bool completePools = true, int cardsPerRole = 7)
    {
        var cards = new Dictionary<string, CardDto>();
        if (completePools)
            foreach (var role in Enum.GetValues<ERole>().Where(role => role != ERole.None))
                for (var index = 0; index < cardsPerRole; index++)
                {
                    var id = $"{role}_{index}";
                    cards[id] = new CardDto { Id = id, DisplayNameId = id, Role = role, CardGroupId = role == ERole.Attack && index == 0 ? "warrior" : null };
                }
        cards["exclusive_flag"] = new() { Id = "exclusive_flag", Role = ERole.Attack, IsExclusive = true };
        cards["exclusive_rarity"] = new() { Id = "exclusive_rarity", Role = ERole.Attack, Rarity = ERarity.Exclusive };
        if (completePools) cards["warrior_upgrade"] = new() { Id = "warrior_upgrade", Role = ERole.Attack, CardGroupId = "warrior", UpgradeTier = 1 };
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with {
            Cards = cards,
        })], out var report);
        Assert.That(report.RemovedValidationErrors, Is.Empty);
        return registry;
    }
}
