# 种族特色设计参考

> **用途**：设计新角色 / 卡牌 / 被动 / 敌人时，查阅每个种族的核心玩法特色与可搭载的机制倾向。
> **边界**：本文是**设计参考**，不是权威规格。机制的结算规则以[战斗规格](superpowers/specs/2026-07-21-combat-system-design.md)与[内容与数据规格](superpowers/specs/2026-05-17-content-mod-manager-design.md)为准；本文只汇总设计定位与落地锚点。
> **来源**：归档设计《种族玩法与全角色重构设计方案》（2026-12-07）、战斗规格附录「2026-12-08 幻想种族」、`ERace` 枚举与 `Config/mods/base-game/content/` 现行内容。

**最后修订**：2026-12-30

---

## 1. 使用原则

- **种族特色不独占机制**：种族只代表该种族的**核心玩法特色与构筑倾向**，不代表只有该种族才能使用对应机制。高费用、DOT、渐强、充能球、追打、毁灭、镭射、连锁、C 技等都是通用战斗机制，任何种族的角色、卡牌、效果都可跨族搭载。
- **双种族融合**：单种族角色可扩展为双种族；双种族采用**「主副轴融合」**，把两个种族的核心机制咬合进同一套主动技、卡牌与星级被动循环。
- **种族 × 职业正交**：职业固定为主攻 `Attack` / 防御 `Defense` / 支援 `Support`（治疗与辅助合一，不拆第四职业；界面显示「支援」）。
- **优先复用原语**：设计新内容时先查 §3 的已落地原语，不为单个种族在通用管线里加特判。

### 1.1 角色套件设计守则（2026-12-30）

基于母机等角色重构经验，新增或重做角色套件时遵循以下 5 条原则：

1. **定位纯化**：主攻 / 防御 / 支援不跨定位堆砌他职效果（支援避免塞护盾/防御/反击，主攻避免塞护盾/治疗/回复量）；专属卡属性严格遵循「生命 + 本定位主属性」（每卡 `生命 + 其他属性 × 10 = 40`）。
2. **核心机制张力与博弈闭环**：避免「小奶 + 小盾 + 小充能」式保守凑数；围绕血线拉扯、费用/弃牌风险收益、盘面改造或资源转化建立明确决策点，并让四张专属卡服务于该核心闭环。
3. **避免角色间同质化**：每个角色的星级被动与主动技应有不可替代的构筑锚点（如定点替换充能钉、跨色 `[协同]`、结算不减半引爆、`[机匣]` 弹药消耗等），不复用其他角色已占用的被动模板。
4. **支援角色的团队与构筑杠杆**：支援卡与被动应优先向团队与体系倾斜资源（队友临时能量、攻击/回复拐、全队手牌滤抽、跨色弹珠协同），避免只给自己回能或推进度。
5. **单卡职责单一清晰**：每张专属卡聚焦 1–2 个强且明确的核心职责（纯滤抽、大奶+队友回能、纯攻击拐、缓回铺垫、高费终结等），避免把多个弱效果硬拼在一张卡上。

---

## 2. 种族特色总纲

