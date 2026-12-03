# 弹珠与撞钉颜色及治疗 Count 过渡设计

> **状态**：已并入[战斗规格 §12 / §16](../../superpowers/specs/2026-07-21-combat-system-design.md)与[Run 规格 §14](../../superpowers/specs/2026-06-22-run-mod-design.md) 并归档（2026-12-03）；权威规则以活规格为准。  
> **归属**：遵循 [AGENT.md §4 / §8](../../../AGENT.md)。  
> **日期**：2026-12-03

---

## 1. 目标与本期范围

### 1.1 本期交付内容

1. **6 色颜色模型与元素映射**：为弹珠和撞钉引入 `None`（无颜色 / 白色）、`Red`（红）、`Yellow`（黄）、`Green`（绿）、`Blue`（蓝）、`Pink`（粉）6 种颜色，并建立与角色/卡牌元素 `EElement` 的双向映射。
2. **默认颜色与随机生成**：弹珠默认为无颜色（白色），分裂/衍生球默认继承母球颜色；撞钉在开战生成、动态新增与重置盘面时，从红/黄/绿/蓝/粉 5 色中纯均匀随机选取。
3. **重叠合并选色**：不同颜色撞钉合并时，按参与合并的撞钉数量加权随机选色；白色不参与合并候选（仅当参与合并的撞钉全为白色时结果为白色）。
4. **治疗 `HealCount` 与阶段结算**：弹珠与撞钉碰撞（以及非弹珠飞行道具/状态钩子记分）时，只要来源或撞钉任一方为粉色，不增加普攻 `Count` 而改为增加治疗 `HealCount`；弹珠阶段结束时，按轮值角色的回复量结算队伍共享血量回复（先治疗，再普攻）。
5. **UI、血条预览与完整结算过场**：替换当前按点数着色的盘面配色为真实 6 色表现；待发队列标出弹珠颜色；面板同时展示普攻与治疗 Count；己方共享血条实时显示预计回血；阶段结束提供完整版粉色主题「治疗点数 × 回复量 = 总治疗」Balatro 风格过场动画。

### 1.2 本期明确不做

- 红、黄、绿、蓝四色的专属盘面机制或触发效果（本期仅做好颜色数据流、映射与表现，不附加额外属性效果）。
- 类似 `trait.follow_up` 的非轮值队友治疗协同/追奶机制。

---

## 2. 颜色模型与元素映射

### 2.1 `MarbleColor` 枚举

在 `KemoCard.Mod.Combat.Marble` 下新增独立枚举 `MarbleColor`（不直接修改 `[Flags] EElement`，避免把白色和粉色混入角色/卡牌元素体系）：

| 枚举成员 | 语义 | 说明 |
|---|---|---|
| `None = 0` | 无颜色（白色） | 弹珠默认色；撞钉随机生成池不包含此项 |
| `Red = 1` | 红色 | 对应火/红元素语义 |
| `Yellow = 2` | 黄色 | 对应电/黄元素语义 |
| `Green = 3` | 绿色 | 对应草/风/绿元素语义 |
| `Blue = 4` | 蓝色 | 对应水/蓝元素语义 |
| `Pink = 5` | 粉色 | 治疗系专用色；碰撞记分转入治疗 `HealCount` |

### 2.2 与 `EElement` 的双向映射

提供纯静态映射助手（位于 `KemoCard.Mod.Combat.Marble`），供后续颜色与角色属性联动复用：

1. **`MarbleColor` → `EElement`**：
   - `Red` ↔ `EElement.Red`
   - `Yellow` ↔ `EElement.Yellow`
   - `Green` ↔ `EElement.Green`
   - `Blue` ↔ `EElement.Blue`
   - `None`、`Pink` → `EElement.None`（同时提供 `TryToElement(MarbleColor, out EElement)`，仅四原色返回 `true`，明确区分“无对应属性”与有效元素）。
2. **`EElement` → `MarbleColor`**：
   - 单一元素标志（`Red` / `Yellow` / `Green` / `Blue`）映射为对应 `MarbleColor`；`EElement.None` 映射为 `MarbleColor.None`。
   - 提供 `TryFromSingleElement(EElement, out MarbleColor)`：对复合多元素标志（如 `Red | Blue`）返回 `false`，避免静默丢位。

---

## 3. 默认颜色、随机生成与分裂继承

### 3.1 弹珠颜色（`MarbleBallSpec.Color`）

