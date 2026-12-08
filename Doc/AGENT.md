# kemo_card — Agent 速查

> 给 Agent / 贡献者的项目地图与**项目级规则唯一权威**。权威玩法细节以规格为准，本文不复制规格正文。  
> 维护：显式或架构变更时使用 skill `maintain-agent-doc`（见文末）。  
> **新增或修改项目约定：直接改本文**，不要再往 `.cursor/rules/` 堆叠重复规则。

**最后修订**：2026-12-07（补充 §3.1 工程原则：低耦合、组合优先、全局复用、注释与命名）

---

## 1. 产品一句话

Godot 4.7 Mono（纯 C#）单机卡牌 Roguelike，玩家指挥三名出战角色即时出牌。

---

## 2. 目录地图

| 路径 | 用途 |
|------|------|
| `Src/frame/` | 框架：UI、内容 Mod、GAS、音频、日志、MVC 事件、脚本宿主等（可引用 Godot；**不得**依赖 `Src/mod/`） |
| `Src/mod/` | 业务：`combat` / `run` / `global` 等；新增文件不确定时优先放此处 |
| `Src/fixed/` | 引擎补丁 / Godot workaround（如 `Localization`、`GodotAppLog`） |
| `Src/utils/` | 纯静态工具（目录可按需新增） |
| `Src/typescript/` | PuerTS TS 工程：构建脚本 + agent builtins（`src/builtins/`）；**mod 脚本源不在此**，见 `Config/mods/<mod>/scripts-src/` |
| `Src/MainRoot.cs` | 启动：日志 / 音频 / UI / 红点 / Bootstrap → 打开菜单 |
| `Resource/` | 贴图、音频、场景资源、`Locale/strings.csv`、agents 资源等 |
| `Config/` | 配置与打包相关；**mod 自包含**：`content/` 定义、`translations/`、`scripts-src/`（TS 源）、`scripts/`（esbuild 产物，提交仓库） |
| `Doc/` | 文档（本文、`INDEX.md`、权威规格、`guides/` 新手导读与教程、归档） |
| `Tests/` | 单元/集成测试（如 `kemo_card.Ui.Tests`） |
| `.cursor/rules/` | 仅保留指向本文的薄指针；**约定正文以本文为准** |
| `.cursor/skills/` | 项目 Agent skills |

依赖方向：**`mod` → `frame` / `utils` / `fixed`**，禁止反向。`fixed` 仅引擎补丁；通用可复用运行时优先放 `frame`。

---

## 3. 硬性约定

- **语言**：游戏本体只写 **C#**，不写 GDScript。布局用 Godot 场景编辑器，代码只写逻辑。
- **组合优先于继承**：见 §3.1「工程原则」。
- **UI 预制体与动态列表（禁止静态重复铺设与纯代码拼 UI）**：
  - 同一类列表/网格/槽位/行项/地图分支等重复元素，**严禁**在 `.tscn` 中手动摆放多个相同预制体或编号节点（如 `Slot0..N`、`Hand0..9`、`Branch0/1`）；一律导出 `[Export] PackedScene` 模板并用 `UiNodePool<T>`（常规动态列表，池内节点留在容器树内以 `Visible = false` 复用，防 ObjectDB 泄漏）或 `VirtualList`（长列表）按需实例化。
  - 业务 UI 节点树与层（含 Toast/提示层）必须使用存盘 `.tscn` 预制体并通过 `[Export] PackedScene` 引用，**禁止**在业务 C# 中 `new Control/VBoxContainer/Label` 等拼装界面，禁止 `[editable path]` + `index="N"` 破坏预制体封装。
  - UI 内容必须**数据驱动并兼顾扩展性**：按运行时数据/服务/注册表驱动数量与选项，**不得**写死队伍人数、手牌数、消耗品槽位、充能球容量、地图分支/步数、费用上限或与页签顺序耦合的数组索引；`TabContainer` 标题统一用 `TabContainerLocalization.ApplyTitles`；样式/状态切色优先用 `kemo_theme.tres` 主题变体与 `KemoPalette`，避免在 C# 中调用 `AddTheme*Override` 覆写场景配置（细则见 UI 与运行时规格 §18）。
