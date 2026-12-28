# 框架拆分重构改动审阅报告（2026-12-27）

> **处理状态（2026-12-27，已归档）**：本文确认的全部阻断、正确性、性能、纯净度、守卫与文档问题均已在提交 `91ad87e` 中修复并验证通过（`kemo_card.sln` 0 警告 0 错误、`kemo_card.Ui.Tests` 1842/1842、`FrameSmoke` `FRAME_SMOKE_PASS`、`Ui.Headless` 54/54）。以下正文保留作为历史审阅记录；关于两处误报（P-7 返回值、`MaxFpsEntry.LabelKey`）与平衡改动拆分提交（`ee6254a`）的核实结论均已落实。

> **范围**：当前工作区未提交改动（分支 `refactor/single-player-marble`，约 564 个文件变更），重点为 `Src/frame/**` 拆分、`Src/domain/**` 迁移、`Src/mod/**` 同步改动、构建/测试/工具链/配置/文档与新增未跟踪文件。
> **目标**：校验 git 改动，要求框架代码保持干净、高性能、可随时迁移到其他项目，业务代码与逻辑不得渗透进框架。
> **方法**：5 个子代理并行只读审阅（框架边界与纯净度 / 框架性能与代码质量 / domain 与 mod 改动 / 工具链配置与实际构建测试 / 框架独立可迁移性），汇总去重后对高严重度结论逐条对照源码复核。文中「已复核」表示主审已直接核对源码；「子代理结论」表示来自子代理静态分析或实测。
> **总体结论**：拆分硬边界基本成立，构建与 1824 个单测全部通过；但存在 1 个会导致下次生成即编译失败的目录错位、若干同步环检测回归与框架并发/生命周期正确性问题、一批框架内项目专属标识与预设、以及边界守卫测试的结构性盲区。**当前尚不能视为「可随时迁移」**，建议先修阻断与正确性回归，再做纯净度清理与守卫加固。

---

## 0. 概览

### 0.1 改动概览（已确认）

- 原 `Src/frame` 拆分为：
  - `Src/frame/build/Core/Frame.Core.csproj`（78 个 `.cs`，纯 .NET）
  - `Src/frame/build/Luban/Frame.Luban.csproj`（4 个 `.cs`，纯 .NET）
  - `Src/frame/build/Scripting/Frame.Scripting.csproj`（11 个 `.cs`，纯 .NET + PuerTS）
  - `Src/frame/Frame.Godot.props` 白名单并入 Godot 宿主（61 个 `.cs`）
  - 共 154 个框架 `.cs`（不含 `mvc/Generators` 与 bin/obj），当前恰好无重叠、无遗漏。
- 原 `Src/frame` 中的业务/领域代码迁入 `Src/domain`：音频（`SoundCues`、`UiCombatAudioSynth`）、条件（`ConditionDomains`、`ConditionRefs`、`ICombatCondContext`、`IPersistentCondContext`）、内容（DTO、校验器 `validation/`、Luban 生成表、`ContentModPipeline`、`GameDefinitionRegistry/Store` 等）、GAS（ASC、GE、Executions、Magnitude）、脚本（`ModScriptInvokers` 等）、新增 `Src/domain/presentation/`（`PresentationSettings`、`DialogPresentation`、`GamePresentationDefaults`、`WindowModeRegistry`、3 个 Shader）。
- 依赖方向：`Src/frame` 无 `KemoCard.Domain.*` / `KemoCard.Mod.*` 引用；`Src/domain` 无 `KemoCard.Mod.*` 引用；Core / Luban / Scripting 内无 Godot 类型（已确认）。
- 新增测试与工具：`Tests/kemo_card.Ui.Tests/Core/LayerBoundaryTests.cs`、`FrameRegressionTests.cs`、`Content/ValidatorAndUtilsHardeningTests.cs`、`Gas/GasHardeningTests.cs`、`Scripting/ModScriptSandboxTests.cs`、`Ui/FrameworkHardeningTests.cs`、`Ui/MvcAndRedDotHardeningTests.cs`、`Tests/FrameSmoke/`、`Directory.Build.targets`、`kemo_card.sln`。

### 0.2 验证基线

| 项目 | 结果 |
|---|---|
| `dotnet build Src/frame/build/Core/Frame.Core.csproj` | 成功，0 警告 0 错误 |
| `dotnet build Src/frame/build/Luban/Frame.Luban.csproj` | 成功，0 警告 0 错误 |
| `dotnet build Src/frame/build/Scripting/Frame.Scripting.csproj` | 成功，0 警告 0 错误（Puerts 3.0.2 正常解析） |
| `dotnet build kemo_card.csproj`（Debug/Release 全量重编） | 成功；仅既有 `addons/dialogue_manager` 23 条警告，`Src/` 0 警告；无 CS0436 / CS1591 |
| `dotnet build kemo_card.sln` / `dotnet sln list` | 成功，6 个工程与嵌套关系有效 |
| `dotnet test Tests/kemo_card.Ui.Tests` | **Passed 1824 / Failed 0 / Skipped 0**；新增 44 个加固与边界用例全部通过；`ModScriptLoader_rejects_parent_directory_junction_escape` 本机实跑通过 |
| `FrameSmoke`（本机无 pwsh 7，按 `run.ps1` 等价步骤手工执行） | 构建 0 警告 0 错误；Godot 4.7.2 headless 输出 `FRAME_SMOKE_PASS` |
| `Ui.Headless`（按 `run.ps1` 手工执行） | `UI_HEADLESS_SUMMARY total=54 failed=0` |
| 框架整体复制到空 Godot 4.7 Mono 项目（`OtherHost` 程序集名，三个可选模组全开） | 构建成功，0 警告；仅 Core+Godot 层可完成 FrameSmoke 冒烟 |
| 配置数据一致性 | 4 个 xlsx 单元格级 diff 与导出 `tb*.json` 逐项对应；`strings.csv`（23 行更新）与两个 `.translation` 1340 个 key 0 mismatch；战斗规格新数值一致 |
| `Directory.Build.targets` | 脱离根目录框架项目仍可独立构建；但仓库测试依赖其注入的 `InternalsVisibleTo`（禁用后 64 个编译错误） |

> 环境说明：本机 `dotnet --version` 为 11.0.100（目标 net8.0），无 PowerShell 7（`run.ps1` 要求 `#Requires -Version 7.0` 并使用 `[IO.Path]::GetRelativePath`），Windows PowerShell 5.1 受执行策略限制，故冒烟脚本为手工等价复现。

### 0.3 问题分布总览

