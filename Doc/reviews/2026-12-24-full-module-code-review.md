# 全模块代码审查报告（2026-12-24）

> **范围**：`Src/MainRoot.cs`、`Src/fixed/godot/`、`Src/frame/`（不含自动生成的 `LubanGenerated/Bin` 与 `LubanGenerated/Json`）、`Src/mod/`（`combat` / `run` / `global` 与启动装配）、`Config/mods/base-game/scripts*`
> **基线**：`dotnet build` **0 警告 0 错误**；`dotnet test Tests\kemo_card.Ui.Tests\kemo_card.Ui.Tests.csproj` **1659 / 1659** 全部通过
> **性质**：静态逐模块代码审查快照（已按跨模块重复项去重，仅记录源码直接证实的问题，未修改业务代码）

---

## 总览摘要

| 模块 | 高危 | 中危 | 低危 | 优化 | 说明 |
|------|------|------|------|------|------|
| GAS 与战斗核心（`Src/frame/gas`、`Src/mod/combat` 核心） | 7 | 8 | 4 | 3 | 属性聚合、叠层/持续、抽牌洗牌、阶段边界与规则排序 |
| 战斗子系统（伤害 / Buff / 弹珠 / 普攻 / 充能球 / 表现流） | 11 | 11 | 4 | 5 | 结算事件顺序、破盾与免死、Buff 作用域/钩子、弹珠合并与物理边界 |
| 框架核心与 Godot 桥接（`MainRoot`、`fixed`、`frame/{ui,mvc,...}`） | 5 | 12 | 6 | 6 | 窗口置顶/子窗口、缓存节点与 CTS 泄漏、重入、`Once` 泄漏、音频与同步上下文 |
| 内容管道、条件与脚本（`frame/{content,condition,scripting}`） | 8 | 14 | 7 | 4 | Mod 依赖级联、死循环校验器、PuerTS 契约/解析/沙箱/生命周期 |
| Run 与战斗 UI / 表现（`Src/mod/run`） | 5 | 7 | 5 | 3 | 战斗表现重开死锁、丢档、教程软锁、存档完整性与规范违背 |
| Global 与启动装配（`Src/mod/*.cs`、`Src/mod/global`） | 5 | 10 | 11 | 4 | 图鉴筛选、Toast、异步 VFX 挂起、孤儿节点、存档反序列化与规范违背 |
| **合计（去重）** | **41** | **62** | **37** | **25** | 注：部分中危条目同时属于 `Doc/AGENT.md` 硬性约定违背，详见 §3 |

---

## 1. 高危问题（确凿逻辑错误 / 死锁 / 崩溃 / 数据丢失）

### 1.1 GAS 与战斗核心

#### 1.1.1 `GameplayTagContainer.HasImmunityTo` 触发自免疫且层级匹配反转
- **位置**：`Src/frame/gas/GameplayTagContainer.cs:71-80`（`HasImmunityTo`）；调用点 `Src/frame/gas/AbilitySystemComponent.cs:320-325`、`Src/mod/combat/effects/GameplayEffectApplicator.cs:109`
- **问题与触发路径**：
  1. **自免疫**：方法先执行 `if (HasTag(categoryTag)) return true;`。若一个 Debuff 同时声明 `ImmunityTags = ["debuff"]` 与 `GrantedTags = ["debuff.weak"]`，首次命中后目标拥有 `"debuff.weak"`，后续任何声明 `ImmunityTags = ["debuff"]` 的 Debuff 都会被判定免疫。
  2. **层级反转**：`HasTag($"immunity.{categoryTag}")` 底层调用 `GameplayTag.Matches(owned, query)`（检查 `owned` 是否等于或以 `query + "."` 开头）。若目标拥有广义免疫 `"immunity.debuff"` 而来袭 GE 声明 `ImmunityTags = ["debuff.poison"]`，匹配返回 `false`（拦不住）；反之窄免疫 `"immunity.debuff.poison"` 会误拦广义 `["debuff"]`。
- **修复建议**：移除对裸 `categoryTag` 的匹配（除非其本身已以 `"immunity."` 开头）；规范化 `expected = categoryTag.StartsWith("immunity.", StringComparison.Ordinal) ? categoryTag : $"immunity.{categoryTag}"`，并改为检查是否存在 `owned` 使 `GameplayTag.Matches(expected, owned)` 为真。

#### 1.1.2 可叠加的 `Multiply` / `Divide` / `Override` 修改器被线性乘以 `Stacks`
- **位置**：`Src/frame/gas/AbilitySystemComponent.cs:243-267`（`RegisterEffectModifiers:252`）；重复实现 `Src/mod/combat/buffs/BuffInstance.cs:307-327`（`RegisterModifiers:314`）
- **问题与触发路径**：两处均直接计算 `EvaluateMagnitude(...) * effect.Stacks`：
  - `Multiply 0.8`（-20% 攻击）叠 2 层变成 `1.6`（反转为 **+60% 增益**）。
  - `Multiply 1.5` 叠 2 层变成 `3.0`（而非 `2.25`）。
  - `Override 10` 叠 2 层变成 `20`。
  - `Divide 2` 叠 3 层变成 `6`（而非 `8`）；`Divide 0.5` 叠 2 层变成 `1.0`（失效）。
- **修复建议**：抽出共享辅助按 `EAttributeModifierOp` 处理：`Add => m * s`、`Multiply => MathF.Pow(m, s)`、`Divide => MathF.Pow(m, s)`、`Override => m`。

#### 1.1.3 `ActiveGameplayEffect.AddStack()` 满层时不刷新持续回合
- **位置**：`Src/frame/gas/ActiveGameplayEffect.cs:30-38`（`AddStack`）；调用点 `Src/frame/gas/AbilitySystemComponent.cs:194-204`
- **问题与触发路径**：当 `Stacks >= maxStacks`（含最常见的 `MaxStacks = 1`）时直接 `return false`，未调用 `RefreshDurationIfNeeded()`，导致满层重施不会续期并按原回合数过期（与 `BuffInstance.AddStackAndRefresh` 行为不一致）。
- **修复建议**：即使已达 `maxStacks` 也调用 `RefreshDurationIfNeeded()`（或在 `GameplayEffectDefDto` 上增加显式续期策略，默认重施刷新）。

#### 1.1.4 `TeamCardPiles.Draw` 在多人共享牌堆下跳过洗牌，且循环前冻结手牌上限
- **位置**：`Src/mod/combat/TeamCardPiles.cs:66-92`（`Draw`）；调用点 `Src/mod/combat/CharacterBattleInstance.cs:534`（`DrawWithReshuffle`）
- **问题与触发路径**：
  - 仅在 `_draw.Count == 0` 时将墓地洗回抽牌堆。若角色 0 的牌全部在墓地、而 `_draw` 中仍残留队友的牌，角色 0 调用 `DrawWithReshuffle` 会跳过洗牌，`FindLastIndex` 返回 `-1` 并直接返回 `0`。
  - `limit = Math.Min(count, RemainingHandSpace)` 在循环前只计算一次，且第 86 行使用 `.First(s => s.IsEmpty)`；若 `onDrawn` 回调向手牌塞牌，后续迭代可能超出 `TeamHandLimit` 或抛 `InvalidOperationException`。
- **修复建议**：先查找 `index`；当 `index < 0` 且 `rng is not null && _grave.Count > 0`（且含目标角色卡牌）时触发洗牌后重查；每次迭代重新检查 `RemainingHandSpace > 0` 并改用 `FirstOrDefault(s => s.IsEmpty)`。

#### 1.1.5 `BuiltinCombatConditions.TryParseSettledCard` 无条件拒绝 `ECardType.Physics`
- **位置**：`Src/mod/combat/Condition/BuiltinCombatConditions.cs:817-823`（`TryParseEnumList<TEnum>`）、`1338-1341`（`TryParseSettledCard`）；枚举定义 `Src/frame/content/definitions/ContentEnums.cs:15-17`
- **问题与触发路径**：`TryParseEnumList<TEnum>` 假定所有枚举为 `[Flags]` 并拒绝 `Convert.ToInt64(flag) == 0`，但 `ECardType.Physics == 0`。任何配置 `"cardTypeAny": ["Physics"]` 的 `SettledCardMatches` 条件必定报错 `"未知枚举名 'Physics'"` 且运行时恒为 `false`。
- **修复建议**：为 `TryParseEnumList<TEnum>` 增加 `bool rejectZero = true` 参数，解析 `ECardType` 时传入 `rejectZero: false` 并用 `Enum.IsDefined(flag)` 校验。

#### 1.1.6 `CombatStateMachine.TryApplyPlayerPhase` 漏刷 `FlushOnDamagedHits()`（且仅单轮冲刷）
- **位置**：`Src/mod/combat/statemachine/CombatStateMachine.cs:178-195`（`TryApplyPlayerPhase`）对比 `150-174`（`TryApplyMarblePhase:167`）、`282`（`ApplyPlayCard`）；`Src/mod/combat/runtime/CombatSimulation.cs:866-877`（`FlushOnDamagedHits`）
- **问题与触发路径**：玩家阶段执行主动技、消耗品、手动触发充能球后未调用 `FlushOnDamagedHits()`，若这些动作触发敌人反伤，玩家 `onDamaged` 钩子会滞留在 `_pendingDamagedHits` 中直到后续无关操作（或因胜利被丢弃）。此外 `FlushOnDamagedHits()` 只跑一轮，反击引起的嵌套反伤也会滞留。
- **修复建议**：在 `TryApplyPlayerPhase` 中 `result.Success` 后（`CheckEndConditions()` 前）调用 `simulation.FlushOnDamagedHits()`；内部改为带预算/轮次上限的 `while (_pendingDamagedHits.Count > 0)` 循环。

