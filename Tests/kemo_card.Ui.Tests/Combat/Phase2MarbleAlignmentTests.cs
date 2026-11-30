using KemoCard.Frame.Condition;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// Phase 2 弹珠物理引擎加固、§12.5 撞钉合并与弹珠普攻结算对齐回归测试（T4–T6）。
/// </summary>
[TestFixture]
public sealed class Phase2MarbleAlignmentTests
{
    private const float Epsilon = 1e-3f;

    [OneTimeSetUp]
    public void RegisterCombatConditions()
    {
        ConditionDomains.Combat.Clear();
        BuiltinCombatConditions.RegisterAll(ConditionDomains.Combat);
    }

    #region T4：物理边界、迟滞校验、零皮肤离墙、擦边扫掠与困球窗口

    [Test]
    public void Config_requires_detach_margin_strictly_greater_than_contact_epsilon()
    {
        Assert.That(MarblePhysicsConfig.Default.DetachMargin,
            Is.GreaterThan(MarblePhysicsConfig.Default.ContactEpsilon),
            "默认配置必须保持脱离容差严格大于接触容差以形成防抖迟滞带");

        Assert.Throws<ArgumentException>(() =>
            (MarblePhysicsConfig.Default with { ContactEpsilon = 0.5f, DetachMargin = 0.5f }).Validate(),
            "DetachMargin == ContactEpsilon 缺少迟滞带，必须被校验拒绝");

        Assert.Throws<ArgumentException>(() =>
            (MarblePhysicsConfig.Default with { ContactEpsilon = 0.5f, DetachMargin = 0.25f }).Validate(),
            "DetachMargin < ContactEpsilon 必须被校验拒绝");
    }

    [Test]
    public void Ball_touching_wall_moving_away_has_no_spurious_zero_time_collision_even_with_zero_skin()
    {
        var config = MarblePhysicsConfig.Default with
        {
            Gravity = 0f,
            ContactSkin = 0f,
            WallRestitution = 1f,
        };
        var runtime = new MarbleRuntime(config, Array.Empty<MarblePegDefinition>());
        var spec = new MarbleBallSpec(1, 8f);

        // 球恰好贴靠左墙，但初速度向右离墙。
        Assert.That(runtime.TrySpawnActive(spec, new MarbleVec(8f, 200f), new MarbleVec(120f, 0f)), Is.True);

        runtime.Step();

        var ball = runtime.ActiveBalls.Single();
        Assert.That(ball.Velocity.X, Is.EqualTo(120f).Within(Epsilon), "离墙运动不应触发虚假 0 时刻墙面反弹");
        Assert.That(ball.Position.X, Is.EqualTo(8f + 120f * MarblePhysicsConfig.FixedDelta).Within(Epsilon),
            "即使 ContactSkin == 0，离墙球也必须正常前进，不能消耗碰撞配额原地卡住");
    }

    [Test]
    public void Fast_ball_grazing_within_contact_epsilon_scores_once_via_swept_contact()
    {
        var config = MarblePhysicsConfig.Default with
        {
            Gravity = 0f,
            LaunchSpeed = 1200f,
            MaxSpeed = 1400f,
            ContactEpsilon = 0.5f,
            DetachMargin = 1.5f,
        };
        var peg = new MarblePegDefinition("graze", new MarbleVec(180f, 260f), 10f, 3);
        var runtime = new MarbleRuntime(config, [peg]);
        var spec = new MarbleBallSpec(2, 8f);

        // 沿 Y = 260 - (8 + 10 + 0.3) = 241.7 水平高速飞过钉顶上方，单步水平位移 20px > 擦边弦长，
        // 若只查步末点容易跳过，必须由扫掠线段距离捕获并只计分一次。
        var y = 260f - (spec.Radius + peg.Radius + 0.3f);
        Assert.That(runtime.TrySpawnActive(spec, new MarbleVec(170f, y), new MarbleVec(1200f, 0f)), Is.True);

        var step = runtime.Step();
        var hits = step.Events.OfType<MarblePegHitEvent>().ToList();
        Assert.That(hits, Has.Count.EqualTo(1), "高速擦边 ContactEpsilon 区间必须稳定计一次分");
        Assert.That(hits[0].Gained, Is.EqualTo(6));
        Assert.That(runtime.Count, Is.EqualTo(6));
    }

    [Test]
    public void Motion_window_distinguishes_oscillating_ball_from_truly_still_ball()
    {
        var window = new MarbleMotionWindow(6);
        // 往返摆动：首末端点完全重合，但最大偏离远大于容差，不能误判为原地困球。
        window.Push(new MarbleVec(100f, 100f), 0f);
        window.Push(new MarbleVec(120f, 100f), 20f);
        window.Push(new MarbleVec(100f, 100f), 20f);

        Assert.That(window.IsNearlyStill(3, displacementTolerance: 2f, pathTolerance: 100f), Is.False,
            "首末端点重合但窗口内最大偏离超过容差时，不得误判为静止困球");
    }