| 编号 | 问题 | 级别 | 依据 |
|---|---|---|---|
| B-1 | Luban 生成代码双层嵌套目录，与生成脚本路径不一致 | 阻断 | 已复核（3 份报告交叉命中） |
| B-2 | 同步环检测三处语义回退（限次键名、标签前缀匹配、DispelDebuffs 范围） | 阻断/重要 | 已复核 |
| B-3 | 框架内残留项目专属标识（`FeatureModCatalog`、`kemo_script_sandbox.js`、`RebuildRejected`） | 重要 | 已复核 |
| B-4 | `LayerBoundaryTests` 守门盲区（不查 csproj/props、Luban 无检查、无编译覆盖断言） | 重要 | 已复核 |
| B-5 | 编译装配静默漏编、宿主 `ImplicitUsings` 前提、生成器/资源前缀硬编码 | 重要 | 子代理结论，与源码一致 |
| P-1 | 红点定向派发会调用已 Dispose 的旧回调 | 重要 | 已复核 |
| P-2 | `UIOpenCoordinator`/`UIOpenStateHandler` 按 VO 引用判定请求所有权，重入同 id 会误清嵌套请求 | 重要 | 已复核代码路径 |
| P-3 | `UiManager` 不在场景树内时 `OpenAsync` 永久挂起（分帧加载与超时依赖 `_Process`） | 重要 | 已复核 |
| P-4 | `GodotMainThreadSyncContext` 卸载与后台 `Send` 存在 `ObjectDisposedException` 竞态 | 重要 | 已复核 |
| P-5 | 脚本沙箱 Mod 间共享 `globalThis`/内建对象，未隔离 | 重要 | 已复核 |
| P-6 | 脚本每次调用重建/序列化 `IntegerFields` | 重要 | 已复核 |
| P-7 | `ModScriptLoader` 每次解析重扫目录链，重映射结果未使用 | 重要 | 子代理结论 |
| C-1 | 框架保留业务表现工具 `PresentationAnimList` | 重要 | 子代理结论（交叉命中） |
| C-2 | 显示/音频项目预设与默认总线留在框架，宿主另有一份重复注册表 | 重要 | 子代理结论（交叉命中） |
| C-3 | UI 框架绑定 `OwnerModId` 与 `res://{Dir}/{Id}.tscn` 路由约定 | 重要 | 子代理结论 |
| C-4 | 框架注释大量业务术语、跨程序集 XML cref、`fixed` 归类模糊 | 建议 | 子代理结论 |
| D-1 | `SummonEnemy` 重复校验；`IContentLookup` 枚举解析过宽 | 建议 | 已复核 / 子代理结论 |
| D-2 | `CombatWin` 在 UI 层重算战斗规则（Crescendo 联动/减费） | 建议 | 子代理结论 |
| D-3 | 本次重构夹带无关数值平衡改动；`gen.ps1` 加入 UTF-8 BOM | 重要（提交卫生） | 子代理结论 |
| D-4 | 活动文档/README 仍有过期路径 | 重要（文档一致性） | 已复核 + 子代理结论 |
| D-5 | 测试质量与健壮性（红点加固测试覆盖偏弱、junction 超时、静态状态并行、FrameSmoke 脚本） | 建议 | 子代理结论 |
| D-6 | 格式/死代码/清理项（CRLF、孤儿 uid、空目录、未跟踪文件） | 建议 | 子代理结论 |

---

## 1. 阻断项

### B-1 Luban 生成代码位于双层嵌套目录，与生成脚本输出路径不一致（已复核）

- 实际位置：`Src/domain/content/LubanGenerated/LubanGenerated/Json/*.cs`（65 个）与 `.../LubanGenerated/LubanGenerated/Bin/*.cs`（65 个）。
- 生成脚本：`Config/Luban/gen.sh:29-30`、`Config/Luban/gen.ps1:43-44` 指向单层 `Src/domain/content/LubanGenerated/{Json,Bin}`。
- 现状：单层 `Json`/`Bin` 目录下 `.cs` 数量为 0，只剩 65 个被忽略的过期 `.cs.uid`。
- 影响：下一次执行 `gen.sh`/`gen.ps1` 会在单层路径生成同名同命名空间（`KemoCard.Config.Json` / `KemoCard.Config.Bin`）类型；`kemo_card.csproj:8` 的 `DefaultItemExcludes` 未排除 `Src/domain/**`，宿主默认 glob 会同时编译两处 → 必然 CS0101 重复定义。同时 `Bin` 路径受 `.gitignore` 的 `**/bin/` 忽略，本地存在但不入库，生成目录与入库目录永久分叉。
- 修复：
  1. 将 `LubanGenerated/LubanGenerated/{Json,Bin}` 下的 `.cs`（连同 `.cs.uid` 配对）上移一层到 `Src/domain/content/LubanGenerated/{Json,Bin}`，删除内层多余 `LubanGenerated` 目录与单层过期 `.cs.uid`；
  2. 更新 `Config/Luban/README.md:21`（仍写旧路径 `Src/frame/content/LubanGenerated/Json`，见 D-4）；
  3. 增加防回归检查：断言语义上只存在一份 `KemoCard.Config.{Json,Bin}.Tables`，且生成脚本目标目录与仓库内生成代码目录一致。

### B-2 同步环检测重写引入三处语义回退（已复核）

1. **限次守卫键名错误** — `Src/domain/content/validation/SyncCycleGraphBuilder.cs:483-496`
   - `HasRateLimitGuard` 只识别 `oncePerBattle` / `maxPerBattle`；运行时实际键是 `oncePerTurn`、`maxPerTurn`、`oncePerWave`、`oncePerCombat`（`Src/mod/combat/buffs/BuffRuntime.cs:892-896`、`Src/domain/content/validation/ContentDefinitionValidator.Params.cs:67-76`）。
   - 影响：仅带 `oncePerWave` / `oncePerCombat` 守卫的合法 hook 被判为无守卫，可能误报同步环并被 `GameDefinitionRegistry.Rebuild` 级联剔除。现有内容 `turing_passive_p2`（`oncePerWave`）、`zeus_passive_p2`（`oncePerCombat`）已使用这些键。
   - 修复：识别真实键名，删除不存在的 `oncePerBattle`/`maxPerBattle`（如需兼容旧 Mod 可保留别名）。
2. **`removeEffectsWithTags` 丢失前缀匹配语义** — `SyncCycleGraphBuilder.cs:167-177, 241-252`
   - `_geByTag` 按 `ge.GrantedTags` 完整标签精确建索引，`RemoveEffectsWithTags` 直接 `TryGetValue`。运行时 `Src/domain/gas/AbilitySystemComponent.cs:442-449` 使用 `GameplayTag.Matches(grantedTag, removeTag)`（前缀匹配），旧校验器同样使用前缀匹配。
   - 影响：层级标签（如 `removeTag="debuff"` 命中 `granted="debuff.poison"`）的边丢失，可能漏报同步环。
   - 修复：对未精确命中的标签按 `GameplayTag.Matches` 语义做前缀匹配，或反向按 remove 标签索引。
3. **`DispelDebuffs` 漏掉带 debuff 标签的 GE 的 remove 钩子** — `SyncCycleGraphBuilder.cs:41, 147-153, 255-261`
   - `_debuffIds` 只收集 `_store.Buffs`，`DebuffRemoveEdges` 只连向 Buff；旧 `ContentSynchronousCycleValidator.DebuffRemoveEdges` 同时遍历 Buff 与带 debuff 标签的 GE，运行时 `BuffRuntime.cs:221-233` 的 `DispelDebuffs` 也会移除 `asc.ActiveEffects` 中的 debuff GE。
   - 修复：为带 debuff 标签的 GE（排除 `buff.undispellable`）建立索引，并在 `DebuffRemoveEdges` 中补充 `Edge(from, new Node(EContentCategory.GameplayEffect, geId, "remove"))`。
4. 附带：`SyncCycleGraphBuilder.cs:570-573` 的 `TryTagList` 在 `IEnumerable<object>` 分支只接受 `string`，不再接受 `JsonElement` 字符串元素；旧实现两者皆处理（子代理结论，建议恢复）。

