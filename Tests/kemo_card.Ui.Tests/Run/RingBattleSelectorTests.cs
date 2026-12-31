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

[TestFixture]
public sealed class RingBattleSelectorTests
{
    [Test]
    public void Shipped_brothers_are_only_in_roguelike_ring_one()
    {
        var registry = BaseGameContent.BuildRegistry();
        var story = registry.Store.Stories["base-rogue"];
        Assert.That(story.RingBattlePools.Where(pool => pool.Battles.Any(entry => entry.BattleId == "awakening_brothers"))
            .Select(pool => pool.Ring), Is.EqualTo(new[] { 1 }));
        Assert.That(RingBattleSelector.Select(registry, "base-rogue", 1, 42).Id, Is.EqualTo("awakening_brothers"));
        var bosses = new[] { "season_spring", "season_summer", "season_autumn", "season_winter" };
        var pool = story.RingBattlePools.Single(p => p.Ring == 2);
        Assert.That(pool.Battles.Select(b => b.BattleId), Is.EquivalentTo(bosses));
        Assert.That(pool.Battles.Select(b => b.Weight), Is.All.EqualTo(1));
        Assert.That(Enumerable.Range(1, 100).Select(seed => RingBattleSelector.Select(registry, "base-rogue", 2, seed).Id)
            .Distinct(), Is.EquivalentTo(bosses));
        Assert.That(registry.Store.Battles.ContainsKey("forest_black_bears"), Is.True);
        Assert.That(RingBattleSelector.Select(registry, "base-rogue", 3, 42).Id, Is.EqualTo("undead_discovery"));
        Assert.That(story.RingBattlePools.Where(pool => pool.Battles.Any(entry => entry.BattleId == "undead_discovery"))
            .Select(pool => pool.Ring), Is.EqualTo(new[] { 3 }));
        Assert.Throws<InvalidOperationException>(() => RingBattleSelector.Select(registry, "base-rogue", 4, 42));
    }

    [Test]
    public void Weighted_pool_is_reproducible_independent_of_content_order_and_excludes_other_rings()
    {
        var registry = BaseGameContent.BuildRegistry();
        var entries = new List<WeightedBattleRefDto> {
            new() { BattleId = "awakening_brothers", Weight = 1 }, new() { BattleId = "forest_ambush", Weight = 3 } };
        registry.Store.StoriesMutable["pool-test"] = new()
        {
            Id = "pool-test", RingBattlePools = [
            new() { Ring = 1, Battles = entries },
            new() { Ring = 2, Battles = [new() { BattleId = "forest_ambush" }] } ]
        };
        var choices = Enumerable.Range(1, 200).Select(seed => RingBattleSelector.Select(registry, "pool-test", 1, seed).Id).ToArray();
        entries.Reverse();
        var repeated = Enumerable.Range(1, 200).Select(seed => RingBattleSelector.Select(registry, "pool-test", 1, seed).Id).ToArray();
        Assert.That(repeated, Is.EqualTo(choices));
        Assert.That(choices.Distinct(), Is.EquivalentTo(new[] { "awakening_brothers", "forest_ambush" }));
        Assert.That(choices.Count(id => id == "forest_ambush"), Is.InRange(120, 180));
        for (var seed = 1; seed < 20; seed++)
            Assert.That(RingBattleSelector.Select(registry, "pool-test", 2, seed).Id, Is.EqualTo("forest_ambush"));
    }