#### 1.1.7 `CombatStateMachine.ExecuteEnemyPhase` 在 `CheckEndConditions()` 前执行 `ResolveTurnEnd()`
- **位置**：`Src/mod/combat/statemachine/CombatStateMachine.cs:553-582`（`ExecuteEnemyPhase`）
- **问题与触发路径**：最终波中，若敌人攻击被玩家 `onDamaged` 反击击杀最后一名敌人，循环退出后未检查胜负就先执行 `simulation.ResolveTurnEnd()`。若玩家在回合末被中毒/灼烧等 DOT 致死，随后的 `CheckEndConditions()` 会将本应 **Victory** 的战斗误判为 **Defeat**。
- **修复建议**：敌方行动循环结束后立即调用 `simulation.CheckEndConditions()`，若相位变为 `Victory` / `Defeat` / `Player` 则直接返回（非最终波清波时的 `ResolveTurnEnd()` 已由 `CheckEndConditions()` 处理）。

---

### 1.2 战斗子系统（伤害 / Buff / 弹珠 / 普攻 / 充能球）

#### 1.2.1 击杀 / 破血条时表现事件与钩子顺序倒置
- **位置**：`Src/mod/combat/effects/DamagePipeline.cs:71-116`（`Settle`）
- **问题与触发路径**：敌人 HP 归零时，`EnemyLifeBars.OnDepleted(target.Index)`（发出无敌与意图变更事件）和 `Buffs.FireEnemyKilled`（可触发伤害/充能球/Buff 事件）都在 `NotifyAfter(...)`（发出致死一击的 `DamageDealtEvent` 与 `Rules.DispatchAfterDamage`）**之前**执行，导致表现流与规则顺序错乱。
- **修复建议**：将 `OnDepleted` 拆分为「前置写入 `IsAwaitingLifeBar = true`」与「后置发事件/刷意图」，并把状态刷新、`FireEnemyKilled` 移至 `NotifyAfter` 与 `FlushDeferredShieldDepletions` 之后。

#### 1.2.2 致命伤害前护盾在 `OnBeforeFatalDamage` 免疫之前被扣光（且应急护盾不生效）
- **位置**：`Src/mod/combat/effects/DamagePipeline.cs:275-296`（`RunBeforeCore`）
- **问题与触发路径**：`AbsorbByShield` 在第 284 行先扣除玩家护盾并入队破盾事件，第 289 行才检查致命并调用 `FireBeforeFatalDamage`：
  1. 若钩子赋予免伤（`TraitImmuneDamage`），伤害归零但护盾已被白白打光并触发破盾。
  2. 若钩子赋予应急护盾，因 `AbsorbByShield` 已跑完，新盾无法吸收本次致命伤害。
- **修复建议**：先预读可抵扣护盾量 `potentialShield`；若 `packet.Amount - potentialShield >= SharedHpExact`，先触发 `FireBeforeFatalDamage` 并复查 `IsImmune`，未免疫后再执行 `AbsorbByShield`。

#### 1.2.3 `EBuffApplyScope.AllAllies` Buff 在多目标技能下被重复施加 $N^2$ 次
- **位置**：`Src/mod/combat/effects/SkillActionExecutor.cs:469-527`（`ApplyBuffAction`）、`Src/mod/combat/buffs/BuffRuntime.cs:61-72`（`Apply`）
- **问题与触发路径**：`ApplyBuffAction` 遍历 `resolvedTargets`（如 3 名队友）调用 `BuffRuntime.Apply`，后者检测到 `ApplyScope == AllAllies` 又遍历全体队友。3 人队中触发全体 `AllAllies` Buff 会执行 `3 × 3 = 9` 次，可叠加 Buff 获得 3 倍层数，`Replace` Buff 触发 3 次 `OnApply`/`OnRemove`。
- **修复建议**：在 `ApplyBuffAction` 中检测 `def.ApplyScope == EBuffApplyScope.AllAllies` 时，只要存在任意玩家目标即仅调用一次 `Buffs.Apply`。

#### 1.2.4 `BuffRuntime.FireTurnEnd`（及开始/波次/过期）仍对本轮刚被击杀的敌人执行钩子
- **位置**：`Src/mod/combat/buffs/BuffRuntime.cs:591-642`（`FireTurnEnd`），同模式见 `FireTurnStart:393`、`FireWaveStart:647`、`ExpireDuration:714`
- **问题与触发路径**：`SnapshotContainers` 仅在循环前过滤 `!enemy.IsAlive`。若前面的钩子（如玩家回合末伤害或 DOT）击杀了敌人 0，轮到敌人 0 时仍会执行其 `OnTurnEnd` 钩子与过期 `OnRemove`。
- **修复建议**：在各循环每名 `holder`（及单条实例）开始前复查 `holder.Side == ECombatSide.Enemy && !simulation.EnemyTeam.Enemies[holder.Index].IsAlive` 并跳过。

#### 1.2.5 `triggerInterval` 在次数限制、目标检查、`EffectDto.Conditions` 与预算之前提前递增
- **位置**：`Src/mod/combat/buffs/BuffRuntime.cs:831-878`（`FireHook`）
- **问题与触发路径**：`AdvanceHookTriggerInterval` 在第 834 行执行，早于 `CanFireHook`（841 行）、死亡攻击者跳过（857 行）及 `ExecuteEffectRefWhen` 内的条件与预算判定（871 行）。未实际触发的事件也会消耗间隔计数。
- **修复建议**：将 `AdvanceHookTriggerInterval` 移入传递给 `ExecuteEffectRefWhen` 的 `beforeExecution` 回调中，仅在所有校验与预算通过后推进。

#### 1.2.6 `BuffInstance.AddStack` 未逐层记录 `DeferFirstTurnEnd`
- **位置**：`Src/mod/combat/buffs/BuffInstance.cs:124-135, 166-184`（`AddStack`、`TickTurnEnd`）
- **问题与触发路径**：`_deferFirstTurnEnd` 为实例级单个 `bool`。对于 `Duration = 1`、`StackRule = Add`、`DeferFirstTurnEnd = true` 的 Buff，第 1 回合叠第 1 层正常延期；第 2 回合新增第 2 层时 `_deferFirstTurnEnd` 已为 `false`，回合末两层一起归零，新叠的层数当回合即过期。
- **修复建议**：将延期语义按层记录（如入栈时存 `(int Turns, bool DeferFirst)` 或初始写入 `FullDuration + (Def.DeferFirstTurnEnd ? 1 : 0)` 并相应修正显示余量）。

#### 1.2.7 `MarbleBoard.FireLaser` 硬编码 `allowSpawn: false`，激光无法触发 `Spawn` 钉子
- **位置**：`Src/mod/combat/marble/MarbleBoard.Mechanics.cs:117-135`（`FireLaser`）、`Src/mod/combat/marble/MarbleBoard.cs:674-685`（`ApplyDeferredHitGrowth`）
- **问题与触发路径**：规格注释（`MarbleMechanicsTypes.cs:54`、`MarbleBoard.cs:660-662, 1370`）明确要求 `Spawn` 钉子由球、**激光**或投射物直击触发，但 `FireLaser` 经 `ApplyDeferredHitGrowth` 时固定传入 `allowSpawn: false`，导致玉米/石榴等 `Spawn` 钉子被激光击中永不触发。
- **修复建议**：为 `ApplyDeferredHitGrowth` 增加 `bool allowSpawn = false` 参数，仅 `FireLaser` 传 `true`。

#### 1.2.8 `MarbleBoard.HandleBallPhysicalStrike` 碰撞循环中途合并钉子，破坏同一步计分与效果
- **位置**：`Src/mod/combat/marble/MarbleBoard.Mechanics.cs:35-36`（`HandleBallPhysicalStrike`）、`Src/mod/combat/marble/MarbleBoard.cs:1002-1020, 1313-1326`
- **问题与触发路径**：`ExpandPegOnBlueHit` 在遍历 `advance.PegContacts` 中途立即调用 `TryExpandPeg` → `ResolvePegMergesAndDepenetrate`。若当前钉子与邻钉合并，后续 `ApplyStepPegEffectsAndMerge` 因 `!_pegs.Contains(peg)` 跳过该钉子的成长/加分/生成效果；若邻钉也在 `advance.PegContacts` 中，还会继续对已移除的旧钉子计分。
- **修复建议**：在 `MarblePegContact` 上记录 `ExtraExpand` 延迟到 `ApplyStepPegEffectsAndMerge` 完成全部接触计分后再执行，并在 `advance.PegContacts` 循环开头守卫 `if (!_pegs.Contains(contact.Peg)) continue;`。

#### 1.2.9 `MarbleBoard.AdvanceStep` 派发 `OnBallSettled` 未快照 `_pegHooks`
- **位置**：`Src/mod/combat/marble/MarbleBoard.cs:967-977`（`AdvanceStep`）
- **问题与触发路径**：第 973 行直接 `foreach (var hook in _pegHooks)`（其余 7 处均做了 `.ToArray()` 快照），任意 `OnBallSettled` 回调增删钩子将抛 `InvalidOperationException`。
- **修复建议**：遍历前执行 `var hooks = _pegHooks.ToArray();`。

#### 1.2.10 `NormalAttackRuntime.SettleCSkill` 提前冻结目标与 `powerScale`
- **位置**：`Src/mod/combat/normalattack/NormalAttackRuntime.CSkill.cs:20-62`（`SettleCSkill`）
- **问题与触发路径**：在任何支援阶段与伤害阶段执行之前就冻结了所有角色的 `powerScale` 与 `targets`：前一位角色支援阶段加的 C 技能倍率对后续角色无效；前一位角色打死目标后，后一位角色会继续打已死敌人而不重选目标。
- **修复建议**：支援阶段结束后重算 `powerScale`；每次伤害阶段前复查并重选已死的 `ETargetSide.Enemy` 目标。