---

## 2. 重要问题：框架正确性与性能

### P-1 红点定向派发仍会调用已 Dispose 的回调（已复核）

- 位置：`Src/frame/notification/RedDotService.cs:45-56, 59-79`；订阅方 `Src/frame/notification/RedDotCmp.cs:100-106`。
- 证据：`IdSubscription.Dispose` 只 `Interlocked.Exchange` 置空自身 `_handler` 并 `list.Remove(h)`；`DispatchToIdSubscribers` 用 `var snapshot = list.ToArray()` 保存的是**裸 `Action<RedDotChangedPayload>`**，循环中无活跃性检查。旧实现走 `EventDispatcher`，`EventListener.Invoke` 每次都会检查 `IsActive`（`Src/frame/mvc/EventListener.cs:69-82`）。
- 影响：同一批红点变化中，先执行的回调若关闭界面并触发 `BindingScope.UnbindAll`，后续已 Dispose 的订阅仍会从快照被调用，对已离树/释放节点写 `Visible` 并执行过期业务回调。
- 修复：列表保存 `IdSubscription` 对象（含活跃状态），派发时按引用遍历并在调用前检查；`Unsubscribe` 按引用移除。可顺带缓存不可变快照数组，避免每次派发 `ToArray`。

### P-2 UI 打开协调器按 VO 引用判定请求所有权，重入同 id 会误清嵌套请求（已复核代码路径）

- 位置：`Src/frame/ui/States/UIOpenStateHandler.cs:41-47, 134-139`；`Src/frame/ui/UIOpenCoordinator.cs:20-28, 47-57, 60-75, 155-159`；`Src/frame/ui/UiManager.cs:345-348`。
- 证据：`EnqueueOpen(vo)` 会移除队列项并在 `ReferenceEquals(_currOpening, vo)` 时置空 `_currOpening` 后重新 `OpenNext()`；外层 Open 回调最终在 `finally` 调用 `ResetCurrentOpening(vo)`，其判断为 `ReferenceEquals(_currOpening, vo)`。重入 `OpenAsync(同 id)` 时新旧请求共享同一个 `UIVo` 与 `PreLoadFlag` 之外的引用，外层收尾会把嵌套新请求的 `_currOpening` 清掉，随后 `OpenNext()` 可能在嵌套请求仍处 PreLoad 时启动队列中下一个界面。
- 另：`_dispatchingOpen` 只有单槽，嵌套 `Pge/Pop`（`UiManager.cs:345-348` 绕过队列同步进入 Load/Open）会覆盖/清掉外层标记，使 `UIOpenCoordinator.cs:70` 的重入保护失效。
- 相关测试 `CallbackReentryPreservesRequest` 未断言 `CurrentOpening`，因此未捕获。
- 修复：以请求代号（如 `PreLoadFlag`/递增 RequestId）校验 finally 清理的所有权；`_dispatchingOpen` 改为集合或栈；`ResetCurrentOpening` 不应按 VO 引用误清更晚请求。

### P-3 `UiManager` 不在场景树内时分帧预加载与超时看门狗永不运行（已复核）

- 位置：`Src/frame/ui/UiManager.cs:161-171, 173-242`；`Src/frame/util/UIResourceLoader.cs:81-96`；`Src/frame/ui/States/UILoadStateHandler.cs:183-186`。
- 证据：`_Process` 是 `_nextLoadFrame` TCS 的唯一完成点，`OpenCoordinator.Tick(delta)`（超时看门狗）也只在 `_Process` 中调用；`Init` 未要求 `IsInsideTree()`。
- 影响：若宿主在把管理器加入场景树之前调用 `OpenAsync`（或节点处理被禁用），且界面声明了多于 `ResourcesPerFrame` 项的 `PreLoadResList`，`OpenAsync` 永不完成，超时兜底也不会触发。重构前加载是同步完成的。
- 修复：`NextLoadFrame` 在 `!IsInsideTree() || !IsProcessing()` 时返回已完成任务（退化为同步加载），或在 `Init`/`OpenAsync` 强制要求已在树内并报错。

### P-4 `GodotMainThreadSyncContext.Uninstall` 与后台 `Send` 存在释放竞态（已复核）

- 位置：`Src/frame/util/GodotMainThreadSyncContext.cs:107-133, 186-212`。
- 证据：`TryEnqueue` 在锁内取出 `_shutdownCts.Token`；`Uninstall` 在锁外交换 CTS 后执行 `shutdownCts.Cancel(); shutdownCts.Dispose();`。后台 `Send` 可能持旧 token 才进入 `mre.Wait(shutdownToken)`，注册/等待已释放 CTS 的 token 可能抛 `ObjectDisposedException`，而调用处只捕获 `OperationCanceledException`。
- 修复：避免在仍有等待者时立即 `Dispose` CTR（引用计数或延迟释放）；至少在 `Send` 中捕获 `ObjectDisposedException` 并转为约定的卸载异常；或改用不可变完成信号。

### P-5 脚本沙箱未隔离 Mod 间共享的 `globalThis` 与内建对象（已复核）

- 位置：`Src/frame/scripting/ModScriptRuntime.cs:18-182, 191, 456-477`。
- 证据：所有 Mod 共用同一个 `ScriptEnv`（单一 `_env`）；沙箱只冻结 `Object/Array/String/Number/Boolean/RegExp.prototype`（`:168-179`），`globalThis` 本身及 `JSON`、`Object/Array` 静态方法、`Function.prototype`、`Error.prototype`、`Promise.prototype` 等均可写；`blockedGlobals` 是黑名单（`:138-151`）。`toPlain` 无数组长度/键数量/总节点上限。
- 影响：任一 Mod 可写入 `globalThis` 或覆写 `JSON.parse`/`Object.keys` 等影响其他 Mod（宿主返回值序列化已使用捕获的 native 函数，但跨 Mod 完整性不成立）；PuerTS 升级新增全局桥接可能漏出黑名单；恶意返回值可造成长时间遍历/内存压力。
- 修复：明确“Mod 互不信任”边界——冻结/锁定关键内建与 `globalThis`，或按 Mod 使用独立 Realm/ScriptEnv；桥接符号改白名单校验；返回值限制长度/键数/总节点数。

### P-6 脚本每次调用重建并序列化 `IntegerFields`（已复核）

- 位置：`Src/domain/scripting/GameScriptCallContext.cs:10-14`；`Src/frame/scripting/ScriptContextFacade.cs:23-25`；`Src/frame/scripting/ModScriptRuntime.cs:78-92, 351-352`。
- 证据：`GameScriptCallContext.IntegerFields` 每次访问 `new Dictionary<string,int>`；`ScriptContextFacade.IntegerFieldsJson => JsonSerializer.Serialize(fields)`；`wrapContext` 每次 Invoke 读取一次，JS 侧再 `JSON.parse` + 展开 + 冻结 + 重建方法闭包。
- 影响：战斗效果脚本每次触发都有新增字典、JSON 字符串、解析与反射序列化分配（旧实现直接读取固定字段属性）。
- 修复：`GameScriptCallContext` 构造时缓存只读字典/预序列化 JSON；`ScriptContextFacade` 缓存 `IntegerFieldsJson` 并复用；或在 facade 上直接暴露标量字段。

