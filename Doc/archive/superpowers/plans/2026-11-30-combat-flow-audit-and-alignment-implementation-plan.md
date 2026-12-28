# 战斗系统全链路审查与对齐实现文档（`refactor/single-player-marble`）

> **日期**：2026-11-30  
> **审查基准分支 / 提交**：`refactor/single-player-marble`（`08a0033`，2026-11-26）  
> **状态**：已归档（2026-12-27）——P0/P1/T1–T14 已于提交 `b546b1c` 落地并写入活规格；仅余少量低优先级 T15 死代码清理项，正文保留备查。  
> **定位**：基于 2026-11-24 单机三人队、即时出牌、全队共享 10 张手牌、五槽共享消耗品与弹珠阶段轮值普攻的最新权威规格，对全量战斗相关系统逐行审阅，梳理已落地能力、定位所有规格偏差与边界缺陷，并给出分阶段可落地的修复与补齐方案（支持拆分给本机 `codex` 辅助并行开发与测试回归）。

**权威依据：**
- [战斗系统规格（唯一战斗权威，2026-11-24 修订）](../specs/2026-07-21-combat-system-design.md)（§1–§16、2026-10-06/09 补充、§12 弹珠阶段与轮值普攻）
- [权威总规格（2026-11-24 修订）](../specs/2026-05-11-kemo-card-design.md)（§1–§5）
- [Run 模块设计规格（2026-11-25 修订）](../specs/2026-06-22-run-mod-design.md)（§1–§15，重点 §14 战斗界面与表现管线、§15 共享道具与地图）
- [内容与数据规格](../specs/2026-05-17-content-mod-manager-design.md)（§12–§15）
- [项目 Agent 规则唯一权威](../../AGENT.md)（§3 硬性约定、§4 权威规格链）
- 历史归档参考：[单机三人队重构决策](../../archive/superpowers/specs/2026-11-18-single-player-refactor-decisions.md)、[弹珠阶段设计](../../archive/superpowers/specs/2026-11-23-marble-phase-design.md)

**审阅范围：**
- 核心战斗模拟与即时出牌：`Src/mod/combat/**`（状态机、共享牌堆与弃牌配额、指令/目标/嘲讽、多生命条/召唤/机制、效果/动作/伤害管线、Buff、充能球、条件、表现事件）
- 弹珠物理与轮值普攻：`Src/mod/combat/marble/**`、`Src/mod/combat/normalattack/**`、`Src/mod/combat/runtime/CombatSimulation.Marble.cs`、`Src/mod/run/Ui/Combat/Marble*.cs`
- GAS 与内容准入：`Src/domain/gas/**`、`Src/domain/content/{validation/ContentDefinitionValidator,validation/ContentSynchronousCycleValidator,GameDefinitionRegistry}.cs`、`Src/mod/combat/CombatContentValidator.cs`
- 战斗 UI 与 Run 接线：`Src/mod/run/Ui/Combat/**`、`Src/mod/run/Ui/Items/**`、`Src/mod/run/{RunController,RunMod,RunDto,PlayerRunState,RingBattleSelector}.cs`、`Src/mod/run/adventure/RunAdventureService.cs`
- 出货内容全量核查：`Config/mods/base-game/content/**` 与 `Config/mods/base-game/content/translations/strings.csv`

**范围排除（显式后置项，本计划不强行实装）：**
- `costScaling` 动态费用来源、非 Energy 费用类型（`Health` / `Gold` / `Discard` / `X`）
- 敌方队伍账本（`ETargetScope.Team` 指向敌侧）
- 元素克制 / 抗性消费方、`ERole.Elementist` 专属联动、奶妈 `Count` 转治疗/增益
- 卡牌直伤口径全面改为「无视防御」（§12.1 注明留待后续统一调整）
- 角色/卡牌因旧连携、固定手牌槽停用而产生的全新技能重做内容设计（本计划先清账文档/文案/校验与引擎接口，并固化连携反向吸纳契约）
- 正式美术资源（敌方序列帧、充能球/弹珠美术特效、回合结算摘要）

---

## 1. 已实现能力总览（对照 2026-11-24 权威规格）

`refactor/single-player-marble` 已完成单机三人队、即时出牌、全队共享 10 张手牌、五槽消耗品与弹珠阶段首版原型骨架；`Src/mod/combat` 保持纯 C# 无头模拟、通过值记录 `CombatPresentationEvent` 与界面解耦。

| 规格域 | 关键已落地内容 | 主要实现入口 | 对齐度 |
|---|---|---|---|
| **§1.1–§1.3 参与者、多生命条与共享 HP** | 3 人出战（`SlotCount = 3`）、共享 HP 账本与 `WriteSharedHp` 持久写、分槽 D2 / `Team` 账本一次、禁槽位治疗、`DamagePipeline`（规则 → 免疫 → 1:1 可消耗护盾 → 致命保护 → 写入 → 命中与损血事件）、多生命条/固定循环/优先动作/召唤/战斗机制扣血、吸血绕过 `HealingDealtScale` | `PlayerTeamState.cs`、`EnemyUnit.cs`、`EnemyLifeBarRuntime.cs`、`EnemySummonRuntime.cs`、`BattleMechanismRuntime.cs`、`DamagePipeline.cs`、`GameplayEffectApplicator.cs` | 骨架完整，但存在**敌方 `Health` 基值脱节（P0）**、**死敌继续跑 Buff 并被治疗复活（P0）**、优先动作覆写延迟、换波机制回合差 1、敌方阶段死亡未短路等缺陷 |
| **§2–§4 即时出牌、共享 10 手牌与抽弃** | `BattleStart → Player → Marble → CardExecution → Enemy`；出牌即时扣费离手结算入墓地（无队列/确认/优先级）；全队共享牌堆与 10 张手牌上限（`TeamCardPiles`）；角色级封印；主动技弃牌配额二分匹配（`DiscardPlan`）；玩家阶段清波保留回合与手牌 | `CombatStateMachine.cs`、`TeamCardPiles.cs`、`CombatCommandValidator.cs`、`DiscardPlan.cs`、`DiscardSelection.cs`、`PlayerPhasePipeline.cs` | 主干清晰；存在**定向抽牌抽牌堆非空时不洗墓地**、首回合抽牌口径待按「首回合额外抽 X 张」改造、BattleStart 被动与修饰顺序倒置等问题 |
| **§5 主动技蓄力链与阶段权限** | `activeSkillChain`、`S` 计数（含首回合 +1，达 `Cap` 停涨）、自动最高档、扣累计阈值 `T_k` 留溢出资、载荷内 `+S` 连发、玩家/弹珠双阶段可放与 `cardPhaseOnly` 门闩 | `CharacterBattleInstance.cs`、`CombatStateMachine.cs`、`CombatTargeting.cs` | 引擎门闩已就绪，但 **0 个出货技能配置 `cardPhaseOnly: true`**，导致 3 个弃牌主动技在弹珠阶段进入无法交互的 `PickDiscard` 冻结弹珠、2 个纯出牌期主动技白扣满额 `S` 空过 |
| **§11 充能球系统** | FIFO 7 槽共享队列、≥3 手动 / 满 7 自动、`Orbs` 内容管道、回合末 1 属性球 + 1 攻球 + `TurnEndOrbBonusCount` 复制、`AutoOrbPowerScale`/`OrbDamageScale` 掩码/`OrbHealingScale` | `OrbRuntime.cs`、`OrbQueue.cs`、`BuiltinOrbTypes.cs` | 存在魔法球忽略 `MagicDamageTakenScale`、全队负攻产球者失效、批内未重查活敌/新敌、卡内触球上下文泄漏、`RecordOrbsTriggered` 晚于钩子 |
| **§12 弹珠阶段与轮值普攻** | 纯 C# 无头 1/60s 物理、重力、三壁反弹 + 开放底界、4 枚固定钉、基础 2 球 + `NormalAttackCount`、活跃上限 20、瞄准预览复用 `MarblePhysics.Advance`、提前结束（清场预演 / 首球后 12 秒）、困球 3s/1.5s 监测、轮值公式 `(TurnNumber - 1) % 3`（被封印照常轮值）、Count 分配与追打/转盾、跨波继承盘面、缩略/大屏/主盘面 UI 与倍速/模态暂停 | `Src/mod/combat/marble/**`、`NormalAttackRuntime.Marble.cs`、`CombatSimulation.Marble.cs`、`MarbleBoardCmp.cs`、`MarblePanelCmp.cs` | **§12.5 撞钉膨胀/附加效果/连锁合并/球位推出完全未实现**；`ContactEpsilon == DetachMargin` 致迟滞失效；贴墙/贴钉向外运动产生虚假 `Time=0` 碰撞；擦边漏检；敌方负嘲讽与 UI 割裂；追打预览与实弹分叉；弹珠 UI 存在弹窗取消隐藏主盘面与高亮非法目标缺陷 |
| **§13–§15 Buff、条件、领域与停用项** | 角色/敌人 Buff 容器、条件休眠、`Turns` 独立层计时、`Independent`、`deferFirstTurnEnd`、领域 `domainBuffRefs`、`DispelDebuffs`、7 类 Combat 条件；固定手牌槽与旧连携/批量出牌钩子已停用 | `BuffRuntime.cs`、`BuffInstance.cs`、`TeamDomainManager.cs`、`CombatEffectLifecycle.cs`、`BuiltinCombatConditions.cs` | 存在 `ExclusiveGroup` 破坏同 ID `Refresh`、到期 0 层误注册修饰符、休眠跑钩子且漏清 `oncePer*`、开战/换波 `Wave`/`UntilNextTurnStart` 立刻被清、`attacker` 非伤害反打自己、GAS 回落绕过阻断、周期 GE 串味与跨波敌人别名、11 个出货负面 Buff 标签写错等 |
| **§16 & Run §14–§15 表现、UI 与 Run 接线** | 不可变纯值表现事件、`CombatPresentationDirector`、`CombatAnimator` + 水泡特效、扇形共享手牌与拖拽出牌、五槽共享消耗品（弹珠期禁弃置）、遗物隐藏与旧存档兼容、战败完整回滚、3 人编队与全被动挂载 | `CombatWin.cs`、`CombatWin.Hand.cs`、`HandFan.cs`、`CombatAnimator.cs`、`RunController.cs`、`RunAdventureService.cs`、`RunConsumableDlg.cs` | **`CombatWin.OnOpen` 缺 `CheckBattleEnd` 致开战即终局永久软锁（P0）**；`SyncFromState` 漏 1→1 换波；`CombatAnimator` 多处读终态；`SharedModifiers` 未接线；`GameDefinitionRegistry` 缺级联移除；大量重构失效被动文案未同步 |

---

## 2. 全景偏差与缺陷清单（按严重度分级）