#### 1.2.11 `OrbRuntime.Grant` 在检查满队列触发前先派发 `FireOrbGranted`
- **位置**：`Src/mod/combat/orbs/OrbRuntime.cs:66-92`（`Grant`）
- **问题与触发路径**：入队第 7 颗球使队列达到 `7/7` 后，第 81 行先触发 `FireOrbGranted`，第 90 行才检查 `Queue.IsFull` 自动触发。若 `OnOrbGranted` 被动额外赠球，因队列仍满，`TryEnqueue` 返回 `false` 并静默吞掉新球。
- **修复建议**：满队列时先自动触发（或延后 `FireOrbGranted`），确保钩子赠送的充能球能正常入队。

---

### 1.3 UI 框架与事件系统

#### 1.3.1 重开已挂载的 `HideBelow` 窗口不会置顶，导致窗口持续不可见
- **位置**：`Src/frame/ui/UIRuntimeData.cs:25-41`（`AddToNode`）、`Src/frame/ui/States/UIOpenStateHandler.cs:42-45`
- **问题与触发路径**：先开 `WinA` 再开 `WinB`（均 `HideBelow=true`）后再次 `OpenAsync("WinA")`，因 `UI.GetParent() == parent`，`AddToNode` 直接早退不更新 `_uiSort` / `MoveChild`；`NavStack.Contains(vo.Id)` 也跳过调整。`UpdateLayers()` 仍先看到 `WinB` 而继续隐藏 `WinA`，`IsUITop`/`BackAsync` 也错乱。
- **修复建议**：新增 `UILayer.BringToFront(BaseWin ui)` 并在同父节点重开时调用；`UIOpenStateHandler` 中改为 `NavStack.Remove(vo.Id); NavStack.Push(vo.Id);`。

#### 1.3.2 `UIManager.OpenChildAsync` 用全非空 `DefaultUIOpenOpt.Value` 覆盖父窗口配置
- **位置**：`Src/frame/ui/UiManager.cs:224-225, 254-258`（`OpenChildAsync`）；参考 `Src/frame/ui/Def/DefaultUIOpenOpt.cs:9-17`
- **问题与触发路径**：`openOpt` 为 `null` 时填入全字段非空的 `DefaultUIOpenOpt.Value` 并作为最高优先级合并，直接覆盖 `ParentOpenOpt` 与父窗口自身的 `Layer`/`HideBelow`/`Align`/`CacheTime`/`AnimType`。此外 `payload ?? new object()` 会伪造无意义对象。
- **修复建议**：保持 `optForRoot` 可空，仅在非空时 `finalOpt.MergeFrom(optForRoot)`；改为 `object? voForCur = payload;`。

#### 1.3.3 `UIManager._ExitTree()` 不释放缓存态 UI 节点且 `UILoadContext` 未释放 `CancellationTokenSource`
- **位置**：`Src/frame/ui/UiManager.cs:70-74`、`Src/frame/ui/States/UICloseDoneStateHandler.cs:37-54`、`Src/frame/ui/UILoadContext.cs:27-32`
- **问题与触发路径**：处于 `EUIState.Cache` 的 UI 已 `RemoveChild` 脱树，仅被 `VoRegistry._map` 持有。`UIManager._ExitTree()` 未销毁这些节点导致 Godot ObjectDB 孤儿节点泄漏，也未清理 `EventDispatcher`；`UIDestroyStateHandler` 仅调用 `vo.Load.Cancel()` 而未 `Dispose()` `LoadToken`。
- **修复建议**：在 `_ExitTree()` 中取消/销毁所有 `VoRegistry.Map` 项并释放有效的 `UI`/`Mask` 节点、清空 `NavStack` 与 `EventDispatcher.OffAll()`；新增 `UILoadContext.Dispose()` 并在销毁处理器调用。

#### 1.3.4 `UIManager.UpdateLayers()` 静默丢弃重入调用
- **位置**：`Src/frame/ui/UiManager.cs:488-495`、`Src/frame/ui/UILayerManager.cs:53-81`
- **问题与触发路径**：虽然 `UILayerManager` 支持 `_visibilityVersion` 重入检测，但外层 `UIManager.UpdateLayers()` 遇到 `_updatingLayers == true` 时直接返回。若 `OnLayerVisibleUpdate` 回调内开关窗口，嵌套刷新会被丢弃，留下陈旧显隐状态。
- **修复建议**：增加 `_layersDirty` 标志：重入时置 `true` 返回，外层用 `do { _layersDirty = false; LayerManager.UpdateLayers(); } while (_layersDirty);` 收敛。

#### 1.3.5 `EventListener<TPayload>.Invoke` 在 `FailureMode == Throw` 时泄漏死 `Once` 监听器
- **位置**：`Src/frame/mvc/EventDispatcher.cs:65-95`（`Invoke`）
- **问题与触发路径**：`TryClaimOnce` 将 `IsActive` 置 `false` 后执行回调；若 `FailureMode == Throw` 且回调抛异常，第 87 行直接重抛并跳过 `if (Once) Owner.OffListener(this);`，导致死监听器永久滞留在 `_handlers`、`_callerMap` 和 `_decoratedBindings` 中。
- **修复建议**：将 `if (Once) Owner.OffListener(this);` 移入 `finally` 块。

---

### 1.4 Run / Global 业务与战斗表现

#### 1.4.1 战斗表现中途重开战斗/回合死锁，且 Godot 4 `Tween.Kill()` 使多处 `await ToSignal(tween, Finished)` 永久挂起
- **位置**：
  - `Src/mod/run/Ui/Combat/CombatWin.cs:825-859, 1388-1444`（`PlayPendingAsync`、`OnSimulationReplaced`）
  - `Src/mod/run/Ui/Combat/Presentation/CombatPresentationDirector.cs:42-93`（`PlayAsync`、`Clear`）
  - `Src/mod/run/Ui/Combat/Presentation/CombatAnimator.cs:161-185, 247-285, 372-386, 451-471`
  - `Src/mod/run/Ui/Combat/CombatWin.StageView.cs:290-334, 427-438`
  - `Src/mod/run/Ui/Combat/Presentation/UnitTweens.cs:17-194`
  - `Src/mod/global/Ui/Comp/CharacterPresenter.cs:54-58, 82-144`（`PlayHitFlashAsync`、`PlayTelegraphAsync`、`PlayDissolveOutAsync`）
- **问题与触发路径**：
  1. `OnSimulationReplaced` 仅调用 `_director.Clear()` 清空队列，未取消正在执行的 `PlayAsync`，也不重置 `_director.IsPlaying`。新局创建后后续 `PlayPendingAsync()` 全被 `if (_director.IsPlaying) return;` 拦住；旧播放结束后因代次不符早退，跳过 `SyncFromState()` 与 `CheckBattleEnd()`。
  2. Godot 4 中 `Tween.Kill()` 或节点离树释放**不会**触发 `Finished` 信号，所有 `await ToSignal(tween, Finished)` 会永久挂起并泄漏续体（`CharacterPresenter` 的 `TweenMethod` 闭包也未检查 `IsInstanceValid(sm)`）。
  3. `CombatAnimator` 与 `PlayMarbleSettlementRevealCoreAsync` 在 `await` 后缺少代次与 `IsInstanceValid` 校验，可能清空新战斗的卡槽/充能球。
- **修复建议**：每代次维护 `CancellationTokenSource` 与活动 Tween 列表（重开/离树时取消并 Kill）；封装基于 `TaskCompletionSource` 的可取消 Tween 等待辅助（`Finished` 与取消令牌任一完成即返回）；`await` 后统一检查 `IsPlaybackValid(generation)` 与 `GodotObject.IsInstanceValid(...)`。

#### 1.4.2 `CodexDlg` 快捷属性筛选按钮恒返回 0 条结果
- **位置**：`Src/mod/global/Ui/CodexDlg.cs:598`（`RefreshCardFilteredList`）、`797`（`RefreshCharacterFilteredList`）；`Src/mod/global/Ui/CardCodexQuery.cs:189-203`、`Src/mod/global/Ui/CharacterCodexQuery.cs:169-182`
- **问题与触发路径**：点击红/蓝/绿/黄快捷筛选按钮时构造了 `ECardFilterOp.Equal`，但 `CardCodexQuery.MatchElement` 与 `CharacterCodexQuery.MatchFlags` 仅处理 `Contains` 与 `Exact`，`Equal` 全部落入 `_ => false`。
- **修复建议**：将上述两处的 `ECardFilterOp.Equal` 改为 `ECardFilterOp.Contains`。

#### 1.4.3 `ToastItem.PlayRecycle` 误用 `Tween.SetParallel()` 导致停留时间失效
- **位置**：`Src/mod/global/Ui/Toast/ToastItem.cs:48-65`（`PlayRecycle`）
- **问题与触发路径**：`TweenInterval(stayMs)` 后紧跟 `_tween.SetParallel()` 会把当前步骤（第 0 步）切为并行，淡出与上移在 `t = 0` 即与 `TweenInterval` 同时开始，并与入场 `_enterTween` 的透明度动画冲突。
- **修复建议**：保持默认顺序模式，仅在第二条动画上调用 `.Parallel()`（先 `TweenInterval`，再 `TweenProperty(modulate:a)`，后 `.Parallel().TweenProperty(position:y)`，最后 `TweenCallback`）。

