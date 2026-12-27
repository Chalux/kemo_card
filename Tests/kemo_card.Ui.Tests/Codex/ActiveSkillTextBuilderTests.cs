using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Global.Ui;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

/// <summary>
/// 角色主动技的展示文案口径：名称 + 蓄力门槛（技能 N，按各档 <c>cooldown</c> 累计）+ 描述；
/// 角色详情、只读卡组界面左栏与角色悬停摘要共用同一拼接口径。
/// </summary>
[TestFixture]
public sealed class ActiveSkillTextBuilderTests
{
    private static string Translate(string key) => key switch
    {
        "UI_CHARACTER_ACTIVE_SKILL_TITLE" => "主动技",
        "UI_CHARACTER_ACTIVE_SKILL_THRESHOLD" => "（技能 {0}）",
        "UI_CHARACTER_C_SKILL_TITLE" => "C技",
        "skill.glacial.name" => "冰川溢出",
        "skill.glacial.desc" => "自身 3 回合物理攻击 +6。",
        "skill.c.name" => "双星光辉",
        "skill.c.desc" => "回复队伍生命。",
        _ => key,
    };

    private static SkillDto Skill(string id) => new()
    {
        Id = id,
        DisplayNameId = $"{id}.name",
        DescId = $"{id}.desc",
    };

    [Test]
    public void Entry_formats_present_sections_and_omits_absent_ones()
    {
        Assert.That(
            ActiveSkillTextBuilder.Entry("冰川溢出", 8, "自身 3 回合物理攻击 +6。", Translate),
            Is.EqualTo("[font_size=16]冰川溢出[/font_size]（技能 8）\n自身 3 回合物理攻击 +6。"));
        Assert.That(ActiveSkillTextBuilder.Entry("", 0, "描述", Translate), Is.EqualTo("描述"));
        Assert.That(
            ActiveSkillTextBuilder.Entry("冰川溢出", 8, "", Translate),
            Is.EqualTo("[font_size=16]冰川溢出[/font_size]（技能 8）"));
    }

    [Test]
    public void Entries_accumulate_cooldowns_across_tiers()
    {
        var character = new CharacterDto
        {
            ActiveSkillChain =
            [
                new ActiveSkillChainEntryDto { SkillId = "s1", Cooldown = 6 },
                new ActiveSkillChainEntryDto { SkillId = "s2", Cooldown = 4 },
                new ActiveSkillChainEntryDto { SkillId = "s3", Cooldown = 6 },
            ],
        };

        var entries = ActiveSkillTextBuilder.Entries(character, Skill, Translate);

        Assert.That(entries, Has.Count.EqualTo(3));
        Assert.That(entries[0], Does.StartWith("[font_size=16]s1.name[/font_size]（技能 6）"));
        Assert.That(entries[1], Does.StartWith("[font_size=16]s2.name[/font_size]（技能 10）"), "第二档门槛 = 6 + 4");
        Assert.That(entries[2], Does.StartWith("[font_size=16]s3.name[/font_size]（技能 16）"), "第三档门槛 = 6 + 4 + 6");
    }

    [Test]
    public void Entries_skip_unresolved_tier_but_keep_accumulating_threshold()
    {
        var character = new CharacterDto
        {
            ActiveSkillChain =
            [
                new ActiveSkillChainEntryDto { SkillId = "missing", Cooldown = 5 },
                new ActiveSkillChainEntryDto { SkillId = "s2", Cooldown = 5 },
            ],
        };

        var entries = ActiveSkillTextBuilder.Entries(
            character,
            id => id == "s2" ? Skill(id) : null,
            Translate);

        Assert.That(entries, Has.Count.EqualTo(1));
        Assert.That(entries[0], Does.StartWith("[font_size=16]s2.name[/font_size]（技能 10）"), "解析不到的档位仍累计门槛");
    }

    [Test]
    public void Block_includes_section_title_and_entries()
    {
        var character = new CharacterDto
        {
            ActiveSkillChain = [new ActiveSkillChainEntryDto { SkillId = "glacial", Cooldown = 8 }],
        };

        var block = ActiveSkillTextBuilder.Block(
            character,
            id => id == "glacial" ? Skill("skill.glacial") : null,
            Translate);

        Assert.That(
            block,
            Is.EqualTo("[b]主动技[/b]\n[font_size=16]冰川溢出[/font_size]（技能 8）\n自身 3 回合物理攻击 +6。"));
    }

    [Test]
    public void Empty_chain_yields_empty_entries_and_block()
    {
        var character = new CharacterDto();
        Assert.That(ActiveSkillTextBuilder.Entries(character, _ => null, Translate), Is.Empty);
        Assert.That(ActiveSkillTextBuilder.Block(character, _ => null, Translate), Is.Empty);
    }

    [Test]
    public void CSkillBlock_formats_valid_c_skill_and_returns_empty_when_missing()
    {
        var character = new CharacterDto { CSkillId = "c" };
        var block = ActiveSkillTextBuilder.CSkillBlock(
            character,
            id => id == "c" ? Skill("skill.c") : null,
            Translate);
        Assert.That(block, Is.EqualTo("[b]C技[/b]\n回复队伍生命。"));

        Assert.That(ActiveSkillTextBuilder.CSkillBlock(new CharacterDto(), _ => null, Translate), Is.Empty);
        Assert.That(ActiveSkillTextBuilder.CSkillBlock(character, _ => null, Translate), Is.Empty);
    }

    [Test]
    public void CharacterSkillsBlock_combines_active_and_c_skill_blocks()
    {
        SkillDto? Resolve(string id) => id switch
        {
            "glacial" => Skill("skill.glacial"),
            "c" => Skill("skill.c"),
            _ => null,
        };

        var both = new CharacterDto
        {
            ActiveSkillChain = [new ActiveSkillChainEntryDto { SkillId = "glacial", Cooldown = 8 }],
            CSkillId = "c",
        };
        Assert.That(
            ActiveSkillTextBuilder.CharacterSkillsBlock(both, Resolve, Translate),
            Is.EqualTo("[b]主动技[/b]\n[font_size=16]冰川溢出[/font_size]（技能 8）\n自身 3 回合物理攻击 +6。\n\n[b]C技[/b]\n回复队伍生命。"));

        var onlyC = new CharacterDto { CSkillId = "c" };
        Assert.That(
            ActiveSkillTextBuilder.CharacterSkillsBlock(onlyC, Resolve, Translate),
            Is.EqualTo("[b]C技[/b]\n回复队伍生命。"));

        Assert.That(ActiveSkillTextBuilder.CharacterSkillsBlock(new CharacterDto(), Resolve, Translate), Is.Empty);
    }
}