- 在 `MarbleBallSpec` 上新增 `MarbleColor Color`（默认参数为 `MarbleColor.None`，即无颜色 / 白色）。
- `MarbleRuntime.BaseBallSpec`、每回合基础发球及 `NormalAttackCount` 追加的待发球均为 `MarbleColor.None`。
- 通过效果向待发队列 `EnqueueBall` 添加弹珠时，未显式指定颜色则默认为 `MarbleColor.None`；显式指定时按指定颜色入队。
- **场上分裂 / 衍生球**：通过 `TrySpawnActive` 由已有弹珠分裂/衍生出新球时，若未显式覆写颜色，默认**继承母球（触发来源弹珠）的 `Color`**。

### 3.2 撞钉颜色（`MarblePegDefinition.Color` / `MarblePeg.Color`）

- `MarblePegDefinition` 新增可选 `MarbleColor? Color`（缺省为 `null`，表示按随机池生成）；运行期 `MarblePeg` 持有非空的 `MarbleColor Color`。
- **5 色均匀随机池**：固定为 `[Red, Yellow, Green, Blue, Pink]`，每色概率 **20%**，**纯随机无保底**。
- **适用范围**：
  1. 开战预设点位抽取 18 枚撞钉（`MarbleBoardLayout.CreateRandomPegs`）；
  2. 战斗中动态新增撞钉（`MarbleBoard.TryAddPeg` 在 `definition.Color` 为 `null` 时）；
  3. Boss 出场/切条等通过 `ResetBoard` 重置盘面且新钉未显式指定颜色时。
- **确定性随机约束**：
  - 所有逻辑层随机选色统一使用战斗模拟器的 `MarbleRng`（`combat.marble` 随机流，从 `RunSeed` 派生并注入 `MarbleBoard`），确保同种子在无头测试、正常渲染、飞行倍速及关闭特效下结果完全一致。
  - 独立无头构造 `new MarbleBoard()` 未传入外部随机流时，内部使用固定确定性兜底随机流（与 `MarbleBoardLayout.CreateDefaultPegs` 同构）。
  - 瞄准预测 `MarbleRuntime.PredictNextLaunch` 保持纯只读，绝不消耗随机流。

---

## 4. 撞钉重叠合并选色规则

当撞钉膨胀或动态增钉触发重叠合并（`MarbleBoard.MergeComponent`）时，合并后新撞钉的颜色按**参与合并的撞钉数量加权随机**（方案 B）：

1. **构建候选池**：遍历本次合并集合 `component` 中的每一枚撞钉，收集所有 `peg.Color != MarbleColor.None` 的颜色（不去重）。
   - 示例：2 枚红钉 + 1 枚粉钉合并 → 候选池为 `[Red, Red, Pink]`，红色选中概率为 **2/3**，粉色选中概率为 **1/3**。
   - 示例：1 枚白钉（`None`）+ 1 枚蓝钉（`Blue`）合并 → 候选池为 `[Blue]`。
2. **白色排除规则**：
   - `MarbleColor.None`（白色）**不参与**有色候选抽取；
   - **仅当参与本次合并的所有撞钉全部为 `MarbleColor.None` 时**，合并结果才为 `MarbleColor.None`。
3. **同色免抽优化**：
   - 若筛选后的有效候选池为空（全白），直接取 `MarbleColor.None`；
   - 若有效候选池中所有元素均为同一种颜色，直接取该颜色，**不消耗随机数**；
   - 仅当有效候选池存在至少两种不同颜色时，消耗 1 次 `MarbleRng` 从候选池中均匀抽取 1 个索引。
4. **连锁合并**：
   - 若一轮合并后新钉继续与其他撞钉重叠触发连锁合并，每一轮产出的新钉先确定自身颜色，再以单个实体身份（权重为 1 枚当前新钉）参与下一轮合并的候选池构建。
5. **事件同步**：`MarblePegMergedEvent` 新增 `MarbleColor ResultColor` 字段，供表现层与音效消费。

---

## 5. 双 `Count` 计分规则与生命周期

### 5.1 双计数定义

`MarbleBoard` 与 `MarbleRuntime` 在保留现有普攻 `Count` 的同时，新增 `HealCount`：

- `Count`：本轮累计**普攻点数**（每轮从 0 开始，饱和至 `int.MaxValue`）。
- `HealCount`：本轮累计**治疗点数**（每轮从 0 开始，饱和至 `int.MaxValue`）。

### 5.2 粉色分流判定

每次有效记分（增量 `gained64 = (long)multiplierPoints * pegPoints`，按 `int.MaxValue` 饱和）：

- **粉色分流条件**：当 **来源颜色为 `MarbleColor.Pink` 或 目标撞钉颜色为 `MarbleColor.Pink`**（任意一方为粉色）时：
  - 本次增量计入 **`HealCount`**；
  - 普攻 **`Count` 不增加（+0）**。
