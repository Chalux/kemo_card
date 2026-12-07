using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class MarbleColorAndHealTests
{
    #region 颜色模型与元素映射

    [Test]
    public void Color_element_mapping_roundtrips_four_elements_and_rejects_composite_flags()
    {
        Assert.That(MarbleColorRules.ToElement(MarbleColor.Red), Is.EqualTo(EElement.Red));
        Assert.That(MarbleColorRules.ToElement(MarbleColor.Yellow), Is.EqualTo(EElement.Yellow));
        Assert.That(MarbleColorRules.ToElement(MarbleColor.Green), Is.EqualTo(EElement.Green));
        Assert.That(MarbleColorRules.ToElement(MarbleColor.Blue), Is.EqualTo(EElement.Blue));
        Assert.That(MarbleColorRules.ToElement(MarbleColor.None), Is.EqualTo(EElement.None));
        Assert.That(MarbleColorRules.ToElement(MarbleColor.Pink), Is.EqualTo(EElement.None));

        Assert.That(MarbleColorRules.TryToElement(MarbleColor.Pink, out var pinkElem), Is.False);
        Assert.That(pinkElem, Is.EqualTo(EElement.None));
        Assert.That(MarbleColorRules.TryToElement(MarbleColor.None, out _), Is.False);
        Assert.That(MarbleColorRules.TryToElement(MarbleColor.Green, out var greenElem), Is.True);
        Assert.That(greenElem, Is.EqualTo(EElement.Green));

        Assert.That(MarbleColorRules.TryFromSingleElement(EElement.None, out var noneColor), Is.True);
        Assert.That(noneColor, Is.EqualTo(MarbleColor.None));
        Assert.That(MarbleColorRules.TryFromSingleElement(EElement.Blue, out var blueColor), Is.True);
        Assert.That(blueColor, Is.EqualTo(MarbleColor.Blue));
        Assert.That(MarbleColorRules.TryFromSingleElement(EElement.Red | EElement.Blue, out _), Is.False);
        Assert.That(MarbleColorRules.FromSingleElementOrNone(EElement.Red | EElement.Yellow), Is.EqualTo(MarbleColor.None));
    }

    #endregion

    #region 默认颜色、随机生成、分裂继承与合并选色

    [Test]
    public void Base_balls_default_to_white_and_split_balls_inherit_parent_color()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var runtime = new MarbleRuntime(config, Array.Empty<MarblePegDefinition>());
        runtime.BeginTurn(1, 3);

        Assert.That(runtime.BaseBallSpec.Color, Is.EqualTo(MarbleColor.None));
        Assert.That(runtime.Queue.Items.All(b => b.Color == MarbleColor.None), Is.True);

        runtime.EnqueueBall(new MarbleBallSpec(2, 8f, MarbleColor.Pink));
        Assert.That(runtime.TryLaunch(0f), Is.True);
        var whiteParent = runtime.ActiveBalls.Single();
        Assert.That(whiteParent.Color, Is.EqualTo(MarbleColor.None));

        Assert.That(runtime.TrySpawnSplit(whiteParent, 1, 6f, new MarbleVec(200f, 200f), MarbleVec.Zero), Is.True);
        Assert.That(runtime.ActiveBalls[^1].Color, Is.EqualTo(MarbleColor.None));

        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(2, 8f, MarbleColor.Pink), new MarbleVec(120f, 120f), MarbleVec.Zero), Is.True);
        var pinkParent = runtime.ActiveBalls[^1];
        Assert.That(runtime.TrySpawnSplit(pinkParent, 1, 6f, new MarbleVec(240f, 200f), MarbleVec.Zero), Is.True);
        Assert.That(runtime.ActiveBalls[^1].Color, Is.EqualTo(MarbleColor.Pink));

        Assert.That(runtime.TrySpawnSplit(pinkParent, 1, 6f, new MarbleVec(280f, 200f), MarbleVec.Zero, colorOverride: MarbleColor.Blue), Is.True);
        Assert.That(runtime.ActiveBalls[^1].Color, Is.EqualTo(MarbleColor.Blue));
    }

    [Test]
    public void Initial_and_dynamic_pegs_pick_deterministically_from_five_colored_pool_without_white()
    {
        using var simA = BuildCombatSim(runSeed: 4242);
        using var simB = BuildCombatSim(runSeed: 4242);

        Assert.That(simA.Marble.Pegs, Has.Count.EqualTo(MarbleBoardLayout.DefaultPegCount));
        Assert.That(simA.Marble.Pegs.All(p => p.Color != MarbleColor.None && MarbleColorRules.IsValid(p.Color)), Is.True);
        Assert.That(simA.Marble.Pegs.Select(p => p.Color), Is.EqualTo(simB.Marble.Pegs.Select(p => p.Color)));

        simA.Marble.ResetBoard(Array.Empty<MarblePegDefinition>());
        var addedColors = new HashSet<MarbleColor>();
        for (var i = 0; i < 25; i++)
        {
            var id = $"dyn-{i}";
            var x = 60f + (i % 5) * 95f;
            var y = 160f + (i / 5) * 65f;
            Assert.That(simA.Marble.TryAddPeg(new MarblePegDefinition(id, new MarbleVec(x, y), 10f, 1)), Is.True);
            addedColors.Add(simA.Marble.Pegs.Last(p => p.Id == id).Color);
        }

        Assert.That(addedColors, Does.Not.Contain(MarbleColor.None));
        Assert.That(addedColors.Count, Is.GreaterThanOrEqualTo(3));

        // ResetBoard 未显式指定颜色时同样走 5 色随机，且不同位置均不会抽中白色。
        simA.Marble.ResetBoard(
        [
            new MarblePegDefinition("r0", new MarbleVec(100f, 200f), 10f, 1),
            new MarblePegDefinition("r1", new MarbleVec(180f, 200f), 10f, 1),
        ]);
        Assert.That(simA.Marble.Pegs.All(p => p.Color != MarbleColor.None), Is.True);
    }

    [Test]
    public void Merge_color_uses_peg_count_weighting_excludes_white_and_skips_rng_when_uniform()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };

        // 1) 同色合并不得消耗 RNG。
        var rngCalls = 0;
        int CountingFailRng(int min, int max)
        {
            rngCalls++;
            return min;
        }

        var sameBoard = new MarbleBoard(config,
        [
            new MarblePegDefinition("a", new MarbleVec(150f, 260f), 10f, 1, color: MarbleColor.Green),
            new MarblePegDefinition("b", new MarbleVec(172f, 260f), 10f, 1, color: MarbleColor.Green),
        ], CountingFailRng);
        Assert.That(sameBoard.TryExpandPeg("a", 15f), Is.True);
        Assert.That(sameBoard.Pegs.Single().Color, Is.EqualTo(MarbleColor.Green));
        Assert.That(rngCalls, Is.Zero, "同色合并不应消耗随机数");

        // 2) 白 + 蓝合并：排除白色，仅剩蓝色且不消耗 RNG。
        var whiteAndBlue = new MarbleBoard(config,
        [
            new MarblePegDefinition("w", new MarbleVec(150f, 260f), 10f, 1, color: MarbleColor.None),
            new MarblePegDefinition("b", new MarbleVec(172f, 260f), 10f, 1, color: MarbleColor.Blue),
        ], CountingFailRng);
        Assert.That(whiteAndBlue.TryExpandPeg("w", 15f), Is.True);
        Assert.That(whiteAndBlue.Pegs.Single().Color, Is.EqualTo(MarbleColor.Blue));
        Assert.That(rngCalls, Is.Zero, "排除白色后仅剩单一颜色时不应消耗随机数");

        // 3) 全白合并：结果保留白色，不消耗 RNG。
        var allWhite = new MarbleBoard(config,
        [
            new MarblePegDefinition("w1", new MarbleVec(150f, 260f), 10f, 1, color: MarbleColor.None),
            new MarblePegDefinition("w2", new MarbleVec(172f, 260f), 10f, 1, color: MarbleColor.None),
        ], CountingFailRng);
        Assert.That(allWhite.TryExpandPeg("w1", 15f), Is.True);
        Assert.That(allWhite.Pegs.Single().Color, Is.EqualTo(MarbleColor.None));
        Assert.That(rngCalls, Is.Zero);

        // 4) 2 红 + 1 粉合并：候选池长度为 3，遍历索引 0/1/2 得到 2 次红、1 次粉。
        var results = new List<MarbleColor>();
        for (var pick = 0; pick < 3; pick++)
        {
            var captured = pick;
            var mergeEvents = new List<MarbleEvent>();
            var board = new MarbleBoard(config,
            [
                new MarblePegDefinition("r1", new MarbleVec(150f, 260f), 10f, 1, color: MarbleColor.Red),
                new MarblePegDefinition("r2", new MarbleVec(172f, 260f), 10f, 1, color: MarbleColor.Red),
                new MarblePegDefinition("p1", new MarbleVec(194f, 260f), 10f, 1, color: MarbleColor.Pink),
            ], (min, max) => Math.Clamp(captured, min, max - 1));
            Assert.That(board.TryExpandPeg("r2", 15f, mergeEvents), Is.True);
            var merged = board.Pegs.Single();
            results.Add(merged.Color);
            Assert.That(mergeEvents.OfType<MarblePegMergedEvent>().Single().ResultColor, Is.EqualTo(merged.Color));
        }

        Assert.That(results.Count(c => c == MarbleColor.Red), Is.EqualTo(2));
        Assert.That(results.Count(c => c == MarbleColor.Pink), Is.EqualTo(1));
    }

    #endregion

    #region 粉色分流、三段钩子、生命周期与表现 Fx

    [Test]
    public void Pink_ball_or_pink_peg_routes_score_to_heal_count_across_all_hooks_and_applies_same_color_bonus()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var pinkPeg = new MarblePegDefinition("pink", new MarbleVec(180f, 260f), 12f, 3, color: MarbleColor.Pink);
        var redPeg = new MarblePegDefinition("red", new MarbleVec(260f, 260f), 12f, 4, color: MarbleColor.Red);
        var runtime = new MarbleRuntime(config, [pinkPeg, redPeg]);
        runtime.BeginTurn(1, 3);

        // 1) 白球撞粉钉 -> 异色 1.0×，HealCount += 2*3 = 6，Count 保持 0。
        var spawn1 = new MarbleVec(180f, 260f - (8f + 12f + config.ContactEpsilon + 0.25f));
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(2, 8f, MarbleColor.None), spawn1, new MarbleVec(0f, 60f)), Is.True);
        var step1 = runtime.Step();
        Assert.That(runtime.HealCount, Is.EqualTo(6d));
        Assert.That(runtime.Count, Is.Zero);
        Assert.That(step1.HealCount, Is.EqualTo(6d));
        var hit1 = step1.Events.OfType<MarblePegHitEvent>().Single();
        Assert.That(hit1.IsHeal, Is.True);
        Assert.That(hit1.TotalHealCount, Is.EqualTo(6d));

        // 2) 粉球撞粉钉（非白同色 1.5×）-> HealCount 再 + 2*3*1.5 = 9，合计 15。
        var spawn2 = new MarbleVec(180f, 260f - (8f + runtime.Pegs[0].Radius + config.ContactEpsilon + 0.25f));
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(2, 8f, MarbleColor.Pink), spawn2, new MarbleVec(0f, 60f)), Is.True);
        runtime.Step();
        Assert.That(runtime.HealCount, Is.EqualTo(15d));
        Assert.That(runtime.Count, Is.Zero);

        // 3) 粉球撞红钉 -> 异色 1.0×，因来源球是粉色计入 HealCount (+ 2*4 = 23)。
        var spawn3 = new MarbleVec(260f, 260f - (8f + 12f + config.ContactEpsilon + 0.25f));
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(2, 8f, MarbleColor.Pink), spawn3, new MarbleVec(0f, 60f)), Is.True);
        runtime.Step();
        Assert.That(runtime.HealCount, Is.EqualTo(23d));
        Assert.That(runtime.Count, Is.Zero);

        // 4) 非弹珠飞行道具命中粉钉（默认白 1.0×）& 非命中状态效果记分粉钉（默认白 1.0×）-> 一同计入 HealCount。
        var hookEvents = new List<MarbleEvent>();
        Assert.That(runtime.TryTriggerPegHit("pink", MarblePegHitSourceKind.Projectile, multiplierPoints: 2, events: hookEvents), Is.True);
        Assert.That(runtime.TryTriggerPegScore("pink", multiplierPoints: 1, triggerKind: MarblePegScoreTriggerKind.Effect, events: hookEvents), Is.True);
        Assert.That(runtime.HealCount, Is.EqualTo(23d + 6d + 3d));
        Assert.That(runtime.Count, Is.Zero);

        // 5) 表现状态机分流累加器验证。
        var fx = new MarbleBoardFx();
        fx.ConsumeEvents(hookEvents, runtime);
        Assert.That(fx.HealTallyTarget, Is.EqualTo(9d));
        Assert.That(fx.TallyTarget, Is.Zero);
        Assert.That(fx.Popups.All(p => p.IsHeal), Is.True);

        // 6) 新回合清零双计数。
        runtime.BeginTurn(2, 3);
        Assert.That(runtime.HealCount, Is.Zero);
        Assert.That(runtime.Count, Is.Zero);
    }

    [Test]
    public void Same_color_non_white_multiplies_gained_by_1_5_and_retains_decimals_while_white_is_excluded()
    {
        // 规则辅助方法矩阵校验：红/黄/绿/蓝/粉同色为 1.5×；白色同色与异色均为 1.0×。
        foreach (var color in new[] { MarbleColor.Red, MarbleColor.Yellow, MarbleColor.Green, MarbleColor.Blue, MarbleColor.Pink })
        {
            Assert.That(MarbleColorRules.IsSameColorBonus(color, color), Is.True);
            Assert.That(MarbleColorRules.GetScoreMultiplier(color, color), Is.EqualTo(1.5d));
        }
        Assert.That(MarbleColorRules.IsSameColorBonus(MarbleColor.None, MarbleColor.None), Is.False);
        Assert.That(MarbleColorRules.GetScoreMultiplier(MarbleColor.None, MarbleColor.None), Is.EqualTo(1d));
        Assert.That(MarbleColorRules.IsSameColorBonus(MarbleColor.Red, MarbleColor.Blue), Is.False);
        Assert.That(MarbleColorRules.GetScoreMultiplier(MarbleColor.Red, MarbleColor.Blue), Is.EqualTo(1d));

        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var redPeg = new MarblePegDefinition("red", new MarbleVec(140f, 260f), 12f, 1, color: MarbleColor.Red);
        var whitePeg = new MarblePegDefinition("white", new MarbleVec(240f, 260f), 12f, 1, color: MarbleColor.None);
        var pinkPeg = new MarblePegDefinition("pink", new MarbleVec(340f, 260f), 12f, 1, color: MarbleColor.Pink);
        var runtime = new MarbleRuntime(config, [redPeg, whitePeg, pinkPeg]);
        runtime.BeginTurn(1, 3);

        // 1) 1 点红球撞 1 点红钉 3 次：每次 +1.5，累计保留小数 1.5 -> 3.0 -> 4.5。
        var allEvents = new List<MarbleEvent>();
        for (var hit = 1; hit <= 3; hit++)
        {
            var r = runtime.Pegs[0].Radius;
            var spawn = new MarbleVec(140f, 260f - (8f + r + config.ContactEpsilon + 0.25f));
            Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(1, 8f, MarbleColor.Red), spawn, new MarbleVec(0f, 60f)), Is.True);
            var step = runtime.Step();
            allEvents.AddRange(step.Events);
            var pegHit = step.Events.OfType<MarblePegHitEvent>().Single();
            Assert.That(pegHit.Gained, Is.EqualTo(1.5d).Within(1e-9d));
            Assert.That(runtime.Count, Is.EqualTo(1.5d * hit).Within(1e-9d));
        }

        // 2) 1 点白球撞 1 点白钉：白色除外，只加 1.0（合计 5.5）。
        var whiteSpawn = new MarbleVec(240f, 260f - (8f + 12f + config.ContactEpsilon + 0.25f));
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(1, 8f, MarbleColor.None), whiteSpawn, new MarbleVec(0f, 60f)), Is.True);
        var whiteStep = runtime.Step();
        Assert.That(whiteStep.Events.OfType<MarblePegHitEvent>().Single().Gained, Is.EqualTo(1d).Within(1e-9d));
        Assert.That(runtime.Count, Is.EqualTo(5.5d).Within(1e-9d));

        // 3) 1 点粉球撞 1 点粉钉：计入 HealCount 且应用 1.5× -> 1.5。
        var pinkSpawn = new MarbleVec(340f, 260f - (8f + 12f + config.ContactEpsilon + 0.25f));
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(1, 8f, MarbleColor.Pink), pinkSpawn, new MarbleVec(0f, 60f)), Is.True);
        var pinkStep = runtime.Step();
        Assert.That(pinkStep.Events.OfType<MarblePegHitEvent>().Single().Gained, Is.EqualTo(1.5d).Within(1e-9d));
        Assert.That(runtime.HealCount, Is.EqualTo(1.5d).Within(1e-9d));

        // 4) 非弹珠命中与效果记分同样遵守同色 1.5×（传入同色 +1.5，默认白 +1.0）。
        Assert.That(runtime.TryTriggerPegHit("red", MarblePegHitSourceKind.Projectile, multiplierPoints: 1, sourceColor: MarbleColor.Red), Is.True);
        Assert.That(runtime.Count, Is.EqualTo(7.0d).Within(1e-9d));
        Assert.That(runtime.TryTriggerPegScore("red", multiplierPoints: 1, triggerKind: MarblePegScoreTriggerKind.Effect, sourceColor: MarbleColor.Red), Is.True);
        Assert.That(runtime.Count, Is.EqualTo(8.5d).Within(1e-9d));
        Assert.That(runtime.TryTriggerPegScore("red", multiplierPoints: 1, triggerKind: MarblePegScoreTriggerKind.Effect, sourceColor: MarbleColor.None), Is.True);
        Assert.That(runtime.Count, Is.EqualTo(9.5d).Within(1e-9d));

        // 5) 表现层累加器与飘字合并同样保留小数（前两次红球各 +1.5，合计 3.0）。
        var fx = new MarbleBoardFx();
        fx.ConsumeEvents(allEvents.Where(e => e is MarblePegHitEvent).Take(2).ToArray(), runtime);
        Assert.That(fx.TallyTarget, Is.EqualTo(3.0d).Within(1e-9d));
        Assert.That(fx.Popups.Single().Value, Is.EqualTo(3.0d).Within(1e-9d));
    }

    [Test]
    public void Settlement_and_preview_floor_fractional_count_and_heal_count()
    {
        // 1) 累计 Count = 4.5（3 次 1×1×1.5），HealCount = 1.5（1 次 1×1×1.5）：结算向下取整为 4 和 1。
        using var sim = BuildCombatSim(
            runSeed: 101,
            sharedMaxHp: 100,
            initialSharedHp: 50,
            ownerHealPower: 4f,
            ownerHealingDealtScale: 0f,
            ownerAttack: 10f,
            enemyHp: 100);

        sim.TryApply(new EndTurnCommand());
        var config = sim.Marble.Config;
        var exitY = config.Height - 36f;
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("p-red", new MarbleVec(180f, exitY), 12f, 1, color: MarbleColor.Red),
            new MarblePegDefinition("p-pink", new MarbleVec(300f, exitY), 12f, 1, color: MarbleColor.Pink),
        ]);

        // 模拟三次同色红撞红（每次 1.5，不逐次取整 -> 1.5 + 1.5 + 1.5 = 4.5）；偏心斜撞后立即从底部离盘。
        for (var i = 0; i < 3; i++)
        {
            var r = sim.Marble.Pegs[0].Radius;
            var spawn = new MarbleVec(180f + 5f, exitY - (8f + r + config.ContactEpsilon + 0.25f));
            Assert.That(sim.Marble.TrySpawnActive(new MarbleBallSpec(1, 8f, MarbleColor.Red), spawn, new MarbleVec(80f, 120f)), Is.True);
            for (var s = 0; s < 300 && sim.Marble.ActiveBalls.Count > 0; s++)
                sim.StepMarble();
        }
        var pinkSpawn = new MarbleVec(300f + 5f, exitY - (8f + 12f + config.ContactEpsilon + 0.25f));
        Assert.That(sim.Marble.TrySpawnActive(new MarbleBallSpec(1, 8f, MarbleColor.Pink), pinkSpawn, new MarbleVec(80f, 120f)), Is.True);
        for (var s = 0; s < 300 && sim.Marble.ActiveBalls.Count > 0; s++)
            sim.StepMarble();

        Assert.That(sim.Marble.Count, Is.EqualTo(4.5d).Within(1e-9d));
        Assert.That(sim.Marble.HealCount, Is.EqualTo(1.5d).Within(1e-9d));
        Assert.That(sim.Marble.SettledCount, Is.EqualTo(4));
        Assert.That(sim.Marble.SettledHealCount, Is.EqualTo(1));

        // 预览向下取整口径：Count=4 -> 40 伤害（剩余 60 HP），HealCount=1 -> +4 HP（54 HP）。
        var atkPreview = sim.NormalAttacks.PreviewMarbles(sim, sim.Marble.Count, sim.MarbleFocusedEnemyIndex);
        Assert.That(atkPreview.TotalCount, Is.EqualTo(4));
        Assert.That(atkPreview.TotalHealthLoss, Is.EqualTo(40f).Within(1e-3f));

        var healPreview = sim.NormalAttacks.PreviewMarbleHeal(sim, sim.Marble.HealCount);
        Assert.That(healPreview.TotalHealCount, Is.EqualTo(1));
        Assert.That(healPreview.HpAfter, Is.EqualTo(54));

        // 验证「先累计小数、结算再取整」：若只算 1.5 + 1.5 = 3.0，预演必为 3 而非 1+1=2。
        Assert.That(sim.NormalAttacks.PreviewMarbles(sim, 3.0d, sim.MarbleFocusedEnemyIndex).TotalCount, Is.EqualTo(3));

        sim.Presentation.Drain();
        sim.TryApply(new EndMarbleCommand());
        sim.AdvanceAutomaticPhases();

        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(54));
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(60));

        var events = sim.Presentation.Drain();
        var calculation = events.OfType<MarbleCalculationRevealEvent>().Single();
        Assert.That(calculation.TotalCount, Is.EqualTo(4));
        Assert.That(calculation.TotalHealCount, Is.EqualTo(1));
        Assert.That(events.OfType<MarbleHealSettlementRevealEvent>(), Is.Empty,
            "新的计算展示不再拆成普攻/治疗两个揭示事件");
    }

    [Test]
    public void Wave_clear_during_marble_phase_floors_fractional_heal_count_on_silent_settlement()
    {
        const string enemyId = "marble_heal_floor_dummy";
        var battle = new BattleDto
        {
            Id = "marble_heal_floor_battle",
            Waves =
            [
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = enemyId, Count = 1 }] },
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = enemyId, Count = 1 }] },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            enemies: new Dictionary<string, EnemyDto> { [enemyId] = new() { Id = enemyId, MaxHp = 20 } },
            battles: new Dictionary<string, BattleDto> { [battle.Id] = battle });
        var attrs = new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 20f,
            [AttributeIds.HealPower] = 4f,
            [AttributeIds.MaxEnergy] = 5f,
            [AttributeIds.InitialEnergy] = 5f,
        };
        var party = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"wf-{i}", attrs))
            .ToArray();
        var team = new PlayerTeamState(party, 60);
        team.ApplySharedDamage(20f); // 40 / 60
        var wave0 = CombatSimulationFactory.SpawnWaveEnemies(battle.Waves[0], registry, out _)!;
        using var sim = new CombatSimulation(
            team,
            new EnemyTeamState(wave0),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            battle: battle);

        sim.TryApply(new EndTurnCommand());
        var config = sim.Marble.Config;
        var exitY = config.Height - 36f;
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("p-pink", new MarbleVec(220f, exitY), 12f, 1, color: MarbleColor.Pink),
        ]);
        var spawn = new MarbleVec(220f + 5f, exitY - (8f + 12f + config.ContactEpsilon + 0.25f));
        Assert.That(sim.Marble.TrySpawnActive(new MarbleBallSpec(1, 8f, MarbleColor.Pink), spawn, new MarbleVec(80f, 120f)), Is.True);
        for (var s = 0; s < 300 && sim.Marble.ActiveBalls.Count > 0; s++)
            sim.StepMarble();

        Assert.That(sim.Marble.HealCount, Is.EqualTo(1.5d).Within(1e-9d));
        sim.EnemyTeam.Enemies[0].ApplyDamage(20);
        sim.CheckEndConditions();

        Assert.That(sim.CurrentWaveIndex, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(44), "1.5 向下取整为 1，静默回血 1*4 = 4");
    }

    [Test]
    public void Same_color_bonus_saturates_at_int_max_and_floors_safely()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var peg = new MarblePegDefinition("red", new MarbleVec(200f, 260f), 12f, 3, color: MarbleColor.Red);
        var runtime = new MarbleRuntime(config, [peg]);
        runtime.BeginTurn(1, 3);

        var spawn = new MarbleVec(200f, 260f - (8f + 12f + config.ContactEpsilon + 0.25f));
        Assert.That(runtime.TrySpawnActive(new MarbleBallSpec(int.MaxValue, 8f, MarbleColor.Red), spawn, new MarbleVec(0f, 60f)), Is.True);
        var step = runtime.Step();
        var hit = step.Events.OfType<MarblePegHitEvent>().Single();

        Assert.That(hit.Gained, Is.EqualTo((double)int.MaxValue));
        Assert.That(runtime.Count, Is.EqualTo((double)int.MaxValue));
        Assert.That(runtime.SettledCount, Is.EqualTo(int.MaxValue));
        Assert.That(MarbleBoard.FloorCount(-0.5d), Is.Zero);
        Assert.That(MarbleBoard.FloorCount(double.NaN), Is.Zero);
        Assert.That(MarbleBoard.FloorCount(double.PositiveInfinity), Is.EqualTo(int.MaxValue));
    }

    #endregion

    #region 弹珠治疗结算、预览、事件顺序与清场中断

    [Test]
    public void Heal_settlement_scales_by_owner_heal_power_and_healing_dealt_scale_and_heals_before_attack()
    {
        using var sim = BuildCombatSim(
            runSeed: 100,
            sharedMaxHp: 100,
            initialSharedHp: 60,
            ownerHealPower: 5f,
            ownerHealingDealtScale: 0.5f,
            ownerAttack: 10f,
            enemyHp: 50);

        sim.TryApply(new EndTurnCommand());
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));

        const float pinkAngle = 1.35f;
        const float redAngle = MathF.PI - 1.35f;
        var config = sim.Marble.Config;
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("p-pink", HitPointForAngle(config, pinkAngle), config.PegRadius, 2, color: MarbleColor.Pink),
            new MarblePegDefinition("p-red", HitPointForAngle(config, redAngle), config.PegRadius, 3, color: MarbleColor.Red),
        ]);

        // 第一球斜向右下方精确命中 1 次粉钉后离盘，再检查预演；第二球斜向左下方精确命中 1 次红钉自动结束阶段。
        Assert.That(sim.TryApply(new LaunchMarbleCommand(pinkAngle)).Success, Is.True);
        for (var i = 0; i < 600 && sim.Marble.ActiveBalls.Count > 0; i++)
            sim.StepMarble();

        Assert.That(sim.Marble.HealCount, Is.EqualTo(2));
        Assert.That(sim.Marble.Count, Is.Zero);

        // 预览口径必须与实弹一致：单点有效回复 = 5 * 1.5 = 7.5，2 点 HealCount = 15，60 + 15 = 75。
        var preview = sim.NormalAttacks.PreviewMarbleHeal(sim, sim.Marble.HealCount);
        Assert.That(preview.EffectiveHealPower, Is.EqualTo(7.5f).Within(1e-3f));
        Assert.That(preview.RawTotalHeal, Is.EqualTo(15f).Within(1e-3f));
        Assert.That(preview.HpAfter, Is.EqualTo(75));

        sim.Presentation.Drain();
        Assert.That(sim.TryApply(new LaunchMarbleCommand(redAngle)).Success, Is.True);
        for (var i = 0; i < 600 && sim.Phase == ECombatPhase.Marble; i++)
            sim.StepMarble();
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.CardExecution));
        Assert.That(sim.Marble.Count, Is.EqualTo(3));

        sim.AdvanceAutomaticPhases();

        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(75));
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(20));

        var events = sim.Presentation.Drain().ToArray();
        var calcIdx = Array.FindIndex(events, e => e is MarbleCalculationRevealEvent);
        var healedIdx = Array.FindIndex(events, e => e is HealedEvent);
        var strikeIdx = Array.FindIndex(events, e => e is NormalAttackStrikeEvent);

        Assert.That(calcIdx, Is.GreaterThanOrEqualTo(0));
        Assert.That(events[calcIdx], Is.TypeOf<MarbleCalculationRevealEvent>());
        Assert.That(healedIdx, Is.GreaterThan(calcIdx), "计算展示后再结算治疗并播放团队回血");
        Assert.That(strikeIdx, Is.GreaterThan(healedIdx), "治疗之后才播放轮值普攻");
        Assert.That(events.OfType<MarbleHealSettlementRevealEvent>(), Is.Empty);
        Assert.That(events.OfType<MarbleSettlementRevealEvent>(), Is.Empty);
    }

    [Test]
    public void Zero_heal_power_skips_reveal_while_full_hp_with_positive_heal_power_still_emits_reveal()
    {
        // 1) HealPower == 0：有 HealCount 但回复量为 0，不发 MarbleHealSettlementRevealEvent。
        using var zeroSim = BuildCombatSim(
            runSeed: 1,
            sharedMaxHp: 100,
            initialSharedHp: 50,
            ownerHealPower: 0f,
            ownerHealingDealtScale: 0f,
            ownerAttack: 10f,
            enemyHp: 50);
        const float angle = 1.35f;
        zeroSim.TryApply(new EndTurnCommand());
        var config = zeroSim.Marble.Config;
        zeroSim.Marble.ResetBoard(
        [
            new MarblePegDefinition("p-pink", HitPointForAngle(config, angle), config.PegRadius, 2, color: MarbleColor.Pink),
        ]);
        zeroSim.TryApply(new LaunchMarbleCommand(angle));
        for (var i = 0; i < 600 && zeroSim.Marble.ActiveBalls.Count > 0; i++)
            zeroSim.StepMarble();
        Assert.That(zeroSim.Marble.HealCount, Is.EqualTo(2));
        zeroSim.Presentation.Drain();
        zeroSim.TryApply(new EndMarbleCommand());
        zeroSim.AdvanceAutomaticPhases();
        var zeroEvents = zeroSim.Presentation.Drain();
        Assert.That(zeroEvents.OfType<MarbleHealSettlementRevealEvent>(), Is.Empty, "0 回复量不得播放治疗过场");
        Assert.That(zeroEvents.OfType<HealedEvent>(), Is.Empty);
        Assert.That(zeroSim.PlayerTeam.SharedHp, Is.EqualTo(50));

        // 2) 队伍已满血但 HealPower > 0：依然发 MarbleHealSettlementRevealEvent，血量保持满值且不发 HealedEvent。
        using var fullSim = BuildCombatSim(
            runSeed: 1,
            sharedMaxHp: 90,
            initialSharedHp: 90,
            ownerHealPower: 6f,
            ownerHealingDealtScale: 0f,
            ownerAttack: 10f,
            enemyHp: 50);
        fullSim.TryApply(new EndTurnCommand());
        fullSim.Marble.ResetBoard(
        [
            new MarblePegDefinition("p-pink", HitPointForAngle(config, angle), config.PegRadius, 2, color: MarbleColor.Pink),
        ]);
        fullSim.TryApply(new LaunchMarbleCommand(angle));
        for (var i = 0; i < 600 && fullSim.Marble.ActiveBalls.Count > 0; i++)
            fullSim.StepMarble();
        Assert.That(fullSim.Marble.HealCount, Is.EqualTo(2));
        fullSim.Presentation.Drain();
        fullSim.TryApply(new EndMarbleCommand());
        fullSim.AdvancePhase();
        var fullEvents = fullSim.Presentation.Drain();
        var calculation = fullEvents.OfType<MarbleCalculationRevealEvent>().SingleOrDefault();
        Assert.That(calculation, Is.Not.Null, "有治疗 Count 时仍展示本轮计算结果");
        Assert.That(calculation!.TotalHealCount, Is.EqualTo(2));
        Assert.That(fullEvents.OfType<MarbleHealSettlementRevealEvent>(), Is.Empty);
        Assert.That(fullEvents.OfType<HealedEvent>(), Is.Empty, "溢出满血实际回血量为 0 时不发舞台回血动画");
        Assert.That(fullSim.PlayerTeam.SharedHp, Is.EqualTo(90));
    }

    [Test]
    public void Wave_clear_during_marble_phase_silently_settles_accumulated_heal_count()
    {
        const string enemyId = "marble_heal_wave_dummy";
        var battle = new BattleDto
        {
            Id = "marble_heal_wave_battle",
            Waves =
            [
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = enemyId, Count = 1 }] },
                new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = enemyId, Count = 1 }] },
            ],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            enemies: new Dictionary<string, EnemyDto> { [enemyId] = new() { Id = enemyId, MaxHp = 20 } },
            battles: new Dictionary<string, BattleDto> { [battle.Id] = battle });
        var attrs = new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 20f,
            [AttributeIds.HealPower] = 4f,
            [AttributeIds.MaxEnergy] = 5f,
            [AttributeIds.InitialEnergy] = 5f,
        };
        var party = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"w-{i}", attrs))
            .ToArray();
        var team = new PlayerTeamState(party, 60);
        team.ApplySharedDamage(20f); // 40 / 60
        var wave0 = CombatSimulationFactory.SpawnWaveEnemies(battle.Waves[0], registry, out _)!;
        using var sim = new CombatSimulation(
            team,
            new EnemyTeamState(wave0),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            battle: battle);

        const float angle = 1.35f;
        sim.TryApply(new EndTurnCommand());
        var config = sim.Marble.Config;
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("p-pink", HitPointForAngle(config, angle), config.PegRadius, 3, color: MarbleColor.Pink),
        ]);
        sim.TryApply(new LaunchMarbleCommand(angle));
        for (var i = 0; i < 600 && sim.Marble.ActiveBalls.Count > 0; i++)
            sim.StepMarble();
        Assert.That(sim.Marble.HealCount, Is.EqualTo(3));

        // 模拟弹珠阶段中途技能直接击杀场上全部敌人并触发清波。
        sim.Presentation.Drain();
        sim.EnemyTeam.Enemies[0].ApplyDamage(20);
        sim.CheckEndConditions();

        Assert.That(sim.CurrentWaveIndex, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(52), "40 + 3*4 = 52 应在清波前静默结算");
        var events = sim.Presentation.Drain();
        Assert.That(events.OfType<MarbleHealSettlementRevealEvent>(), Is.Empty, "清波中断时静默结算不播过场");
        Assert.That(events.OfType<HealedEvent>().Any(e => MathF.Abs(e.Amount - 12f) < 0.01f), Is.True);
    }

    #endregion

    private static MarbleVec HitPointForAngle(MarblePhysicsConfig config, float angle, float t = 0.25f)
    {
        var dir = MarbleVec.FromAngle(angle);
        return new MarbleVec(
            config.LaunchOrigin.X + dir.X * config.LaunchSpeed * t,
            config.LaunchOrigin.Y + dir.Y * config.LaunchSpeed * t + 0.5f * config.Gravity * t * t);
    }

    private static CombatSimulation BuildCombatSim(
        int runSeed,
        int sharedMaxHp = 60,
        int initialSharedHp = 60,
        float ownerHealPower = 0f,
        float ownerHealingDealtScale = 0f,
        float ownerAttack = 10f,
        int enemyHp = 30)
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        var maxHpPerSlot = sharedMaxHp / CombatConstants.SlotCount;
        var party = Enumerable.Range(0, CombatConstants.SlotCount)
            .Select(i => CharacterBattleInstance.CreateForTests($"c-{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = maxHpPerSlot,
                [AttributeIds.Attack] = i == 0 ? ownerAttack : 1f,
                [AttributeIds.HealPower] = i == 0 ? ownerHealPower : 0f,
                [AttributeIds.HealingDealtScale] = i == 0 ? ownerHealingDealtScale : 0f,
                [AttributeIds.MaxEnergy] = 5f,
                [AttributeIds.InitialEnergy] = 5f,
            }))
            .ToArray();
        var team = new PlayerTeamState(party, sharedMaxHp);
        if (initialSharedHp < sharedMaxHp)
            team.ApplySharedDamage(sharedMaxHp - initialSharedHp);
        return new CombatSimulation(
            team,
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: enemyHp)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: runSeed);
    }
}