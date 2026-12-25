# 框架代码全面审查（2026-12-24）

> **范围**：`Src/frame/**`（排除 `LubanGenerated/` 与 `LubanRuntime/ByteBuf.cs` 生成/运行时代码）、`Src/fixed/**`、`Src/MainRoot.cs`。
> **方法**：静态边界扫描 + 逐模块通读代码 + 运行单元测试套件建立基线；仅记录有明确代码依据与触发机制的问题，不收录纯风格偏好。
> **结论**：依赖方向干净（`Src/frame/` 无反向引用 `KemoCard.Mod.*`，无 `async void`），测试基线通过（`kemo_card.Ui.Tests` **1659/1659**）；但在**正确性/生命周期、资源与内存泄漏、边界安全与可维护性、热路径性能**四个维度识别出多批可改进项，建议按文末三批路线图推进。

---

## 0. 概览与基线

| 维度 | 现状 |
|---|---|
| 反向依赖检查 | `Src/frame/` 内搜索 `KemoCard.Mod` / `Src/mod` / `res://Src/mod`：**0 处** |
| `async void` 检查 | `Src/frame/`、`Src/fixed/` 内：**0 处** |
| `TODO/FIXME/HACK/XXX` | 无实质遗留（仅命中 `CultureInfo.InvariantCulture` 相关子串误匹配） |
| 单元测试基线 | `dotnet test Tests/kemo_card.Ui.Tests/kemo_card.Ui.Tests.csproj`：**Passed 1659, Failed 0, Skipped 0**（1m 32s） |
| 覆盖子模块 | `scripting` / `gas` / `ui` / `mvc`（含源生成器）/ `notification` / `stateMachine` / `util` / `content` / `condition` / `audio` / `display` / `locale` / `logging` / `fixed/godot` / `MainRoot.cs` |

### 问题分布总览（按优先级）

| 子模块 | Critical | High | Medium | Low / 架构与性能 |
|---|---|---|---|---|
| §1 脚本宿主（`Src/frame/scripting/`） | 2 | 3 | 3 | 1 组 |
| §2 GAS 系统（`Src/frame/gas/`） | 2 | 3 | 2 组 | 业务渗透 |
| §3 UI 框架（`Src/frame/ui/`） | 2 | 5 | 14 | 死代码 / ISP / 热路径 |
| §4 MVC 事件与源生成器（`Src/frame/mvc/`） | 4 | 5 | 2 | 职责拆分 |
| §5 红点 / 状态机 / 工具类 | 1 | 4 | 3 | 死代码 / 分配 |
| §6 内容管道与条件系统 | 4 | 4 | 5 | 15 类重复 / 死文件 / 分配 |
| §7 音频 / 显示 / 本地化 / 日志 / Fixed / 启动 | 1 | 2 | 6 | 静态注册表 / 易失性 |

---

## 1. 脚本宿主（`Src/frame/scripting/`）

### 1.1 `[Critical]` `ModScriptResultParser` 静默丢弃 JS 对象 `params` 与 `weights`
- **位置**：`Src/frame/scripting/ModScriptResultParser.cs`（`TryParseProposedEffects`、`TryParseEnemyAiResult`、`ConvertToDictionary`）
- **机制**：`ConvertToDictionary(object value)` 仅识别 `IDictionary<string, object>`，其余一律返回空字典。在 PuerTS 3.0.2 中，经 `scriptObject.Get<object>(...)` 取出的普通 JS 对象（如 `params: { amount: 3 }`、`weights: { skill_a: 2 }`）表现为 `Puerts.ScriptObject`，而非 `IDictionary<string, object>`：
  1. `TryParseProposedEffects` 会将所有 `params` 静默清空为 `{}`（现有测试 `ModScriptRuntimeTests.TryExecute_returns_proposed_effects` 仅断言了 `kind`，漏检了 `params` 为空）；
  2. `TryParseEnemyAiResult` 在脚本返回 `{ weights: { ... } }` 时总是得到空 `numericWeights` 并返回 `false`。
- **改进建议**：在 `ModScriptRuntime.Invoke` 持有 `_gate` 锁期间，通过 JS 辅助函数（如 `Object.entries` / `JSON.stringify`）将 `ScriptObject` 递归物化为托管 CLR 类型，不再将活的 V8 对象句柄泄漏到锁外。

### 1.2 `[Critical]` `ModScriptResultParser` 拒绝 JS 数组，且 `TryGetIndexedObjects` 破坏空数组与越界读取
- **位置**：`Src/frame/scripting/ModScriptResultParser.cs`（`TryParseStoryOptions`、`TryParseEventResult`、`ReadStringList`、`TryGetIndexedObjects`）
- **机制**：
  1. `TryParseStoryOptions`（`optionsValue is not IList`）、`TryParseEventResult`（`optionsValue is IList`）与 `ReadStringList`（`value is not IList`）均假设 JS 数组会封送为 `System.Collections.IList`，但 PuerTS 中实际返回 `Puerts.ScriptObject`，导致真实 JS 数组返回值解析失败（仅 `TryGetEffectsEnumerable` 单独做了 `ScriptObject` 兼容）；
  2. `TryGetIndexedObjects` 返回 `items.Count > 0`，将合法空数组 `[]`（如无操作脚本返回的 `proposedEffects: []`）误判为失败；
  3. `TryGetIndexedObjects` 的 `catch` 回退循环对 `0..31` 调 `arrayObject.Get<object>(i.ToString())`，JS 越界返回 `null`（`undefined`）而非抛异常，会塞入 32 个 `null` 元素导致下游失败。
- **改进建议**：统一所有解析器的数组提取逻辑；`length == 0` 应返回 `true`；移除 0..31 猜测循环（改为 `Array.isArray` 判断或锁内一次性物化）。

### 1.3 `[High]` `ScriptContextFacade` 方法命名与内置脚本不一致
- **位置**：`Src/frame/scripting/ScriptContextFacade.cs`（`NextInt` / `Contains` / `Log`）vs `Config/mods/base-game/scripts/effects/script_demo.js`（第 6 行）
- **机制**：PuerTS 按 C# 原始 PascalCase 名称绑定实例方法（`NextInt`、`Contains`、`Log`），但随仓提交的 `script_demo.js`（及 `script_demo.mts`）调用的是 `ctx.nextInt(4, 8)`（camelCase），运行时会抛 `TypeError: ctx.nextInt is not a function`。此外，`ScriptCallContext.Layer` 与 `ScriptCallContext.CallerId` 未在 `ScriptContextFacade` 上暴露。
- **改进建议**：统一约定命名（在 JS 侧包装出 camelCase 门面对象，或同步 TS 声明与调用脚本），并确认是否需要暴露 `Layer` / `CallerId`。

### 1.4 `[High]` `ModScriptRuntime` V8 生命周期、线程亲和性与句柄泄漏
- **位置**：`Src/frame/scripting/ModScriptRuntime.cs`（`Recreate`、`Dispose`、`Invoke`）、`Src/mod/AppRoot.cs`（`OnAssemblyUnloading`）
- **机制**：
  1. **缺少线程亲和校验**：`TryLoadModule` 与 `Invoke` 均调用了 `EnsureOwnerThread()`，但 `Recreate()` 与 `Dispose()` 缺失。非创建线程调用 `Recreate()` 会在错误线程销毁旧 isolate 并创建新 isolate，同时 `_ownerThreadId` 仍钉在原线程；`AppRoot.OnAssemblyUnloading` 也会在 ALC 卸载线程调用 `Shutdown() -> ScriptRuntime.Dispose()`。
  2. **`Recreate()` 异常后残留已释放 `_env`**：`_env?.Dispose(); _env = new ScriptEnv(new BackendV8(_loader));` 未先将 `_env = null;`。若构造抛异常，`_env` 指向已释放实例，绕过 `EnsureEnv()` 的 `is null` 检查。
  3. **缺失导出缓存 `null`**：`module.Get<Func<ScriptContextFacade, object>>(entry)` 在导出不存在或不是函数时返回 `null`，却仍写入 `_entryCache[cacheKey]`，导致后续每次调用抛 `NullReferenceException`。
  4. **锁外使用 `ScriptObject` 且从未调用 `_env.Tick()`**：`Invoke` 返回的 `RawReturn` 在释放 `_gate` 后仍由 `ModScriptResultParser` 解引用（存在与 `Recreate`/`Dispose` 并发的 use-after-dispose 风险）；整个运行时从不调用 `_env.Tick()`，导致 PuerTS 释放队列与 JS 定时器无法泵送。
  5. 构造期冗余初始化 V8 环境：构造函数直接调用 `Recreate()`，若随后很快触发 `ContentModPipeline.Rebuild()` 会重复创建/销毁一次 `ScriptEnv`。
- **改进建议**：`Recreate()` 先置 `_env = null` 再构造；导出为 `null` 时拒绝缓存并记录明确错误；为 `Recreate()` 补充 `EnsureOwnerThread()` 并安全处理卸载线程释放；在锁内物化返回值；补充并定期调用 `Tick()`。

