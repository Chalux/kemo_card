# kemo_card — Agent 速查

> 项目地图与**项目级规则唯一权威**。玩法与框架细节以 §4 规格为准，本文不复制规格正文。
> 新增或修改项目约定：直接改本文，不要往 `.cursor/rules/` 堆叠重复规则。

**最后修订**：2026-12-27（框架拆分清账、活规格同步与文档归档）

---

## 1. 产品一句话

Godot 4.7 Mono（纯 C#）单机卡牌 Roguelike：玩家指挥三名出战角色即时出牌。

---

## 2. 目录地图

| 路径 | 用途 |
|------|------|
| `Src/frame/` | 纯通用框架：UI、内容 Mod 发现/暂存/激活、属性聚合/标签底座、音频播放引擎、日志、MVC 事件、红点、通用条件引擎、PuerTS 脚本宿主、状态机、`util`（仅 Godot 适配代码可引用 Godot；**不得**依赖 `Src/domain/` 或 `Src/mod/`） |
| `Src/domain/` | 游戏共享领域层：内容 DTO/校验/Luban 生成表/随包暂存与翻译加载（`content/`，校验器在 `content/validation/`）、条件域与引用（`condition/`）、项目表现策略（`presentation/`）、GAS 能力系统与伤害执行（`gas/`）、脚本调用器与结果解析（`scripting/`）、业务音效线索与程序合成（`audio/`）（**不得**依赖 `Src/mod/`） |
| `Src/mod/` | 业务：`combat` / `run` / `global`；新增文件不确定时优先放此处 |
| `Src/fixed/` | 引擎补丁 / Godot workaround（`Localization`、`GodotAppLog` 等） |
| `Src/typescript/` | PuerTS TS 工程：构建脚本 + agent builtins（`src/builtins/`）；**mod 脚本源不在此** |
| `Src/MainRoot.cs` | 启动：日志 / 音频 / UI / 红点 / Bootstrap → 打开菜单 |
| `Resource/` | 贴图、音频、场景资源、`Locale/strings.csv`、主题资源等 |
| `Config/` | 配置与打包；**内容定义源**在 `Config/Luban/`（`Defines/schema.xml` + `Data/*.xlsx`，Luban 导出到 mod 的 `content/tables/json`（开发）与 `content/tables/bin`（打包））；**mod 自包含**：`content/` 定义、`translations/`、`scripts-src/`（TS 源）、`scripts/`（esbuild 产物，随仓库提交） |
| `Doc/` | 文档：本文、`INDEX.md`、活规格、`guides/` 新手导读、归档 |
| `Tests/` | 单元/集成测试（`kemo_card.Ui.Tests`）、无头回归（`kemo_card.Ui.Headless`）、框架独立迁移冒烟（`FrameSmoke`） |
| `.cursor/rules/` | 仅保留指向本文的薄指针 |
| `.cursor/skills/` | 项目 Agent skills |

依赖方向：**`mod` → `domain` → `frame` / `fixed`**，禁止反向。`fixed` 仅引擎补丁；跨项目通用运行时放 `frame`，游戏共享定义与规则放 `domain`（由 `LayerBoundaryTests` 守卫）。

---

## 3. 硬性约定

- **语言**：游戏本体只写 **C#**，不写 GDScript。布局用 Godot 场景编辑器，代码只写逻辑。
- **UI 预制体与动态列表**：
  - 重复元素（列表/网格/槽位/行项/地图分支）**严禁**在 `.tscn` 中手动摆放多个相同预制体或编号节点（`Slot0..N`、`Hand0..9`、`Branch0/1`）；一律导出 `[Export] PackedScene` 模板，用 `UiNodePool<T>`（常规列表，池内节点留在容器树内 `Visible = false` 复用）或 `VirtualList`（长列表）按需实例化。
  - 业务 UI 节点树与层（含 Toast/提示层）必须用存盘 `.tscn` 预制体经 `[Export] PackedScene` 引用；**禁止**在业务 C# 里 `new Control/VBoxContainer/Label` 拼界面，禁止 `[editable path]` + `index="N"` 破坏预制体封装。
  - UI 内容必须**数据驱动**：数量与选项由运行时数据/服务/注册表决定，**不得**写死队伍人数、手牌数、消耗品槽位、充能球容量、地图分支/步数、费用上限或与页签顺序耦合的数组索引；`TabContainer` 标题统一用 `TabContainerLocalization.ApplyTitles`；样式优先用 `kemo_theme.tres` 主题变体与 `KemoPalette`，避免在 C# 里 `AddTheme*Override` 覆写场景配置（细则见 UI 与运行时规格 §18）。
