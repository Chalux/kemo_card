using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class PaganiniContentTests
{
    private static CombatTargetRef Player(int i = 0) => CombatTestHelper.Player(i);

    [Test]
    public void Character_is_enabled_and_exclusive_cards_form_4_3_2_1_curve()
    {
        var content = BaseGameContent.Load();
        var def = content.Characters["paganini"];
        Assert.That(def.Disabled, Is.False);
        var costs = def.Cards.Select(id => content.Cards[id].Cost).OrderByDescending(c => c).ToArray();
        Assert.That(costs, Is.EqualTo(new[] { 4, 3, 2, 1 }));
    }

    [Test]
    public void Four_cards_active_and_c_skill_work_end_to_end()
    {
        var cards = new[]
        {
            "paganini_devil_sonata", // 4费 魔鬼的禁曲: 全队3回合+12攻 + 超限毁灭30
            "paganini_blue_encore",  // 3费 蓝调返场: 16+150%治疗 + 渐弱2:+2临时能量
            "paganini_string_aria",  // 2费 咏叹调: 8+100%治疗 + 正上细粉镭射
            "paganini_caprice_no24", // 1费 跳弓: 抽1 + 技能进度+1 + 渐弱2左下正上粉镭射 + 渐弱3右下正上粉镭射
        };
        using var sim = Build(cards);
        var pg = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1];

        // 扣血以便测治疗
        sim.PlayerTeam.ApplySharedDamage(300f);

        // 1) 4费 魔鬼的禁曲: 全队+12攻 (20 -> 32)，使用者 C-Count +30，不触发普通破坏
        sim.Presentation.Drain();
        var ds = pg.HandSlots.First(s => s.CardId == "paganini_devil_sonata");
        Assert.That(sim.TryApply(new PlayCardCommand(0, ds.SlotIndex, [], ds.RuntimeInstanceId)).Success, Is.True);
        Assert.That(pg.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        Assert.That(sim.Marble.GetCCount(0), Is.EqualTo(30), "超限毁灭直接增加使用者 C-Count");
        Assert.That(sim.Marble.Count, Is.Zero, "超限毁灭不增加普通弹珠攻击 Count");
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(1));

        // 2) 3费 蓝调返场 (4->3 渐弱2): 恢复 16+150%*10=31，立刻+2临时能量
        var hpBefore = sim.PlayerTeam.SharedHpExact;
        var energyBefore = pg.AvailableEnergy;
        var be = pg.HandSlots.First(s => s.CardId == "paganini_blue_encore");
        Assert.That(sim.TryApply(new PlayCardCommand(0, be.SlotIndex, [], be.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(2));
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(31f).Within(0.01f));
        Assert.That(pg.AvailableEnergy, Is.EqualTo(energyBefore - 3 + 2), "渐弱2 立刻获得 2 临时能量");

        // 3) 2费 咏叹调 (3->2 渐弱3): 恢复 8+100%*10=18，正上细粉镭射
        sim.Presentation.Drain();
        hpBefore = sim.PlayerTeam.SharedHpExact;
        var sa = pg.HandSlots.First(s => s.CardId == "paganini_string_aria");
        Assert.That(sim.TryApply(new PlayCardCommand(0, sa.SlotIndex, [], sa.RuntimeInstanceId)).Success, Is.True);
        var lasers = DrainLasers(sim);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(3));
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(18f).Within(0.01f));
        Assert.That(lasers.Any(l => l.Direction == EMarbleLaserDirection.Bottom && l.Width == EMarbleLaserWidth.Thin && l.Color == MarbleColor.Pink), Is.True);

        // 4) 1费 跳弓 (2->1 渐弱4): 抽1 + 进度+1 + 左下正上普通粉镭射 + 右下正上普通粉镭射
        sim.Presentation.Drain();
        var scBefore = pg.SkillCounter;
        var cp = pg.HandSlots.First(s => s.CardId == "paganini_caprice_no24");
        Assert.That(sim.TryApply(new PlayCardCommand(0, cp.SlotIndex, [], cp.RuntimeInstanceId)).Success, Is.True);
        lasers = DrainLasers(sim);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(4));
        Assert.That(pg.SkillCounter, Is.EqualTo(scBefore + 1));
        var w = sim.Marble.Config.Width;
        Assert.That(lasers.Any(l => l.Direction == EMarbleLaserDirection.Bottom && l.Width == EMarbleLaserWidth.Normal && l.Color == MarbleColor.Pink && MathF.Abs(l.Start.X - w * 0.25f) < 1f), Is.True, "渐弱2 左下正上普通粉镭射");
        Assert.That(lasers.Any(l => l.Direction == EMarbleLaserDirection.Bottom && l.Width == EMarbleLaserWidth.Normal && l.Color == MarbleColor.Pink && MathF.Abs(l.Start.X - w * 0.75f) < 1f), Is.True, "渐弱3 右下正上普通粉镭射");

        // 主动技 CD 8: 渐弱+1，恢复 16+200%*10=36，左横大蓝镭射，2回合+8攻（不触发毁灭）
        sim.Presentation.Drain();
        var countBeforeActive = sim.Marble.Count;
        var decBeforeActive = sim.DecrescendoLevel;
        hpBefore = sim.PlayerTeam.SharedHpExact;
        pg.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        lasers = DrainLasers(sim);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(decBeforeActive + 1));
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(36f).Within(0.01f));
        Assert.That(BaseGameContent.Load().Skills["paganini_devil_trill"].EffectRefs.Any(r => BaseGameContent.Load().Effects[r.EffectId].Kind == EEffectKind.Destruction), Is.False, "主动技已移除毁灭效果");
        Assert.That(sim.Marble.Count, Is.LessThan(countBeforeActive + 30d), "仅镭射命中产分，无毁灭30");
        Assert.That(lasers.Any(l => l.Direction == EMarbleLaserDirection.Right && l.Width == EMarbleLaserWidth.Large && l.Color == MarbleColor.Blue), Is.True);
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(40f), "32(禁曲) + 8(主动)");

        // C技: 6%回复量*C-Count + 1回合蓝/旋律/恶魔回复量+floor(0.5*C-Count)
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        hpBefore = sim.PlayerTeam.SharedHpExact;
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.GreaterThanOrEqualTo(6f).Within(0.01f));
        Assert.That(pg.Asc.GetCurrentValue(AttributeIds.HealPower), Is.GreaterThanOrEqualTo(15f));
    }

    [Test]
    public void Passives_p1_p2_repeat_last_card_without_changing_decrescendo_and_p4_buffs_normal_attack()
    {
        var cards = new[]
        {
            "paganini_devil_sonata", // 4费
            "paganini_blue_encore",  // 3费
            "paganini_string_aria",  // 2费
        };
        using var sim = Build(cards);
        foreach (var p in BaseGameContent.Load().Characters["paganini"].Passives)
            sim.Buffs.Apply(sim, Player(0), p.BuffId);

        var pg = sim.PlayerTeam.Characters[0];
        var ally1 = sim.PlayerTeam.Characters[1];
        sim.Presentation.Drain();

        // p4 常驻 +4攻 +4回复量
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f));
        Assert.That(pg.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(14f));

        // 打出第一张牌 (4费 魔鬼的禁曲)：渐弱重置为 1 -> p2 onDecrescendoReset -> +1 变为 2 -> p1 触发毁灭20
        var ds = pg.HandSlots.First(s => s.CardId == "paganini_devil_sonata");
        Assert.That(sim.TryApply(new PlayCardCommand(0, ds.SlotIndex, [], ds.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(2), "p2 在渐弱重置时额外 +1");
        Assert.That(sim.Marble.Count, Is.EqualTo(20d).Within(0.01d), "p1 触发渐弱2时毁灭20");

        // 打出第二张牌 (3费 蓝调返场)：渐弱推进到 3 ->
        //   p1: 蓝镭射(正下) + 全队技能进度+1
        //   p4: 全队1回合普攻伤害+25%
        //   p2: 重复 蓝调返场 一次（不扣费、不改渐强/渐弱，额外再回复 16+150%*14=37 并再+2临时能量！）
        sim.PlayerTeam.ApplySharedDamage(300f);
        var hpBefore = sim.PlayerTeam.SharedHpExact;
        var energyBefore = pg.AvailableEnergy;
        var be = pg.HandSlots.First(s => s.CardId == "paganini_blue_encore");
        Assert.That(sim.TryApply(new PlayCardCommand(0, be.SlotIndex, [], be.RuntimeInstanceId)).Success, Is.True);

        Assert.That(sim.DecrescendoLevel, Is.EqualTo(3), "重复施法不会再次增加渐弱");
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(74f).Within(0.01f), "蓝调返场被 p2 重复执行一次（37×2=74）");
        Assert.That(pg.AvailableEnergy, Is.EqualTo(energyBefore - 3 + 2 + 2), "重复施法不扣费但再次获得2点临时能量");
        Assert.That(ally1.SkillCounter, Is.EqualTo(1), "p1 渐弱3全队技能进度+1");
        var lasers = DrainLasers(sim);
        Assert.That(lasers.Any(l => l.Direction == EMarbleLaserDirection.Top && l.Color == MarbleColor.Blue), Is.True);
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));

        // 打出第三张牌 (2费 咏叹调)：渐弱推进到 4 -> p4 再叠1层达到 +50% 封顶
        var sa = pg.HandSlots.First(s => s.CardId == "paganini_string_aria");
        Assert.That(sim.TryApply(new PlayCardCommand(0, sa.SlotIndex, [], sa.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(4));
        Assert.That(ally1.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.50f).Within(0.001f));
    }

    [Test]
    public void Repeated_ally_card_keeps_its_original_paid_cost_for_cost_threshold_effects()
    {
        using var sim = Build(["paganini_devil_sonata", "morpheus_illusion_shell"]);
        foreach (var p in BaseGameContent.Load().Characters["paganini"].Passives)
            sim.Buffs.Apply(sim, Player(0), p.BuffId);
        var pg = sim.PlayerTeam.Characters[0];
        sim.Presentation.Drain();

        // 4 费禁曲把渐弱重置后经 p2 推至 2。
        var first = pg.HandSlots.First(s => s.CardId == "paganini_devil_sonata");
        Assert.That(sim.TryApply(new PlayCardCommand(0, first.SlotIndex, [], first.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(2));

        // 2 费象牙门临时加至 3 费：实际付费 3 让渐弱到 3，p2 免费重放它。
        // 重放虽不扣能量，仍按原牌实际付费 3 触发 [祝福]3，因此两次各给全队 24 护盾而非 12。
        var shell = pg.HandSlots.First(s => s.CardId == "morpheus_illusion_shell");
        sim.AddTempCardModifier(shell.RuntimeInstanceId!, new CombatSimulation.TempCardModifier(CostDelta: 1));
        var energyBefore = pg.AvailableEnergy;
        Assert.That(sim.TryApply(new PlayCardCommand(0, shell.SlotIndex, [], shell.RuntimeInstanceId)).Success, Is.True);
        Assert.That(sim.DecrescendoLevel, Is.EqualTo(3));
        Assert.That(pg.AvailableEnergy, Is.EqualTo(energyBefore - 3), "只扣一次原牌费用");
        Assert.That(pg.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(48f), "原牌与重放各按 3 费结算 24 护盾");
    }

    private static List<MarbleLaserFiredEvent> DrainLasers(CombatSimulation sim) =>
        sim.Presentation.Drain()
            .OfType<MarbleFxEvent>()
            .Select(e => e.Event)
            .OfType<MarbleLaserFiredEvent>()
            .ToList();

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["paganini"];
        var chars = Enumerable.Range(0, 3).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "paganini" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.HealPower] = 10,
                [AttributeIds.MaxEnergy] = 20, [AttributeIds.InitialEnergy] = 20,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: i == 0 ? EElement.Blue : EElement.Red,
            race: i == 0 ? ERace.Melody | ERace.Demon : ERace.Human,
            cSkillId: i == 0 ? def.CSkillId : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 750),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261231);
        foreach (var ch in chars)
            ch.RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