### 1.5 `[High]` `TryParseProposedEffects` 与 `SkillActionExecutor` 契约不匹配
- **位置**：`Src/frame/scripting/ModScriptResultParser.cs`（`TryParseProposedEffects`）vs `Src/mod/combat/effects/SkillActionExecutor.cs`（`ExecuteProposedEffects`）
- **机制**：消费端 `SkillActionExecutor.ExecuteProposedEffects` 支持 `"effectId"`、`"actionId"`、`"scriptPath"`、`"scriptEntry"` 字段，但 `TryParseProposedEffects` 拒绝任何缺少 `"kind"` 的项，且只拷贝 `"kind"` 与 `"params"`，导致上述字段无法从 JS 脚本传递。
- **改进建议**：对齐解析器与执行器的提案结构契约，补充覆盖 `params` 与扩展字段的单元测试。

### 1.6 `[Medium]` AI 权重转换异常、RNG 种子固定与嵌入资源劫持
- **`ModScriptResultParser.TryParseEnemyAiResult`**：`Convert.ToInt32(pair.Value)` 无异常保护且受当前区域性影响；非数字字符串、`NaN` 或溢出值会从 `Try*` 方法直接抛出异常。应改用 `CultureInfo.InvariantCulture` 防御性解析并返回 `false` + `error`。
- **`PuertsContentEffectScriptHost.TryExecute` + `ScriptContextFacade`**：`StreamKey = $"effect:{modId}:{scriptPath}:{entry}"` 不含回合/步数/调用序号，而 `ScriptContextFacade` 每次 `Invoke` 都 `new HostRng(call.RunSeed, call.StreamKey)`，导致同一局内重复触发同一效果脚本会产出完全相同的随机序列。应纳入调用计数或回合上下文作为区分因子。
- **`ModScriptLoader`（`FileExists` / `ReadFile` / `TryGetEmbedded`）**：
  1. `FileExists` 调用 `TryGetEmbedded(filepath, out _)` 读取整个嵌入资源字符串后丢弃，`ReadFile` 再读一遍；
  2. `TryGetEmbedded` 仅按 `Path.GetFileName(filepath)` 匹配，若 Mod 脚本引用了不存在但与 Puerts 内置文件名（如 `init.mjs`、`events.mjs`、`log.mjs`、`module.mjs`、`timer.mjs`、`polyfill.mjs`）同名的相对路径，会静默加载 Puerts 内部模块而非报错。应改用 `GetManifestResourceInfo` 判存在，并限制嵌入兜底仅适用于 Puerts 内部前缀路径。

### 1.7 `[Low]` 静默吞错、未使用字段与文化/枚举校验缺失
- `ModScriptInvokers.cs` 四个 Invoker 及 `PuertsContentEffectScriptHost.cs` 丢弃了解析错误 `out _`（未打日志）；四个 Invoker 构造参数 `GameDefinitionRegistry registry` 与 `ModScriptRuntime._catalog`/`_registry` 字段均为赋值未读。
- `ScriptContextFacade.Contains` 使用 `Enum.TryParse<EContentCategory>` 但未校验 `Enum.IsDefined`，可接受任意数字字符串如 `"999"`。
- `PuertsContentEffectScriptHost.ExtractInt` 使用受区域性影响的 `int.TryParse(text, out var parsed)`，且未处理 `float`/`decimal`。

---

## 2. GAS 属性与效果系统（`Src/frame/gas/`）

### 2.1 `[Critical]` `GameplayTagContainer.HasImmunityTo` 逻辑反转且层级匹配方向错误
- **位置**：`Src/frame/gas/GameplayTagContainer.cs`（`HasImmunityTo`）、`Src/frame/gas/AbilitySystemComponent.cs`（`CanApplyGameplayEffect`）
- **机制**：
  ```csharp
  if (HasTag(categoryTag))
      return true;
  return HasTag($"immunity.{categoryTag}");
  ```
  1. 业务上 `ImmunityTags` 填的是裸分类名（如 `"debuff"`），`GrantedTags` 填的是子标签（如 `"debuff.weak"`）。只要目标身上存在任意 `debuff.weak`，`HasTag("debuff")` 就因前缀匹配返回 `true`，导致目标**瞬间免疫所有其他 debuff 且无法叠层/重挂**；
  2. 若目标持有父级免疫 `"immunity.debuff"`，而效果声明 `ImmunityTags = ["debuff.poison"]`，`HasTag("immunity.debuff.poison")` 调 `GameplayTag.Matches("immunity.debuff", "immunity.debuff.poison")` 会返回 `false`——免疫判定需要的是“已持有标签为查询标签或其祖先”，方向与普通标签查询相反。
- **改进建议**：统一规范化为 `immunity.<category>`（已有 `immunity.` 前缀则保持），并按反向/祖先匹配检查（`GameplayTag.Matches(immunityQuery, ownedTag)`）。

### 2.2 `[Critical]` `RegisterEffectModifiers` 对非 `Add` 修饰符线性乘以层数
- **位置**：`Src/frame/gas/AbilitySystemComponent.cs`（`RegisterEffectModifiers`）
- **机制**：`var magnitude = EvaluateMagnitude(effect.Spec, modifierDef.Magnitude) * effect.Stacks;` 无条件将所有操作类型乘以 `Stacks`。对 `Multiply` 修饰符而言，2 层 `0.5x` 减益会变为 `0.5 * 2 = 1.0x`（失效），3 层变为 `1.5x`（反向增益）；`Divide` 与 `Override` 同样严重失真。
- **改进建议**：按 `Operation` 区分叠层规则：`Add => mag * stacks`、`Multiply`/`Divide => MathF.Pow(mag, stacks)`、`Override => mag`（或每层发一条独立修饰符）。

### 2.3 `[High]` `DamageExecution` 回退路径直写 `CurrentValue` 且未过滤 `NaN`
- **位置**：`Src/frame/gas/Executions/DamageExecution.cs`（`Execute`）、`Src/frame/gas/AttributeContributionMapper.cs`（`AddContribution`）
- **机制**：
  1. 当 `spec.DamageReceiver is null` 时，直接调用 `targetAsc.Attributes.SetCurrentValue(AttributeIds.Health, MathF.Max(0f, currentHealth - damage))`，未同步修改 `BaseValue`（或 `_consumed`）。后续任意一次 `Recalculate` / `RecalculateAll`（如回合结束、移除任一效果）都会将扣掉的生命冲回 `BaseValue`；
  2. .NET 中 `MathF.Max(0f, float.NaN)` 与 `Math.Clamp(float.NaN, 0f, 1f)` 仍返回 `NaN`。一旦任一输入为 `NaN`，`damage <= 0f` 为 `false`，`NaN` 会直接写入 `Health` 或传给 `DamageReceiver`。`AttributeContributionMapper.AddContribution` 的 `Math.Abs(value) <= float.Epsilon` 同样放行 `NaN`/`Infinity`。
- **改进建议**：回退路径经 `targetAsc.SetBaseValue`（或 `Aggregator.ConsumeCurrentValue`）扣血；在进入计算前以 `!float.IsFinite(...)` 将非有限浮点归零。

### 2.4 `[High]` `AttributeAggregator` 忽略跨操作 `Order`、`_consumed` 永久钳制负值、刷新序号失真
- **位置**：`Src/frame/gas/AttributeAggregator.cs`（`Recalculate`、`PublishCurrentValue`、`SetModifiersForHandle`、`RemoveModifiersForHandle`）
- **机制**：
  1. 修饰符按 `Order` 排序后，`Recalculate` 仍直接用 `Any(Override)` 丢弃全部 `Add`/`Multiply`/`Divide`（无论其 `Order` 是否高于 `Override`），其余操作固定按 `(base + ΣAdd) * ΠMultiply / ΠDivide` 计算，`Order` 仅在同操作内有效；
  2. `_consumed` 的键一旦写入便永不移除（即使值归零）。此后每次 `PublishCurrentValue` 都会执行 `capacity = MathF.Max(0f, aggregated)`，永久抹平允许负值（`AllowNegative = true`）的属性；
  3. 刷新已有 handle 时保留 `existing.Sequence` 而非推进 `++_nextHandleSequence`，导致同 `Order` 的 `Override` 刷新后无法覆盖较新的 handle（与注释“保证确定性后发覆盖”矛盾）；
  4. `RemoveModifiersForHandle` 完成后在 `_modifiersByHandle` 与 `_modifiers` 中保留空集合条目，令 `RecalculateAll()` 持续空转过期属性。
- **改进建议**：明确并统一 `Order` 语义（要么按 `Order` 顺序求值，要么修订文档说明分桶语义）；`consumed <= 0f` 时移除 `_consumed[attributeId]` 并提供重置入口；刷新 handle 时按意图更新序号；清理空字典/空列表键。

