# 内容与数据规格

（原「内容 Mod 管道」规格；2026-09-21 并入两份内容 DTO 与角色/战斗实例规格）

**日期**：2026-05-17  
**最后修订**：2026-12-31（补充 §21.6 额外弹珠数量表述规范）\
**状态**：已定稿（对话评审合并；2026-07-30 单轨合并修订；2026-09-21 内容与数据域下级规格合并；2026-12-11 精简）  
**关系**：服从 [总规格](2026-05-11-kemo-card-design.md)。本文是**内容与数据域**的唯一权威文档 —— **内容 Mod 管道 + 内容定义 DTO + 角色/战斗实例**。战斗运行时（阶段机 / 伤害 / GAS 结算）归 [战斗规格](2026-07-21-combat-system-design.md)；Buff 运行时与连携归 [战斗规格](2026-07-21-combat-system-design.md) §13；条件域与 CondType 归 [UI 与运行时规格](2026-05-15-ui-manager-design.md) §16；Mod 脚本宿主归 [jsenv-mod-scripting](2026-05-15-ui-manager-design.md)；普通攻击运行时归 [普通攻击规格](2026-07-21-combat-system-design.md)。  
**范围**：① 磁盘内容包 Mod 的发现、启用、依赖排序、冲突合并、定义注册表刷新（原「内容 Mod 管道」职责）；② 卡牌 / 技能 / Buff / 效果 / 角色 / 敌人 / 战斗 / 事件 / 道具 / 故事的内容定义 DTO、枚举、加载与校验；③ `CharacterInstance` / `HandSlot` / `CharacterBattleInstance` 及直接依赖类型；④ 内容域的收敛事实（种族 / 稀有度档名 / 字段移除）与卡组属性预算。与 C# 功能 Mod 分界；不含脚本宿主细节与 Mod 设置 UI 具体实现。  
**非范围**：Mod 压缩包 / Workshop / Run 内热切换；主菜单 Mod 列表面板的具体 UI；Buff 结算管线（`BuffInstance`）与局内存档（`RunSaveDto` / `RunSaveService` / `ToSaveDto` / `FromSaveDto`）；队伍共用 HP（`PlayerTeamState`）与战斗阶段机（`CombatStateMachine`）；战斗数值公式与伤害包管线；内容包 UI（角色详细界面 / 横向卡牌列表等展示形态）。

**本文承载的下级规格（2026-09-21 合并并归档）**：

| 原规格文件（`Doc/superpowers/specs/`） | 归档路径 | 并入本文 |
|---|---|---|
| `2026-06-16-content-definition-dto-design.md`（卡牌 / 技能 / Buff / 效果 内容 DTO 设计规格） | `Doc/archive/superpowers/specs/2026-06-16-content-definition-dto-design.md` | 全文（原 §1–§7）→ 本文 §12 |
| `2026-06-16-character-battle-event-item-dto-design.md`（角色 / 敌人 / 战斗 / 事件 / 道具 内容 DTO 设计规格） | `Doc/archive/superpowers/specs/2026-06-16-character-battle-event-item-dto-design.md` | 全文（原 §1–§9）→ 本文 §13 |
| `2026-06-18-character-instance-design.md`（角色实例 / 战斗实例 / 卡组预设 / 手牌槽 设计规格） | `Doc/archive/superpowers/specs/2026-06-18-character-instance-design.md` | 全文（原 §1–§4）→ 本文 §14 |
| `2026-09-21-reinhardt-and-normal-attack-extensions.md`（莱因哈特套件与战斗机制扩展） | `Doc/archive/superpowers/specs/2026-09-21-reinhardt-and-normal-attack-extensions.md`（其余章节已并入战斗 / Global 规格） | 仅原 §2 种族收敛 / §3 常驻天赋移除 / §9 卡组属性预算 / §12.1 稀有度档名收敛 / §12.2 的 `CharacterDto.descId` 删除 → 本文 §15 |

**段号映射**：原规格段号无需查表 —— §12–§15 各小节标题均带「（原 §N）」，扫描标题即可定位旧段号。

**修订记录**：
- **2026-07-30**：合并「id HashSet 表 + DTO Store」双轨为单轨；`ModContentBundle` 仅持 `Definitions`；Merger 写入 Store 并返回 `ContentRegistryMergeResult`。实现计划见归档 [content-mod-single-track-merge](../../archive/superpowers/plans/2026-07-30-content-mod-single-track-merge.md)。
- **2026-07-31**：新增 **Story** 内容类别与 `StoryDto`（作者、解锁条件、仅单人等字段）；`unlock` 走 Persistent 域条件解析校验，运行期在选故事 UI 求值。
- **2026-09-21**：并入三份下级规格（两份内容 DTO 规格 + 角色实例规格，见上表）为本文 §12–§14；并入「莱因哈特套件与战斗机制扩展」的**内容域**章节为本文 §15（种族收敛、`CharacterDto.buffRefs` 移除、卡组属性预算、`ERarity` 收敛、`CharacterDto.descId` 移除）。原规格段号经各小节标题的「（原 §N）」仍可定位。
- **2026-12-11**：精简。删除段号映射表与自检 / 合并冲突等过程性记录；清理已失效内容（`requiredPotential`、`HandSlotEffectRef`、四人队、固定 5 手牌槽、遗物投放指路、`kemo.json` 示例等），并按代码现状校正枚举与字段口径（`EElement` / `ERole` / `EItemKind` / `requiredStars`）。
- **2026-12-18**：移除 `CharacterDto.tags` 与角色图鉴的 Tag 筛选（§13.5.1 / §19）；记录角色定位/颜色调整与新增角色（§19），同步种族参考文档的现有角色名录。
- **2026-12-22**：新增 §21「内容描述文案规范」，统一治疗与己方全体增益的描述写法。
- **2026-12-30**：补充 §21.5「单回合效果禁写『本回合』」，要求单回合持续效果统一改用 `1回合[效果文本]` 写法。
- **2026-12-31**：补充 §21.6「额外弹珠数量表述规范」，禁写「己方基础弹珠+N」，统一改用「额外获得N颗无元素弹珠」（或对应元素弹珠）并并入 `[...]` 增益文本。

---

## 1. 目标与非目标

### 1.1 目标

- 提供 **内容 Mod 管线**：游戏本体仅保留流程逻辑，卡牌/技能/Buff 等定义经 Mod 注册进权威表。
- **文件夹 Mod**：`user://content_mods/<folder>/`（根路径可配置），含 `mod.json` manifest + `content/` 数据 + 可选 `scripts/`。
- **玩家启用集**：扫描全部 Mod，由玩家在 **主菜单** 勾选；保存后 **立即重建** 注册表；**Run 中不可修改**。
- **依赖**：manifest 声明 `required` / `optional`；缺 `required` 的 Mod **无法启动**；勾选 Mod 时 UI **自动连带启用** 全部 `required`。
- **加载顺序**：依赖拓扑优先；`loadOrder` 仅用于同拓扑层内排序。
- **冲突**：同 **内容类别分表** 下内容 id 重复时，**后注册条目跳过**并记日志；`modId` 全局重复则 **整包跳过**。
- **游戏内提示**：预留 `IContentModUserNotifier`，首版可为空实现。

### 1.2 非目标（YAGNI）

- 框架层拆为独立纯 .NET 工程（`Src/frame/build/{Core,Luban,Scripting}`）；领域内容 DTO/校验/加载/注册表落在 **`Src/domain/content/`**。
- Mod 压缩包、Workshop、Run 内热切换。
- 主菜单 Mod 列表面板的具体 UI（仅约定调用时机与 report 结构）。

### 1.3 与 C# 功能 Mod 的分工

| 层级 | 路径 | 职责 |
|------|------|------|
| **C# 功能 Mod** | `Src/mod/*`（如 `GlobalMod`） | UI、存档、MVC、业务流程组合根 |
| **内容 Mod** | 磁盘 `user://content_mods/` | 各内容类别定义 + 可选脚本/资源引用 |
| **框架 / 领域** | `Src/frame/content/` + `Src/domain/content/` | 通用发现、激活规划、暂存/Bootstrap 留在 `frame`；加载、合并、注册表、校验器与 DTO 在 `domain` |

---

## 2. 目录与代码布局

```
Src/frame/content/              # 通用发现/规划/启动引导/接口（KemoCard.Frame.Content）
  ContentModManifestDto.cs
  ContentModDiscovery.cs
  ContentModActivationPlanner.cs
  ContentModBootstrap.cs
  ContentDataFormat.cs
  FlagsEnumJsonConverter.cs
  IContentModTranslationLoader.cs / Null*
  ModSkipReason.cs
Src/domain/content/             # 游戏定义加载/合并/注册表/DTO/校验（KemoCard.Domain.Content）
  ContentCategory.cs
  ContentModLoader.cs
  LubanTableConverter.cs
  ContentRegistryMerger.cs
  ContentRegistryMergeResult.cs
  GameDefinitionRegistry.cs      # 版本、owner、Contains 门面
  GameDefinitionStore.cs         # 定义权威（DTO 字典）
  ModContentBundle.cs            # (ModId, Definitions)
  ModDefinitionsBundle.cs
  ContentModPipeline.cs
  ContentLoadReport.cs
  IContentEffectScriptHost.cs / Null*
  IContentModUserNotifier.cs / Null*
  IContentModLogger.cs / Null*
  AppLogContentModLogger.cs
  BundledContentModStager.cs
  GodotContentModTranslationLoader.cs
  validation/                    # ContentDefinitionValidator 6 个分部文件 + ContentSynchronousCycleValidator + SyncCycleGraphBuilder
  definitions/                   # 各内容 DTO
  keywords/                      # 词条提示（展示侧）

Tests/kemo_card.Ui.Tests/Content/
  ContentMod*Tests.cs
  GameDefinitionRegistry*Tests.cs
  ValidatorAndUtilsHardeningTests.cs
  ...
```

