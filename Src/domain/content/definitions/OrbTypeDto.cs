using KemoCard.Frame.Content;
using System.Text.Json.Serialization;

namespace KemoCard.Domain.Content.Definitions;

/// <summary>
/// 充能球类型（内容类别 <c>orbs</c>）：内建四属性球 + 物理/魔法球，Mod 可注册特殊球。
/// </summary>
/// <remarks>
/// <para>充能球是全队共享的队列资源（容量见 <c>OrbQueue.Capacity</c>）：出牌阶段球数达标时可主动触发，
/// 满员时获得即自动触发。触发时清空队列，按入队顺序<b>逐个球</b>结算：每个球执行一次本类型的效果，
/// 源为<b>该球的产球者</b>。</para>
/// <para>伤害球的单球伤害 = <see cref="PerOrbAmount"/> + <see cref="AttackBonusScale"/> × 产球者攻击
/// （2026-12-02 起物攻/魔攻统一为 <c>Attack</c>），再乘产球者的全伤害增加与目标受伤倍率；
/// <b>不吃目标防御、不吃连携</b>（充能球是团队触发，不属于任何单卡的连携区间）。</para>
/// <para>伤害维度自 2026-12-02 起只剩 <see cref="DamageKind"/>（元素球 = <c>Elemental</c>、
/// 物理/魔法球 = <c>Physical</c>）与 <see cref="Element"/>（元素球必填，物理/魔法球留空）。</para>
/// <para>特殊球不能由回合结束统计产出（回合结束只产出内建 6 种），只能由 Mod 的角色/卡牌/效果授予。</para>
/// </remarks>
public sealed class OrbTypeDto
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("displayNameId")]
    public string DisplayNameId { get; init; } = "";

    /// <summary>可选自定义说明翻译键（供词典与球位悬停优先展示）。</summary>
    [JsonPropertyName("descId")]
    public string DescId { get; init; } = "";

    [JsonPropertyName("iconPath")]
    public string IconPath { get; init; } = "";

    /// <summary>是否默认带有「永恒」词条：触发结算后仍保留在队列中。</summary>
    [JsonPropertyName("isEternal")]
    public bool IsEternal { get; init; }

    /// <summary>是否在触发时造成伤害；<c>false</c> = 纯效果球（只跑 <see cref="TriggerEffects"/>）。</summary>
    [JsonPropertyName("dealsDamage")]
    public bool DealsDamage { get; init; } = true;

    /// <summary>
    /// 伤害类型维度：<c>Elemental</c>（元素球，不吃防御）/ <c>Physical</c>（物理 / 魔法球，吃统一 Defense）。
    /// 球伤害本身一律不吃防御，因此该字段只影响伤害标签。
    /// </summary>
    [JsonPropertyName("damageKind")]
    public EDamageKind DamageKind { get; init; } = EDamageKind.Elemental;

    /// <summary>元素维度：元素球必填（可多元素）；物理/魔法球留空。</summary>
    [JsonPropertyName("element")]
    public EElement Element { get; init; } = EElement.None;

    /// <summary>每球固定伤害基数（内建 6）。</summary>
    [JsonPropertyName("perOrbAmount")]
    public float PerOrbAmount { get; init; }

    /// <summary>产球者攻击的加成比例：1 = 100%（内建 1）。</summary>
    [JsonPropertyName("attackBonusScale")]
    public float AttackBonusScale { get; init; }

    /// <summary>每球额外执行的效果（源 = 该球产球者）；特殊球用它表达收益。</summary>
    [JsonPropertyName("triggerEffects")]
    public List<EffectRefDto> TriggerEffects { get; init; } = [];

    [JsonPropertyName("tags")]
    public List<string> Tags { get; init; } = [];
}