### P-7 `ModScriptLoader` 解析路径开销与逻辑瑕疵（子代理结论）

- 位置：`Src/frame/scripting/ModScriptLoader.cs:163-234, 236-300`。
- 证据：`FileExists` 与 `ReadFile` 都调用 `TryResolveModScript`，内部 `File.ResolveLinkTarget` + 逐级 `Directory.ResolveLinkTarget` 到 `scriptsRoot`，每个模块解析可能执行两次完整目录链系统调用；`TryResolveSafeRealPath` 计算的重映射结果（`realPath`/`finalTarget`）在调用方 `:226` 未使用，实际赋值为 `resolvedFull`；`:256` 的 `guard` 达到 64 后静默返回成功，校验不完整。
- 修复：按 `(modId, normalizedPath)` 缓存解析结果并在 `Recreate`/目录重建时失效；合并 `FileExists`/`ReadFile` 的单次解析；使用真实路径返回值；`guard` 耗尽返回 `false` 并记录。

### P-8 其它性能项（已复核 / 子代理结论）

| 位置 | 问题 | 建议 |
|---|---|---|
| `Src/frame/locale/StringsUtil.cs:51-58` | 中文缩写分支每次 `locale.Split('.', 2)[0]` 分配数组与子串（已复核） | 用 `IndexOf('.')`/`AsSpan` 或 `StartsWith/EndsWith` 组合 |
| `Src/frame/condition/ConditionRegistry.cs:38-57` | 每次叶子求值 `lock(_gate)`，注册表只在启动期写入 | 写入时复制不可变字典并 `Volatile.Write`，读取无锁快照（既有问题，因新增零分配 `Pass` 更值得处理） |
| `Src/frame/mvc/BaseController.cs:31-32` | 每次 Dispose 无条件 `GlobalEvents.Bus.OffCaller(this)` 全量扫描 | 先判断 `HasCaller(this)` 或只清理自身 callerMap |
| `Src/frame/notification/RedDotGraph.cs:613` | `node.Children.Any(static c => c.Active)` 分配枚举器 | 改 `for` 循环 |
| `Src/frame/ui/BindingScopeEvents.cs:141-174`、`Base/BaseCmp.cs:101-105` | 每次 `InitEvent` 分配 `Node[]` 扫子树，且 owner/bus 未变化也调用 `OnOwnerRebind` | 复用缓冲/扁平化收集；仅在 owner/bus 变化时触发；无装饰器子树剪枝 |

---

## 3. 重要问题：框架纯净度与可迁移性

### B-3 框架内残留项目专属标识（已复核）

| 位置 | 证据 | 影响 |
|---|---|---|
| `Src/frame/ui/UIRuntimeRegistry.cs:224`（及 `:192` 注释） | 校验错误文案硬编码 `未在 FeatureModCatalog 登记`，而 `FeatureModCatalog` 是 `Src/mod/FeatureModCatalog.cs` 的业务类型；方法实际接收通用 `knownOwnerModIds` | 新宿主报错指向不存在的类，框架日志被业务命名反向塑造 |
| `Src/frame/scripting/ModScriptRuntime.cs:467` | `env.Eval<ScriptObject>(SandboxInitScript, "kemo_script_sandbox.js")` | 品牌字符串随 Frame.Scripting 迁出，出现在脚本源/错误定位 |
| `Src/frame/content/ModSkipReason.cs:11-12` | `RebuildRejected` 注释直接绑定 `Run`、`ContentModPipeline.Rebuild`、内容 Mod 规格 §5；仅 domain `ContentModPipeline.cs:61+` 使用 | 框架枚举词汇被业务编排需求塑造 |

修复：改为通用措辞（如“未在已装配功能 Mod 清单登记”）、脚本名改中性（如 `mod_script_sandbox.js`）、`RebuildRejected` 保留通用语义（“宿主策略拒绝本次重建”）并把细节说明留在 domain；同时把这些词加入框架纯净化断言。

### B-4 `LayerBoundaryTests` 守门范围不足（已复核）

- 位置：`Tests/kemo_card.Ui.Tests/Core/LayerBoundaryTests.cs:9-93`。
- 缺陷：
  1. 只枚举 `*.cs`（约 65 行）做正则匹配，不检查 `*.csproj` / `*.props` / `*.targets`：在 `Frame.Core.csproj`、`Frame.Scripting.csproj`、`Frame.Luban.csproj`、`Frame.Godot.props` 中加入 `ProjectReference` 到 Domain/Mod、`Compile Include="../../domain/..."` 或 `PackageReference Include="GodotSharp"` 均不会被发现；
  2. 程序集引用检查只覆盖 Frame.Core（白名单 `System*`/`netstandard`）与 Frame.Scripting（黑名单仅 `GodotSharp`、`kemo_card`、`Frame.Luban`），两者标准不一致，Frame.Luban 完全未检查；且脚本黑名单方式无法拦住新的业务程序集或 Godot 包装包；
  3. 文本正则只匹配 `KemoCard.Domain`/`KemoCard.Mod` 字面量，不覆盖 `Domain.X` 相对引用、字符串/反射构造、`.props`/`.tscn`/`res://Src/mod` 路径；
  4. `Framework_does_not_reintroduce_game_specific_contracts` 仅 6 个符号的黑名单，未覆盖本轮迁出的 `ContentModPipeline`、`PresentationSettings`、`ConditionDomains`、`SoundCues`、`UiCombatAudioSynth`、`IContentModLogger`、`ModStartupContext`、`FeatureModCatalog`、`kemo_script_sandbox`；
  5. Domain 侧只扫 `KemoCard.Mod`，不查 `res://Src/mod/` 或 mod 程序集引用；`Src/fixed` 无反向依赖检查；
  6. 无任何断言保证“每个 `Src/frame/*.cs` 恰好被一个构建目标编译”（当前 154 个文件实测无漏无重，但新增子目录/文件会静默漏编且测试全绿）。
- 修复：
  - 解析 XML 校验所有框架 csproj/props 的 `ProjectReference`/`PackageReference`/`Compile Include`，断言不依赖 Domain/Mod/Godot，并做编译文件集合精确分区/无交集检查；
  - Luban 与 Scripting 采用与 Core 同标准白名单（Scripting 允许 `System*`、`netstandard`、`Frame.Core`、`Puerts*`；Luban 允许 `System*`、`netstandard`）；
  - 文本扫描扩展到 `.props`/`.csproj`/`.tscn`/`.gdshader` 的 `res://Src/(mod|domain)` 与迁出符号；
  - 修正注释跳过规则，说明 `LubanGenerated` 跳过理由。

### B-5 编译装配的静默漏编与宿主前提（子代理结论）