- **双粉碰撞**：当弹珠和撞钉**同时为粉色**时，按正常 **1 倍**增量计入 `HealCount`，不做翻倍或额外叠加。
- **非粉色碰撞**：双方均不为粉色时，维持原规则，增量计入普攻 `Count`。
- **三段式撞钉钩子统一口径**：
  - 弹珠物理撞击（`OnPegStruckByBall` → `OnPegHit` → `OnPegScored`）、非弹珠飞行道具命中（`TryTriggerPegHit`）以及燃烧等非命中效果记分（`TryTriggerPegScore`），全部共用同一粉色分流规则——只要目标撞钉为粉色或触发来源携带粉色，均计入 `HealCount` 而非 `Count`。
- **事件与上下文同步**：
  - `MarblePegHitEvent`、`MarblePegScoredEvent` 与对应钩子上下文 `MarblePegHitContext` / `MarblePegScoreContext` 补充 `IsHeal`（或得分类型标记）、`TotalCount`、`TotalHealCount`，以及 `MarbleBallLeftEvent` / `MarbleBallStuckEvent` / `MarbleStepResult` 同步携带最新 `HealCount`。

### 5.3 生命周期

`HealCount` 与普攻 `Count` 生命周期完全一致：

- 每个玩家回合进入 `BeginTurn` / `ResetRound` 时归零；
- 不跨回合继承，也不跨波次继承；
- 活跃球困球回收、玩家点击提前结束时，保留当前已累计的 `HealCount` 并锁定用于本轮结算。

---

## 6. 弹珠阶段结束的治疗结算与执行顺序

### 6.1 结算顺序（`CombatStateMachine.ResolveEndPlayerTurn`）

玩家回合结束进入 `CardExecution` 结算时，按以下固定顺序执行：

1. **先结算弹珠治疗**：根据 `Marble.HealCount` 结算队伍共享生命回复；
2. **再结算弹珠轮值普攻与追打**：调用 `NormalAttacks.SettleMarbles(simulation, simulation.Marble.Count, simulation.MarbleMarkedEnemyIndex)`；
3. **收尾与阶段流转**：执行 `FlushOnDamagedHits()` → `CheckEndConditions()` → 推进至 `Enemy` 阶段（或清波/判胜）。

> **先治疗的意义**：若普攻触发敌方反伤/亡语机制，先回血能抬高血线避免意外暴毙；若普攻直接清场换波或判胜，本轮攒出的治疗也已稳妥写入队伍共享 HP 并带入下一波/下一战。

### 6.2 治疗数值口径

- **属性统一**：「治疗量」与「回复量」是同一个概念，统一读取角色属性 **`AttributeIds.HealPower`**（`AttributeIds.Healing` 为历史遗留无读取键，不启用）。
- **归属角色**：与轮值普攻完全对称，取本轮**轮值角色**（`OwnerSlotIndex = NormalAttackRuntime.ResolveSlotIndex(TurnNumber, PlayerTeam.Characters.Count)`；被封印角色仍正常担任轮值角色）。
- **单点有效治疗与总治疗公式**：
  - 单点有效治疗：`UnitHeal = MathF.Max(0f, owner.HealPower * MarbleHealScale) * MathF.Max(0f, 1f + owner.HealingDealtScale)`
    - 其中 `MarbleHealScale` 缺省为 `1.0f`（与普攻 `CombatConstants.NormalAttackScale` 对称）；
    - 吃轮值角色的 **`HealingDealtScale`**（治疗输出倍率）；
    - **不吃**卡牌连携 `CurrentChainBonus` 与充能球加成 `CurrentOrbHealingBonus`。
  - 本轮总治疗量：`RawTotalHeal = HealCount * UnitHeal`。
- **跳过条件**：
  - `HealCount <= 0`、`OwnerSlotIndex < 0` 或 `RawTotalHeal <= 0f` 时，直接跳过治疗结算，不写血量、不发治疗表现事件。
- **目标与溢出截断**：
  - 治疗目标固定为玩家队伍共享生命账本（`CombatTargetRef.PlayerTeam`），通过 `PlayerTeam.HealShared(rawTotalHeal)` 写入；
  - 超过队伍 `MaxHp` 的部分直接截断（**不转化为护盾**），符合战斗规格 §1.2 / §1.3 唯一账本约定；
  - 发射 `HealedEvent(source: Player(ownerSlotIndex), target: PlayerTeam, amount: actualHealed)` 记录实际写入血量。
- **纯预演复用**：提供无副作用的 `PreviewMarbleHeal(CombatSimulation, int healCount)`（与实弹结算共用公式与轮值口径），供共享血条预览调用。

---

## 7. 视觉、UI、血条预览与结算过场

### 7.1 替换盘面颜色方案（`MarbleBoardCmp`）

