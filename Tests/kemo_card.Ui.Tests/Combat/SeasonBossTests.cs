using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class SeasonBossTests
{
    private static readonly CombatTargetRef Boss = new(ECombatSide.Enemy, 0);

    [TestCase("spring", MarbleColor.Green, EElement.Green)]
    [TestCase("summer", MarbleColor.Red, EElement.Red)]
    [TestCase("autumn", MarbleColor.Yellow, EElement.Yellow)]
    [TestCase("winter", MarbleColor.Blue, EElement.Blue)]
    public void Both_bars_loop_and_keep_the_same_domain(string season, MarbleColor color, EElement element)
    {
        using var sim = Start(season);
        var boss = sim.EnemyTeam.Enemies.Single();
        var domain = sim.EnemyTeam.ActiveDomain;
        Assert.That(domain?.GameplayEffectId, Is.EqualTo($"season_{season}_domain"));
        Assert.That(boss.CurrentHp, Is.EqualTo(2100));
        Assert.That(boss.Asc.GetCurrentValue(AttributeIds.Defense), Is.Zero);
        Assert.That(boss.Asc.GetCurrentValue(AttributeIds.Attack), Is.Zero);
        foreach (var ch in sim.PlayerTeam.Characters)
            ch.Asc.SetBaseValue(AttributeIds.Defense, 7);

        var board = sim.Marble;
        foreach (var peg in board.Pegs)
            peg.Color = MarbleColor.Pink;
        for (var round = 0; round < 2; round++)
        {
            var first = Turn(sim).Single();
            Assert.That(first.Element, Is.EqualTo(element));
            Assert.That(first.Amount, Is.EqualTo(43));
            Assert.That(Turn(sim).Single().Amount, Is.EqualTo(50));
            Assert.That(Turn(sim).Select(hit => hit.Amount), Is.EqualTo(new[] { 23f, 23f, 23f }));
        }
        Assert.That(board.CountPegsByColor(color), Is.EqualTo(6));
        Assert.That(Turn(sim).Single().Amount, Is.EqualTo(6 * 30 - 7));
        Assert.That(board.CountPegsByColor(color), Is.EqualTo(1));
        Assert.That(boss.ActionSequenceIndex, Is.Zero);

        sim.TransitionTo(ECombatPhase.CardExecution);
        DamagePipeline.Settle(sim, new(ECombatSide.Player, 0), Boss, 2100);
        Assert.That(Turn(sim).Single().Amount, Is.EqualTo(68));
        Assert.That(sim.EnemyTeam.ActiveDomain, Is.SameAs(domain));
        Assert.That(boss.CurrentHp, Is.EqualTo(2000));
        Assert.That(board.Pegs.All(p => p.Color == color), Is.True);
        float Resist() => boss.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageTakenScale);
        Assert.That(Resist(), Is.EqualTo(-0.5f));
        board.AddDestructionCount(25);
        Assert.That(Turn(sim).Single().Amount, Is.EqualTo(43));
        Assert.That(Turn(sim).Single().Amount, Is.EqualTo(68));
        Assert.That(Resist(), Is.EqualTo(-0.5f));
        Assert.That(Turn(sim), Is.Empty);
        Assert.That(Resist(), Is.Zero);
        var attacks = sim.PlayerTeam.Characters.Select(ch => ch.Asc.GetCurrentValue(AttributeIds.Attack));
        Assert.That(attacks, Is.All.EqualTo(-6f));
        var hits = Turn(sim);
        Assert.That(hits.Select(hit => hit.Amount), Is.EqualTo(new[] { 18f, 18f, 18f, 18f }));
        Assert.That(hits.Select(hit => hit.Target).Distinct().Count(), Is.EqualTo(1));
        Assert.That(attacks, Is.All.EqualTo(-6f));
        Assert.That(Turn(sim).Single().Amount, Is.EqualTo(board.Pegs.Count * 30 - 7));
        Assert.That(attacks, Is.All.Zero);
        Assert.That(boss.ActionSequenceIndex, Is.Zero);
        Assert.That(board.CountPegsByColor(color), Is.EqualTo(1));
        Assert.That(Turn(sim).Single().Amount, Is.EqualTo(68));
        board.AddDestructionCount(24.99);
        board.AddDestructionHealCount(100);
        Assert.That(Turn(sim).Single().Amount, Is.EqualTo(93));
    }

    [Test]
    public void Scoring_keeps_fractional_points_and_domain_replacement_removes_the_scale()
    {
        using var sim = Start("spring");
        var board = sim.Marble;
        var peg = board.Pegs[0];
        peg.Color = MarbleColor.Green;
        peg.Points = 1;
        Assert.That(board.TryTriggerPegScore(peg.Id, sourceColor: MarbleColor.Green), Is.True);
        Assert.That(board.Count, Is.EqualTo(0.15).Within(1e-8));
        board.TryTriggerPegScore(peg.Id, sourceColor: MarbleColor.Pink);
        Assert.That(board.HealCount, Is.EqualTo(0.1).Within(1e-8));
        foreach (var percent in new[] { 1, 0 })
        {
            Assert.That(sim.DomainManager.TrySetEnemyDomain("season_spring_domain",
                new Dictionary<string, object> { ["pegColor"] = "Green", ["pegPointPercent"] = percent }), Is.True);
            Assert.That(board.EffectivePegPoints(peg), Is.EqualTo(percent == 0 ? 0d : 0.1d));
        }
        sim.DomainManager.ClearEnemyDomain();
        Assert.That(board.EffectivePegPoints(peg), Is.EqualTo(1d));
        Assert.That(peg.Points, Is.EqualTo(1));

        // 0.1 的压制下限只保护正点数；负点数沿用同一倍率，不因领域被抬成正值。
        peg.Points = -2;
        Assert.That(sim.DomainManager.TrySetEnemyDomain("season_spring_domain",
            new Dictionary<string, object> { ["pegColor"] = "Green", ["pegPointPercent"] = 10 }), Is.True);
        Assert.That(board.EffectivePegPoints(peg), Is.EqualTo(-0.2).Within(1e-8));
    }

    [Test]
    public void Absorb_only_changes_color_and_zero_matches_do_not_hit()
    {
        using var sim = Start("spring");
        var board = sim.Marble;
        var effect = new MarblePegEffect("special", RemainingTriggers: 3);
        foreach (var peg in board.Pegs)
        {
            peg.Color = MarbleColor.Green;
            peg.Points = 9;
            peg.AttachedEffect = effect;
        }
        var original = board.Pegs.Select(p => (p.Id, p.Position, p.Radius)).ToArray();
        Assert.That(board.AbsorbPegs(MarbleColor.Green, 2), Is.EqualTo(2));
        Assert.That(board.AbsorbPegs(MarbleColor.None), Is.Zero);
        var skill = sim.Definitions.Store.Skills["season_spring_drain"];
        DamageDealtEvent[] Drain()
        {
            sim.Presentation.Clear();
            SkillPayloadExecutor.Execute(sim, skill, Boss, [new(ECombatSide.Player, 0)]);
            return sim.Presentation.Drain().OfType<DamageDealtEvent>().Where(hit => hit.Source == Boss).ToArray();
        }
        Assert.That(Drain().Single().Amount, Is.EqualTo((original.Length - 2) * 30));
        Assert.That(Drain(), Is.Empty);
        Assert.That(board.Pegs.Select(p => (p.Id, p.Position, p.Radius)), Is.EqualTo(original));
        Assert.That(board.Pegs.All(p => p.Color == MarbleColor.None && p.Points == 9 && p.AttachedEffect == effect), Is.True);
        Assert.That(board.Count + board.HealCount + board.CCount, Is.Zero);
    }

    [Test]
    public void Player_can_use_absorption_in_a_split_skill_without_leaking_the_result()
    {
        using var sim = Start("spring");
        var board = sim.Marble;
        board.RecolorAllPegs(MarbleColor.Pink);
        board.Pegs[0].Color = board.Pegs[1].Color = MarbleColor.Green;
        var skill = sim.Definitions.Store.Skills["season_spring_drain"];
        var player = new CombatTargetRef(ECombatSide.Player, 0);
        SkillPayloadExecutor.ExecutePhase(sim, skill, player, [Boss], damagePhase: false);
        Assert.That(board.CountPegsByColor(MarbleColor.Green), Is.EqualTo(2));
        SkillPayloadExecutor.ExecutePhase(sim, skill, player, [Boss], damagePhase: true);
        Assert.That(board.CountPegsByColor(MarbleColor.Green), Is.Zero);
        Assert.That(board.CountPegsByColor(MarbleColor.Pink), Is.EqualTo(board.Pegs.Count - 2));
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(2040));
        Assert.That(sim.LastAbsorbedPegCount, Is.Zero);
    }

    [Test]
    public void Intent_tooltip_retains_keyword_text_without_markup()
    {
        Assert.That(KemoCard.Domain.Content.Keywords.KeywordTextFormatter.StripKeywordLinks(
            "[url=kw:absorb_pegs][吸收][/url]盘面所有绿元素撞钉"), Is.EqualTo("[吸收]盘面所有绿元素撞钉"));
    }

    private static DamageDealtEvent[] Turn(CombatSimulation sim)
    {
        sim.Presentation.Clear();
        sim.TransitionTo(ECombatPhase.Enemy);
        sim.AdvancePhase();
        return sim.Presentation.Drain().OfType<DamageDealtEvent>().Where(hit => hit.Source == Boss).ToArray();
    }

    private static CombatSimulation Start(string season)
    {
        var registry = BaseGameContent.BuildRegistry();
        registry.Store.CardsMutable["test.hp"] = new() { Id = "test.hp", Stats = new() { HpCap = 10000 } };
        var party = Enumerable.Range(0, CombatConstants.SlotCount).Select(index => new CharacterInstance(
            new CharacterDto { Id = $"hero-{index}", Cards = ["test.hp"], InitialEnergy = 6, MaxEnergy = 10 })).ToArray();
        var sim = CombatSimulationFactory.TryCreate(registry.Store.Battles["season_" + season], party,
            registry, new HostRng(42, "combat"), 42, null, null, "base.game", CombatRuleCatalog.CreateDefault(), out var error);
        Assert.That(sim, Is.Not.Null, error);
        sim!.RunBattleStart();
        return sim;
    }
}
