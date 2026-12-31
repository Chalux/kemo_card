using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.Logging;

namespace KemoCard.Mod.Global.Def;

/// <summary>
/// 本体内置词条注册。
/// </summary>
public static class BuiltinKeywords
{
    public static void RegisterAll(KeywordCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        catalog.WarningHandler ??= msg => AppLog.Warning(msg, "Keyword");

        // 玩法机制词条：这些概念只有规则、没有卡面图标，词典与名词图鉴是玩家查阅入口。
        catalog.Register(new KeywordEntry("shared_hp", "KW_SHARED_HP_TITLE", "KW_SHARED_HP_DESC"));
        catalog.Register(new KeywordEntry("character_passive", "KW_CHARACTER_PASSIVE_TITLE", "KW_CHARACTER_PASSIVE_DESC"));
        catalog.Register(new KeywordEntry("seal", "KW_SEAL_TITLE", "KW_SEAL_DESC"));
        catalog.Register(new KeywordEntry("action_count", "KW_ACTION_COUNT_TITLE", "KW_ACTION_COUNT_DESC"));
        catalog.Register(new KeywordEntry("domain", "KW_DOMAIN_TITLE", "KW_DOMAIN_DESC"));
        catalog.Register(new KeywordEntry("crescendo", "KW_CRESCENDO_TITLE", "KW_CRESCENDO_DESC"));
        catalog.Register(new KeywordEntry("decrescendo", "KW_DECRESCENDO_TITLE", "KW_DECRESCENDO_DESC"));
        catalog.Register(new KeywordEntry("normal_attack", "KW_NORMAL_ATTACK_TITLE", "KW_NORMAL_ATTACK_DESC"));
        catalog.Register(new KeywordEntry("follow_up", "KW_FOLLOW_UP_TITLE", "KW_FOLLOW_UP_DESC"));
        catalog.Register(new KeywordEntry("c_skill", "KW_C_SKILL_TITLE", "KW_C_SKILL_DESC"));
        catalog.Register(new KeywordEntry("bomb", "KW_BOMB_TITLE", "KW_BOMB_DESC"));
        catalog.Register(new KeywordEntry("laser", "KW_LASER_TITLE", "KW_LASER_DESC"));
        catalog.Register(new KeywordEntry("chain_link", "KW_CHAIN_LINK_TITLE", "KW_CHAIN_LINK_DESC"));
        catalog.Register(new KeywordEntry("destruction", "KW_DESTRUCTION_TITLE", "KW_DESTRUCTION_DESC"));
        catalog.Register(new KeywordEntry("charge_peg", "KW_CHARGE_PEG_TITLE", "KW_CHARGE_PEG_DESC"));
        catalog.Register(new KeywordEntry("non_special", "KW_NON_SPECIAL_TITLE", "KW_NON_SPECIAL_DESC"));
        catalog.Register(new KeywordEntry("void", "KW_VOID_TITLE", "KW_VOID_DESC"));
        catalog.Register(new KeywordEntry("ghost", "KW_GHOST_TITLE", "KW_GHOST_DESC"));
        catalog.Register(new KeywordEntry("peg_spawn", "KW_PEG_SPAWN_TITLE", "KW_PEG_SPAWN_DESC"));
        catalog.Register(new KeywordEntry("absorb_pegs", "KW_ABSORB_PEGS_TITLE", "KW_ABSORB_PEGS_DESC"));
        catalog.Register(new KeywordEntry("peg_growth", "KW_PEG_GROWTH_TITLE", "KW_PEG_GROWTH_DESC"));
        catalog.Register(new KeywordEntry("orb", "KW_ORB_TITLE", "KW_ORB_DESC"));
        catalog.Register(new KeywordEntry("orb_element", "KW_ORB_ELEMENT_TITLE", "KW_ORB_ELEMENT_DESC"));
        catalog.Register(new KeywordEntry("eternal", "KW_ETERNAL_TITLE", "KW_ETERNAL_DESC"));
        catalog.Register(new KeywordEntry("starburst", "KW_STARBURST_TITLE", "KW_STARBURST_DESC"));
        catalog.Register(new KeywordEntry("dot", "KW_DOT_TITLE", "KW_DOT_DESC"));
        catalog.Register(new KeywordEntry("burn", "KW_BURN_TITLE", "KW_BURN_DESC"));
        catalog.Register(new KeywordEntry("poison", "KW_POISON_TITLE", "KW_POISON_DESC"));
        catalog.Register(new KeywordEntry("virus", "KW_VIRUS_TITLE", "KW_VIRUS_DESC"));
        catalog.Register(new KeywordEntry("mark", "KW_MARK_TITLE", "KW_MARK_DESC"));
        catalog.Register(new KeywordEntry("glacial_dragon_might", "KW_GLACIAL_DRAGON_MIGHT_TITLE", "KW_GLACIAL_DRAGON_MIGHT_DESC"));
        catalog.Register(new KeywordEntry("crimson_pact", "KW_CRIMSON_PACT_TITLE", "KW_CRIMSON_PACT_DESC"));
        catalog.Register(new KeywordEntry("blessing", "KW_BLESSING_TITLE", "KW_BLESSING_DESC"));
        catalog.Register(new KeywordEntry("lightweight", "KW_LIGHTWEIGHT_TITLE", "KW_LIGHTWEIGHT_DESC"));
        catalog.Register(new KeywordEntry("elation", "KW_ELATION_TITLE", "KW_ELATION_DESC"));
        catalog.Register(new KeywordEntry("mirror", "KW_MIRROR_TITLE", "KW_MIRROR_DESC"));
        catalog.Register(new KeywordEntry("sacrifice", "KW_SACRIFICE_TITLE", "KW_SACRIFICE_DESC"));
        catalog.Register(new KeywordEntry("devour_life", "KW_DEVOUR_LIFE_TITLE", "KW_DEVOUR_LIFE_DESC"));
        catalog.Register(new KeywordEntry("tide", "KW_TIDE_TITLE", "KW_TIDE_DESC"));
        catalog.Register(new KeywordEntry("leap", "KW_LEAP_TITLE", "KW_LEAP_DESC"));
        catalog.Register(new KeywordEntry("calamity_erosion", "KW_CALAMITY_EROSION_TITLE", "KW_CALAMITY_EROSION_DESC"));
        catalog.Register(new KeywordEntry("primordial_dragon_blood", "KW_PRIMORDIAL_DRAGON_BLOOD_TITLE", "KW_PRIMORDIAL_DRAGON_BLOOD_DESC"));
        catalog.Register(new KeywordEntry("dragon_scale_armor", "KW_DRAGON_SCALE_ARMOR_TITLE", "KW_DRAGON_SCALE_ARMOR_DESC"));
        catalog.Register(new KeywordEntry("terminus", "KW_TERMINUS_TITLE", "KW_TERMINUS_DESC"));
        catalog.Register(new KeywordEntry("magazine", "KW_MAGAZINE_TITLE", "KW_MAGAZINE_DESC"));
        catalog.Register(new KeywordEntry("synergy", "KW_SYNERGY_TITLE", "KW_SYNERGY_DESC"));
        catalog.Register(new KeywordEntry("overdrive_destruction", "KW_OVERDRIVE_DESTRUCTION_TITLE", "KW_OVERDRIVE_DESTRUCTION_DESC"));
    }
}