- **界面订阅一律经 `BindingScope`**：Godot 信号 / 事件总线 / 静态门面事件都必须用 `Binder.OnXxx(...)` 或 `Binder.Bind(...)` 登记，**不得裸写 `+=`**，也不得自写 `_eventsBound` 之类守卫。框架在离场时统一解绑（见 UI 与运行时规格「界面归属与统一订阅生命周期」，即原 ui-mod-binding 规格 §4）。
- **事件订阅可用装饰器**：方法标注 `[EventSubscribe(事件枚举成员)]` 后，UI 家族（`BaseWin` / `BaseMask` / `BaseCmp`）由框架在每次 `InitEvent` 后自动按作用域绑定：默认 `Bus = EventBusScope.Owner` → 归属功能总线，`Bus = EventBusScope.Global` → `GlobalEvents.Bus`；都登记进 `BindingScope`，离场 / 重开自动解绑。载荷类型取枚举成员上的 `[EventPayload]`。非 UI 实例显式调用 `EventDispatcher.BindDecorated(this)` 并持有返回的 `EventBinding`，用完 `Off()`。
- **UI 节点不得 override `_ExitTree`**：`BaseUI` / `BaseMask` 已把它收敛为 `sealed`，请改 override 框架级生命周期 `OnExitTree()`；无法继承 `BaseUI` 的节点（`Button` / `CanvasLayer` 等）按 UI 与运行时规格的 6 行模式（原 ui-mod-binding 规格 §4.3）组合 `BindingScope`。
- **订阅登记写在 `_EnterTree`，不要写在 `_Ready`**：Godot 的 `_Ready` **每个节点只调用一次**，界面进缓存走 `RemoveChild`、重开走 `AddChild`，**不会**再触发 `_Ready`（除非显式 `RequestReady()`）。写在 `_Ready` 的订阅会在第一次离场时被 `Binder` 解绑后永不再登记（`BaseCmp` 走框架级 `InitEvent()`，已挂在 `_EnterTree`）。`_Ready` 只放一次性初始化（尺寸、样式、外部数据同步）。
- **界面必须声明归属 Mod 且只取自家门面**：`UIRegistration` 的 `OwnerModId` 必填、在 `Src/mod/FeatureModCatalog.cs` 登记；界面取数用 `Facade<T>()`，不得跨功能直接访问 `AppRoot.Services`。
- **本地化**：面向用户的文案必须用翻译键；场景 `text` 填键；C# 用 `Localization.Tr`。新增键写入 `Resource/Locale/strings.csv`（及 mod CSV）。日志 / `GD.Print` 等可用明文。
- **不创建 `.uid` 文件**（引擎自动生成）。
- **角色像素动画制作**：所有角色沿用「确认立绘 → 生成低分辨率像素 `idle` → 用户确认像素风格 → 制作其余序列 → 切帧与播放检查」流程。每角色固定 `enter`（入场）、`idle`（待机）、`attack`（攻击）、`buff`（Buff 与治疗共用）、`defeat`（战败）五组；默认面向画面右方、透明背景。五组动作均原地完成，固定画布尺寸、角色根位置和地面基准，不制作整体行走、冲刺或位置平移；允许呼吸、挥剑、摆尾、下蹲与倒地等局部姿态变化，入场使用原地亮相。检查循环衔接、角色比例、锚点稳定及武器/尾巴裁切；未确认 `idle` 前不继续制作其余四组。
- **角色像素风格参考**：其他角色制作动画时必须使用经用户认可的克鲁克斯像素帧作为风格参考，各自立绘作为身份参考。统一光源与明暗分区，静止部分颜色、阴影必须稳定，不允许无动作依据的阴影跳变或闪烁；明暗变化须与姿态、遮挡或显式特效对应。用户认可 v5 的中间像素细节；当前试验更柔和的呼吸及延迟尾摆，双脚和根位置固定，阴影随形体运动。武器朝向以动作姿态为准，检查手掌包握、手腕与握柄是否协调，以及柄、护手中心、剑身是否同轴，不统一要求竖直下垂。参考见 [idle v9 西装与尾摆说明](../output/imagegen/chalux-animation/idle-suit-v9/style-reference.md)，v9 服饰、idle 与游戏居中已获用户确认；新增四套与五组装配入口见 [suit-actions-v10 制作记录](../output/imagegen/chalux-animation/suit-actions-v10/production-notes.md)。
- **Mod 脚本归属**：mod 脚本源（TS，`scripts-src/`）必须放在 mod 自己的文件夹 `Config/mods/<mod>/scripts-src/`，**不放 `Src/typescript/`**；esbuild 编译到同 mod `scripts/`，产物随仓库提交。`Src/typescript/` 只保留 agent builtins 与构建工具。
- **战斗逻辑与表现分离**：`Src/mod/combat` 只在编排层 `simulation.Presentation.Emit(...)` 记录值事件（record，不持运行时对象引用、不引用 Godot）；动画只在 `Src/mod/run/Ui/Combat/Presentation/CombatAnimator` 内按事件编排，界面播完后以 `SyncFromState` 对账。不得让战斗逻辑直接驱动节点，也不得在界面里重算战斗结果（见战斗规格 §16、Run 规格 §14）。
- **连续大段同业务代码**（>5 个函数）用 `#region` / `#endregion`。
- **Git 提交说明**：简体中文；优先写清变更意图（为什么改），专有名词/路径可保留原文。  
  例：`补充音效管理器，统一 BGM 与 UI 点击音播放入口`；避免 `Add sound manager` / `fix bug`。