    [Test]
    public void Run_uses_its_pool_records_the_actual_battle_and_rejects_a_second_win_in_one_ring_after_loading()
    {
        var registry = RunTestHelper.CreateRegistryWithHpCard();
        registry.Store.StoriesMutable["pool-test"] = new()
        {
            Id = "pool-test", RingBattlePools = [
            new() { Ring = 1, Battles = [new() { BattleId = RunTestHelper.TestBattleId }] },
            new() { Ring = 2, Battles = [new() { BattleId = RunTestHelper.TestBattleId }] } ]
        };
        var model = new RunMod { StoryId = "pool-test", CurrentRing = 1, Phase = ERunPhase.Event };
        for (var index = 0; index < RunConstants.SlotCount; index++)
        {
            var character = RunTestHelper.CreateCharacterWithHp(index);
            model.AddToCharacterPool(character);
            model.PlayerStates[index].SetActiveCharacter(character);
        }
        var controller = new RunController(model);
        controller.StartBattle(registry, new HostRng(42, "run"), 42);
        controller.EndBattle(true);
        Assert.That(model.BattleHistory.Single().BattleId, Is.EqualTo(RunTestHelper.TestBattleId));
        Assert.That(model.BattleHistory.Single().Ring, Is.EqualTo(1));
        controller.LoadRun(model.ToDto());
        model.Phase = ERunPhase.Event;
        Assert.Throws<InvalidOperationException>(() => controller.StartBattle(registry, new HostRng(42, "run"), 42));
        model.CurrentRing = 2;
        Assert.DoesNotThrow(() => controller.StartBattle(registry, new HostRng(42, "run"), 42));
        controller.AbandonRun();
    }

    [Test]
    public void Validation_rejects_bad_pools_and_bad_life_bar_actions()
    {
        var registry = BaseGameContent.BuildRegistry();
        registry.Store.StoriesMutable["invalid"] = new()
        {
            Id = "invalid", RingBattlePools = [
            new() { Ring = 0, Battles = [new() { BattleId = "missing", Weight = 0 }] },
            new() { Ring = 0 } ]
        };
        registry.Store.EnemiesMutable["invalid"] = new()
        {
            Id = "invalid", MaxHp = 1, LifeBars = [
            new() { MaxHp = 0, ActionSequence = [new() { SkillId = "missing", ActionCount = 0 }] } ]
        };
        var errors = new ContentDefinitionValidator().Validate(registry.Store);
        Assert.That(errors.Count(error => error.DefinitionId == "invalid" && error.Category == EContentCategory.Story), Is.GreaterThanOrEqualTo(3));
        Assert.That(errors.Count(error => error.DefinitionId == "invalid" && error.Category == EContentCategory.Enemy), Is.EqualTo(2));
    }

    [Test]
    public void Ring_battle_selector_avoids_experienced_battles_and_falls_back_when_all_seen()
    {
        var enemy = new EnemyDto { Id = "e_pool", DisplayNameId = "e_pool", MaxHp = 10 };
        var wave = new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = enemy.Id, Count = 1 }] };
        var b1 = new BattleDto { Id = "b1", DisplayNameId = "b1", Waves = [wave] };
        var b2 = new BattleDto { Id = "b2", DisplayNameId = "b2", Waves = [wave] };
        var story = new StoryDto
        {
            Id = "s1",
            DisplayNameId = "s1",
            RingBattlePools =
            [
                new RingBattlePoolDto
                {
                    Ring = 1,
                    Battles =
                    [
                        new WeightedBattleRefDto { BattleId = "b1", Weight = 100 },
                        new WeightedBattleRefDto { BattleId = "b2", Weight = 1 },
                    ],
                },
            ],
        };
        var bundle = new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with
        {
            Enemies = new Dictionary<string, EnemyDto>(StringComparer.Ordinal) { [enemy.Id] = enemy },
            Battles = new Dictionary<string, BattleDto>(StringComparer.Ordinal) { ["b1"] = b1, ["b2"] = b2 },
            Stories = new Dictionary<string, StoryDto>(StringComparer.Ordinal) { ["s1"] = story },
        });
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out _);

        var fresh = RingBattleSelector.Select(registry, "s1", 1, 42, new HashSet<string>(StringComparer.Ordinal) { "b1" });
        Assert.That(fresh.Id, Is.EqualTo("b2"), "存在未经历战斗时应跳过已经历的 b1");

        var fallback = RingBattleSelector.Select(registry, "s1", 1, 42, new HashSet<string>(StringComparer.Ordinal) { "b1", "b2" });
        Assert.That(fallback.Id, Is.EqualTo("b1").Or.EqualTo("b2"), "全部经历过时回退完整池");
    }
}