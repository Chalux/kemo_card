using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class XuanmingContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    private static CombatSimulation BuildSim(out CharacterBattleInstance[] chars, bool applyPassives = true, int maxHp = 300)
    {
        var defs = BaseGameContent.Load();
        var xm = defs.Characters["xuanming"];
        var perCharHp = maxHp / 3f;
        chars =
        [
            CharacterBattleInstance.CreateForTests(
                "xuanming",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = perCharHp,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                activeSkillChain: xm.ActiveSkillChain,
                element: EElement.Blue,
                race: ERace.Undead | ERace.Fish,
                cSkillId: xm.CSkillId),
            CharacterBattleInstance.CreateForTests(
                "ally_red_human",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = perCharHp,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                element: EElement.Red,
                race: ERace.Human),
            CharacterBattleInstance.CreateForTests(
                "ally_green_fish",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = perCharHp,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                skillCounterCap: 20,
                element: EElement.Green,
                race: ERace.Fish),
        ];

        var sim = CombatSimulationTestBuilder.Create()
            .WithBaseGameContent()
            .WithCharacters(chars)
            .WithSharedMaxHp(maxHp)
            .WithEnemies(1, maxHp: 2000)
            .WithInitialPhase(ECombatPhase.Player)
            .WithSeed(20261224)
            .Build();
        sim.BeginNextTurn(incrementTurnsIntoWave: true);
        if (applyPassives)
        {
            foreach (var p in xm.Passives)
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
    public void Character_definition_matches_design()
    {
        var defs = BaseGameContent.Load();
        Assert.That(defs.Characters.ContainsKey("xuanming"), Is.True);
        var xm = defs.Characters["xuanming"];
        Assert.That(xm.Disabled, Is.False);
        Assert.That(xm.Element, Is.EqualTo(EElement.Blue));
        Assert.That(xm.Role, Is.EqualTo(ERole.Attack));
        Assert.That(xm.Race, Is.EqualTo(ERace.Undead | ERace.Fish));
        Assert.That(xm.ActiveSkillChain.Count, Is.EqualTo(1));
        Assert.That(xm.ActiveSkillChain[0].SkillId, Is.EqualTo("xuanming_devour_tide"));
        Assert.That(xm.ActiveSkillChain[0].Cooldown, Is.EqualTo(1));
        Assert.That(xm.Cards, Is.EqualTo(new[]
        {
            "xuanming_rapids",
            "xuanming_abyssal_rite",
            "xuanming_backwash",
            "xuanming_abyss_walk",
        }));
    }

    [Test]
    public void Active_skill_devours_50_max_hp_enables_void_adds_colorless_ball_refunds_progress_and_can_kill_self()
    {
        using var sim = BuildSim(out var chars, applyPassives: true, maxHp: 300);
        chars[0].GainSkillCounter(1);

        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(150f).Within(0.01f));
        Assert.That(sim.Marble.VoidActive, Is.True);
        Assert.That(chars[0].SkillCounter, Is.GreaterThanOrEqualTo(1));
        // p1 寒渊：+4 攻击
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f));
        // p4 死水寒威：半血（150/300 = 50%）激活额外 +25%，合计 +75%
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.75f).Within(0.001f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.ExtraColorlessBalls), Is.EqualTo(1f).Within(0.01f));

        // 奶 20 点后再次释放：掉到 20 血，叠到 2 颗额外无元素弹珠，p1 叠至 2 层 (+8)
        sim.PlayerTeam.HealShared(20f);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(20f).Within(0.01f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.ExtraColorlessBalls), Is.EqualTo(2f).Within(0.01f));

        // 回合结束时虚无底墙关闭
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.Marble.VoidActive, Is.False);
    }

    [Test]
    public void Active_skill_twice_at_full_even_max_hp_causes_defeat()
    {
        using var sim = BuildSim(out var chars, applyPassives: false, maxHp: 300);
        chars[0].GainSkillCounter(1);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Player));
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(0f).Within(0.01f));
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Defeat));
    }

    [Test]
    public void Cards_rapids_abyssal_rite_backwash_and_abyss_walk_behave_as_designed()
    {
        using var sim = BuildSim(out var chars, applyPassives: true, maxHp: 300);

        // 1. 急湍：发射力度 +25%、大小 +25%
        PlayCard(sim, 0, "xuanming_rapids");
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MarbleLaunchSpeedScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MarbleBallSizeScale), Is.EqualTo(0.25f).Within(0.001f));

        // 2. 幽泉祭：[噬命]25 (75)，敌方单体 2 回合受到普攻伤害 +50%
        PlayCard(sim, 0, "xuanming_abyssal_rite", Enemy(0));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(225f).Within(0.01f));
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.NormalAttackDamageTakenScale), Is.EqualTo(0.5f).Within(0.001f));

        // 3. 归墟独行：造成 12 + 150%*20 = 42 伤害，下 2 颗待发弹珠获得 [幽体]（不影响第 3 颗）
        sim.Marble.EnqueueBall(sim.Marble.BaseBallSpec);
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(3));
        PlayCard(sim, 0, "xuanming_abyss_walk", Enemy(0));
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 42f).Within(0.05f));
        Assert.That(MarbleBallTraitsRules.Has(sim.Marble.Queue[0].Traits, MarbleBallTraits.GhostThroughPegs), Is.True);
        Assert.That(MarbleBallTraitsRules.Has(sim.Marble.Queue[1].Traits, MarbleBallTraits.GhostThroughPegs), Is.True);
        Assert.That(MarbleBallTraitsRules.Has(sim.Marble.Queue[2].Traits, MarbleBallTraits.GhostThroughPegs), Is.False);

        // 4. 回澜 + 进入弹珠阶段：每颗弹珠挂上 3 次浪潮，且 p2 涨潮 +1 使档位升为 Normal
        PlayCard(sim, 0, "xuanming_backwash");
        sim.BeginMarblePhase();
        Assert.That(sim.Marble.WaveTierBonus, Is.EqualTo(1));
        Assert.That(sim.Marble.LaunchSpeedMultiplier, Is.EqualTo(1.25f).Within(0.001f));
        Assert.That(sim.Marble.Queue[0].Radius, Is.EqualTo(sim.Marble.Config.BallRadius * 1.25f).Within(1e-3f));
        Assert.That(sim.Marble.Queue[0].Effects.OfType<MarbleBallWaveEffect>().Count(), Is.EqualTo(1));
        Assert.That(sim.Marble.Queue[0].Effects.OfType<MarbleBallWaveEffect>().First().Spec.RemainingCharges, Is.EqualTo(3));
    }

    [Test]
    public void C_skill_buffs_blue_undead_fish_attack_capped_at_10_before_dealing_damage()
    {
        using var sim = BuildSim(out var chars, applyPassives: false, maxHp: 300);
        // C-Count = 10 -> +floor(10/2) = +5 攻击（蓝/不死/水族生效，红人族不生效）
        // 伤害 = 10% * (20 + 5) * 10 = 25
        sim.Marble.AddCCount(0, 10);
        sim.NormalAttacks.SettleMarblePhase(sim);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25f));
        Assert.That(chars[2].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25f));
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));
        // 注意：SettleMarblePhase 还会随后结算本轮普攻（Count=0 时无普攻伤害）
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 25f).Within(0.05f));
    }
}