| 种族 | 枚举 | 核心定位 | 关键机制 / 规则特征 | 现有角色（元素·职业） |
|---|---|---|---|---|
| 动物 | `Animal` | 弹珠撞钉 & 普攻 | 物理弹跳、叠 `Count`、加发射球数、追打、普攻增伤 | 嘉极（红·主攻）、阿努比斯（红·主攻）、卡特（红·防御）、克鲁克斯（蓝·主攻）、莱因哈特（黄·防御）、玄羽（绿·支援） |
| 人族 | `Human` | 卡牌伤害 & 出牌 | 卡牌直伤、多段牌伤、出牌频率与手牌构筑联动 | 巴赫（绿·主攻）、爱因斯坦（黄·主攻）、花伶（蓝·主攻）、珀尔修斯（绿·支援）、图灵（蓝·防御）、冯·诺依曼（红·支援） |
| 天文 | `Astronomy` | 充能球特化 | 回合末基础产球仅 1 颗；天文主导高频产球、控队列与多次满 7 球星爆 | 南门二（黄·支援）、参宿四（红·防御）、北落师门（蓝·主攻）、海山二（绿·主攻）、人马座A*（黄·主攻）、羲和（红·防御） |
| 神 | `God` | 主动技加速 & 技能炮 | 内部运转加速技能进度，可外挂当加速器；阶层炮 / 每回合限 1 次技能炮 / 主动技能炮 + 技能增伤 | 宙斯（黄·防御）、丘比特（蓝·支援）、阿努比斯（红·主攻）、巴赫（绿·主攻）、珀尔修斯（绿·支援）、羲和（红·防御）、墨菲斯（蓝·防御） |
| 机械 | `Machine` | 防御 & 反击 | 延续神族「自循环 + 外挂」逻辑：叠甲护盾、受击反击输出、防御运转 | 威龙（绿·防御）、玄羽（绿·支援）、花伶（蓝·主攻）、母机（黄·支援）、恩尼格玛（红·主攻） |
| 学术 | `Academic` | 运转 + 多球 + 充能撞钉 | 抽弃与回能运转；增加弹珠数量 + 充能撞钉（每球限触发 1 次充能） | 爱因斯坦（黄·主攻）、图灵（蓝·防御）、冯·诺依曼（红·支援）、南门二（黄·支援）、母机（黄·支援）、沙罗曼达（红·主攻）、克罗塞尔（蓝·防御） |
| 龙 | `Dragon` | 成长叠层 & 面板压制 | 跨回合 / 跨波永久叠层、高面板、队伍最大生命上限参与结算 | 雷诺（绿·支援）、克鲁克斯（蓝·主攻）、威龙（绿·防御）、沙罗曼达（红·主攻）、海德拉（绿·防御）、德古拉（红·支援）、应龙（黄·主攻） |
| 恶魔 | `Demon` | `Count` 直接特化 | **毁灭 X**（直接加本回合普攻 `Count`）、**镭射**（8 方位 × 7 档粗细，默认无色可带色） | 嘉极（红·主攻）、帕格尼尼（蓝·支援）、德古拉（红·支援）、克罗塞尔（蓝·防御） |
| 灾厄 | `Calamity` | 负面侵蚀 & 排他光环 | 负面状态叠加 / 引爆、燃烧撞钉；**排他双刃剑**：对应种族获强 Buff，非对应种族吃 Debuff | 海山二（绿·主攻）、海德拉（绿·防御） |
| 未知 | `Unknown` | 盘面操控 & 规则转化 | **撞钉生成**、**资源转化**（如防 / `Count` / 球互转）、**弹珠 / 撞钉染色** | 参宿四（红·防御）、北落师门（蓝·主攻）、恩尼格玛（红·主攻） |
| 旋律 | `Melody` | 回合循环增幅 & 渐强 | 周期循环递增增幅 / 周期生钉，配合**渐强**（连续 `+1` 增费出牌触发特效）与**渐弱** | 卡特（红·防御）、帕格尼尼（蓝·支援）、阿里翁（蓝·支援） |
| 英雄 | `Hero` | 连锁 & 羁绊集结 | **连锁**（弹珠 / 撞钉触发额外撞钉命中）+ **羁绊集结**（队伍多种族 / 多元素跨族协战增幅，与灾厄形成镜像） | 莱因哈特（黄·防御）、阿里翁（蓝·支援）、应龙（黄·主攻） |
| 天使 | `Angel` | C 伤特化 & 费用操控 | 降低 `cp` 阈值、增幅 `C-Count` 与 C 技收益；手牌**临时增 / 减费**、特定费用与高费每多 1 费额外增幅 | 丘比特（蓝·支援）、拉斐尔（黄·支援） |
| 幻想 | `Fantasy` | 高费用 & 持续伤害 | 打出**实际支付费用**达阈值（通常 `≥ 3` 费，含临时增费结果）触发高费联动与溢价叠 DOT；回合末或额外引爆放大持续输出 | 人马座A*（黄·主攻）、墨菲斯（蓝·防御） |
| 不死 | `Undead` | 地形改造 & 虚无 | **虚无**：盘底上方生成只反弹弹珠的底墙，弹珠获得生命周期；**地形改造**（移动 / 开关底墙）；**弹珠特殊改造**（移除重力、幽体、单球虚无） | 玄冥（蓝·主攻）（敌人：不死幽灵、恶念） |
| 植物 | `Plant` | 特殊碰撞物生成 & 撞钉成长 | **特殊碰撞物生成**（类似弹珠的飞行碰撞体：玉米粒 / 石榴籽，撞钉只触发命中 / 记分）；**撞钉数值成长**（命中 / 回合点数成长、半径成长） | 拉斐尔（黄·支援） |
| 水族 | `Fish` | 弹珠力度·尺寸·浪潮 | 增加弹珠发射力度与弹珠大小；**浪潮**（弹珠命中撞钉时在后方生成扇形水浪，触发沿途撞钉被命中效果并在碰墙时镜面反弹）；**掉落鱼跃**（任意物品掉落盘底时召唤鱼跃命中撞钉，与虚无天然互斥） | 玄冥（蓝·主攻） |
| 昆虫 | `Insect` | 滞空 & 时间轴特化 | 增加弹珠向上动量；按弹珠两次撞击间隔时间获得增幅；按弹珠存活时间周期触发增益 | 暂无 |