### 2.5 `[High]` `ActiveGameplayEffect.AddStack` 满层跳过持续回合刷新
- **位置**：`Src/frame/gas/ActiveGameplayEffect.cs`（`AddStack`）
- **机制**：`if (Stacks >= maxStacks) return false;` 提前返回，未调用 `RefreshDurationIfNeeded()`。当可叠层/唯一效果（包括 `MaxStacks == 1` 的 `AggregateByTarget` / `AggregateBySource`）已达满层时，再次施加无法刷新 `RemainingTurns`。
- **改进建议**：满层时仍调用 `RefreshDurationIfNeeded()`（或由 `GameplayEffectDefDto` 配置刷新策略），返回值继续表示层数是否变化。

### 2.6 `[Medium]` 冗余重算、热路径分配与业务渗透
- **冗余重算与双发事件**：
  - `AbilitySystemComponent.ExecuteInstantValues` 内 `ApplyInstantModifier` 已调 `SetBaseValue` 触发一次 `Recalculate`，循环后又对 `changedAttributes` 再调一次 `Recalculate`，导致事件双发；
  - `OnTurnEnd` 与 `RemoveEffectsMatchingTags` 循环内调用 `RemoveActiveEffect`（每次已执行 `RefreshGrantedTags` + `RecalculateAll`），循环外又各调用一遍；
  - `ApplyActiveEffect` 在 `_activeEffects.Add(active)` 之前调用 `UpdateSuspensionState(active)`，既多触发一次刷新，又可能错误休眠依赖自身 `GrantedTags` 满足 `OngoingRequiredTags` 的效果。
- **热路径 GC 分配**：
  - `EvaluateMagnitude` 每次对 `spec.SetByCaller` 调用 `.ToDictionary(...)` 复制字典（可将 `MagnitudeEvaluationContext.SetByCaller` 改为 `IReadOnlyDictionary<string, float>`）；
  - `AttributeAggregator.Recalculate` 单次计算跑 4~5 条 LINQ 查询，应改为单次 `for` 循环；
  - `GameplayTagContainer.EnumerateAllTags()` 每次 `HasTag` 分配迭代器；`GameplayTag.Matches` 每次拼接 `queryTag + "."`（可改为长度 + 字符 `'.'` + `StartsWith`）；
  - `AttributeSet.InitAttribute` 直接替换 `_values[attributeId]`，既不触发 `AttributeChanged` 也不重算已有修饰符。
- **业务概念渗透**：`AttributeIds.cs`（弹珠/球色/激光/红钉/CP/SCP）、`AbilitySystemComponent.ResolveModifierAttributeIds`（`OrbDamageScale` 与 `EElement` 位掩码）、`AttributeContributionMapper.cs` 及 `DamageExecution.cs`（专属伤害通道键）硬编码了大量具体玩法。建议后续通过注入修饰符解析器、执行计算与业务属性常量下沉到 `Src/mod/combat/gas/`。

---

## 3. UI 框架（`Src/frame/ui/`）

### 3.1 `[Critical / 真实泄漏]` `BaseDlg` 裸订阅静态事件且在可覆写 `OnExitTree()` 清理，已被 `RunConsumableDlg` 触发
- **位置**：`Src/frame/ui/Base/BaseDlg.cs`（`_fxSubscribed`、`_EnterTree`、`OnExitTree`）+ `Src/mod/run/Ui/Items/RunConsumableDlg.cs`（`OnExitTree`）
- **机制**：`BaseDlg` 手写 `PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged` 并依赖子类调用 `base.OnExitTree()` 解除订阅与 kill `_openAnimTween`。实测 `RunConsumableDlg.OnExitTree()` 覆写了该方法但**未调用 `base.OnExitTree()`**，导致每个关闭销毁的消耗品弹窗都永久驻留在静态事件中无法 GC，`_openAnimTween` 未终止，切换高画质选项还会回调到已销毁弹窗的材质引用上。
- **改进建议**：改用 `Binder.Bind(...)` 登记订阅（或将清理迁入 `BaseUI` 在 `finally` 中保证执行的 `OnExitTreeComplete()`），同时补上 `RunConsumableDlg` 的 `base.OnExitTree()`。

### 3.2 `[Critical]` 关闭动画期间重复 `Close()` 破坏 `IsCurrentClose()`，界面卡死 5 秒
- **位置**：`Src/frame/ui/UiManager.cs`（`Close`）、`Src/frame/ui/UILoadContext.cs`（`Cancel`）、`Src/frame/ui/States/UICloseStateHandler.cs`（`IsCurrentClose`）
- **机制**：`UIManager.Close` 在判断 `if (!vo.IsClose)` **之前**无条件调用 `vo.Load.Cancel()`，将 `PreLoadFlag` 自增。若在异步关闭动画完成前再次调用 `Close(id)`（例如双击关闭或 `CloseByOwner`），动画结束回调里的 `requestFlag == vo.Load.PreLoadFlag` 判定为 `false` 而被吞掉，界面滞留在 `EUIState.Close` 直到 5 秒后被 `ForceCloseTimeout` 强行回收。
- **改进建议**：当 `vo.IsClose` 已为 `true` 时跳过 `vo.Load.Cancel()` / `CompleteOpen` / 状态转移（仅保留必要的调度队列清理）。

### 3.3 `[High]` 默认值 `EAnimType.SkipReOpen` 导致缓存界面重开跳过入场动效与音效
- **位置**：`Src/frame/ui/Def/DefaultUIOpenOpt.cs`、`Src/frame/ui/Def/OpenTransitionData.cs`、`Src/frame/ui/States/UILoadStateHandler.cs`、`Src/frame/ui/UIAnimController.cs`
- **机制**：`DefaultUIOpenOpt.Value` 设为 `AnimType = EAnimType.SkipReOpen` 且 `CacheTime = 30000`。从 `Cache` 或 `Close` 重开时，`UILoadStateHandler` 均传入 `IsReopen = true`（`Reopen` / `CloseOpen`），而 `UIAnimController.StartOpenAnim` 据此跳过打开动画——结果每个缓存界面（含所有 `BaseDlg`）的滑入动效与 `SoundCues.DialogOpen` 音效全生命周期只播一次。且 `OpenTransitionData.IsCloseOpen` 在生产代码中从未被读取。
- **改进建议**：将“已实例化（跳过 `Create`）”与“界面本就处于 `Open`（供 `SkipReOpen` 跳过重复动画）”拆为两个独立标志。

### 3.4 `[High]` 重开被压在下层的已打开界面仍不可见，且 `MountMask` 排序不全
- **位置**：`Src/frame/ui/UIRuntimeData.cs`（`AddToNode`、`MountMask`）、`Src/frame/ui/States/UIOpenStateHandler.cs`、`Src/frame/ui/UILayerManager.cs`
- **机制**：`WinA` 被 `WinB` 压在下方时，`WinA` 仍在 `EUIState.Open` 且挂载在同层。再次 `OpenAsync("WinA")` 时，`AddToNode()` 见 `GetParent() == layer` 直接返回，既未把 `WinA` 移到 `UILayer._uiSort` 和场景树顶部，也未将 `NavStack` 中的 `WinA` 提顶，导致 `WinA` 依然不可见且 `IsUITop("WinA") == false`。另 `MountMask` 仅处理 `mask.GetIndex() > uiIndex`，未处理 `mask.GetIndex() < uiIndex - 1`（中间夹着其他节点时会把兄弟节点压在遮罩下方）。
- **改进建议**：新增 `UILayer.BringToTop(string id)`（更新 `_uiSort` + `MoveChild`）并在 `AddToNode()` 中调用；`UIOpenStateHandler` 提顶 `NavStack`；修正 `MountMask` 双向位置对齐。

### 3.5 `[High]` `UIManager.UpdateLayers()` 丢弃重入刷新
- **位置**：`Src/frame/ui/UiManager.cs`（`UpdateLayers`）、`Src/frame/ui/UILayerManager.cs`（`UpdateLayers`）
- **机制**：`UILayerManager` 专门维护了 `_visibilityVersion` 处理重入，但 `UIManager.UpdateLayers()` 直接 `if (_updatingLayers) return;` 丢弃重入调用。若 `OnLayerVisibleUpdate()` 回调内打开/关闭了窗口，后续层级可见性会停留在过期状态。
- **改进建议**：改为 `_layersDirty` 脏标记循环重算（附加迭代上限防死循环）。