命名空间：框架侧 `KemoCard.Frame.Content`，领域侧 `KemoCard.Domain.Content`。

---

## 3. Mod 文件夹约定

```
user://content_mods/
  base-game/
    mod.json
    content/
      tables/
        json/*.json   # Luban 导出（开发/调试构建读取）
        bin/*.bytes   # Luban 导出（发布/打包构建读取）
      translations/
      ...
    scripts/          # 可选，脚本宿主消费
```

内容定义不再按类别散落 JSON，而是由 Luban 表格（`Config/Luban/Data/*.xlsx`，schema 在 `Config/Luban/Defines/schema.xml`）导出为每类别一张表（`tbcharacter` / `tbcard` / ...）。开发构建读 `content/tables/json/*.json`，打包构建读 `content/tables/bin/*.bytes`（`ContentDataFormat` 由组合根按 `OS.IsDebugBuild()` 注入）。

### 3.1 `mod.json`（`ContentModManifestDto`）

```json
{
  "modId": "base.game",
  "displayName": "基础内容",
  "version": "1.0.0",
  "loadOrder": 0,
  "dependencies": {
    "required": [],
    "optional": []
  },
  "contentRoot": "content"
}
```

| 字段 | 说明 |
|------|------|
| `modId` | 全局唯一；扫描时发现重复 → **后发现的整个 Mod 包跳过** |
| `loadOrder` | 升序；仅在同拓扑层内生效 |
| `dependencies.required` | 必须在 **最终启用集** 中，否则本 Mod 跳过 |
| `dependencies.optional` | 缺失不阻止本 Mod 启动 |
| `contentRoot` | 相对 Mod 目录，默认 `content` |

### 3.2 故事（Story）类别

来源：Luban 表 `TbStory`（`Config/Luban/Data/stories.xlsx` → `content/tables/{json,bin}/tbstory.*`）。

`StoryDto` 字段：

| 字段 | JSON | 说明 |
|------|------|------|
| `Id` | `id` | 表行主键；固化进 Run（`RunMod.StoryId`） |
| `DisplayNameId` | `displayNameId` | 故事名翻译键 |
| `DescId` | `descId` | 描述翻译键 |
| `Author` | `author` | 作者署名，**明文**（非翻译键） |
| `Unlock` | `unlock?` | 可选解锁条件（Persistent 域内联表达式，见[条件规格](2026-05-15-ui-manager-design.md) §8） |
| `ScriptPath` | `scriptPath?` | 故事脚本入口（可空，宿主保底后补） |
| `ScriptEntry` | `scriptEntry?` | 脚本函数名（可空） |
| `SinglePlayerOnly` | `singlePlayerOnly` | 缺省 `true`；仅允许单人游玩 |

- **所属 Mod**：由 `GameDefinitionRegistry.TryGetOwnerModId(Story, id)` 读取，不写入 DTO。
- **校验**：`unlock` 存在且非 JSON null 时，用 `ConditionParser.TryParse<IPersistentCondContext>` 在 Persistent 域解析；失败 → `ContentDefinitionValidationError(Category=Story)`，错误带 `content/tables/json/tbstory.json:<id>:unlock` 来源路径，该定义从 Store / owner 映射移除。
- **运行期求值**：选故事 UI 用 `ConditionEvaluator` + `GlobalPersistentCondContext`（`HasFlag` → 全局存档 `Unlocks`）判定可玩性。
- **样例**（出货故事含肉鸽模式 `base-rogue` 与新手教程 `combat-tutorial`；`unlock` 目前无出货用例，下面第二例仅示意格式）：

```json
{
  "displayNameId": "story.base_rogue.name",
  "descId": "story.base_rogue.desc",
  "author": "Chalux",
  "scriptPath": "stories/base_rogue.js",
  "singlePlayerOnly": true
}
```

```json
{
  "displayNameId": "story.example.name",
  "descId": "story.example.desc",
  "author": "示例",
  "unlock": { "HasFlag": ["story.example.clear"] },
  "singlePlayerOnly": true
}
```

---

## 4. 管线架构（组合拆分）

`ContentModPipeline` 编排下列组件，**组合优先于继承**：

```
ContentModPipeline.Rebuild(enabledModIds)
  → Discovery.Scan(modRoot)           → 全部 manifest + 扫描错误
  → ActivationPlanner.Plan(...)         → OrderedActiveMods + SkippedMods
  → ContentModLoader.Load(entry)        → ModContentBundle（仅 Definitions）
  → Registry.Rebuild(bundles)
       → Merger.Merge(bundles, Store)   → ContentRegistryMergeResult（冲突 + owner）
       → Validator.Validate(Store)      → 剔除非法定义
  → 脚本 catalog / runtime reset / 可选预热
  → IContentModUserNotifier.OnModLoadCompleted(ContentLoadReport)
```

### 4.1 `ContentModDiscovery`

- 遍历 Mod 根目录下子文件夹。
- 读取 `mod.json`；解析失败 → `SkippedMods(InvalidManifest)`。
- 同一 `modId` 出现两次 → 后扫描的文件夹 **整包跳过**（`DuplicateModId`）。

### 4.2 `ContentModActivationPlanner`

**输入**：全部 manifest、玩家 `enabledModIds`（UI 已扩展 `required` 后的最终集）。

**步骤**：

1. 过滤：仅保留 `enabledModIds` 中的 Mod（含 `ContentModRequiredExpander` 连带）。
2. 对每个启用 Mod：若任一 `required` 不在启用集或磁盘不存在 → `SkippedMods(MissingRequiredDependency)`。
3. 对剩余 Mod 建图，`required` 边指向依赖方，**拓扑排序**；发现环 → 环内 Mod 全部 `SkippedMods(CyclicDependency)`。
4. 同层内按 `loadOrder` 升序，再按 `modId` 字典序稳定排序。

**输出**：`ContentModActivationResult`（`OrderedActiveMods`、`SkippedMods`、`ExpandedEnabledSet`）。

### 4.3 `ContentModLoader`

- 按 `OrderedActiveMods` 顺序读取各 Mod 的 Luban 导出表：开发构建读 `content/tables/json/*.json`，打包构建读 `content/tables/bin/*.bytes`；缺失的表视为空表。
- 通过 Luban 生成的强类型 `Tables` 读取表记录，再转换为运行时 DTO 组装 `ModDefinitionsBundle`（含 `StoryDto`）。
- 内容 id 由表行的 `id` 主键提供（不再由文件名推导）；`params` 等自由参数字典在表格/二进制中以 JSON 文本保存，转换回 DTO 的字典。
- 单 Mod 加载失败 → 该 Mod **整包跳过**（`LoadFailed`），不中断其他 Mod。

### 4.4 `ContentRegistryMerger` + `GameDefinitionStore` + `GameDefinitionRegistry`

**单轨权威**：`GameDefinitionStore` 持有各类 DTO 字典；不再维护平行的 id-only `HashSet` 表。

- `ModContentBundle` = `(ModId, ModDefinitionsBundle)`。
- `ContentRegistryMerger.Merge(bundles, store)`：按序将 DTO **TryAdd** 进 Store；同表 id 冲突时保留先注册者，写入 `ContentRegistryMergeResult.IdConflicts`，并记录 `OwnerModIds`。
- **异表同名 id**：允许。
- `GameDefinitionRegistry`：持有 Store、owner 映射、`DefinitionVersion`；`Contains(category, id)` 委托 Store；校验失败的定义从 Store 与 owner 中移除。
- 管线最终汇总为 `ContentLoadReport`（跳过、冲突、校验剔除、脚本错误）。

---

## 5. 启用集、刷新时机与持久化

| 规则 | 说明 |
|------|------|
| 修改入口 | **仅主菜单** Mod 设置 |
| UI 连带 | 勾选 Mod 时递归并入 `required` 到启用集 |
| 保存后 | 写 `GlobalSaveDto.EnabledModIds`，立即 `ContentModPipeline.Rebuild()` |
| Run 中 | 不提供 Mod 开关；若误调用 `Rebuild`，拒绝并记日志 |
| 冷启动 | Bootstrap 之后执行一次 `Rebuild()` |

**随包 Mod 的暂存（`ContentModBootstrap.EnsureDefaultModsCopied`）**：

- 启动时把 `res://Config/mods/*` 拷贝到 `user://content_mods/*`（经 `.staging` 目录原子替换，不留残目录），游戏实际加载的是用户目录那份。
- 修改表格后运行 `Config/Luban/gen.ps1` 重新导出 JSON + 二进制表与 C# 读取代码。
- **版本号相同即跳过**（发布语义：不必每次启动都重拷）。因此**改动随包内容必须抬 `mod.json` 的 `version`**，否则游戏里看不到。
- **调试构建强制刷新**：`MainRoot` 用 `OS.IsDebugBuild()` 填充 `ModStartupContext.ForceContentModRefresh`，为 true 时忽略版本号每次启动重新拷贝，开发期改内容无需抬版本号。该开关由调用方注入，`ContentModBootstrap` 本身不读引擎标记（保持逻辑层可被 NUnit 直接覆盖）。