- **缩进 / 编码风格**：以仓库根目录 [`.editorconfig`](../.editorconfig) 为权威（当前 C# 为 space / 4）；不为个别目录另开特例。
- **格式化**：某文件逻辑改完且确认无需再改后，再 format **该文件**；不要批量 format 无关文件。顺序：完成逻辑 → 确认 → format → 继续其他工作。

### 3.1 工程原则（2026-12-07）

以下四条是实现层面的通用判断尺度；与上文具体硬性约定冲突时，以更具体的约定为准。

- **低耦合、职责单一**：一个类/模块只承接一类变化原因。战斗逻辑不引用 Godot / 表现 / 调试面板；调试与工具能力通过独立服务或仅在 Debug 构建启用的旁路接入，禁止反向渗透核心规则。新增依赖前先判断它是否把玩法规则与平台、表现或调试细节绑在一起。
- **组合优先于继承**：复用靠持有并委托（节点组合、服务/接口注入、事件），新增行为优先扩展现有组合点；业务层不加深继承链，基类只承载生命周期与横切框架能力。
- **全局最优，优先抽取与复用**：实现前先检索同一语义的既有属性、条件、目标筛选、槽位解析与事件搬运；同一判定/搬运出现 2 处以上即抽为共享工具，不在各调用点复制分支。新增内容原语必须同步补齐校验、表现事件、调试入口与测试，不为单个内容在通用管线里加特判。
- **复杂函数写注释，简单函数靠命名**：注释说明「为什么 / 不变量 / 顺序约束 / 副作用」，不复述代码；分支多、跨模块协作、状态机或隐含执行顺序的函数必须有 XML 或段落注释；简单函数用自解释的语义化命名。领域术语必须唯一，同一词指向两种机制时拆成不同名称。

---

## 4. 权威规格链

冲突时以上位为准，并回写实现或下级文档。

单机三人队与即时出牌的变更已并入[总规格](superpowers/specs/2026-05-11-kemo-card-design.md)与[战斗规格](superpowers/specs/2026-07-21-combat-system-design.md)；原[重构决策](archive/superpowers/specs/2026-11-18-single-player-refactor-decisions.md)与[弹珠阶段设计](archive/superpowers/specs/2026-11-23-marble-phase-design.md)已归档。

**2026-09-21 起活规格收敛为 6 份**。其余规格（含已落地的功能级设计）已并入下表对应文档并归档到 `Doc/archive/superpowers/specs/`。