#### 1.4.4 `VirtualList.ResolveFlowCellSize` 泄漏脱树 `probe` 节点
- **位置**：`Src/mod/global/Ui/VirtualList.cs:470-482, 651-677`
- **问题与触发路径**：`FlowLayout == true` 且 `FlowItemSize == Vector2.Zero` 时首次测量调用 `CreateNewItem()` 产出 `GetParent() == null` 的 `probe` 节点，测量完放回 `_itemPool`（不挂载父节点）。若列表在未滚出使用前被释放，`probe` 将作为孤儿节点泄漏在 ObjectDB 中，同时脱离场景树测量也吃不到主题字体/样式。
- **修复建议**：在测量与归还池前先将无父节点的 `probe` 加入 `_itemContainer`。

#### 1.4.5 出战部署丢档、`RunConsumableDlg` 漏调 `base.OnExitTree()`、教程单人队软锁、全局/局内存档完整性缺陷
- **位置与问题**：
  1. **部署未保存**：`Src/mod/run/Ui/RunCharacterDeckDlg.cs:71, 240-250` 与 `Src/mod/run/Ui/RunTeamEditDlg.cs:96, 135-141` — 两个对话框各自创建独立的 `RunTeamEditService`；部署角色仅标脏 `RunCharacterDeckDlg._service` 且关闭不存盘，`RunTeamEditDlg.OnClose()` 只检查自身 `_service.IsDirty`，导致换人丢档。
  2. **静态事件泄漏**：`Src/mod/run/Ui/Items/RunConsumableDlg.cs:55-58` — 覆写 `OnExitTree()` 漏调 `base.OnExitTree()`，导致 `BaseDlg` 订阅的静态事件 `PresentationSettings.HighVisualEffectsChanged` 永不解绑且回调已释放节点。
  3. **教程第 2 步软锁**：`Src/mod/run/tutorial/CombatTutorialGuide.cs:81-114`、`Src/mod/run/Ui/Combat/CombatWin.cs:792-799, 1784-1812` — `ValidateParty()` 允许 1 人出战，但教程第 2 步要求 `_switchedInStep2` 为真才能结束回合；此外 `CanSlotPlayAnyCard` 仅比较能量未校验出牌条件与合法目标。
  4. **全局存档残缺崩溃**：`Src/mod/global/Save/GlobalSaveDto.cs:27-38`、`Src/mod/global/Save/GlobalSaveService.cs:81-116` — 缺少字典字段的合法 JSON 反序列化后 4 个字典为 `null`，`Normalize()` 未兜底，启动时 `MainRoot.InitSoundManager()` 直接抛 `ArgumentNullException` 而不回退 `.bak`；`TryRead` 也未捕获 `UnauthorizedAccessException`。
  5. **局内存档完整性缺口**：`Src/mod/run/save/RunSaveService.cs:42-63, 73-105, 161-164`、`Src/mod/run/RunDto.cs:90-120`、`Src/mod/run/RunMod.cs:281-282, 371-390`、`Src/mod/run/PlayerRunState.cs:26-31` — 多份存档未按修改时间排序且写入不删旧 ID 文件；`null` 坏文件不归档；`HasRestorableStructure()` 未拦截 `Phase is Battle/BattleEnd/Finished` 及非法环数/金币/重复角色索引；`RestoreFrom` 未清空多余槽位；`ToDto()` 每次覆写 `CreatedAt`；`GetEventFlag<T>` 读档后遇 `JsonElement` 恒返回 `default`。
- **修复建议**：分别在 `RunCharacterDeckDlg.OnClose` 保存脏状态（或共享服务/由 `RunController` 自动存盘）；补 `base.OnExitTree()`；教程兼容单人队并复用 `CombatCommandValidator`/`CombatTargeting`；`GlobalSaveDto.Normalize()` 兜底初始化字典并捕获 `UnauthorizedAccessException`；完善 `RunSaveService` 排序/归档/结构校验、`RunMod.CreatedAt` 持久化、槽位清理及 `JsonElement` 解包。

---

### 1.5 内容 Mod 管道、校验与 PuerTS 脚本

#### 1.5.1 `ContentModActivationPlanner` 未级联传递依赖缺失且忽略 `Optional` 依赖
- **位置**：`Src/frame/content/ContentModActivationPlanner.cs:15-40, 43-97`
- **问题与触发路径**：若 A 依赖 B、B 依赖缺失的 C，B 被跳过后 `TopologicalSort` 过滤掉了 `B -> A` 边，导致 A 失去入度并被错误激活；且 `Dependencies.Optional` 从未加入排序边。
- **修复建议**：在初筛后做不动点剪枝循环移除任何缺失必需依赖的候选 Mod，并为 `Optional` 增加排序边（注意容忍仅由可选依赖构成的环）。

#### 1.5.2 `ContentModPipeline` 加载失败未向下游级联，且失败 Mod 仍注册进 `ModScriptCatalog`
- **位置**：`Src/frame/content/ContentModPipeline.cs:154-184`（`RebuildCore`）
- **问题与触发路径**：上游 Mod A 抛 `ContentModLoadException` 后虽被跳过，但依赖 A 的下游 Mod B 仍继续加载，且第 181 行将包含失败 Mod A 的 `activation.OrderedActiveMods` 传给 `_scriptCatalog.Rebuild`。
- **修复建议**：记录实际加载成功的 `loadedEntries`/`loadedModIds`，跳过缺失已加载依赖的下游 Mod，并仅向 `_scriptCatalog.Rebuild` 传入 `loadedEntries`。

#### 1.5.3 `ModScriptResultParser` 静默丢弃 PuerTS `ScriptObject` 字典（`params`、`weights`），并在坏权重下抛未捕获异常
- **位置**：`Src/frame/scripting/ModScriptResultParser.cs:41-45, 196-205, 318-326`
- **问题与触发路径**：`ConvertToDictionary` 仅识别 `IDictionary<string, object>`，而 PuerTS 传回的 JS 对象是 `ScriptObject`，导致所有脚本提案的 `params`（如 `{ amount: 5 }`）与 AI `weights` 被清空；且第 200-203 行直接 `Convert.ToInt32` 未防异常。
- **修复建议**：在 JS/C# 边界统一序列化为托管结构（如在锁内 `JSON.stringify` + `System.Text.Json` 或遍历 `Object.keys`），用 `ContentParameters.TryInt` 安全解析权重并填写 `error`。

#### 1.5.4 `ModScriptResultParser` 拒绝空数组、Story/Event 解析不认 JS 数组，且 `0..31` 兜底循环造 `null`
- **位置**：`Src/frame/scripting/ModScriptResultParser.cs:68-72, 135, 254-281, 301`
- **问题与触发路径**：`TryGetIndexedObjects` 返回 `items.Count > 0`，导致 `{ proposedEffects: [] }` 被误判失败；`catch` 中探测 `0..31` 会把 JS 越界 `undefined` 拼成 32 个 `null` 并截断超过 32 项的数组；`TryParseStoryOptions` / `TryParseEventResult` / `ReadStringList` 仅接受 `is IList`，导致 `base_rogue.js` 等返回 JS 数组全部失败。
- **修复建议**：统一走一套数组提取逻辑（支持 `length == 0`），移除 `0..31` 兜底循环。

#### 1.5.5 宿主脚本上下文契约与基础 Mod 脚本不匹配
- **位置**：`Src/frame/scripting/ScriptContextFacade.cs:5-38`、`Config/mods/base-game/scripts-src/effects/script_demo.mts:1-6`（`scripts/effects/script_demo.js:6`）、`Config/mods/base-game/scripts-src/stories/base_rogue.mts:1-12`
- **问题与触发路径**：C# 暴露 PascalCase（`Contains`/`NextInt`/`Log`）且无 `runSeed`/`streamKey`；而 `script_demo.js` 调用 `ctx.nextInt(4, 8)`，`base_rogue.mts` 声明 `{ runSeed, streamKey }`，运行时直接抛 `TypeError: ctx.nextInt is not a function`。
- **修复建议**：统一 JS 上下文契约（例如在 `ModScriptRuntime.Invoke` 内包装 camelCase 门面并补齐 `runSeed`/`streamKey`/`layer`/`callerId`），并补充直接执行真实 `script_demo.js`/`base_rogue.js` 的集成测试。

#### 1.5.6 `ContentSynchronousCycleValidator` 剪枝漏报真环（非确定性）且参数覆写跨节点串边
- **位置**：`Src/frame/content/ContentSynchronousCycleValidator.cs:64-72, 81-88, 113-127, 147-172`
- **问题与触发路径**：
  1. 节点首次经非致命环探索后即写入 `visited`，后续路径经同一节点构成真实无限死循环时会被剪枝漏报；因 `HashSet<Node>` 哈希顺序随机，检测结果跨运行非确定。
  2. 调用方 `Params` 覆写生成的出边被直接挂在共享目标节点上，使复用同一参数化效果的不同 Buff 互相串边误报死循环。
- **修复建议**：在子树遇到被过滤回边时不要缓存进 `visited`（或改用确定性排序的 SCC 检测）；参数覆写边挂到调用方/调用点节点而非共享定义节点。

#### 1.5.7 `ModScriptLoader` 回退到 `DefaultLoader(AppContext.BaseDirectory)` 导致模组路径逃逸
- **位置**：`Src/frame/scripting/ModScriptLoader.cs:16, 24-51, 76-109`、`Src/frame/scripting/ModScriptRuntime.cs:72`
- **问题与触发路径**：`TryResolveModScript` 拦截路径穿越并返回 `false` 后，`FileExists`/`ReadFile` 却回退到 `_fallback`（`DefaultLoader(AppContext.BaseDirectory)`），模组脚本可藉此读取目录外文件。此外 V8 `ScriptEnv` 默认暴露完整 `CS` (.NET CLR) 命名空间。
- **修复建议**：仅对 PuerTS 内置运行时脚本白名单回退 `_fallback`/`TryGetEmbedded`；若允许第三方不可信 Mod，明确文档化或限制 `CS` 访问。