`GlobalSaveDto` 字段：

```csharp
IReadOnlyList<string> EnabledModIds  // 默认含 "base.game" 等内置 id
```

`ContentVersionHash` 可与 `GameDefinitionRegistry.DefinitionVersion` 或内容哈希联动（实现期细节）。

---

## 6. 日志与游戏内提示

### 6.1 日志（`IContentModLogger`）

每条记录：`modId`、原因枚举、可选 `contentCategory` + `contentId`、冲突胜方 `winnerModId`。

实现可委托统一 `AppLog` / Godot 输出，单测注入 no-op。

### 6.2 预留接口

```csharp
public interface IContentModUserNotifier
{
    void OnModLoadCompleted(ContentLoadReport report);
}
```

`ContentLoadReport` 含：`SkippedMods`、`IdConflicts`、`ValidationErrors` / `RemovedValidationErrors`、`ScriptLoadErrors`、`HasIssues`。

首版：`NullContentModUserNotifier`。主菜单后续可注入实现，展示摘要列表。

---

## 7. 错误分级

| 级别 | 场景 | 策略 |
|------|------|------|
| Recoverable | 单 Mod 跳过、单 id 冲突、定义校验剔除 | 继续加载其余；report + 日志 |
| Fatal | Mod 根目录不可读，或合并后无有效基础内容 | 阻止开新 Run，主菜单强提示 |

与主规格对齐：非法 id 在运行期由注册表查询失败处理（软失败/可恢复）。

---

## 8. 集成点

| 位置 | 行为 |
|------|------|
| `ModFactory` / 启动链 | 构造 `ContentModPipeline`，注入 Mod 根路径、logger、notifier、翻译加载器、脚本 resetter |
| 全局存档 | 读写 `EnabledModIds`；**不**承担内容注册职责 |
| 主菜单（未来） | Mod 勾选 UI → 扩展 required → 存档 → `Rebuild()` |

---

## 9. 测试策略

放在 `Tests/kemo_card.Ui.Tests/Content/`（纯 CLR，不实例化 Godot 控件），覆盖：

| 用例 | 断言 |
|------|------|
| 拓扑 + `loadOrder` 同层 | `OrderedActiveMods` 顺序正确 |
| 缺 `required` | Mod ∈ `SkippedMods` |
| 环依赖 | 环内 Mod 均跳过 |
| 同表 id 冲突 | 先加载者保留，`IdConflicts` 含后者 |
| 异表同名 | 不冲突 |
| 重复 `modId` 目录 | 后扫描整包跳过 |
| Store / Contains | 合并后可查 DTO；校验剔除后 `Contains` 为 false |

使用临时目录 + 最小 `mod.json` / JSON 做 Discovery + Planner + Merger 集成测。

---

## 10. 明确不做

与 §1.2 非目标同源：Mod 压缩包 / Workshop / Run 内热切换、主菜单 Mod 列表面板的具体 UI 均不做；另加两条：可选依赖的内容占位替换逻辑；为尚未到来的「新内容类别」预抽象样板（加类别时再收拢）。（注：框架层已按 §1.2 拆为独立纯 .NET 工程 `Src/frame/build/{Core,Luban,Scripting}`。）

---

## 11. 自检记录

占位扫描与一致性自检已于 2026-12-11 精简时合并入正文：定义权威仅 `GameDefinitionStore`（单轨），注册顺序 = 激活规划器输出顺序，内容冲突只跳过条目不跳过整个 Mod（加载失败除外）。

---

## 12. 卡牌 / 技能 / Buff / 效果 DTO（原 2026-06-16 内容 DTO 规格 §1–§7）

> **来源**：`2026-06-16-content-definition-dto-design.md`（范围 Card / Skill / Buff / Effect 四类 Mod JSON DTO、枚举、加载与校验；已实现）。归档路径见文首下级规格表；目录与代码布局见本文 §2；其余类别 DTO 见本文 §13。

### 12.1 引用链与时机分层（原 §1）

- 出牌 → 卡牌按 `skillRefs` 顺序触发技能
- 技能一旦被调用，`effectRefs` 同步即时执行完毕
- 延时 / 跨回合效果：`ApplyBuff` + Buff `Hooks`
- Buff 仅由效果或宿主白名单 API 添加

| 层级 | 是否延时 | 说明 |
|------|----------|------|
| 卡牌执行队列 | 可延时 | 按 `priority` 排队，轮到才调用技能 |
| 技能 | 始终即时 | 调用瞬间跑完 `effectRefs` |
| Buff | 可延时 | 钩子驱动持续与延时效果 |

Skill DTO **不含** `ESkillTrigger` / `IsInstant`。

---

### 12.2 DTO 类型约束（原 §2）

- 可 JSON 往返：`string`, `int`, `bool`, `double`, 枚举, `List<T>`, `Dictionary<string, object>?`（仅 params）
- `tags` 使用 `List<string>`
- 形态：`sealed class` + `JsonPropertyName` + `init`

---

### 12.3 CardDto 字段（原 §3）

见 `CardDto.cs`。无 `descId`；描述由 UI 组合 `skillRefs` 对应技能的 `descId`。升级链：`cardGroupId` + `upgradeTier`。

| 字段 | 类型 | 说明 |
|------|------|------|
| `element` | int | 位标志（`ElementFlags`）；尚未迁移为 `EElement` |
| `role` | ERole | 与 Character / Enemy 共用枚举 |
| `costType` | ECostType | |
| `cost` | int | |
| `skillRefs` | SkillRefDto[] | |
| `cardType` | ECardType | |
| `targetSide` / `targetScope` / `targetCount` / `retargetPolicy` | | 目标规格 |
| `rarity` | ERarity | |
| `cardGroupId` | string? | 升级链分组 |
| `upgradeTier` | int | |
| `playConditions` | ConditionRefDto[] | |
| `costScaling` | CostScalingDto? | |
| `hideInDex` / `isExclusive` / `displayNameId` / `artistNameId` / `baseValue` / `stats` / `costModifiers` | | |
| `animationId` / `sfxId` | string? | |
| `artPath` / `tags` | | |

---

### 12.4 枚举（原 §4）

`ECostType`, `ECardType`, `ECostScalingKind`, `ETargetSide`, `ETargetScope`, `ERetargetPolicy`, `ERarity`, `EBuffDurationType`, `EBuffStackRule`, `EEffectKind`, `ERole`。

`EElement` / `ERace` / `EEventKind` / `ERewardKind` 定义于同一文件，供 Character / Battle / Event 等 DTO 使用（见本文 §13.4）。

> **2026-09-23 新增成员**（冯·诺依曼套件）：`EEffectKind` 与 `ESkillActionKind` 各加三个——`SetActionCount`（敌人行动计数，`params.count` 缺省 2）、`SetDomain`（展开队伍领域，`params.gameplayEffectId` + 可选 `turns`）、`DiscardSlot`（弃置指定手牌槽，`params.slotIndex`）。前者与 `Damage` 一样两条通道（效果 / 技能动作）同源，`EffectDto` 与 `SkillActionDto` 都可用。

> **2026-09-26 新增成员**（卡特套件）：`EEffectKind` 与 `ESkillActionKind` 各加两个——`ModifyDrawCount`（抽卡数量修正，`params.amount` 可为负；原先只有技能动作通道，本轮补上**效果通道**，以便 buff 钩子投放常驻抽卡光环）、`GainShield`（授予护盾，`params.amount`；护盾本体口径见战斗规格 §14.8.7）。两者同为两条通道同源。

> **2026-10-08 新增成员**（宙斯套件）：`EBuffDurationType` 新增 `UntilNextTurnStart`（下个己方回合开始到期）与 `Wave`（下次阶层开始到期）；`BuffEffectHooksDto` 新增 `onBeforeFatalDamage`。钩子效果参数支持布尔 `oncePerCombat`，引用与效果定义均校验类型；受击钩子支持 `hookTargets: "attacker"`。结算时点见战斗规格 §14.8.5、§14.8.8。

> **2026-10-08 参数扩展**（珀尔修斯套件）：`ApplyBuff` 的效果与技能动作支持有限数值 `params.amountPerPlayedCard`（可为负），按来源角色本回合出牌数计算 `amount = amount（缺省 0）+ amountPerPlayedCard × X` 并存入实例快照；非玩家角色来源的 X 为 0。数值修正通过 `SetByCaller` 读取 `amount`，缩放控制参数不进入实例。

> **2026-10-08 弃牌规则修正**：`Discard` / `DiscardAndRecord` 缺省为选牌，只有 `params.random: true` 为随机；`allowFewer: true` 允许少选（南门二可选 0～2 张）。主动指令携带 `DiscardSlots`，预验证后执行。爱因斯坦两档同步修正并按已有“最多 2/3 张”文案允许少选，暴风的指定相邻槽位语义保留。

> **2026-10-08 元素球扩展**（海山二套件）：新增 `TurnEndOrbBonusCount`（回合末额外副本数，以修正持有者为副本产球者）、`AutoOrbPowerScale`（自动触发整批伤害/恢复加算）、`OrbHealingScale`（来源角色的球恢复加算）。Buff 新钩子 `onOrbAutoTriggered` / `onShieldDepleted` 纳入引用校验，运行时在自动球批次结束与最终护盾归零时分发。战斗规格 §15.18 为行为权威。

