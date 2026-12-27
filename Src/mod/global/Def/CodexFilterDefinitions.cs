using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Global.Ui;

namespace KemoCard.Mod.Global.Def;

public static class CodexFilterDefinitions
{
    public static string GetFieldLocaleKey(ECardFilterField field) => field switch
    {
        ECardFilterField.CardType => "UI_CODEX_FILTER_CARD_TYPE",
        ECardFilterField.Cost => "UI_CODEX_FILTER_COST",
        ECardFilterField.Element => "UI_CODEX_FILTER_ELEMENT",
        ECardFilterField.Role => "UI_CODEX_FILTER_ROLE",
        ECardFilterField.CostType => "UI_CODEX_FILTER_COST_TYPE",
        ECardFilterField.Tag => "UI_CODEX_FILTER_TAG",
        _ => field.ToString(),
    };

    public static string GetOpLocaleKey(ECardFilterOp op) => op switch
    {
        ECardFilterOp.Equal => "UI_CODEX_OP_EQ",
        ECardFilterOp.NotEqual => "UI_CODEX_OP_NE",
        ECardFilterOp.LessOrEqual => "UI_CODEX_OP_LE",
        ECardFilterOp.GreaterOrEqual => "UI_CODEX_OP_GE",
        ECardFilterOp.Contains => "UI_CODEX_OP_CONTAINS",
        ECardFilterOp.Exact => "UI_CODEX_OP_EXACT",
        _ => op.ToString(),
    };

    public static bool TryGetElementLocaleKey(EElement element, out string key)
    {
        key = element switch
        {
            EElement.Red => "UI_ELEMENT_RED",
            EElement.Blue => "UI_ELEMENT_BLUE",
            EElement.Green => "UI_ELEMENT_GREEN",
            EElement.Yellow => "UI_ELEMENT_YELLOW",
            _ => "",
        };
        return key.Length > 0;
    }

    public static bool TryGetCostTypeLocaleKey(ECostType costType, out string key)
    {
        key = costType switch
        {
            ECostType.None => "UI_COST_TYPE_NONE",
            ECostType.Energy => "UI_COST_TYPE_ENERGY",
            ECostType.Health => "UI_COST_TYPE_HEALTH",
            ECostType.Gold => "UI_COST_TYPE_GOLD",
            ECostType.Discard => "UI_COST_TYPE_DISCARD",
            ECostType.X => "UI_COST_TYPE_X",
            _ => "",
        };
        return key.Length > 0;
    }

    public static bool TryGetRoleLocaleKey(ERole role, out string key)
    {
        key = role switch
        {
            ERole.None => "UI_ROLE_NONE",
            ERole.Attack => "UI_ROLE_ATTACK",
            ERole.Defense => "UI_ROLE_DEFENSE",
            ERole.Support => "UI_ROLE_SUPPORT",
            _ => "",
        };
        return key.Length > 0;
    }

    public static string GetCharFieldLocaleKey(ECharFilterField field) => field switch
    {
        ECharFilterField.Element => "UI_CODEX_FILTER_ELEMENT",
        ECharFilterField.Role => "UI_CODEX_FILTER_ROLE",
        ECharFilterField.Race => "UI_CODEX_FILTER_RACE",
        ECharFilterField.Disabled => "UI_CODEX_FILTER_DISABLED",
        _ => field.ToString(),
    };

    public static string GetBoolLocaleKey(bool value) =>
        value ? "UI_CODEX_BOOL_YES" : "UI_CODEX_BOOL_NO";

    public static bool TryGetRaceLocaleKey(ERace race, out string key)
    {
        key = race switch
        {
            ERace.Human => "UI_RACE_HUMAN",
            ERace.Animal => "UI_RACE_ANIMAL",
            ERace.Insect => "UI_RACE_INSECT",
            ERace.Fish => "UI_RACE_FISH",
            ERace.Plant => "UI_RACE_PLANT",
            ERace.Machine => "UI_RACE_MACHINE",
            ERace.Demon => "UI_RACE_DEMON",
            ERace.Angel => "UI_RACE_ANGEL",
            ERace.Dragon => "UI_RACE_DRAGON",
            ERace.God => "UI_RACE_GOD",
            ERace.Undead => "UI_RACE_UNDEAD",
            ERace.Academic => "UI_RACE_ACADEMIC",
            ERace.Fantasy => "UI_RACE_FANTASY",
            ERace.Astronomy => "UI_RACE_ASTRONOMY",
            ERace.Hero => "UI_RACE_HERO",
            ERace.Calamity => "UI_RACE_CALAMITY",
            ERace.Unknown => "UI_RACE_UNKNOWN",
            ERace.Melody => "UI_RACE_MELODY",
            _ => "",
        };
        return key.Length > 0;
    }
}