### 3.6 `[High]` 排队中的 `Cache`/`Close` 界面会被 `VoRegistry.Tick()` 误销毁
- **位置**：`Src/frame/ui/UiManager.cs`（`OpenAsync`）、`Src/frame/ui/UIOpenCoordinator.cs`、`Src/frame/ui/UIVoRegistry.cs`（`Tick`、`DestroyExpiredCache`、`ForceCloseTimeout`）
- **机制**：`OpenAsync("A")` 命中缓存但前序 `voB` 正在加载时，直接重写 `voA.OpenOpt`/`Payload`/`OpenTaskSource` 并入队，却未清除 `DestroyTime` 或切换状态。等待期间若缓存到期，`Tick()` 会把排队中的 `voA` 销毁，令 `OpenAsync("A")` 返回 `null`。
- **改进建议**：在 `DestroyExpiredCache` / `ForceCloseTimeout` 中跳过有待处理请求（在队列中或 `OpenTaskSource != null`）的 `UIVo`，或入队时置 `DestroyTime = -1`；延迟到出队真正启动打开时再覆盖 `OpenOpt`/`Payload`。

### 3.7 `[High]` `SceneTree.Paused == true` 下弹窗入场 Tween 冻结
- **位置**：`Src/frame/ui/Base/BaseDlg.cs`（`OnOpenAnim`）、`Src/frame/ui/UiJuice.cs`（`PlaySheetEnter`）
- **机制**：`UIManager._Ready()` 专门设置了 `ProcessMode = ProcessModeEnum.Always` 以支持暂停菜单与存档确认框，但 `BaseDlg.OnOpenAnim` 与 `UiJuice.PlaySheetEnter` 创建 `Tween` 时未设置 `.SetPauseMode(Tween.TweenPauseMode.Process)`。在暂停状态下打开默认 `Inherit` 模式的弹窗时，动画冻结、`done()` 永不回调。
- **改进建议**：为框架层 UI 打开/关闭 Tween 显式设置 `Tween.TweenPauseMode.Process`。

### 3.8 `[Medium]` 其余正确性、生命周期与泄漏问题
- **`Pge`/`Pop` 绕过加载超时看门狗**：`OpenAsync` 对 `Pge`/`Pop` 直接转 `EUIState.Load`，不经过 `OpenCoordinator._currOpening`，若 `OnPreLoad` 未回调将永久挂起；且 `CheckLoadTimeout()` 超时销毁未记录 `AppLog.Error`。
- **批量关闭遗漏加载/排队界面**：`CloseAllPop` / `CloseAllByType` / `CloseAllExclude` 调用的 `SnapshotOpenVos()` 仅过滤 `vo.IsOpen`，漏掉了 `Wait`/`Load`/`PreLoad` 状态的界面（可对比 `CloseByOwner` 的做法）。
- **`OnFail` 回调多处丢失**：加载中 `Close()`、新 `OpenAsync()` 覆盖旧请求、`OpenChildAsync()` 未初始化或成环早退时，均未触发原请求的 `OnFail`。
- **`OpenChildAsync` 污染父配置与载荷**：`DefaultUIOpenOpt.Value` 每个标量字段都非空，作为 `MergeFrom` 源会覆盖 `ParentOpenOpt` 与父界面 `BaseOpenOpt`；且 `payload ?? new object()` 会把合法 `null` 载荷变成无效 `object`。
- **`UICloseDoneStateHandler` 重入与重复刷新**：调用 `vo.Runtime.RemoveFromNode()` 触发 `_ExitTree` 后未复查 `CurrentState == EUIState.CloseDone`；`Destroy` 分支重复调用 `UpdateLayers()`；`Send(UIEvent.Close, ...)` 未包在 `InvokeCallback` 内。
- **`UIOpenOpt.MergeFrom`/`Clone` 浅拷贝**：`Mask`、`Pop`、`Pop.Pos` 按引用复制，运行时修改会污染注册表/层级默认配置。
- **`UILoadContext.LoadToken` 未 `Dispose`**：`UIDestroyStateHandler` 仅调 `Cancel()`，未释放最终的 `CancellationTokenSource`；`UILoadContext` 未实现 `IDisposable`。
- **`UIManager._ExitTree()` 清理不足**：未销毁 `VoRegistry` 中的缓存节点、未 `OffAll()`、未清 `NavStack`、未复位 `_inited = false`；`Init()` 在全 `null` 父容器时会创建两个孤儿 `Control`，且 `_inited = true` 写在了校验完成之前。
- **`UiNodePool<T>` 语义缺陷**：`Configure()` 重配容器或模板时不清理旧 `_items`；`Acquire()` 只增不减 `ActiveCount` 且无 `Release`；公开的 `EnsureCount()` 新建项默认 `Visible = true`。
- **`FitScaleBox` 缩放假设与动态子节点**：`BindContent()` 未清零 `PivotOffset`/`PivotOffsetRatio`（居中轴心子节点会偏移），且未监听 `NotificationChildOrderChanged`。
- **`UIRuntimeRegistry.Validate()` 漏置 `HasErrors`**：父路由缺失或成环只打错误日志未置 `HasErrors = true`；跨 owner ID 冲突在报错后仍覆盖 `_map[entry.Id]`；`HasErrors` 在 `UnregisterOwner` 后从不重算。
- **`UIAnimController.ClearAnim`/`ClearMaskAnim` 残留 `AnimState`**：取消动画后未将 `AnimState` 复位为 `EUIAnimState.None`。
- **缺失 `!_inited` 与 `GodotObject.IsInstanceValid` 守卫**：分布在 `UiManager`（`Close`/`GetWin`/`IsUITop`/`ResolveLayer`）、`UIRuntimeData.AddToNode`、`UILayer.AddUI/RemoveUI`（`AddUI` 覆盖键未先移除旧节点）、`UILoadStateHandler`（缓存命中未校验 `Mask`）、`UIOpenStateHandler`、`UICloseStateHandler`、`UICloseDoneStateHandler`、`UiNodePool`、`BaseDlg`。
- **资源缓存与异常隔离**：`BaseDlg` 静态 `_cachedScrimShader`/`_cachedSurfaceShader` 长期持有 Godot `RefCounted` 无清理钩子且未查 `IsInstanceValid`；`UILoadStateHandler` 加载的 `PreLoadResList` 资源（`scenes[2..]`）未持有即丢弃，且受限于 `PackedScene`；`PresentationSettings.HighVisualEffectsChanged` 直接 `Invoke()` 缺乏逐订阅者异常隔离。

### 3.9 `[架构 / 死代码 / 性能]`
- **命名空间污染与死代码**：
  - `Src/frame/ui/Def/IUIMeta.cs` 缺少 `namespace KemoCard.Frame.UI.Def;` 声明，污染全局命名空间；
  - `BaseUI.UIDir` / `BaseOpenOpt` / `OpenOpt` 从未被 `UIManager`/`UIRuntimeRegistry` 读取，却强迫每个子类实现 `abstract string UIDir`；
  - 零引用死文件/字段：`Def/UIStateTags.cs`、`Def/IUIPayloadHandle.cs`、`OpenTransitionData.IsCloseOpen`、`UIOpenCoordinator._manager`；另有 `UIPopOpt`、`BasePop`、`BasePge`、`OpenChildAsync`、`UIMaskOpt.{Alpha,ClickClose,...}` 等框架面无生产调用点，建议按规划裁剪或补实现。
- **ISP 违背与重复逻辑**：`IUILifecycleInvoker` 混杂 10 个 Window 方法与 8 个 Mask 方法；`BaseWin.Facade<T>()` 与 `BaseMask.Facade<T>()` 复制了完全相同的 28 行解析代码；`BaseCmp._EnterTree()` 非 `sealed` 且调用 `InitEvent()` 早于 `OnReady()`（与 `BaseWin` 相反）；`IUIManager.OpenAsync<TPayload>` 可空性与实现类不一致；`AlertDlg` 等调用 `SetProcess` 会静默关闭 `BaseDlg` 的鼠标微光。
- **热点性能与分配**：
  - `BindingScopeEvents.RebindDescendantDecoratedEvents` 在首次打开与缓存重开时重复解绑/重绑刚刚在 `BaseCmp._EnterTree` 绑好的组件，且逐节点调用 `GetChildren()` 分配 `Array<Node>`，且未在子 `BaseWin`/`BaseMask` 边界停止递归；
  - `BaseUI._ExitTree()` / `BaseMask._ExitTree()` 即使从未订阅全局事件，也会调用 `GlobalEvents.Bus.OffCaller(this)` 触发全表 `_decoratedBindings` 扫描；
  - `BaseDlg._Process()` 在鼠标移出并收敛到 0 后仍每帧做指数平滑并写入两次 shader 参数；
  - `UiJuice` / `BaseDlg` 每次调用 `PropertyName.*.ToString()` 分配字符串；`UIManager.IsUITop` 使用 LINQ 分配列表；`UIOpenCoordinator` 每次入队/移除都转数组清空重排；`UIRuntimeRegistry.OwnerModIds` 每次访问都分配新列表；`UiNodePool.Sync` 每轮对已隐藏项重复调 `_onReset`；`UILoadContext.BeginRequest` 每次同步缓存打开都新建 `CancellationTokenSource`；`BindingScope.Add` 使用线性 `Contains`。

---

## 4. MVC 事件与源生成器（`Src/frame/mvc/`）