    #endregion

    #region T5：§12.5 撞钉膨胀、附加效果、连锁合并与球位合法化

    [Test]
    public void Initial_overlapping_pegs_are_rejected_at_board_construction()
    {
        var pegs = new[]
        {
            new MarblePegDefinition("a", new MarbleVec(150f, 250f), 12f, 1),
            new MarblePegDefinition("b", new MarbleVec(170f, 250f), 12f, 1), // 距 20 < 24
        };

        Assert.Throws<ArgumentException>(() => _ = new MarbleBoard(MarblePhysicsConfig.Default, pegs));
    }

    [Test]
    public void Tangent_pegs_do_not_merge_while_strictly_overlapping_pegs_chain_merge_with_area_weighted_geometry()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f, MaxPegRadius = 60f };
        // p1 与 p2 相切（距 20 == 10 + 10）不合并；p3 放在更右侧，当 p1 膨胀覆盖 p2 后新半径再覆盖 p3 形成三钉连锁合并。
        var p1 = new MarblePegDefinition("p1", new MarbleVec(150f, 260f), 10f, 2,
            new MarblePegEffect("eff.p1", RemainingTriggers: 2));
        var p2 = new MarblePegDefinition("p2", new MarbleVec(170f, 260f), 10f, 5,
            new MarblePegEffect("eff.p2", RemainingTriggers: 3));
        var p3 = new MarblePegDefinition("p3", new MarbleVec(196f, 260f), 10f, 4,
            new MarblePegEffect("eff.p3", RemainingTriggers: 1));
        var board = new MarbleBoard(config, [p1, p2, p3]);
        Assert.That(board.Pegs, Has.Count.EqualTo(3), "相切撞钉不得合并");

        var events = new List<MarbleEvent>();
        // 构造合法的非重叠初始盘面：p1(150,r=10) 与 p2(170,r=10) 恰好相切不合并；p3(191,r=10) 与 p2 间隔 1px。
        // 当 p1 膨胀 +18 -> r=28 时，与 p2 合并得新钉 r=sqrt(28²+10²)≈29.73、中心 X≈152.26，
        // 距 p3(191) 为 38.74 < 29.73 + 10 = 39.73，于是连锁合并 p3 收敛为单枚新钉！
        var chainBoard = new MarbleBoard(config, [
            p1,
            p2,
            new MarblePegDefinition("p3", new MarbleVec(191f, 260f), 10f, 4, new MarblePegEffect("eff.p3")),
        ]);
        var chainEvents = new List<MarbleEvent>();
        Assert.That(chainBoard.TryExpandPeg("p1", 18f, chainEvents), Is.True);

        Assert.That(chainBoard.Pegs, Has.Count.EqualTo(1), "三钉连锁重叠必须一次迭代收敛为单枚新钉");
        var merged = chainBoard.Pegs[0];
        Assert.That(merged.Points, Is.EqualTo(2 + 5 + 4), "合并点数必须为所有被合并钉点数之和");
        var expectedRadius = MathF.Sqrt(28f * 28f + 10f * 10f + 10f * 10f);
        Assert.That(merged.Radius, Is.EqualTo(expectedRadius).Within(0.05f), "合并半径按 sqrt(Σr²) 面积守恒");
        Assert.That(merged.AttachedEffect?.EffectId, Is.EqualTo("eff.p1"),
            "主钉优先级（半径最大）必须保留 p1 的唯一附加效果");
        Assert.That(chainEvents.OfType<MarblePegMergedEvent>().Count(), Is.GreaterThanOrEqualTo(2),
            "三钉应通过两次迭代连锁合并完成");
    }

    [Test]
    public void Merge_retains_secondary_effect_by_priority_when_primary_has_none_and_clamps_to_walls()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f, MaxPegRadius = 40f };
        // 主钉贴近左墙且无附加效果；另两枚同半径钉按点数高者胜出保留效果。
        var primary = new MarblePegDefinition("big", new MarbleVec(20f, 260f), 16f, 1, effect: null);
        var low = new MarblePegDefinition("low", new MarbleVec(46f, 260f), 10f, 2, new MarblePegEffect("eff.low"));
        var high = new MarblePegDefinition("high", new MarbleVec(46f, 286f), 10f, 7, new MarblePegEffect("eff.high"));
        var board = new MarbleBoard(config, [primary, low, high]);

        Assert.That(board.TryExpandPeg("big", 14f), Is.True);
        var merged = board.Pegs.Single();
        Assert.That(merged.AttachedEffect?.EffectId, Is.EqualTo("eff.high"),
            "主钉无效果时必须按半径 → 点数 → 序号优先级从其余被合并钉选留 1 份");
        Assert.That(merged.Position.X - merged.Radius, Is.GreaterThanOrEqualTo(-Epsilon),
            "靠墙合并后的新钉不得越出左壁");
    }

    [Test]
    public void Merge_depenetrates_enclosed_ball_and_registers_contact_without_scoring()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f, MaxPegRadius = 50f };
        var p1 = new MarblePegDefinition("p1", new MarbleVec(140f, 260f), 10f, 2);
        var p2 = new MarblePegDefinition("p2", new MarbleVec(172f, 260f), 10f, 3);
        var board = new MarbleBoard(config, [p1, p2]);
        var ballSpec = new MarbleBallSpec(1, 8f);

        // 球刚好位于两钉之间的空隙中，随后 p1 膨胀并与 p2 合并，新钉包住球。
        Assert.That(board.TrySpawnActive(ballSpec, new MarbleVec(156f, 260f), MarbleVec.Zero), Is.True);
        Assert.That(board.TryExpandPeg("p1", 15f), Is.True);

        var merged = board.Pegs.Single();
        var ball = board.ActiveBalls.Single();
        Assert.That(MarbleVec.Distance(ball.Position, merged.Position),
            Is.GreaterThanOrEqualTo(ball.Radius + merged.Radius - Epsilon),
            "合并后被包住的球必须沿自由空间推出新钉之外");
        Assert.That(ball.ContactedPegIds, Does.Contain(merged.Id),
            "推出后必须把新钉记入 ContactedPegIds");
        Assert.That(board.Count, Is.Zero, "合并推出不得计分");

        var nextStep = board.Step();
        Assert.That(nextStep.Events.OfType<MarblePegHitEvent>(), Is.Empty,
            "未脱离新钉前紧接着的物理步不得对新钉重复计分");
    }

    [Test]
    public void Split_ball_with_ignore_peg_id_does_not_immediately_rescore_source_peg()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f };
        var peg = new MarblePegDefinition("split_src", new MarbleVec(180f, 260f), 12f, 4);
        var runtime = new MarbleRuntime(config, [peg]);
        var spec = new MarbleBallSpec(1, 8f);

        // 生成在源钉外侧擦边带内，传入 ignorePegId = "split_src"。
        var spawnPos = new MarbleVec(180f, 260f - (12f + 8f + 0.2f));
        Assert.That(runtime.TrySpawnActive(spec, spawnPos, new MarbleVec(0f, -60f), ignorePegId: "split_src"), Is.True);

        var step = runtime.Step();
        Assert.That(step.Events.OfType<MarblePegHitEvent>(), Is.Empty,
            "分裂源钉登记进 ignorePegId 后，第 0 帧不得原地重复计分");
        Assert.That(runtime.Count, Is.Zero);
    }

    [Test]
    public void Simultaneous_hit_effect_scores_before_expanding_peg_and_merging()
    {
        var config = MarblePhysicsConfig.Default with { Gravity = 0f, MaxPegRadius = 50f };
        var expanding = new MarblePegDefinition("exp", new MarbleVec(180f, 260f), 10f, 3,
            new MarblePegEffect("eff.expand", RemainingTriggers: 1, ExpandRadiusOnHit: 12f, BonusPointsOnHit: 5));
        var neighbor = new MarblePegDefinition("nbr", new MarbleVec(206f, 260f), 10f, 2);
        var runtime = new MarbleRuntime(config, [expanding, neighbor]);
        var spec = new MarbleBallSpec(2, 8f);

        // 球一帧内直撞 exp 钉。
        var spawn = new MarbleVec(180f, 260f - (10f + 8f + config.ContactEpsilon + 0.5f));
        Assert.That(runtime.TrySpawnActive(spec, spawn, new MarbleVec(0f, 120f)), Is.True);

        var step = runtime.Step();
        var hit = step.Events.OfType<MarblePegHitEvent>().Single();
        Assert.That(hit.Gained, Is.EqualTo(2 * 3), "命中计分必须发生在撞钉附加效果改点数与合并之前");
        Assert.That(runtime.Pegs, Has.Count.EqualTo(1), "命中后的膨胀效果应触发与相邻钉合并");
        Assert.That(runtime.Pegs[0].Points, Is.EqualTo((3 + 5) + 2), "合并后的新钉包含命中加点与邻钉点数之和");
        Assert.That(step.Events.OfType<MarblePegMergedEvent>().Count(), Is.EqualTo(1));
    }

    #endregion

    #region T6：弹珠普攻预览与实弹一致性 & 极端负攻防 / 追打快照

    [Test]
    public void Follow_up_preview_matches_actual_settlement_when_base_attack_kills_marked_enemy()
    {
        // 模拟嘉极 P2：存在带标记标签的敌人时才激活追打；基础普攻将带标记敌人 0 击杀后，
        // 追打目标为存活的敌人 1；预览与实弹必须按统一快照结算完全一致。
        var buffs = new Dictionary<string, BuffDto>(StringComparer.Ordinal)
        {
            ["test.kagi_mark"] = new()
            {
                Id = "test.kagi_mark",
                DisplayNameId = "test.kagi_mark",
                Tags = ["mark.kagi"],
                DurationType = EBuffDurationType.Permanent,
            },
            ["test.kagi_followup"] = new()
            {
                Id = "test.kagi_followup",
                DisplayNameId = "test.kagi_followup",
                Tags = [BuiltinBuffTags.TraitFollowUp],
                DurationType = EBuffDurationType.Permanent,
                Conditions =
                [
                    new ConditionRefDto
                    {
                        Kind = BuiltinCombatConditions.EnemyHasBuffTag,
                        Params = new Dictionary<string, object>(StringComparer.Ordinal) { ["tag"] = "mark.kagi" },
                    },
                ],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(buffs: buffs);

        var owner = CharacterBattleInstance.CreateForTests("owner", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.PhysicalAttack] = 10f,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        });
        var kagi = CharacterBattleInstance.CreateForTests("kagi", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.PhysicalAttack] = 20f,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        });
        var e0 = new EnemyUnit("e0", "slime", new Dictionary<string, float>(StringComparer.Ordinal) { [AttributeIds.MaxHealth] = 15f });
        var e1 = new EnemyUnit("e1", "slime", new Dictionary<string, float>(StringComparer.Ordinal) { [AttributeIds.MaxHealth] = 100f });
        using var sim = new CombatSimulation(
            new PlayerTeamState([owner, kagi], sharedMaxHp: 200),
            new EnemyTeamState([e0, e1]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Marble,
            runSeed: 7);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Enemy, 0), "test.kagi_mark");
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 1), "test.kagi_followup",
            new Dictionary<string, object>(StringComparer.Ordinal) { ["percent"] = "50.5" });

        // Count = 4：敌人 0 吃 2 点死亡（20 >= 15），敌人 1 吃剩余 2 点（基础 20 + 嘉极 50.5% 追打 = 20.2）。
        var preview = sim.NormalAttacks.PreviewMarbles(sim, 4, markedEnemyIndex: 0);
        var expectedFollowUp = preview.Allocations.Single(a => a.EnemyIndex == 1).FollowUpDamage;
        Assert.That(expectedFollowUp, Is.EqualTo(20.2f).Within(Epsilon),
            "InvariantCulture 解析 50.5% 追打且预演应包含对 1 号敌人的追打伤害");

        sim.NormalAttacks.SettleMarbles(sim, 4, markedEnemyIndex: 0);
        var actual = sim.NormalAttacks.LastMarbleSettlement!;

        Assert.That(actual.TotalHealthLoss, Is.EqualTo(preview.TotalHealthLoss).Within(Epsilon),
            "基础普攻击杀标记敌人后，实弹总损血必须与预览完全一致");
        Assert.That(actual.TotalFollowUpDamage, Is.EqualTo(preview.TotalFollowUpDamage).Within(Epsilon),
            "实弹追打伤害必须与预览完全一致");
        Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact,
            Is.EqualTo(preview.Allocations.Single(a => a.EnemyIndex == 1).RemainingHealth).Within(Epsilon));
    }

    [Test]
    public void Negative_attack_and_negative_defense_finds_kill_at_count_one_without_binary_search_failure()
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        var owner = CharacterBattleInstance.CreateForTests("owner", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.PhysicalAttack] = -5f,
            [AttributeIds.MagicAttack] = -10f,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        });
        var enemy = new EnemyUnit("e0", "slime", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 10f,
        });
        enemy.Asc.SetBaseValue(AttributeIds.PhysicalDefense, -20f);

        using var sim = new CombatSimulation(
            new PlayerTeamState([owner], sharedMaxHp: 100),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Marble,
            runSeed: 1);

        // Count = 1 时伤害 = 1 * (-5) - (-20) = 15 >= 10（可击杀）；Count = 5 时伤害 = -25 - (-20) = 0（不可击杀）。
        var preview = sim.NormalAttacks.PreviewMarbles(sim, 5, markedEnemyIndex: 0);
        Assert.That(preview.Allocations.Single().AssignedCount, Is.EqualTo(1),
            "负攻配负防时伤害随 Count 递减，应正确识别 Count = 1 即足够击杀");
        Assert.That(sim.NormalAttacks.CanClearWithMarbles(sim, 5, markedEnemyIndex: 0), Is.True);
    }

    #endregion
}