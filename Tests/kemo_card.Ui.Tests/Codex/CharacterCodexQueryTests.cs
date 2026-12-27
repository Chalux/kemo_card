using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Global.Ui;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class CharacterCodexQueryTests
{
    private static CharacterDto Character(
        string id = "ch1",
        EElement element = EElement.Red,
        ERole role = ERole.Attack,
        ERace race = ERace.Human,
        string displayNameId = "char.ch1.name",
        IEnumerable<string>? skillIds = null) => new()
        {
            Id = id,
            DisplayNameId = displayNameId,
            Element = element,
            Role = role,
            Race = race,
            SkillRefs = (skillIds ?? []).Select(s => new SkillRefDto { SkillId = s }).ToList(),
        };

    [Test]
    public void Race_contains_and_exact()
    {
        var c = new CharacterDto { Id = "a", Race = ERace.Human | ERace.Animal };
        Assert.That(CharacterCodexQuery.MatchesCondition(c, new(ECharFilterField.Race, ECardFilterOp.Contains, nameof(ERace.Human), "")), Is.True);
        Assert.That(CharacterCodexQuery.MatchesCondition(c, new(ECharFilterField.Race, ECardFilterOp.Exact, nameof(ERace.Human), "")), Is.False);
        var single = new CharacterDto { Id = "b", Race = ERace.Human };
        Assert.That(CharacterCodexQuery.MatchesCondition(single, new(ECharFilterField.Race, ECardFilterOp.Exact, nameof(ERace.Human), "")), Is.True);
    }

    [Test]
    public void MatchesCondition_element_contains_and_exact()
    {
        var multi = Character(element: EElement.Red | EElement.Blue);
        Assert.That(CharacterCodexQuery.MatchesCondition(multi, new(ECharFilterField.Element, ECardFilterOp.Contains, nameof(EElement.Red), "")), Is.True);
        Assert.That(CharacterCodexQuery.MatchesCondition(multi, new(ECharFilterField.Element, ECardFilterOp.Exact, nameof(EElement.Red), "")), Is.False);
        var single = Character(element: EElement.Red);
        Assert.That(CharacterCodexQuery.MatchesCondition(single, new(ECharFilterField.Element, ECardFilterOp.Exact, nameof(EElement.Red), "")), Is.True);
    }

    [Test]
    public void MatchesCondition_role_equal_and_not_equal()
    {
        var character = Character(role: ERole.Support);
        Assert.That(CharacterCodexQuery.MatchesCondition(character, new(ECharFilterField.Role, ECardFilterOp.Equal, nameof(ERole.Support), "")), Is.True);
        Assert.That(CharacterCodexQuery.MatchesCondition(character, new(ECharFilterField.Role, ECardFilterOp.Equal, nameof(ERole.Attack), "")), Is.False);
        Assert.That(CharacterCodexQuery.MatchesCondition(character, new(ECharFilterField.Role, ECardFilterOp.NotEqual, nameof(ERole.Attack), "")), Is.True);
    }

    [Test]
    public void Filter_ands_conditions()
    {
        var characters = new Dictionary<string, CharacterDto>
        {
            ["a"] = Character(id: "a", element: EElement.Red, role: ERole.Attack),
            ["b"] = Character(id: "b", element: EElement.Red, role: ERole.Support),
            ["c"] = Character(id: "c", element: EElement.Blue, role: ERole.Attack),
        };

        var conditions = new[]
        {
            new CharFilterCondition(ECharFilterField.Element, ECardFilterOp.Contains, nameof(EElement.Red), ""),
            new CharFilterCondition(ECharFilterField.Role, ECardFilterOp.Equal, nameof(ERole.Attack), ""),
        };

        var result = CharacterCodexQuery.Filter(characters.Values, conditions, textQuery: "", _ => "", _ => null);
        Assert.That(result.Select(c => c.Id), Is.EqualTo(new[] { "a" }));
    }

    [Test]
    public void Filter_text_matches_name_and_skill_desc()
    {
        var characters = new[]
        {
            Character(id: "n", displayNameId: "char.fire.name", skillIds: ["s1"]),
            Character(id: "d", displayNameId: "char.ice.name", skillIds: ["s2"]),
            Character(id: "x", displayNameId: "char.rock.name", skillIds: ["s3"]),
        };

        string Tr(string key) => key switch
        {
            "char.fire.name" => "火焰使者",
            "skill.s2.desc" => "造成火焰伤害",
            "skill.s3.desc" => "掌控寒冰之力",
            _ => key,
        };

        SkillDto? GetSkill(string id) => id switch
        {
            "s1" => new SkillDto { Id = "s1", DescId = "skill.s1.desc" },
            "s2" => new SkillDto { Id = "s2", DescId = "skill.s2.desc" },
            "s3" => new SkillDto { Id = "s3", DescId = "skill.s3.desc" },
            _ => null,
        };

        // 角色已无 descId：文本检索只看角色名与技能描述。
        var byName = CharacterCodexQuery.Filter(characters, [], "火焰使者", Tr, GetSkill);
        Assert.That(byName.Select(c => c.Id), Is.EqualTo(new[] { "n" }));

        var bySkillDesc = CharacterCodexQuery.Filter(characters, [], "寒冰", Tr, GetSkill);
        Assert.That(bySkillDesc.Select(c => c.Id), Is.EqualTo(new[] { "x" }));

        var empty = CharacterCodexQuery.Filter(characters, [], "  ", Tr, GetSkill);
        Assert.That(empty.Count, Is.EqualTo(3));
    }

    [Test]
    public void SlicePage()
    {
        var characters = Enumerable.Range(0, 10)
            .Select(i => Character(id: $"ch{i:D2}"))
            .ToList();

        var page0 = CharacterCodexQuery.SlicePage(characters, page: 0, pageSize: 8);
        Assert.That(page0.Count, Is.EqualTo(8));
        Assert.That(page0[0].Id, Is.EqualTo("ch00"));

        var page1 = CharacterCodexQuery.SlicePage(characters, page: 1, pageSize: 8);
        Assert.That(page1.Count, Is.EqualTo(2));

        Assert.That(CharacterCodexQuery.TotalPages(10, 8), Is.EqualTo(2));
        Assert.That(CharacterCodexQuery.TotalPages(0, 8), Is.EqualTo(0));
    }

    [Test]
    public void OpsForField_returns_expected_ops()
    {
        Assert.That(CharacterCodexQuery.OpsForField(ECharFilterField.Element),
            Is.EqualTo(new[] { ECardFilterOp.Contains, ECardFilterOp.Exact }));
        Assert.That(CharacterCodexQuery.OpsForField(ECharFilterField.Race),
            Is.EqualTo(new[] { ECardFilterOp.Contains, ECardFilterOp.Exact }));
        Assert.That(CharacterCodexQuery.OpsForField(ECharFilterField.Role),
            Is.EqualTo(new[] { ECardFilterOp.Equal, ECardFilterOp.NotEqual }));
        Assert.That(CharacterCodexQuery.OpsForField(ECharFilterField.Disabled),
            Is.EqualTo(new[] { ECardFilterOp.Equal }));
        Assert.That(CharacterCodexQuery.PageSize, Is.EqualTo(8));
    }

    [Test]
    public void GetAvailableFields_only_includes_disabled_when_requested()
    {
        Assert.That(CharacterCodexQuery.GetAvailableFields(includeDisabled: false),
            Does.Not.Contain(ECharFilterField.Disabled));
        Assert.That(CharacterCodexQuery.GetAvailableFields(includeDisabled: true),
            Does.Contain(ECharFilterField.Disabled));
    }

    [Test]
    public void MatchesCondition_disabled_bool()
    {
        var enabled = new CharacterDto { Id = "en", Disabled = false };
        var disabled = new CharacterDto { Id = "dis", Disabled = true };
        var wantDisabled = new CharFilterCondition(
            ECharFilterField.Disabled, ECardFilterOp.Equal, CharacterCodexQuery.DisabledTrueValue, "");
        var wantEnabled = new CharFilterCondition(
            ECharFilterField.Disabled, ECardFilterOp.Equal, CharacterCodexQuery.DisabledFalseValue, "");

        Assert.That(CharacterCodexQuery.MatchesCondition(disabled, wantDisabled), Is.True);
        Assert.That(CharacterCodexQuery.MatchesCondition(enabled, wantDisabled), Is.False);
        Assert.That(CharacterCodexQuery.MatchesCondition(enabled, wantEnabled), Is.True);
        Assert.That(CharacterCodexQuery.MatchesCondition(disabled, wantEnabled), Is.False);
    }

    [Test]
    public void Filter_hides_disabled_by_default_and_allows_explicit_filter_in_dev_mode()
    {
        var characters = new[]
        {
            Character(id: "en_red", element: EElement.Red, role: ERole.Attack),
            new CharacterDto
            {
                Id = "dis_red",
                DisplayNameId = "char.dis_red.name",
                Element = EElement.Red,
                Role = ERole.Attack,
                Disabled = true,
            },
            new CharacterDto
            {
                Id = "dis_blue",
                DisplayNameId = "char.dis_blue.name",
                Element = EElement.Blue,
                Role = ERole.Support,
                Disabled = true,
            },
        };

        // 默认（非开发者模式与开发者模式无已屏蔽条件）均不显示被屏蔽角色。
        Assert.That(
            CharacterCodexQuery.Filter(characters, [], "", _ => "", _ => null, allowDisabled: false)
                .Select(c => c.Id),
            Is.EqualTo(new[] { "en_red" }));
        Assert.That(
            CharacterCodexQuery.Filter(characters, [], "", _ => "", _ => null, allowDisabled: true)
                .Select(c => c.Id),
            Is.EqualTo(new[] { "en_red" }));

        var wantDisabled = new CharFilterCondition(
            ECharFilterField.Disabled, ECardFilterOp.Equal, CharacterCodexQuery.DisabledTrueValue, "");
        var wantEnabled = new CharFilterCondition(
            ECharFilterField.Disabled, ECardFilterOp.Equal, CharacterCodexQuery.DisabledFalseValue, "");
        var wantRed = new CharFilterCondition(
            ECharFilterField.Element, ECardFilterOp.Contains, nameof(EElement.Red), "");

        // 开发者模式下可筛选已屏蔽角色，并与其他条件取且。
        Assert.That(
            CharacterCodexQuery.Filter(characters, [wantDisabled], "", _ => "", _ => null, allowDisabled: true)
                .Select(c => c.Id),
            Is.EqualTo(new[] { "dis_blue", "dis_red" }));
        Assert.That(
            CharacterCodexQuery.Filter(characters, [wantDisabled, wantRed], "", _ => "", _ => null, allowDisabled: true)
                .Select(c => c.Id),
            Is.EqualTo(new[] { "dis_red" }));
        Assert.That(
            CharacterCodexQuery.Filter(characters, [wantEnabled], "", _ => "", _ => null, allowDisabled: true)
                .Select(c => c.Id),
            Is.EqualTo(new[] { "en_red" }));

        // 非开发者模式即使强行传入已屏蔽条件，也不会泄露被屏蔽角色。
        Assert.That(
            CharacterCodexQuery.Filter(characters, [wantDisabled], "", _ => "", _ => null, allowDisabled: false),
            Is.Empty);
    }
}