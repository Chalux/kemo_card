#!/usr/bin/env python3
"""把旧的逐文件 JSON 内容配置（Config/mods/base-game/content/<category>/*.json）
转换为 Luban 表格（Config/Luban/Data/*.xlsx）并生成 Defines/schema.xml。

一次性迁移脚本；之后以 xlsx 表格与 schema.xml 为准。
用法:
    python Config/Luban/tools/convert_legacy_json_to_tables.py [--content-root <dir>]
"""
from __future__ import annotations

import argparse
import json
import os
from collections import OrderedDict
from typing import Any

import openpyxl
from openpyxl.styles import Font

LUBAN_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
REPO_ROOT = os.path.dirname(os.path.dirname(LUBAN_DIR))
DEFAULT_CONTENT_ROOT = os.path.join(REPO_ROOT, "Config", "mods", "base-game", "content")
DATA_DIR = os.path.join(LUBAN_DIR, "Data")
SCHEMA_PATH = os.path.join(LUBAN_DIR, "Defines", "schema.xml")

# DTO 中 Dictionary<string, ...> / 任意 JsonElement 字段在表格里以原始 JSON 文本保存。
RAW_JSON_FIELDS = {"params", "paramsJson", "unlock", "attributes", "baseAttributes", "routes"}

# (描述, 类型) —— 类型: string/int/float/double/bool + 可选 '?'; "list:T"; "Bean?"。
# 除 id 外所有标量/Bean 字段均可空，空单元格 → null → 转换器省略 → DTO 默认值生效。
BeanSpec = tuple[str, str]

BEANS: "OrderedDict[str, list[BeanSpec]]" = OrderedDict()


def bean(name: str, fields: list[tuple[str, str]]) -> None:
    BEANS[name] = fields


# Luban/C# 保留关键字字段改名；运行时转换器会映射回原 JSON 字段名。
FIELD_RENAMES = {
    "params": "paramsJson",
    "default": "defaultKey",
}
KEYWORD_FIELD_RENAMES = {
    "paramsJson": "params",
    "defaultKey": "default",
}


def f(name: str, typ: str, desc: str = "") -> tuple[str, str, str]:
    return (FIELD_RENAMES.get(name, name), typ, desc)


# 以 (name, type, desc) 形式声明，最终转成 {name: (type, desc)}
def define_bean(name: str, specs: list[tuple[str, str, str]]) -> None:
    BEANS[name] = {n: (t, d) for n, t, d in specs}