### 4.1 `[Critical]` `EventDispatcher` 委托匹配误用 `ReferenceEquals`
- **位置**：`Src/frame/mvc/EventDispatcher.cs`（`Has`、`Off`、`TryFindActiveListener`）
- **机制**：C# 每次将实例方法组转为委托都会创建新实例（如 `bus.On(key, OnFoo, this)` 后再 `bus.Off(key, OnFoo, this)`），`ReferenceEquals(e.Handler, handler)` 恒为 `false`，导致反订阅、查重与去重静默失效。
- **改进建议**：统一改为 `Equals(e.Handler, handler)`。

### 4.2 `[Critical]` `_callerMap` 相等比较器与其他索引不一致
- **位置**：`Src/frame/mvc/EventDispatcher.cs`（`_callerMap`、`Off`、`OffCaller`）
- **机制**：`DecoratedBindingKey` 与 `Has`/`TryFindActiveListener` 均按引用身份（`ReferenceEquals` / `RuntimeHelpers.GetHashCode`）比较，但 `_callerMap` 使用默认的 `EqualityComparer<object>.Default`。两个值相等但不同引用的 `caller`（如 `record`、字符串）会共享同一个桶，`OffCaller(caller2)` 会误删 `caller1` 的监听器；可变 `GetHashCode()` 的对象还会永久泄漏。
- **改进建议**：初始化为 `_callerMap = new(ReferenceEqualityComparer.Instance);`。

### 4.3 `[Critical]` `Once` 监听器在 `Throw` 模式异常时永久泄漏
- **位置**：`Src/frame/mvc/EventDispatcher.cs`（`EventListener<TPayload>.Invoke`）
- **机制**：`TryClaimOnce` 先将 `IsActive` 置 `false`，随后在 `try/catch` 内执行回调；若 `FailureMode == EventDispatchFailureMode.Throw`，`throw;` 会跳过 `if (Once) Owner.OffListener(this);`，导致失活监听器永久留在 `_handlers`、`_callerMap` 与 `_decoratedBindings` 中并强引用 `caller`/`target`。
- **改进建议**：将 `if (Once) Owner.OffListener(this);` 移入 `finally`。

### 4.4 `[Critical]` `InvokeUntyped` 误传 `null` 会以 `default(T)` 静默调用值类型监听器 + 非 `volatile` 状态
- **位置**：`Src/frame/mvc/EventDispatcher.cs`（`InvokeUntyped`、`IsActive`、`_logger`、`FailureMode`）
- **机制**：`if (payload is null) { Invoke(default!); return; }` 未先检查 `default(TPayload) is null`，对值类型监听器误发 `null` 会静默变成 `0` 等默认值；另外 `IsActive` 在锁外无 `volatile` 读取，静态 `_logger` 与 `FailureMode` 也非 `volatile`。
- **改进建议**：仅当 `default(TPayload) is null` 时接受 `null`；将 `IsActive` 改为 `volatile bool` 支撑字段，静态配置加 `volatile`。

### 4.5 `[High]` 装饰器绑定与派发性能/语义问题
- **`EnsurePayloadTypeContractLocked` 反射与装箱**：每次 `On()` 都遍历 `_handlers[eventId]` 调用 `GetGenericTypeDefinition()`、`GetGenericArguments()` 和 `GetProperty("IsActive").GetValue(obj)`（`IEventListener` 已直接暴露 `IsActive`）。应在 `IEventListener` 上增加 `Type PayloadType { get; }`（或直接 `obj is EventListener<TPayload>`）。
- **`PruneDecoratedBindings()` 全表扫描**：每次 `Off`/`OffId`/`OffListener`/`Once` 都会持锁扫描全部 `_decoratedBindings` 及每个 `EventBinding` 的监听器列表，释放一个含 K 个事件的界面是 O(K×N×L)。
- **持锁执行反射与外部日志**：`BindDecorated` 在 `_gate` 锁内调用 `EventDecoratorBinder.Bind` 与 `existing.Off()`。
- **`EventDecoratorBinder.Bind` 热点反射**：每次绑定都执行 `bindMethod.Invoke(null, [6个参数])`（装箱 `int`/`bool`）与 `method.GetParameters()`；应缓存强类型工厂委托与参数形态枚举 `HandlerShape`。
- **`EventDecoratorBinder.Discover` 漏比 `Bus`**：过滤继承标注时仅比较 `Equals(existing.EventValue, attribute.EventValue)` 而忽略 `Bus`，若基类订阅 `Global`、派生类覆盖订阅 `Owner`，基类标注会被静默丢弃。
- **两个 `BindingScope` 绑同一 `target` 双重触发**：`CreateHandler` 每次创建新委托对象，加上 `ReferenceEquals` 去重失效，同一对象在两个作用域绑定会让方法被调两次。
- **多余 `.ToArray()` 分配**：`Off`、`OffCaller`、`OffIdCore` 在锁内执行不必要的数组拷贝（`Off` 倒序遍历即可零分配）。

### 4.6 `[High]` `EventTableGenerator` 增量缓存完全失效 + IDE `SyntaxTree` 泄漏
- **位置**：`Src/frame/mvc/Generators/KemoCard.Mvc.Generators/EventTableGenerator.cs`、`DiagnosticInfo.cs`
- **机制**：
  1. `TableGen` 与 `DiagnosticInfo` 均未实现值相等，`ImmutableArray<DiagnosticInfo>` 按引用比较，Roslyn 增量管线每次编辑都会全量重算；且 `DiagnosticInfo` 直接持有 `Location`（间接固定旧 `SyntaxTree` 造成 IDE 内存泄漏）；`BuildTableSource`/`BuildModSource` 在 `Transform` 中过早执行。
  2. HintName 未包含命名空间，不同命名空间同名类会冲突抛 `ArgumentException`。
  3. 枚举值强转缺少 `unchecked`（`uint`/`ulong` 大值编译报错 CS0221）。
  4. 缺少 `ModType` 非 `partial`、表类非 `static`、嵌套类、重复枚举值载荷冲突及无效 `[EventPayload]` 的诊断；`Transform` 忽略了 `ctx.CancellationToken`。
- **改进建议**：改用值相等 `record` 与可等数组，在 `DiagnosticInfo` 中仅保存文件路径与 `TextSpan`/`LinePositionSpan`；将源码生成移至 `RegisterSourceOutput`；补齐命名空间 HintName、`unchecked` 与各类诊断。

### 4.7 `[Medium]` 基类设计与职责过重
- `BaseMod` 构造函数调用 `virtual Init()`（存在派生类字段尚未初始化风险），且定义了 `virtual Dispose()` 却未实现 `IDisposable`。
- `BaseController<TModel>.Dispose()` 非虚且无 `protected virtual void OnDispose()` 扩展钩子。
- `EventDispatcher.cs`（793 行）混合了派发、键/监听器定义、全局日志配置与装饰器生命周期追踪，建议拆分。

---

## 5. 红点、状态机与工具类（`Src/frame/{notification, stateMachine, util}/`）

### 5.1 `[High]` `RedDotCmp` 子类静默收不到任何红点更新
- **位置**：`Src/frame/notification/RedDotCmp.cs`（`OnRedChanged`）+ `Src/frame/mvc/EventDecoratorBinder.cs`（`Discover`）
- **机制**：`RedDotCmp` 非 `sealed` 且暴露了 `protected virtual OnExitTree()` 鼓励继承，但 `[EventSubscribe(ERedDotEvent.Changed)]` 方法 `OnRedChanged` 是 `private`。`EventDecoratorBinder.Discover` 会跳过基类的 `private` 方法，导致所有派生类静默丢失更新。
- **改进建议**：将 `OnRedChanged` 改为 `protected`（若无继承意图则将 `RedDotCmp` 设为 `sealed`）。

### 5.2 `[High]` `RedDotService` 时序、重入、伪去重与节点泄漏
- **位置**：`Src/frame/notification/RedDotService.cs`、`Src/frame/notification/RedDotUpdateNode.cs`
- **机制**：
  1. **`UnregisterNodeCore` 提前广播过期状态**：在将 `Parent` 从 `Root.Children` 摘除并重算 `Root` **之前**就调用了 `PublishChanges([node])`，导致 `Root` 先收到携带过期 `Active = true` 的 `Scope.Ancestor` 通知，随后才收到 `Active = false`。
  2. **`UnregisterParent` 未清理 `_pendingParents`**：若节点尚未注册时就调用 `UnregisterParent(c, p)`，挂起关系仍留在 `_pendingParents`，日后注册时会死灰复燃。
  3. **重入与异常风险**：`PublishChanges` 迭代旧 `RedDotNode` 引用，回调若重注册同 ID 节点会用旧状态覆盖新状态；`PublishDescendants` 实时遍历 `child.Children` 可能抛 `InvalidOperationException`；`RegisterNodeInternal` 在 `subscribe()` / `checkFunc()` 抛异常时无回滚且已覆写 `_nodes[id]`。
  4. **Godot 4 `CallDeferred` 并不按方法名去重**：`RedDotUpdateNode` 注释误以为会自动去重；实际同帧 N 个节点变脏会排队 N 次 `_FlushAll`（且使用了硬编码字符串 `"_FlushAll"` 而非 `MethodName._FlushAll`）。应增加 `_flushScheduled` 标志去重。
  5. **`SetupUpdateNode` 泄漏节点**：重复调用直接覆写 `_updateNode`，旧节点留在 `SceneTree.Root` 未 `QueueFree()`。
  6. **性能与结构**：`Refresh` 同步执行 `checkFunc()` 抵消了延迟批处理；所有 `RedDotCmp`（即便 `_watchedId == null`）都订阅全局唯一的 `RedDotEvents.Changed`，引发广播风暴；`_pendingParents` 使用 `Dictionary<string, List<string>>` 冗余分配（实际每子仅单父，可改为 `Dictionary<string, string>`）；884 行静态上帝类耦合过重，`Nudge()` 方法无生产调用点。