> **2026-10-09 嘉极 / 定时扩展**：角色 ID 为 `Kagi`。`EnemyHasBuffTag {tag,exists?}` 为战斗域条件（exists 默认 true），只读存活敌人的有效 Buff 标签；`debuff.marked` 为统一敌方标记。`slot.timer` 使用 `Turns` 时长，实例 `timerTurns` 为初始回合数、`amount` 为定值伤害；`trait.immune_slot_timer` 免疫投放与引爆。`AttachSlotBuff` 新增 `slotSelection:"random"`（包含空槽），敌方来源可给传入的玩家角色目标挂槽位效果。准入校验 `timerTurns` 为正整数、定时 amount 有限且非负。扩散/不覆盖口径见战斗规格 §13.2（已随槽位停用），`EnemyHasBuffTag` 见其 §15.18。

> **2026-10-08 参数扩展**（南门二套件）：`ApplyBuff` 支持 `params.amountPerDiscard`，按最近一次 `DiscardAndRecord` 的实际弃牌数给 `amount` 加算快照（效果/技能动作共用）。`ModifyDrawCountByDiscard` 的布尔参数 `additive: true` 将张数加入独立累加桶；缺省仍投放普通取最大值的修正。两类抽牌修正在下次玩家阶段抽牌后同时清空。详见战斗规格 §4.2、§15.10。

> **2026-10-08 扩展**（阿努比斯套件）：`ESkillActionKind.FillHand` 仅在主动技能通道补满目标玩家角色空手牌槽，支持 `targetFilter` / `hookTargets`，不重置本阶段洗牌预算；其他通道无操作并计诊断。新增属性 `CardDamageDealtScale`：卡牌专属增伤，由当前卡牌上下文与来源共同判定后并入伤害加算桶，普攻和充能球不受影响。结算时点见战斗规格 §4.3、§15.9。

> **2026-10-08 时点调整**（阿努比斯 P4）：新增 `BuffEffectHooksDto.onCardExecutionStart`，在完整标记队列开始出队前触发；其引用按其他 Buff 钩子进行准入校验。新增 Combat 条件 `CardsQueuedForExecution`，参数 `{ count, elementAny? }`，只查询来源角色当前仍在执行队列的卡牌张数，与 `CardPlayedThisTurn` 的已结算出牌账独立。

> 2026-09-21 合并：本节的 `ERace` / `ERarity` 成员清单以本文 §13.4.1 为准（`ERace` 收敛见本文 §15.1，`ERarity` 档名收敛见本文 §15.4）。

---

### 12.5 Mod 目录（原 §5）

```
content/tables/json/tbcard.json / tbskill.json / tbbuff.json / tbeffect.json  （开发）
content/tables/bin/tbcard.bytes / tbskill.bytes / tbbuff.bytes / tbeffect.bytes （打包）
```

`id` 来自表行主键；从 `Config/Luban/Data/*.xlsx` 经 Luban 导出。

---

### 12.6 脚本（原 §6）

- 主通道：TypeScript（`ExecuteScript` + `ScriptPath`）
- 进阶：HybridCLR（信任 Mod）
- 接口桩：`IContentEffectScriptHost`

---

### 12.7 自检（原 §7）

占位扫描与宿主/Mod 分界一致性自检已并入 §1.3 与 §11；非法引用在加载合并后校验，失败项不进入 `GameDefinitionStore`（见 §13.6）。

---

## 13. 角色 / 敌人 / 战斗 / 事件 / 道具 DTO（原 2026-06-16 角色·战斗·事件·道具 DTO 规格 §1–§9）

> **来源**：`2026-06-16-character-battle-event-item-dto-design.md`（范围 Character / Enemy / Battle / Event / Item 五类 Mod JSON DTO、枚举、加载与校验；已实现）。归档路径见文首下级规格表；类型约束见本文 §12.2；管道与校验接线见本文 §4.3 / §4.4。

### 13.1 已确认边界（原 §1）

| 决策点 | 结论 |
|--------|------|
| CharacterDto | 仅可操控友方角色（单机三人队，`CombatConstants.SlotCount = 3`） |
| 敌人 | 独立 `EnemyDto`（`TbEnemy` 表），`BattleDto` 引用 |
| ItemDto | 消耗品（使用后消失）与遗物（整局持有）；`EItemKind { Consumable, Relic }` 仍在，**遗物投放已随单机重构停用**（见 Run 规格 §15 与总规格 2026-11-24 修订） |
| EventDto | 混合：`eventKind` 区分数据驱动 vs 脚本驱动 |
| Battle | 多波次 + 可选 `scriptPath` + 战后奖励 |

---

### 13.2 引用链（原 §2）

- Character：`cards` → Card；`skillRefs` → Skill；`activeSkillChain[].skillId` → Skill；`passives[].buffId` → Buff
- Enemy：`skillRefs` → Skill；`buffRefs` → Buff
- Battle：`waves[].enemySpawns[].enemyId` → Enemy；`enemySpawns[].skillOverrides` → Skill；奖励 `ItemGrant`/`Effect`/`CardChoice` 引用 Item/Effect/Card
- Event（Data）：`options[].effectRefs` → Effect
- Item：`useSkillRefs` → Skill

---

### 13.3 Mod 目录与加载（原 §3）

```
content/tables/json/tbcharacter.json / tbenemy.json / tbbattle.json / tbevent.json / tbitem.json
content/tables/bin/tbcharacter.bytes / tbenemy.bytes / tbbattle.bytes / tbevent.bytes / tbitem.bytes
```

- `id` = 表行主键；`ContentModLoader` 读取 Luban 导出表并转换为 DTO
- `EContentCategory` 新增 `Enemy`，与 Character / Battle / Event / Item 并列
- 合并后由 `GameDefinitionRegistry.Rebuild()` 调用 `ContentDefinitionValidator`，非法定义从 `GameDefinitionStore` 剔除

---

### 13.4 枚举（`ContentEnums.cs`）（原 §4）

#### 13.4.1 本规格直接使用（原 §4「本规格直接使用」）

| 枚举 | 说明 |
|------|------|
| `EElement` | `[Flags]`：None, Red, Blue, Green, Yellow（`Red=1 / Blue=2 / Green=4 / Yellow=8`；原 Fire/Water/Wind/Earth/Dark/Light 与阴阳已收敛，见 Global 规格 §6） |
| `ERole` | None, Attack, Defense, Support（2026-11-24 职业合并；原 Warrior / Wizard / Healer / Guard / Shield / Controller / Support / CardPlayer / SwordMan / Mage / Alchemist 已移除） |
| `ERace` | `[Flags]`：None, Human, Animal（动物：原犬/猫/鸟/兽/爬行合并）, Insect, Fish, Plant, Machine, Demon（恶魔族：原 Demonic + Devil）, Angel, Dragon, God, Undead, Academic（学术）, Fantasy（幻想）, Astronomy（天文）, Hero（英雄）, Calamity（灾厄）, Melody（旋律，2026-12-07 新增）, Unknown（未知，2026-09-21 由 UnKnown 更名） |
| `EEventKind` | Data, Script |
| `ERewardKind` | Gold, CardChoice, ItemGrant, Effect |
| `ERarity` | ItemDto 稀有度：Common, Special（原 Uncommon）, Rare, Exclusive（原 Epic）, Legendary |

> 原规格的旧成员清单（`ERace` 的 Canine / Feline / Bird / Beast / Reptile / Demonic / Devil / `UnKnown`，`ERarity` 的 Uncommon / Epic）已收敛为上表；规则见本文 §15.1 / §15.4。

#### 13.4.2 共用（定义于同一文件，被嵌套 DTO 引用）（原 §4「共用」）

`ETargetSide`, `ETargetScope`, `ERetargetPolicy`（ItemDto `targetSpec` 与 CardDto 目标字段共用）。

#### 13.4.3 与 CardDto 的差异（原 §4「与 CardDto 的差异」）

- Character / Enemy 的 `element`、`role` 已使用 `EElement` / `ERole`
- CardDto 的 `element` 仍为 `int`（位标志，见 `ElementFlags`）；`role` 已迁移为 `ERole`

---

### 13.5 DTO 字段（原 §5）

#### 13.5.1 CharacterDto（`CharacterDto.cs`）（原 §5 CharacterDto）

| JSON 字段 | 类型 | 说明 |
|-----------|------|------|
| `id` | string | 加载时注入 |
| `displayNameId` | string | 本地化键 |
| `element` | EElement | 元素 |
| `role` | ERole | 职业/定位 |
| `race` | ERace | 种族（可组合 Flags） |
| `skillRefs` | SkillRefDto[] | 角色技能池 |
| `activeSkillChain` | ActiveSkillChainEntryDto[] | 主动技蓄力链（战斗主动按钮只读本字段） |
| `passives` | PassiveRefDto[] | 星级门槛被动：角色局内星级达 `requiredStars`（0–2）即开战挂对应 buff（**角色唯一的"常驻增益"通道**，取代已移除的 `buffRefs`；原潜能门槛 `requiredPotential` 已于 2026-12-07 移除） |
| `cards` | string[] | 角色专属构筑池（非 Run 初始牌库） |
| `cSkillId` | string? | 2026-12-07 新增：角色专属 C 技能引用（在 `TbSkill` 注册，`c_skill` 标签） |
| `maxEnergy` | int | 能量上限 |
| `initialEnergy` | int | 初始能量 |
| `artPath` | string | 立绘路径 |