| # | 规格 | 承载 |
|---|------|------|
| 1 | **总规格** — [kemo-card-design](superpowers/specs/2026-05-11-kemo-card-design.md) | 单机三人队、产品形态、宿主/Mod 分界、Run 环与账本、卡牌双层、角色池与被动、消耗品边界 |
| 2 | **战斗** — [combat-system-design](superpowers/specs/2026-07-21-combat-system-design.md) | `Src/mod/combat`：阶段机、即时出牌与共享手牌、SharedHp、能量/抽牌、主动/蓄力、指令管线、伤害包管线、弹珠阶段与轮值普攻（§12）、充能球、buff 运行时、战斗条件、**表现事件流（§16）** |
| 3 | **Run** — [run-mod-design](superpowers/specs/2026-06-22-run-mod-design.md) | `Src/mod/run`：Run 环、奖励、存档 v5、队伍编辑、ESC 系统菜单、**战斗界面 `CombatWin` 与表现管线（§14）**、队伍共享消耗品（5 槽）与商店/事件结算 |
| 4 | **Global** — [global-mod-design](superpowers/specs/2026-09-21-global-mod-design.md) | `Src/mod/global`：主菜单、图鉴、卡牌/角色详情、设置、词典、界面主题（羊皮纸）、Toast、关键词提示、界面清单 |
| 5 | **内容与数据** — [content-mod-manager-design](superpowers/specs/2026-05-17-content-mod-manager-design.md) | 内容 Mod 管道 + 内容定义 DTO（卡/技能/效果/Buff + 角色/敌人/战斗/事件/道具）+ 角色与战斗实例 |
| 6 | **UI 与运行时** — [ui-manager-design](superpowers/specs/2026-05-15-ui-manager-design.md) | `Src/frame`：UI 管理器与 BaseUI、**界面归属功能 Mod + BindingScope 统一订阅生命周期**（`BindingScope` / 框架级 `OnExitTree`）、事件分发器、条件判断（Persistent/Combat 双域 CondType、内联 JSON 组合、Explain；已接 `StoryDto.unlock` 与效果 `conditions`）、Mod 脚本运行时（PuerTS ScriptEnv） |

被并入章节的**原段号保留**在新文档里（标题带「（原 §N）」标注，并各附「段号索引」），因此按旧段号引用规格的代码注释（如「战斗规格 §1.3」「ui-mod-binding 规格 §4.3」）仍可定位。

完整索引与归档入口：[INDEX.md](INDEX.md)。

---

## 5. 模块入口（代码）

| 领域 | 主要路径 | 备注 |
|------|----------|------|
| 启动 / 服务根 | `Src/MainRoot.cs`，`Src/mod/AppRoot.cs`，`Src/mod/ModFactory.cs` | `AppRoot.Services` 在 Bootstrap 后可用 |
| 战斗模拟 | `Src/mod/combat/`（`runtime/`、`statemachine/`、`commands/`、`rules/`、`effects/`、`gas/`） | 权威见战斗规格 |
| 战斗编排边界 | `runtime/CombatTurnCoordinator.cs`、`runtime/CombatEffectLifecycle.cs`、`statemachine/CombatCommandValidator.cs`、`CombatTargeting.cs`、`CombatTargetResolver.cs`、`effects/SkillPayloadExecutor.cs` | 回合边界、GE 持有者驱动、出牌校验、目标解析与技能载荷；宿主通过 Simulation 指令入口操作 |
| 战斗伤害 / 执行保护 | `effects/DamagePipeline.cs`、`effects/EffectExecutionBudget.cs` | 统一实际损血与命中记账；同步钩子、动作与脚本提案共用预算 |
| Run 编排 | `Src/mod/run/` | 环模型、奖励、存档；`RunRuntime` 会话门面 + `Ui/` 选故事与 Run 主界面壳 |
| 全局 UI / 图鉴 / 设置 | `Src/mod/global/` | Menu、Codex、Card/Character UI 组件 |
| 内容管道 | `Src/frame/content/` | 发现、加载、合并、校验（含同步触发引用环）；`ContentParameters` 统一数值与覆盖解析；`GameDefinitionStore` 为定义权威，`Registry` 管版本/owner/`Contains` |
| 条件判断 | `Src/frame/condition/` + `Src/mod/global/Condition/` | 引擎在 frame；Persistent CondType 与 `GlobalPersistentCondContext`（`HasFlag` → 全局 `Unlocks`）在 mod；权威见 UI 与运行时规格「条件系统」 |
| GAS | `Src/frame/gas/`（含 `AttributeAggregator.cs`）+ `Src/mod/combat/gas/` | 属性聚合、资源消耗、GE 与战斗桥接 |
| UI 框架 | `Src/frame/ui/` | `UiManager`、Base*、生命周期状态机、`UiNodePool<T>`、`TabContainerLocalization` |
| 事件 | `Src/frame/mvc/` | `EventDispatcher`、源生成器 |
| UI 订阅生命周期 | `Src/frame/ui/BindingScope.cs`，`BindingScopeSignals.cs` | 订阅登记簿 + 信号糖；框架级 `OnExitTree` 统一解绑（权威见 UI 与运行时规格） |
| 界面归属 | `Src/mod/FeatureModCatalog.cs`，`Src/frame/ui/IUiFacadeProvider.cs` | 功能 Mod 界面声明与门面解析（唯一登记处；权威见 UI 与运行时规格） |
| 音频 | `Src/frame/audio/` | `Sound` 门面 + `SoundManager` |
| 日志 | `Src/frame/logging/` + `Src/fixed/godot/GodotAppLog.cs` | `AppLog` 门面 |
| 红点 | `Src/frame/notification/` | `RedDotService` 持有独立 `EventDispatcher`（`RedDotService.Events`），状态变化通知自身 / 父级 / 子级；`RedDotCmp` 用 `[EventSubscribe]` + `BindingScope` |
| 脚本宿主 | `Src/frame/scripting/` | Puerts；agent builtins 在 `Src/typescript/src/builtins/`，mod 脚本源在 `Config/mods/<mod>/scripts-src/`（编译至 `scripts/`）；权威见 UI 与运行时规格「Mod 脚本运行时」 |
| 显示 / 语言设置 | `Src/frame/display/`，`Src/frame/locale/` | |