落地状态备注：

- **不死**：虚无 / 地形改造 / 弹珠特殊改造（含单球虚无与球级 Count 倍率）已落地为通用原语；已接入玄冥（不死|水族，蓝·主攻）。
- **水族**：发射力度 / 弹珠大小缩放与**浪潮**（含碰墙反射）已落地为通用原语；「掉落鱼跃」待后续角色接入。
- **昆虫**：机制原语待后续角色接入。
- **植物**：特殊碰撞物生成（Spawn 撞钉效果）与撞钉数值成长已落地为通用原语；当前仅拉斐尔（天使|植物，黄·支援）以占位内容接入，待重新设计。
- **未知**：撞钉生成与染色已有通用原语；「资源转化」尚未见通用原语，按内容侧实现。
- **英雄**：连锁原语已落地；「羁绊集结」尚未实现。已接入莱因哈特（动物|英雄）、阿里翁（旋律|英雄）、应龙（龙|英雄），技能与卡牌待重新设计。
- **幻想 / 旋律**的特色机制（高费、DOT、渐强、渐弱）已落地为通用原语，其它种族可自由搭载。

---

## 3. 通用机制原语（已落地，可跨族搭载）

| 原语 | 关键口径 | 代码锚点 |
|---|---|---|
| 爆弹（Bomb） | 6 档大小（小 → 激烈/全屏），按弹珠半径缩放；`SCP` 每球独立统计 | `Src/mod/combat/marble/MarbleMechanicsTypes.cs`、`MarbleBoard.Mechanics.cs` |
| 镭射（Laser） | 8 方位（小键盘映射，朝盘面中心）× 7 档粗细；默认无色可带色；不计入 CP / SCP | `MarbleMechanicsTypes.cs`、`MarbleBoard.Mechanics.cs`、`effects/SkillActionExecutor.cs` |
| 连锁（Chain） | 弹珠或撞钉持有，消耗次数额外触发目标撞钉 `OnPegHit`；非递归、不计入 CP / SCP | `MarbleMechanicsTypes.cs`、`MarbleBoard.Mechanics.cs`、`effects/SkillActionExecutor.cs` |
| 充能撞钉（Charge Peg） | 每颗弹珠单次在场对同一充能钉最多生效 1 次 | `MarbleMechanicsTypes.cs`、`MarbleBoard.Mechanics.cs` |
| 燃烧撞钉（Burning） | 灾厄向的盘面持续效果 | `MarbleMechanicsTypes.cs`、`MarbleBoard.Mechanics.cs` |
| 撞钉生成 / 染色 / 盘面重置 | `TryAddPeg`（内容侧 `spawnpeg`）、`RecolorRandomPegs`、`ResetBoard`（`ResetMarbleBoard` 仍为预留入口，暂无内容调用） | `MarbleBoard.cs`、`MarbleBoard.Mechanics.cs`、`effects/SkillActionExecutor.cs` |
| 毁灭（Destruction） | 直接增加本回合普攻 `Count + X` | `effects/SkillActionExecutor.cs`、`marble/MarbleRuntime.cs` |
| C 技与 `CP` / `C-Count` | 每球独立统计物理撞击；`C-Count` 按角色槽位累计；弹珠阶段后统一 `SettleCSkill` | `normalattack/NormalAttackRuntime.CSkill.cs` |
| 渐强 / 渐弱 | 连续打出严格 `+1` / `-1` 递增实际费用时等级 `+1`，否则重置为 `1` | `Condition/BuiltinCombatConditions.cs`、`runtime/CombatSimulation.cs` |
| 费用操控 | `ModifyCardCost`（`handrandom` / `handall` 临时增减费）；高费溢价 `costThreshold` + `perExcessCostStacks` | `effects/SkillActionExecutor.cs`、`effects/DamageScaling.cs` |
| 持续伤害（DOT） | 伤害类别 `EDamageCategory.Dot`、标签 `debuff.dot`；`DotDamageDealtScale` / `DotDamageTakenScale`；`DetonateBuff` 可按标签引爆 | `Config/Luban/Data/buffs.xlsx`、`effects.xlsx`（导出 `tbbuff.json`、`tbeffect.json`） |
| 多球 / 追打 | `TeamBaseBallsBonus`（本轮基础发球数加成）；追打 `trait.follow_up` | `normalattack/FollowUpAttack.cs`、`effects/` |
| 充能球 | 红 / 蓝 / 绿 / 黄四色元素球；永恒词条（上限 3 颗）；黑洞球 | `Src/mod/combat/orbs/` |
| 虚无 / 地形改造 | 盘底上方的反弹底墙 + 弹珠生命周期；`SetVoidField` / `MoveVoidFloor` / `setvoidfield` / `movevoidfloor`；`grantnextballvoidorcountscale`（单球虚无 / 已虚无改 Count ×1.5） | `MarbleBoard.cs`、`MarblePhysics.cs`、`effects/SkillActionExecutor.cs` |
| 弹珠特殊改造 | `MarbleBallTraits`：移除重力（`IgnoreGravity`）、幽体（`GhostThroughPegs`，不反弹但仍触发撞钉效果）、单球虚无（`VoidBound`，仅该球受底墙反弹并带默认生命周期）；球级 `CountMultiplier` | `MarbleBallSpec.cs`、`MarbleBall.cs`、`MarblePhysics.cs`、`SkillActionExecutor.cs` |
| 浪潮（Tide） | 水族原语：`MarbleBallWaveEffect` 沿弹珠碰撞前速度反方向发出扇形水浪（`Small / Normal / Large / XLarge`），碰墙（含虚无底墙）镜面反射（最多 3 次），单道浪潮对每枚撞钉最多命中 1 次；不计入 CP / SCP、不膨胀撞钉、不递归；全队 `MarbleWaveTierBonus` 提升档位 | `MarbleActiveWave.cs`、`MarbleBoard.Waves.cs`、`MarbleBallEffects.cs`、`SkillActionExecutor.cs` |
| 弹珠力度 / 尺寸 / 无色球 | 轮值角色作用域：`ExtraColorlessBalls`、`MarbleLaunchSpeedScale`、`MarbleBallSizeScale`（受 `MaxBallRadius` 约束） | `AttributeIds.cs`、`CombatSimulation.Marble.cs`、`MarbleRuntime.cs` |
| 噬命（DevourLife） | 直接扣除队伍最大生命上限的 `percent%`（向下取整，至少 1 点），绕过护盾 / 减伤 / 受击钩子，允许归零自杀 | `ContentEnums.cs`、`effects/SkillActionExecutor.cs` |
| 特殊碰撞物生成 | `EMarblePegEffectKind.Spawn`：直击时环状生成类似弹珠的飞行碰撞物（玉米粒 / 石榴籽），与撞钉碰撞只触发「被命中 / 记分」且不增加撞钉半径，不触发「被弹珠撞击」；速度、寿命、次数可配 | `MarbleMechanicsTypes.cs`、`MarbleBoard.cs`、`SkillActionExecutor.cs` |
| 撞钉数值成长 | 命中点数成长 / 回合点数成长 / 回合半径成长，受最大半径与合并规则约束 | `MarbleBoard.cs`、`MarbleBoard.Mechanics.cs`、`SkillActionExecutor.cs` |