#### 1.5.8 `ModScriptRuntime` 线程亲和性、锁外返回活 `ScriptObject`、空函数缓存与原生句柄泄漏
- **位置**：`Src/frame/scripting/ModScriptRuntime.cs:61-74, 126-151, 161-174`
- **问题与触发路径**：`Recreate`/`Dispose` 未调用 `EnsureOwnerThread()`；`Invoke` 在释放 `_gate` 锁后把活的 `ScriptObject` 返回给解析器，并发重建/销毁时崩溃；入口函数缺失时将 `null` 写入 `_entryCache`；从未调用 `_env.Tick()` 导致原生 V8 句柄累积泄漏。
- **修复建议**：在 `Recreate`/`Dispose` 校验线程亲和性；拒绝缓存 `null` 函数；在 `lock (_gate)` 内完成返回值到托管结构的转换；周期性（或每次调用后）在主线程调用 `_env.Tick()`。

---

## 2. 中危问题（潜在故障 / 边界失配 / 资源与状态隐患）

### 2.1 GAS 与战斗核心
1. **负数属性被永久钳制为 0** — `Src/frame/gas/AttributeAggregator.cs:69-94`：`_consumed[id]` 归零后不移除，此后 `PublishCurrentValue` 永久执行 `MathF.Max(0f, aggregated)`，破坏 `AllowNegative = true` 属性。
2. **独立 GAS 伤害只改 `CurrentValue` 不改 `BaseValue`** — `Src/frame/gas/Executions/DamageExecution.cs:141-147`：`spec.DamageReceiver is null` 时，后续 `Recalculate` 会将血量恢复到未受伤的 `BaseValue`。
3. **挂起 GE 的 `OnApply`/`OnRemove` 不对称且提前触发重算** — `Src/frame/gas/AbilitySystemComponent.cs:145-146, 210-217, 388-413`：在挂起/恢复切换下可能只触发其一；且 `UpdateSuspensionState(active)` 在 `_activeEffects.Add(active)` 之前执行，导致多余的全量重算。
4. **延迟激光 `_deferredFireLasers` 跨波次/回合泄漏** — `Src/mod/combat/runtime/CombatSimulation.cs:76-94, 1082-1169`、`Src/mod/combat/runtime/CombatSimulation.Marble.cs:78-122`：弹珠阶段若经主动技/消耗品/充能钉直接清波，未清空的延迟激光会残留至下一波弹珠阶段发射。
5. **`[跃迁]` `ResolveFreePlayedCard` 绕过嘲讽、覆盖外层 `LastSettledCard` 且未设置 `CurrentDiscardChannel`** — `Src/mod/combat/statemachine/CombatStateMachine.cs:306-412`：`ResolveFreePlayedCardTargets` 未经 `CombatTauntPolicy`；`finally` 写死清空 `LastSettledCard` 而非保存恢复；未切换 `EDiscardChannel.CardExecution`。
6. **休眠 Buff 计入条件且 `teamWide` 聚合口径不一致** — `Src/mod/combat/Condition/CombatCondContext.cs:192-219, 309-317`（对比 `PlayerTeamState.cs:71-89`）：未过滤 `IsDormant`；`teamWide` 此处取 `Max`，而 `BuffStacksScaled` 取 `Sum`。
7. **`ETargetSide.Ally` 敌我语义不统一** — `Src/mod/combat/CombatTargetResolver.cs:135-145`（排除自身）对比 `Src/mod/combat/CombatTargeting.cs:66-77`（包含自身）。
8. **`ICombatRule.OnBattleStart` 为死接口且胜负优先级与注释相反** — `Src/mod/combat/rules/ICombatRule.cs:8`、`CombatRuleEngine.cs:1-62`（从未派发 `OnBattleStart`）；`AllEnemiesDefeatedVictoryRule`（900）先于 `SharedHpDefeatRule`（1000）执行，与文档相反。

### 2.2 战斗子系统
1. **`EffectExecutionBudget.TrySpendStep` 在 `_depth == 0` 时重置 `_steps = 0`** — `Src/mod/combat/effects/EffectExecutionBudget.cs:26-34`、`Src/mod/combat/effects/DamagePipeline.cs:37`：`Settle` 未调用 `TryEnter()`，顶层直接调用时递归保护失效。
2. **多段/AOE 仍处理已死敌人且 `SettleMarbles` 读取 `HadNextLifeBar` 时机偏晚** — `DamagePipeline.cs:34-121`、`CombatEffectExecutor.cs:473-482`、`GameplayEffectApplicator.cs:90-175`、`NormalAttackRuntime.Marble.cs:234-262`、`OrbRuntime.cs:297-316`：需在 `Settle` 入口/循环内跳过已死敌人，并在 `Settle` 前快照 `enemy.HasNextLifeBar`。
3. **`SkillPayloadExecutor.ExecutePhase` 漏检 `ChainEffects` 父条件；`SkillActionExecutor` 漏传 `payloadOverrides`** — `Src/mod/combat/effects/SkillPayloadExecutor.cs:111-136`、`Src/mod/combat/effects/SkillActionExecutor.cs:114-118, 202-204`。
4. **`SkillActionExecutor.ExecuteDetonateBuff` 漏乘 `CurrentCSkillPowerScale`** — `Src/mod/combat/effects/SkillActionExecutor.cs:1600-1617`。
5. **Buff 生命周期刷新/钩子不一致** — `Src/mod/combat/buffs/BuffRuntime.cs:95, 173-181, 318-333, 612-626, 688-689`：`AddDomainBuff` 缺休眠/队级缩放/存在条件刷新；`StackOrAdd` 在刷休眠前触发 `OnRemove`/`OnApply`；`FireTurnEnd` 独立层衰减漏发 `OnStackChanged`；`FireOnDamagedHits` 未复查 `!instance.IsDormant`。
6. **`MarblePhysics.ClampInsideWalls` 忽略 `VoidFloorY` 且静止阻尼作用于 `IgnoreGravity` 球** — `Src/mod/combat/marble/MarblePhysics.cs:169-178, 224-230`。
7. **`MarbleRuntime.PredictNextLaunch` 漏套用虚空地板默认寿命** — `Src/mod/combat/marble/MarbleRuntime.cs:193-209`（预览轨迹比真实球更长）。
8. **充能钉合并生成新 ID 后绕过单球单次触发上限** — `Src/mod/combat/marble/MarbleBoard.cs:840-862`、`MarbleBoard.Mechanics.cs:255`。
9. **`CombatPresentationLog.Emit` 未冻结 `OrbsTriggeredEvent.RetainedOrbs` 及 `MarbleFxEvent` 内的可变 `List<string>`** — `Src/mod/combat/presentation/CombatPresentationLog.cs:23-33`、`MarbleBoard.Mechanics.cs:81, 136, 229`。
10. **`MarbleCalculationRevealEvent` 发出早于 `SettleCSkill` 与 `FireBeforeMarbleAttackSettle`** — `Src/mod/combat/normalattack/NormalAttackRuntime.MarbleHeal.cs:74-96`（展示 Count 可能与实际结算不一致）。
11. **`SkillActionExecutor.GainOrbAction` 的 `fillToCap` 硬编码 `OrbQueue.Capacity` 且未应对中途满球触发** — `Src/mod/combat/effects/SkillActionExecutor.cs:544-567`。

### 2.3 框架、启动与基础设施
1. **在途 `OpenAsync` 被关闭/覆盖/注销时静默丢弃 `OnFail` 回调** — `Src/frame/ui/UiManager.cs:171-180, 271-277, 409-420`、`Src/frame/ui/States/UIDestroyStateHandler.cs:25, 52`。
2. **缓存窗口保留陈旧 `HideBool["hideBelow"]`，重开播动画时全程不可见** — `Src/frame/ui/States/UICloseDoneStateHandler.cs:37-50`、`Src/frame/ui/States/UIOpenStateHandler.cs:91-94`。
3. **`ForceCloseTimeout` 未清理动画与 `AnimState`** — `Src/frame/ui/UIVoRegistry.cs:62-71`。
4. **`RedDotService` 泄漏 `_updateNode`、`MarkDirty` 缺 `IsInstanceValid` 且重复入队 `CallDeferred`、`_pendingParents` 未随 `UnregisterParent` 清理** — `Src/frame/notification/RedDotService.cs:99-108, 490-521`、`Src/MainRoot.cs:35, 128-135`。
5. **`SoundManager.SetMuteFlag` 淡出前即暂停 BGM/Ambient，且总线不足时创建空 `Tween`** — `Src/frame/audio/SoundManager.cs:163-219`。
6. **`MainRoot._Ready` 过晚配置 `EventDispatcher` 日志器且未观察 `OpenMenuAsync()` 异常** — `Src/MainRoot.cs:26-39`。
7. **`BaseDlg` 裸写 `+=`/`-=` 并维护 `_fxSubscribed`（违背 `BindingScope` 规范）** — `Src/frame/ui/Base/BaseDlg.cs:29-39, 253-258`。
8. **`BaseWin.InvokeInitEvent` 在首开/缓存重开时重复绑定子 `BaseCmp` 并二次触发 `OnOwnerRebind()`** — `Src/frame/ui/Base/BaseWin.cs:114-120`、`BaseCmp.cs:34-62`、`BindingScopeEvents.cs:105-115`。
9. **`StateMachine.TransitionTo` 在 `OnExit` 重入切换后仍执行旧目标的 `OnEnter`** — `Src/frame/stateMachine/StateMachine.cs:47-59`。
10. **`UiNodePool<T>` 重新 `Configure` 不清空 `_items`，遍历缺 `IsInstanceValid`** — `Src/frame/ui/UiNodePool.cs:36-47, 94-164`。
11. **`GodotMainThreadSyncContext.Send` 吞回调异常，卸载后调用将永久死锁** — `Src/frame/util/GodotMainThreadSyncContext.cs:26-49, 75-95`。
12. **`BundledContentModStager.CopyResourceTree` 检查不可达的 `bytes is null`，且先删 `extractRoot` 再验证源目录** — `Src/fixed/godot/BundledContentModStager.cs:24-29, 67-75`（应检查 `FileAccess.GetOpenError()`）。