### 2.1 P0 — 阻断核心玩法 / 数值损坏 / 死敌复活 / 永久软锁（最高优先级）

| 编号 | 模块 | 位置 | 规格依据 | 偏差与实测影响 |
|---|---|---|---|---|
| **P0-1** | GAS / 敌方生命 | `Src/mod/combat/runtime/EnemyUnit.cs:102-105,116,124,149`<br>`Src/mod/combat/effects/DamagePipeline.cs:67`<br>`Src/mod/combat/effects/CombatEffectExecutor.cs:523`<br>`Src/mod/combat/effects/SharedHpSettlement.cs:167,178` | 战斗规格 2026-10-06「共享生命持久写入」「统一损血口径」 | **敌方 `Health` 仅写 `CurrentValue`、`BaseValue` 脱节**（`EnemyUnit` 构造后 `Health.BaseValue == 0f`；伤害、治疗与换条均未同步 `BaseValue`，`SharedHpSettlement.RunOnTarget` 回退亦未恢复 `BaseValue`）。任何 Instant `Health` 修饰符按 `BaseValue` 计算，会导致轻伤秒杀或治疗反扣血；一旦 `Health` 进聚合器，`RecalculateAll()` 将瞬间清零或复活敌人。 |
| **P0-2** | Buff / 治疗 | `Src/mod/combat/buffs/BuffRuntime.cs:570-571`<br>`Src/mod/combat/effects/CombatEffectExecutor.cs:516-549`<br>`Src/mod/combat/effects/SharedHpSettlement.cs:162-173` | 战斗规格 2026-10-06「GE 驱动」；`EnemyUnit.Heal` 语义 | **阵亡敌人继续运行 Buff 钩子并可被治疗复活**：`BuffRuntime.EnumerateContainers` 未跳过 `!enemy.IsAlive`；`RejectSlotHealTargets` / `ApplyHeal` / `SharedHpSettlement.RunOnTarget` 仅跳过 `IsAwaitingLifeBar` 而未跳过 `!enemy.IsAlive`。在 [training_dummy.json](file:///d:/Godot_v4.7.2-stable_mono_win64/Projects/kemo_card/Config/mods/base-game/content/battles/training_dummy.json) 双木桩战中，击杀 1 只后下回合初即被 `training_dummy_regeneration` **满血复活**。 |
| **P0-3** | 战斗 UI / 开战流转 | `Src/mod/run/Ui/Combat/CombatWin.cs:190-214`<br>`Src/mod/combat/statemachine/CombatStateMachine.cs:86-88` | 战斗规格 §1.1.1；Run 规格 §14.1 | **`CombatWin.OnOpen()` 清空 `Presentation` 且未调用 `CheckBattleEnd()`**。若 Wave 0 `entryMechanisms`（或 `onWaveStart` / `RunTurnStart`）在 `RunBattleStart` 直接导致 `Defeat` / `Victory`，进入 `CombatWin` 后所有交互被禁用且不弹胜负弹窗，**玩家永久软锁**；同时首波入场机制扣血（如 `undead_discovery` Wave 1 扣 25%）表现动画被完全吞掉。 |

---

### 2.2 P1 — 机制语义偏差、弹珠核心缺口、界面功能损坏与内容失效

#### A. 即时出牌、共享牌堆、首回合抽牌、阶段机与嘲讽
- **P1-1（定向抽牌在抽牌堆非空时不洗墓地）**：`Src/mod/combat/TeamCardPiles.cs:73-84` — `TeamCardPiles.Draw` 仅在 `_draw.Count == 0` 时洗回 `_grave`。当 `requiredOwner.HasValue`（如阿努比斯主动技 `FillHand` 或角色定向抽牌）且抽牌堆里只剩队友的牌、自己牌全在墓地时，`_draw.FindLastIndex(...)` 返回 `-1` 直接 `break`，**抽 0 张且不洗墓地**。
- **P1-2（首回合抽牌口径与已拍板设计不符）**：`Src/mod/combat/statemachine/CombatStateMachine.cs:80`、`Src/mod/combat/statemachine/PlayerPhasePipeline.cs:32-39` — 当前 `BattleStart` 硬编码抽满 10 张，随后 `PlayerPhasePipeline` 首回合跳过抽牌却仍执行 `character.ClearDrawModifiers()`，吞掉开战被动/修饰/遗物投放的抽牌修正。按已拍板设计，应改为**第 1 回合开始时走统一抽牌步骤并附加首回合额外抽 `X` 张**，抽完后再清除抽牌修正。
- **P1-3（多生命条、波次与敌方阶段 4 处边界缺陷）**：
  1. `Src/mod/combat/runtime/EnemyUnit.cs:167-183`：`RefreshPriorityAction` 在切换优先动作时直接 `ActionCount = NextAction!.ActionCount`，击杀同伴刷新意图即静默抹除玩家施加的 `SetActionCount(2)` 延迟。
  2. `Src/mod/combat/runtime/CombatSimulation.cs:580-607,650,677`：点击结束回合后清波（`continuePlayerTurn == false`），`EnterNextWave` 在 `BeginNextTurn`（`TurnNumber++`）之前执行 `InitializeEnemy`，使新波敌人 `LifeBarEnteredTurn` 记为旧回合号，新波首条生命 `turnStartMechanisms` 全部提前 1 回合引爆。
  3. `Src/mod/combat/runtime/EnemyLifeBarRuntime.cs:25-28`、`CombatStateMachine.cs:366-407`：敌方行动循环结束未将 `EnemyActionIndex` 置为结束哨兵（且 `CombatTurnCoordinator.Start` 切回 `Player` 前 `Phase` 仍为 `Enemy`），导致回合末/回合初对新召唤或跳过行动的多生命条敌人破条时误挂 0 血换条免疫。
  4. `Src/mod/combat/statemachine/CombatStateMachine.cs:85-95,366-401`：`ExecuteEnemyPhase` 循环内未在 `PlayerTeam.IsDefeated` 时 `break`（前置敌人击杀玩家后，后续敌人继续出手并跑 `ResolveTurnEnd()` 产球）；`RunBattleStart` 在 `ApplyEnemyInitialBuffs()` / `FireWaveStart()` 后缺少终局检查。
- **P1-4（嘲讽口径四端割裂 + 敌方多目标解析退化）**：
  - `Src/mod/combat/CombatTargetResolver.cs:57-94`、`Src/mod/combat/CombatTargeting.cs:110-121`、`Src/mod/combat/normalattack/NormalAttackRuntime.Marble.cs:476-495` vs `Src/mod/run/Ui/Combat/CombatTauntMark.cs:41-78`：UI 在 `[0, -2, 0]` 时标出 0 嘲讽角色准星，但敌方 AI、玩家选目标与弹珠标记均写成 `highest > 0` / `MathF.Max(0, taunt)`，忽略负嘲讽（且 `ResolveLegalMarks` 缺浮点容差）。按已拍板口径，四端须统一为**全队非全 0 即仅保留等于最大值（容差 `1e-4`）者**。
  - `Src/mod/combat/CombatTargetResolver.cs:47-49`：敌方非 `All/RandomN` 且 `TargetCount > 1` 在 `legal.Count <= spec.TargetCount` 时误退化为 `[legal[0]]`。
- **P1-5（弹珠阶段主动技/弃牌/取消交互 3 处损坏）**：
  1. `Config/mods/base-game/content/skills/*.json` + `CombatWin.cs:300,382-383,413-418,584,625-630,1270-1279`：全仓 **0 个技能设置 `cardPhaseOnly: true`**。在弹珠阶段释放 3 个选牌弃置主动技（`alpha_centauri_centaur_alpha`、`einstein_myriad_grace`、`einstein_charge_one`）会进入 `PickDiscard`，但此时手牌隐藏、点击被拒、确认键被倍速键覆写且弹珠被 `_ui.HasPending` 冻结；释放 `anubis_tomb_officiant` 与 `betelgeuse_orion_alpha` 则白扣满额 `S` 而全部效果空过。
  2. `Src/mod/run/Ui/Combat/CombatWin.cs:505-524,950-956`：弹珠阶段进入友方选目标主动技（隐藏 `_marbleMain`、显示 `_allyStage`）后点击消耗品槽，`OnConsumableRequested` 仅调用 `_ui.ClearPending()` 未 `SyncFromState()`；若玩家取消 `RunConsumableDlg`，**弹珠主盘面永久隐藏无法继续发射**。
  3. `Src/mod/run/Ui/Combat/CombatWin.cs:869-873`：弹珠阶段处于 `PickActiveTarget` 时，`if (inMarblePhase) targetable = legalMarks.Contains(i) || targetable;` 仍将所有可标记敌人高亮为可点击目标，点选后报错。

#### B. 弹珠物理引擎、撞钉合并与轮值普攻
- **P1-6（§12.5 撞钉膨胀、附加效果、连锁合并与球位推出未实现）**：`Src/mod/combat/marble/MarblePeg.cs:3-25`、`Src/mod/combat/marble/MarbleBoard.cs:11,55-110,236-258` — `MarblePeg` 不可变、无附加效果与变径接口；`MarbleBoard._pegs` 为定长数组且未校验初始重叠；缺重叠合并（相切保留、点数相加、面积加权圆心、`min(maxR, √Σr²)`、连锁合并至稳定、三壁裁剪、主钉优先保留至多 1 份附加效果、合并后球沿自由空间法线推出并记入 `ContactedPegIds` 不计分）；`TrySpawnActive` 无法显式传入触发分裂的 `pegId`，且 `LegalizeSpawn:101` 退化法线硬编码 `(0, -1)` 可能把球推进顶墙；技能/动作尚未提供加球/改钉原语。
- **P1-7（`ContactedPegIds` 迟滞区为零）**：`Src/mod/combat/marble/MarblePhysicsConfig.cs:58-61,141-144`、`MarblePhysics.cs:361,393` — `ContactEpsilon = 0.5f` 且 `DetachMargin = 0.5f`，零迟滞带宽，且 `Validate()` 未禁止 `DetachMargin <= ContactEpsilon`；弹珠在接触临界距离抖动或被 `LegalizeSpawn` 推至 `limit + ContactEpsilon` 时易因浮点误差脱离再重计分。
- **P1-8（贴墙/贴钉向外运动误报 `Time = 0` 碰撞与迭代耗尽）**：`Src/mod/combat/marble/MarblePhysics.cs:214-244,119-149` — `FindEarliestCollision` 对 `position.X - radius <= 0` 等边界重叠未检查法向入射速度（`Dot(velocity, normal) < 0`），球被裁剪到墙边后向外运动时仍触发虚假 0 时刻碰撞，污染 `FirstCollisionPoint` 并空耗 `MaxCollisionsPerStep`（当 `ContactSkin == 0` 时单步位移直接卡死）。
- **P1-9（高速擦边可能穿过 `ContactEpsilon` 区间漏计分）**：`Src/mod/combat/marble/MarblePhysics.cs:90-125,235,353-367` — 扫掠求交半径为 `r_ball + r_peg`，而 `CollectContacts` 仅在步起止点与碰撞点按 `r_ball + r_peg + ContactEpsilon` 采样。默认发射速度（`9.33`/步）大于某些擦边弦长（如 `6.99`），导致高速弹珠穿过擦边容差带而漏计 `Count`。
- **P1-10（弹珠追打预览 vs 实弹分叉 + `FollowUpAttack` 非 invariant 解析）**：
  - `Src/mod/combat/normalattack/NormalAttackRuntime.Marble.cs:193-224,442`：`SettleMarbles` 基础普攻致死后 `DamagePipeline` 触发 `RefreshEnemyPresenceConditions`（可切换如嘉极 P2 的攻防 Buff），随后按击杀后状态建追打 `StrikeProfile`；而 `ForecastPlan` 按击杀前状态算追打，致预览扣血 / `CanClearWithMarbles` 与实弹不一致。
  - `Src/mod/combat/normalattack/FollowUpAttack.cs:73`：`float.TryParse` 缺少 `NumberStyles.Float, CultureInfo.InvariantCulture` 与 `float.IsFinite`。
- **P1-11（`MarbleBoard.Step` 与 `StepPhysics` 逻辑重复且遍历顺序相反，缺步边界终局检查）**：`Src/mod/combat/marble/MarbleBoard.cs:129-226`、`Src/mod/combat/runtime/CombatSimulation.Marble.cs:50-59` — `Step()` 正序遍历 `_balls`，`StepPhysics()` 倒序遍历且整段重复；`StepMarble()` 未在每步后调用 `CheckEndConditions()`，未来接入撞钉命中伤害效果时无法在飞行途中立即清场中断。

#### C. 伤害、Buff、充能球与 GAS 生命周期
- **P1-12（`ChainBonusScale` 参数可伪造 + GAS 回落绕过阻断与深度预算）**：
  - `Src/mod/combat/effects/GameplayEffectApplicator.cs:39-41`、`CombatEffectExecutor.cs:402-415`、`SkillActionExecutor.cs:381-385`：`GameplayEffectApplicator` 未覆写/清零 `SetByCallerChainBonusScale`，内容/脚本参数传 `"ChainBonusScale": 9` 即可直接伪造乘算增伤；且两条伤害通道对 `CurrentChainBonus` 处理不对称。
  - `Src/mod/combat/effects/CombatEffectExecutor.cs:400-437,494-525`：GE 因 GAS 标签阻断（`ApplicationRequiredTags`/`ApplicationBlockedTags`/`ImmunityTags`）或深度 32 / 步数 4096 预算拒绝返回 `false` 时，错误回落到直伤/直疗，绕过阻断与预算护栏。
- **P1-13（`ExclusiveGroup` 破坏同 ID `Refresh` / `Add` / `Independent`）**：`Src/mod/combat/buffs/BuffRuntime.cs:102-137` — 互斥组冲突筛选未在 `StackRule != Replace` 时排除同 ID 实例，导致已出货的宙斯（`zeus_lord_guard`/`zeus_charged_guard`）与珀尔修斯（`perseus_valor_debuff`/`perseus_valor_empowered`）重放时被误删重建（违背 `Refresh`）。
- **P1-14（`FireTurnEnd` 0 层误注册修饰符、事件倒序与刷新残缺）**：`Src/mod/combat/buffs/BuffRuntime.cs:386-407`、`Src/mod/combat/buffs/BuffInstance.cs:106-118` — 最后一层到期（`Stacks == 0`、`IsExpired == true`）时先以 `0` 注册修饰符再移除（`Multiply`/`Override` 修饰 `MaxHealth` 会瞬间裁 `SharedHp` 为 0 误杀队伍，修饰 `Shield` 会误触 `onShieldDepleted` 并清空 `_consumed`）；`OnRemove` 先于 `BuffRemovedEvent`（玄羽乌翎动画倒序）；移除循环未复查 `instance.IsExpired`；`RefreshDuration` 在 `_stackTurns` 空时未恢复 `Stacks = 1`。
- **P1-15（休眠 Buff 违约触发钩子/漏清账 + 开战/换波 `Wave`/`UntilNextTurnStart` 立即被清）**：
  - `Src/mod/combat/buffs/BuffRuntime.cs:126,142,144,167,194,264,273,303-305,405,421-424,519`：`OnApply`/`OnStackChanged`/`OnRemove` 未检 `!instance.IsDormant`（如冯·诺依曼 P4 在休眠队友上冗余触发）；`FireTurnStart`/`FireWaveStart` 跳过休眠实例导致漏清 `oncePerTurn`/`oncePerWave`。
  - `CombatStateMachine.cs:55-94`、`CombatSimulation.cs:650-655`、`BuffRuntime.cs:415`、`CombatTurnCoordinator.cs:46`：`FireWaveStart` 在 `BattleStartSkills`/`InitialBuffs`/`ApplyEnemyInitialBuffs` 之后清 `Wave` Buff；`CombatTurnCoordinator.Start` 在开战/换波后首回合立即清 `UntilNextTurnStart` Buff（如入场技能触发宙斯 P4 致命免疫立刻失效）。
- **P1-16（`hookTargets: "attacker"` 非伤害反打自己 + `BuffRuntime` 缺毒/封印免疫 + 换条误清领域 Buff）**：
  - `BuffRuntime.cs:629-634`、`CombatTargetSelector.cs:35-55,93`：命中 `"attacker"` 后未从参数剥离 `hookTargets`，后续 `ApplyBuff`/`SetActionCount`/`DispelDebuffs` 等再次解析失败回落 `[source]` 反打自己。
  - `BuffRuntime.cs:83-84`：仅检 `VirusTag`，遗漏 `PoisonTag` / `SealedTag` 免疫检查；且 `CharacterBattleInstance.IsSealed` 仅查 `Asc.Tags` 未查 `Buffs.HasTag`。
  - `BuffRuntime.cs:227-229`、`EnemyLifeBarRuntime.cs:43-54`：`ResetEnemyLifeBar` 未跳过 `IsDomainOwned` 且换条后未 `RefreshDomainBuffs()`，导致花伶领域随 Boss 换条消失。
- **P1-17（充能球 5 处运行时缺陷）**：`Src/mod/combat/orbs/OrbRuntime.cs:222,236-275,308,342-357`、`DamageScaling.cs:166-179` —
  1. L308 漏传 `orbType.DamageKind`，**魔法球忽略 `MagicDamageTakenScale`**；
  2. L345 `bestValue = -1f`，全队攻击 `≤ -1` 时产球者退化为 `-1`；
  3. L222 `AliveEnemies` 批前拍一次，后续球对死敌空耗预算且漏打中途召唤的新敌；
  4. 卡内自动触球未挂起 `CurrentCardType`/`CurrentCardSourceIndex` 且嵌套触球未清 `CurrentOrbHealingBonus`，`ResolvePhysicalCardBonus` 未核对来源等于当前出牌者；
  5. L275 `RecordOrbsTriggered` 晚于 `FireOrbTriggered`/`FireOrbAutoTriggered`。
- **P1-18（`CombatEffectLifecycle.ExecutePeriodic` 4 处缺陷）**：`Src/mod/combat/runtime/CombatEffectLifecycle.cs:12,21,30-42,55-85,100-107` — 周期 GE 保留过期卡牌 `SetByCaller`；忽略 `effect.Stacks`；跨波后旧敌人 `SourceAsc → (Enemy, i)` 别名命中新波第 `i` 号敌人；批内已死敌人继续执行周期与钩子。
- **P1-19（`AbilitySystemComponent` 与 `TeamDomainManager` 生命周期缺陷）**：
  - `Src/domain/gas/AbilitySystemComponent.cs:58-96,141-142,172-180,245-261`：`OnTurnEnd` 先减时长再派发 `OnTurnEnd` 钩子致末回合跳过；`OnTurnStart` 延迟 `RecalculateAll` 使周期/钩子读旧值；回合内标签变化不刷新 `OngoingRequiredTags` 休眠；`RegisterEffectModifiers`/`ExecuteInstantValues` 忽略 `OrbDamageScale` 的 `ElementMask`。
  - `Src/mod/combat/runtime/TeamDomainManager.cs:136-188,204-249`、`SkillActionExecutor.cs:257-274`：跨波后移除旧敌领域 Buff 发生 `(Enemy, i)` 索引别名；替换新域失败前已销毁旧域；敌方 `SetDomain` 写玩家领域；外部 `RemoveGameplayEffect` 孤立领域状态；`AddDomainBuff` 重入可重复挂 Buff；`BuildInfiniteDomainEffect` 漏复制 `LifestealScale`。
- **P1-20（`DamagePipeline` / `ShieldLifecycle` / `TeamMaxHealthCoordinator` / `AttributeAggregator` 边界）**：
  - `DamagePipeline.cs:45-54,229-255` + `ShieldLifecycle.cs:17-26`：`onShieldDepleted` 在 `RunBefore` 破盾瞬间同步触发，事件早于 `EnemyAttackHitEvent`/`DamageDealtEvent` 且若新授护盾会污染 `ShieldAbsorbed`；`SharedHpLocked` 或已阵亡后仍消耗护盾。
  - `TeamMaxHealthCoordinator.cs:45-62`：未越界也写 `SharedHp`（违背 §1.2），`RecomputeAndClamp` 双重 `ClampHealth()`，负角色 `MaxHealth` 扣减队友血池。
  - `AttributeAggregator.cs:8,34-39,68-79,130-136` + `CombatAscFactory.cs:61-62`：同 `Order` 多 `Override` 依赖 `Dictionary<Guid, ...>` 复用槽位顺序不可复现；`AttributeDefDto` 的 `AllowNegative`/`MinValue`/`MaxValue` 未执行。

#### D. 表现管线、CombatWin 与 Run 接线
- **P1-21（`CombatWin` 换波对账缺陷 + `CombatAnimator` 读终态）**：
  - `Src/mod/run/Ui/Combat/CombatWin.cs:860-861`：`SyncFromState()` 仅判 `_enemies.Count != EnemyTeam.Enemies.Count`，漏检同人数换波（如 `awakening_brothers` 1→1 换波，节点继续绑着已死 Wave 0 敌人）。
  - `Src/mod/run/Ui/Combat/Presentation/CombatAnimator.cs:86,105,282,315,380`：`RefreshBuffs`、`RefreshOrbs`、`RebuildEnemies`、`AddSummonedEnemy` 读取批后终态而非事件载荷，导致同批内获得的新球提前显形、瞬时 Buff 跳过、多段叠层跳变或跨波 Buff/敌人错位。
- **P1-22（`SharedModifiers` 未接线且 BattleStart 顺序倒置）**：`Src/mod/run/RunDto.cs:9,27-32`、`PlayerRunState.cs:8,16-20`、`RunController.cs:304-316,429-444`、`CombatStateMachine.cs:55-64` — `RunModifierDto` 仍为已废除 per-slot float 袋，无 `RunMod.SharedModifiers`（`SkillRef + charges`），`StartBattle` 未注入 `battleStartSkills`，`EndBattle(true)` 未扣减/移除消耗型 `charges`；且 `CombatStateMachine.RunBattleStart` 先跑 `BattleStartSkills` 再挂 `InitialBuffs`（角色被动），倒置总规格 §2.2 / 战斗规格 §6.1 顺序（**1. 全部被动 → 2. 修饰技能 → 3. 遗物开战技能 → 4. 冻结补满**）。

#### E. 内容准入校验与出货内容
- **P1-23（内容校验与注册表 5 处缺口）**：
  1. `Src/domain/content/GameDefinitionRegistry.cs:46-53`：`Rebuild` 单轮校验移除，缺迭代级联移除，父定义保留悬空引用。
  2. `Src/domain/content/validation/ContentDefinitionValidator.cs:179-196`、`CombatContentValidator.cs:16-38`：两处均未校验 `CharacterDto.ActiveSkillChain[].SkillId` 在 `Store` 中存在。
  3. `ContentDefinitionValidator.cs:544-607,764-774`：`ApplyGameplayEffect`/`RemoveGameplayEffect` 与 `SetDomain` 均未校验 `gameplayEffectId` 在 `Store` 中存在。
  4. `CombatContentValidator.cs:50-109`：`TryValidateHealTargeting` 遗漏 `ItemDto.UseSkillRefs`/`BattleStartSkillRefs` 与所有 `ActionRefs` 通道治疗。
  5. 缺少对交互式弃牌/纯出牌期主动技是否标注 `cardPhaseOnly: true` 的内容校验；多处数字校验未防 `NaN`/`±Infinity`；引用级 `Params` 覆盖校验覆盖不全。
- **P1-24（出货数据 2 处数值/标签错误）**：
  - `Config/mods/base-game/content/effects/potion_heal.json` + `CombatEffectExecutor.cs:480-487` + `CombatStateMachine.cs:210`：漏配 `"healPowerScale": 0`，且 `UseConsumableCommand` 以当前操控角色为 `source`，导致治疗药水同时吃该角色的 `HealPower` 与 `HealingDealtScale`（按已拍板须固定回 20）。
  - **11 个出货负面 Buff 标签错误**，无法被 `BuiltinBuffTags.IsDebuffTag`（仅认 `"debuff"` / `"debuff.*"` / `"combat.state.sealed"`）识别驱散：
    - 使用 `"buff.debuff"`（10 个）：`cupid_peace`、`perseus_battle_pressure`、`perseus_mirror_weakness`、`perseus_valor_debuff`、`perseus_valor_empowered`、`reinhardt_normal_attack_vulnerable`、`turing_attack_down`、`turing_damage_taken_up`、`turing_magic_def_down`、`turing_radix_weaken`。
    - 使用 `"buff.active"`（1 个）：`kagi_roar_weakness`。
- **P1-25（2026-11-24 重构后出货内容失效与文案漂移清账）**：
  - **6 条完全/部分失效但 `strings.csv` 仍宣称生效的被动**：`chalux_passive_p2`（`chainElementInject` 无读取方）、`einstein_passive_p4`（属性生效但连携部分无读取方）、`von_neumann_passive_p2`（`ChainTierAtLeast` 恒假）、`kagi_passive_p4`（`AttachSlotBuff` 空过）、`mother_machine_passive_p2`（`onSlotChargeTriggered` 永不触发）与 `mother_machine_passive_p4`（`AttachSlotBuff` 空过）、`xuanyu_passive_p2`（`AttachSlotBuff` 空过）。
  - **12 条槽位免疫 P1 被动**（11 条完全无用 + `xuanyu_passive_p1` 槽位免疫无用、仅 `onApply` 生效）文案仍宣称免疫手牌槽效果。
  - **2 个敌方入场技能静默空过但文案未标空过**：`kyle_entry_brand`（`awakening_brothers`）、`bear_entry_storm`（`forest_black_bears`）。
  - **3 张空过卡 + 2 个空过/半空过主动技**（`einstein_photoelectric`、`bach_fugue`、`chalux_absolute_resolve`、`mother_machine_super_operator`、`chalux_glacial_overflow`，文案已标无效果，待后续角色重做批次替换）以及 3 个空壳被动遗留的孤立 JSON（`anubis_trigger_frenzy`/`anubis_frenzy`、`cupid_blue_card_heal`、`perseus_apply_pressure`）。

---

### 2.3 P2 / P3 — 体验细节、代码合规与工程卫生汇总

- **P2-1（`AGENT.md §3` 生命周期与跨模块访问违规）**：
  - `CombatWin.cs:83,87-90,163`：`_itemSlots.ConsumableRequested` 在 `OnReady()` 赋值、`OnExitTree()` 置空、未在 `InitEvent()` 重绑；`member.ReleaseRequested` / `_actor.ReleaseRequested` 写在 `OnReady()` 且离场未清理。
  - `CombatActiveSkillTips.cs:139`、`MarkedCardIconCmp.cs:93`、`ItemArtLoader.cs:20` 直接读 `AppRoot.Services`（违背 `Facade<T>()` 约定）。
  - 残留死文件与孤立 `.uid`：`MarkedCardIconCmp.cs/.tscn/.uid`、`SlotChargeCmp.cs/.tscn/.uid`、`CombatMarkedCards.cs.uid`、`ChainCalculator.cs.uid`、`SlotTimerRuntime.cs.uid`、`BuffListCmp`/`BuffIconCmp` 中的 `SlotTimer` 死分支。
- **P2-2（弹珠 UI 与交互打磨）**：
  - 提前结束按钮禁用时未设置 `_btnConfirm.TooltipText` 说明未满足原因（§12.6）。
  - `EnemyUnitCmp` 缺失敌方嘲讽视觉标识（§12.9）。
  - `ApplyMarbleLayout(false)` 未清除敌人 `◎` 标记与血条 `→` 预测；`RefreshInteractivity:995` 在弹珠期播动画时隐藏而非禁用倍速按钮；2× 倍速在无球飞行瞄准期也加速 12 秒提前结束计时；右键取消瞄准未查 `IsCombatCovered()`；`HpBarCmp.SetMarbleForecast` 混用取整当前值与浮点剩余值；困球窗口仅查端点净位移未查最大活动范围且首帧偏置 1 步。
- **P2-3（`CombatWin` 弹窗异步校验与待选态清理）**：
  - `CombatWin.CastActiveSkill:1230-1251` 弹窗回调未复查 `Phase`/封印/`CardPhaseOnly`/越界；ESC/切人等正常取消路径未清理 `_discardPlan` 与 `_discardTargets`。
  - `UnitTweens.MoveToAsync` / `CombatAnimator.ResolveApproachPosition` 在 `FitScaleBox` 缩放 `< 1` 时混用全局坐标差与局部 `OffsetTransformPosition`。
- **P2-4（效果/动作通道对称性与弹珠门闩消耗）**：
  - `CombatEffectExecutor.ApplyBuffEffect` 漏支持 `stacks`/`stackMultiplier`/`requiredEnemyTag`；`ApplyDamage`/`ApplyHeal` 先写 `["Amount"]` 后拷 `parameters` 可被覆盖；`SkillActionExecutor.ApplyGainResource("energy")` 漏发 `EnergyChangedEvent`，`"currentenergy"` 无变化仍发事件；`ApplyFillHand` 未校验 `EDiscardChannel.ActiveSkill`；`ApplyGainOrbPerPlayedCard` 未校验玩家侧。
  - 弹珠阶段被过滤空过的效果在 `CombatEffectExecutor.ExecuteEffectRefCore:117-121` 提前消耗了 `oncePerTurn`/`oncePerWave`/`oncePerCombat` 门闩；遗留效果委托 `SkillActionExecutor` 双重扣减深度/步数预算。
- **P2-5（弹珠伤害边界）**：`NormalAttackRuntime.Marble.cs:212,257-258,608-617` — `SettledAttack.Depleted`/`RemainingHealth` 应以实际 `enemy.CurrentHpExact`/`!IsAlive || IsAwaitingLifeBar` 为准防止浮点漂移；`ComputeRawStrikeDamage` 溢出归 `0` 应饱和；双负攻防下 `Count * Attack - Defense` 单调递减导致二分 `FindMinimumKillCount` 假设失效；`BeginMarblePhase` 读 `NormalAttackCount` 缺 `IsFinite`/上限护栏。
- **P2-6（Run 胜利账本、统计与 `CreateRun` 缺口）**：`RunController.EndBattle(true)` 的 `BattleRecordDto` 统计恒为 0、缺 `ExperiencedBattles` 去重账本、直跳 `RingEnd` 跳过 `BattleEnd`/`Reward`；`CreateRun` 未应用故事 `MaxRing`、未清理池状态。
- **P3（低优先级卫生）**：`MagnitudeEvaluator` 缺 GE 准入拦截、`BuiltinCombatConditions` 两个旧 parser 宽松忽略未知字段、`chalux_resplendent_path.json` 残余 `targetCount: 4`、孤立死代码（`NormalAttackRuntime.Execute`、`OrbRuntime.ResolveAsc`、`BlockedMidDrawCount`、`SetChainCounts`、`BuffInstance` 槽位字段）。

---

## 3. 已拍板设计口径与仅剩 1 项参数确认

### 已由用户确认的 4 项权威口径（直接作为本计划实施依据）

1. **克鲁克斯 P2 & 爱因斯坦 P4 连携口径（反向吸纳）**：
   - **克鲁克斯 P2**：计算克鲁克斯自身**蓝属性**连携时，额外计入本回合出红卡的角色（`{蓝出牌角色} ∪ {红出牌角色}` 去重）；克鲁克斯打出的蓝卡**不**计入其他角色的红属性连携。
   - **爱因斯坦 P4**：同口径——队伍黄属性角色计算**黄属性**连携时，额外计入红/蓝/绿出牌角色，而不反向计入红/蓝/绿队友的连携。
   - *实施归口*：当前分支首版已按 2026-11-24 规格关闭旧元素连携，本计划中先封堵 `ChainBonusScale` 伪造漏洞、修正文案漂移，并将上述「反向吸纳」规则写入战斗规格 §13.3/§9 与 `ChainRule` 设计契约，作为后续连携重做时的唯一权威口径。
2. **第 1 回合抽牌口径（统一走首回合额外抽 `X` 张）**：
   - 不再在 `BattleStart` 单独硬编码抽 10 张并在第 1 回合跳过抽牌后白清 `DrawModifiers`。
   - 改为：`BattleStart` 仅合并洗牌不抽牌；进入**第 1 回合** `PlayerPhasePipeline.Run` 时，照常走统一抽牌公式并附加**首回合额外抽 `X` 张**（受全队 10 张手牌上限约束），抽牌完毕后再 `ClearDrawModifiers()`。
   - 👉 **动工前仅需确认 1 个数值**：3 人队每回合基础抽牌合计为 `3` 张（每人基准 1 张），若希望无修正时第 1 回合仍然起手满 10 张，则 **`X = 7`**（`3 + 7 = 10`）；若希望第 1 回合默认少于 10 张（留空位给开战/首回合抽牌加成，例如起手 5 或 6 张，对应 `X = 2` 或 `3`），请告知期望的 `X` 值。
3. **嘲讽口径四端统一（含负嘲讽）**：
   - UI（`CombatTauntMarks`）、敌方 AI（`CombatTargetResolver.ApplyTauntPriority`）、玩家选目标（`CombatTargeting.CollectLegalTargetsForScope`）与弹珠标记（`NormalAttackRuntime.ResolveLegalMarks`）统一采用同一纯函数口径：**若候选池存在任意非 0 嘲讽值（`|taunt| > 1e-4`），则只保留等于最高嘲讽值（含 `0` 或负值最高）的目标；全 0 时不做筛选**。同时为 `EnemyUnitCmp` 补齐敌方嘲讽准星标识。
4. **吸血与治疗药水口径**：
   - **吸血（`lifestealScale`）**：明确**绕过 `HealingDealtScale`**（代码现状已绕过，补写规格 §15.2 与回归单测锁定）。
   - **治疗药水（`effects/potion_heal.json`）**：补 `"healPowerScale": 0`，并且固定值队伍消耗品不吃施放角色的 `HealingDealtScale`（恒回复 20 点队伍共享生命），同步纳入 `CombatContentValidator.TryValidateHealTargeting`。

---

## 4. 分阶段实施计划（Phase 1 – Phase 6，共 15 项原子任务）

### 全局工程约束（须严格遵循 `Doc/AGENT.md`）
- **纯 C#**，不写 GDScript，不创建 `.uid`。
- **单向依赖**：`Src/mod/` → `Src/domain/` → `Src/frame/` / `Src/fixed/`，严禁反向引用。
- **逻辑 / 表现分离**：`Src/mod/combat` 只发射纯值 `CombatPresentationEvent`，不得引用 Godot 或活对象；动画仅在 `CombatAnimator` 中编排，播完以 `SyncFromState` 对账。
- **UI 订阅生命周期**：订阅/回调一律走 `BindingScope` / `[EventSubscribe]`，登记在 `InitEvent()`、清理在 `OnExitTree()`，禁止写在 `OnReady()`；界面取数走 `Facade<T>()`，禁直访 `AppRoot.Services`。
- **格式化与验证**：每个文件确认定稿后再定向执行 `dotnet format kemo_card.csproj --include <File>`；每个任务完成后跑通全量测试：
  ```powershell
  $env:DOTNET_CLI_UI_LANGUAGE="en"; $env:VSLANG="1033"
  dotnet test Tests\kemo_card.Ui.Tests\kemo_card.Ui.Tests.csproj --nologo -v q
  ```
- **Codex 协作切分建议**：
  - **Phase 1（T1–T3）** 为核心正确性基线，建议主控先串行落地并跑绿；
  - **Phase 2（T4–T6）**（弹珠引擎与合并）、**Phase 3（T7–T9）**（Buff/球/GAS）、**Phase 4（T10–T11）**（Run 修饰与表现/UI）、**Phase 5（T12–T13）**（校验与出货数据）边界清晰，可按任务包交由本机 `codex` 并行编写实现与 NUnit 回归测试，主控统一审阅 diff、接口契约与全量回归。

---

### Phase 1：P0 止血与即时出牌 / 抽牌 / 嘲讽 / 阶段流转基线

#### T1：敌方 `Health` 持久写入同步 & 阵亡敌人防护（解 P0-1、P0-2）
- **涉及文件**：
  - Modify: `Src/mod/combat/runtime/EnemyUnit.cs`
  - Modify: `Src/mod/combat/effects/DamagePipeline.cs`
  - Modify: `Src/mod/combat/effects/CombatEffectExecutor.cs`
  - Modify: `Src/mod/combat/effects/SharedHpSettlement.cs`
  - Modify: `Src/mod/combat/buffs/BuffRuntime.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/EnemyHealthAndDeathGuardTests.cs`（新增）
- **核心改动契约**：
  1. 在 `EnemyUnit` 新增 `internal void WriteHealth(float value)`（对称于 `PlayerTeamState.WriteSharedHp`），同步更新 `Asc.SetBaseValue(AttributeIds.Health, ...)` 与 `Asc.Attributes.SetCurrentValue(AttributeIds.Health, value)`，夹紧到 `[0, MaxHealth]`；构造、`ApplyDamage`、`Heal`、`AdvanceLifeBar`、`DamagePipeline`、`CombatEffectExecutor.ApplyHeal` 全走 `WriteHealth`。
  2. `SharedHpSettlement.RunOnTarget` 加 `try/finally` 同时保存并恢复 `BaseValue` 与 `CurrentValue`；`!enemy.IsAlive || enemy.IsAwaitingLifeBar` 时直接拦截治疗（负 `delta`）并返回 `0f`。
  3. `CombatEffectExecutor.RejectSlotHealTargets` 与 `ApplyHeal` 拦截 `!enemy.IsAlive`。
  4. `BuffRuntime.EnumerateContainers` 对敌方单位增加 `if (!enemy.IsAlive) continue;`。
- **验收清单**：
  - [ ] `battles/training_dummy.json` 击杀 1 号木桩后推进 3 回合，1 号木桩保持阵亡且无治疗事件。
  - [ ] 对 `EnemyUnit` 施加 Instant GE `{ Health Add -10 }` 与 `{ Health Add +20 }` 准确扣 10 / 回 20（不超 `MaxHealth`），回合末 `RecalculateAll()` 不改变残血值。

#### T2：定向抽牌洗回、首回合额外抽 X 张、嘲讽四端统一与多目标修复（解 P1-1、P1-2、P1-4）
- **涉及文件**：
  - Modify: `Src/mod/combat/TeamCardPiles.cs`
  - Modify: `Src/mod/combat/CombatConstants.cs`
  - Modify: `Src/mod/combat/statemachine/CombatStateMachine.cs`
  - Modify: `Src/mod/combat/statemachine/PlayerPhasePipeline.cs`
  - Modify: `Src/mod/combat/CombatTauntPolicy.cs`（新增纯静态公共策略，供 AI/选目标/弹珠标记/UI 共用）
  - Modify: `Src/mod/combat/CombatTargetResolver.cs`
  - Modify: `Src/mod/combat/CombatTargeting.cs`
  - Modify: `Src/mod/combat/normalattack/NormalAttackRuntime.Marble.cs`
  - Modify: `Src/mod/run/Ui/Combat/CombatTauntMark.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/TeamCardPilesTests.cs`、`Tests/kemo_card.Ui.Tests/Combat/TauntAlignmentTests.cs`（新增）
- **核心改动契约**：
  1. `TeamCardPiles.Draw`：在查找目标牌前先尝试匹配 `_draw`；若找不到（普通抽牌为 `_draw.Count == 0`，定向抽牌为 `!_draw.Exists(c => c.CharacterIndex == requiredOwner)`）且 `rng is not null` 且 `_grave` 中存在匹配牌，则洗回整个 `_grave` 并继续抽。
  2. 首回合抽牌：移除 `CombatStateMachine.RunBattleStart` 中的硬编码 `DrawTeamAndEmit(..., TeamHandLimit)`；新增 `CombatConstants.FirstTurnExtraDraw`（按 §3 确认值，默认 `7`）；`PlayerPhasePipeline.Run` 在 `isFirstPlayerPhase` 时仍累加各角色 `ComputeDrawCount()` 并额外加上 `FirstTurnExtraDraw`，抽完后再统一 `ClearDrawModifiers()`。
  3. 抽出纯函数 `CombatTauntPolicy`（`Epsilon = 1e-4f`，全 0 不筛，存在任意非 0 则仅保留等于最大值者），由 `CombatTauntMarks`、`CombatTargetResolver.ApplyTauntPriority`、`CombatTargeting.CollectLegalTargetsForScope`、`NormalAttackRuntime.ResolveLegalMarks` 四处共用。
  4. `CombatTargetResolver.ResolveTargetsFromSpec` 修复 `ETargetScope.Single` 以外多目标分支：当 `TargetCount > 1` 且 `legal.Count <= TargetCount` 时返回 `legal` 而不是 `[legal[0]]`。
- **验收清单**：
  - [ ] 抽牌堆仅剩队友牌、阿努比斯牌全在墓地时，阿努比斯 `FillHand` 洗回墓地并成功抽满自身牌。
  - [ ] 开战被动/遗物授予抽牌修正后进入第 1 回合，正确参与首回合抽牌且之后清空。
  - [ ] 嘲讽 `[0, -2, 0]` 下，UI 准星、敌方 AI 攻击、玩家单体/随机卡及弹珠标记全部一致避开 `-2` 目标。

#### T3：多生命条、换波回合计数、敌方阶段短路与开战终局守卫（解 P1-3、P0-3 逻辑侧）
- **涉及文件**：
  - Modify: `Src/mod/combat/runtime/EnemyUnit.cs`
  - Modify: `Src/mod/combat/runtime/EnemyLifeBarRuntime.cs`
  - Modify: `Src/mod/combat/runtime/CombatSimulation.cs`
  - Modify: `Src/mod/combat/statemachine/CombatStateMachine.cs`
  - Modify: `Src/mod/combat/buffs/BuffRuntime.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/EnemyLifeBarEdgeCaseTests.cs`（新增）
- **核心改动契约**：
  1. `EnemyUnit.RefreshPriorityAction`：切换优先动作时保留玩家外部施加的行动延迟（`ActionCount = Math.Max(ActionCount, NextAction!.ActionCount)` 或显式记录外部延迟增量）。
  2. `CombatSimulation.CheckEndConditions` / `EnterNextWave`：点击结束回合后换波（`!continuePlayerTurn`）时，新波敌人 `LifeBarEnteredTurn` 对齐到即将进入的新回合号（`TurnNumber + 1`），确保 Wave 2+ 首条生命机制从第 1 回合准确起算。
  3. `CombatStateMachine.ExecuteEnemyPhase`：增加 `simulation.IsInEnemyActionLoop`（`try/finally` 包裹），`EnemyLifeBarRuntime.OnDepleted` 仅当 `CurrentCardType is not null || Phase is CardExecution or Marble || (IsInEnemyActionLoop && EnemyActionIndex < enemyIndex)` 时挂待换条免疫，杜绝回合末/回合初误入免疫。
  4. `ExecuteEnemyPhase` 每次 `PrepareAction` 与 `ExecuteEnemySkill` 后检 `if (simulation.PlayerTeam.IsDefeated) break;`（败北直接 `CheckEndConditions()` 返回，不跑后续敌人与 `ResolveTurnEnd()`）；`RunBattleStart` 在 `ApplyEnemyInitialBuffs()` 与 `FireWaveStart()` 后检终局。
  5. `BuffRuntime.ResetEnemyLifeBar` 跳过 `instance.IsDomainOwned`；`EnemyLifeBarRuntime.Advance` 后补调 `simulation.DomainManager.RefreshDomainBuffs()`。
- **验收清单**：
  - [ ] 对精英黑熊/恶念施放延迟后同回合击杀同伴，Boss 本回合仍被推迟。
  - [ ] Wave 2 首条带 `turnStartMechanisms(turn: 2)` 的敌人不在 Wave 2 第 1 回合提前引爆。
  - [ ] 回合末充能球/Buff 击破多生命条敌人血条当场换条，不残留 0 血免疫到下回合。
  - [ ] 敌方 0 号击杀队伍后敌方 1 号不再出手；花伶领域下 Boss 换条后保留领域减伤。

---

### Phase 2：弹珠物理引擎加固与 §12.5 撞钉合并补齐（可拆给 Codex）

#### T4：弹珠物理边界修复（迟滞、虚假 0 时刻碰撞、擦边扫掠、统一 `Step`）（解 P1-7、P1-8、P1-9、P1-11、P2-2 部分）
- **涉及文件**：
  - Modify: `Src/mod/combat/marble/MarblePhysicsConfig.cs`
  - Modify: `Src/mod/combat/marble/MarblePhysics.cs`
  - Modify: `Src/mod/combat/marble/MarbleBoard.cs`
  - Modify: `Src/mod/combat/marble/MarbleMotionWindow.cs`
  - Modify: `Src/mod/combat/runtime/CombatSimulation.Marble.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/MarblePhysicsEdgeCaseTests.cs`（新增）
- **核心改动契约**：
  1. `MarblePhysicsConfig`：将默认 `DetachMargin` 调至严格大于 `ContactEpsilon`（如 `ContactEpsilon = 0.5f`、`DetachMargin = 1.5f`），并在 `Validate()` 中要求 `DetachMargin > ContactEpsilon`（同时 `ContactSkin > 0f` 或保护零皮肤迭代）。
  2. `MarblePhysics.FindEarliestCollision`：墙面与撞钉重叠分枝增加法向速度朝向检查（仅当 `Dot(velocity, normal) < 0f` 才判定为 `Time = 0` 反弹，向外运动只做位置合法分离而不消耗反弹/污染 `FirstCollisionPoint`）。
  3. 擦边容差扫掠：在每个移动子段上计算线段到各钉圆心的最短距离，若 `<= r_ball + r_peg + ContactEpsilon` 即登记有效接触计分，消除高速跳过擦边区漏洞（预览与实弹复用同一判定）。
  4. 统一 `MarbleBoard.Step()` 与 `StepPhysics()` 的核心单步循环（消除正/倒序分叉与重复代码），并在 `CombatSimulation.StepMarble()` 步边界补 `CheckEndConditions()` 以支持未来撞钉效果飞行中清场中断。
  5. `MarbleMotionWindow`：记录窗口内活动边界盒/最大离距（区分狭缝高速往返与原地微震），发射/生成时写入第 0 帧位置消除 181/91 偏置。
- **验收清单**：
  - [ ] 球贴墙向外运动不产生虚假 `Time = 0` 碰撞、不卡死 `ContactSkin == 0` 场景。
  - [ ] 球以默认速度擦过 `r_ball + r_peg + 0.3f` 区间时稳定计分且不会连续抖动刷分。
  - [ ] 预览落点与实弹在关闭动态效果下 100% 重合。

#### T5：实现 §12.5 撞钉膨胀、附加效果、连锁合并与球位合法化（解 P1-6）
- **涉及文件**：
  - Modify: `Src/mod/combat/marble/MarblePeg.cs`、`MarblePegDefinition.cs`
  - Modify: `Src/mod/combat/marble/MarbleBoard.cs`、`MarbleRuntime.cs`、`MarbleStepResult.cs`
  - Modify: `Src/mod/combat/effects/SkillActionExecutor.cs`（预留加球 / 改钉 / `ResetMarbleBoard` 接入点）
  - Test: `Tests/kemo_card.Ui.Tests/Combat/MarblePegMergeTests.cs`（新增）
- **核心改动契约**：
  1. 扩展 `MarblePeg` 支持可变 `Position`、`Radius`（上限 `MaxPegRadius`）、`Points`、`AttachedEffect`（至多 1 份，含剩余次数/期限与持久标记）及 `SpawnOrder`；`MarbleBoard` 改为动态列表 `List<MarblePeg>`，构造时校验/拒绝重叠或覆盖发射口保护区的初始钉。
  2. 实现 `ResolvePegMerges()`：膨胀/增钉后检测严格重叠圆盘（`dist < r1 + r2`，相切保留），按连通分量一次合并：点数求和、面积加权中心、`min(MaxPegRadius, √Σr²)`、三壁裁剪 + 发射口保护区规避；循环直至盘面稳定。
  3. 附加效果保留规则：按主钉优先级（半径大 → 点数高 → `SpawnOrder` 早）保留主钉效果；主钉无效果则同优先级从其余被合并钉选 1 份。
  4. 球位合法化：合并稳定后遍历 `ActiveBalls`，对落入新钉内的球沿优先朝向非墙壁自由空间的法线推出并做墙壁裁剪，同时将新钉 ID 登记进 `ball.ContactedPegIds`（不计分，严格脱离后才可再得分）；`TrySpawnActive` 支持显式传入 `ignorePegId` 登记分裂源钉，并修复 `LegalizeSpawn` 退化法线避开近墙方向。
  5. 同一步同时命中多钉时，先结清全部命中计分再统一执行膨胀与合并。
- **验收清单**：
  - [ ] 覆盖三钉连锁合并、相切不合并、靠墙合并裁剪、附加效果优先级单份保留、球被合并新钉包住推出不重复计分、大球分裂小球不重复计源钉。

#### T6：弹珠普攻结算与预览对齐（解 P1-10、P2-5）
- **涉及文件**：
  - Modify: `Src/mod/combat/normalattack/NormalAttackRuntime.Marble.cs`
  - Modify: `Src/mod/combat/normalattack/FollowUpAttack.cs`
  - Modify: `Src/mod/combat/runtime/CombatSimulation.Marble.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/MarbleSettlementAlignmentTests.cs`（新增）
- **核心改动契约**：
  1. 追打预览与实弹对齐：在 `SettleMarbles` 与 `ForecastPlan` 中按统一口径快照追打参与者的攻防属性（或先结清基础普攻并按相同预演规则同步 `EnemyHasBuffTag` 状态变化），保证 `PreviewMarbles` / `CanClearWithMarbles` 与 `SettleMarbles` 100% 一致。
  2. `SettleMarbles` 与 `ToSettlement` 读取实际 `enemy.CurrentHpExact` 及 `!enemy.IsAlive || enemy.IsAwaitingLifeBar` 填充 `RemainingHealth`/`Depleted`；`ComputeRawStrikeDamage` 对非有限溢出做安全饱和而非归 `0`，并处理 `Attack < 0 && Defense < 0` 非单调情形（`FindMinimumKillCount` 检测单调方向或退化线性/边界求值）。
  3. `FollowUpAttack.ReadPercent` 改用 `NumberStyles.Float, CultureInfo.InvariantCulture` + `float.IsFinite`；`BeginMarblePhase` 读 `NormalAttackCount` 增加 `float.IsFinite` 与合理上限夹紧。
- **验收清单**：
  - [ ] 嘉极 P2 标记目标被基础普攻击杀后，同轮追打的预览值与实弹扣血完全相等。
  - [ ] 极端负攻防与多段浮点余血下 `PreviewMarbles` / `CanClearWithMarbles` / `SettleMarbles` 零分歧。

---

### Phase 3：Buff、充能球、GAS 与领域运行时加固（可拆给 Codex）

#### T7：Buff 运行时叠层、到期、休眠、免疫与 `attacker` 钩子修复（解 P1-13、P1-14、P1-15、P1-16）
- **涉及文件**：
  - Modify: `Src/mod/combat/buffs/BuffRuntime.cs`
  - Modify: `Src/mod/combat/buffs/BuffInstance.cs`
  - Modify: `Src/mod/combat/CharacterBattleInstance.cs`
  - Modify: `Src/mod/combat/runtime/CombatTurnCoordinator.cs`
  - Modify: `Src/mod/combat/runtime/CombatSimulation.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/BuffLifecycleEdgeCaseTests.cs`（新增）
- **核心改动契约**：
  1. `StackOrAdd`：`ExclusiveGroup` 冲突判断仅匹配 `def.StackRule == EBuffStackRule.Replace || instance.Def.Id != def.Id`，保护宙斯/珀尔修斯等同 ID `Refresh` Buff。
  2. `FireTurnEnd`：仅当 `!instance.IsExpired && instance.Stacks != stacksBefore` 时调 `RegisterModifiers` 与发射 `BuffStacksChangedEvent`；先发 `BuffRemovedEvent` 再跑 `OnRemove`；移除循环复查 `container.All.Contains(instance) && instance.IsExpired`；`RefreshDuration` 在补齐 `_stackTurns` 时同步 `Stacks = Math.Max(1, _stackTurns.Count)`。
  3. 休眠契约：`OnApply`/`OnStackChanged`/`OnRemove` 均检查 `!instance.IsDormant`；`FireTurnStart`/`FireWaveStart` 先对全部实例重置 `ResetTurnFlags()`/`ResetWaveFlags()`，再按 `!IsDormant` 决定是否触发钩子。
  4. 边界时长：`ExpireDuration(Wave)` 迁至 `EnterNextWave` 换敌之前（不在开战或新波入场后清空新波 Buff）；`ExpireTurnStartBuffs` 仅清理早于本回合挂载（或非首回合/非换波首回合刚挂）的 `UntilNextTurnStart` Buff，并在到期后补调 `RefreshEnemyPresenceConditions`。
  5. `FireHook` 命中 `hookTargets == "attacker"` 时剥离 `hookTargets` 键再交给执行器，防止非 Damage 效果反打自己。
  6. `BuffRuntime.ApplyToHolder` 补齐 `PoisonTag` / `SealedTag` 免疫检查；`CharacterBattleInstance.IsSealed` 同时检查 `Asc.Tags.HasTag(SealedTag) || Buffs.HasTag(SealedTag)`。
- **验收清单**：
  - [ ] 宙斯/珀尔修斯同 ID `exclusiveGroup + Refresh` 重放只刷时长不发 `BuffRemovedEvent`。
  - [ ] 含 `Multiply`/`Override` 的 `MaxHealth`/`Shield` Buff 到期不误杀队伍、不误触 `onShieldDepleted`。
  - [ ] 玄羽乌翎到期事件序恒为 `BuffRemovedEvent → DamageDealtEvent → BuffAppliedEvent`。
  - [ ] `onDamaged` + `hookTargets: "attacker"` 施加 Buff/推迟行动准确命中攻击者；开战/入场挂上的 `Wave`/`UntilNextTurnStart` Buff 存活到应到期边界。

#### T8：伤害通道封堵、充能球运行时修复与效果通道对称化（解 P1-12、P1-17、P2-4）
- **涉及文件**：
  - Modify: `Src/mod/combat/effects/GameplayEffectApplicator.cs`
  - Modify: `Src/mod/combat/effects/CombatEffectExecutor.cs`
  - Modify: `Src/mod/combat/effects/SkillActionExecutor.cs`
  - Modify: `Src/mod/combat/effects/DamageScaling.cs`
  - Modify: `Src/mod/combat/orbs/OrbRuntime.cs`
  - Modify: `Src/mod/combat/statemachine/CombatStateMachine.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/OrbAndChannelAlignmentTests.cs`（新增）
- **核心改动契约**：
  1. `GameplayEffectApplicator.ApplyToTargets` 统一强制覆盖 `DamageExecution.SetByCallerChainBonusScale`（当前连携关闭期恒写 `0f`，未来连携重做后由宿主统一注入），彻底封堵内容参数伪造连携；`CombatEffectExecutor.ApplyDamage`/`ApplyHeal` 先拷贝 `parameters` 再写宿主计算的 `["Amount"] = amount`，且仅当 `gameplayEffectId` 未配置或定义缺失时才允许直伤/直疗回落（预算/标签阻断绝不回落）。
  2. `DamageScaling.ResolvePhysicalCardBonus` 增加 `CombatTargetRef source` 校验（必须等于 `CurrentCardSourceIndex`）；`CombatStateMachine.ApplyPlayCard` 区分载荷执行期与 `onCardSettled` 期，阻断卡牌专属增伤/段数泄漏。
  3. `OrbRuntime` 5 项修复：`ApplyOrbDamage` 传入 `orbType.DamageKind` 使魔法球吃 `MagicDamageTakenScale`；`ResolveHighestAttackCharacter` 初值改为 `float.NegativeInfinity`；逐球重查存活敌人；`Trigger` 作用域挂起卡牌上下文并重置/恢复 `CurrentOrbHealingBonus`（覆盖 `TriggerEffects` 与 `FireOrbTriggered`/`FireOrbAutoTriggered`）；`RecordOrbsTriggered` 移至钩子触发前。
  4. 效果/动作通道对称化：`CombatEffectExecutor.ApplyBuffEffect` 补齐 `stacks`/`stackMultiplier`/`requiredEnemyTag`；`SkillActionExecutor.ApplyGainResource` 补发 `"energy"` 的 `EnergyChangedEvent` 并仅在变化时发 `"currentenergy"` 事件；`ApplyFillHand` 校验 `EDiscardChannel.ActiveSkill`；`ApplyGainOrbPerPlayedCard` 校验 `source.Side == Player`；弹珠阶段过滤移至消耗 `oncePer*` 门闩之前，消除遗留效果双重扣预算。
- **验收清单**：
  - [ ] JSON 中写入 `"ChainBonusScale": 9` 伤害不放大；被 `ApplicationBlockedTags` 阻断或超深度 32 的伤害/治疗 GE 不回落直伤/直疗。
  - [ ] 魔法球正确吃 `MagicDamageTakenScale`；全队负攻下仍正确解析最高攻击产球者；卡内自动触球不吃 `CardDamageDealtScale`/`PhysicalCardAttackCount`。

#### T9：GAS、周期 GE、领域管理、聚合器与护盾管线加固（解 P1-18、P1-19、P1-20）
- **涉及文件**：
  - Modify: `Src/domain/gas/AbilitySystemComponent.cs`
  - Modify: `Src/frame/gas/AttributeAggregator.cs`
  - Modify: `Src/mod/combat/gas/CombatAscFactory.cs`
  - Modify: `Src/mod/combat/gas/TeamMaxHealthCoordinator.cs`
  - Modify: `Src/mod/combat/runtime/CombatEffectLifecycle.cs`
  - Modify: `Src/mod/combat/runtime/TeamDomainManager.cs`
  - Modify: `Src/mod/combat/runtime/ShieldLifecycle.cs`
  - Modify: `Src/mod/combat/effects/DamagePipeline.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Gas/GasAndDomainLifecycleTests.cs`（新增）
- **核心改动契约**：
  1. `AbilitySystemComponent`：`OnTurnStart` 休眠变化即重算；`OnTurnEnd` 改为先派发未休眠 `OnTurnEnd` 钩子 → 递减时长 → 到期移除并派发 `OnRemove`；标签变化即时刷新 `OngoingRequiredTags` 休眠；`RegisterEffectModifiers` / `ExecuteInstantValues` 支持 `OrbDamageScale` 元素掩码拆分。
  2. `CombatEffectLifecycle`：周期执行剔除一次性卡牌上下文 `SetByCaller`、按 `effect.Stacks` 生效、校验 `EnemyTeam.Enemies[index].Asc == sourceAsc` 消除跨波敌人别名、批内跳过已阵亡目标。
  3. `TeamDomainManager`：保存来源 `EnemyUnit` 实例引用（跨波后仅静默释放不向新波敌人发事件/钩子）；先验证新领域 GE 可施加再拆除旧领域；`SkillActionExecutor.SetDomain` 按 `source.Side` 路由玩家/敌方领域；监听 GE 外部移除清理领域槽；`AddDomainBuff` 先登记 `_domainBuffs` 再发 `OnApply`；`BuildInfiniteDomainEffect` 保留 `LifestealScale`。
  4. `AttributeAggregator` & `CombatAscFactory`：为每个句柄维护单调插入序号确保同 `Order` `Override` 确定性取最新；接入 `AttributeDefDto.AllowNegative`/`MinValue`/`MaxValue` 约束。
  5. `DamagePipeline` & `ShieldLifecycle` & `TeamMaxHealthCoordinator`：`DamagePipeline` 在 `SharedHpLocked`/已阵亡时不消耗护盾，采用 `ConsumeCurrentValue` 精确返回值，并在本次命中写入与事件发射完毕后冲刷 `onShieldDepleted`；`TeamMaxHealthCoordinator` 仅在 `SharedHpExact > maxHp` 时裁剪 `SharedHp`、消除双重 clamp、单角色 `MaxHealth` 聚合下限 `0`。
- **验收清单**：
  - [ ] 1 回合周期 GE 正常触发 1 次 `onTurnEnd`；跨波存活的敌方周期 GE 与领域收起不再误伤/误触发新波敌人。
  - [ ] 破盾打击的表现事件严格按 `EnemyAttackHitEvent → DamageDealtEvent → BuffAppliedEvent(onShieldDepleted)` 顺序产出。

---

### Phase 4：Run 修饰接线、表现事件驱动与 `CombatWin` 修复（可拆给 Codex）

#### T10：`SharedModifiers` 全链路接线与 BattleStart 顺序修正（解 P1-22、P2-6）
- **涉及文件**：
  - Modify: `Src/mod/run/RunDto.cs`、`RunMod.cs`、`PlayerRunState.cs`
  - Modify: `Src/mod/run/RunController.cs`、`RingBattleSelector.cs`
  - Modify: `Src/mod/combat/statemachine/CombatStateMachine.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Run/RunSharedModifiersTests.cs`（新增）
- **核心改动契约**：
  1. `RunMod` / `RunDto`（保持 v5 兼容迁移）：将共享修饰定义为 `List<RunSharedModifierDto>`（`SkillId`, `Params`, `Charges`，`<= 0` 常驻、`>= 1` 消耗型），从 `PlayerRunState` 废除旧 float 数值袋。
  2. `RunController.StartBattle`：按插入序将 `Model.SharedModifiers` 转为 `battleStartSkills` 传入 `CombatSimulationFactory.TryCreate`。
  3. `CombatStateMachine.RunBattleStart`：修正执行顺序为 **1. `InitialBuffs`（全部角色被动，槽位 `0 → 2`）→ 2. `BattleStartSkills`（共享 Run 修饰）→ 3. 遗物 `BattleStartSkillRefs` → 4. `FreezeAndFillSharedHp()`**，与总规格 §2.2 / 战斗规格 §6.1 100% 一致。
  4. `RunController.EndBattle(true)`：在不可逆胜利结算时对 `Charges >= 1` 修饰 `-1` 并在 `< 1` 时移除（战败回滚自动恢复）；同步补齐 `BattleRecordDto.TurnsUsed` 与 `ExperiencedBattles` 去重。
- **验收清单**：
  - [ ] 开战执行序严格为「被动 → 修饰 → 遗物 → 冻结补满」；消耗型修饰胜利扣 1、归 0 移除、战败回滚完整恢复。

#### T11：`CombatWin` 软锁/交互/生命周期修复与 `CombatAnimator` 纯载荷驱动（解 P0-3、P1-5 UI 侧、P1-21、P2-1、P2-2、P2-3）
- **涉及文件**：
  - Modify: `Src/mod/run/Ui/Combat/CombatWin.cs`、`CombatWin.Hand.cs`
  - Modify: `Src/mod/run/Ui/Combat/EnemyUnitCmp.cs`、`EnemyUnitCmp.tscn`、`HpBarCmp.cs`、`MarbleBoardCmp.cs`
  - Modify: `Src/mod/run/Ui/Combat/Presentation/CombatAnimator.cs`、`UnitTweens.cs`
  - Modify: `Src/mod/run/Ui/Combat/CombatActiveSkillTips.cs`、`Src/mod/run/Ui/Items/ItemArtLoader.cs`
  - Delete: 死文件 `MarkedCardIconCmp.cs/.tscn/.uid`、`SlotChargeCmp.cs/.tscn/.uid`、`CombatMarkedCards.cs.uid`、`ChainCalculator.cs.uid`、`SlotTimerRuntime.cs.uid`
  - Test: `Tests/kemo_card.Ui.Tests/Combat/CombatUiStateAndPresentationTests.cs`（新增）
- **核心改动契约**：
  1. `CombatWin.OnOpen()`：保留或播完首波入场事件（特别是 `BattleMechanismDamageEvent`），在 `SyncFromState()` 后立即调用 `CheckBattleEnd()`，根除开战即终局永久软锁。
  2. `CombatWin.SyncFromState()`：比对每个 `_enemies[i]` 绑定的 `RuntimeId` 与 `simulation.EnemyTeam.Enemies[i].RuntimeId`，不匹配即 `RebuildEnemies()`，解决 1→1 换波不刷新。
  3. 弹珠阶段交互修复：
     - `OnConsumableRequested` 清除待选态后立即 `SyncFromState()`，防止取消弹窗永久隐藏主盘面；
     - `PickActiveTarget` 时不再用 `legalMarks` 高亮非法敌人；
     - 退出弹珠阶段时清空敌人 `◎` 标记与血条 `→` 预测；播动画期间保持倍速按钮可见仅禁用；仅在 `ActiveBalls.Count > 0` 时对物理步应用 2× 倍速（瞄准期计时器按 1× 走）；右键取消瞄准先检 `!IsCombatCovered()`；
     - 补齐提前结束按钮禁用 `TooltipText` 原因提示与 `EnemyUnitCmp` 敌方嘲讽准星标识。
  4. `CombatWin` 生命周期与状态清理：把 `ConsumableRequested` / `ReleaseRequested` 移入 `InitEvent()` 并在 `OnExitTree()` 配对清空；`CastActiveSkill` 弹窗回调复查阶段/封印/`CardPhaseOnly`/越界；统一封装 `ClearPendingState()` 清理 `_ui` + `_discardPlan` + `_discardTargets`；修复 `UnitTweens` 在 `FitScaleBox` 缩放下的位移坐标系与 `HpBarCmp.SetMarbleForecast` 格式化；移除 `AppRoot.Services` 越界直访与残留死文件。
  5. `CombatAnimator` 纯载荷驱动：`OrbsTriggeredEvent` 播完清空球位而非读终态；`BuffApplied`/`BuffStacksChanged`/`BuffRemoved` 与 `EnemySummoned` 尽量用事件载荷更新 UI，避免同批提前显形或跨波错位。
- **验收清单**：
  - [ ] Wave 0 入场机制致败时打开 `CombatWin` 立即弹出战败框并可正常回滚重试。
  - [ ] 弹珠期进入友方选目标主动技 → 点消耗品 → 取消弹窗，弹珠主盘面恢复可见可发射。
  - [ ] `awakening_brothers` 1→1 换波后即使跳过事件也能由 `SyncFromState()` 正确显示 Wave 2 敌人。

---

### Phase 5：内容准入加固与出货内容修复（可拆给 Codex）

#### T12：内容校验与 `GameDefinitionRegistry` 级联移除（解 P1-23）
- **涉及文件**：
  - Modify: `Src/domain/content/GameDefinitionRegistry.cs`
  - Modify: `Src/domain/content/validation/ContentDefinitionValidator.cs`
  - Modify: `Src/mod/combat/CombatContentValidator.cs`
  - Test: `Tests/kemo_card.Ui.Tests/Content/ContentValidationTighteningTests.cs`（新增）
- **核心改动契约**：
  1. `GameDefinitionRegistry.Rebuild` 改为迭代循环（校验 → 剔除非法定义）直至无新剔除（上限防死循环），杜绝悬空父定义。
  2. `ContentDefinitionValidator` 补齐：`CharacterDto.ActiveSkillChain`（`Cooldown >= 1` 且 `SkillId` 存在于 `Store`）、`ApplyGameplayEffect`/`RemoveGameplayEffect`/`SetDomain` 的 `gameplayEffectId` 存在性、引用级 `Params` 覆盖校验、全量数值校验补 `float.IsFinite`（含 `spawn.HpScale`、`OrbType`、`Enemy`、`attackScaleFromOrbs`）、GE 不支持取值类型拦截、`CardDto.Cost >= 0` & `OwnerCharacterId` 存在性。
  3. `CombatContentValidator`：`TryValidateHealTargeting` 纳入 `ItemDto.UseSkillRefs`/`BattleStartSkillRefs` 与 `ActionRefs` 通道；增加 `TryValidateMarbleActiveSkills` 校验含非随机交互弃牌或全动作在弹珠期空过的主动技须标 `cardPhaseOnly: true`。
- **验收清单**：
  - [ ] 剔除底层 Effect/Buff 后，引用它的 Skill/Card/Character/Battle 被级联剔除。
  - [ ] 缺少 `cardPhaseOnly: true` 的选牌弃置主动技、悬空 `activeSkillChain.skillId`、含 `NaN`/`Infinity` 数值的 DTO 全部被准入拒绝。

#### T13：出货内容修复（药水、负面标签、`cardPhaseOnly` 与失效文案对齐）（解 P1-5 数据侧、P1-24、P1-25）
- **涉及文件**：
  - Modify: `Config/mods/base-game/content/effects/potion_heal.json`（补 `"healPowerScale": 0`）
  - Modify: `Src/mod/combat/statemachine/CombatStateMachine.cs:207-211`（`ETargetScope.Team` 消耗品以 `CombatTargetRef.PlayerTeam` 为源，不受选中角色 `HealingDealtScale` 影响）
  - Modify: 11 个出货负面 Buff JSON（10 个 `"buff.debuff"` → `"debuff"`、`kagi_roar_weakness.json` `"buff.active"` → `"debuff"`）
  - Modify: 5 个出货主动技 JSON 补 `"cardPhaseOnly": true`（`alpha_centauri_centaur_alpha`、`einstein_myriad_grace`、`einstein_charge_one`、`anubis_tomb_officiant`、`betelgeuse_orion_alpha`）
  - Modify: `Config/mods/base-game/content/translations/strings.csv`（同步标注重构期暂未启用的 6 条失效被动、12 条槽位免疫与 2 个敌方空过入场技，避免误导玩家）
  - Modify: `Config/mods/base-game/content/cards/chalux_resplendent_path.json`（`targetCount: 4` → `1`）
  - Test: `Tests/kemo_card.Ui.Tests/Combat/ShippedContentIntegrityTests.cs`（新增）
- **验收清单**：
  - [ ] 切换操控角色（含南门二 +25% / 雷诺 +50% 治疗输出）使用治疗药水，恒定回复 20 点队伍共享生命。
  - [ ] 11 个修正标签的负面 Buff 全部能被 `DispelDebuffs` 正确驱散。
  - [ ] 5 个纯出牌期/弃牌主动技在弹珠阶段灰显禁用且命令层返回 `UI_COMBAT_MARBLE_ACTION_INVALID`。

---

### Phase 6：规格回写与残余卫生清理

#### T14：规格与注释同步（回写已拍板口径，清理过时引用）
- **涉及文件**：
  - Modify: `Doc/superpowers/specs/2026-07-21-combat-system-design.md`（回写 §4.2/§6.1 首回合额外抽 X 张、§13.3/§9 克鲁克斯 P2 & 爱因斯坦 P4 反向吸纳连携设计契约、§14.8.4/§12.8 负嘲讽四端统一、§15.2 吸血绕过 `HealingDealtScale`）
  - Modify: `Doc/superpowers/specs/2026-06-22-run-mod-design.md`（同步 §14 敌方嘲讽准星与五槽消耗品说明）
  - Modify: 清理 `CombatWin.cs`、`PartyMemberCmp.cs` 等文件中的旧 4 人/5 槽/标记队列过时注释

#### T15：死代码清理与全量回归验收
- **涉及文件**：
  - 清理 `NormalAttackRuntime.Execute`、`OrbRuntime.ResolveAsc`、`BlockedMidDrawCount`、`SetChainCounts`、`BuffInstance` 槽位残余字段及 3 组空壳被动遗留孤立 JSON（确认测试依赖同步迁移后清理）
- **最终回归门禁**：
  - `dotnet test Tests\kemo_card.Ui.Tests\kemo_card.Ui.Tests.csproj --nologo -v q` 全绿
  - 如具备 Godot 无头环境，追加 `Tests\kemo_card.Ui.Headless` 回归验收

---

## 5. 依赖关系图与验收矩阵

```mermaid
flowchart LR
    T1["T1: 敌方HP基值与死敌防护 (P0)"] --> T3["T3: 多生命条/换波/阶段短路"]
    T1 --> T7["T7: Buff叠层/休眠/到期/免疫"]
    T1 --> T9["T9: GAS/周期GE/领域/护盾"]
    T2["T2: 定向洗牌/首回合抽X/嘲讽统一"] --> T6["T6: 弹珠普攻与预览对齐"]
    T2 --> T11["T11: CombatWin软锁与表现修复"]
    T3 --> T11
    T4["T4: 弹珠物理边界修复"] --> T5["T5: 撞钉膨胀与连锁合并 (§12.5)"]
    T5 --> T6
    T7 --> T8["T8: 伤害封堵/充能球/通道对称"]
    T8 --> T9
    T3 --> T10["T10: SharedModifiers与开战顺序"]
    T10 --> T11
    T12["T12: 内容校验与级联移除"] --> T13["T13: 药水/负面标签/cardPhaseOnly"]
    T8 --> T13
    T6 --> T14["T14: 规格回写与注释同步"]
    T9 --> T14
    T11 --> T14
    T13 --> T14
    T14 --> T15["T15: 死代码清理与全量回归"]
```

| 阶段 | 包含任务 | 解决缺陷 | Codex 并行建议 |
|---|---|---|---|
| **Phase 1** | T1、T2、T3 | P0-1、P0-2、P1-1、P1-2、P1-3、P1-4 | 主控串行落地，跑绿基线 |
| **Phase 2** | T4、T5、T6 | P1-6 ~ P1-11、P2-5 | Codex Worker A 负责 `Src/mod/combat/marble/**` 与 `NormalAttackRuntime.Marble.cs` |
| **Phase 3** | T7、T8、T9 | P1-12 ~ P1-20、P2-4 | Codex Worker B 负责 `buffs/`、`orbs/`、`effects/`、`Src/domain/gas/` |
| **Phase 4** | T10、T11 | P0-3、P1-5(UI)、P1-21、P1-22、P2-1 ~ P2-3、P2-6 | Codex Worker C 负责 `Src/mod/run/**` 与 `Ui/Combat/**` |
| **Phase 5** | T12、T13 | P1-5(数据)、P1-23 ~ P1-25 | Codex Worker D 负责校验器与 `Config/mods/base-game/content/**` |
| **Phase 6** | T14、T15 | 文档对齐、P3 卫生清理与全量回归 | 主控收口、逐文件 `dotnet format` 并跑全量测试 |