---

## 4. 种族在内容侧的用法

- **枚举**：`ERace` 为 `[Flags]`（`Src/domain/content/definitions/ContentEnums.cs`），角色与敌人的 `race` 均可多值（如 `undead_ghost` = `Undead, Unknown`；部分敌人仍为单值，如 `kyle` = `Human`）。
- **筛选条件**：优先走通用条件 `IdentityMatch`（战斗规格 §14.7），不为单个种族新造条件类型；需要队伍人数或卡牌属性联动时复用 `PartyCountAtLeast` / `CardPlayedThisTurn` / `SettledCardMatches` 的 `raceAny` 参数，不 per-种族单写条件。
  - 主体维度：`raceAny` / `raceAll`（`raceAll` 列表内取「且」）。
  - 队伍维度：`partyRaceAny` + `partyMinCount`；人数筛选默认取「或」，`matchAll: true` 取「且」。
  - 计数缩放：`PartyCountScaled` 的 `countRaceAny`。
- **现行按种族筛选的内容示例**：各角色星级被动（`Config/Luban/Data/buffs.xlsx` → `tbbuff.json` 中的 `*_passive_p*`）、`bach_passive_p4` / `von_neumann_passive_p4`（`PartyCountAtLeast` + `raceAny`）、`reinhardt_passive_p2`（`CardPlayedThisTurn` + `raceAny`）、`eta_p2_in_faction` / `eta_p2_out_faction`（灾厄排他双刃剑）。`fantasy_race_resonance` 已有定义但当前未被任何内容引用，仅作后续接入样例。
- **本地化键**：`UI_RACE_*`（`Resource/Locale/strings.csv`），多标志展示用「、」连接。