### 5.3 `[High]` `StateMachine.TransitionTo` 重入破坏生命周期
- **位置**：`Src/frame/stateMachine/StateMachine.cs`（`TransitionTo`、`ClearState`）
- **机制**：从 `A` 切换 `B` 时先写 `_currentState = B`，再调 `A.OnExit`、再调 `B.OnEnter`。若 `A.OnExit` 内重入调用 `TransitionTo(C)`，内层会先对**从未进入的 `B`** 调用 `B.OnExit`，进入 `C` 后返回外层又会补调 `B.OnEnter`（此时 `CurrentState` 已是 `C`）。另：`ClearState()` 不触发 `OnExit`；未初始化时调用 `TransitionTo` 会触发 `default(TState)` 的 `OnExit`；XML 文档注释的 `onEnter`/`onExit` 参数顺序写反。
- **改进建议**：增加重入队列或状态转换版本号避免错序回调；增加 `_hasState` 标记；修正 XML 注释；清理零生产调用的冗余接口（`IStateMachine` / `IStateHandler` / `ClearState` / `GetConfigHandlers` 若仅测试使用需评估保留必要性）。

### 5.4 `[Critical]` `GodotMainThreadSyncContext` 两处死锁风险与异常吞没
- **位置**：`Src/frame/util/GodotMainThreadSyncContext.cs`（`Send`、`Uninstall`、`Pump`）
- **机制**：
  1. **主线程自锁**：`Send()` 仅判断 `Current == this` 而非主线程 ID；若主线程在 `Current` 为 `null` 或被 Godot 临时替换时调用 `Send()`，会入队并永久阻塞在 `mre.Wait()`。
  2. **卸载永久死锁**：`Uninstall()` 恢复 `_previous` 时未设退出标志、未排空队列、也未唤醒等待中的 `ManualResetEventSlim`，退出瞬间仍在 `Send()` 的后台线程会永久挂死。
  3. **异常被静默吞没**：后台线程经 `Post` 执行的 `Send` 回调在 `Pump()` 内被 catch 仅记日志，`finally { mre.Set(); }` 正常放行，违背 `SynchronizationContext.Send` 契约。
  4. **上下文捕获与恢复**：`_previous` 在构造函数而非 `Install()` 捕获；`Pump()` 派发时未确保 `SynchronizationContext.Current == this`；`maxBatch <= 0` 会停泵。
- **改进建议**：记录 `_mainThreadId` 用于 `Send` 快路径；使用 `CancellationTokenSource` + 关闭标志在 `Uninstall()` 时取消/唤醒；用 `ExceptionDispatchInfo` 把异常回传给 `Send` 调用方。同时建议评估直接复用 Godot 4 内置 `GodotSynchronizationContext` 而非自建替换。

### 5.5 `[Medium]` `BoolVal` 与 `UIResourceLoader`
- **`BoolVal.cs`**：`Destroy()` 未将 `_value` 复位为 `false`；`Set(from, false)` 将键永久留在 `Dictionary<object, bool>` 泄漏引用；`UpdateValue()` 使用 LINQ `Any` 产生分配；`Destory()` 拼写错误死方法无调用点。建议改用 `HashSet<object>` 仅存 `true` 来源（O(1) 零分配并根治泄漏）。
- **`UIResourceLoader.cs`**：非 `async` 的 `LoadSceneAsync` 直接调用 `cancellationToken.ThrowIfCancellationRequested()` 同步抛异常（违反 TAP 契约，应返回 `Task.FromCanceled`）；`LoadScenesAsync` 在完全同步加载下仍分配 `string[]`、LINQ 闭包、逐项 `Task` 与 `async` 状态机，且缺少 `paths` 判空。

---

## 6. 内容管道与条件系统（`Src/frame/{content, condition}/`）

### 6.1 `[Critical]` `ContentModActivationPlanner` 传递缺失必选依赖仍会激活且忽略可选依赖
- **位置**：`Src/frame/content/ContentModActivationPlanner.cs`（`Plan`、`TopologicalSort`）
- **机制**：
  1. 若 `A` 依赖 `B`、`B` 依赖 `C` 且 `C` 缺失，`B` 被跳过并移出 `candidates`，但 `A` 的直接检查 `!entriesById.ContainsKey(B) || !expanded.Contains(B)` 仍通过；随后 `TopologicalSort` 用 `.Where(candidateIds.Contains)` 过滤掉了边 `B -> A`，把 `A` 的入度置 0 并**激活 `A`**。
  2. Manifest 声明的 `Dependencies.Optional` 在拓扑排序中被完全忽略。
- **改进建议**：在拓扑排序前做不动点迭代裁剪（只要任一必选依赖不在 `candidateIds` 就继续剔除并记为 `MissingRequiredDependency`）；为存在的 `Optional` 依赖补充软边排序。

### 6.2 `[Critical]` `ContentModPipeline` 加载失败的 Mod 脚本仍被注册预热
- **位置**：`Src/frame/content/ContentModPipeline.cs`（`RebuildCore`）
- **机制**：`ContentModLoader.Load` 抛出 `ContentModLoadException` 后，仅将该 Mod 记入 `loadSkipped`，但随后 `_scriptCatalog.Rebuild(activation.OrderedActiveMods)` 仍传入**未过滤**列表，导致失败 Mod 的脚本继续注册预热，且依赖该失败 Mod 的其他 Mod 也继续加载并合并。
- **改进建议**：维护 `loadedEntries`（剔除加载失败项及其级联依赖项），统一传给 `_scriptCatalog.Rebuild` 与后续流程。

### 6.3 `[Critical]` `ContentModBootstrap` 非原子拷贝导致数据丢失与残留 `.staging`
- **位置**：`Src/frame/content/ContentModBootstrap.cs`（`EnsureModCopied`）
- **机制**：先调用 `DeleteDirectoryIfExists(destDir)`，**然后**才 `CopyDirectoryRecursive(sourceDir, stagingDir)`，使临时目录彻底丧失原子替换意义——拷贝中途失败会清空已安装 Mod；进程崩溃残留的 `<mod>.staging` 还会留在 `modRootDirectory` 被 `ContentModDiscovery.Scan` 当成普通 Mod 目录扫描。
- **改进建议**：先完整拷贝到临时目录（且让 `ContentModDiscovery` 忽略 `*.staging`），全部成功后执行 `destDir -> .bak`、`stagingDir -> destDir`、删除 `.bak`。

### 6.4 `[Critical]` `ContentSynchronousCycleValidator` 同时存在误报、漏报与缺失边
- **位置**：`Src/frame/content/ContentSynchronousCycleValidator.cs`（`EffectEdges`、`ActionEdges`、`Validate`、`FindCycle`）
- **机制**：
  1. **误报（污染共享节点）**：当 `Buff` / `GameplayEffect` 钩子或 `ChainEffects`/`ChainActions` 以带参 `reference.Params` 引用可复用 `Effect`/`SkillAction` 时，脚本将派生边挂到了**共享节点** `Effect:id` / `SkillAction:id` 上。例如 DAG `C -> A -> B`（A 与 C 共用无默认 `buffId` 的 `eff_apply_buff`）会被错误拼成 `A -> eff_apply_buff -> A` 并剔除合法定义。
  2. **漏报（DFS 错误记忆化）**：`FindCycle` 依据路径全局性质（是否含 `repeatableCreators`、或同时含 `creators` 与 `remove`）拒绝某些环，却把节点直接 `visited.Add(node)`。其他经过该节点但携带不同路径特征的真实死循环会被 `visited.Contains` 提前拦截。
  3. **漏建模同步边**：忽略 `RemoveBuff(withTags)`、`GameplayEffectDefDto.RemoveEffectsWithTags`、`EBuffStackRule.AddAndRefresh`、`GainOrb` 触发的 `OnOrbGranted`/`OnStarburst`/`TriggerEffects`、`GainShield`、`Destruction`、`Discard` 等同步钩子。
