using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class MorpheusContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Definition_is_enabled_and_cards_are_pure_defense_with_expected_types_and_stats()
    {
        var store = BaseGameContent.Load();
        var ch = store.Characters["morpheus"];
        Assert.That(ch.Disabled, Is.False);
        Assert.That(ch.Element, Is.EqualTo(EElement.Blue));
        Assert.That(ch.Role, Is.EqualTo(ERole.Defense));

        var veil = store.Cards["morpheus_dream_veil"];
        Assert.That((veil.Cost, veil.CardType, veil.TargetSide, veil.TargetScope),
            Is.EqualTo((1, ECardType.Support, ETargetSide.Self, ETargetScope.Self)));

        var spindle = store.Cards["morpheus_sleep_spindle"];
        Assert.That((spindle.Cost, spindle.CardType, spindle.TargetSide, spindle.TargetScope),
            Is.EqualTo((2, ECardType.Support, ETargetSide.Ally, ETargetScope.Team)));

        var shell = store.Cards["morpheus_illusion_shell"];
        Assert.That((shell.Cost, shell.CardType, shell.TargetSide, shell.TargetScope),
            Is.EqualTo((2, ECardType.Guard, ETargetSide.Self, ETargetScope.Self)));

        var ward = store.Cards["morpheus_nightmare_ward"];
        Assert.That((ward.Cost, ward.CardType, ward.TargetSide, ward.TargetScope),
            Is.EqualTo((3, ECardType.Guard, ETargetSide.Self, ETargetScope.Self)));

        var totalHp = ch.Cards.Sum(id => store.Cards[id].Stats?.Attributes.GetValueOrDefault("MaxHealth") ?? 0f);
        var totalDef = ch.Cards.Sum(id => store.Cards[id].Stats?.Attributes.GetValueOrDefault("Defense") ?? 0f);
        var totalOther = ch.Cards.Sum(id => (store.Cards[id].Stats?.Attributes.GetValueOrDefault("Attack") ?? 0f) +
                                            (store.Cards[id].Stats?.Attributes.GetValueOrDefault("HealPower") ?? 0f));
        Assert.That(totalHp, Is.EqualTo(110f));
        Assert.That(totalDef, Is.EqualTo(5f));
        Assert.That(totalOther, Is.Zero);
    }

    [Test]
    public void Active_grants_20_team_shield_mirrors_one_card_and_weakens_all_enemies()
    {
        using var sim = Build(["morpheus_nightmare_ward"], enemyCount: 2);
        Cast(sim);

        Assert.That(sim.PlayerTeam.Characters.All(c => Math.Abs(Shield(c) - 20f) < 0.01f), Is.True);
        foreach (var enemy in sim.EnemyTeam.Enemies)
            Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(12f), "基础 20 - 8 = 12");

        var slot = sim.PlayerTeam.Characters[0].HandSlots[0];
        var cardDef = BaseGameContent.Load().Cards["morpheus_nightmare_ward"];
        Assert.That(sim.HasMirror(slot.RuntimeInstanceId!), Is.True);
        Assert.That(CardCostCalculator.Compute(sim, 0, slot, cardDef), Is.EqualTo(-3));

        // 不可叠加：再次授予不改变 -3 费
        sim.TryGrantMirror(slot.RuntimeInstanceId!);
        Assert.That(CardCostCalculator.Compute(sim, 0, slot, cardDef), Is.EqualTo(-3));

        // 0 能量也能打出 [镜面] 3 费牌，并返还 +3 可用能量
        var c0 = sim.PlayerTeam.Characters[0];
        c0.TryConsumeAvailableEnergy(c0.AvailableEnergy);
        Assert.That(c0.AvailableEnergy, Is.Zero);
        Mark(sim, 0);
        Assert.That(c0.AvailableEnergy, Is.EqualTo(3));
        Assert.That(sim.HasMirror(slot.RuntimeInstanceId!), Is.False);
    }

    [Test]
    public void C_skill_deals_blue_def_damage_and_grants_floored_half_c_count_team_shield_capped_at_12()
    {
        using (var simOdd = Build())
        {
            simOdd.BeginMarblePhase();
            simOdd.Marble.AddCCount(5);
            Assert.That(simOdd.TryApply(new EndMarbleCommand()).Success, Is.True);
            simOdd.AdvancePhase();

            // 10% * 20 * 5 = 10
            Assert.That(simOdd.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(10000 - 10).Within(0.01));
            Assert.That(simOdd.PlayerTeam.Characters.All(c => Math.Abs(Shield(c) - 2f) < 0.01f), Is.True, "floor(0.5 * 5) = 2");
        }

        using (var simCap = Build())
        {
            simCap.BeginMarblePhase();
            simCap.Marble.AddCCount(30);
            Assert.That(simCap.TryApply(new EndMarbleCommand()).Success, Is.True);
            simCap.AdvancePhase();

            Assert.That(simCap.PlayerTeam.Characters.All(c => Math.Abs(Shield(c) - 12f) < 0.01f), Is.True, "上限 12");
        }
    }

    [Test]
    public void Four_cards_handle_draw_def_buff_and_blessing_thresholds()
    {
        using var sim = Build(
            ["morpheus_dream_veil", "morpheus_sleep_spindle", "morpheus_illusion_shell", "morpheus_nightmare_ward"],
            extraDraw: ["morpheus_dream_veil", "morpheus_dream_veil", "morpheus_dream_veil", "morpheus_dream_veil"]);

        var c0 = sim.PlayerTeam.Characters[0];
        // 入梦：抽 2 张 + 随机 1 张手牌本回合 +1 费
        var beforeHand = c0.HandSlots.Count(s => !s.IsEmpty);
        Mark(sim, 0);
        Assert.That(c0.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(beforeHand - 1 + 2));
        Assert.That(c0.HandSlots.Any(s => !s.IsEmpty && sim.GetTempCardCostDelta(s.RuntimeInstanceId!) == 1), Is.True);

        // 沉眠钟摆：己方全体 4 回合 +4 防御
        Mark(sim, 1);
        Assert.That(sim.PlayerTeam.Characters.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Defense) - 24f) < 0.01f), Is.True);
        Assert.That(c0.Buffs.Find("morpheus_spindle_def")?.RemainingTurns, Is.EqualTo(4));

        // 象牙门（2 费）：全队 12 盾 + 抽 1
        var shieldBefore = Shield(c0);
        Mark(sim, 2);
        Assert.That(sim.PlayerTeam.Characters.All(c => Math.Abs(Shield(c) - (shieldBefore + 12f)) < 0.01f), Is.True);

        // 抬到 3 费触发 [祝福]3：护盾翻倍为 24
        using var simBless = Build(["morpheus_illusion_shell", "morpheus_nightmare_ward"]);
        var shellSlot = simBless.PlayerTeam.Characters[0].HandSlots[0];
        simBless.AddTempCardModifier(shellSlot.RuntimeInstanceId!, new CombatSimulation.TempCardModifier(CostDelta: 1));
        Mark(simBless, 0);
        Assert.That(simBless.PlayerTeam.Characters.All(c => Math.Abs(Shield(c) - 24f) < 0.01f), Is.True);

        // 角之门的守望（3 费）：自身 24 盾 + 1 回合 +8 防 +1 嘲讽；抬到 4 费触发 [祝福]4 全队进度 +2
        var wardSlot = simBless.PlayerTeam.Characters[0].HandSlots[1];
        simBless.AddTempCardModifier(wardSlot.RuntimeInstanceId!, new CombatSimulation.TempCardModifier(CostDelta: 1));
        Mark(simBless, 1);
        var bc0 = simBless.PlayerTeam.Characters[0];
        Assert.That(Shield(bc0), Is.EqualTo(48f));
        Assert.That(bc0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(28f));
        Assert.That(bc0.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(1f));
        Assert.That(simBless.PlayerTeam.Characters.All(c => c.SkillCounter == 2), Is.True);
    }

    [Test]
    public void Passives_p1_p3_p2_and_p4_cover_shield_break_mirror_play_and_aura()
    {
        using var sim = Build(["morpheus_nightmare_ward", "morpheus_dream_veil"]);
        ApplyPassive(sim, 1);
        ApplyPassive(sim, 2);
        ApplyPassive(sim, 3);
        ApplyPassive(sim, 4);

        var c0 = sim.PlayerTeam.Characters[0]; // Blue Fantasy|God
        var ally1 = sim.PlayerTeam.Characters[1]; // Blue Human
        var ally2 = sim.PlayerTeam.Characters[2]; // Red Fantasy
        var ally3 = sim.PlayerTeam.Characters[3]; // Green Animal

        // p4 常驻蓝/幻想/神 +6 防御，不再提供 -25% 减伤
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(26f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(26f));
        Assert.That(ally2.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(26f));
        Assert.That(ally3.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(20f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.Zero);

        // p3 波次开始：自身 +2，蓝 +1，幻想 +1，神 +0
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 1, 1, 0 }));

        // p2：每回合首次任意友方主动技后，使随机 3 费+ 手牌获 [镜面]，敌全体 2 回合 -6 防御
        // 直接触发友方主动技钩子（避免同时触发墨菲斯自身主动技给 1 费牌挂镜面）
        sim.Buffs.FireAnyAllyActiveSkillCast(sim, 1);
        var mirroredSlot = c0.HandSlots[0];
        Assert.That(sim.HasMirror(mirroredSlot.RuntimeInstanceId!), Is.True);
        Assert.That(sim.HasMirror(c0.HandSlots[1].RuntimeInstanceId!), Is.False);
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(-6f));

        // 打出普通 1 费手牌：不触发 p4 群盾
        var shieldBeforePlay = Shield(ally3);
        Mark(sim, 1);
        Assert.That(Shield(ally3), Is.EqualTo(shieldBeforePlay));

        // 打出 [镜面] 手牌：触发 p4 全队 +12 护盾
        Mark(sim, 0);
        Assert.That(Shield(ally3), Is.EqualTo(shieldBeforePlay + 12f));

        // p1：任意友方护盾被击破时，该角色技能进度 +2（每回合限 1 次）
        var ally1Before = ally1.SkillCounter;
        var breakAmt = (int)MathF.Ceiling(Shield(ally1));
        DamagePipeline.Settle(sim, new(ECombatSide.Enemy, 0), Player(1), breakAmt);
        Assert.That(Shield(ally1), Is.Zero);
        Assert.That(ally1.SkillCounter, Is.EqualTo(ally1Before + 2));

        // 同回合内再次碎盾不再触发
        var ally2Before = ally2.SkillCounter;
        var breakAmt2 = (int)MathF.Ceiling(Shield(ally2));
        DamagePipeline.Settle(sim, new(ECombatSide.Enemy, 0), Player(2), breakAmt2);
        Assert.That(ally2.SkillCounter, Is.EqualTo(ally2Before));
    }

    [Test]
    public void Discarding_mirrored_card_clears_mirror_state()
    {
        using var sim = Build(["morpheus_nightmare_ward"]);
        var c0 = sim.PlayerTeam.Characters[0];
        var slot = c0.HandSlots[0];
        Assert.That(sim.TryGrantMirror(slot.RuntimeInstanceId!), Is.True);
        Assert.That(sim.HasMirror(slot.RuntimeInstanceId!), Is.True);

        c0.DiscardRandomCards(1, sim.DiscardRng, sim);
        Assert.That(sim.HasMirror(slot.RuntimeInstanceId!), Is.False);
    }

    [Test]
    public void ModifyCardCost_grant_mirror_and_min_cost_apply_consistently_across_hand_scopes()
    {
        var registry = CombatTestHelper.CreateFullRegistry(
            cards: new Dictionary<string, CardDto>
            {
                ["c.cost2"] = new() { Id = "c.cost2", CostType = ECostType.Energy, Cost = 2 },
                ["c.zero"] = new() { Id = "c.zero", CostType = ECostType.Energy, Cost = 0 },
                ["c.x"] = new() { Id = "c.x", CostType = ECostType.X, Cost = 0 },
            },
            effects: new Dictionary<string, EffectDto>
            {
                ["eff.mirror_char"] = new()
                {
                    Id = "eff.mirror_char",
                    Kind = EEffectKind.ModifyCardCost,
                    Params = new Dictionary<string, object>
                    {
                        ["scope"] = "handcharacter",
                        ["grantMirror"] = true,
                        ["minCost"] = 1,
                    },
                },
                ["eff.mirror_all"] = new()
                {
                    Id = "eff.mirror_all",
                    Kind = EEffectKind.ModifyCardCost,
                    Params = new Dictionary<string, object>
                    {
                        ["scope"] = "handall",
                        ["grantMirror"] = true,
                    },
                },
            });

        var attrs = new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 200,
            [AttributeIds.MaxEnergy] = 10,
            [AttributeIds.InitialEnergy] = 10,
        };
        var c0 = CharacterBattleInstance.CreateForTests("c0", attrs, drawPile:
        [
            new CardRuntimeEntry("c.x", "rx"),
            new CardRuntimeEntry("c.zero", "rz"),
            new CardRuntimeEntry("c.cost2", "r2"),
        ]);
        var c1 = CharacterBattleInstance.CreateForTests("c1", attrs, drawPile:
        [
            new CardRuntimeEntry("c.cost2", "a2"),
        ]);
        c0.DrawCards(3);
        c1.DrawCards(1);

        using var sim = new CombatSimulation(
            new PlayerTeamState([c0, c1], 400),
            new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: 1000)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261229);

        // handcharacter + grantMirror + minCost=1（不传 delta）：仅目标角色 >=1 费的能量卡获 [镜面]，且不附加 -1 临时减费
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.mirror_char" }, sim, Player(0), [Player(0)]);
        Assert.That(sim.HasMirror("r2"), Is.True);
        Assert.That(sim.HasMirror("rz"), Is.False);
        Assert.That(sim.HasMirror("rx"), Is.False);
        Assert.That(sim.HasMirror("a2"), Is.False);
        Assert.That(sim.GetTempCardCostDelta("r2"), Is.Zero);
        Assert.That(sim.GetTempCardCostDelta("rz"), Is.Zero);
        Assert.That(sim.GetTempCardCostDelta("rx"), Is.Zero);
        Assert.That(sim.GetTempCardCostDelta("a2"), Is.Zero);

        // handall + grantMirror（不传 minCost / delta）：所有能量卡获 [镜面]，非能量卡 c.x 仍跳过，不附加 -1
        sim.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = "eff.mirror_all" }, sim, Player(0), [Player(0)]);
        Assert.That(sim.HasMirror("r2"), Is.True);
        Assert.That(sim.HasMirror("rz"), Is.True);
        Assert.That(sim.HasMirror("rx"), Is.False);
        Assert.That(sim.HasMirror("a2"), Is.True);
        Assert.That(sim.GetTempCardCostDelta("r2"), Is.Zero);
        Assert.That(sim.GetTempCardCostDelta("rz"), Is.Zero);
        Assert.That(sim.GetTempCardCostDelta("rx"), Is.Zero);
        Assert.That(sim.GetTempCardCostDelta("a2"), Is.Zero);

        // 弃置带有 [镜面] 的手牌时清除镜面状态
        c1.DiscardRandomCards(1, sim.DiscardRng, sim);
        Assert.That(sim.HasMirror("a2"), Is.False);
    }

    private static CombatSimulation Build(string[]? cards = null, string[]? extraDraw = null, int enemyCount = 1)
    {
        var def = BaseGameContent.Load().Characters["morpheus"];
        var identities = new[]
        {
            (EElement.Blue, ERace.Fantasy | ERace.God),
            (EElement.Blue, ERace.Human),
            (EElement.Red, ERace.Fantasy),
            (EElement.Green, ERace.Animal),
        };
        var allCards = (cards ?? []).Concat(extraDraw ?? []).ToArray();
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "morpheus" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
                [AttributeIds.Defense] = 20,
                [AttributeIds.Attack] = 10,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
            },
            drawPile: index == 0 ? allCards.Reverse().Select((id, i) => new CardRuntimeEntry(id, $"m{i}")) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? def.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        var enemies = Enumerable.Range(0, enemyCount)
            .Select(i => new EnemyUnit($"e{i}", "slime", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 10000,
                [AttributeIds.Attack] = 20,
            }))
            .ToArray();
        return new(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261228);
    }

    private static void ApplyPassive(CombatSimulation sim, int number) => sim.Buffs.Apply(sim, Player(), $"morpheus_passive_p{number}");
    private static float Shield(CharacterBattleInstance character) => character.Asc.GetCurrentValue(AttributeIds.Shield);
    private static int[] Counters(CombatSimulation sim) => sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
    private static void Cast(CombatSimulation sim) { sim.PlayerTeam.Characters[0].GainSkillCounter(8); var r = sim.TryApply(new CastActiveSkillCommand(0, [])); Assert.That(r.Success, Is.True, r.Error); }
    private static void Mark(CombatSimulation sim, int slot) { var r = sim.TryApply(new PlayCardCommand(0, slot, [])); Assert.That(r.Success, Is.True, r.Error); }
}