- 位置与证据：
  - `Src/frame/build/Core/Frame.Core.csproj:9-14`、`Scripting/Frame.Scripting.csproj:10`、`Luban/Frame.Luban.csproj:8` 使用非递归 glob（`condition/*.cs` 等），`util/` 仅显式包含 `BoolVal.cs`；`Frame.Godot.props:5-7` 对非 `ui` 文件逐个白名单。新增子目录或 `util/` 下新文件会**静默无人编译**；在 `audio/display/locale/notification` 下新增 Godot 适配文件会被 Core 的 `dir/*.cs` 自动拉入而编译失败（较响，但需同时改两处）。
  - `Frame.Godot.props` 未声明 `ImplicitUsings`/`Nullable` 前提；`Src/frame/ui/**` 大量依赖隐式 using（如 `UiManager.cs:1-9, 18, 44` 未显式 using `System`/`System.Threading.Tasks`/集合），新宿主若关闭 `ImplicitUsings` 会大量 CS0246。
  - 源生成器硬编码：`Src/frame/mvc/Generators/KemoCard.Mvc.Generators/EventTableGenerator.cs:11, 20-23, 29+` 命名空间 `KemoCard.Mvc.Generators`、`MvcNamespace = "KemoCard.Frame.Mvc"`、诊断 Category `KemoCard.Mvc`；`Frame.Godot.props:11` 按 `KemoCard.Mvc.Generators` 路径引用分析器。重命名命名空间/目录会导致生成器静默不输出且无诊断。
  - 内嵌资源前缀两处硬编码：`ModScriptLoader.cs:7` 的 `EmbeddedPrefix = "PuertsJs."` 与 `Frame.Scripting.csproj:14` 的 `LogicalName="PuertsJs.%(Filename)%(Extension)"`（当前一致，改名一处即断）；`ModScriptLoaderTests` 通过。
  - 迁移前提：必须保留 `Src/frame` 内部相对目录布局（`Frame.Godot.props`、各 csproj 均用相对 `../..` 引用）；`FrameSmoke` 证明不含 `Directory.Build.targets` 也可独立构建，但仓库测试依赖其 `InternalsVisibleTo`（按 `MSBuildProjectName` 匹配 `Frame.Core`/`Frame.Scripting`）。
  - `FrameScripting`/`FrameLuban`/`FrameEventGenerator` 开关对含 `Src/domain`/`Src/mod` 的本宿主实际不可关闭（`ModScriptResultParser.cs:6` 依赖 Puerts、`ContentModLoader.cs:89-125` 依赖 Luban/生成表），仅对纯框架宿主可关闭。
- 修复：
  - Core 改为递归 glob（`condition/**/*.cs` 等）并用显式 `Exclude` 排除 Godot 适配与特殊子项目；props 对适配文件按目录规则声明或提供清单；增加编译覆盖校验；
  - 在 props 中启用 `ImplicitUsings`（或给 Godot 层补显式 using）并在文档写明 `Nullable` 要求；
  - 生成器命名空间/诊断前缀改为可配置（或明确文档化为固定约定）；`EmbeddedPrefix` 与 csproj `LogicalName` 抽为共享 MSBuild 属性或常量；
  - 迁移文档写明：目录相对布局不可打散、命名空间固定约定、可选开关仅适用于纯框架宿主、测试与 IVT 的耦合。

### C-1 框架保留业务表现工具 `PresentationAnimList`（子代理结论，2 份报告交叉命中）

- 位置：`Src/frame/content/PresentationAnimList.cs:1-26`（被 `Frame.Core.csproj:9` 的 `../../content/*.cs` 编入）。
- 证据：唯一生产使用方为 `Src/mod/global/Ui/Comp/CharacterPresenter.cs:367`；同批 `PortraitResolver` 已迁 `Src/domain/content/PortraitResolver.cs`。方法本身是通用白名单过滤，但命名与参数（`framesAnims`/`whitelist`）及调用场景均为角色展示策略，不属于 AGENT §2 的框架职责。
- 修复：迁到 `Src/domain/presentation/`（或与 `PortraitResolver` 同侧），同步更新 `PresentationAnimListTests` 的 using。

### C-2 显示/音频项目预设与默认总线仍在框架（子代理结论，2 份报告交叉命中）

- 位置：
  - `Src/frame/display/ResolutionRegistry.cs:76-84`（内置 `1280x720/1920x1080/2560x1440/3840x2160`，默认 `1920x1080` 不可覆盖，且生产静态构造调用 `ResetToBuiltinsForTests()`）；
  - `Src/frame/display/DisplayOptionRegistries.cs:15-33`（`MaxFpsRegistry` 内置 30..240，无 `Register/Configure`；`MaxFpsEntry.LabelKey` 恒 null）；
  - `Src/frame/display/DisplaySettingKeys.cs:9-12`（默认分辨率、`MaxFps=60`、`VSync=true`、确认超时 10s）；
  - `Src/frame/audio/SoundBus.cs:5-12`（三条总线 `Master/Sound/SFX` 常量与 `NameOf`）、`Src/frame/audio/AudioSettingKeys.cs:5-9`、`Src/frame/audio/SoundManager.cs:13`（`res://default_bus_layout.tres`，仅用于告警文案）、`AudioBusRegistry.cs:9-12`（`Default` 无翻译键，且与宿主 `Src/domain/presentation/GamePresentationDefaults.cs:13-18` 的 `Audio` 重复定义）。
- 背景：`WindowModeRegistry` 与 `GamePresentationDefaults.Audio` 已迁 domain，但上述预设仍留在 frame，分层不一致。
- 修复：项目预设与默认值迁到 `Src/domain/presentation/`；frame 只保留通用注册表/解析器/注入接口（如 `AudioBusRegistry` 由宿主注入；`MaxFpsRegistry` 提供 `Configure`）；`SoundManager` 允许注入布局路径或去掉硬编码路径，只提示“检查项目音频总线布局”；删除/收口 `SoundBus.Count/NameOf`、`SetCueSynth` 等死代码。

### C-3 UI 框架的归属与路由契约（子代理结论）

- 位置：`Src/frame/ui/UIRuntimeRegistry.cs:20-32, 192, 224`、`UIRegistration.cs:15`、`UIVo.cs:61`、`UiManager.cs:583-590, 905-910`、`IUiFacadeProvider.cs:8-10`。
- 证据：`UIRuntimeEntry` 必填非空 `OwnerModId`、`Id`、`Dir`，场景路径固定 `res://{Dir}/{Id}.tscn`；非 Mod 架构的新项目也需为每个 UI 填归属标签并遵守目录/扩展名约定；`IUiFacadeProvider` 注释直接以 `Run`、`AppRoot.Services` 为例。
- 修复：将 `OwnerModId` 文档化为“归属标签”并评估空值/跳过校验的过渡方案；路由解析抽为可注入 `Func<string,string>` 或配置 `SceneRoot`/`SceneExtension`（默认保持现状）；`UiManager.cs:399-401` 硬编码的 `"pgeId"` 载荷键提为常量；框架注释改为中性（见 C-4）。

### C-4 框架注释与归类问题（子代理结论）

- 注释/XML cref 带业务术语或宿主类型（不影响运行，但迁移后误导，且开启 `GenerateDocumentationFile` 时会产生 CS1574 类警告）：