### 2.4 内容管道与脚本宿主
1. **`ContentDefinitionValidator.GetStringParam` / `GetStringListParam` 在 `null` 值下抛 NRE** — `Src/frame/content/ContentDefinitionValidator.cs:2036-2055, 2096-2101`。
2. **`ValidateGameplayEffectIdParam` 在 `store.GameplayEffects.Count == 0` 时跳过校验，破坏级联移除** — `Src/frame/content/ContentDefinitionValidator.cs:1978`。
3. **`ModifyDrawCount` / `GainShield` / `ModifyDrawCountByDiscard` / `DrawByDiscard` 未拒绝缺失 `amount`/`perCard`** — `Src/frame/content/ContentDefinitionValidator.cs:717-736, 939-949, 1196-1200`。
4. **`HasMixedExecutions` 大小写敏感导致漏检 C 技能混合载荷** — `Src/frame/content/ContentDefinitionValidator.cs:1950-1960`。
5. **校验覆盖缺口**：`ValidateBuffs` 未检属性 ID/有限值/除零、`ValidateGameplayTags` 未检父标签环、`ValidateEffectRefs`/`ActionRefs` 未检覆写的 `buffId`/`orbTypeId`、`TryParseConditionRef` 未传 `ContentDefinitionJson.Options` — `Src/frame/content/ContentDefinitionValidator.cs:585-652, 849-861, 1511-1540, 1787-1891`。
6. **`ContentModBootstrap.EnsureModCopied` 先删旧目录再拷贝，拷贝失败会连旧 Mod 一起丢失** — `Src/frame/content/ContentModBootstrap.cs:51-78`。
7. **`ContentModPipeline.RebuildCore` 在存在重复 `ModId` 目录时吞掉激活跳过日志** — `Src/frame/content/ContentModPipeline.cs:139-151`。
8. **`ContentModDiscovery` 未捕获 `IOException`、`mod.json` 显式 `null` 字段引起下游 NRE、未校验 `ContentRoot` 越界** — `Src/frame/content/ContentModDiscovery.cs:33-56`、`ContentModManifestDto.cs:20-32`。
9. **`ModScriptPathCollector.Collect` 漏收 `store.Stories` 导致故事脚本未预热** — `Src/frame/scripting/ModScriptPathCollector.cs:8-92`。
10. **`PuertsContentEffectScriptHost.TryExecute` 使用恒定 `StreamKey`，同局内脚本 RNG 每次结果相同** — `Src/frame/scripting/PuertsContentEffectScriptHost.cs:24-31`。
11. **`GameDefinitionRegistry.Rebuild` 误归类未移除校验错误、硬编码空 `ValidationErrors`，且直接暴露可变 `Store`** — `Src/frame/content/GameDefinitionRegistry.cs:18, 49-71`。
12. **`LubanTableConverter` 静态 `FieldCache` 非线程安全、漏处理 `byte`/`short`/`uint`/`decimal` 等数值、字典键未用 `InvariantCulture`、`RawJsonFields` 全局按名匹配丢非字符串字段** — `Src/frame/content/LubanTableConverter.cs:32, 93-103, 123-198`。
13. **`DamageTypeParser.TryParse` 与 `FlagsEnumJsonConverter.ParseOne` 接受任意未定义数字字符串（如 `"999"`）** — `Src/frame/content/definitions/DamageTypeSpec.cs:60, 105`、`FlagsEnumJsonConverter.cs:40`。
14. **`ContentModLoader.LoadJsonTables` 缺表时 `JsonDocument.Parse("[]")` 未 `using` 释放** — `Src/frame/content/ContentModLoader.cs:77`。

### 2.5 Run 与 Global 业务 UI
1. **`RunNodeDlg.OpenConsumableReplacement` 多消耗品事件仅预览首个物品、存在无限递归弹窗风险、回调未检 `IsInstanceValid(_text)`** — `Src/mod/run/Ui/RunNodeDlg.cs:232-272, 297-314`。
2. **战斗中丢弃消耗品绕过 `ReplayLog`，`RestartTurn()` 后消耗品会复活** — `Src/mod/run/adventure/RunAdventureService.cs:397-404`、`Src/mod/run/RunController.cs:469-519`。
3. **`RunController.CreateRun` 复用不清理旧状态；`TryLoadLatest` 不关闭次级 Run 弹窗（悬空订阅旧 `RunMod`）；`RemoveFromCharacterPool` 未派发解绑事件** — `Src/mod/run/RunController.cs:74-97`、`RunRuntime.cs:191-207`、`RunMainWin.cs:339-349`、`RunMod.cs:107-119`。
4. **`MarblePanelCmp` 在 `OnReady()` 注册回调/信号并在 `OnExitTree()` 清空（缓存重挂后失效）** — `Src/mod/run/Ui/Combat/MarblePanelCmp.cs:205-263`。
5. **Run / Global 多处违背 `BindingScope`、`new Control` 拼 UI、`AppRoot.Services` 越权** — 完整清单见 §3（在总览计数中分别计入 Run 中危 3 项与 Global 中危 3 项）。
6. **`UiAtmosphereRig._Process` 每帧覆盖关闭高特效时的 `0.45x` 灯光衰减** — `Src/mod/global/Ui/Comp/UiAtmosphereRig.cs:125-169`。
7. **`ModFactory` 启动中途失败泄漏 `scriptRuntime`，且 `CharacterHeadCrop.Cache` 静态纹理缓存永不清理** — `Src/mod/ModFactory.cs:88-113, 184-215`、`Src/mod/AppRoot.cs:45-64`、`Src/mod/global/Ui/CharacterHeadCrop.cs:25-45`。
8. **`BaseCardItem` 与 `BaseCharacterItem` 按下后拖出卡片外松手仍触发点击/长按** — `Src/mod/global/Ui/Comp/BaseCardItem.cs:236-277, 510-520`、`BaseCharacterItem.cs:109-142, 262-271`。
9. **`KeywordTipService` 锚点离树未解绑闭包、首帧闪现旧坐标、提示框大于视口时 `Clamp` 上下界倒挂** — `Src/mod/global/Ui/Tip/KeywordTipService.cs:176-180, 224-225, 286-293`。
10. **`TermCodexBuilder` 从未翻译的 Key 提取 `[url=kw:...]` 导致永不生效，且多处本地化 `string.Format` 未防 `FormatException`** — `Src/mod/global/Glossary/TermCodexBuilder.cs:122, 232-296, 315-319`、`GlossaryDlg.cs:186-189`、`ToastService.cs:48-50`、`AlertDlg.cs:172, 180`。
11. **`AlertDlg.OnClose` 在 `AlertClosePolicy.Ok` 下忽略 `OkCallbackWithCheckbox`** — `Src/mod/global/Ui/AlertDlg.cs:86-90`（对比 `128-131`）。
12. **`SettingDlg` 无改动关闭也重写存档与 `.bak`、异步弹确认框存在关闭竞态、`GameSettingsApplier` 布尔解析把 `"false"` 判为 `true`** — `Src/mod/global/Ui/SettingDlg.cs:482-529, 569-577`、`Src/mod/global/Def/GameSettingKeys.cs:68-87`。

---

## 3. 项目硬性约定（`Doc/AGENT.md`）违背清单

### 3.1 裸写 `+=` / 手动 `_fxSubscribed` / 错误生命周期订阅（应统一走 `BindingScope` 且写在 `InitEvent` / `_EnterTree`）

| 文件 | 行号 | 问题 |
|------|------|------|
| `Src/frame/ui/Base/BaseDlg.cs` | 29-39, 253-258 | `_fxSubscribed` + 裸写 `HighVisualEffectsChanged += / -=` |
| `Src/mod/global/Ui/MenuWin.cs` | 25, 31-35, 65-70 | `_fxSubscribed` + 裸写 `+= / -=` |
| `Src/mod/global/Ui/Comp/UiAtmosphereRig.cs` | 36, 41-45, 59-68 | `_fxSubscribed` + 裸写 `+= / -=` + 未封装 `_ExitTree` |
| `Src/mod/run/Ui/RunAdventureCmp.cs` | 40, 53-57, 102-106 | `_fxSubscribed` + 裸写 `+= / -=` |
| `Src/mod/run/Ui/RunMapNodeBtn.cs` | 34, 44-48, 55-59 | `_fxSubscribed` + 裸写 `+= / -=` |
| `Src/mod/run/Ui/Comp/RunPartySlotCmp.cs` | 29, 40-44, 58-62 | `_fxSubscribed` + 裸写 `+= / -=`（且漏 `base.OnExitTree()`） |
| `Src/mod/run/Ui/Comp/RunPartyStripCmp.cs` | 21, 28-32, 41-45 | `_fxSubscribed` + 裸写 `+= / -=`（且漏 `base.OnExitTree()`） |
| `Src/mod/run/Ui/Combat/MarbleBoardCmp.cs` | 179, 194, 198 | `OnReady()` 中裸写 `.Draw +=` |
| `Src/mod/run/Ui/Combat/MarbleCCountListCmp.cs` | 140 | 裸写 `glint.Draw += item.DrawGlint` |
| `Src/mod/run/Ui/Combat/Presentation/AttackVfxPreview.cs` | 65-69, 83, 86, 126, 136, 178, 262 | `_Ready()` 等处裸写 `+=` 且无 `_ExitTree` 解绑 |
| `Src/mod/run/Ui/Combat/MarblePanelCmp.cs` | 205-263 | 在 `OnReady()` 注册 `.Draw +=` 与 `EnergyOrbTriggered` 并在 `OnExitTree()` 清空 |