> 已移除字段：`CharacterDto.descId`（角色简介翻译键，见 §15.5）、`CharacterDto.buffRefs`（常驻天赋引用，见 §15.2）、`CharacterDto.tags`（角色标签，2026-12-18 移除，见 §19）。敌人侧 `EnemyDto.buffRefs` **保留**。

#### 13.5.2 EnemyDto（`EnemyDto.cs`）（原 §5 EnemyDto）

| JSON 字段 | 类型 | 说明 |
|-----------|------|------|
| `id` | string | 加载时注入 |
| `displayNameId` | string | |
| `descId` | string | |
| `maxHp` | int | 必须 > 0 |
| `element` | EElement | |
| `role` | ERole | |
| `race` | ERace | 种族（可组合 Flags，**2026-09-23 新增**，与 `CharacterDto.race` 同口径）。此前敌人只有属性/职业，无法被「蓝属性·人类·学术」这类跨属性与种族的筛选命中；未声明时为 `ERace.None`。运行时 `EnemyUnit.Element` / `EnemyUnit.Race` 同时作为 buff 持有者条件（`IdentityMatch` 的主体，2026-09-26 统一）的 provider |
| `skillRefs` | SkillRefDto[] | AI 技能池（运行时规范见战斗规格 §1.1 / §1.1.1 与 UI 规格 §17.5.3 的 `EnemyAiScriptInvoker` 返回形状） |
| `buffRefs` | BuffRefDto[] | |
| `entrySkillRefs` | SkillRefDto[] | 首次入场行动，换生命条不重放 |
| `lifeBars` | EnemyLifeBarDto[] | 可选独立生命条，每条含正整数 `maxHp` 与非空 `actionSequence`；动作包含合法 `skillId` 与正整数 `actionCount`，技能必须属于 `skillRefs` |
| `artPath` | string | |
| `scriptPath` | string? | 可选自定义 AI 脚本 |
| `tags` | string[] | |

生命条还可声明自身 `entrySkillRefs`（每次进入该条执行一次），以及成对的 `prioritySkillId` / `requiredAliveEnemyTag`（有指定标签的存活敌人时执行优先技能，无同伴后从常规循环首项开始）。生成条目 `EnemySpawnDto.initialActionIndex` 默认为0，声明错位起手时须位于首条循环范围内。`SkillDto.enemyRandomTargetRepeats` 默认为1，范围1～100，多次技能须明确 `Enemy / RandomN / targetCount:1`，逐次重选并执行完整载荷，详见战斗规格。

**不死恶灵内容扩展**：生命条 `prioritySkillId` 可配 `prioritySummonCondition: { enemyId, maxAlive, maxSummons }`，与 `requiredAliveEnemyTag` 互斥；召唤条件结束续接普通循环。新增 `SummonEnemy` 技能动作，敌人引用必须有效，`count`／`maxAlive` 为1～16，追踪额度时 `maxSummons` 为1～100；技能引用覆盖参数也需校验。波次 `entryMechanisms` 与生命条 `turnStartMechanisms` 使用 `{ id, maxHpDamagePercent, turn }`，每个列表ID唯一，百分比须有限且在(0,100000]；入场 turn=0，生命条内 turn≥1。Buff 可用 `deferFirstTurnEnd:true` 跳过新建／刷新后的第一次时长递减，仅支持 Turns 与非Add叠加规则。运行时、时序与表现见战斗规格。

#### 13.5.3 BattleDto（`BattleDto.cs`）（原 §5 BattleDto）

| JSON 字段 | 类型 | 说明 |
|-----------|------|------|
| `id` | string | |
| `displayNameId` | string | |
| `descId` | string | |
| `waves` | BattleWaveDto[] | 至少一波 |
| `scriptPath` | string? | 可选战斗脚本 |
| `rewards` | BattleRewardDto | 战后奖励 |
| `backgroundPath` | string? | |
| `musicId` | string? | |
| `tags` | string[] | |

**嵌套类型**（`SharedDefinitionDtos.cs`）：

**2026-10-10 内容扩展**：`StoryDto.ringBattlePools` 为 `{ ring, battles: [{ battleId, weight }] }[]`，环号为唯一正整数，每池非空、引用有效、权重为正整数且总和不超出 Int32。普通 Run 入口只抽取本故事本环候选，详见 Run 规格。`BuffDto` 与 `GameplayEffectDefDto` 新增 `persistAcrossLifeBars`（默认 false），只在敌人生命条重置时控制保留，永久 / 不可驱散不等于跨生命条保留。

- `BattleWaveDto`：`enemySpawns`（非空）、`waveScriptPath?`
- `EnemySpawnDto`：`enemyId`、`count`（默认 1）、`hpScale?`、`skillOverrides?`
- `BattleRewardDto`：`entries`
- `RewardEntryDto`：`kind`、`weight`（默认 1）、`params?`

**奖励 `params` 约定**（首版 `Dictionary<string, object>`，加载期部分校验）：

| kind | params 键 | 校验 |
|------|-----------|------|
| Gold | `min`, `max` | 无引用校验 |
| CardChoice | `count`, `pool`；可选 `cardIds` | 若提供 `cardIds`，逐项校验 Card 存在 |
| ItemGrant | `itemId` | 必填，校验 Item 存在 |
| Effect | `effectId` | 必填，校验 Effect 存在 |

#### 13.5.4 EventDto（`EventDto.cs`）（原 §5 EventDto）

| JSON 字段 | 类型 | 说明 |
|-----------|------|------|
| `id` | string | |
| `displayNameId` | string | |
| `descId` | string | |
| `eventKind` | EEventKind | Data 或 Script |
| `artPath` | string | |
| `pages` | EventPageDto[] | 叙事页 |
| `options` | EventOptionDto[] | 选项（Data 事件必填） |
| `scriptPath` | string? | Script 事件必填 |
| `tags` | string[] | |

**嵌套类型**：

- `EventPageDto`：`textId`、`imagePath?`
- `EventOptionDto`：`optionId`、`labelId`、`descId?`、`conditions`、`effectRefs`、`nextPageIndex?`

**eventKind 约束**：

- `Data`：`options` 至少一项；各 `effectRefs` 校验 Effect 存在
- `Script`：`scriptPath` 非空

#### 13.5.5 ItemDto（`ItemDto.cs`）（原 §5 ItemDto）

2026-10-11：新增 `kind`（`EItemKind { Consumable, Relic }`，默认 `Consumable`，兼容旧道具）与 `cardPhaseOnly`；`battleStartSkillRefs` 为遗物开战技能列表，引用参数透传。消耗品要求非空且有效的 `useSkillRefs`；遗物可先只有显示信息，开战引用若有配置必须有效。`maxStack` 保留旧字段兼容，现行库存一槽一瓶，不据此堆叠。`shopPrice` 可空，配置后不得为负。运行口径见 Run 规格 §15（遗物投放现已停用）。

故事新增 `ringEventPools: [{ring, events: [{eventId, weight}]}]` 和 `shopItemIds: [itemId]`。环号唯一正整数，事件引用有效、权重为正、总权重不溢出；商店道具必须存在且有非负 `shopPrice`。事件选项新增 `itemRewards: [itemId]`，金币沿用 `GainResource` 效果引用。具体投放可保持空配置。

| JSON 字段 | 类型 | 说明 |
|-----------|------|------|
| `id` | string | |
| `displayNameId` | string | |
| `descId` | string | |
| `rarity` | ERarity | |
| `useSkillRefs` | SkillRefDto[] | 非空；使用后触发技能链 |
| `targetSpec` | TargetSpecDto? | 目标规格 |
| `maxStack` | int | 默认 1 |
| `artPath` | string | |
| `shopPrice` | int? | 商店价格 |
| `tags` | string[] | |

#### 13.5.6 共用嵌套 DTO（`SharedDefinitionDtos.cs`）（原 §5 共用嵌套 DTO）

| 类型 | 字段 |
|------|------|
| `SkillRefDto` | `skillId`, `params?` |
| `BuffRefDto` | `buffId`, `params?` |
| `EffectRefDto` | `effectId`, `params?` |
| `TargetSpecDto` | `side`, `scope`, `targetCount`（默认 1）, `retargetPolicy` |
| `ConditionRefDto` | `kind`, `params?`（Event 选项条件） |

---

### 13.6 校验规则（`ContentDefinitionValidator`）（原 §6）

加载合并后执行；失败项从 `GameDefinitionStore` 与 owner 映射中移除，错误写入 `ContentLoadReport.ValidationErrors`。

| 类别 | 规则 |
|------|------|
| Character | `skillRefs` / `cards` / `passives[].buffId` 引用存在；`passives[].requiredStars` ∈ [0, 2]（旧 `requiredPotential` 已移除） |
| Enemy | `maxHp > 0`（或 `baseAttributes.MaxHealth` 有限且 > 0）；`skillRefs` / `buffRefs` / `entrySkillRefs` 引用存在 |
| Battle | `waves` 非空；每波 `enemySpawns` 非空；`enemyId` 存在；`skillOverrides` 技能存在；奖励按 kind 校验 |
| Event | Data：`options` 非空 + effect 引用；Script：`scriptPath` 必填 |
| Item | `kind` 为合法枚举值、`shopPrice` 非负；`Consumable` 的 `useSkillRefs` 非空；`useSkillRefs` / `battleStartSkillRefs` 引用存在 |