| 位置 | 残留内容 |
|---|---|
| `Src/frame/ui/UILayerManager.cs:14-15` | 战斗窗口弹珠主盘 z-index 10 |
| `Src/frame/ui/FitScaleBox.cs:10-16` | 战斗界面 1360×752、战斗中动态增删敌人 |
| `Src/frame/ui/UiJuice.cs:6-7, 102, 132, 189` | 100bcards.com、充能球入队/触发闪光 |
| `Src/frame/ui/IUiFacadeProvider.cs:7-10` | `Run` 这类 Mod、`AppRoot.Services`、ui-mod-binding 规格 |
| `Src/frame/ui/UiManager.cs:55, 84, 217, 583-588, 905-909` | 功能 Mod、暂停菜单/存档确认、Run 结束时销毁界面、规格 §5.3 |
| `Src/frame/ui/BindingScopeSignals.cs:10-11` | `BaseKemoButton`、`VirtualList`、`KeywordTipService` |
| `Src/frame/ui/BindingScope.cs:12, 15`、`UIVo.cs:18`、`UIRegistration.cs:9-14`、`Base/BaseWin.cs:17`、`BaseUI.cs:8, 80`、`BaseMask.cs:11, 23`、`BaseCmp.cs:49, 82`、`UIOpenOpt.cs:128` | 规格号、`FeatureModCatalog`、`AppRoot.Services`、`RunController`、`QuickLoad` |
| `Src/frame/mvc/EventSubscribeAttribute.cs:4, 9, 17-20` | `TS IEvtVo`、`ERunEvent.RunPhaseChanged` 示例、cref 指向 Core 外的 `BaseUI/BaseMask/BindingScope` |
| `Src/frame/notification/RedDotService.cs:89` | cref 指向宿主程序集 `RedDotCmp` |
| `Src/frame/content/ContentModBootstrap.cs:16-18` | “新增角色/卡牌/翻译……”、`ModStartupContext.ForceContentModRefresh` |
| `Src/frame/content/ModSkipReason.cs:11`、`Src/frame/scripting/HostRng.cs:30`、`ScriptContextFacade.cs:53`、`condition/ConditionParser.cs:90`、`audio/AudioBusRegistry.cs:6`、`util/UIResourceLoader.cs:18` | Run/跨回合/jsenv-mod-scripting 规格/存档静音位/主菜单等 |

- 其他：
  - `Src/frame/util/GodotMainThreadSyncContext.cs` 不含任何 Godot 类型（已复核，仅 `System.*` 与 `KemoCard.Frame.Logging`），却放在 Godot props 白名单而非 Core，无法在纯 .NET 下独立测试；建议移入 Core 或明确注释其定位。
  - `Src/frame/scripting/HostRng.cs` 编入 Core 却使用 `KemoCard.Frame.Scripting` 命名空间，可选模块语义混入 Core；建议更名/移位。
  - `Src/fixed/godot/BundledContentModStager.cs`（硬编码 `res://Config/mods`、`user://bundled_content_mods`）与 `GodotContentModTranslationLoader.cs` 承载内容 Mod 项目专属约定，与 AGENT §2“fixed 仅引擎补丁”定义不符；`Src/domain/content/GodotContentModLogger.cs` 名为 Godot 但无 Godot 依赖（仅 `IAppLog`），建议改名。
  - `Src/frame/content/PresentationSettings` 已移 domain 但 `ContentModBootstrap` 等引用说明仍残留（见上表）。
  - `Src/frame/ui/Def/UIConsts.cs:4-6` 注释“加载本身是同步的”已过时（现为分帧预加载）。
  - 死代码：`SoundBus.Count/NameOf`（`SoundBus.cs:8, 15-23`）、`SoundManager.SetCueSynth`（`:82`）、`AttributeAggregator.ResetConsumed`（`Src/frame/gas/AttributeAggregator.cs:43-48`）、`MaxFpsEntry.LabelKey`；无显式使用。

---

## 4. 业务侧问题（domain / mod / 配置 / 文档 / 测试）

### D-1 校验器与领域工具

| 位置 | 问题 | 建议 |
|---|---|---|
| `Src/domain/content/validation/ContentDefinitionValidator.CardsAndSkills.cs:107-109, 166-167` | `ValidateSkillActions` 已对 `SummonEnemy` 调 `ValidateSummonParams`，`ValidateSkillActionKindParams` 内又调一次 → 同一非法动作产出重复 `ContentDefinitionValidationError`（已复核） | 删除循环开头特判，统一由 `ValidateSkillActionKindParams` 处理 |
| `Src/domain/content/GameDefinitionRegistry.cs:136-150` | `IContentLookup.Contains` 用 `Enum.TryParse`，接受 `"1"`、`"Character,Enemy"` 等数字/组合串（子代理结论） | 复用 `FlagsEnumJsonConverter` 的 `StrictEnumNames.TryParse` 或显式 switch |
| `Src/domain/content/validation/ContentDefinitionValidator.cs:59-66` | 充能球类型 XML 注释错挂在 `ValidateReferenceCycles` 上（实际在 `ContentDefinitionValidator.Entities.cs:13` `ValidateOrbTypes`） | 注释移回对应方法 |
| `Src/domain/scripting/ModScriptInvokers.cs:11-14, 47-50, 83-86, 119-122` | 四个调用器构造器保留未使用的 `GameDefinitionRegistry` 参数（仅 `ThrowIfNull`）（子代理结论） | 移除参数并同步 `ModFactory`/测试 |
| `Src/domain/scripting/PuertsContentEffectScriptHost.cs:73-82, 92-98` | `ResetCounters` 全仓无调用；`_invocationCounters.Count >= 4096` 时整表清空（含当前 run 已用 key）可能破坏同种子可复现（子代理结论） | 接入读档/重开路径，或按 `RunIdentity` 淘汰/LRU |

### D-2 `CombatWin` 在 UI 层重算规则（子代理结论）

- 位置：`Src/mod/run/Ui/Combat/CombatWin.cs:1730-1738`。
- 证据：UI 按 `LastPlayedCardCost` 推导 `eff == prevCost + 1` 作为 Crescendo 联动色、`eff < card.Cost` 作为减费色，与 `simulation` 内部规则并列。
- 建议：由 `CombatSimulation`/query 暴露每张手牌的联动/减费标记或颜色语义，UI 只消费结果（符合“界面不得重算战斗规则”）。

### D-3 提交通用卫生（子代理结论）

- 本次重构工作区夹带了与拆分无关的数值平衡改动：`Config/Luban/Data/{battles,buffs,enemies,skills}.xlsx`、对应 `tb*.json`、`strings.csv` + 两个 `.translation`、`Doc/superpowers/specs/2026-07-21-combat-system-design.md:47,55,65`。数值经核验自洽（初启的兄弟、森林黑熊、发现不死恶灵等 HP/攻防、技能伤害、减攻 Debuff 等），但建议拆成独立提交或在提交说明中显式列出，避免削弱架构重构的可审阅性与可回滚性。
- `Config/Luban/gen.ps1` 第 1 行意外新增 UTF-8 BOM（`EF BB BF`，HEAD 无 BOM），属 diff 噪声，建议移除。
- 另：`Config/Luban/README.md:39-42` 与 `.gitignore:9`（`**/bin/` 忽略）矛盾（README 要求提交二进制表，实际 `Config/mods/base-game/content/tables/bin/*.bytes` 不在 Git 中），属既有问题，建议一并澄清。

### D-4 过期文档（已复核 + 子代理结论）