- **订阅一律经 `BindingScope`**：Godot 信号 / 事件总线 / 静态门面事件都用 `Binder.OnXxx(...)` 或 `Binder.Bind(...)` 登记，**不得裸写 `+=`**，也不得自写 `_eventsBound` 之类守卫；框架在离场时统一解绑。
- **装饰器订阅**：方法标注 `[EventSubscribe(事件枚举成员)]` 后，UI 家族（`BaseWin` / `BaseMask` / `BaseCmp`）由框架在每次 `InitEvent` 后自动按作用域绑定（默认 `Bus = EventBusScope.Owner` → 归属功能总线，`Bus = EventBusScope.Global` → `GlobalEvents.Bus`），都登记进 `BindingScope`；载荷类型取枚举成员上的 `[EventPayload]`。非 UI 实例显式调用 `EventDispatcher.BindDecorated(this)` 并持有返回的 `EventBinding`，用完 `Off()`。
- **UI 节点不得 override `_ExitTree`**：`BaseUI` / `BaseMask` 已把 `_ExitTree` 收敛为 `sealed`，改 override 框架级 `OnExitTree()`；无法继承 `BaseUI` 的节点（`Button` / `CanvasLayer`）按 UI 与运行时规格的 6 行模式组合 `BindingScope`。
- **订阅登记写在 `_EnterTree`，不要写在 `_Ready`**：`_Ready` 每个节点只调用一次，界面进缓存走 `RemoveChild`、重开走 `AddChild`，不会再次触发；写在 `_Ready` 的订阅会在首次离场被解绑后永不再登记。`_Ready` 只放一次性初始化（尺寸、样式、外部数据同步）。
- **界面必须声明归属 Mod 且只取自家门面**：`UIRegistration.OwnerModId` 必填并在 `Src/mod/FeatureModCatalog.cs` 登记；取数用 `Facade<T>()`，不得跨功能直接访问 `AppRoot.Services`。
- **本地化**：面向用户的文案必须用翻译键（场景 `text` 填键，C# 用 `Localization.Tr`），新增键写入 `Resource/Locale/strings.csv` 及 mod CSV；日志 / `GD.Print` 可用明文。
- **Mod 脚本归属**：mod 脚本源（TS）放 `Config/mods/<mod>/scripts-src/`，esbuild 编译到同 mod `scripts/` 并随仓库提交；`Src/typescript/` 只保留 agent builtins 与构建工具。
- **战斗逻辑与表现分离**：`Src/mod/combat` 只在编排层 `simulation.Presentation.Emit(...)` 记录值事件（record，不持运行时对象引用、不引用 Godot）；动画只在 `Src/mod/run/Ui/Combat/Presentation/CombatAnimator.cs` 内按事件编排，播完后以 `SyncFromState` 对账。战斗逻辑不得直接驱动节点，界面不得重算战斗结果（见战斗规格 §16、Run 规格 §14）。
- **代码风格**：缩进/编码以仓库根 [`.editorconfig`](../.editorconfig) 为权威，不为个别目录另开特例；连续大段同业务代码（>5 个函数）用 `#region` / `#endregion`；某文件逻辑改完且确认无需再改后，再 format **该文件**，不批量 format 无关文件；不创建 `.uid` 文件（引擎自动生成）。
- **Git 提交说明**：简体中文，优先写清变更意图（为什么改），专有名词/路径可保留原文。例：`补充音效管理器，统一 BGM 与 UI 点击音播放入口`；避免 `Add sound manager` / `fix bug`。

### 3.1 工程原则

实现层面的通用判断尺度；与上文具体硬性约定冲突时，以更具体的约定为准。

- **低耦合、职责单一**：一个类/模块只承接一类变化原因。战斗逻辑不引用 Godot / 表现 / 调试面板；调试与工具能力走独立服务或仅 Debug 构建启用的旁路，禁止反向渗透核心规则。
- **组合优先于继承**：复用靠持有并委托（节点组合、服务/接口注入、事件），新增行为优先扩展现有组合点；业务层不加深继承链，基类只承载生命周期与横切框架能力。
- **全局最优，优先抽取与复用**：实现前先检索同一语义的既有属性、条件、目标筛选、槽位解析与事件搬运；同一判定出现 2 处以上即抽为共享工具。新增内容原语必须同步补齐校验、表现事件、调试入口与测试，不为单个内容在通用管线里加特判。
- **复杂函数写注释，简单函数靠命名**：注释说明「为什么 / 不变量 / 顺序约束 / 副作用」，不复述代码；分支多、跨模块协作、状态机或隐含执行顺序的函数必须有注释；领域术语必须唯一，同一词指向两种机制时拆成不同名称。

---

## 4. 权威规格链

冲突时以上位为准，并回写实现或下级文档。活规格固定 6 份，其余设计已并入下表对应文档并归档到 `Doc/archive/superpowers/specs/`。