---

### 13.7 示例内容（`Config/Luban/Data/*.xlsx`）（原 §7）

| 来源表 | 说明 |
|------|------|
| `characters.xlsx` / `cards.xlsx` / `skills.xlsx` / `buffs.xlsx` | 角色 + 专属卡牌池 + 技能/Buff + `passives[].requiredStars`（原 `kemo.json` 已移除） |
| `enemies.xlsx` | 敌人定义 |
| `battles.xlsx` | 波次战斗 + 奖励 |
| `events.xlsx` | Data 事件 + 选项效果 |
| `items.xlsx` | 消耗品 + targetSpec |

---

### 13.8 开放项（原 §8）

- `EElement` 与 CardDto `int element` 统一迁移（CardDto 仍用 `ElementFlags` 位标志）。
- `RewardEntryDto.params` 强类型化（首版 `Dictionary<string, object>`）。
- 敌方 AI：生命条 / 行动循环 / 召唤等运行时规则已落地于战斗规格 §1.1.1，脚本 AI 返回形状见 UI 规格 §17.5.3；「无生命条时从 `skillRefs` 池如何选技能」仍缺独立成节的运行时规格。

---

### 13.9 自检（原 §9）

自检记录已精简：类型约束见 §12.2，校验接线见 §4.3 / §4.4，实现文件以 `Src/domain/content/definitions/` 与 `Src/domain/content/validation/ContentDefinitionValidator.cs` 为准。

---

## 14. 角色实例 / 战斗实例 / 卡组预设 / 手牌槽（原 2026-06-18 角色实例设计规格 §1–§4）

> **来源**：`2026-06-18-character-instance-design.md`（范围 `CharacterInstance`、`HandSlot`、`CharacterBattleInstance` 及直接依赖的类型 `CharacterAttributes` / `CardStatBlockDto`）。归档路径见文首下级规格表；角色 DTO 见本文 §13.5.1；卡牌 DTO 见本文 §12.3。

### 14.1 首期实现边界（原 §1）

#### 本期实现

| 类型 | 路径 |
|------|------|
| `CharacterInstance` | `Src/mod/combat/CharacterInstance.cs` |
| `HandSlot` | `Src/mod/combat/HandSlot.cs` |
| `CharacterBattleInstance` | `Src/mod/combat/CharacterBattleInstance.cs` |
| `CharacterAttributes` | `Src/mod/combat/CharacterAttributes.cs` |
| `CardStatBlockDto` | `Src/domain/content/definitions/CardStatBlockDto.cs`（扩展 `CardDto`） |

#### 后续单独文档实现（本期不做）

首期清单已全部落地或被取代（2026-12-11 精简）：`BuffInstance` 与 Buff 结算管线、局内存档（`RunSaveDto` / `RunSaveService`）、队伍共用 HP（现 `PlayerTeamState`）、战斗阶段机（现 `CombatStateMachine`）均已实现并归战斗 / Run 规格；`ObtainedCardPool` 仍不存在（已获得卡 id 集合经方法参数传入）；`CharacterBattleFactory` 仍不存在（沿用 `CharacterBattleInstance.TryCreate` 静态方法）。

---

### 14.2 已确认玩法规则（原 §2）

| 决策 | 结论 |
|------|------|
| `CharacterDto` | 无战斗属性；`cards` 为角色专属构筑池 |
| 角色属性 | 角色初始卡 + 同定位已获得卡池内卡牌 `stats` 字段 **逐项求和** |
| 卡组 | 每个角色只有一份只读卡组：定义 `cards`（初始专属卡）+ 进入战斗时合并的同 `ERole` 定位卡池；玩家不可编辑 |
| 卡组尺寸 | 不再限制 10 张上限与重复校验；合并时按 id 去重 |
| 构筑时机 | 无（玩家不手动构筑；卡包领取自动进入按定位卡池） |
| 手牌 | **队伍共享 10 槽**（`CombatConstants.TeamHandLimit`，任一角色可占用全部空位）；原「每角色固定 5 槽」已随单机三人队重构移除 |
| 槽位效果 | **已停用**：固定手牌槽与 `HandSlotEffectRef` 均已移除（`AttachSlotBuff` / `DiscardSlot` 空过，见战斗规格 §13.2） |
| 战斗实例 | 不参与存档；开战时由初始卡 + 对应定位卡池生成牌库并洗牌 |

卡组内卡牌 `stats` 的属性预算口径见本文 §15.3。

---

### 14.3 类型职责（原 §3）

#### `CharacterInstance`

- 构造：`CharacterInstance(CharacterDto)` 与无参 `CharacterInstance()`
- `StarterCardIds` — 只读角色初始卡（来自 `CharacterDto.Cards`，不截断、不可编辑）
- `Role` — 角色定位，用于开战时读取同定位卡池
- `BuildDeckCardIds(roleCardIds)` — 初始卡 + 定位卡池去重合并
- `ComputeAttributeMap(GameDefinitionRegistry, roleCardIds?)` / `ComputeAttributes(...)` — 基于合并后的卡组
- 局内星级 `Stars`（0–2，只增不减）与 `IsPassiveUnlocked(PassiveRefDto)`
- 已移除多套卡组、当前卡组下标、卡组锁与卡组编辑 API

#### `HandSlot`

- `PlaceCard` / `ClearCard`（仅承载卡牌与运行时实例 id；槽位效果已移除）

#### `CharacterBattleInstance`

- `TryCreate(CharacterInstance, GameDefinitionRegistry, HostRng, out error)`
- 队伍共享牌库 / 10 手牌槽 / 墓地（`TeamCardPiles`）、`CardRuntimeEntry`
- 能量三元组与 `BaseAttributes` 快照

---

### 14.4 自检（原 §4）

自检记录已精简：属性唯一定义在 `CardDto.stats`（与「`CharacterDto` 无属性」一致）；无局内存档、无队伍 HP 的首期边界已被现行战斗 / Run 规格取代；槽位效果预留（`HandSlotEffectRef`）已随固定手牌槽一并移除。

---

## 15. 内容域收敛与卡组预算（并入自 2026-09-21 莱因哈特套件与战斗机制扩展规格）

> **来源**：`2026-09-21-reinhardt-and-normal-attack-extensions.md` 的**内容域**章节 —— 原 §2 种族收敛、§3 常驻天赋移除、§9 卡组属性预算、§12.1 稀有度档名收敛、§12.2 的 `CharacterDto.descId` 删除。该规格**已归档**（战斗机制、魔法伤害、Combat 条件域、取值与槽位机制、莱因哈特/巴赫套件归战斗规格；角色详细界面展示形态归 Global 功能规格）。本文只承载上述内容域事实；未并入清单见本文 §16。

### 15.1 种族收敛（2026-09-21）（原 §2）

`ERace` 位标志重排（安全：种族只存在于内容 JSON 与运行期 DTO，不落存档）：

| 旧 | 新 |
|---|---|
| Canine / Feline / Bird / Beast / Reptile | **Animal**（动物） |
| Demonic / Devil | **Demon**（恶魔族） |
| — | **Academic / Fantasy / Astronomy / Hero / Calamity** |
| UnKnown | **Unknown**（更名） |
| 未提及 | 保留：Human / Insect / Fish / Plant / Machine / Angel / Dragon / God / Undead |

- 本地化键随枚举走：`UI_RACE_ANIMAL` / `UI_RACE_DEMON` / `UI_RACE_ACADEMIC` …（图鉴筛选下拉与队伍编辑界面共用；界面一律用本地化键而非枚举 `ToString()`，多标志用「、」连接）。

生效清单见本文 §13.4.1 的 `ERace` 行。

---

### 15.2 常驻天赋移除（原 §3）

`CharacterDto.buffRefs`（常驻天赋引用）已删除：该机制与 `passives` 重复却走另一条挂载路径。角色常驻增益一律用 `passives`（星级门槛 → 开战挂 buff）。

> 敌人侧 `EnemyDto.buffRefs` **保留**：木桩的"每回合回血"等开战 buff 靠它，与角色被动是两件事。

生效字段表见本文 §13.5.1（`CharacterDto.passives`）与 §13.5.2（`EnemyDto.buffRefs`）；校验规则见本文 §13.6。

---

### 15.3 卡组属性预算（原 §9）

一张卡的 `stats.attributes` 折算总值 = **40 最大生命**，其中 **1 点攻击 = 10 点最大生命**；
其余属性（攻击 / 防御 / 回复量等）同样按 **1 点 = 10 点最大生命** 折算。**2026-12-02 起物攻/魔攻统一为 `Attack`、物防/魔防统一为 `Defense`**；下文卡表里若同时列出物攻/魔攻（或物防/魔防），按“同一来源取最大值”收敛为单一属性，预算不足 40 的防御卡以最大生命补齐。

