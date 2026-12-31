using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class AnubisContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    private static CombatSimulation BuildTeamSim(out CharacterBattleInstance[] chars, bool applyAnubisPassives = true)
    {
        var defs = BaseGameContent.Load();
        var anubisDef = defs.Characters["anubis"];
        chars =
        [
            CharacterBattleInstance.CreateForTests(
                "anubis",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = 250,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                activeSkillChain: anubisDef.ActiveSkillChain,
                element: EElement.Red,
                race: ERace.God | ERace.Animal,
                cSkillId: "anubis_c_skill"),
            CharacterBattleInstance.CreateForTests(
                "ally_red_human",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = 250,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                element: EElement.Red,
                race: ERace.Human),
            CharacterBattleInstance.CreateForTests(
                "ally_blue_animal",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = 250,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                element: EElement.Blue,
                race: ERace.Animal),
            CharacterBattleInstance.CreateForTests(
                "ally_blue_human",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = 250,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                element: EElement.Blue,
                race: ERace.Human),
        ];

        var sim = CombatSimulationTestBuilder.Create()
            .WithBaseGameContent()
            .WithCharacters(chars)
            .WithSharedMaxHp(1000)
            .WithEnemies(2, maxHp: 2000)
            .WithInitialPhase(ECombatPhase.Player)
            .WithSeed(20261010)
            .Build();
        sim.BeginNextTurn(incrementTurnsIntoWave: true);

        if (applyAnubisPassives)
        {
            foreach (var p in anubisDef.Passives)
                sim.Buffs.Apply(sim, Player(), p.BuffId);
        }

        return sim;
    }

    private static void PlayCard(CombatSimulation sim, int characterIndex, string cardId, params CombatTargetRef[] targets)
    {
        var ch = sim.PlayerTeam.Characters[characterIndex];
        ch.HandSlots[0].PlaceCard(cardId, $"{cardId}_{Guid.NewGuid():N}");
        Assert.That(sim.TryApply(new PlayCardCommand(characterIndex, 0, targets)).Success, Is.True);
    }

    [Test]
    public void Scale_judgment_is_replaced_by_underworld_decree()
    {
        var defs = BaseGameContent.Load();
        Assert.That(defs.Cards.ContainsKey("anubis_scale_judgment"), Is.False);
        Assert.That(defs.Skills.ContainsKey("anubis_scale_judgment"), Is.False);
        Assert.That(defs.Buffs.ContainsKey("anubis_scale_debuff"), Is.False);
        Assert.That(defs.Buffs.ContainsKey("anubis_soul_skill_up"), Is.False);
        Assert.That(defs.Buffs.ContainsKey("anubis_rite_next_draw"), Is.False);
        Assert.That(defs.Buffs.ContainsKey("anubis_p1_na"), Is.False);

        var anubis = defs.Characters["anubis"];
        Assert.That(anubis.Cards, Is.EqualTo(new[]
        {
            "anubis_underworld_fang",
            "anubis_tomb_rite",
            "anubis_underworld_decree",
            "anubis_soul_guidance",
        }));
    }

    [Test]
    public void Passive_p4_aura_targets_red_animal_god_without_wave_cannon()
    {
        using var sim = BuildTeamSim(out var chars);

        // P4 光环：红/动物/神 技能伤 +50%，蓝人族休眠不生效
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(chars[2].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(chars[3].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0f).Within(0.001f));

        // 阶层炮已移除：波次开始不对敌方造成伤害
        sim.Buffs.FireWaveStart(sim);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(2000));
        Assert.That(sim.EnemyTeam.Enemies[1].CurrentHp, Is.EqualTo(2000));
    }

    [Test]
    public void Active_buffs_attack_12_for_3_turns_and_grants_team_2_extra_red_balls_for_1_turn()
    {
        using var sim = BuildTeamSim(out var chars);
        Assert.That(chars[0].Buffs.HasTag(BuiltinBuffTags.TraitImmuneSeal), Is.False);

        chars[0].GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);

        // 自身 3 回合 +12 攻击力 (20->32)
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        // 己方全体 1 回合追加 2 颗红元素弹珠
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls) - 2f) < 0.01f), Is.True);
        var queueBefore = sim.Marble.Queue.Count;
        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBefore + 2));
        Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == KemoCard.Mod.Combat.Marble.MarbleColor.Red), Is.EqualTo(2));

        // 第 1 回合结束：追打到期，额外红弹珠 buff 到期，攻击 buff 剩 2 回合
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(FollowUpAttack.ResolvePercent(chars[0]), Is.EqualTo(0f));
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls)) < 0.01f), Is.True);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));

        // 第 2 回合结束：攻击 buff 剩 1 回合
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));

        // 第 3 回合结束：攻击 buff 到期回到 20
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));
    }

    [Test]
    public void C_skill_deals_10_percent_attack_times_c_count_red_damage_and_counts_as_skill_damage()
    {
        using var sim = BuildTeamSim(out var chars, applyAnubisPassives: false);
        chars[0].Asc.SetBaseValue(AttributeIds.SkillDamageDealtScale, 0.5f);
        sim.Marble.AddCCount(0, 10);
        sim.NormalAttacks.SettleMarblePhase(sim);

        // 10% * 20 * 10 = 20; * (1 + 0.5) = 30
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 30f).Within(0.05f));
    }

    [Test]
    public void Passive_p3_grants_1_skill_progress_per_owner_per_turn_on_red_cards()
    {
        using var sim = BuildTeamSim(out var chars);
        sim.Definitions.Store.CardsMutable["test.blue_card"] = new CardDto
        {
            Id = "test.blue_card",
            DisplayNameId = "card.test",
            Element = (int)EElement.Blue,
            CostType = ECostType.Energy,
            Cost = 0,
            TargetSide = ETargetSide.Self,
            TargetScope = ETargetScope.Self,
            TargetCount = 1,
        };

        // 蓝卡不触发，也不消耗该角色本回合上限（开局 BeginNextTurn 每人初始 +1）
        var start0 = chars[0].SkillCounter;
        var start1 = chars[1].SkillCounter;
        PlayCard(sim, 0, "test.blue_card");
        Assert.That(chars[0].SkillCounter, Is.EqualTo(start0));

        // 阿努比斯打出第 1 张红卡 -> 自身进度 +1
        PlayCard(sim, 0, "anubis_underworld_fang", Enemy(0));
        Assert.That(chars[0].SkillCounter, Is.EqualTo(start0 + 1));

        // 阿努比斯打出第 2 张红卡 -> 本回合已达上限，不再 +1
        PlayCard(sim, 0, "anubis_underworld_fang", Enemy(0));
        Assert.That(chars[0].SkillCounter, Is.EqualTo(start0 + 1));

        // 队友打出红卡 -> 队友自身进度 +1（独立上限）
        PlayCard(sim, 1, "anubis_underworld_fang", Enemy(0));
        Assert.That(chars[1].SkillCounter, Is.EqualTo(start1 + 1));
        Assert.That(chars[0].SkillCounter, Is.EqualTo(start0 + 1));

        // 下回合上限重置（BeginNextTurn 本身也会给每人 +1）
        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        var nextStart0 = chars[0].SkillCounter;
        PlayCard(sim, 0, "anubis_underworld_fang", Enemy(0));
        Assert.That(chars[0].SkillCounter, Is.EqualTo(nextStart0 + 1));
    }

    [Test]
    public void Underworld_fang_scales_with_both_card_and_skill_damage_without_ball_or_charge()
    {
        using var sim = BuildTeamSim(out var chars, applyAnubisPassives: false);
        chars[0].Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.2f);
        chars[0].Asc.SetBaseValue(AttributeIds.SkillDamageDealtScale, 0.5f);
        sim.EnemyTeam.Enemies[0].Asc.SetBaseValue(AttributeIds.CardDamageTakenScale, 0.1f);
        sim.EnemyTeam.Enemies[0].Asc.SetBaseValue(AttributeIds.SkillDamageTakenScale, 0.3f);

        var queueBefore = sim.Marble.Queue.Count;
        var counterBefore = chars[0].SkillCounter;
        PlayCard(sim, 0, "anubis_underworld_fang", Enemy(0));

        // 基础 = 6 + 0.5 * 20 = 16
        // 加算桶 = 1 + 0.2(卡增) + 0.5(技增) + 0.1(卡易) + 0.3(技易) = 2.1
        // 伤害 = 16 * 2.1 = 33.6
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 33.6f).Within(0.05f));
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBefore));
        Assert.That(chars[0].SkillCounter, Is.EqualTo(counterBefore));
    }

    [Test]
    public void Tomb_rite_keeps_skill_progress_and_removes_next_turn_draw()
    {
        using var sim = BuildTeamSim(out var chars, applyAnubisPassives: false);
        var before0 = chars[0].SkillCounter;
        var before1 = chars[1].SkillCounter;
        var before2 = chars[2].SkillCounter;
        PlayCard(sim, 0, "anubis_tomb_rite");

        // 自身 +2，且队伍有其他动物队友(ally_blue_animal) -> 自身/动物队友额外 +1
        Assert.That(chars[0].SkillCounter, Is.EqualTo(before0 + 3));
        Assert.That(chars[2].SkillCounter, Is.EqualTo(before2 + 1));
        Assert.That(chars[1].SkillCounter, Is.EqualTo(before1));
        Assert.That(chars[0].Buffs.All, Is.Empty);
    }

    [Test]
    public void Underworld_decree_grants_attack_8_and_50_percent_skill_damage_for_2_turns()
    {
        using var sim = BuildTeamSim(out var chars, applyAnubisPassives: false);
        PlayCard(sim, 0, "anubis_underworld_decree");

        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f).Within(0.001f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f).Within(0.001f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.001f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0f).Within(0.001f));
    }

    [TestCase(24, 0)]
    [TestCase(25, 1)]
    [TestCase(50, 2)]
    [TestCase(125, 4)]
    public void Soul_guidance_refunds_per_25_count_without_skill_damage_bonus(int count, int expectedCharge)
    {
        using var sim = BuildTeamSim(out var chars, applyAnubisPassives: false);
        var counterBefore = chars[0].SkillCounter;
        PlayCard(sim, 0, "anubis_soul_guidance");
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale), Is.EqualTo(0f).Within(0.001f));

        sim.Marble.AddDestructionCount(count);
        sim.Buffs.FireMarbleSettled(sim, 0);
        Assert.That(chars[0].SkillCounter, Is.EqualTo(counterBefore + expectedCharge));
    }

    [Test]
    public void Extra_categories_deduplicate_and_validator_rejects_invalid_entries()
    {
        using var sim = BuildTeamSim(out var chars, applyAnubisPassives: false);
        sim.Definitions.Store.SkillActionsMutable["test.invalid_extra_cat"] = new SkillActionDto
        {
            Id = "test.invalid_extra_cat",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = "red_damage", ["extraCategories"] = new[] { "Generic" } },
        };
        var errors = new ContentDefinitionValidator().Validate(sim.Definitions.Store);
        Assert.That(errors.Any(e => e.DefinitionId == "test.invalid_extra_cat"), Is.True);
        sim.Definitions.Store.SkillActionsMutable.Remove("test.invalid_extra_cat");

        sim.Definitions.Store.SkillActionsMutable["test.dup_cat"] = new SkillActionDto
        {
            Id = "test.dup_cat",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new()
            {
                ["gameplayEffectId"] = "red_damage",
                ["Amount"] = 10,
                ["AttackScale"] = 0,
                ["category"] = "Skill",
                ["extraCategories"] = new[] { "Skill", "Card", "Card" },
            },
        };
        sim.Definitions.Store.SkillsMutable["test.dup_cat"] = new SkillDto
        {
            Id = "test.dup_cat",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.dup_cat" }],
        };
        sim.Definitions.Store.CardsMutable["test.dup_cat"] = new CardDto
        {
            Id = "test.dup_cat",
            DisplayNameId = "card.test",
            Element = (int)EElement.Red,
            CostType = ECostType.Energy,
            Cost = 0,
            CardType = ECardType.Physics,
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            TargetCount = 1,
            SkillRefs = [new SkillRefDto { SkillId = "test.dup_cat" }],
        };

        chars[0].Asc.SetBaseValue(AttributeIds.SkillDamageDealtScale, 0.5f);
        chars[0].Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.2f);
        PlayCard(sim, 0, "test.dup_cat", Enemy(0));

        // 去重后只算一次 Skill(+0.5) 和一次 Card(+0.2)：10 * 1.7 = 17
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 17f).Within(0.05f));
    }

    [Test]
    public void Validator_rejects_numeric_or_undefined_damage_categories()
    {
        using var sim = BuildTeamSim(out _, applyAnubisPassives: false);
        var invalid = new (string Key, object Value)[]
        {
            ("category", "1"),
            ("category", "99"),
            ("extraCategories", new[] { "1" }),
            ("extraCategories", new[] { "99" }),
        };

        for (var i = 0; i < invalid.Length; i++)
        {
            var id = $"test.invalid_cat_{i}";
            sim.Definitions.Store.SkillActionsMutable[id] = new SkillActionDto
            {
                Id = id,
                Kind = ESkillActionKind.ApplyGameplayEffect,
                Params = new() { ["gameplayEffectId"] = "red_damage", [invalid[i].Key] = invalid[i].Value },
            };
        }

        try
        {
            var errors = new ContentDefinitionValidator().Validate(sim.Definitions.Store);
            for (var i = 0; i < invalid.Length; i++)
            {
                var id = $"test.invalid_cat_{i}";
                Assert.That(
                    errors.Any(e => e.DefinitionId == id),
                    Is.True,
                    $"应拒绝 {invalid[i].Key}={invalid[i].Value}");
            }
        }
        finally
        {
            // 共享注册表就地修改：测试结束必须移除临时定义，避免污染其他用例的出货内容校验。
            for (var i = 0; i < invalid.Length; i++)
                sim.Definitions.Store.SkillActionsMutable.Remove($"test.invalid_cat_{i}");
        }
    }
}