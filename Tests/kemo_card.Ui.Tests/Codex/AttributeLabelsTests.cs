using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Global.Ui;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

/// <summary>
/// 属性显示名与卡组属性加成文案的唯一拼接口径：<c>attr.&lt;snake_case&gt;.name</c> 取键、
/// 缺键回落 id、展示顺序（核心属性在前）、带符号的加成文案。
/// </summary>
[TestFixture]
public sealed class AttributeLabelsTests
{
    private const string MaxHealth = "MaxHealth";
    private const string Attack = "Attack";

    [TestCase(AttributeIds.MaxHealth, "hud_heart.svg")]
    [TestCase(AttributeIds.Attack, "intent_attack.svg")]
    [TestCase(AttributeIds.Defense, "intent_defend.svg")]
    [TestCase(AttributeIds.HealPower, "intent_heal.svg")]
    public void Deck_attributes_have_distinct_icons(string id, string file)
    {
        Assert.That(AttributeIcons.Resolve(id)?.Path, Does.EndWith("/" + file));
        Assert.That(AttributeIcons.Resolve("CustomStat"), Is.Null);
    }

    /// <summary>内容侧翻译：只认识两个测试键，其余按 <c>Localization.Tr</c> 的约定回显键名。</summary>
    private static string Translate(string key) => key switch
    {
        "attr.max_health.name" => "最大生命",
        "attr.attack.name" => "攻击",
        _ => key,
    };

    [Test]
    public void Name_uses_snake_case_key_and_falls_back_to_id()
    {
        Assert.That(AttributeLabels.Name(MaxHealth, Translate), Is.EqualTo("最大生命"));
        Assert.That(AttributeLabels.Name("NormalAttackCount", Translate), Is.EqualTo("NormalAttackCount"),
            "缺键时回落原始 id，而不是露出原始键名");
    }

    [Test]
    public void Order_puts_core_attributes_first_and_unknown_last()
    {
        var values = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["UnknownAttr"] = 1f,
            [Attack] = 2f,
            [MaxHealth] = 20f,
        };

        var ordered = AttributeLabels.Order(values).Select(pair => pair.Key).ToArray();

        Assert.That(ordered, Is.EqualTo(new[] { MaxHealth, Attack, "UnknownAttr" }),
            "核心面板属性按 最大生命 → 攻击 → … 的顺序，未知属性排在最后");
    }

    [Test]
    public void FormatContributions_signs_values_and_joins_with_separator()
    {
        var values = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [Attack] = 2f,
            [MaxHealth] = 20f,
        };

        var text = AttributeLabels.FormatContributions(values, Translate);

        Assert.That(text, Is.EqualTo("最大生命 +20 · 攻击 +2"),
            "正数补 +，展示顺序与 Order 一致");
    }

    [Test]
    public void Card_footer_uses_compact_labels_and_keeps_the_detail_order_and_signs()
    {
        var values = new Dictionary<string, float>
        {
            [AttributeIds.HealPower] = 1.5f,
            [Attack] = -2f,
            [MaxHealth] = 20f,
        };
        var text = AttributeLabels.FormatContributions(values, key => key switch
        {
            "UI_CARD_STAT_HP" => "HP",
            "UI_CARD_STAT_ATK" => "ATK",
            "UI_CARD_STAT_HEAL" => "HEAL",
            _ => key,
        }, compact: true);
        Assert.That(text, Is.EqualTo("HP+20 ATK-2 HEAL+1.5"));
    }

    [Test]
    public void FormatContributions_handles_negative_and_empty_values()
    {
        Assert.That(
            AttributeLabels.FormatContributions(new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [Attack] = -1f,
            }, Translate),
            Is.EqualTo("攻击 -1"));

        Assert.That(
            AttributeLabels.FormatContributions(new Dictionary<string, float>(StringComparer.Ordinal), Translate),
            Is.Empty);
    }
}