- 对齐方式固定为**保留最大生命、削减攻击**，不要反过来削生命去换攻击。
- chalux：逆戟冰冲 `20生命/2物攻`、璨华长路 `40生命`、才煌的绝剑 `30生命/1物攻`、绝念 `20生命/2物攻`。
- 莱因哈特：黑船宝藏 `20/2`、呼啸激攻 `30/1`、碧蓝大海航行 `40/0`、辉耀宝刀 `30/1`。
- 参宿四（2026-09-25）：干涉·赤红矩阵 `30生命/1物防`、掩星·不可预知 `30生命/1物防`、
  真见·吞食天地 `40生命`、操控·键闭 `40生命`。
- 卡特（2026-09-26）：热血阶梯 `20生命/2魔防`、爱世的救因 `20生命/2物防`、
  电台作响 `20生命/2魔防`、叩响天堂之门 `40生命`。
- 宙斯（2026-10-08）：雷霆之矛 `20生命/2魔攻`、埃癸斯神盾 `20生命/1物防/1魔防`、神罚降临 `20生命/2魔攻`、奥林匹斯敕令 `30生命/1魔攻`；每卡总预算仍为 40 生命等价。
- 珀尔修斯（2026-10-08）：英雄之刃 `20生命/2物攻`、镜盾凝视 `20生命/1物防/1魔防`、飞翼追猎 `40生命`、斩蛇之锋 `20生命/2物攻`。
- 丘比特（2026-10-08）：爱之甘露 `20生命/2恢复量`、金矢祝福 `30生命/1恢复量`、铅矢止战 `20生命/1物防/1魔防`、同心守护 `20生命/2恢复量`。
- 阿努比斯（2026-10-08）：冥界牙刃 `20生命/2物攻`、墓门启仪 `40生命`、天秤裁决 `20生命/2魔攻`、亡灵引渡 `20生命/2物攻`。

- 南门二（2026-10-08）：南天星光 `20生命/2恢复量`、双星共鸣 `20生命/1魔攻/1恢复量`、半人马引航 `40生命`、星轨护佑 `20生命/1物防/1魔防`。

- 北落师门（2026-10-08）：南鱼星辉 `20生命/2魔攻`、尘环观测 `30生命/1魔攻`、孤星连耀 `20生命/1魔攻/1魔防`、星海潮汐 `20生命/2魔攻`。

- 海山二（2026-10-08）：船底新星 `20生命/2魔攻`、双极喷流 `20生命/1魔攻/1恢复量`、灾变尘环 `20生命/1魔防/1恢复量`、星云余辉 `20生命/2恢复量`。
- 嘉极（2026-10-09）：猎踪印记 `20生命/1物攻/1魔防`、锁定追击 `20生命/2物攻`、威慑低吼 `20生命/1物防/1魔防`、伏击准备 `20生命/1物防/1恢复量`。

- 威龙（2026-10-09）：龙鳞装甲 `20生命/1物防/1魔防`、龙牙突击 `20生命/2物攻`、副臂强袭 `20生命/1物攻/1物防`、核心回充 `20生命/2物防`。角色 ID `weilong`，绿 / Defense / Machine | Dragon。`NormalAttackShieldGainScale` 默认 0，+1 表示自身普攻实际生命伤害额外转为等额护盾；结算口径见战斗规格 §15.18。

- 母机（2026-10-09）：缓存修复 `20生命/2恢复量`、冗余备份 `20生命/1恢复量/1魔防`、并行调度 `30生命/1恢复量`、算力预载 `20生命/2恢复量`。角色 ID `mother_machine`，黄 / Support / Machine | Academic。Buff 新钩子 `onSlotChargeTriggered` 纳入效果引用校验，仅在自身槽位充能载荷结算后分发；该钩子已随固定手牌槽停用（战斗规格 §13.2 / §15.18）。

- 花伶（2026-10-09）：静默序曲 `20生命/1魔攻/1魔防`、棱镜舞步 `20生命/2魔攻`、光幕谢礼 `30生命/1魔防`、终幕定格 `20生命/1魔攻/1物防`。角色 ID `hualing`，蓝 / Attack / Machine | Human。Buff 钩子 `onEnemyEntered` 默认目标为入场敌人，纳入效果引用校验。领域 GE 的 `domainBuffRefs` 为双方个体上的领域持有 Buff 引用，必须指向 Permanent / Self / 非槽位 Buff；校验覆盖悬空引用与同步投放/撤销引用环。运行与撤销口径见战斗规格 §15.18。
- 玄羽（2026-10-09）：乌羽振落、高空巡弋各 `20生命/1魔攻/1魔防`；雷光侦袭、风暴回响各 `20生命/2魔攻`。角色 ID `xuanyu`，绿 / Support / Machine | Animal（2026-12-18 起定位与颜色调整，卡牌待重做）。`EBuffStackRule.Independent` 表达同名独立实例，`maxStacks` 限制实例数，各实例独立到期并分发移除钩子。效果与技能动作 `DispelDebuffs` 清除目标角色身上的可驱散负面 Buff / GE，按负面标签分类且不涉及手牌槽；同步引用环校验纳入对应移除边。运行规则见战斗规格 §15.18。

卡组属性求和口径见本文 §14.2（`CardStatBlockDto` 路径见 §14.1）。

---

### 15.4 稀有度档名收敛（原 §12.1）

`ERarity` 收敛为 `Common` / `Special`（原 Uncommon）/ `Rare` / `Exclusive`（原 Epic）/ `Legendary`。
卡框视觉现由 Arcade 主题资源（`Resource/Asset/Ui/Arcade/` + `kemo_theme.tres`）与卡牌着色器统一承载（原 `Resource/Assets/CardFrame/` 已移除）；
出货内容里 8 张专属卡已从 `Epic` 迁到 `Exclusive`。

生效清单见本文 §13.4.1 的 `ERarity` 行。

---

### 15.5 角色简介字段移除（原 §12.2 的 DTO 部分）

`CharacterDto.descId` 已删除（字段、内容、翻译行、图鉴文本检索、DTO 文档一并清理），角色详细界面不再读取该字段。生效字段表见本文 §13.5.1。

> **范围外指路**：同批的「角色详细界面改为展示专属卡牌 / 横向卡牌列表」属 **UI 展示形态**，归 Global 功能规格维护，本文不承载。

---

## 16. 合并自检与范围外指路（2026-09-21）

### 16.1 合并自检

合并自检记录已精简（2026-12-11）：下级规格的字段表、枚举清单与数值均原样并入 §12–§15，段号锚点保留在各小节标题的「（原 §N）」中，指向存活规格的链接保持原样。

### 16.2 未并入本文的内容（含理由）

| 来源 | 未并入章节 | 归属 |
|---|---|---|
| 2026-09-21 莱因哈特套件与战斗机制扩展 | §1 本次交付总览 | 汇总表，非规则；下属各章已分别归档（内容域 → 本文 §15，其余归战斗规格） |
| 同上 | §4 连携统计口径修正 | 战斗运行时（连携档位与 `ChainCalculator` / `AppliesToCard`） |
| 同上 | §5 魔法伤害落地（含 §5.1 `attackScale`） | 战斗规格 §7 后置项清账；伤害包管线 |
| 同上 | §6 普通攻击扩展（§6.1–§6.4） | 扩充普通攻击规格（次数 / 追打 / 专项倍率 / 可观测） |
| 同上 | §7 Combat 条件域启用 | 条件规格 + 战斗运行时（`ICombatCondContext`、`CardPlayedThisTurn`） |
| 同上 | §8 新增取值与槽位机制（`PartyCountScaled`、`slot.free_cost`、`trait.immune_seal`） | Buff 运行时 / GAS / 战斗取值 |
| 同上 | §10 莱因哈特、§11 巴赫（含 §11.0–§11.3） | 具体出货角色与卡牌套件；其**卡组属性贡献**数值口径已由本文 §15.3 承载 |
| 同上 | §12.2 的 UI 部分（角色详细界面改为展示专属卡牌 / 横向虚拟列表） | Global 功能规格（界面展示形态） |
| 同上 | §13 明确后置项 | 归属各自运行时规格（普攻次数上限 / 追打可观测 UI / 元素克制抗性 / 敌方 `buffRefs` 未统一） |

### 16.3 来源冲突修正（四处）

四处冲突的处置结果已就地写入对应章节（`ERace` → §13.4.1 / §15.1；`ERarity` → §13.4.1 / §15.4；`CharacterDto.buffRefs` → §13.5.1 / §15.2；`CharacterDto.descId` → §13.5.1 / §15.5），本节不再重复对照表。

---

## 17. 种族与全角色重构 DTO 扩展（2026-12-07）

- **`ERace.Melody`**：新增旋律种族标志，对应本地化键 `UI_RACE_MELODY`。
- **`CharacterDto.cSkillId` & `PassiveRefDto.requiredStars`**：角色新增可选 `cSkillId` 指向其专属 C 技能；`passives[]` 中星级门槛字段统一使用 `"requiredStars"`（`[1, 1, 2, 2]`）。
- **新增取值类型 `EMagnitudeKind`**：补充 `PegColorCountScaled`（按场上指定颜色撞钉数量缩放）与 `TeamMaxHealthStepScaled`（按队伍最大生命每 `step` 步长缩放 `valuePerStep`）。
- **新增战斗条件与动作参数**：新增 `SettledCardMatches`、`PartyCountAtLeast`、`PlayedCardCostExact` / `PlayedCardCostAtLeast` 等条件；新增 `highestHpEnemy` 选择器、`limitKey`、`perCardPlayed`、`AttackCountMin`、`teamMaxHealthRatio`、`perExtraCostAbove` / `perExtraCostAboveThreshold`、`setByCallerPerCCount` / `setByCallerFloor` 等效果参数；技能动作（`ESkillActionKind`）与效果（`EEffectKind`）支持 `ModifyCrescendo`、`Destruction`、`FireLaser`、`TriggerChain`、`AttachChargePeg`、`ModifyCardCost`、`SpawnBomb` 等原语。