- **改进建议**：带参数覆盖的派生边改挂在调用方节点 `from`（或按调用点区分的键）上；用 Tarjan SCC 或带状态位的 visited 集合替代简单 `visited`；补齐缺失同步边或明确哪些交由运行时执行预算兜底。

### 6.5 `[High]` `GameDefinitionStore`、`GameDefinitionRegistry` 与 `LubanTableConverter` 健壮性与性能
- **`GameDefinitionStore.TryGet*`**：未对 `id is null` 做守卫；Mod JSON 中只要出现显式 `null` ID（如 `"cards": [null]`），校验期就会抛 `ArgumentNullException` 打断整个 `Rebuild()`。
- **`GameDefinitionRegistry.Rebuild`**：原地清空并修改对外暴露的 `Store`，非原子切换且存在并发读脏风险；若级联剔除超过 16 轮或 `removedCount == 0` 仍有错误，无效定义会留在 `Store` 且 `report.ValidationErrors` 永远为空数组。应先在全新 `Store` 上构建校验完成后原子替换引用。
- **`LubanTableConverter`**：静态 `FieldCache` 是非线程安全的 `Dictionary<Type, FieldInfo[]>`（应改为 `ConcurrentDictionary`）；二进制发布构建仍走“反射读 Bean（装箱）→ 写 UTF-8 JSON → `stream.ToArray()` → `JsonSerializer.Deserialize`”双倍解析 round-trip；`WriteBean` 内部 `JsonDocument.Parse` 未使用外层相同的 `TableJsonDocumentOptions`。

### 6.6 `[High]` `ContentDefinitionValidator`（2066+ 行上帝类）校验缺口与不一致
- **位置**：`Src/frame/content/ContentDefinitionValidator.cs`
- **已验证缺口**：
  - `EffectRefDto.Params` 与 `SkillActionRefDto.Params` 覆盖值大面积绕过引用校验（`buffId`/`buffTag`/`withTags`/`orbTypeId`/`percent` 等）；
  - `ValidateGameplayEffects` 与 `ValidateGameplayEffectIdParam` 使用 `Count > 0` 作动态守卫：若首轮级联剔除清空了 GE 表，第二轮所有悬空 `gameplayEffectId` 反而会通过校验；
  - `ValidateBuffs` 未校验 `modifier.AttributeId`、非有限值、`BuffStacksScaled.BuffId`、`Step > 0`、`MaxStacks >= 1`、`Duration >= 1`；`ValidateGameplayEffects`/`ValidateDamageExecutions` 未校验 `AttributeBased.AttributeId` 与 `AttackAttribute`；`ValidateGameplayTags` 未查 `Parent` 成环；`ValidateEvents` 未校验 `option.Conditions` 与 `option.NextPageIndex` 越界；`ValidateCards` 未校验 `Stats.Attributes` 与 `Element` 位掩码；`ModifyDrawCount`/`GainShield`/`DrawByDiscard` 仍放行缺失或 `null` 的必填参数；`HasMixedExecutions` 用 `Ordinal` 而他处用 `OrdinalIgnoreCase`；
  - 重复报错：`AttachSlotBuff` `buffId`、`stacks`/`stackMultiplier`、`SummonParams` 的 `count`/`maxAlive` 均存在 2~3 次重复校验，且对显式 `null` 行为不一；
  - 区域性敏感与多套解析器并存：3 套冗余数字解析函数应统一收敛到 `ContentParameters.TryInt`/`TryFloat` 并全链路使用 `CultureInfo.InvariantCulture`；`TryParseConditionRef` 未传入 `ContentDefinitionJson.Options`；
  - `ValidateCardGroups` 冲突剔除依赖字典迭代顺序，不具确定性；
  - 36 个 `BuffEffectHooksDto` 属性手动逐个列举，新增钩子易漏校验（应加 `EnumerateAll()`）；
  - 隐式耦合静态 `ConditionDomains.Combat`/`Persistent` 与 `KemoCard.Frame.Gas`；
  - 15 类内容在 7 个文件中平行重复，`ContentCategoryPaths.cs` 已是零引用死文件。
- **枚举解析漏洞**：`FlagsEnumJsonConverter`、`DamageTypeParser`、`ContentDefinitionJson`（默认 `allowIntegerValues: true`）放行未定义整数字符串（如 `"999"`）；`DamageTypeParser` 错误文案称 `"None"` 合法但代码拒绝。

### 6.7 `[Medium]` `PortraitResolver`、`KeywordCatalog`、`KeywordTextFormatter` 与 `ContentModDiscovery`/`Loader`
- **`PortraitResolver`**：忽略 `CharacterPortraitsDto.Default`；当 `portraitKey` 本就是 `"Neutral"` 且路径不存在时重复调用两次 `pathExists`；`ResolveByRoute` 重复调用 `NormalizePortraits` 产生两次列表分配；未跳过空路径 `""`。
- **`KeywordCatalog.TryRegister`**：遇到已存在 ID 时仍调用 `Register` **覆盖原词条并触发警告**，再返回 `false`；`Entries` 每次访问都分配新列表；`Shared` 无并发保护。
- **`KeywordTextFormatter.KeywordRefRegex`**：仅匹配 `[A-Za-z_][A-Za-z0-9_]*`，漏掉含 `.` 或 `-` 的常见词条 ID。
- **`ContentModDiscovery` / `ContentModBootstrap`**：仅捕获 `JsonException`，未捕获 `IOException`/`UnauthorizedAccessException`；未防御 JSON 显式 `null` 子对象（`dependencies`/`required`/`contentRoot`）；未校验 `ContentRoot` 是否存在 `..` 路径穿越；已发现失败的 Mod 会在 `Plan` 中重复记一条 `MissingRequiredDependency`。
- **`ContentModLoader`**：`tables/json` 或 `tables/bin` 目录缺失时每张表静默返回空数组（整 Mod 0 定义无告警）；`JsonDocument.Parse("[]").RootElement.Clone()` 未释放 `JsonDocument`。

### 6.8 `[High/Medium]` 条件系统（`Src/frame/condition/`）
- **`ConditionParser`**：`TryParseOrArray` 无递归深度上限，深层嵌套 JSON 可致 `StackOverflowException`；空数组 `[]` 静默解析为永假 `OrNode([])` 且无任何叶节点说明或校验报错。
- **`CondTypeHandler.Create` & `ConditionRegistry`**：缺少 `id`/`tryParse`/`check` 空参校验；静态 `ConditionDomains` 非线程安全。
- **`ICombatCondContext` 默认接口实现静默吞参数**：6 参 `CountCardsPlayedThisTurn` 默认回退 2 参，静默忽略 `raceFlags`/`teamWide`/`distinctActors`/`matchAll`；`HasChargePegMatching(prefix)` 默认忽略 `prefix` 直接返回 `HasChargePeg`。且该接口及 `SkillPayloadInspector` 将大量具体战斗规则渗入了 `Src/frame/`。

---

## 7. 音频、显示、本地化、日志、Fixed 适配与启动入口

### 7.1 `[Critical]` `BundledContentModStager` 死判空导致写出 0 字节损坏文件
- **位置**：`Src/fixed/godot/BundledContentModStager.cs`（`Resolve`、`CopyResourceTree`）
- **机制**：
  1. Godot 4 C# 中 `FileAccess.GetFileAsBytes(source)` 读取失败时返回**空数组**（而非 `null`），并记录在 `FileAccess.GetOpenError()` 中。现有 `if (bytes is null)` 是死分支，任何读取失败都会静默写出 0 字节损坏文件且无日志；
  2. `Resolve` 在确认 `DirAccess.Open(resourceRoot)` 成功之前就递归删除了 `extractRoot`，且无原子替换机制，发布版每次启动都会全量先删后拷。
- **改进建议**：改为检查 `bytes.Length == 0 && global::Godot.FileAccess.GetOpenError() != Error.Ok`；先校验源目录可读再清理，并经临时目录原子切换。

### 7.2 `[High]` `GodotContentModTranslationLoader` 返回旧资源缓存
- **位置**：`Src/fixed/godot/GodotContentModTranslationLoader.cs`（`TryLoadTranslationFile`）
- **机制**：`ResourceLoader.Load<Translation>(resourcePath)` 使用默认 `CacheMode.Reuse`，Mod 翻译文件更新并执行 `Rebuild()` 后仍返回 Godot 缓存的旧对象；`ProjectSettings.LocalizePath` 对 `user://` 绝对路径原样返回导致空串判断失效；`AppRoot.Shutdown()` 时未调用 `ClearRegistered()`。
- **改进建议**：显式传入 `cacheMode: ResourceLoader.CacheMode.Ignore`（或 `Replace`），并在关闭/重载路径清理已注册翻译。

