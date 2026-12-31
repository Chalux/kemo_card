using System.Text;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Run.Ui.CombatUi;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CombatSkillValuePreviewTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    private static Dictionary<string, (string Zh, string En)> LoadCsv(string relativePath)
    {
        var path = TestRepoPaths.LocateFile(relativePath);
        var map = new Dictionary<string, (string Zh, string En)>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var cells = SplitCsvLine(line);
            if (cells.Count >= 3)
                map[cells[0]] = (cells[1], cells[2]);
        }

        return map;
    }

    private static Func<string, string> CreateTranslator(bool english = false)
    {
        var res = LoadCsv(Path.Combine("Resource", "Locale", "strings.csv"));
        var mod = LoadCsv(Path.Combine("Config", "mods", "base-game", "content", "translations", "strings.csv"));
        return key =>
        {
            if (mod.TryGetValue(key, out var modPair))
                return english ? modPair.En : modPair.Zh;
            if (res.TryGetValue(key, out var resPair))
                return english ? resPair.En : resPair.Zh;
            return key;
        };
    }

    private static List<string> SplitCsvLine(string line)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch != '"')
                    current.Append(ch);
                else if (i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                    inQuotes = false;
            }
            else if (ch == '"' && current.Length == 0)
                inQuotes = true;
            else if (ch == ',')
            {
                cells.Add(current.ToString());
                current.Clear();
            }
            else
                current.Append(ch);
        }

        cells.Add(current.ToString());
        return cells;
    }

    private static CombatSimulation BuildSim(
        string characterId,
        float attack = 20f,
        float healPower = 20f,
        int enemyMaxHp = 2000,
        float enemyDefense = 0f,
        bool applyPassives = true)
    {
        var bundle = BaseGameContent.Load();
        var def = bundle.Characters[characterId];
        var ch = CharacterBattleInstance.CreateForTests(
            characterId,
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = attack,
                [AttributeIds.HealPower] = healPower,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            skillCounterCap: 20,
            activeSkillChain: def.ActiveSkillChain,
            element: def.Element,
            race: def.Race,
            cSkillId: def.CSkillId);

        var sim = CombatSimulationTestBuilder.Create()
            .WithMutableBaseGameContent()
            .WithCharacters([ch])
            .WithSharedMaxHp(1000)
            .WithEnemies(2, maxHp: enemyMaxHp)
            .WithInitialPhase(ECombatPhase.Player)
            .WithSeed(20261219)
            .Build();
        sim.BeginNextTurn(incrementTurnsIntoWave: true);

        foreach (var enemy in sim.EnemyTeam.Enemies)
            enemy.Asc.SetBaseValue(AttributeIds.Defense, enemyDefense);

        if (applyPassives)
        {
            foreach (var p in def.Passives)
                sim.Buffs.Apply(sim, Player(0), p.BuffId);
        }

        return sim;
    }

    [TestCase(false, "敌方单体6+50%攻击力点红元素伤害，同时视为技能伤害。", "自身3回合[+12攻击力]，己方全体1回合[获得额外2颗红元素弹珠]。", "队伍恢复6+50%回复量点生命。", "获得3个黄充能球；队伍回复24+200%回复量的生命。")]
    [TestCase(true, "Deal 6 + 50% Attack Red damage to one enemy; also counts as Skill damage.", "Self gains [+12 Attack] for 3 turns; all allies gain [2 extra Red marbles] for 1 turn.", "Heal the team for 6 + 50% Heal Power.", "Gain 3 Yellow Charge Orbs; heal the team for 24 + 200% Heal Power.")]
    public void Out_of_combat_expands_formula_placeholders_and_preserves_plain_text(
        bool english,
        string expectedFang,
        string expectedTomb,
        string expectedSouthern,
        string expectedCentaur)
    {
        using var sim = BuildSim("anubis", applyPassives: false);
        var store = sim.Definitions.Store;
        var tr = CreateTranslator(english);
        SkillDto? ResolveSkill(string id) => store.TryGetSkill(id, out var skill) ? skill : null;

        Assert.That(CardDescBuilder.Build(store.Cards["anubis_underworld_fang"], ResolveSkill, tr, store),
            Is.EqualTo(expectedFang));
        Assert.That(ActiveSkillTextBuilder.ResolveTiers(
            store.Characters["anubis"].ActiveSkillChain.Select(t => (t.SkillId, t.Cooldown)),
            ResolveSkill, tr, store)[0].Description,
            Is.EqualTo(expectedTomb));

        Assert.That(CardDescBuilder.Build(store.Cards["alpha_centauri_southern_light"], ResolveSkill, tr, store),
            Is.EqualTo(expectedSouthern));
        Assert.That(ActiveSkillTextBuilder.ResolveTiers(
            store.Characters["alpha_centauri"].ActiveSkillChain.Select(t => (t.SkillId, t.Cooldown)),
            ResolveSkill, tr, store)[0].Description,
            Is.EqualTo(expectedCentaur));

        // 嘉极无占位符，保持原样透传
        var kagiCard = store.Cards["kagi_ambush_preparation"];
        var kagiRaw = tr(store.Skills["kagi_ambush_preparation"].DescId);
        Assert.That(CardDescBuilder.Build(kagiCard, ResolveSkill, tr, store), Is.EqualTo(kagiRaw));
    }

    [Test]
    public void Anubis_fang_preview_handles_untargeted_buffs_single_target_debuffs_immunity_and_low_hp()
    {
        using var sim = BuildSim("anubis", attack: 20f, enemyMaxHp: 2000, enemyDefense: 4f, applyPassives: true);
        var store = sim.Definitions.Store;
        var tr = CreateTranslator(false);
        var card = store.Cards["anubis_underworld_fang"];
        var ch = sim.PlayerTeam.Characters[0];
        SkillDto? ResolveSkill(string id) => store.TryGetSkill(id, out var skill) ? skill : null;

        // 无目标（Attack=20，P4 +50% 技能伤）：(6 + 10) * 1.5 = 24
        var untargetedText = CardDescBuilder.Build(
            card, ResolveSkill, tr, store,
            CombatSkillValuePreview.CreateCardResolver(sim, 0, card));
        Assert.That(untargetedText, Does.Contain("24"));

        // 叠加卡牌增伤 +20% 与《冥神敕令》+8 攻击、+50% 技能伤：(6 + 14) * 2.2 = 44
        ch.Asc.SetBaseValue(AttributeIds.CardDamageDealtScale, 0.2f);
        ch.HandSlots[0].PlaceCard("anubis_underworld_decree", "decree_1");
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
        var buffedText = CardDescBuilder.Build(
            card, ResolveSkill, tr, store,
            CombatSkillValuePreview.CreateCardResolver(sim, 0, card));
        Assert.That(buffedText, Does.Contain("44"));

        // 单体瞄准敌方 0（防御 4 + 全伤易伤 25% + 技能易伤 30% + 卡牌易伤 10%）：
        // (6 + 14 - 4) * (1 + 0.2 + 0.5 + 0.5 + 0.25 + 0.3 + 0.1) = 16 * 2.85 = 45.6 -> 46
        var enemy0 = sim.EnemyTeam.Enemies[0];
        enemy0.Asc.SetBaseValue(AttributeIds.DamageTakenScale, 0.25f);
        enemy0.Asc.SetBaseValue(AttributeIds.SkillDamageTakenScale, 0.30f);
        enemy0.Asc.SetBaseValue(AttributeIds.CardDamageTakenScale, 0.10f);

        var entry = SkillPayloadInspector.CollectEntries(store, store.Skills["anubis_underworld_fang"])[0];
        var predicted = CombatSkillValuePreview.PreviewDamage(sim, 0, card, store.Skills["anubis_underworld_fang"], entry, target: Enemy(0));
        var aimedText = CardDescBuilder.Build(
            card, ResolveSkill, tr, store,
            CombatSkillValuePreview.CreateCardResolver(sim, 0, card, target: Enemy(0)));
        Assert.That(predicted, Is.EqualTo(46));
        Assert.That(aimedText, Does.Contain("46"));

        // 免疫伤害敌人 -> 0
        sim.Definitions.Store.BuffsMutable["test.immune_dmg"] = new BuffDto
        {
            Id = "test.immune_dmg",
            DurationType = EBuffDurationType.Permanent,
            Tags = [BuiltinBuffTags.TraitImmuneDamage],
        };
        sim.Buffs.Apply(sim, Enemy(1), "test.immune_dmg");
        var immunePredicted = CombatSkillValuePreview.PreviewDamage(
            sim, 0, card, store.Skills["anubis_underworld_fang"], entry, target: Enemy(1));
        Assert.That(immunePredicted, Is.EqualTo(0));

        // 残血敌人不被截断（剩余 5 血仍预览 46）
        enemy0.WriteHealth(5f);
        var lowHpPredicted = CombatSkillValuePreview.PreviewDamage(
            sim, 0, card, store.Skills["anubis_underworld_fang"], entry, target: Enemy(0));
        Assert.That(lowHpPredicted, Is.EqualTo(46));

        // 恢复血量并实际打出验证与预览一致
        enemy0.WriteHealth(2000f);
        ch.HandSlots[0].PlaceCard("anubis_underworld_fang", "fang_1");
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [Enemy(0)])).Success, Is.True);
        var actualLoss = 2000 - enemy0.CurrentHp;
        Assert.That(actualLoss, Is.EqualTo(predicted));
    }

    [Test]
    public void Anubis_active_preview_reflects_updated_buff_and_red_ball_text()
    {
        using var sim = BuildSim("anubis", attack: 20f, enemyMaxHp: 2000, enemyDefense: 0f, applyPassives: true);
        var store = sim.Definitions.Store;
        var tr = CreateTranslator(false);
        var ch = sim.PlayerTeam.Characters[0];
        SkillDto? ResolveSkill(string id) => store.TryGetSkill(id, out var s) ? s : null;

        var tipText = CombatActiveSkillTips.BuildTip(ch, ResolveSkill, tr, simulation: sim, characterIndex: 0, store: store);
        Assert.That(tipText, Does.Contain("+12攻击力"));
        Assert.That(tipText, Does.Contain("获得额外2颗红元素弹珠"));

        ch.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(ch.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(32f));
        Assert.That(ch.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls), Is.EqualTo(2f));
    }

    [Test]
    public void Alpha_centauri_heal_preview_matches_actual_healing()
    {
        using var sim = BuildSim("alpha_centauri", healPower: 20f, applyPassives: false);
        var store = sim.Definitions.Store;
        var tr = CreateTranslator(false);
        var ch = sim.PlayerTeam.Characters[0];
        ch.Asc.SetBaseValue(AttributeIds.HealingDealtScale, 0.25f);
        sim.PlayerTeam.ApplySharedDamage(200f);

        SkillDto? ResolveSkill(string id) => store.TryGetSkill(id, out var s) ? s : null;
        var slCard = store.Cards["alpha_centauri_southern_light"];
        var slSkill = store.Skills["alpha_centauri_southern_light"];
        var slEntry = SkillPayloadInspector.CollectEntries(store, slSkill)[0];
        // (22 + 20) * 1.25 = 52.5 -> 52（银行家舍入）
        var expectedSl = CombatSkillValuePreview.PreviewHeal(sim, 0, slSkill, slEntry);
        var slText = CardDescBuilder.Build(slCard, ResolveSkill, tr, store,
            CombatSkillValuePreview.CreateCardResolver(sim, 0, slCard));
        Assert.That(slText, Does.Contain(expectedSl.ToString()));

        var hpBefore = sim.PlayerTeam.SharedHpExact;
        ch.HandSlots[0].PlaceCard("alpha_centauri_southern_light", "sl_1");
        Assert.That(sim.TryApply(new PlayCardCommand(0, 0, [])).Success, Is.True);
        var actualSl = (int)MathF.Round(sim.PlayerTeam.SharedHpExact - hpBefore);
        Assert.That(actualSl, Is.EqualTo(expectedSl));

        // 主动技《半人马座α》：(45 + 1.5 * 20) * 1.25 = 93.75 -> 94
        var acSkill = store.Skills["alpha_centauri_centaur_alpha"];
        var acEntry = SkillPayloadInspector.CollectEntries(store, acSkill)[0];
        var expectedAc = CombatSkillValuePreview.PreviewHeal(sim, 0, acSkill, acEntry);
        var acTip = CombatActiveSkillTips.BuildTip(ch, ResolveSkill, tr, simulation: sim, characterIndex: 0, store: store);
        Assert.That(acTip, Does.Contain(expectedAc.ToString()));

        hpBefore = sim.PlayerTeam.SharedHpExact;
        ch.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        var actualAc = (int)MathF.Round(sim.PlayerTeam.SharedHpExact - hpBefore);
        Assert.That(actualAc, Is.EqualTo(expectedAc));
    }

    private static AttributeModifierDefDto AttackMod(float amount) => new()
    {
        AttributeId = AttributeIds.Attack,
        Operation = EAttributeModifierOp.Add,
        Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = amount },
    };

    [Test]
    public void Preview_honors_explicit_damage_category_declared_on_action()
    {
        using var sim = BuildSim("anubis", attack: 20f, applyPassives: false);
        var store = sim.Definitions.Store;
        var ch = sim.PlayerTeam.Characters[0];
        ch.Asc.SetBaseValue(AttributeIds.CounterDamageDealtScale, 0.5f);
        ch.Asc.SetBaseValue(AttributeIds.SkillDamageDealtScale, 2.0f);

        store.SkillActionsMutable["test.counter_hit"] = new SkillActionDto
        {
            Id = "test.counter_hit",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new()
            {
                ["gameplayEffectId"] = "red_damage",
                ["Amount"] = 10,
                ["attackScale"] = 0,
                ["category"] = "Counter",
            },
        };
        store.SkillsMutable["test.counter_skill"] = new SkillDto
        {
            Id = "test.counter_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.counter_hit" }],
        };
        var counterSkill = store.Skills["test.counter_skill"];
        var counterEntry = SkillPayloadInspector.CollectEntries(store, counterSkill)[0];

        // 主动技上下文（card = null）显式声明 Counter：10 * (1 + 0.5) = 15（误用 Skill 会是 30）
        Assert.That(
            CombatSkillValuePreview.PreviewDamage(sim, 0, null, counterSkill, counterEntry),
            Is.EqualTo(15));

        store.SkillActionsMutable["test.skill_hit"] = new SkillActionDto
        {
            Id = "test.skill_hit",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new()
            {
                ["gameplayEffectId"] = "red_damage",
                ["Amount"] = 10,
                ["attackScale"] = 0,
                ["category"] = "Skill",
            },
        };
        store.SkillsMutable["test.skill_skill"] = new SkillDto
        {
            Id = "test.skill_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.skill_hit" }],
        };
        var skillSkill = store.Skills["test.skill_skill"];
        var skillEntry = SkillPayloadInspector.CollectEntries(store, skillSkill)[0];
        var card = store.Cards["anubis_underworld_fang"];

        // 卡牌上下文显式声明 Skill：10 * (1 + 2.0) = 30（误用 Card 会是 10）
        Assert.That(
            CombatSkillValuePreview.PreviewDamage(sim, 0, card, skillSkill, skillEntry),
            Is.EqualTo(30));
    }

    [Test]
    public void Preview_applies_attack_attribute_override_even_for_elemental_damage()
    {
        using var sim = BuildSim("anubis", attack: 20f, healPower: 50f, applyPassives: false);
        var store = sim.Definitions.Store;
        store.GameplayEffectsMutable["test.elemental_heal"] = new GameplayEffectDefDto
        {
            Id = "test.elemental_heal",
            DurationPolicy = EDurationPolicy.Instant,
            Executions =
            [
                new ExecutionDefDto
                {
                    Kind = "Damage",
                    DamageType = "Elemental",
                    Element = "Red",
                    AttackScale = 1f,
                    AttackAttribute = AttributeIds.HealPower,
                },
            ],
        };
        store.SkillActionsMutable["test.elemental_heal_hit"] = new SkillActionDto
        {
            Id = "test.elemental_heal_hit",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new()
            {
                ["gameplayEffectId"] = "test.elemental_heal",
                ["Amount"] = 10,
                ["attackScale"] = 1,
            },
        };
        store.SkillsMutable["test.elemental_heal_skill"] = new SkillDto
        {
            Id = "test.elemental_heal_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.elemental_heal_hit" }],
        };
        var skill = store.Skills["test.elemental_heal_skill"];
        var entry = SkillPayloadInspector.CollectEntries(store, skill)[0];

        // 10 + 50 (HealPower) = 60；Elemental 默认不吃攻击力，但显式 attackAttribute 仍计入。
        Assert.That(
            CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entry),
            Is.EqualTo(60));
    }

    [Test]
    public void Out_of_combat_formula_uses_attack_attribute_and_detonate_params()
    {
        using var sim = BuildSim("anubis", applyPassives: false);
        var store = sim.Definitions.Store;
        var tr = CreateTranslator(false);

        store.SkillActionsMutable["test.heal_power_hit"] = new SkillActionDto
        {
            Id = "test.heal_power_hit",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new()
            {
                ["gameplayEffectId"] = "blue_hp_damage",
                ["Amount"] = 40,
                ["attackScale"] = 1.5,
            },
        };
        store.SkillsMutable["test.heal_power_skill"] = new SkillDto
        {
            Id = "test.heal_power_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.heal_power_hit" }],
        };
        Assert.That(
            SkillDescFormatter.Format(store.Skills["test.heal_power_skill"], "造成 {dmg} 点伤害", tr, store),
            Is.EqualTo("造成 40+150%回复量 点伤害"));

        store.SkillActionsMutable["test.def_hit"] = new SkillActionDto
        {
            Id = "test.def_hit",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new()
            {
                ["gameplayEffectId"] = "green_def_damage",
                ["Amount"] = 20,
                ["attackScale"] = 2.0,
            },
        };
        store.SkillsMutable["test.def_skill"] = new SkillDto
        {
            Id = "test.def_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.def_hit" }],
        };
        Assert.That(
            SkillDescFormatter.Format(store.Skills["test.def_skill"], "造成 {dmg} 点伤害", tr, store),
            Is.EqualTo("造成 20+200%防御力 点伤害"));

        store.SkillActionsMutable["test.detonate"] = new SkillActionDto
        {
            Id = "test.detonate",
            Kind = ESkillActionKind.DetonateBuff,
            Params = new()
            {
                ["buffId"] = "sagittarius_finale",
                ["damagePerStack"] = 12,
                ["attackScalePerStack"] = 0.5,
            },
        };
        store.SkillsMutable["test.detonate_skill"] = new SkillDto
        {
            Id = "test.detonate_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.detonate" }],
        };
        Assert.That(
            SkillDescFormatter.Format(store.Skills["test.detonate_skill"], "引爆 {dmg}", tr, store),
            Is.EqualTo("引爆 12+50%攻击力"));
    }

    [Test]
    public void Preview_preceding_buff_respects_refresh_stack_rule()
    {
        using var sim = BuildSim("anubis", attack: 20f, applyPassives: false);
        var store = sim.Definitions.Store;
        var ch = sim.PlayerTeam.Characters[0];

        store.BuffsMutable["test.refresh_atk"] = new BuffDto
        {
            Id = "test.refresh_atk",
            DurationType = EBuffDurationType.Turns,
            Duration = 2,
            StackRule = EBuffStackRule.Refresh,
            Modifiers = [AttackMod(10f)],
        };
        store.SkillActionsMutable["test.apply_refresh"] = new SkillActionDto
        {
            Id = "test.apply_refresh",
            Kind = ESkillActionKind.ApplyBuff,
            Params = new() { ["buffId"] = "test.refresh_atk", ["hookTargets"] = "self" },
        };
        store.SkillActionsMutable["test.refresh_strike"] = new SkillActionDto
        {
            Id = "test.refresh_strike",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = "red_damage", ["Amount"] = 0, ["attackScale"] = 1 },
        };
        store.SkillsMutable["test.refresh_skill"] = new SkillDto
        {
            Id = "test.refresh_skill",
            ActionRefs =
            [
                new SkillActionRefDto { ActionId = "test.apply_refresh" },
                new SkillActionRefDto { ActionId = "test.refresh_strike" },
            ],
        };

        sim.Buffs.Apply(sim, Player(0), "test.refresh_atk");
        Assert.That(ch.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(30f));
        var skill = store.Skills["test.refresh_skill"];
        var entry = SkillPayloadInspector.CollectEntries(store, skill)[0];

        // Refresh 只刷新时长，不重复注册修正：仍按 30 计，不是 40。
        Assert.That(CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entry), Is.EqualTo(30));
    }

    [Test]
    public void Preview_preceding_add_stack_buff_counts_delta_only_until_max_stacks()
    {
        using var sim = BuildSim("anubis", attack: 20f, applyPassives: false);
        var store = sim.Definitions.Store;
        var ch = sim.PlayerTeam.Characters[0];

        store.BuffsMutable["test.add_atk"] = new BuffDto
        {
            Id = "test.add_atk",
            DurationType = EBuffDurationType.Permanent,
            StackRule = EBuffStackRule.Add,
            MaxStacks = 2,
            Modifiers = [AttackMod(10f)],
        };
        store.SkillActionsMutable["test.apply_add"] = new SkillActionDto
        {
            Id = "test.apply_add",
            Kind = ESkillActionKind.ApplyBuff,
            Params = new() { ["buffId"] = "test.add_atk", ["hookTargets"] = "self" },
        };
        store.SkillActionsMutable["test.add_strike"] = new SkillActionDto
        {
            Id = "test.add_strike",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = "red_damage", ["Amount"] = 0, ["attackScale"] = 1 },
        };
        store.SkillsMutable["test.add_skill"] = new SkillDto
        {
            Id = "test.add_skill",
            ActionRefs =
            [
                new SkillActionRefDto { ActionId = "test.apply_add" },
                new SkillActionRefDto { ActionId = "test.add_strike" },
            ],
        };
        var skill = store.Skills["test.add_skill"];
        var entry = SkillPayloadInspector.CollectEntries(store, skill)[0];

        sim.Buffs.Apply(sim, Player(0), "test.add_atk");
        Assert.That(ch.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(30f));
        // 未满层：再叠 1 层后攻击 40。
        Assert.That(CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entry), Is.EqualTo(40));

        sim.Buffs.Apply(sim, Player(0), "test.add_atk");
        Assert.That(ch.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(40f));
        // 已满层：不再叠层，预览保持 40。
        Assert.That(CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entry), Is.EqualTo(40));
    }

    [Test]
    public void Preview_preceding_add_debuff_does_not_double_count_per_enemy_debuff_bonus()
    {
        using var sim = BuildSim("anubis", attack: 20f, applyPassives: false);
        var store = sim.Definitions.Store;

        store.BuffsMutable["test.stack_debuff"] = new BuffDto
        {
            Id = "test.stack_debuff",
            DurationType = EBuffDurationType.Permanent,
            StackRule = EBuffStackRule.Add,
            MaxStacks = 3,
            Tags = ["debuff"],
        };
        store.SkillActionsMutable["test.apply_debuff"] = new SkillActionDto
        {
            Id = "test.apply_debuff",
            Kind = ESkillActionKind.ApplyBuff,
            Params = new() { ["buffId"] = "test.stack_debuff", ["hookTargets"] = "allEnemies" },
        };
        store.SkillActionsMutable["test.debuff_hit"] = new SkillActionDto
        {
            Id = "test.debuff_hit",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new()
            {
                ["gameplayEffectId"] = "red_damage",
                ["Amount"] = 10,
                ["attackScale"] = 0,
                ["perEnemyDebuffBonus"] = 0.5f,
            },
        };
        store.SkillsMutable["test.debuff_skill"] = new SkillDto
        {
            Id = "test.debuff_skill",
            ActionRefs =
            [
                new SkillActionRefDto { ActionId = "test.apply_debuff" },
                new SkillActionRefDto { ActionId = "test.debuff_hit" },
            ],
        };

        sim.Buffs.Apply(sim, Enemy(0), "test.stack_debuff");
        var skill = store.Skills["test.debuff_skill"];
        var entry = SkillPayloadInspector.CollectEntries(store, skill)[0];

        // 敌方已有 1 个 debuff 实例；前置 Add 只叠层不新建实例 → 仍按 1 个计：10 * (1 + 0.5) = 15。
        Assert.That(
            CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entry, target: Enemy(0)),
            Is.EqualTo(15));
    }

    [Test]
    public void Preview_detonate_buff_entry_matches_stack_formula()
    {
        using var sim = BuildSim("anubis", attack: 20f, enemyMaxHp: 2000, applyPassives: false);
        var store = sim.Definitions.Store;

        store.BuffsMutable["test.dot"] = new BuffDto
        {
            Id = "test.dot",
            DurationType = EBuffDurationType.Permanent,
            StackRule = EBuffStackRule.Add,
            MaxStacks = 3,
            Tags = [BuiltinBuffTags.Dot],
        };
        store.SkillActionsMutable["test.detonate"] = new SkillActionDto
        {
            Id = "test.detonate",
            Kind = ESkillActionKind.DetonateBuff,
            Params = new()
            {
                ["buffId"] = "test.dot",
                ["damagePerStack"] = 10,
                ["attackScalePerStack"] = 0.5,
                ["damageKind"] = "Elemental",
                ["element"] = "Green",
                ["consume"] = false,
            },
        };
        store.SkillsMutable["test.detonate_skill"] = new SkillDto
        {
            Id = "test.detonate_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.detonate" }],
        };

        sim.Buffs.Apply(sim, Enemy(0), "test.dot");
        sim.Buffs.Apply(sim, Enemy(0), "test.dot");
        var skill = store.Skills["test.detonate_skill"];
        var entries = SkillPayloadInspector.CollectEntries(store, skill);
        Assert.That(entries, Has.Count.EqualTo(1));
        Assert.That(entries[0].IsDetonate, Is.True);

        // 2 层 × (10 + 0.5 × 20) = 40。
        Assert.That(
            CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entries[0], target: Enemy(0)),
            Is.EqualTo(40));
        // 无目标时按 0 层基础部分（未声明 flatDamage/baseAttackScale）→ 0。
        Assert.That(
            CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entries[0]),
            Is.EqualTo(0));
    }

    [Test]
    public void Inspector_does_not_leak_chain_container_params_to_children()
    {
        using var sim = BuildSim("anubis", applyPassives: false);
        var store = sim.Definitions.Store;
        store.SkillActionsMutable["test.child_hit"] = new SkillActionDto
        {
            Id = "test.child_hit",
            Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = "red_damage", ["Amount"] = 20, ["attackScale"] = 0 },
        };
        store.SkillActionsMutable["test.chain"] = new SkillActionDto
        {
            Id = "test.chain",
            Kind = ESkillActionKind.ChainActions,
            Params = new() { ["Amount"] = 10 },
            ActionRefs = [new SkillActionRefDto { ActionId = "test.child_hit" }],
        };
        store.SkillsMutable["test.chain_skill"] = new SkillDto
        {
            Id = "test.chain_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.chain" }],
        };
        var skill = store.Skills["test.chain_skill"];
        var entry = SkillPayloadInspector.CollectEntries(store, skill)[0];

        Assert.That(Convert.ToSingle(entry.Params["Amount"]), Is.EqualTo(20f), "链容器参数不得覆盖子动作参数");
        Assert.That(CombatSkillValuePreview.PreviewDamage(sim, 0, null, skill, entry), Is.EqualTo(20));
    }

    private static SkillActionDto Action(string id, ESkillActionKind kind, Dictionary<string, object>? parameters = null) =>
        new() { Id = id, Kind = kind, Params = parameters };

    private static Dictionary<string, float> CharacterAttrs(float maxHealth = 250f, float attack = 20f) => new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = maxHealth,
        [AttributeIds.Attack] = attack,
        [AttributeIds.MaxEnergy] = 10f,
        [AttributeIds.InitialEnergy] = 10f,
    };

    [Test]
    public void C_skill_attack_scale_adds_c_count_times_buff_stacks_times_per_stack_and_preview_matches()
    {
        var might = new BuffDto
        {
            Id = "test.might",
            MaxStacks = 12,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        var cAction = Action("test.c_dmg", ESkillActionKind.ApplyGameplayEffect, new Dictionary<string, object>
        {
            ["gameplayEffectId"] = "test.blue_c_damage",
            ["Amount"] = 0,
            ["attackScale"] = 0,
            ["perCCountAttackScale"] = 0.1f,
            ["scaleBuffId"] = "test.might",
            ["perCCountPerBuffStackAttackScale"] = 0.01f,
            ["category"] = "CSkill",
            ["extraCategories"] = new List<object> { "Skill" },
        });
        var cSkill = new SkillDto
        {
            Id = "test.c_skill",
            ActionRefs = [new SkillActionRefDto { ActionId = "test.c_dmg" }],
            Tags = ["c_skill"],
        };
        var cDamage = new GameplayEffectDefDto
        {
            Id = "test.blue_c_damage",
            DurationPolicy = EDurationPolicy.Instant,
            Executions =
            [
                new ExecutionDefDto
                {
                    Kind = "Damage",
                    DamageType = "Physical",
                    Element = "Blue",
                    AttackScale = 0f,
                },
            ],
        };

        var cCharacter = CharacterBattleInstance.CreateForTests(
            "c0", CharacterAttrs(250f, 20f), skillCounterCap: 20, cSkillId: cSkill.Id);
        using var cSim = CombatSimulationTestBuilder.Create()
            .WithCharacters(cCharacter)
            .WithSharedMaxHp(250)
            .WithEnemies(1, maxHp: 2000)
            .WithBuff(might)
            .WithSkill(cSkill)
            .WithSkillAction(cAction)
            .WithGameplayEffect(cDamage)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();

        for (var i = 0; i < 3; i++)
            cSim.Buffs.Apply(cSim, Player(0), might.Id);

        var entries = SkillPayloadInspector.CollectEntries(cSim.Definitions.Store, cSkill);
        var entry = entries.Single(e => e.Kind == ESkillValueKind.Damage);
        using (cSim.EnterCSkillContext(10, 1f))
        {
            // (10% + 1% × 3 层) × C-Count 10 = 1.30 → 攻击 20 × 1.30 = 26
            Assert.That(CombatSkillValuePreview.PreviewDamage(cSim, 0, null, cSkill, entry, target: Enemy(0)),
                Is.EqualTo(26));
        }

        cSim.Marble.AddCCount(0, 10);
        cSim.NormalAttacks.SettleMarblePhase(cSim);
        Assert.That(cSim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 26f).Within(0.05f),
            "实际 C 技结算与预览同口径");
    }
}