using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Ui.CombatUi;
using KemoCard.Ui.Tests.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

/// <summary>
/// Phase 4 Run 共享修饰、开战执行序、战斗去重账本与敌方嘲讽标记回归测试（T10–T11）。
/// </summary>
[TestFixture]
public sealed class Phase4RunAndPresentationAlignmentTests
{
    [Test]
    public void BattleStart_runs_passives_then_shared_modifiers_then_relics_then_freezes_shared_hp()
    {
        var order = new List<string>();
        var passiveBuff = new BuffDto
        {
            Id = "buff.passive_order",
            DurationType = EBuffDurationType.Permanent,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.MaxHealth,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 20f },
                },
            ],
            Hooks = new BuffEffectHooksDto
            {
                OnApply = [new EffectRefDto { EffectId = "eff.record_passive" }],
            },
        };
        var effPassive = new EffectDto { Id = "eff.record_passive", Kind = EEffectKind.ExecuteScript, ScriptPath = "s.lua", ScriptEntry = "passive" };
        var effMod = new EffectDto { Id = "eff.record_mod", Kind = EEffectKind.ExecuteScript, ScriptPath = "s.lua", ScriptEntry = "mod" };
        var effRelic = new EffectDto { Id = "eff.record_relic", Kind = EEffectKind.ExecuteScript, ScriptPath = "s.lua", ScriptEntry = "relic" };
        var skillMod = new SkillDto { Id = "skill.mod", EffectRefs = [new EffectRefDto { EffectId = effMod.Id }] };
        var skillRelic = new SkillDto { Id = "skill.relic", EffectRefs = [new EffectRefDto { EffectId = effRelic.Id }] };
        var relic = new ItemDto
        {
            Id = "item.relic_order",
            Kind = EItemKind.Relic,
            BattleStartSkillRefs = [new SkillRefDto { SkillId = skillRelic.Id }],
        };

        var bundle = new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with
        {
            Effects = new Dictionary<string, EffectDto>(StringComparer.Ordinal)
            {
                [effPassive.Id] = effPassive,
                [effMod.Id] = effMod,
                [effRelic.Id] = effRelic,
            },
            Buffs = new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [passiveBuff.Id] = passiveBuff },
            Skills = new Dictionary<string, SkillDto>(StringComparer.Ordinal)
            {
                [skillMod.Id] = skillMod,
                [skillRelic.Id] = skillRelic,
            },
            Items = new Dictionary<string, ItemDto>(StringComparer.Ordinal) { [relic.Id] = relic },
        });
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out _);

        var character = CharacterBattleInstance.CreateForTests("c0", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.MaxEnergy] = 5f,
            [AttributeIds.InitialEnergy] = 3f,
        });
        var host = new RecordingScriptHost(entry => order.Add(entry));
        using var sim = new CombatSimulation(
            new PlayerTeamState([character], sharedMaxHp: 100),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 50)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.BattleStart,
            scriptHost: host,
            battleStartSkills: [new BattleStartSkillEntry(skillMod.Id, -1)],
            initialBuffs: [new BattleStartBuffEntry(0, passiveBuff.Id)]);
        sim.Items.Restore([relic.Id], []);

        sim.RunBattleStart();

        Assert.That(order, Is.EqualTo(new[] { "passive", "mod", "relic" }),
            "开战管线必须严格按 被动(InitialBuffs) → 共享修饰(BattleStartSkills) → 遗物(Relics) 顺序执行");
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(120));
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(120), "全部开战加成后统一冻结补满 SharedHp");
    }

    [Test]
    public void Shared_modifiers_inject_into_battle_decrement_on_victory_and_restore_on_defeat()
    {
        var modBuff = new BuffDto
        {
            Id = "buff.shared_mod_bonus",
            DurationType = EBuffDurationType.Permanent,
            ApplyScope = EBuffApplyScope.AllAllies,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.PhysicalAttack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 15f },
                },
            ],
        };
        var applyEff = new EffectDto
        {
            Id = "eff.shared_mod",
            Kind = EEffectKind.ApplyBuff,
            Params = new() { ["buffId"] = modBuff.Id },
        };
        var modSkill = new SkillDto
        {
            Id = "skill.shared_mod",
            TargetOverride = new TargetSpecDto { Side = ETargetSide.Self, Scope = ETargetScope.All },
            EffectRefs = [new EffectRefDto { EffectId = applyEff.Id }],
        };
        var noopSkill = new SkillDto { Id = "skill.noop" };
        var card = new CardDto
        {
            Id = "card.strike",
            DisplayNameId = "card.strike",
            Cost = 1,
            Stats = new CardStatBlockDto { HpCap = 10 },
        };
        var enemy = new EnemyDto { Id = "enemy.slime", DisplayNameId = "enemy.slime", MaxHp = 50, SkillRefs = [new SkillRefDto { SkillId = noopSkill.Id }] };
        var battle = new BattleDto
        {
            Id = "battle_r1",
            DisplayNameId = "battle_r1",
            Waves = [new BattleWaveDto { EnemySpawns = [new EnemySpawnDto { EnemyId = enemy.Id, Count = 1 }] }],
        };
        var bundle = new ModContentBundle("test.mod", ModDefinitionsBundle.Empty with
        {
            Attributes = new Dictionary<string, AttributeDefDto>(StringComparer.Ordinal)
            {
                [AttributeIds.MaxHealth] = new() { Id = AttributeIds.MaxHealth, DefaultBase = 0f, AllowNegative = false },
                [AttributeIds.Health] = new() { Id = AttributeIds.Health, DefaultBase = 0f, AllowNegative = false },
                [AttributeIds.PhysicalAttack] = new() { Id = AttributeIds.PhysicalAttack, DefaultBase = 0f, AllowNegative = true },
                [AttributeIds.MaxEnergy] = new() { Id = AttributeIds.MaxEnergy, DefaultBase = 5f, AllowNegative = false },
                [AttributeIds.InitialEnergy] = new() { Id = AttributeIds.InitialEnergy, DefaultBase = 3f, AllowNegative = false },
            },
            Cards = new Dictionary<string, CardDto>(StringComparer.Ordinal) { [card.Id] = card },
            Effects = new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [applyEff.Id] = applyEff },
            Buffs = new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [modBuff.Id] = modBuff },
            Skills = new Dictionary<string, SkillDto>(StringComparer.Ordinal)
            {
                [modSkill.Id] = modSkill,
                [noopSkill.Id] = noopSkill,
            },
            Enemies = new Dictionary<string, EnemyDto>(StringComparer.Ordinal) { [enemy.Id] = enemy },
            Battles = new Dictionary<string, BattleDto>(StringComparer.Ordinal) { [battle.Id] = battle },
        });
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([bundle], out _);

        using var controller = new RunController(new RunMod());
        controller.CreateRun("story_test", new HostRng(100, "run"), []);
        for (var i = 0; i < RunConstants.SlotCount; i++)
        {
            var charDef = new CharacterDto
            {
                Id = $"hero_{i}",
                DisplayNameId = $"hero_{i}",
                MaxEnergy = 5,
                InitialEnergy = 3,
                Cards = [card.Id],
            };
            var inst = new CharacterInstance(charDef, $"inst_{i}");
            controller.AddToCharacterPool(inst);
            controller.SetActiveCharacter(i, i);
        }

        controller.State.AddSharedModifier(new RunSharedModifierDto { SkillId = modSkill.Id, Charges = 0 }); // 常驻
        controller.State.AddSharedModifier(new RunSharedModifierDto { SkillId = noopSkill.Id, Charges = 1 }); // 1 次消耗
        controller.State.AddSharedModifier(new RunSharedModifierDto { SkillId = noopSkill.Id, Charges = 2 }); // 2 次消耗

        // 开战验证共享修饰生效，随后战败回滚验证次数完整恢复。
        var sim1 = controller.StartBattle(registry, new HostRng(100, "b1"), 100, battle.Id);
        // 1 张卡提供 1 物攻 + 共享修饰 +15 物攻 = 16。
        Assert.That(sim1.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.PhysicalAttack), Is.GreaterThanOrEqualTo(15f),
            "Run 共享修饰应在 StartBattle 时作为 battleStartSkills 注入生效");
        Assert.That(controller.EndBattle(won: false), Is.True);
        Assert.That(controller.State.SharedModifiers.Select(m => m.Charges).ToArray(), Is.EqualTo(new[] { 0, 1, 2 }),
            "战败回滚后消耗型修饰次数必须完整恢复");

        // 再次开战并胜利：常驻保留，1 次移除，2 次减为 1，同时写入 TurnsUsed 与 ExperiencedBattles。
        _ = controller.StartBattle(registry, new HostRng(100, "b2"), 100, battle.Id);
        controller.EndBattle(won: true);
        Assert.That(controller.State.SharedModifiers.Select(m => m.Charges).ToArray(), Is.EqualTo(new[] { 0, 1 }),
            "胜利后 Charges==1 移除、Charges==2 减为 1、Charges<=0 常驻不变");
        Assert.That(controller.State.BattleHistory.Single().TurnsUsed, Is.GreaterThanOrEqualTo(1));
        Assert.That(controller.State.ExperiencedBattles, Does.Contain(battle.Id));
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

    [Test]
    public void Enemy_taunt_marks_follow_negative_taunt_policy_and_skip_dead_enemies()
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        var player = CharacterBattleInstance.CreateForTests("c0", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
        });
        var e0 = new EnemyUnit("e0", "slime", 50);
        var e1 = new EnemyUnit("e1", "slime", 50);
        var e2 = new EnemyUnit("e2", "slime", 50);
        e1.Asc.SetBaseValue(AttributeIds.Taunt, -2f);
        e2.ApplyDamage(50);

        using var sim = new CombatSimulation(
            new PlayerTeamState([player], 100),
            new EnemyTeamState([e0, e1, e2]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player);

        var marks = CombatTauntMarks.ResolveEnemies(sim);
        Assert.That(marks, Is.EqualTo(new[] { true, false, false }),
            "存活敌人嘲讽为 [0, -2] 且 2 号已阵亡时，仅 0 号亮起敌方嘲讽准星");
    }

    private sealed class RecordingScriptHost(Action<string> onCall) : IContentEffectScriptHost
    {
        public bool TryExecute(
            string modId,
            string scriptPath,
            string entryFunction,
            IReadOnlyDictionary<string, object>? context,
            out IReadOnlyList<Dictionary<string, object>> proposedEffects)
        {
            onCall(entryFunction);
            proposedEffects = [];
            return true;
        }
    }
}