| 位置 | 过期内容 | 应为 |
|---|---|---|
| `Config/Luban/README.md:21` | `Src/frame/content/LubanGenerated/Json` 与 `Bin`（已复核） | `Src/domain/content/LubanGenerated/...`（与 B-1 一起修） |
| `Doc/superpowers/specs/2026-07-21-combat-system-design.md:341, 743` | `Src/frame/content/definitions/DamageTypeSpec.cs` | `Src/domain/content/definitions/DamageTypeSpec.cs` |
| `Doc/superpowers/specs/2026-05-15-ui-manager-design.md:818, 959` | “frame 级 `IPersistentCondContext` 提供者”（同文 818 行已改为 “domain 级共享数据”，自相矛盾） | 改为 domain 级/共享 |
| `Doc/AGENT.md:77` | 第 6 行把“条件判断（Persistent/Combat 双域）、Mod 脚本运行时（PuerTS）”整体归在 `Src/frame` | 与同文 96、103 行一致，拆为 frame + domain |
| `Doc/superpowers/specs/2026-05-17-content-mod-manager-design.md` | `Src/frame/content/definitions/CardStatBlockDto.cs` | `Src/domain/content/definitions/...` |
| `Doc/superpowers/specs/2026-09-21-global-mod-design.md` | `Src/frame/gas/AttributeContributionMapper.cs` | `Src/domain/gas/...` |
| `Doc/race-design-reference.md` | `Src/frame/content/definitions/ContentEnums.cs` | `Src/domain/content/definitions/...` |

> 归档目录 `Doc/archive/**` 的历史文档可不改。

### D-5 新增测试质量与健壮性（子代理结论）

- `Tests/kemo_card.Ui.Tests/Ui/MvcAndRedDotHardeningTests.cs:114-142`：`RedDotService_unregister_mid_broadcast_does_not_double_emit_deleted_node` 在 `Configure()` 的 Clear 广播中调用 `UnregisterNode("b")`，但 `RedDotGraph.Clear()`（`Src/frame/notification/RedDotGraph.cs:49-66`）广播前已 `_nodes.Clear()`，回调里的注销是 no-op；测试未覆盖真正的“节点仍在注册表中、广播中途注销”分支。建议改造成在 `Refresh` 传播中由回调注销另一节点，或改名以匹配实际覆盖。
- `Tests/kemo_card.Ui.Tests/Scripting/ModScriptSandboxTests.cs:207-220`：`Process.Start("cmd.exe", "/c mklink /J ...")` 后只 `WaitForExit(5000)` 即读 `ExitCode`，超时会抛 `InvalidOperationException` 而非 `Assert.Ignore`；建议先判断 `HasExited` 并 `Kill`，`finally` 清理 junction。本机实跑通过（未 Skip）。
- 共享静态状态未标串行：`MvcAndRedDotHardeningTests.cs:18-226`（`GlobalEvents.Bus`、`RedDotService`）、`Core/FrameRegressionTests.cs:108-118`（`PresentationSettings.CombatSpeedScale`）、`Ui/FrameworkHardeningTests.cs`（`SynchronizationContext.Current`）、`Content/ValidatorAndUtilsHardeningTests.cs:177-180`（`AppLog`）。当前未启用并行无碍，建议加 `[NonParallelizable]` 或串行集合。
- `Tests/FrameSmoke/run.ps1:1-2`：`#Requires -Version 7.0` 且依赖 `[IO.Path]::GetRelativePath`；`Doc/AGENT.md:124-127` 的 `$godot = "../../Godot..."` 依赖从仓库根执行未注明；脚本未像 headless 脚本那样处理 `$PSNativeCommandUseErrorActionPreference`，在 PS 7.3+ 特定偏好下 Godot stderr 可能误终止成功用例。建议文档写明“仓库根执行 + 需 pwsh 7”，并补齐错误偏好处理。
- 正向确认：新增 8 个测试文件（`LayerBoundaryTests`、`FrameRegressionTests`、`ValidatorAndUtilsHardeningTests`、`GasHardeningTests`、`ModScriptSandboxTests`、`FrameworkHardeningTests`、`MvcAndRedDotHardeningTests`、`ModScriptRuntimeTests` 改动）共 63 个过滤用例全部通过，断言针对真实行为（短路调用次数、零分配、标签重算重入、max stack 替换 Spec、沙箱跨 Mod/上下文撤销/toJSON 篡改、SyncContext 卸载续体转交、状态机异常重入、UIRegistry 冲突清理等），无恒真/空跑；`ModScriptLoader_rejects_parent_directory_junction_escape` 实跑通过。

### D-6 格式与清理项（子代理结论）

- `Src/frame/ui/Base/BaseCmp.cs` 工作区为 CRLF，与 `.editorconfig` 的 `end_of_line = lf` 冲突（`git diff` 逐行告警）；其余改动/新增文件为 LF、无 tab、无 BOM（除 `gen.ps1` 见 D-3）。
- 孤儿文件/空目录：`Src/frame/ui/Base/IUILifecycleInvoker.cs.uid`（已删除脚本的 .uid，被忽略不在索引）；空目录 `Src/frame/gas/Executions`、`Src/frame/gas/Magnitude`、`Src/frame/ui/Shaders`；单层 `Src/domain/content/LubanGenerated/{Json,Bin}` 下的过期 `.cs.uid`。
- 未跟踪的新文件（需在提交时纳入）：`Src/frame/build/**`、`Src/frame/Frame.Godot.props`、`Src/frame/mvc/{EventKey,EventListener}.cs`、`Src/frame/notification/RedDotGraph.cs`、`Src/frame/scripting/IContentLookup.cs`、`Src/frame/audio/IAudioCueSynth.cs`、`Src/frame/ui/Base/{IMaskLifecycleInvoker,IWindowLifecycleInvoker}.cs`、`Src/domain/presentation/**`（含 `Shaders/*.gdshader.uid`）、`Src/domain/content/validation/**`、`Src/domain/gas/GameplayTagExtensions.cs`、`Src/domain/scripting/GameScriptCallContext.cs`、`Src/domain/condition/{ConditionRefs,IPersistentCondContext}.cs`、`Directory.Build.targets`、`Tests/FrameSmoke/**`、7 个新增测试文件，以及 `Src/mod/**` 的业务新增文件（`CardShellFx.gdshader(.uid)`、`CrescendoMeterCmp.cs/.tscn`、`PhaseBannerRibbon.gdshader(.uid)`）。
- 一致性说明：`Doc/AGENT.md` “不创建 `.uid` 文件（引擎自动生成）”与仓库已跟踪 200 个 `.uid` 的现状存在张力，提交前确认新增 `.gdshader.uid` 的处理方式。

### D-7 其他（子代理结论）

- `Src/frame/locale/LocaleRegistry.cs:12-15`：无内置项时 `DefaultLanguage` 回退 `CultureInfo.CurrentUICulture.Name`（如 `zh-CN`），与翻译键 `zh_CN` 不一致；`LocaleSettingsApplier` 在 `TryGet` 失败后仍把该名称传给 `TranslationServer.SetLocale`。建议空表时给出明确错误或要求宿主先 `Configure`。
- `Src/frame/display/DisplaySettingsParser.cs:27-40` 与 `WindowModeIds` 重复维护大小写比较，建议收口。
- `Src/frame/notification/RedDotService.cs:89` 注释 cref `RedDotCmp` 指向宿主程序集；`EventSubscribeAttribute.cs:17-20`、`BindingScope.cs:15` 同类（见 C-4）。
- `Src/domain/content/ModContentBundle`、`ModDefinitionsBundle` 等迁移文件只改了命名空间，未发现夹带逻辑改动；`BuffContainer.Remove` 删除显式 `Aggregator.RecalculateAll()` 与 `AttributeAggregator.RemoveModifiersForHandle(..., recalculate: true)` 新默认语义配套；`HostRng.RunSeed -> Seed` 改名已全量更新；`RunStorySelectService` 改用 `ConditionEvaluator.Pass`；`Src/mod` 其余 diff 主要是 using/命名空间与 UI 表现功能，未发现明显行为回退。
- `Src/typescript/` 无改动。
- `kemo_card.sln` 工程/GUID/嵌套有效；`FrameSmoke` 为脚本生成临时工程，不纳入 sln 合理。