### 3.2 业务 C# 中 `new Control/Label/...` 拼 UI 树或滥用 `AddTheme*Override`

| 文件 | 行号 | 问题 |
|------|------|------|
| `Src/mod/global/Ui/Comp/StarRatingBar.cs` | 21-34 | `SetStars` 动态 `new TextureRect`（应改预制体 + `UiNodePool<TextureRect>`） |
| `Src/mod/run/Ui/Combat/MarbleCCountListCmp.cs` | 59-142, 182, 207, 255 | `new PanelContainer/HBoxContainer/Panel/TextureRect/Label/Control` + 8+ `AddTheme*Override`（含每帧覆写） |
| `Src/mod/run/Ui/Combat/MarbleBoardCmp.cs` | 167-215 | `new ColorRect` ×2、`new Control` ×3 |
| `Src/mod/run/Ui/Combat/MarblePanelCmp.cs` | 236-260 | `new MarbleQueueStripCmp`、`new Control` |
| `Src/mod/run/Ui/Combat/CombatWin.StageView.cs` | 256 | `new OrbFlightFx()` |
| `Src/mod/run/Ui/Combat/Presentation/AttackVfxPreview.cs` | 35-138, 171-177, 226-233 | ~20 个代码拼装 UI 节点与 `AddTheme*Override` |
| `Src/mod/run/Ui/Combat/CardPileCmp.cs` | 28, 33, 35 | `AddThemeFontSizeOverride`/`AddThemeConstantOverride` + 硬编码子节点名 `"VBox"` |

### 3.3 越权直接访问 `AppRoot.Services`（应统一走 `Facade<T>()`）

| 文件 | 行号 | 问题 |
|------|------|------|
| `Src/mod/global/Ui/CardDetailsDlg.cs` | 70, 104, 145 | 直接访问 `AppRoot.Services.ContentModPipeline.Registry.Store` |
| `Src/mod/global/Ui/CharacterDetailsDlg.cs` | 12, 86, 172, 216, 245 | 直接访问 `AppRoot.Services`（且残留无用 `using KemoCard.Mod.Run;`） |
| `Src/mod/global/Ui/GlossaryDlg.cs` | 62 | 直接访问 `AppRoot.Services.ContentModPipeline.Registry.Store` |
| `Src/mod/run/Ui/RunMainWin.cs` | 198, 201 | 直接访问 `AppRoot.Services`（第 193 行已有 `service?.Store`） |
| `Src/mod/run/Ui/StorySelectDlg.cs` | 58, 73 | 直接访问 `AppRoot.Services.GlobalController` 与 `ContentModPipeline.Registry` |

---

## 4. 低危问题与死代码清理

### 4.1 GAS 与战斗核心
- `Src/mod/combat/statemachine/CombatStateMachine.cs:149-174`：`LaunchMarbleCommand` 早退跳过后置 `FlushOnDamagedHits()` / `CheckEndConditions()` / `RefreshMarbleFocus()` / `EnemyIntents.RefreshAll()`。
- `Src/mod/combat/runtime/TeamDomainManager.cs:158, 180, 211-220`：`TrySetDomain` 把 `turns <= 0` 转为永久领域，且在移除旧领域前检查标签。
- `Src/mod/combat/Condition/BuiltinCombatConditions.cs:531-552`：`TryParseChainTier` 缺少 `default:` 分支，静默忽略未知 JSON 字段。
- `Src/frame/gas/AbilitySystemComponent.cs:195-204`：`ApplyActiveEffect` 叠层刷新时忽略新 `spec.SetByCaller`，且满层时仍调用 `RegisterEffectModifiers` 与 `ActiveEffectRegistered`。

### 4.2 战斗子系统
- `Src/mod/combat/effects/SharedHpSettlement.cs:111-125`：`RunOnLedger` 缺少 `try/finally` 恢复 `Base`/`Current`。
- `Src/mod/combat/effects/CombatSkillValuePreview.cs:310-416`：`CollectPrecedingBuffDeltas` 忽略 `stacks > 1`、`EffectiveMaxStacks` 与 `SetByCaller` 修改器。
- `Src/mod/combat/marble/MarbleBoard.cs:256-267`、`MarbleBoardLayout.cs:143-157`：回退 PRNG 在 `maxExclusive <= minInclusive` 时除零/回绕（且两份重复实现应合并）。
- **死代码/过期分支**：`PresentationEmitter.cs:39-77`（`SnapshotHand`/`EmitDiscardsByDiff`）、`BuffInstance.cs:257-273`（`TryMarkHookFiredThisTurn/Wave`）、`OrbRuntime.cs:200`（冗余未读 `automaticBonus`）、`DamageScaling.cs:387-393`（立即被覆盖的 `SetByCallerDynamicDealtBonus`）、`NormalAttackRuntime.Marble.cs:186-218`（恒为 `null` 的 `deferredHealEvent`）、`NormalAttackRuntime.cs:102-210`（生产无调用且口径漂移的 `NormalAttackRuntime.Execute`）。

### 4.3 框架核心与 Godot 桥接
- `Src/frame/ui/UiManager.cs:200-204, 266-468`、`UIOpenCoordinator.cs:66-88`：除 `OpenAsync`/`OpenChildAsync` 外公开方法缺 `!_inited` 守卫；`Pge`/`Pop` 绕过加载超时看门狗。
- `Src/frame/ui/UIAnimController.cs:127-149`：`play(done)` 同步完成时仍会保存 `_cancel`。
- `Src/frame/util/BoolVal.cs:20-31`：`Destroy()` 未重置 `_value = false`；`Remove` 未判存在性即刷新。
- `Src/frame/mvc/BaseMod.cs:8-27`：构造函数中调用虚方法 `Init()` 且未实现 `IDisposable`。
- `Src/frame/mvc/Generators/KemoCard.Mvc.Generators/EventTableGenerator.cs:55-61, 170-193, 265-278`：引用类型破坏 Roslyn 增量缓存、漏 `unchecked((int)...)`、短 hint 名可能冲突、未校验 `static`/`partial`。
- 其他卫生项：`IUIMeta.cs:1-8` 缺 `namespace`；`UIOpenCoordinator.cs:14` 未使用 `_manager`；`UILoadStateHandler.cs:85-90` 预加载结果立即丢弃；`BaseDlg.cs:17-18` 静态 Shader 未校验有效性/释放；`MainRoot.cs:90` 未断言 `_registry.HasErrors`。

### 4.4 内容管道、条件与脚本
- `Src/frame/content/ContentDefinitionValidator.cs:146-168, 1015-1031, 1152-1190, 1352-1368, 1837-1843`：卡组去重受字典顺序影响、部分参数重复报错、数字解析混用当前区域性。
- `Src/frame/content/ContentModActivationPlanner.cs:16-38`：`SkippedMods` 遍历 `HashSet` 顺序非确定。
- `Src/frame/content/SkillPayloadInspector.cs:245-254`：`TryReadNonEmptyString` 把非字符串 `JsonElement` 转为字符串。
- `Src/frame/scripting/ModScriptInvokers.cs:9-122`、`PuertsContentEffectScriptHost.cs:40`：吞掉 `ModScriptResultParser` 的 `error` 字符串，且含未使用的 `registry` 构造参数。
- `Src/frame/scripting/ModScriptCatalog.cs:22-56`：传入 `null` `modId` 抛 `ArgumentNullException`。
- `Src/frame/content/PortraitResolver.cs:51-86`：忽略 `CharacterPortraitsDto.Default` 回退且调用两次 `NormalizePortraits`。
- `Src/frame/condition/ConditionParser.cs:20-106`：`TryParseNode` 嵌套数组无递归深度上限（深层 JSON 可致栈溢出）。

### 4.5 Run 与战斗 UI
- `Src/mod/run/adventure/RunCardPackRewards.cs:14-17`：`EligibleCards()` 分组漏带 `Role`（与 `Chain()` 不一致）。
- `Src/mod/run/Ui/RunTeamEditDlg.cs:166-169, 273`：战斗中设 `MouseFilter = Ignore` 阻断只读切换槽位与查看卡组。
- `Src/mod/run/Ui/Combat/Presentation/DamageNumberCmp.cs:37-42, 84-85`、`OrbFlightFx.cs:54-56`：离树前调用 `GetTree()` 可 NRE，早退漏 `QueueFree()`，`await` 后缺 `IsInstanceValid(this)`。
- `Src/mod/run/Ui/Combat/CombatWin.StageView.cs:31-41`：`SetCrescendo` 在等级未变化时每次 `SyncFromState()` 都重播缩放动画。
- `Src/mod/run/Ui/Combat/Presentation/AttackVfxPreview.cs:267`（`async void ExportGif`）、`Src/mod/run/Ui/RunDebugDlg.cs:942-969`（`ActionButtons()` 漏返回 `_btnAddSkillProgress`）。

