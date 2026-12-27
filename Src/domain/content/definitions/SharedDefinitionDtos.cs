using KemoCard.Frame.Content;
using System.Text.Json.Serialization;

namespace KemoCard.Domain.Content.Definitions;

public sealed class SkillRefDto
{
    [JsonPropertyName("skillId")]
    public string SkillId { get; init; } = "";

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }
}

public sealed class EffectRefDto
{
    [JsonPropertyName("effectId")]
    public string EffectId { get; init; } = "";

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }

    /// <summary>
    /// 载荷结算阶段（仅 C 技分相结算使用）。缺省 <see cref="EPayloadPhase.Auto"/>：
    /// 执行器按效果类型推导，链式效果按子效果展开；复合载荷无法安全推导时应显式声明。
    /// </summary>
    [JsonPropertyName("payloadPhase")]
    public EPayloadPhase PayloadPhase { get; init; } = EPayloadPhase.Auto;
}

/// <summary>主动技蓄力链的一档（战斗规格 §5.1）。<c>Cap</c> 由各档 <see cref="Cooldown"/> 之和构成。</summary>
public sealed class ActiveSkillChainEntryDto
{
    [JsonPropertyName("skillId")]
    public string SkillId { get; init; } = "";

    [JsonPropertyName("cooldown")]
    public int Cooldown { get; init; }
}

public sealed class TargetSpecDto
{
    [JsonPropertyName("side")]
    public ETargetSide Side { get; init; }

    [JsonPropertyName("scope")]
    public ETargetScope Scope { get; init; }

    [JsonPropertyName("targetCount")]
    public int TargetCount { get; init; } = 1;

    [JsonPropertyName("retargetPolicy")]
    public ERetargetPolicy RetargetPolicy { get; init; }
}

public sealed class ConditionRefDto
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "";

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }
}

public sealed class CostScalingDto
{
    [JsonPropertyName("costType")]
    public ECostType CostType { get; init; }

    [JsonPropertyName("scalingKind")]
    public ECostScalingKind ScalingKind { get; init; }

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }
}

public sealed class BuffRefDto
{
    [JsonPropertyName("buffId")]
    public string BuffId { get; init; } = "";

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }
}

/// <summary>
/// 角色被动：出战时挂载 <see cref="BuffId"/> 指定的 buff。
/// 被动的触发行为全部由 buff 钩子（onWaveStart/onActiveSkillCast 等）表达，引擎不另设被动分发体系。
/// </summary>
public sealed class PassiveRefDto
{
    public const int MinRequiredStars = 0;
    public const int MaxRequiredStars = 2;

    [JsonPropertyName("buffId")]
    public string BuffId { get; init; } = "";

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }

    /// <summary>该被动生效所需的角色星级（0..2，默认 0 表示无星级门槛）。</summary>
    [JsonPropertyName("requiredStars")]
    public int RequiredStars { get; init; } = 0;
}

public sealed class EnemySpawnDto
{
    /// <summary>首条生命条行动循环的起点（0 起）。</summary>
    [JsonPropertyName("initialActionIndex")]
    public int InitialActionIndex { get; init; }

    [JsonPropertyName("enemyId")]
    public string EnemyId { get; init; } = "";

    [JsonPropertyName("count")]
    public int Count { get; init; } = 1;

    [JsonPropertyName("hpScale")]
    public double? HpScale { get; init; }

    [JsonPropertyName("skillOverrides")]
    public List<SkillRefDto>? SkillOverrides { get; init; }
}

public sealed class BattleWaveDto
{
    [JsonPropertyName("entryMechanisms")]
    public List<TeamHpMechanismDto> EntryMechanisms { get; init; } = [];

    [JsonPropertyName("enemySpawns")]
    public List<EnemySpawnDto> EnemySpawns { get; init; } = [];

    [JsonPropertyName("waveScriptPath")]
    public string? WaveScriptPath { get; init; }
}

/// <summary>直接扣队伍生命的战斗机制；Turn 为生命条内回合序号，波次入场使用0。</summary>
public sealed class TeamHpMechanismDto
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("maxHpDamagePercent")]
    public float MaxHpDamagePercent { get; init; }

    [JsonPropertyName("turn")]
    public int Turn { get; init; }
}

public sealed class RewardEntryDto
{
    [JsonPropertyName("kind")]
    public ERewardKind Kind { get; init; }

    [JsonPropertyName("weight")]
    public int Weight { get; init; } = 1;

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }
}

public sealed class BattleRewardDto
{
    [JsonPropertyName("entries")]
    public List<RewardEntryDto> Entries { get; init; } = [];
}

public sealed class EventPageDto
{
    [JsonPropertyName("textId")]
    public string TextId { get; init; } = "";

    [JsonPropertyName("imagePath")]
    public string? ImagePath { get; init; }
}

public sealed class EventOptionDto
{
    [JsonPropertyName("itemRewards")]
    public List<string> ItemRewards { get; init; } = [];

    [JsonPropertyName("optionId")]
    public string OptionId { get; init; } = "";

    [JsonPropertyName("labelId")]
    public string LabelId { get; init; } = "";

    [JsonPropertyName("descId")]
    public string? DescId { get; init; }

    [JsonPropertyName("conditions")]
    public List<ConditionRefDto> Conditions { get; init; } = [];

    [JsonPropertyName("effectRefs")]
    public List<EffectRefDto> EffectRefs { get; init; } = [];

    [JsonPropertyName("nextPageIndex")]
    public int? NextPageIndex { get; init; }
}