using KemoCard.Frame.Content;
using System.Text.Json.Serialization;

namespace KemoCard.Domain.Content.Definitions;

public sealed class SkillActionRefDto
{
    [JsonPropertyName("actionId")]
    public string ActionId { get; init; } = "";

    [JsonPropertyName("params")]
    public Dictionary<string, object>? Params { get; init; }

    /// <summary>
    /// 载荷结算阶段（仅 C 技分相结算使用）。缺省 <see cref="EPayloadPhase.Auto"/>：
    /// 执行器按动作类型推导，链式动作按子动作展开；复合 GE 等无法安全推导时应显式声明。
    /// </summary>
    [JsonPropertyName("payloadPhase")]
    public EPayloadPhase PayloadPhase { get; init; } = EPayloadPhase.Auto;
}