### 4.6 Global 与启动装配
- `Src/mod/global/Ui/CodexDlg.cs:257-273, 296-310`：关窗未调 `HideTips()`；Placeholder 混用原文 Key 与已翻译文本；`OnOpen()` 切页签重复刷新且提前刷新非当前页签。
- `Src/mod/global/Ui/GlossaryDlg.cs:60-70, 172-177`：重开不清空搜索框；`OnDetailMetaClicked` 触发两次 `RebuildRows`。
- `Src/mod/global/Ui/Comp/BaseCardItem.cs:205-215`、`BaseCharacterItem.cs:88-94`：`OnExitTree()` 未重置 `_hoverTipActive = false`。
- `Src/mod/global/Ui/Comp/SettingToggleRow.cs:122`：`PlayVisual` 调 `CreateTween()` 前未检查 `!IsInsideTree()`。
- `Src/mod/global/Ui/Comp/BaseKemoButton.cs:108-115`：`NotificationDraw` 内修改视觉属性并创建 Tween。
- `Src/mod/global/Ui/Comp/CharacterPresenter.cs:49`：`SetProcess(EnableIdleBreath)` 仅在 `_Ready()` 执行，运行时改动无效。
- `Src/mod/global/Ui/CharacterArtLoader.cs:77-111`：`TryLoadSpriteFrames` 优先读 `res://` 而非 Mod 目录（与贴图相反）。
- `Src/mod/global/Ui/BattleCodexText.cs:74, 79, 121, 141`：部分字段插入 BBCode 前未 `Escape(...)`。
- `Src/mod/global/Ui/Toast/ToastService.cs:29`、`ScreenTransitionService.cs:30`：预制体根类型不匹配时未 `Free()` 已实例化节点。
- `Src/mod/ModFactory.cs:138`、`Src/mod/global/Save/GlobalSaveService.cs:120-138`：未传 `logWarning` 回调；`ArchiveCorruptFile` 同秒冲突；`WriteAtomic` 假设目录必存在。
- `Src/mod/global/Events/GlobalSaveChangedEvent.cs:1-13`：未使用的死类。

---

## 5. 性能与代码结构优化建议

### 5.1 热路径 GC 分配与算法复杂度
- **条件每帧重解析 JSON**（`Src/mod/combat/Condition/CombatConditionEvaluator.cs:34-48`、`Src/mod/combat/buffs/CombatTargetSelector.cs:197-207`）：按 `ConditionRefDto` 缓存解析结果（如 `ConditionalWeakTable` 或加载期预解析），避免每次判定 `JsonSerializer.SerializeToElement`。
- **GAS 重复重算与字典克隆**（`Src/frame/gas/AbilitySystemComponent.cs:99-109, 179-185, 285-295`、`Src/frame/gas/AttributeAggregator.cs:42-67, 113-117`）：`ExecuteInstantValues` 批量改完只算一次；`OnTurnEnd`/`RemoveEffectsMatchingTags` 批量移除后统一刷新；`SetByCaller` 改为 `IReadOnlyDictionary<string, float>` 免 `ToDictionary()`；`Recalculate` 改 `for` 循环去 LINQ。
- **伤害易伤解析分配**（`Src/mod/combat/effects/DamagePipeline.cs:205-235`）：单类别重载免数组分配，多类别用位掩码替代 `new HashSet<EDamageCategory>()`。
- **高频 `Enum.GetValues<T>()`**（`OrbRuntime.cs:280`、`BuffInstance.cs:307`、`SkillActionExecutor.cs:1110`）：缓存静态只读数组。
- **60Hz 弹珠物理 `MathF.Sqrt`**（`Src/mod/combat/marble/MarblePhysics.cs:449, 476, 511`、`MarbleBoard.cs:800`）：距离比较改用 `LengthSquared`。
- **多叠层 Buff 逐层重算**（`SkillActionExecutor.cs:525-526`、`BuffRuntime.cs:95-96`、`BuffContainer.cs:245-255`）：为 `BuffRuntime.Apply` 增加批量 `stacks` 参数，避免 `O(stacks × party × enemies)` 级刷新；`EvaluateDormancy` 唤醒分支去掉重复 `RecalculateAll()`。
- **`EventDispatcher` 反射与 $O(K \times M)$ 清理**（`Src/frame/mvc/EventDispatcher.cs:530-564, 640-710`、`EventBinding.cs:156-160`）：`EnsurePayloadTypeContractLocked` 增加 `is EventListener<TPayload>` 零分配快路径；`EventBinding.Off()` 关闭逐条 `PruneDecoratedBindings()`。
- **`SoundManager` LRU 与杂项 LINQ**（`Src/frame/audio/SoundManager.cs:20-21, 271-277`、`BoolVal.cs:39`、`RedDotService.cs:545`）：缓存 `LinkedListNode<string>` 实现 O(1) LRU；将 `.Any()` 替换为简单 `foreach`。
- **内容与脚本加载**：`ModScriptLoader.FileExists`（`ModScriptLoader.cs:30`）改用 `GetManifestResourceInfo` 避免完整读流；`LubanTableConverter.ConvertTable`（`LubanTableConverter.cs:73, 88-91`）避免 `stream.ToArray()` 并缓存 `Id` `FieldInfo`；`ContentModActivationPlanner.TopologicalSort`（`line 80`）用字典替代 `candidates.First(...)`；`KeywordCatalog.Entries`（`KeywordCatalog.cs:21-35`）与 `KeywordTipRequest.cs:8` 缓存快照与空字典。
- **专属卡与词条列表 $O(N^2)$ 扫描**（`Src/mod/global/Ui/CardSummaryBuilder.cs:88-107`、`GlossaryDlg.cs:105-134`）：按 `DefinitionVersion` 建立专属卡→角色索引；词条表用 `Dictionary<string, GlossaryEntry>` 并直接翻译 `row.TitleKey`。

### 5.2 UI 渲染与资源缓存
- **`VirtualList.ReconcileItems`**（`Src/mod/global/Ui/VirtualList.cs:397-425, 441-449`）：先回收出屏项再取新项（避免整页滚动 2× 实例化），保留仍在屏项免重复 `RenderItem`，并补 `IsInstanceValid`。
- **贴图缓存合并**（`Src/mod/global/Ui/CardArtLoader.cs:16-97`、`CharacterArtLoader.cs:38-179`）：合并重复路径解析逻辑并按解析路径缓存贴图，在内容重载与 `AppRoot.Shutdown()` 时失效。
- **无谓 `_Process` 调用**：`BaseCardItem.cs:29, 36-47, 179-197`（`EnableTilt == false` 时 `SetProcess(false)`）；`BaseDlg.cs:57-82`（鼠标静止收敛后跳过 `SetShaderParameter`）。
- **绘制/同步缓冲复用**：`RunMapLinesCmp.cs:35-43, 189-243, 270-288, 370-384`（复用 `List`/`Vector2[]`/`Color[]`）；`CombatWin.cs:708, 1487, 1563-1680`（复用临时容器并拆分轻量高亮更新与全量 `SyncFromState`）。
- **`UiCombatAudioSynth` 懒生成与直混**（`Src/frame/audio/UiCombatAudioSynth.cs:112-167, 285-298`）：按 `cueId` 首次使用时懒合成；`Build*` 返回 `float[]` 避免三次 WAV 编解码。
- **`UIVoRegistry` 共享状态处理器**（`Src/frame/ui/UiManager.cs:103, 513-522`、`UIVoRegistry.cs:11-30`）：构造时物化为数组，避免每新建 `UIVo` 重复分配 7 个无状态处理器。

### 5.3 重复代码收敛与冗余清理
- 统一目标解析：`CombatTargeting.cs`、`CombatTargetResolver.cs` 与 `CombatStateMachine.ResolveFreePlayedCardTargets`。
- 统一修改器叠层缩放与元素掩码展开：`AbilitySystemComponent.RegisterEffectModifiers` 与 `BuffInstance.RegisterModifiers`。
- 统一 `NodeName` 格式化：`RunAdventureCmp.cs:397-409` 与 `RunNodeDlg.cs:160-172`。
- 移除 `TryPeekSaveSummary`（`RunRuntime.cs:62-77`）中冗余的 `HasSave` 二次全量 JSON 反序列化。
- `OrbRuntime.ApplyOrbDamage`（`OrbRuntime.cs:300-303`）复用 `DamagePipeline.ResolveTakenScale(..., EDamageCategory.Orb)`。
- `BaseCardItem.ShowHoverTipNow`（`BaseCardItem.cs:734-755`）复用单次 `CardDescBuilder.Build(...)` 结果。

---

## 6. 分批修复路线建议

建议按风险与依赖顺序分三批治理，每批补齐对应单测/回归测试后再合并：

1. **第一批（玩法正确性与稳定性高危）**
   - GAS 与战斗核心：`HasImmunityTo`、叠层公式、满层续期、`TeamCardPiles.Draw`、`ECardType.Physics`、`FlushOnDamagedHits`、`ExecuteEnemyPhase` 顺序。
   - 战斗子系统：`DamagePipeline` 顺序与护盾/免死、`AllAllies` $N^2$、`FireTurnEnd` 死敌、`triggerInterval`、`DeferFirstTurnEnd`、`FireLaser` 生成、蓝钉合并、`_pegHooks` 快照、`SettleCSkill` 与 `OrbRuntime.Grant`。
   - 表现与存档高危：`CombatWin` / `CharacterPresenter` 可取消 Tween 与代次守卫、`CodexDlg` 快捷筛选、`ToastItem.PlayRecycle`、`RunCharacterDeckDlg` 存盘、`RunConsumableDlg` `base.OnExitTree()`、教程单人队、`GlobalSaveDto` & `RunSaveService`。
2. **第二批（UI 框架、内容管道与脚本宿主）**
   - `UIManager` 置顶/`OpenChildAsync`/退出释放/重入刷新、`EventListener` `Once` 泄漏、`VirtualList` 探针泄漏。
   - Mod 依赖级联与加载失败隔离、`ContentSynchronousCycleValidator`、`ModScriptResultParser` / `ScriptContextFacade` / `ModScriptLoader` / `ModScriptRuntime` 契约与生命周期修复。
3. **第三批（规范统一、中低危收口与性能优化）**
   - 清空 §3 所列 `BindingScope`、`new Control`、`AppRoot.Services` 违背项。
   - 清理 §4 死代码，按需推进 §5 中的热路径 GC 与贴图/列表缓存优化。