---

## 5. 设计新内容时的检查清单

- 种族特色是否复用了 §3 的既有原语，而不是新造特判？
- 双种族角色是否做到主副轴咬合，而不是两套机制简单叠加？
- 种族 / 属性筛选是否走 `IdentityMatch`，而不是新增条件类型？
- 新增种族是否同步补齐：`ERace` 枚举、`UI_RACE_*` 本地化键、图鉴筛选、本文 §2？
- 技能 / 卡牌 / 被动描述是否符合[内容与数据规格 §21](superpowers/specs/2026-05-17-content-mod-manager-design.md) 文案规范（治疗、己方全体增益等）？
- 角色定位、机制张力、差异化、团队杠杆与单卡职责是否符合 §1.1 角色套件设计守则？

---

## 6. 来源与维护

- 设计意图来源：[种族玩法与全角色重构设计方案](archive/superpowers/plans/2026-12-07-race-and-character-refactor-design.md)（§1.1 正交骨架、§4 十三大种族玩法总纲、§5 角色重构总表）。
- 幻想种族与通用原则：战斗规格附录「2026-12-08 幻想种族：高费用与持续伤害（DOT）机制」。
- 枚举收敛与 DTO：内容与数据规格 §15.1（种族收敛）、`ERace` 枚举。
- **维护**：新增 / 调整种族特色或落地新的种族机制原语时更新本文；机制结算规则本身仍回写对应规格。