| # | 规格 | 承载 |
|---|------|------|
| 1 | **总规格** — [kemo-card-design](superpowers/specs/2026-05-11-kemo-card-design.md) | 单机三人队、产品形态、宿主/Mod 分界、Run 环与账本、卡牌双层、角色池与被动、消耗品边界 |
| 2 | **战斗** — [combat-system-design](superpowers/specs/2026-07-21-combat-system-design.md) | `Src/mod/combat`：阶段机、即时出牌与共享手牌、SharedHp、能量/抽牌、主动/蓄力、指令与伤害管线、弹珠阶段与轮值普攻（§12）、充能球、buff 运行时、战斗条件、表现事件流（§16） |
| 3 | **Run** — [run-mod-design](superpowers/specs/2026-06-22-run-mod-design.md) | `Src/mod/run`：Run 环、奖励、存档 v6、队伍编辑、ESC 系统菜单、战斗界面 `CombatWin` 与表现管线（§14）、五槽共享消耗品与商店/事件结算 |
| 4 | **Global** — [global-mod-design](superpowers/specs/2026-09-21-global-mod-design.md) | `Src/mod/global`：主菜单、图鉴、卡牌/角色详情、设置、词典、界面主题、Toast、关键词提示、界面清单 |
| 5 | **内容与数据** — [content-mod-manager-design](superpowers/specs/2026-05-17-content-mod-manager-design.md) | 内容 Mod 管道 + 内容定义 DTO（卡/技能/效果/Buff + 角色/敌人/战斗/事件/道具）+ 角色与战斗实例 |
| 6 | **UI 与运行时** — [ui-manager-design](superpowers/specs/2026-05-15-ui-manager-design.md) | `Src/frame` + `Src/domain`：UI 管理器与 BaseUI、界面归属 + `BindingScope` 统一订阅生命周期、事件分发器、条件判断（通用引擎在 `frame`，Persistent/Combat 双域在 `domain`）、Mod 脚本运行时（PuerTS 宿主在 `frame`，游戏调用器在 `domain`） |

被并入章节的**原段号保留在标题里**（「（原 §N）」），按旧段号引用规格的代码注释扫描标题即可定位。完整索引与归档入口：[INDEX.md](INDEX.md)。

---

## 5. 模块入口（代码）

| 领域 | 主要路径 | 备注 |
|------|----------|------|
| 启动 / 服务根 | `Src/MainRoot.cs`，`Src/mod/AppRoot.cs`，`Src/mod/ModFactory.cs` | `AppRoot.Services` 在 Bootstrap 后可用 |
| 战斗模拟 | `Src/mod/combat/`（`runtime/`、`statemachine/`、`commands/`、`rules/`、`effects/`、`gas/`、`marble/`、`orbs/`、`buffs/`、`presentation/`） | 权威见战斗规格 |
| 战斗编排边界 | `runtime/CombatTurnCoordinator.cs`、`runtime/CombatEffectLifecycle.cs`、`statemachine/CombatCommandValidator.cs`、`CombatTargeting.cs`、`CombatTargetResolver.cs`、`effects/SkillPayloadExecutor.cs` | 回合边界、GE 持有者驱动、出牌校验、目标解析与技能载荷；宿主经 Simulation 指令入口操作 |
| 战斗伤害 / 执行保护 | `effects/DamagePipeline.cs`、`effects/EffectExecutionBudget.cs` | 统一实际损血与命中记账；同步钩子、动作与脚本提案共用预算 |
| Run 编排 | `Src/mod/run/` | 环模型、奖励、存档；`RunRuntime` 会话门面 + `Ui/` 选故事与 Run 主界面壳 |
| 全局 UI / 图鉴 / 设置 | `Src/mod/global/` | Menu、Codex、卡牌/角色 UI 组件 |
| 内容管道 | `Src/frame/content/` + `Src/domain/content/`（校验器在 `validation/`） | 通用发现/激活/引导（`ContentModBootstrap`）留在 `frame`；DTO、Luban 生成表、随包暂存（`BundledContentModStager`）、翻译加载、`GameDefinitionStore`/`Registry`、校验器与同步环检测在 `domain` |
| 框架装配 | `Src/frame/build/`、`Src/frame/Frame.Godot.props` | Frame.Core 是纯 .NET 程序集，Godot 节点随宿主编译，Luban、PuerTS 和事件生成器按需启用 |
| 项目表现 | `Src/domain/presentation/` | MainRoot 注入弹窗表现、语言、显示与音频配置；`PresentationAnimList`、`WindowModeRegistry`、战斗倍速、项目着色器均由领域层维护 |
| 条件判断 | `Src/frame/condition/` + `Src/domain/condition/` + `Src/mod/global/Condition/` | 通用解析/求值引擎在 `frame`；`IPersistentCondContext`、`ICombatCondContext`、`ConditionRefs` 和 `ConditionDomains` 在 `domain`；Persistent 实现在 `mod` |
| GAS | `Src/frame/gas/` + `Src/domain/gas/` + `Src/mod/combat/gas/` | 纯属性聚合/标签底座在 `frame`；ASC/GE/`AttributeIds`/`DamageExecution` 在 `domain`；战斗桥接在 `mod` |
| UI 框架 | `Src/frame/ui/` | `UiManager`、Base*、生命周期状态机、`UiNodePool<T>`、`TabContainerLocalization`、`BindingScope.cs` |
| 界面归属 | `Src/mod/FeatureModCatalog.cs`，`Src/frame/ui/IUiFacadeProvider.cs` | 功能 Mod 界面声明与门面解析（唯一登记处） |
| 事件 | `Src/frame/mvc/` | `EventDispatcher`、源生成器 |
| 音频 / 日志 | `Src/frame/audio/` + `Src/domain/audio/`（`Sound` 门面 + `SoundManager` + `IAudioCueSynth`），`Src/frame/logging/` + `Src/fixed/godot/GodotAppLog.cs`（`AppLog` 门面） | 业务 `SoundCues`/`UiCombatAudioSynth` 在 `domain` |
| 红点 | `Src/frame/notification/` | `RedDotGraph`（纯托管图）+ `RedDotService`（调度/广播门面）+ `RedDotCmp`（显式订阅） |
| 脚本宿主 | `Src/frame/scripting/` + `Src/domain/scripting/` | PuerTS 沙箱运行时/加载器在 `frame`；`GameScriptCallContext`、调用器、预热与结果解析在 `domain`；agent builtins 在 `Src/typescript/src/builtins/`，mod 脚本源在 `Config/mods/<mod>/scripts-src/` |
| 显示 / 语言 | `Src/frame/display/`，`Src/frame/locale/` | 注册表由宿主注入配置；`WindowModeRegistry` 在 `Src/domain/presentation/` |