### 7.3 `[High]` `SoundManager` 静音淡出失效、冷启动淡出与暂停冻结
- **位置**：`Src/frame/audio/SoundManager.cs`（`SetMuteFlag`、`ApplyStreamPaused`、`SetBusVolumePercent`、`TryLoadStream`）
- **机制**：
  1. `SetMuteFlag` 开头立即执行 `ApplyStreamPaused()` 将 `_bgm.StreamPaused`/`_ambient.StreamPaused` 设为 `true`，导致随后的 0.5s 淡出 Tween 只在淡出静音，且产生爆音硬切；
  2. 冷启动恢复已静音设置时（`_muteFlag` 初始为 0，`flip != 0`），会先取消静音再从满音量淡出 0.5s（启动前 0.5s 有声）；
  3. 淡入期调用 `SetBusVolumePercent` 会被 Tween 下一帧用旧 `targetLinear` 覆盖；中途再次切换静音从硬编码 `0f`/满值跳变而非读取当前 `GetBusVolumeLinear`；
  4. 未设 `ProcessMode = Always`，在暂停菜单切换静音会冻住 Tween；`!IsInsideTree()` 时调 `CreateTween()` 会失败；
  5. 播放器按总线名（`"Sound"`/`"SFX"`）绑定，音量/静音却硬编码整数索引 `0/1/2` 而非 `AudioServer.GetBusIndex`；`_cacheOrder.Remove(resourcePath)` 为 O(n) 扫描且缺 `StringComparer.Ordinal`；无 `_ExitTree()` 释放 Tween 与缓存。
- **改进建议**：提供启动期 `immediate` 分支；把 `StreamPaused = true` 延迟到淡出结束回调执行（取消静音时立即恢复）；从当前音量起缓动并在调节音量时同步更新/终止 Tween；设 `ProcessMode = Always` 并按名解析总线索引；补 `_ExitTree()` 与 `LinkedListNode<string>` O(1) LRU。

### 7.4 `[Medium]` 其余子系统与启动入口问题
- **`UiCombatAudioSynth.cs`**：首次任意 cue 播音（通常是首次悬停）同步生成全部 32 条 PCM WAV 造成主线程卡顿；`BuildLayered` 将 `AudioStreamWav.Data` 反复编解码造成双重量化与临时原生资源；`Play` 未拦截 `NaN`/`Infinity` 的 `pitchScale`/`volumeDb`；`BuildSequence` 对单元素数组多加了一段静音；游戏专属 cue 建议视需要下沉至业务层。
- **`DisplaySettingsApplier.cs`**：全屏/无边框模式下仍无条件设置 `window.Size`；`DisplayServer.WindowSetVsyncMode` 硬编码目标窗口 ID `0` 而非 `window.GetWindowId()`；`ApplyWindowMode`/`ApplyResolution` 缺空参校验。
- **`DisplaySettingsParser.ReadMaxFps`**：不像分辨率/窗口模式/语言那样校验注册表，接受任意非负整数（如 `"1"` 锁死 1 FPS），且 `int.TryParse` 未使用 `CultureInfo.InvariantCulture`。
- **`StringsUtil.FormatNumber`**：`< step` 分支使用 `ToString(format, InvariantCulture)` 四舍五入而非文档承诺的向零截断，导致 `FormatNumber(999.999, "en", 2)` 返回 `"1000"`。
- **静态可变字段与空校验**：`Sound._implementation`、`AppLog._implementation` 非 `volatile`；`MuteFlagBits` 位移未校验 `0..31`；`AudioSettingsLoader.cs` `int.TryParse` 未指定 `InvariantCulture`；`ResolutionRegistry`/`LocaleRegistry` 暴露 `public ResetToBuiltinsForTests()` 且缺边界校验；`GodotEventDispatcherLogger` 构造函数缺 `ArgumentNullException.ThrowIfNull(log)`。
- **`MainRoot.cs`**：在 `BootstrapServices()`、`InitUIManager()`、`OpenMenuAsync()` **之后**才调用 `EventDispatcher.Configure(...)`，启动期间的事件错误日志全部丢失；`_ = GlobalModController.OpenMenuAsync()` 未观测未处理异常；`_ExitTree()` 未清理 `RedDotService` 与 `SoundManager` 缓存/翻译注册。

---

## 8. 建议修复路线图与验证方式

### 第一批：必修 Bug 与真实泄漏（收益最高、改动可控）
1. `BaseDlg` 订阅与清理迁入 `Binder` / `OnExitTreeComplete()`，同时补 `RunConsumableDlg` 的 `base.OnExitTree()`。
2. `EventDispatcher`：委托匹配改 `Equals`、`_callerMap` 改 `ReferenceEqualityComparer.Instance`、`Once` 清理进 `finally`、`InvokeUntyped` 判可空、`EnsurePayloadTypeContractLocked` 移除反射。
3. `GameplayTagContainer.HasImmunityTo` 修正语义与反向匹配；`AbilitySystemComponent.RegisterEffectModifiers` 按 `Operation` 叠层；`ActiveGameplayEffect.AddStack` 满层刷新持续回合；`DamageExecution` 修复回退扣血与 `NaN` 过滤。
4. `ModScriptResultParser` 统一 `ScriptObject`/数组/字典物化（并在 `ModScriptRuntime` 锁内完成），修复 `ScriptContextFacade` 与 `script_demo.js` 命名不一致，补 `Recreate` 异常安全与导出判空。
5. `UIManager.Close` 避免重复取消打断关闭动画；拆分 `OpenTransitionData` 的“复用实例”与“已在打开”标志以修复 `SkipReOpen`；`UpdateLayers` 改脏循环；`UIRuntimeData` 补置顶与双向 `MountMask`；`BaseDlg`/`UiJuice` 入场 Tween 设 `TweenPauseMode.Process`。

### 第二批：稳健性与边界安全
1. `ContentModActivationPlanner` 不动点裁剪传递缺失依赖 + 支持 `Optional`；`ContentModPipeline` 过滤加载失败 Mod；`ContentModBootstrap` 与 `BundledContentModStager` 改原子拷贝并修复空数组错误判定；`GodotContentModTranslationLoader` 用 `CacheMode.Ignore`。
2. `ContentSynchronousCycleValidator` 修复共享节点污染与 DFS `visited` 误记忆化；`GameDefinitionStore.TryGet*` 判 `null`；`GameDefinitionRegistry.Rebuild` 原子切换；`KeywordCatalog.TryRegister` 与 `PortraitResolver` 修复语义缺陷；`ConditionParser` 加深度上限。
3. `RedDotCmp.OnRedChanged` 改 `protected`；`RedDotService` 修复拆链前广播、`_pendingParents`、`CallDeferred` 伪去重与 `SetupUpdateNode` 泄漏；`StateMachine.TransitionTo` 处理重入。
4. `GodotMainThreadSyncContext` 改主线程 ID 判断、卸载唤醒与异常回传（或评估直接复用 Godot 原生上下文）；`BoolVal` 改 `HashSet<object>`。
5. `SoundManager` 修复静音淡出时序、冷启动静音、暂停 `ProcessMode` 与总线名解析；`MainRoot` 前置 `EventDispatcher.Configure`。

### 第三批：重构、死代码清理与热路径优化
1. 拆分 `ContentDefinitionValidator.cs`（2066+ 行），统一参数解析至 `ContentParameters`，补充 `BuffEffectHooksDto.EnumerateAll()`，清除 `EffectRef`/`SkillActionRef` 校验盲区与 `Count > 0` 守卫。
2. 修复 `EventTableGenerator` 增量值相等缓存、移除 `Location` 引用、补命名空间 HintName 与 `unchecked`。
3. 清理零引用死代码（`IUIMeta.cs` 补命名空间、`UIStateTags.cs`、`IUIPayloadHandle.cs`、`ContentCategoryPaths.cs`、`RedDotService.Nudge`、`BoolVal.Destory`、`UIOpenCoordinator._manager`），拆分 `IUILifecycleInvoker` 与 `BaseWin`/`BaseMask.Facade<T>()`。
4. 热路径优化：`BindingScopeEvents.RebindDescendantDecoratedEvents` 去重绑与 `GetChildren()` 分配、`LubanTableConverter` 消除二进制模式 JSON 往返并改 `ConcurrentDictionary`、`EventDispatcher.PruneDecoratedBindings` 避免全表扫描、`UiCombatAudioSynth` 按需惰性生成与 `float[]` 混音、`AttributeAggregator` 与 `GameplayTag.Matches` 去 LINQ/拼接。

### 通用验证命令

```powershell
$env:DOTNET_CLI_UI_LANGUAGE="en"; $env:VSLANG="1033"
dotnet test Tests\kemo_card.Ui.Tests\kemo_card.Ui.Tests.csproj --nologo -v q
```

> 每批落地时同步补充对应回归测试（例如 `ModScriptResultParser` 实测 `params`/`weights`/`[]`、`HasImmunityTo` 异类 debuff 与父级免疫、`BaseDlg` 未调 `base.OnExitTree` 不泄漏、双次 `Close()` 不卡死、传递缺失依赖不激活、同步环 DAG 不误报等）。