---

## 6. 不要做

- 不在 `Src/frame/` 引用 `KemoCard.Mod.*` 或业务场景路径。
- 不在 `.tscn` 中手动摆放多个重复预制体充当列表，不在业务代码中用 `new Control/Container/Label` 拼装 UI，不按当前数值写死槽位/人数/分支/上限。
- 不把通用运行时塞进 `Src/fixed/`（fixed 仅引擎补丁）。
- 不硬编码面向用户的可见文案。
- 不把玩法权威写进 AGENT 长文；改规则先改规格再改代码。
- 不擅自 `git commit` / push，除非用户明确要求。
- 不批量 format 未改动的文件；不创建 `.uid`。
- 不为个别目录另写缩进特例（一律跟 `.editorconfig`）。
- 不在 `.cursor/rules/` 重复维护已写入本文的约定。

---

## 7. 常用验证

```powershell
$env:DOTNET_CLI_UI_LANGUAGE="en"; $env:VSLANG="1033"
dotnet test Tests\kemo_card.Ui.Tests\kemo_card.Ui.Tests.csproj --nologo -v q
```

格式化仅针对改过的文件，例如：

```powershell
dotnet format kemo_card.csproj --include Src/mod/combat/SomeFile.cs
```

缩进与相关风格以 `.editorconfig` 为准，不要另开特例说明。

---

## 8. 文档维护

**布局**（2026-07-29 定，2026-09-21 收敛活规格）：

```
Doc/
  AGENT.md                # 本文：约定唯一权威 + Agent 地图
  INDEX.md                # 活规格 / 计划 / 归档清单
  superpowers/specs/      # 活规格（固定 6 份，见 §4）
  superpowers/plans/      # 仅进行中或仍有交接价值
  archive/superpowers/{specs,plans}/   # 已落地文档正文
README.md                 # 短入口，指向 AGENT.md 与 INDEX.md
.cursor/skills/maintain-agent-doc/SKILL.md
```

- 活规格（固定 6 份，见 §4）/ 进行中计划：`Doc/superpowers/{specs,plans}/`
- 已落地功能文档：`Doc/archive/superpowers/`（用 `git mv`，并更新引用）
- **新功能落地后**：把其耐用规则并入 §4 对应规格，再 `git mv` 原文档进归档 + 更新引用 + 同步 [INDEX.md](INDEX.md)；不要新增活规格，除非它属于新的域并同时更新 §4。
- **本文约束**：约 150–250 行；**不复制规格正文**（玩法权威以 §4 规格为准）；硬性约定只写在本文件，`.cursor/rules/` 仅保留指向本文的薄指针。
- **更新本文件**：使用项目 skill [maintain-agent-doc](../.cursor/skills/maintain-agent-doc/SKILL.md)  
  触发：目录重组、新模块入口、权威规格增删、归档策略变化、**硬性约定变更**；日常小改不更新。