---

## 6. 不要做

- 不在 `Src/frame/` 引用 `KemoCard.Domain.*`、`KemoCard.Mod.*` 或业务场景路径；不在 `Src/domain/` 引用 `KemoCard.Mod.*`。
- 不在 `.tscn` 里手动摆放重复预制体充当列表，不在业务代码里 `new Control/Container/Label` 拼 UI，不按当前数值写死槽位/人数/分支/上限。
- 不把通用运行时塞进 `Src/fixed/`（fixed 仅引擎补丁）。
- 不把玩法权威写进本文；改规则先改规格再改代码。
- 不在 `.cursor/rules/` 重复维护已写入本文的约定。
- 不擅自 `git commit` / push，除非用户明确要求。

---

## 7. 常用验证

```powershell
$env:DOTNET_CLI_UI_LANGUAGE="en"; $env:VSLANG="1033"
dotnet test Tests\kemo_card.Ui.Tests\kemo_card.Ui.Tests.csproj --nologo -v q
# 需在仓库根目录执行，并要求 PowerShell 7（按本机安装位置指定 Godot Mono 可执行文件）
$godot = "../../Godot_v4.7.2-stable_mono_win64_console.exe"
./Tests/FrameSmoke/run.ps1 -GodotPath $godot
./Tests/kemo_card.Ui.Headless/run.ps1 -GodotPath $godot
```

格式化仅针对改过的文件，例如：`dotnet format kemo_card.csproj --include Src/mod/combat/SomeFile.cs`

---

## 8. 文档维护

```
Doc/
  AGENT.md                # 本文：约定唯一权威 + Agent 地图
  INDEX.md                # 活规格 / 计划 / 归档清单
  superpowers/specs/      # 活规格（固定 6 份，见 §4）
  superpowers/plans/      # 仅进行中或仍有交接价值
  guides/                 # 新手导读与教程
  race-design-reference.md  # 种族特色设计参考（非权威规格）
  reviews/                # 尚有待办的活跃审查记录
  archive/superpowers/{specs,plans}/   # 已落地规格与计划正文
  archive/reviews/        # 已关闭的历史审查记录与证据
```

- **新功能落地后**：把耐用规则并入 §4 对应规格，再 `git mv` 原文档进归档、更新引用、同步 [INDEX.md](INDEX.md)；不要新增活规格，除非它属于全新领域并同时更新 §4 与 INDEX。
- **本文约束**：不复制规格正文；硬性约定只写在本文件。
- **何时更新本文**：目录重组、新模块入口、权威规格增删、硬性约定变更；日常小改不更新。使用项目 skill [maintain-agent-doc](../.cursor/skills/maintain-agent-doc/SKILL.md)。
