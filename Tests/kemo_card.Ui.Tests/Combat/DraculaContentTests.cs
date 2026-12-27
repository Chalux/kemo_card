using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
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
public sealed class DraculaContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    [Test]
    public void Definition_wires_dracula_identity_cards_passives_and_target_overrides()
    {
        var definitions = BaseGameContent.Load();
        var dracula = definitions.Characters["dracula"];

        Assert.That(dracula.Disabled, Is.False, "德古拉应已解除屏蔽");
        Assert.That(dracula.Element, Is.EqualTo(EElement.Red));
        Assert.That(dracula.Role, Is.EqualTo(ERole.Support));
        Assert.That(dracula.Race, Is.EqualTo(ERace.Dragon | ERace.Demon));
        Assert.That(dracula.ActiveSkillChain.Select(t => (t.SkillId, t.Cooldown)),
            Is.EqualTo(new[] { ("dracula_blood_pact", 8) }));
        Assert.That(dracula.Passives.Select(p => p.BuffId), Is.EqualTo(new[]
        {
            "dracula_passive_p1", "dracula_passive_p3", "dracula_passive_p2", "dracula_passive_p4",
        }));
        Assert.That(dracula.Passives.Select(p => p.RequiredStars), Is.EqualTo(new[] { 1, 1, 2, 2 }));
        Assert.That(dracula.Cards, Is.EqualTo(new[]
        {
            "dracula_blood_lance", "dracula_crimson_feast", "dracula_bat_swarm", "dracula_night_sovereign",
        }));
        Assert.That(dracula.CSkillId, Is.EqualTo("dracula_c_skill"));

        var active = definitions.Skills["dracula_blood_pact"];
        Assert.That(active.TargetOverride, Is.Not.Null);
        Assert.That(active.TargetOverride!.Side, Is.EqualTo(ETargetSide.Ally));
        Assert.That(active.TargetOverride.Scope, Is.EqualTo(ETargetScope.Team));
        Assert.That(active.TargetOverride.TargetCount, Is.EqualTo(1));
        Assert.That(active.Tags, Does.Contain("active"));
        Assert.That(active.EffectRefs.Select(r => r.EffectId), Is.EqualTo(new[]
        {
            "dracula_active_pact", "dracula_active_heal", "dracula_active_aura",
        }));

        var cSkill = definitions.Skills["dracula_c_skill"];
        Assert.That(cSkill.TargetOverride, Is.Not.Null);
        Assert.That(cSkill.TargetOverride!.Side, Is.EqualTo(ETargetSide.Ally));
        Assert.That(cSkill.TargetOverride.Scope, Is.EqualTo(ETargetScope.Team));
        Assert.That(cSkill.TargetOverride.TargetCount, Is.EqualTo(1));
        Assert.That(cSkill.Tags, Does.Contain("c_skill"));
        Assert.That(cSkill.EffectRefs.Select(r => r.EffectId), Is.EqualTo(new[]
        {
            "dracula_c_heal", "dracula_c_buff",
        }));

        // 血之枪不再造成伤害（旧动作已移除）。
        Assert.That(definitions.SkillActions.ContainsKey("dracula_blood_lance_dmg"), Is.False);
        var bloodLance = definitions.Skills["dracula_blood_lance"];
        Assert.That(bloodLance.EffectRefs.Select(r => r.EffectId), Is.EqualTo(new[]
        {
            "dracula_blood_lance_sacrifice", "dracula_blood_lance_vuln_apply",
        }));

        var pact = definitions.Buffs["dracula_crimson_pact"];
        Assert.That(pact.MaxStacks, Is.EqualTo(6));
        Assert.That(pact.StackRule, Is.EqualTo(EBuffStackRule.Add));
        Assert.That(pact.DurationType, Is.EqualTo(EBuffDurationType.Permanent));
        Assert.That(pact.Tags, Is.EquivalentTo(new[] { "buff.active", "buff.undispellable" }));
        Assert.That(pact.Modifiers.Select(m => m.AttributeId), Is.EqualTo(new[] { "HealPower", "MaxHealth" }));

        // 被动 2 的全队治疗光环：teamWide + 每 3 层 +25% + 上限 50%。
        var aura = definitions.Buffs["dracula_p2_heal_aura"];
        var magnitude = aura.Modifiers.Single().Magnitude;
        Assert.That(magnitude.Kind, Is.EqualTo(EMagnitudeKind.BuffStacksScaled));
        Assert.That(magnitude.BuffId, Is.EqualTo("dracula_crimson_pact"));
        Assert.That(magnitude.TeamWide, Is.True);
        Assert.That(magnitude.PerGroup, Is.EqualTo(3));
        Assert.That(magnitude.ValuePerStep, Is.EqualTo(0.25f).Within(0.0001f));
        Assert.That(magnitude.Cap, Is.EqualTo(0.5f).Within(0.0001f));

        var p4 = definitions.Buffs["dracula_passive_p4"];
        Assert.That(p4.Params, Is.Not.Null);
        Assert.That(p4.Params!["maxStacksOverrideBuffId"].ToString(), Is.EqualTo("dracula_crimson_pact"));
        Assert.That(ContentParameters.ReadInt(p4.Params, "maxStacksOverride", 0), Is.EqualTo(10));
        Assert.That(p4.ApplyScope, Is.EqualTo(EBuffApplyScope.Self));
    }

    [Test]
    public void Active_grants_two_crimson_pact_stacks_heals_team_and_buffs_allies_for_two_turns()
    {
        using var sim = NewSimulation();
        var chars = sim.PlayerTeam.Characters;
        sim.PlayerTeam.ApplySharedDamage(500);
        Cast(sim);

        var caster = chars[0];
        Assert.That(caster.SkillCounter, Is.Zero, "8 点技能进度全部支付");
        Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(2));
        Assert.That(chars.Skip(1).All(c => c.Buffs.Find("dracula_crimson_pact") is null), Is.True,
            "只有自身获得猩红血契");
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(10f).Within(0.001f),
            "6 + 2 层 × 2 = 10");
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(290f).Within(0.001f),
            "250 + 2 层 × 20 = 290");
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(536f).Within(0.01f),
            "先叠层再治疗：16 + 200% × 10 = 36");

        foreach (var character in chars)
        {
            Assert.That(character.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f).Within(0.001f));
            Assert.That(character.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.EqualTo(0.5f).Within(0.001f));
            var aura = character.Buffs.Find("dracula_blood_pact_aura");
            Assert.That(aura, Is.Not.Null);
            Assert.That(aura!.RemainingTurns, Is.EqualTo(2));
        }

        // 2 回合后光环到期，而永久猩红血契保留。
        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars.All(c => c.Buffs.Find("dracula_blood_pact_aura") is null), Is.True);
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 20f) < 0.001f), Is.True);
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.HealingDealtScale)) < 0.001f), Is.True);
        Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(2));
    }

    [Test]
    public void C_skill_heals_team_by_six_percent_heal_power_per_ccount_and_buffs_identity_allies()
    {
        using var sim = NewSimulation();
        var chars = sim.PlayerTeam.Characters;
        sim.PlayerTeam.ApplySharedDamage(500);
        chars[0].Asc.SetBaseValue(AttributeIds.HealPower, 20f);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        // 6% × 20 回复量 × 10 C-Count = 12，且治疗先于本 C 技自身的回复量增益结算。
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(512f).Within(0.01f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(25f).Within(0.001f),
            "红/龙/恶魔 +floor(0.5 × 10) = +5");
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(6f).Within(0.001f),
            "蓝色人类不匹配");
        Assert.That(chars[2].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(11f).Within(0.001f),
            "红元素匹配 +5");
        Assert.That(chars[3].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(11f).Within(0.001f),
            "龙/恶魔种族匹配 +5");

        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 20f) < 0.001f), Is.True);
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Shield)) < 0.001f), Is.True,
            "C 技不提供护盾");
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(1000), "C 技不造成伤害");
    }

    [Test]
    public void C_skill_heal_power_buff_floors_half_ccount_and_expires_after_one_turn()
    {
        using var sim = NewSimulation();
        var chars = sim.PlayerTeam.Characters;
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(5);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        // floor(0.5 × 5) = 2；Dracula 基础 6 -> 8。
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(8f).Within(0.001f));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(6f).Within(0.001f));
    }

    [Test]
    public void Blood_lance_card_sacrifices_team_hp_and_applies_vulnerability_without_dealing_damage()
    {
        using var sim = NewSimulation(["dracula_blood_lance"]);
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.Presentation.Clear();

        Mark(sim, 0, [Enemy(0)]);

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(375f).Within(0.01f),
            "献祭 25%：500 × 25% = 125");
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.EqualTo(1000), "血之枪不再造成伤害");
        Assert.That(sim.EnemyTeam.Enemies[0].Asc.GetCurrentValue(AttributeIds.DamageTakenScale),
            Is.EqualTo(0.25f).Within(0.001f));
        var vuln = sim.EnemyTeam.Enemies[0].Buffs.Find("dracula_blood_lance_vuln");
        Assert.That(vuln, Is.Not.Null);
        Assert.That(vuln!.RemainingTurns, Is.EqualTo(2));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find("dracula_crimson_pact"), Is.Null);

        var events = sim.Presentation.Drain();
        var sacrificeDamage = events.OfType<DamageDealtEvent>().Single(e => e.Target == CombatTargetRef.PlayerTeam);
        Assert.That(sacrificeDamage.Amount, Is.EqualTo(125f).Within(0.001f));
        Assert.That(events.OfType<EnemyAttackHitEvent>(), Is.Empty);
    }

    [Test]
    public void Crimson_feast_card_heals_team_and_does_not_grant_crimson_pact()
    {
        using var sim = NewSimulation(["dracula_crimson_feast"]);
        sim.PlayerTeam.ApplySharedDamage(500);

        Mark(sim, 0);

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(521f).Within(0.01f),
            "12 + 150% × 6 = 21");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find("dracula_crimson_pact"), Is.Null);
    }

    [Test]
    public void Bat_swarm_card_triggers_heal_destruction_and_fires_thin_pink_top_laser()
    {
        using var sim = NewSimulation(["dracula_bat_swarm"]);
        sim.Marble.ResetBoard(Array.Empty<MarblePegDefinition>());
        sim.Presentation.Clear();

        Mark(sim, 0);

        Assert.That(sim.Marble.HealCount, Is.EqualTo(20d).Within(0.001));
        Assert.That(sim.Marble.Count, Is.EqualTo(0d).Within(0.001), "治疗毁灭不计入普通 Count");
        Assert.That(sim.PlayerTeam.Characters[0].SkillCounter, Is.Zero, "旧的充能动作已移除");
        var laser = LaserEvents(sim).Single();
        Assert.That(laser.Direction, Is.EqualTo(EMarbleLaserDirection.Top));
        Assert.That(laser.Width, Is.EqualTo(EMarbleLaserWidth.Thin));
        Assert.That(laser.Color, Is.EqualTo(MarbleColor.Pink));
    }

    [Test]
    public void Night_sovereign_card_shields_and_buffs_allies_and_grants_self_one_pact_stack()
    {
        using var sim = NewSimulation(["dracula_night_sovereign"]);
        var chars = sim.PlayerTeam.Characters;

        Mark(sim, 0);

        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Shield) - 24f) < 0.001f), Is.True);
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 28f) < 0.001f), Is.True);
        foreach (var character in chars)
        {
            var atk = character.Buffs.Find("dracula_night_sovereign_atk");
            Assert.That(atk, Is.Not.Null);
            Assert.That(atk!.RemainingTurns, Is.EqualTo(2));
        }

        Assert.That(chars[0].Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(1));
        Assert.That(chars.Skip(1).All(c => c.Buffs.Find("dracula_crimson_pact") is null), Is.True);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(8f).Within(0.001f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(270f).Within(0.001f));
    }

    [Test]
    public void Passive_p1_grants_pact_at_turn_end_and_extends_heal_destruction_once_per_turn()
    {
        using var sim = NewSimulation();
        var caster = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p1");

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(1));
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(8f).Within(0.001f));
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(270f).Within(0.001f));
        Assert.That(sim.PlayerTeam.Characters[1].Buffs.Find("dracula_crimson_pact"), Is.Null);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(2));

        sim.Buffs.FireHealDestructionTriggered(sim);
        Assert.That(sim.Marble.Count, Is.EqualTo(30d).Within(0.001));
        Assert.That(sim.Marble.HealCount, Is.Zero, "额外触发的是普通毁灭而非治疗毁灭");
        sim.Buffs.FireHealDestructionTriggered(sim);
        Assert.That(sim.Marble.Count, Is.EqualTo(30d).Within(0.001), "每回合首次之后不再触发");
        sim.Buffs.FireDestructionTriggered(sim);
        Assert.That(sim.Marble.Count, Is.EqualTo(30d).Within(0.001), "普通毁灭不触发 p1 的治疗毁灭钩子");

        sim.Buffs.FireTurnStart(sim);
        sim.Buffs.FireHealDestructionTriggered(sim);
        Assert.That(sim.Marble.Count, Is.EqualTo(60d).Within(0.001), "新回合重新计数");
    }

    [Test]
    public void Bat_swarm_heal_destruction_triggers_p1_extra_destruction_once_per_turn()
    {
        using var sim = NewSimulation(["dracula_bat_swarm"]);
        sim.Marble.ResetBoard(Array.Empty<MarblePegDefinition>());
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p1");

        Mark(sim, 0);

        Assert.That(sim.Marble.HealCount, Is.EqualTo(20d).Within(0.001));
        Assert.That(sim.Marble.Count, Is.EqualTo(30d).Within(0.001), "p1 追加毁灭 30");

        sim.Buffs.FireHealDestructionTriggered(sim);
        Assert.That(sim.Marble.Count, Is.EqualTo(30d).Within(0.001), "同一回合第二次治疗毁灭不再追加毁灭");
    }

    [Test]
    public void Passive_p3_grants_progress_at_wave_start_and_every_eight_turns()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p3");

        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 0, 1, 2 }),
            "自身 +2；红元素队友 +1；龙/恶魔队友各 +1（可叠加）；蓝色人类 +0");

        sim.IncrementTurnsIntoWave();
        sim.Buffs.FireTurnStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 0, 1, 2 }), "第 1 回合不触发");

        for (var i = 0; i < 7; i++)
            sim.IncrementTurnsIntoWave();
        sim.Buffs.FireTurnStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 4, 0, 2, 4 }), "第 8 回合再次触发");
    }

    [Test]
    public void Passive_p2_fires_bottom_left_thin_pink_laser_and_applies_heal_aura_to_allies()
    {
        using var sim = NewSimulation();
        var chars = sim.PlayerTeam.Characters;
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p2");

        Assert.That(chars.All(c => c.Buffs.Find("dracula_p2_heal_aura") is not null), Is.True);
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.HealingDealtScale)) < 0.001f), Is.True);

        sim.Marble.ResetBoard(Array.Empty<MarblePegDefinition>());
        sim.Presentation.Clear();
        sim.Buffs.FireMarbleLaunched(sim);
        var laser = LaserEvents(sim).Single();
        Assert.That(laser.Direction, Is.EqualTo(EMarbleLaserDirection.BottomLeft));
        Assert.That(laser.Width, Is.EqualTo(EMarbleLaserWidth.Thin));
        Assert.That(laser.Color, Is.EqualTo(MarbleColor.Pink));
    }

    [Test]
    public void Passive_p2_aura_scales_team_wide_pact_stacks_per_three_and_caps_at_half()
    {
        using var sim = NewSimulation();
        var chars = sim.PlayerTeam.Characters;
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p2");

        sim.Buffs.Apply(sim, Player(0), "dracula_crimson_pact");
        sim.Buffs.Apply(sim, Player(0), "dracula_crimson_pact");
        sim.Buffs.Apply(sim, Player(1), "dracula_crimson_pact");

        Assert.That(sim.PlayerTeam.CountTeamBuffStacks("dracula_crimson_pact"), Is.EqualTo(3));
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.HealingDealtScale) - 0.25f) < 0.001f), Is.True,
            "teamWide 全队 3 层 = 1 档 +25%，每人各一份且不按人数翻倍");

        for (var i = 0; i < 3; i++)
            sim.Buffs.Apply(sim, Player(0), "dracula_crimson_pact");
        Assert.That(sim.PlayerTeam.CountTeamBuffStacks("dracula_crimson_pact"), Is.EqualTo(6));
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.HealingDealtScale) - 0.5f) < 0.001f), Is.True,
            "全队 6 层 = 2 档 +50%");

        // 其他队友继续叠加，全队总层数超过 6 层仍封顶 +50%。
        sim.Buffs.Apply(sim, Player(1), "dracula_crimson_pact");
        sim.Buffs.Apply(sim, Player(2), "dracula_crimson_pact");
        sim.Buffs.Apply(sim, Player(2), "dracula_crimson_pact");
        Assert.That(sim.PlayerTeam.CountTeamBuffStacks("dracula_crimson_pact"), Is.EqualTo(9));
        Assert.That(chars.All(c => Math.Abs(c.Asc.GetCurrentValue(AttributeIds.HealingDealtScale) - 0.5f) < 0.001f), Is.True,
            "cap 0.5 封顶");
    }

    [Test]
    public void Passive_p2_heal_aura_multiplies_team_heal_output()
    {
        using var sim = NewSimulation(["dracula_crimson_feast"]);
        var caster = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p2");
        for (var i = 0; i < 6; i++)
            sim.Buffs.Apply(sim, Player(), "dracula_crimson_pact");
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.HealingDealtScale), Is.EqualTo(0.5f).Within(0.001f));

        sim.PlayerTeam.ApplySharedDamage(500);
        Mark(sim, 0);

        // 回复量 6 + 6 层 × 2 = 18；(12 + 150% × 18) × (1 + 0.5) = 39 × 1.5 = 58.5。
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(558.5f).Within(0.01f));
    }

    [Test]
    public void Passive_p4_raises_crimson_pact_cap_from_six_to_ten()
    {
        using (var sim = NewSimulation())
        {
            var caster = sim.PlayerTeam.Characters[0];
            for (var i = 0; i < 12; i++)
                sim.Buffs.Apply(sim, Player(), "dracula_crimson_pact");
            Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(6), "默认上限 6 层");
        }

        using (var sim = NewSimulation())
        {
            var caster = sim.PlayerTeam.Characters[0];
            sim.Buffs.Apply(sim, Player(), "dracula_passive_p4");
            for (var i = 0; i < 12; i++)
                sim.Buffs.Apply(sim, Player(), "dracula_crimson_pact");
            Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(10), "2★ 被动提高上限至 10 层");
            Assert.That(caster.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(26f).Within(0.001f),
                "6 + 10 × 2 = 26");
            Assert.That(caster.Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(450f).Within(0.001f),
                "250 + 10 × 20 = 450");
        }

        using (var sim = NewSimulation())
        {
            var caster = sim.PlayerTeam.Characters[0];
            for (var i = 0; i < 8; i++)
                sim.Buffs.Apply(sim, Player(), "dracula_crimson_pact");
            Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(6));
            sim.Buffs.Apply(sim, Player(), "dracula_passive_p4");
            sim.Buffs.Apply(sim, Player(), "dracula_crimson_pact");
            Assert.That(caster.Buffs.Find("dracula_crimson_pact")!.Stacks, Is.EqualTo(7),
                "上限覆盖立即作用于已存在的层数");
        }
    }

    [Test]
    public void Passive_p4_grants_self_shield_on_destruction_and_heal_destruction_shared_cap_two_per_turn()
    {
        using var sim = NewSimulation();
        var caster = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p4");
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero);

        sim.Buffs.FireDestructionTriggered(sim);
        sim.Buffs.FireDestructionTriggered(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(32f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero, "护盾只给予自身");
        sim.Buffs.FireHealDestructionTriggered(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(32f).Within(0.001f),
            "两种毁灭共享 limitKey，同一回合合计最多 2 次");

        sim.Buffs.FireTurnStart(sim);
        sim.Buffs.FireHealDestructionTriggered(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(48f).Within(0.001f));
        sim.Buffs.FireDestructionTriggered(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(64f).Within(0.001f));
        sim.Buffs.FireHealDestructionTriggered(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(64f).Within(0.001f),
            "新回合第 3 次触发被拦截");
    }

    [Test]
    public void Passive_p1_extra_destruction_also_feeds_p4_shield_hook()
    {
        using var sim = NewSimulation();
        var caster = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p1");
        sim.Buffs.Apply(sim, Player(), "dracula_passive_p4");

        sim.Buffs.FireHealDestructionTriggered(sim);

        Assert.That(sim.Marble.Count, Is.EqualTo(30d).Within(0.001), "p1 追加普通毁灭 30");
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(32f).Within(0.001f),
            "p4 同时响应原始治疗毁灭与追加的普通毁灭（合计 2 次）");
    }

    private static CombatSimulation NewSimulation(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["dracula"];
        var identities = new[]
        {
            (EElement.Red, ERace.Dragon | ERace.Demon), // 0: Dracula
            (EElement.Blue, ERace.Human),               // 1: matches nothing
            (EElement.Red, ERace.Human),                // 2: Red
            (EElement.Green, ERace.Dragon | ERace.Demon), // 3: Dragon + Demon
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "dracula" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.HealPower] = 6,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: index == 0 ? cards?.Reverse().Select((id, number) => new CardRuntimeEntry(id, $"card-{number}")) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? def.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        var enemies = new[]
        {
            new EnemyUnit("e0", "slime", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 1000,
                [AttributeIds.Attack] = 0,
            }),
        };
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void Cast(CombatSimulation sim)
    {
        sim.PlayerTeam.Characters[0].GainSkillCounter(8);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Mark(CombatSimulation sim, int slot, IReadOnlyList<CombatTargetRef>? targets = null)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, targets ?? []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();

    private static MarbleLaserFiredEvent[] LaserEvents(CombatSimulation sim) =>
        sim.Presentation.Pending
            .OfType<MarbleFxEvent>()
            .Select(e => e.Event)
            .OfType<MarbleLaserFiredEvent>()
            .ToArray();
}