define_bean("SkillRef", [
    f("skillId", "string?", "技能 id"),
    f("params", "string?", "技能引用参数（JSON 文本）"),
])
define_bean("EffectRef", [
    f("effectId", "string?", "效果 id"),
    f("params", "string?", "效果引用参数（JSON 文本）"),
    f("payloadPhase", "string?", "结算阶段 Auto/Support/Damage"),
])
define_bean("SkillActionRef", [
    f("actionId", "string?", "技能动作 id"),
    f("params", "string?", "技能动作引用参数（JSON 文本）"),
    f("payloadPhase", "string?", "结算阶段 Auto/Support/Damage"),
])
define_bean("ActiveSkillChainEntry", [
    f("skillId", "string?", "主动技 id"),
    f("cooldown", "int?", "蓄力冷却"),
])
define_bean("TargetSpec", [
    f("side", "string?", "目标阵营 Self/Ally/Enemy/Any"),
    f("scope", "string?", "目标范围 Self/Single/All/RandomN/Team"),
    f("targetCount", "int?", "目标数"),
    f("retargetPolicy", "string?", "重定向策略"),
])
define_bean("ConditionRef", [
    f("kind", "string?", "条件类型"),
    f("params", "string?", "条件参数（JSON 文本）"),
])
define_bean("CostScaling", [
    f("costType", "string?", "费用类型"),
    f("scalingKind", "string?", "缩放方式"),
    f("params", "string?", "缩放参数（JSON 文本）"),
])
define_bean("BuffRef", [
    f("buffId", "string?", "Buff id"),
    f("params", "string?", "Buff 引用参数（JSON 文本）"),
])
define_bean("PassiveRef", [
    f("buffId", "string?", "被动 Buff id"),
    f("params", "string?", "被动参数（JSON 文本）"),
    f("requiredStars", "int?", "所需星级"),
])
define_bean("TeamHpMechanism", [
    f("id", "string?", "机制 id"),
    f("maxHpDamagePercent", "float?", "最大生命百分比伤害"),
    f("turn", "int?", "触发回合"),
])
define_bean("EnemySpawn", [
    f("initialActionIndex", "int?", "首条生命条行动起点"),
    f("enemyId", "string?", "敌人 id"),
    f("count", "int?", "数量"),
    f("hpScale", "double?", "生命倍率"),
    f("skillOverrides", "list:SkillRef", "技能覆盖"),
])
define_bean("BattleWave", [
    f("entryMechanisms", "list:TeamHpMechanism", "波次入场机制"),
    f("enemySpawns", "list:EnemySpawn", "敌人刷新"),
    f("waveScriptPath", "string?", "波次脚本路径"),
])
define_bean("RewardEntry", [
    f("kind", "string?", "奖励类型"),
    f("weight", "int?", "权重"),
    f("params", "string?", "奖励参数（JSON 文本）"),
])
define_bean("BattleReward", [
    f("entries", "list:RewardEntry", "奖励条目"),
])
define_bean("EventPage", [
    f("textId", "string?", "文本翻译键"),
    f("imagePath", "string?", "图片路径"),
])
define_bean("EventOption", [
    f("itemRewards", "list:string", "道具奖励"),
    f("optionId", "string?", "选项 id"),
    f("labelId", "string?", "选项标题翻译键"),
    f("descId", "string?", "选项描述翻译键"),
    f("conditions", "list:ConditionRef", "显示条件"),
    f("effectRefs", "list:EffectRef", "效果引用"),
    f("nextPageIndex", "int?", "下一页索引"),
])
define_bean("ConditionalCostOffset", [
    f("delta", "int?", "费用偏移"),
    f("conditions", "list:ConditionRef", "触发条件"),
])
define_bean("CardStatBlock", [
    f("attributes", "string?", "属性字典（JSON 文本）"),
    f("hpCap", "int?", "生命上限（旧字段）"),
    f("attack", "int?", "攻击（旧字段）"),
    f("defense", "int?", "防御（旧字段）"),
    f("physicalAttack", "int?", "物攻（旧字段）"),
    f("magicAttack", "int?", "魔攻（旧字段）"),
    f("physicalDefense", "int?", "物防（旧字段）"),
    f("magicDefense", "int?", "魔防（旧字段）"),
    f("healPower", "int?", "治疗强度（旧字段）"),
    f("physicalShield", "int?", "护盾（旧字段）"),
    f("damageScale", "int?", "伤害倍率（旧字段）"),
    f("damageTakenScale", "int?", "受伤倍率（旧字段）"),
    f("taunt", "int?", "嘲讽（旧字段）"),
    f("drawCount", "int?", "抽牌数（旧字段）"),
    f("maxEnergy", "int?", "最大能量（旧字段）"),
    f("initialEnergy", "int?", "初始能量（旧字段）"),
])
define_bean("PortraitEntry", [
    f("key", "string?", "立绘键"),
    f("path", "string?", "立绘路径"),
])
define_bean("CharacterPortraits", [
    f("default", "string?", "默认立绘键"),
    f("entries", "list:PortraitEntry", "立绘条目"),
    f("routes", "string?", "立绘路由（JSON 文本）"),
])
define_bean("CharacterPresentation", [
    f("kind", "string?", "表现类型 SpriteFrames/Spine"),
    f("path", "string?", "表现资源路径"),
    f("defaultAnim", "string?", "默认动画"),
    f("anims", "list:string", "动画列表"),
])
define_bean("EnemySummonCondition", [
    f("enemyId", "string?", "优先召唤敌人 id"),
    f("maxAlive", "int?", "最大存活"),
    f("maxSummons", "int?", "最大召唤数"),
])
define_bean("EnemyAction", [
    f("skillId", "string?", "技能 id"),
    f("actionCount", "int?", "行动等待回合数"),
])
define_bean("EnemyLifeBar", [
    f("turnStartMechanisms", "list:TeamHpMechanism", "回合开始机制"),
    f("prioritySummonCondition", "EnemySummonCondition?", "优先召唤条件"),
    f("entrySkillRefs", "list:SkillRef", "入场技能"),
    f("prioritySkillId", "string?", "优先技能 id"),
    f("requiredAliveEnemyTag", "string?", "存活同伴标签条件"),
    f("maxHp", "int?", "生命条血量"),
    f("actionSequence", "list:EnemyAction", "行动序列"),
])
define_bean("MagnitudeDef", [
    f("kind", "string?", "数值类型"),
    f("scalar", "float?", "标量值"),
    f("callerName", "string?", "SetByCaller 名称"),
    f("attributeId", "string?", "取属性的属性 id"),
    f("coefficient", "float?", "属性系数"),
    f("capture", "string?", "属性来源 Source/Target"),
    f("perCount", "float?", "每命中人数数值"),
    f("countElementAny", "list:string", "人数统计元素筛选"),
    f("countRaceAny", "list:string", "人数统计种族筛选"),
    f("ratio", "float?", "队伍生命上限比例"),
    f("flat", "float?", "固定值"),
    f("matchAll", "bool?", "筛选是否取且"),
    f("pegColor", "string?", "撞钉颜色"),
    f("perGroup", "int?", "每档撞钉数"),
    f("valuePerStep", "float?", "每档数值"),
    f("maxValue", "float?", "数值上限"),
    f("step", "float?", "每档队伍生命上限"),
])
define_bean("AttributeModifierDef", [
    f("attributeId", "string?", "属性 id"),
    f("operation", "string?", "运算 Add/Multiply/Divide/Override"),
    f("magnitude", "MagnitudeDef?", "数值定义"),
    f("elementMask", "int?", "元素掩码"),
])
define_bean("ExecutionDef", [
    f("kind", "string?", "执行类型"),
    f("damageType", "string?", "伤害类型 Physical/Elemental"),
    f("element", "string?", "伤害属性"),
    f("attackScale", "float?", "攻击力系数"),
    f("attackAttribute", "string?", "攻击力来源属性"),
])
define_bean("GameplayEffectHooks", [
    f("onApply", "list:SkillActionRef", "应用时"),
    f("onTurnStart", "list:SkillActionRef", "回合开始时"),
    f("onTurnEnd", "list:SkillActionRef", "回合结束时"),
    f("onStackChanged", "list:SkillActionRef", "层数变化时"),
    f("onRemove", "list:SkillActionRef", "移除时"),
])
define_bean("ChainElementInject", [
    f("from", "list:string", "来源元素"),
    f("add", "list:string", "额外计入元素"),
])
hook_names = [
    "onApply", "onTurnStart", "onTurnEnd", "onStackChanged", "onRemove", "onWaveStart",
    "onActiveSkillCast", "onSlotCardPlayed", "onSlotChargeTriggered", "onEnemyEntered",
    "onCardSettled", "onOrbAutoTriggered", "onShieldDepleted", "onOrbTriggered",
    "onOrbGranted", "onDamaged", "onBeforeFatalDamage", "onAnyAllyActiveSkillCast",
    "onAnyAllyCardSettled", "onAnyAllyCounterattack", "onAnyAllyShieldGained",
    "onDebuffAppliedToEnemy", "onEnemyKilled", "onBeforeMarbleAttackSettle",
    "onMarbleSettled", "onCSkillSettled", "onCardDiscarded", "onMarbleCountMilestone",
]
define_bean("BuffEffectHooks", [
    f(name, "list:EffectRef", f"Buff 钩子 {name}") for name in hook_names
])
define_bean("WeightedEventRef", [
    f("eventId", "string?", "事件 id"),
    f("weight", "int?", "权重"),
])
define_bean("RingEventPool", [
    f("ring", "int?", "环序号"),
    f("events", "list:WeightedEventRef", "事件池"),
])
define_bean("WeightedBattleRef", [
    f("battleId", "string?", "战斗 id"),
    f("weight", "int?", "权重"),
])
define_bean("RingBattlePool", [
    f("ring", "int?", "环序号"),
    f("battles", "list:WeightedBattleRef", "战斗池"),
])