---

## 5. 修复优先级路线

### 第一批：阻断与正确性回归（建议立即处理）

1. **Luban（B-1）**：上移 `LubanGenerated/LubanGenerated/{Json,Bin}`，删除过期 `.cs.uid` 与内层目录；更新 `Config/Luban/README.md:21`；加重复类型防回归检查。
2. **同步环检测（B-2）**：修正 `HasRateLimitGuard` 键名为 `oncePerWave`/`oncePerCombat`；`removeEffectsWithTags` 恢复前缀匹配；`DispelDebuffs` 纳入 debuff GE 的 remove 钩子；恢复 `TryTagList` 对 `JsonElement` 元素处理；补对应单测。
3. **框架生命周期/并发（P-1 ~ P-4）**：`RedDotService` 派发检查订阅活跃性；`UIOpenCoordinator` 请求所有权改用请求代号、`_dispatchingOpen` 改栈/集合；`UiManager` 不在树内退化同步加载；`SyncContext` 卸载竞态修复。
4. **框架内业务标识（B-3）**：清理 `FeatureModCatalog` 文案、`kemo_script_sandbox.js`、`ModSkipReason.RebuildRejected` 语义；补进边界测试关键字。

### 第二批：框架纯净度与可迁移性

5. **迁移业务工具与预设（C-1、C-2）**：`PresentationAnimList` 迁 domain；显示/音频预设、默认总线布局迁 domain 或做成可注入默认；消除 `AudioBusRegistry.Default` 与 `GamePresentationDefaults.Audio` 重复。
6. **守卫加固（B-4、B-5）**：`LayerBoundaryTests` 覆盖 csproj/props、Luban/Scripting 白名单、编译覆盖矩阵、`res://Src/mod|domain` 与迁出符号；Core 改递归 glob；props 声明/补 `ImplicitUsings`；生成器命名空间与 `EmbeddedPrefix` 去硬编码或文档化。
7. **注释与归类清理（C-3、C-4）**：中性化框架注释与 XML cref；`GodotMainThreadSyncContext`、`HostRng` 归位；明确 `fixed` 中内容 Mod 适配的归类；`DisplaySettingsParser`/`WindowModeIds` 收口；死代码清理。

### 第三批：性能与业务卫生

8. **性能（P-6 ~ P-8）**：`IntegerFields` 预序列化缓存；`ModScriptLoader` 解析缓存与真实路径返回；`StringsUtil` 去 `Split`；`ConditionRegistry` 无锁快照；`BaseController.Dispose` 快速路径；`RedDotGraph`/`BindingScopeEvents` 小分配；`ModScriptRuntime` 隔离边界与 `toPlain` 限额。
9. **业务与测试（D-1 ~ D-5）**：`SummonEnemy` 去重复校验；`IContentLookup` 严格枚举解析；`ModScriptInvokers` 去死参数；`PuertsContentEffectScriptHost.ResetCounters` 接线或淘汰策略；`CombatWin` 规则交还模拟层；红点加固测试改造、junction 超时与并行标注、FrameSmoke 脚本健壮性。
10. **提交与文档（D-3、D-4、D-6）**：拆分数值平衡改动为独立提交；去 `gen.ps1` BOM；更新过期规格/AGENT/README 路径；统一 LF；删除孤儿 uid/空目录；确认新增 `.gdshader.uid` 与未跟踪文件纳入提交。

---

## 6. 可迁移性总评

- **依赖与构建层面**：`Frame.Core` / `Frame.Luban` / `Frame.Scripting` 是真正的独立纯 .NET 程序集；Godot 适配层通过 `Frame.Godot.props` 随宿主编译；整树复制到空 Godot 4.7 Mono 项目可构建并跑通 UI 冒烟。没有发现必须留在原宿主的硬编码编译依赖。
- **距离“干净可迁移”的剩余差距**：
  1. 项目专属标识/预设仍散落在 `Src/frame`（`FeatureModCatalog`、`kemo_script_sandbox.js`、`PresentationAnimList`、显示与音频默认值、注释中的 Run/Combat/规格号）；
  2. 编译白名单与边界测试存在静默漏编/漏检面，迁移或新增文件时缺少自动保障；
  3. 宿主集成契约（`ImplicitUsings`、目录相对布局、命名空间固定约定、`OwnerModId` 与 `res://{Dir}/{Id}.tscn`、默认总线布局）尚未文档化/配置化；
  4. 本次重构夹带的若干框架正确性/性能回归需先清理。

## 附录：审阅分工与关键验证命令

| 子代理 | 范围 | 主要产出 |
|---|---|---|
| 框架边界与纯净度 | `Src/frame` 依赖方向、业务渗透、`Frame.Godot.props`/csproj 装配、`LayerBoundaryTests` 有效性 | B-1、B-3、B-4、B-5、C-1、C-4 |
| 框架性能与代码质量 | `Src/frame` 修改/新增文件热路径、生命周期、并发、分配 | P-1 ~ P-8、C-3、B-5（兼容性部分） |
| domain 与 mod 改动 | `Src/domain`、`Src/mod`、`Src/fixed`、`Src/typescript` 迁移完整性与逻辑 diff | B-1、B-2、C-2、D-1、D-2 |
| 工具链/配置与实测 | `kemo_card.csproj/sln`、props、`Directory.Build.targets`、`Config/Luban`、`Config/mods`、`Doc`、新增测试；执行构建/测试/冒烟 | 0.2 验证基线、B-1、B-5、D-3、D-4、D-5、D-6 |
| 框架独立可迁移性 | 整树复制到空 Godot 项目的独立构建与运行、硬编码标识/路径、公共 API 边界 | B-3、B-5、C-2、C-3、C-4、D-7 |

```bash
# 构建
dotnet build Src/frame/build/Core/Frame.Core.csproj --nologo -v q
dotnet build Src/frame/build/Luban/Frame.Luban.csproj --nologo -v q
dotnet build Src/frame/build/Scripting/Frame.Scripting.csproj --nologo -v q
dotnet build kemo_card.csproj --nologo -v q
dotnet build kemo_card.sln --no-restore --nologo -v q

# 测试
DOTNET_CLI_UI_LANGUAGE=en VSLANG=1033 dotnet test Tests/kemo_card.Ui.Tests/kemo_card.Ui.Tests.csproj --nologo -v q

# 冒烟（需 PowerShell 7 与从仓库根执行）
./Tests/FrameSmoke/run.ps1 -GodotPath ../../Godot_v4.7.2-stable_mono_win64_console.exe
./Tests/kemo_card.Ui.Headless/run.ps1 -GodotPath ../../Godot_v4.7.2-stable_mono_win64_console.exe
```