---

## 18. 永恒充能球、叠层刷新与 DOT 基础项扩展（2026-12-08）

- **`EBuffStackRule.AddAndRefresh`**：叠层（至 `maxStacks` 上限）同时将 `Turns` 类型实例的全部层数剩余回合重置为 `FullDuration`（用于【终结】`sagittarius_finale` 等叠层续期状态）。
- **`OrbTypeDto` 扩展字段**：
  - `descId`（`string`，可选）：特殊球自定义说明翻译键，供词典与悬停 Tip 优先使用。
  - `isEternal`（`bool`，默认 `false`）：该充能球默认是否带有「永恒」词条（触发后保留在队列中，上限 3 颗）。
- **`GainOrb` 动作/效果可选参数 `eternal`**：布尔覆写本次授予的充能球是否带「永恒」词条（未填则沿用 `OrbTypeDto.isEternal`）。
- **`DetonateBuff` 可选基础项参数**：新增 `flatDamage`（默认 `0`）与 `baseAttackScale`（默认 `0`），使单次结算基础伤害支持 `flatDamage + Attack × baseAttackScale + Stacks × (damagePerStack + Attack × attackScalePerStack)`。

---

## 19. 角色标签移除与角色内容调整（2026-12-18）

- **移除 `CharacterDto.tags`**：角色标签字段原仅用于角色图鉴的 Tag 筛选项，无任何玩法读取；已从 `schema.xml`（`CharacterDef.tags`）、`characters.xlsx`、JSON/二进制表、`CharacterDto` 以及图鉴筛选中整体移除。同步删除 `ECharFilterField.Tag`、`CharacterCodexQuery.CollectTags` / `MatchTag`、`CodexDlg` 的 Tag 分支与 `CodexFilterDefinitions` 中对应的角色字段键映射；卡牌图鉴的 `ECardFilterField.Tag` 与 `UI_CODEX_FILTER_TAG` 保留。
- **角色内容调整**：`perseus` 定位改为 `Support`、`turing` 定位改为 `Defense`、`reinhardt` 定位改为 `Defense`、`xuanyu` 定位改为 `Support`；`xuanyu` 颜色改为 `Green`。`reinhardt` 种族为 `Animal, Hero`，`xuanyu` 为 `Machine, Animal`。
- **新增角色**（占位技能与卡牌，后续重新设计）：`xihe`、`enigma`、`salamander`、`paganini`、`hydra`、`dracula`、`crocell`、`raphael`、`arion`、`yinglong`、`morpheus`。
- 角色当前名录与种族分布见 [种族特色设计参考](../../race-design-reference.md) §2，以 `Config/mods/base-game/content/tables/json/tbcharacter.json` 为准。

---

## 20. 角色屏蔽开关 `disabled`（2026-12-22）

- **`CharacterDto.disabled`（`bool`，默认 `false`）**：标记尚未重做完成的角色；已同步写入 `schema.xml`（`CharacterDef.disabled`）、`characters.xlsx`、`tbcharacter.json` / `tbcharacter.bytes` 与 `CharacterDto.Disabled`。
- **数据保留策略**：被屏蔽角色仍保留在 `GameDefinitionStore.Characters` 中，供全量内容校验、测试、调试面板与开发者图鉴查看；对外查询可使用 `GameDefinitionStore.EnabledCharacters` 与 `CollectDisabledExclusiveCardIds()`。

---

## 21. 内容描述文案规范（2026-12-22）

面向玩家的技能 / 卡牌 / 被动描述（`descId` → mod 的 `translations/strings.csv`）统一使用下列口径；**新增或修改内容时必须遵守**，改到存量条目时一并对齐。英文列同步使用对应英文模板。

### 21.1 治疗

- 统一模板：`队伍恢复{heal}点生命。`（英文 `Heal the team for {heal}.`）
- 展开示例：`队伍恢复6+50%回复量点生命。`（`{heal}` 由数值预览展开为 `6+50%回复量`）
- 治疗只作用于队伍共享生命，不用「回血」「回复队伍」「回复……的生命」等变体，也不要省略「点生命」。

### 21.2 己方全体增益

- 统一模板：`己方全体{N}回合[+{X}攻击，充能球伤害+{Y}%]。`
- 展开示例：`己方全体2回合[+6攻击，充能球伤害+25%]。`
- 群体目标统一写「己方全体」，不写「全队」；持续回合紧跟在主语后；效果集中写在方括号 `[...]` 内，多项以中文逗号「，」分隔；属性写法用 `+6攻击`，不写 `攻 +6`。
- 方括号是描述正文而非 BBCode，`CardSummaryBuilder.StripRichText` 会原样保留。

### 21.3 延迟 / 触发式群体效果

- 作用对象统一写「己方全体」；效果本体连同触发时机写在方括号 `[...]` 内；有持续回合的写在主语后（`己方全体{N}回合[...]`），无回合限制的被动写 `己方全体[...]`。
- 示例：
  - 主动技：`敌方单体3回合[受到普攻伤害+100%，防御变为0]；己方全体1回合[所有弹珠结算完毕后，发射激烈镭射（正下）]。`
  - 被动：`己方全体[每2次弹珠结算后，发射红元素镭射（左斜下+右斜下）]。`

### 21.4 角色重做数值基线与补充文案口径（2026-12-23）

- **数值基线**：倍率统一按 `25%` 步进；`100%` 属性与固定值按 `100% = 8` 换算；卡牌费伤基准 `1E = 4 + 50%`、`2E = 8 + 100%`、`3E = 16 + 200%`；额外弹珠 `2E = +1`、`3E = +2`；4 槽被动解锁顺序固定为 `[p1, p3, p2, p4]`（对应 `[1★核心, 1★阵营领航, 2★质变, 2★体系放大]`）。
- **文案补充**：`渐强N` 省略 `≥`；`CP加速+X`；`C伤`（C 技伤害）；词条超链接统一写 `[url=kw:<id>][词条][/url]`。
- **已登记新词条**（首批与第二批）：`glacial_dragon_might`（冰龙威压）、`crimson_pact`（赤契）、`blessing`（祝福）、`lightweight`（轻盈）、`elation`（欢愉）、`mirror`（镜面）、`sacrifice`（献祭）、`leap`（跃迁）。

### 21.5 单回合效果禁写「本回合」（2026-12-30）

- 面向玩家的技能 / 卡牌 / 被动 / 状态描述中，**禁止使用「本回合」**描述单回合持续效果（包含增益、减益、触发型监听、弹珠 / 盘面改造、临时费用调整等）。
- 统一写法：`<主语>1回合[效果文本]`（例如 `自身1回合[充能球伤害+50%]`、`己方全体1回合[无色弹珠转化为蓝元素]`、`敌方单体1回合[受到伤害+25%]`）。
- 紧接同一主语的后半句可省略主语写 `，1回合[...]`（例如 `自身2回合[...]，1回合[...]`）；无单位主语的全局盘面效果可省略主语写 `1回合[...]`。
- 改写示例：
  - ❌ `本回合无色弹珠转化为蓝元素。` → ✅ `己方全体1回合[无色弹珠转化为蓝元素]。`
  - ❌ `本回合弹珠结算前，每20点Count转化为1颗蓝充能球（上限3颗）。` → ✅ `自身1回合[弹珠结算前，每20点Count转化为1颗蓝充能球（上限3颗）]。`（紧接「自身」句时可写 `，1回合[...]`）
  - ❌ `自身本回合获得[+25%追打]（上限150%）` → ✅ `自身1回合[+25%追打]（上限150%）`
  - ❌ `自身本回合[充能球伤害+50%]` → ✅ `自身1回合[充能球伤害+50%]`
- **例外（允许使用「本回合」）**：用于**条件判断或当回合记录统计**的描述文本（并非持续效果本体）不受此限制，例如：`本回合队伍打出过3张以上蓝元素卡牌时，攻击次数+1。`、`若本回合已打出至少2张牌`。

### 21.6 额外弹珠数量表述规范（2026-12-31）

- 面向玩家的描述中，**禁止使用「己方基础弹珠+N」/「己方基础弹珠数+N」**这类偏内部属性的写法。
- 统一改写为**「额外获得N颗无元素弹珠」**（带元素时写「额外获得N颗<元素>元素弹珠」），并**合并写入对应的 `[...]` 增益文本中**：
  - ❌ `己方基础弹珠数+1。`
  - ✅ `己方全体[+6攻击，+6回复量，额外获得1颗无元素弹珠]。`
- 英文列对应使用 `for 1 turn [...]`，避免用 `this turn` 描述单回合持续效果。

### 21.6 领域描述（2026-12-30）

- 领域技能明确写出持续回合数、展开领域、领域名称、作用对象与效果。示例为 `3回合展开领域[境界·封闭世界：全体红属性角色受到的伤害减少80%]`。
- 仅描述指定友方在若干回合内获得增益的技能，按普通限时 Buff 配置。例如花伶「虚幻剧场」使用 `ApplyBuff`，不触发 `SetDomain`。