# 顶层表 Bean
define_bean("CharacterDef", [
    f("id", "string", "角色 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("element", "string?", "元素属性"),
    f("role", "string?", "定位"),
    f("skillRefs", "list:SkillRef", "技能引用"),
    f("activeSkillChain", "list:ActiveSkillChainEntry", "主动技蓄力链"),
    f("cSkillId", "string?", "C 技能 id"),
    f("passives", "list:PassiveRef", "被动列表"),
    f("cards", "list:string", "专属卡牌"),
    f("artPath", "string?", "立绘路径"),
    f("tags", "list:string", "标签"),
    f("race", "string?", "种族（逗号分隔的 flags）"),
    f("maxEnergy", "int?", "最大能量"),
    f("initialEnergy", "int?", "初始能量"),
    f("portraits", "CharacterPortraits?", "立绘配置"),
    f("presentation", "CharacterPresentation?", "表现配置"),
])
define_bean("EnemyDef", [
    f("id", "string", "敌人 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("maxHp", "int?", "最大生命"),
    f("baseAttributes", "string?", "基础属性（JSON 文本）"),
    f("element", "string?", "元素属性"),
    f("role", "string?", "定位"),
    f("race", "string?", "种族"),
    f("skillRefs", "list:SkillRef", "技能引用"),
    f("buffRefs", "list:BuffRef", "Buff 引用"),
    f("lifeBars", "list:EnemyLifeBar", "生命条"),
    f("entrySkillRefs", "list:SkillRef", "入场技能"),
    f("artPath", "string?", "立绘路径"),
    f("scriptPath", "string?", "脚本路径"),
    f("tags", "list:string", "标签"),
])
define_bean("BattleDef", [
    f("id", "string", "战斗 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("waves", "list:BattleWave", "波次"),
    f("scriptPath", "string?", "脚本路径"),
    f("rewards", "BattleReward?", "奖励"),
    f("backgroundPath", "string?", "背景路径"),
    f("musicId", "string?", "音乐 id"),
    f("tags", "list:string", "标签"),
    f("combatRuleIds", "list:string", "战斗规则 id"),
])
define_bean("EventDef", [
    f("id", "string", "事件 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("eventKind", "string?", "事件类型 Data/Script"),
    f("artPath", "string?", "立绘路径"),
    f("pages", "list:EventPage", "页面"),
    f("options", "list:EventOption", "选项"),
    f("scriptPath", "string?", "脚本路径"),
    f("tags", "list:string", "标签"),
])
define_bean("ItemDef", [
    f("id", "string", "道具 id"),
    f("cardPhaseOnly", "bool?", "仅出牌阶段可用"),
    f("kind", "string?", "道具类型 Consumable/Relic"),
    f("battleStartSkillRefs", "list:SkillRef", "战斗开始技能"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("rarity", "string?", "稀有度"),
    f("useSkillRefs", "list:SkillRef", "使用技能"),
    f("targetSpec", "TargetSpec?", "目标规格"),
    f("maxStack", "int?", "最大堆叠"),
    f("artPath", "string?", "图标路径"),
    f("shopPrice", "int?", "商店价格"),
    f("tags", "list:string", "标签"),
])
define_bean("CardDef", [
    f("id", "string", "卡牌 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("artistNameId", "string?", "画师翻译键"),
    f("element", "int?", "元素掩码"),
    f("costType", "string?", "费用类型"),
    f("cost", "int?", "费用"),
    f("baseValue", "int?", "基础数值"),
    f("skillRefs", "list:SkillRef", "技能引用"),
    f("role", "string?", "定位"),
    f("hideInDex", "bool?", "图鉴隐藏"),
    f("isExclusive", "bool?", "专属卡"),
    f("cardType", "string?", "卡牌类型"),
    f("targetSide", "string?", "目标阵营"),
    f("targetScope", "string?", "目标范围"),
    f("targetCount", "int?", "目标数量"),
    f("retargetPolicy", "string?", "重定向策略"),
    f("tags", "list:string", "标签"),
    f("artPath", "string?", "卡面路径"),
    f("rarity", "string?", "稀有度"),
    f("cardGroupId", "string?", "卡组 id"),
    f("upgradeTier", "int?", "升级档位"),
    f("playConditions", "list:ConditionRef", "打出条件"),
    f("costScaling", "CostScaling?", "费用缩放"),
    f("animationId", "string?", "动画 id"),
    f("sfxId", "string?", "音效 id"),
    f("stats", "CardStatBlock?", "属性块"),
    f("costModifiers", "list:ConditionalCostOffset", "条件费用偏移"),
])
define_bean("SkillDef", [
    f("id", "string", "技能 id"),
    f("cardPhaseOnly", "bool?", "仅出牌阶段"),
    f("enemyRandomTargetRepeats", "int?", "敌方随机单体重复次数"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("effectRefs", "list:EffectRef", "效果引用"),
    f("actionRefs", "list:SkillActionRef", "动作引用"),
    f("targetOverride", "TargetSpec?", "目标覆盖"),
    f("scriptPath", "string?", "脚本路径"),
    f("animationId", "string?", "动画 id"),
    f("sfxId", "string?", "音效 id"),
    f("tags", "list:string", "标签"),
])
define_bean("BuffDef", [
    f("id", "string", "Buff id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("iconPath", "string?", "图标路径"),
    f("maxStacks", "int?", "最大层数"),
    f("stackRule", "string?", "叠层规则"),
    f("durationType", "string?", "持续类型"),
    f("deferFirstTurnEnd", "bool?", "推迟首次回合末递减"),
    f("duration", "int?", "持续回合"),
    f("dispellable", "bool?", "旧可驱散字段"),
    f("exclusiveGroup", "string?", "互斥组"),
    f("hidden", "bool?", "隐藏"),
    f("modifiers", "list:AttributeModifierDef", "属性修正"),
    f("conditions", "list:ConditionRef", "持有者条件"),
    f("chainElementInject", "list:ChainElementInject", "连携属性注入"),
    f("applyScope", "string?", "投放范围"),
    f("hooks", "BuffEffectHooks?", "钩子"),
    f("scriptPath", "string?", "脚本路径"),
    f("params", "string?", "旧版 Buff 顶层参数（JSON 文本，保留）"),
    f("tags", "list:string", "标签"),
    f("persistAcrossLifeBars", "bool?", "跨生命条保留"),
])
define_bean("EffectDef", [
    f("id", "string", "效果 id"),
    f("kind", "string?", "效果类型"),
    f("params", "string?", "效果参数（JSON 文本）"),
    f("conditions", "list:ConditionRef", "执行条件"),
    f("targetOverride", "TargetSpec?", "目标覆盖"),
    f("scriptPath", "string?", "脚本路径"),
    f("scriptEntry", "string?", "脚本入口"),
    f("tags", "list:string", "标签"),
    f("effectRefs", "list:EffectRef", "子效果引用"),
])
define_bean("SkillActionDef", [
    f("id", "string", "技能动作 id"),
    f("kind", "string?", "动作类型"),
    f("params", "string?", "动作参数（JSON 文本）"),
    f("scriptPath", "string?", "脚本路径"),
    f("scriptEntry", "string?", "脚本入口"),
    f("actionRefs", "list:SkillActionRef", "子动作引用"),
])
define_bean("AttributeDef", [
    f("id", "string", "属性 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("defaultBase", "float?", "默认基础值"),
    f("allowNegative", "bool?", "允许负值"),
    f("minValue", "float?", "最小值"),
    f("maxValue", "float?", "最大值"),
    f("isMeta", "bool?", "元属性"),
    f("tags", "list:string", "标签"),
])
define_bean("GameplayEffectDef", [
    f("id", "string", "GameplayEffect id"),
    f("persistAcrossLifeBars", "bool?", "跨生命条保留"),
    f("displayNameId", "string?", "名称翻译键"),
    f("durationPolicy", "string?", "持续策略"),
    f("durationTurns", "int?", "持续回合"),
    f("periodTurns", "int?", "周期回合"),
    f("stackingPolicy", "string?", "叠层策略"),
    f("maxStacks", "int?", "最大层数"),
    f("modifiers", "list:AttributeModifierDef", "属性修正"),
    f("executions", "list:ExecutionDef", "执行定义"),
    f("lifestealScale", "float?", "吸血系数"),
    f("grantedTags", "list:string", "授予标签"),
    f("applicationRequiredTags", "list:string", "应用必需标签"),
    f("applicationBlockedTags", "list:string", "应用阻止标签"),
    f("ongoingRequiredTags", "list:string", "持续必需标签"),
    f("immunityTags", "list:string", "免疫标签"),
    f("removeEffectsWithTags", "list:string", "移除带标签效果"),
    f("hooks", "GameplayEffectHooks?", "钩子"),
    f("domainBuffRefs", "list:BuffRef", "领域 Buff 引用"),
])
define_bean("GameplayTagDef", [
    f("id", "string", "标签 id"),
    f("parent", "string?", "父标签"),
])
define_bean("StoryDef", [
    f("id", "string", "故事 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("author", "string?", "作者署名"),
    f("unlock", "string?", "解锁条件（JSON 文本）"),
    f("scriptPath", "string?", "脚本路径"),
    f("scriptEntry", "string?", "脚本入口"),
    f("singlePlayerOnly", "bool?", "仅单人"),
    f("ringBattlePools", "list:RingBattlePool", "环战斗池"),
    f("ringEventPools", "list:RingEventPool", "环事件池"),
    f("shopItemIds", "list:string", "商店道具列表"),
])
define_bean("OrbTypeDef", [
    f("id", "string", "充能球类型 id"),
    f("displayNameId", "string?", "名称翻译键"),
    f("descId", "string?", "描述翻译键"),
    f("iconPath", "string?", "图标路径"),
    f("isEternal", "bool?", "默认永恒"),
    f("dealsDamage", "bool?", "造成伤害"),
    f("damageKind", "string?", "伤害维度"),
    f("element", "string?", "元素属性"),
    f("perOrbAmount", "float?", "每球固定伤害"),
    f("attackBonusScale", "float?", "攻击加成比例"),
    f("triggerEffects", "list:EffectRef", "触发效果"),
    f("tags", "list:string", "标签"),
])

# 表名, 值类型, 源 JSON 目录, xlsx 文件名
TABLES = [
    ("TbCharacter", "CharacterDef", "characters", "characters.xlsx"),
    ("TbEnemy", "EnemyDef", "enemies", "enemies.xlsx"),
    ("TbBattle", "BattleDef", "battles", "battles.xlsx"),
    ("TbEvent", "EventDef", "events", "events.xlsx"),
    ("TbItem", "ItemDef", "items", "items.xlsx"),
    ("TbCard", "CardDef", "cards", "cards.xlsx"),
    ("TbSkill", "SkillDef", "skills", "skills.xlsx"),
    ("TbBuff", "BuffDef", "buffs", "buffs.xlsx"),
    ("TbEffect", "EffectDef", "effects", "effects.xlsx"),
    ("TbSkillAction", "SkillActionDef", "skill_actions", "skill_actions.xlsx"),
    ("TbAttribute", "AttributeDef", "attributes", "attributes.xlsx"),
    ("TbGameplayEffect", "GameplayEffectDef", "gameplay_effects", "gameplay_effects.xlsx"),
    ("TbGameplayTag", "GameplayTagDef", "tags", "gameplay_tags.xlsx"),
    ("TbStory", "StoryDef", "stories", "stories.xlsx"),
    ("TbOrbType", "OrbTypeDef", "orbs", "orbs.xlsx"),
]


def xml_type(t: str) -> str:
    if t.startswith("list:"):
        elem = t[len("list:"):]
        return f"(list#sep=|),{elem}"
    return t


def is_list_type(t: str) -> bool:
    return t.startswith("list:")


def is_bean_type(t: str) -> bool:
    base = t[:-1] if t.endswith("?") else t
    return base in BEANS and base not in ("string",)


def is_scalar_type(t: str) -> bool:
    base = t[:-1] if t.endswith("?") else t
    return base in ("string", "int", "float", "double", "bool")


def write_schema() -> None:
    lines = ['<?xml version="1.0" encoding="utf-8"?>', '<module name="">']
    for bname, fields in BEANS.items():
        lines.append(f'    <bean name="{bname}">')
        for fname, (ftype, fdesc) in fields.items():
            comment = f' comment="{fdesc}"' if fdesc else ""
            lines.append(f'        <var name="{fname}" type="{xml_type(ftype)}"{comment}/>')
        lines.append('    </bean>')
    lines.append("")
    for tname, vtype, _, xlsx in TABLES:
        lines.append(
            f'    <table name="{tname}" value="{vtype}" input="{xlsx}" mode="map" index="id"/>'
        )
    lines.append('</module>')
    os.makedirs(os.path.dirname(SCHEMA_PATH), exist_ok=True)
    with open(SCHEMA_PATH, "w", encoding="utf-8", newline="\n") as fp:
        fp.write("\n".join(lines) + "\n")


def normalize_raw_json(value: Any) -> str:
    if isinstance(value, str):
        return value
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"))


def normalize_value(value: Any, typ: str, path: str) -> Any:
    if typ.startswith("list:"):
        elem_type = typ[len("list:"):]
        if value is None:
            return []
        if not isinstance(value, list):
            raise ValueError(f"{path}: 期望数组，实际 {type(value).__name__}")
        return [normalize_value(item, elem_type, f"{path}[]") for item in value]
    if is_bean_type(typ):
        base = typ[:-1] if typ.endswith("?") else typ
        if value is None:
            return None
        if not isinstance(value, dict):
            raise ValueError(f"{path}: 期望对象，实际 {type(value).__name__}")
        fields = BEANS[base]
        out: dict[str, Any] = {}
        source_names = set()
        for fname, (ftype, _) in fields.items():
            src_name = KEYWORD_FIELD_RENAMES.get(fname, fname)
            source_names.add(src_name)
            if src_name in value:
                v = value[src_name]
                if src_name in RAW_JSON_FIELDS and ftype.startswith("string"):
                    if v is None:
                        continue
                    out[fname] = normalize_raw_json(v)
                else:
                    out[fname] = normalize_value(v, ftype, f"{path}.{src_name}")
            elif is_list_type(ftype):
                out[fname] = []
        unknown = set(value) - source_names
        if unknown:
            raise ValueError(f"{path}: 未知字段 {sorted(unknown)}")
        return out
    # scalar
    if value is None:
        return None
    if typ.startswith("string"):
        # flags 枚举字段可能以数组书写（如 race）
        if isinstance(value, list):
            return ", ".join(str(x) for x in value)
        if isinstance(value, bool):
            return "true" if value else "false"
        if isinstance(value, (dict,)):
            return normalize_raw_json(value)
        return str(value)
    if typ.startswith("bool"):
        return bool(value)
    if typ.startswith("int"):
        return int(value)
    if typ.startswith("float") or typ.startswith("double"):
        return float(value)
    raise ValueError(f"{path}: 未知类型 {typ}")


def cell_value(value: Any, typ: str) -> Any:
    if value is None:
        return None
    if is_list_type(typ) or is_bean_type(typ):
        return json.dumps(value, ensure_ascii=False, separators=(",", ":"))
    return value


def write_xlsx(table_name: str, value_type: str, json_dir: str, xlsx_name: str, content_root: str) -> int:
    fields = BEANS[value_type]
    wb = openpyxl.Workbook()
    ws = wb.active
    ws.title = table_name
    header = ["##var"]
    for fname, (ftype, _) in fields.items():
        complex_type = is_list_type(ftype) or is_bean_type(ftype)
        header.append(fname + "#format=json" if complex_type else fname)
    ws.append(header)
    desc_row = ["##desc"]
    for _, (_, fdesc) in fields.items():
        desc_row.append(fdesc)
    ws.append(desc_row)

    src_dir = os.path.join(content_root, json_dir)
    records: list[tuple[str, dict]] = []
    if os.path.isdir(src_dir):
        for name in sorted(os.listdir(src_dir)):
            if not name.endswith(".json"):
                continue
            with open(os.path.join(src_dir, name), encoding="utf-8-sig") as fp:
                data = json.load(fp)
            if not isinstance(data, dict):
                raise ValueError(f"{src_dir}/{name}: 顶层必须是对象")
            rid = name[:-5]
            # 忽略文件内旧 id，与旧 loader 规则一致
            data = {k: v for k, v in data.items() if k.lower() != "id"}
            data["id"] = rid
            records.append((rid, data))
    records.sort(key=lambda x: x[0])

    for rid, data in records:
        source_names = {KEYWORD_FIELD_RENAMES.get(fname, fname) for fname in fields}
        unknown = set(data) - source_names
        if unknown:
            raise ValueError(f"{json_dir}/{rid}.json: 未知字段 {sorted(unknown)}")
        row = [None]
        for fname, (ftype, _) in fields.items():
            src_name = KEYWORD_FIELD_RENAMES.get(fname, fname)
            if src_name not in data:
                row.append(None)
                continue
            raw = data[src_name]
            if src_name in RAW_JSON_FIELDS and ftype.startswith("string"):
                if raw is None:
                    row.append(None)
                else:
                    row.append(normalize_raw_json(raw))
                continue
            normalized = normalize_value(raw, ftype, f"{json_dir}/{rid}.json:{src_name}")
            row.append(cell_value(normalized, ftype))
        ws.append(row)

    for cell in ws[1]:
        cell.font = Font(bold=True)
    ws.freeze_panes = "B3"
    os.makedirs(DATA_DIR, exist_ok=True)
    wb.save(os.path.join(DATA_DIR, xlsx_name))
    return len(records)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--content-root", default=DEFAULT_CONTENT_ROOT)
    args = parser.parse_args()

    write_schema()
    total = 0
    for table_name, value_type, json_dir, xlsx_name in TABLES:
        count = write_xlsx(table_name, value_type, json_dir, xlsx_name, args.content_root)
        total += count
        print(f"{xlsx_name}: {count} rows")
    print(f"schema: {SCHEMA_PATH}")
    print(f"total rows: {total}")


if __name__ == "__main__":
    main()