- 移除原先 `ResolvePegColor` 与 `BallTint` 中「按点数 / 连击热度把撞钉和弹珠染成青 / 绿 / 金 / 玫瑰粉」的逻辑，改为严格按 `MarbleColor` 渲染：
  - **白色（`None`）**：冷银白（高对比度，边缘带浅青/银灰描边以与深紫背景区分）；
  - **红（`Red`）**：高饱和朱红/烈焰红；
  - **黄（`Yellow`）**：明亮琥珀金黄；
  - **绿（`Green`）**：清亮翠绿；
  - **蓝（`Blue`）**：电光天蓝；
  - **粉（`Pink`）**：明亮樱粉/品红（与红色在色相和明度上明显拉开，可选在粉色撞钉上加极简十字/柔粉外环提升治疗辨识度）。
- **影响范围**：
  - 发射口待发球预览色、场上活跃球本体与拖尾、撞钉本体与点亮状态、冲击波与火花颜色全部跟随对应 `MarbleColor`；
  - 撞钉与弹珠的点数高低改由**中心数字、尺寸与光晕/描边层级**体现，不再覆写颜色；
  - 撞击粉色撞钉（或粉色弹珠撞击任何撞钉）产生的飘字采用粉色治疗前缀/样式（如 `+N 治疗` 或粉色 `+N`），与普攻点数飘字视觉区分。

### 7.2 面板统计、累加器与待发队列文案

- **`MarblePanelCmp` 统计栏 & `MarbleBoardCmp` 累加器**：同时显示普攻 `Count` 与治疗 `HealCount`（通过 `Resource/Locale/strings.csv` 本地化格式串配置，避免硬编码中文）。
- **`MarbleQueueText` 待发队列**：条目文案加入弹珠颜色标注（如 `1. 白色 · 点数 1 · 半径 12` / `2. 粉色 · 点数 2 · 半径 12`），颜色名称均走本地化键。

### 7.3 队伍共享血条预计回血预览

- 在 `HpBarCmp`（以及 `CombatWin` 刷新己方共享血条处）接入预计回血预览：
  - 弹珠阶段中，当 `HealCount > 0` 且预计可恢复量 `> 0`（或预测血量高于当前血量）时，共享血条文本显示为「`当前HP → 预计HP / 最大HP`」，采用绿色/粉色正向回血高亮并带轻微数值弹跳；
  - 取整口径与 `PlayerTeamState.SharedHp`（`MathF.Round`）保持一致；
  - 离开弹珠阶段时清除预览；弹珠阶段内若主动技、消耗品或 Buff 改变 `HealPower`、`HealingDealtScale` 或当前共享血量，立即刷新预览（与敌方血条预演同步）。

### 7.4 完整版治疗结算过场动画

- **逻辑/表现分离**：
  - 逻辑层在 `CombatPresentationEvent.cs` 新增治疗结算揭示事件（例如 `MarbleHealSettlementRevealEvent(int SlotIndex, int TotalHealCount, float HealPower, float ResultHeal)`，或统一揭示事件附带模式枚举）；
  - 仅记录数值，不直接驱动节点。
- **表现播放（`MarbleSettlementFxCmp` + `CombatAnimator` + `CombatWin`）**：
  - 复用 `MarbleSettlementFxCmp` 架构扩展粉色治疗主题配色（治疗点数筹码 + `× 回复量` 粉色卡片 + 治疗结果横幅 + 粉/白星芒与冲击波），按本地化键展示「治疗点数 / 回复量 / 总治疗」；
  - 结算过场完成后，按事件流顺序继续播放 `HealedEvent`（队伍血条动画上涨 + 回血飘字）及角色动作。

---

## 8. 已确认边界细则（2026-12-03 拍板）

1. **治疗结算过场触发条件**：
   - 当 `HealCount > 0` 但轮值角色有效回复量 `<= 0` 时，**跳过**治疗结算与过场；
   - 当 `HealCount > 0` 且有效回复量 `> 0` 时，**无论当前队伍是否已满血，均发出并播放治疗结算过场**（仅实际写入血量 `> 0` 时发出 `HealedEvent`）。
2. **同回合同时存在 `HealCount > 0` 与 `Count > 0` 时，两段过场的衔接方式**：
   - 主盘面留在背景上，等 1 次 `MarbleSettlementPreDelay` 后**先播治疗过场 → 紧接直接播普攻过场（不再重复等待前摇）→ 两段过场全部播完后再收起主盘面**，随后舞台依次执行回血与角色攻击动作。
3. **弹珠阶段中途释放主动技/消耗品「直接清场」时的 `HealCount` 去留**：
   - 若中断前本轮已累计 `HealCount > 0`，在清场中断进入换波/判胜前，**先静默结算这笔 `HealCount` 给队伍回血**（不播结算过场）。
