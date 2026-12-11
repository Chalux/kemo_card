# 局内数据模块 (Run Mod) 设计规范

> 2026-11-19 更新。Run 已移除潜能池和槽位分配。旧 v5 物品保持原位，库存扩为五槽，遗物停止投放。战斗内即时出牌 / 弹珠阶段见[战斗规格](2026-07-21-combat-system-design.md)；单机三人队规则已并入[总规格](2026-05-11-kemo-card-design.md)，原[重构决策](../../archive/superpowers/specs/2026-11-18-single-player-refactor-decisions.md)已归档。
>
> **2026-12-11 阅读提示（全文唯一，其余章节不再重复）**：本文中「联机 / 多人 / 槽位控制权 / 联机奖励分叉」相关正文已随单机重构整体移除 —— 代码里 `IsMultiplayer` / `SlotOwnership` / `PlayerControllers` / `TransferGold` / `IPotentialProposalApprover` / `RunSlotOwnershipChanged` 均已不存在，对应章节只保留标题与一行说明；「团体潜能（§13）」已由**局内星级**取代（见[总规格 §4.5.2](2026-05-11-kemo-card-design.md)）；「旧药水与遗物」相关旧表述已停用。历史实现见 `Doc/archive/superpowers/specs/`。现行权威：五槽共享消耗品、存档 v5（`RunDto`）、队伍编辑以[总规格 §4.5–§4.7](2026-05-11-kemo-card-design.md)与本文现行章节为准。

**日期**：2026-06-22
**最后修订**：2026-12-11（精简：删除联机 / 潜能等已移除实现的历史正文，压缩过程性记录与重复叙述；规则语义未变）
**状态**：已实装（`Src/mod/run/`，`RunMod.FeatureId = "run"`）
**关系**：服从 [2026-05-11 总规格](2026-05-11-kemo-card-design.md)（玩法边界权威）；战斗相关服从 [2026-07-21 战斗规格](2026-07-21-combat-system-design.md)；内容定义见 [2026-05-17 内容 Mod 管理器规格](2026-05-17-content-mod-manager-design.md)；界面层遵循 [2026-05-15 UI 管理器规格](2026-05-15-ui-manager-design.md)、[2026-09-15 ui-mod-binding 规格](2026-05-15-ui-manager-design.md)、[2026-09-19 UI 主题规格](2026-09-21-global-mod-design.md) 与 [2026-09-21 羊皮纸重设计](2026-09-21-global-mod-design.md)。
**范围**：Run 域功能 Mod（`Src/mod/run/`，`RunMod.FeatureId = "run"`）的**唯一权威规格** —— 模块结构与架构、生命周期与阶段流转、数据模型与存档 schema v5、奖励分发、队伍编辑、Run 界面流程、存档闭环、ESC 系统菜单、五槽共享消耗品与商店 / 事件结算。
**非范围**：战斗规则（阶段机 / SharedHp / 伤害与治疗公式 / 即时出牌 / 弹珠阶段 / Buff 运行时）归 [2026-07-21 战斗规格](2026-07-21-combat-system-design.md)；产品 / 单机三人队 / 角色池 / 奖励边界归 [2026-05-11 总规格](2026-05-11-kemo-card-design.md)；**词典（Glossary）**界面与词条目录归 Global 功能规格；UI 管理器与场景约定归 [2026-05-15 UI 管理器规格](2026-05-15-ui-manager-design.md)；Toast 组件本身归 [2026-09-21 Global 规格](2026-09-21-global-mod-design.md)。

## 本文承载的下级规格（2026-09-21 合并并归档）

下列**已实装**的 Run 域下级规格已并入本文，不再单独维护；原件归档至 `Doc/archive/superpowers/specs/<同名文件>`：
`2026-08-04-run-save-continue-design.md`（整篇）→ §10；`2026-09-21-pause-menu-and-glossary-design.md`（仅 ESC 系统菜单部分，词典部分归 Global 功能规格）→ §11；`2026-09-21-run-team-editor-design.md`（整篇）→ §12；`2026-09-19-buff-potential-chain-system-design.md`（仅 §4 团体潜能）→ §13。
被并入章节的标题均保留其**原段号**标注（形如「（原 §3）」），使 `Src/` 与 `Doc/` 中按段号引用规格的注释继续可定位。

> **段号约定**：本文既有 §1–§9 的段号**保持不变**（`Src/` 与 `Doc/` 存在按段号引用本文的注释，例如 `run-mod-design §5`），因此并入的四个下级规格以**追加**方式编号为 §10–§13；各小节括号内标注原规格段号。

---

## 概述

Run Mod 管理一次游戏流程（Run）中跨战斗、跨事件持续存在的所有数据和逻辑。采用怪物火车式循环模型：数轮事件/奖励 → 强力战斗 → 重复 2-3 环（环数等可由故事脚本白名单覆盖，见总规格）。

定位为 combat 模块的上层编排者，通过 MVC 模式组织，与项目现有的 `GlobalMod` 架构保持一致。

> **权威冲突**：玩法边界以 [2026-05-11-kemo-card-design.md](./2026-05-11-kemo-card-design.md) 为准。下文若与总规格冲突（尤其奖励分发、CardCollection 语义、开局角色、潜能/被动、SharedHp 生命周期、修饰归属），以总规格为准并以下文「已对齐」段落为准。

---

## 1. 模块结构与架构

### 目录结构

```
Src/mod/run/
├── RunMod.cs                  # Run级数据持有（继承 BaseMod）
├── RunController.cs           # Run生命周期编排（继承 BaseController<RunMod>）
├── RunRuntime.cs              # 当前 Run 会话门面（CreateNew / Abandon）
├── RunDto.cs                  # 可序列化的 Run 快照（存档用）
├── PlayerRunState.cs          # 每个槽位的玩家私有数据
├── PlayerRunStateDto.cs       # PlayerRunState 的可序列化快照
├── RunConstants.cs            # Run常量（上阵上限、奖励数量等）
├── ERunPhase.cs               # Run阶段枚举
│
├── save/
│   └── RunSaveService.cs      # Run存档的序列化/反序列化
│
├── reward/
│   └── RunRewardDistributor.cs # 奖励分发逻辑
│
├── Ui/
│   ├── StorySelectDlg.cs/.tscn  # 选故事界面（Dialog）
│   └── RunMainWin.cs/.tscn      # Run 主界面（Window 壳）
│
└── events/
    └── RunEventBus.cs          # Run级事件定义
```

### 核心类型关系

```
RunMod (BaseMod)
├── [共享] RunId, StoryId, CurrentRing, MaxRing, Phase, RunSeed
├── [共享] ExperiencedBattles ── 账本（去重用，见总规格 4.3）
├── [共享] BattleHistory ── 战斗统计与每环胜利记录（与奖励账本分离）
├── [共享] CharacterPool ── List<CharacterInstance> ── 全队共享角色池（定义唯一；重复获得 → 星级 +1）
├── [共享] CardCollection ── HashSet<string> ── 全队共享卡牌收集
├── [共享] SharedGold ── int ── 全队共享金币
├── [共享] SharedModifiers ── List<RunSharedModifierDto> ── 全队共享 Run 修饰
├── [共享] Items（CombatItemInventory）── 遗物列表 + 五槽消耗品
├── [共享] Map / ReservedEventIds ── 双路线地图与事件预留
└── PlayerStates[3] ── 按槽位索引（0-2），每槽位独立数据
         ├── ActiveCharacter ── 当前上阵角色（从共享池选取，null=未上阵）
         ├── Modifiers       ── 该槽位的 Run 修饰器列表
         └── EventFlags      ── 该槽位的事件标记

ActiveParty 是计算属性：
  PlayerStates[0..3].ActiveCharacter   ── 全部4个必须非null才能进入战斗
```

**金币存储规则**：全队共享，存 `RunMod.SharedGold`（联机按槽位分账的方案已移除，历史见归档）。

> **联机已移除，历史见归档**：`IsMultiplayer` / `PlayerControllers` / `SlotOwnership` / 槽位金币 / 槽位控制权分配与转移在 `Src/mod/run/` 中已不存在；上表只保留现行单机形态。

### 架构关系

```
RunController (编排者)
├── → RunMod (数据持有)
├── → RunSaveService (持久化)
├── → RunRewardDistributor (奖励逻辑)
└── → CombatSimulationFactory.TryCreate() (创建战斗)

RunController 是 Run 的唯一对外入口，所有操作通过它进行。
```

---

## 2. Run 生命周期与阶段流转

### ERunPhase

```
Init        ── Run创建：奖励分发、初始化角色池和编队
Event       ── 事件阶段：展示事件选项、玩家选择
Reward      ── 奖励结算：事件选择结果生效、分发奖励
Battle      ── 战斗阶段：创建 CombatSimulation、战斗进行中
BattleEnd   ── 战斗结算：处理战斗结果、收集战利品
RingEnd     ── 环结束：判断进入下一环或结束Run
Finished    ── Run结束（终态，用于结算和成就判定）
```

### 阶段流转

```
Init → Event → Battle ── 胜利 → RingEnd ──（NextRing，仍有下一环）→ Event
                  │
                  └── 失败 → 回滚快照 → Event

所有阶段均可通过 RunController.AbandonRun() 跳转到 Finished。
Reward / BattleEnd 为旧存档 / 调试兼容状态；正常流程由 Event 直接进入 Battle。
```

> **2026-11-25 实现收口**：`RunMod.Phase` 对外只读（`internal set`），正常流程只经 `RunController` 的显式命令迁移：
> `EnterExploration()`（地图节点切换 / 事件结算回到 Event，战斗 / RingEnd / Finished 不可用）、
> `StartBattle()`（Init / Event 或兼容的 Reward → Battle，**成功创建战斗后才改阶段**）、
> `EndBattle(bool)`（Battle/BattleEnd → RingEnd 或回滚后的 Event）、
> `NextRing()`（仅 RingEnd 且仍有下一环时 → 下一环 Event）、`AbandonRun()`（→ Finished）。
> 正常流程不再"先临时置 Reward 再开战"；`Reward` 只保留旧存档 / 调试兼容。调试面板统一走
> `RunController.ForceSetPhase()`，业务代码不得直接写 `Phase`。

### 战斗失败回滚机制

```mermaid
flowchart LR
    Reward --> preSnapshot["RunController 创建快照 (RunDto)"]
    preSnapshot --> Battle["Battle"]
    Battle --> BattleEnd["BattleEnd"]
    BattleEnd --"失败"--> rollback["RunMod.RestoreFrom(快照)"]
    rollback --> Event
    BattleEnd --"胜利"--> RingEnd
```

- `RunController.StartBattle()` 调用时内部创建 `_battleSnapshot = RunMod.ToDto()`（纯内存操作）
- `RunController.EndBattle()` 检测到失败时执行 `RunMod.RestoreFrom(_battleSnapshot)` 回滚
- 战斗中消耗的药水/金币、修饰 charges、临时获得等 **全部撤销**（总规格：失败 = 纯时间成本，完整快照回滚）
- 回滚后 Run 回到 Event 阶段，玩家可调整编队后重新战斗；无失败资源税、可无限重试

### RunController 公开 API

> 权威签名以 `Src/mod/run/RunController.cs` 为准；下表只列现行成员。联机 / 潜能相关条目（`CreateRun(..., isMultiplayer)` / `GetGold(slotIndex)` / `TransferGold` / `AssignSlot` / `OnPlayerDisconnected` / `SwapSlotOwnership` / `AllSlotsAssigned` / `GetSlotsForPlayer` / `BeginEventPhase` / `SelectEventOption` / `ApplyEventRewards`）已随单机重构移除，历史见归档。阶段迁移命令的约束见上节「2026-11-25 实现收口」。

```csharp
// 生命周期（storyId 必选：Run 开始前必须选定故事脚本，总规格 4.1）
RunDto CreateRun(string storyId, HostRng rng, IReadOnlyList<CharacterDto> candidates, int? maxRing = null);
RunDto LoadRun(RunDto dto);
RunDto AbandonRun();

// 队伍管理
// 角色池管理（全队共享）
bool AddToCharacterPool(CharacterInstance character);   // 重复定义 → 原实例星级 +1 并返回 false
bool RemoveFromCharacterPool(string instanceId);
// 编队（按槽位，从共享角色池中选择）
bool SetActiveCharacter(int slotIndex, int poolIndex);
bool UnsetActiveCharacter(int slotIndex);
// 卡牌收集（全队共享）
bool AddCard(string cardId);
bool RemoveCard(string cardId);
// 金币（全队共享 SharedGold）
int GetGold();
bool SpendGold(int amount);
bool AddGold(int amount);
// 校验
bool ValidateParty();                                         // 4个槽位全部非null

// 战斗
CombatSimulation StartBattle(GameDefinitionRegistry definitions, HostRng rng, int runSeed, string? battleId = null);
CombatSimulation RestartBattle();
CombatSimulation RestartTurn();
bool EndBattle(bool won);                                     // true=失败且实际回滚；false=胜利或无快照可回滚

// 流程控制（2026-11-25：Phase 对外只读，仅以下命令可迁移）
ERunPhase Phase { get; }
bool EnterExploration();                                     // → Event；Battle/BattleEnd/RingEnd/Finished 不可用
bool NextRing();                                             // 仅 RingEnd 且仍有下一环 → 下一环 Event
internal void ForceSetPhase(ERunPhase phase);                // 调试绕过入口；业务代码禁用
bool HasNextRing();

// 持久化
void EnableAutoSave(RunSaveService saveService);   // 注入自动保存（实现修订 2026-08-04，完整闭环见 §10）
bool Save(RunSaveService saveService);
bool TryLoad(RunSaveService saveService, out RunDto dto);
```

---

## 3. 数据模型

### RunDto（可序列化快照）

```csharp
public sealed record RunDto
{
    // 标识
    public string RunId { get; init; }
    public string StoryId { get; init; }               // Run 开始前必选的故事脚本 id（总规格 4.1）
    public int SchemaVersion { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }

    // 进度
    public int CurrentRing { get; init; }
    public int MaxRing { get; init; }
    public ERunPhase Phase { get; init; }
    public int RunSeed { get; init; }
    public string RngStreamState { get; init; }        // 宿主 RNG 流状态（可复现，总规格 5.3.1）

    // 多人（IsMultiplayer / PlayerControllers / SlotOwnership 已随单机重构移除，历史见归档）

    // 全队共享
    public List<CharacterPoolEntryDto> CharacterPool { get; init; }    // 全队共享角色池
    public List<string> CardCollection { get; init; }                  // 全队共享卡牌收集
    public int SharedGold { get; init; }                               // 全队共享金币
    public List<RunSharedModifierDto> SharedModifiers { get; init; }   // 全队共享 Run 修饰：技能引用 + 参数 + charges

    // 账本（去重用，总规格 4.3；仅不可逆提交点写入）
    public List<string> ExperiencedBattles { get; init; }              // 已胜利入账的战斗定义 id
    // 事件去重当前实现为 ReservedEventIds（地图生成时入选即入账）；ExperiencedEvents 尚未落地。

    // 当前阶段未提交的选项（若存在；事件/奖励选项刷新后尚未生效时随档保存，总规格 5.3.1）
    public PendingChoiceDto? PendingChoice { get; init; }

    // 每槽位玩家私有数据（length=3，全队共享数据不在此处）
    public List<PlayerRunStateDto> PlayerStates { get; init; }

    // 共享历史（与奖励账本分离；Ring + Won 防止同环重复完成战斗）
    public List<BattleRecordDto> BattleHistory { get; init; }

    // 诊断（总规格 5.3.1：加载不一致须提示风险）
    public Dictionary<string, string> DefinitionVersions { get; init; } // 各管理器内容版本/哈希摘要
}
```

> **存档 schema 以 v5 为准**，现行字段以 `Src/mod/run/RunDto.cs` 为准；本节其余 DTO 块为历史字段概览（`PlayerControllerDto` 已移除，`RngStreamState` / `ExperiencedEvents` / `PendingChoiceDto` / `DefinitionVersions` 等字段在现行 `RunDto` 中未见，需人工确认是否仍属设计契约）。

### PlayerRunStateDto

```csharp
public sealed record PlayerRunStateDto
{
    public int? ActiveCharacterIndex { get; init; }    // 共享池中索引，null=未上阵
    public List<RunModifierDto> Modifiers { get; init; }   // 历史每槽位 float 修饰袋；现行运行时不写入，保留仅为旧档兼容
    public Dictionary<string, object> EventFlags { get; init; }
}
```

> 槽位金币 `Gold`（仅多人模式）已随联机移除，`PlayerRunState` / `PlayerRunStateDto` 中均不存在该字段。

### CharacterPoolEntryDto

```csharp
public sealed record CharacterPoolEntryDto
{
    public string DefinitionId { get; init; }
    public string InstanceId { get; init; }
    public List<string> DefinitionCardIds { get; init; }   // 角色定义自带卡牌
    public List<DeckSnapshotDto> Decks { get; init; }
    public int CurrentDeckIndex { get; init; }
    public int Stars { get; init; }                        // 局内星级 [0,2]，见总规格 §4.5.2
}

public sealed record DeckSnapshotDto
{
    public List<string> CardIds { get; init; }
}
```

> `PotentialLiberation`（整数潜能 [0,100] + 六档阈值）属已被取代的旧模型，在 `Src/mod/run/RunDto.cs` 中已不存在；现行角色成长字段为 `Stars`，见 §13。

### RunModifierDto / RunSharedModifierDto

> **已对齐总规格 4.7**：共享修饰是开战技能引用 + 参数 + charges，不再是 float 数值袋。现行代码将两者拆为：
> `RunSharedModifierDto`（共享层，实际使用）与 `RunModifierDto`（每槽位历史 float 袋，仅旧档兼容、运行时不写入）。

```csharp
public sealed record RunSharedModifierDto
{
    public string SkillId { get; init; }      // 开战释放的技能引用
    public Dictionary<string, object>? Params { get; init; }
    public int Charges { get; init; }         // <=0 常驻；>=1 消耗型
}

public sealed record RunModifierDto
{
    public string ModifierId { get; init; }   // 稳定 id（仅旧档）
    public float Value { get; init; }         // 历史 float 数值
    public string Source { get; init; }
}
```

### BattleRecordDto

```csharp
public sealed record BattleRecordDto
{
    public string BattleId { get; init; }
    public bool Won { get; init; }
    public int TurnsUsed { get; init; }
    public int DamageDealt { get; init; }
    public int DamageTaken { get; init; }
}
```

### PendingChoiceDto

```csharp
public sealed record PendingChoiceDto
{
    public string SourceId { get; init; }        // 产生选项的事件/奖励来源定义 id
    public List<string> OptionIds { get; init; } // 已刷新但未生效的选项（不入账本，可再次出现）
}
```

### RunConstants 常量

```csharp
public static class RunConstants
{
    public const int SlotCount = 3;              // 上阵槽位数
    public const int DefaultMaxRings = 3;         // 缺省环数上限（故事可覆盖）
    public const int DefaultRolePackSize = 5;     // 单定位卡包张数
    public const int DefaultAllRolesPackSize = 5; // 每定位各一张卡包张数
}
```

> 联机常量（`MaxPlayers` / `MaxSlotsPerPlayer` / `MinSlotsPerPlayer`）与旧潜能常量（`PotentialPerDuplicate = 20` / `MaxPotentialLiberation = 100`）在现行 `RunConstants` 中已不存在；重复角色的现行成长规则是**星级 +1**（上限 2），见总规格 §4.5.2。

### 关键设计决策

- **CharacterPool 与 CardCollection 全队共享**：所有槽位共享同一角色池和卡牌收集。各槽位从中选择上阵角色和构建卡组。开局无预置池：角色由故事脚本与中途奖励填充（总规格 §4.5.4；原每槽 3 选 1 的 Init 流程已取消）。
- **角色定义唯一**：池内同一定义最多 1 实例；重复获得 → 原实例**星级 +1**（上限 2，不可降低）；满星后再重复静默吞掉（`RunController.AddToCharacterPool` 返回 false）。被动按 `character.Stars >= passive.RequiredStars` 解锁，见总规格 §4.5.2 与 §13。
- **进入战斗的硬约束**：`ActiveParty` 全部 3 个槽位（`RunConstants.SlotCount`）的 `ActiveCharacter` 必须非 null（`ValidateParty()`）；每槽卡组须通过总规格 4.6 校验（1–10 张、专属/`ERole`、升级链最高阶、每 id≤1）。
- **CardCollection vs Deck.CardIds**：`CardCollection` 是 **解锁/配方**（可含升级链多阶 id），不是稀缺实体库存；`Deck.CardIds` 是「编入当前卡组」且须为收集上 **可编入最高阶** 的子集。链升阶时各卡组旧 id **自动替换**为新最高阶。两者都需要存档以支持回滚。换人仅环间/事件；战斗中不可换。
- **ActiveParty 不单独存储**：由各 PlayerRunState 的 ActiveCharacter 拼合计算得出。
- **存档不存完整 CharacterInstance**：只存 DefinitionId + InstanceId + DefinitionCardIds + Decks + CurrentDeckIndex + Stars，重建时通过定义ID加载角色自带卡牌，再恢复卡组与星级。
  > **2026-09-21 合并（实现修订）**：读档重建角色实例时须按 `definitionId` 从**内容注册表**取回完整定义（显示名 / 元素 / 种族 / 职业 / 能量 / 被动），取不到才回落到存档内的最小快照；`RunMod.RestoreFrom` 接受 `definitionResolver`，见 §12.7。存档字段侧同时以 `DefinitionCardIds` 承载角色定义自带卡牌。
- **SchemaVersion 硬校验**：现行版本为 **v5**（`RunDto.CurrentSchemaVersion = 5`）。加载时 `SchemaVersion != 5` 的存档会被拒绝并回退，**不做 v1–v4 自动迁移**；`RunDto.Normalize()` 只补齐 null 集合与槽位长度，不升级版本。

---

## 4. RunSaveService

### 接口

```csharp
public sealed class RunSaveService
{
    public RunSaveService(string directoryPath, Action<string>? logWarning = null);
    public bool Exists { get; }
    public RunDto? LoadOrDefault();
    public bool Save(RunDto dto);
    public void Delete();
}
```

### 文件布局

```
user_data/saves/run/          # 运行时接线目录（RunRuntime 静态持有）
├── <run_id>.json         # 运行中的存档
├── <run_id>.bak.json     # 备份（原子替换保留）
└── <run_id>.tmp.json     # 临时文件
```

> 实现修订（2026-08-04）：目录为 `user://saves/run`（`RunRuntime` 懒加载 `SaveService`），与全局存档 `user://saves` 分离。存储模型与接线细节见 §10.2 / §10.3。

### 原子写策略

与 `GlobalSaveService` 一致：`临时文件写入 → File.Replace() 原子替换 → 旧文件变备份`。JSON 损坏时降级到备份文件。

### 单槽存档语义

- `RunRuntime.SaveService`：单槽覆盖写，同一时刻只有最近一局有效。
- 新 Run（`RunRuntime.CreateNew`）先删旧档再建新 run，避免旧 RunId 文件残留。
- `RunRuntime.Abandon()` 连带删档，「继续游戏」不再指向已放弃的档。

### 快照与回滚

- `RunMod.ToDto()` — 完整导出当前状态为 `RunDto`
- `RunMod.RestoreFrom(RunDto)` — 从快照恢复
- 战斗前快照为内存中的 `RunDto` 对象，不写磁盘
- 存档仅通过 `RunController.Save()` 触发，在关键阶段切换间隙自动调用

> **2026-09-21 合并（实现修订）**：`RunMod.RestoreFrom` 现接受 `definitionResolver`（按 `definitionId` 从内容注册表取回完整角色定义），`RunController` 的 `LoadRun` / `TryLoad` / 战斗快照回滚三条路径都会带上它，见 §12.7。

### 自动保存

- `RunController.EnableAutoSave(RunSaveService)` 注入自动保存服务。
- 阶段切换点（`CreateRun` / `NextRing` / `EndBattle` 胜利分支）调用 `AutoSaveIfSettled()`；**战斗中（Battle/BattleEnd）不落盘；战斗失败不做自动保存**（存档保持战前状态）。
- 静默：自动保存不弹 Toast。
- 退出前：`RunMainWin.OnClose()` 中若非战斗且非 Finished 再存一次；放弃走删档。

> 本节与 §10.4 同源且规则一致，完整闭环（按钮布局、MenuWin 接线、翻译键、边界与异常）以 §10 为准。

---

## 5. 奖励系统 (RunRewardDistributor)

### 5.0 每环一场战斗与随机池（2026-10-10）

- 每个 ring 一场战斗，内部可包含多波和多个敌人生命条。`StoryDto.ringBattlePools` 定义按环隔离的加权候选；`RingBattleSelector` 使用 Run 种子与故事 / 环派生随机流，并按战斗 ID 排序，确保重试、读档及内容加载顺序变化不重抽。
- `RunController.StartBattle` 未传 ID 时选择本故事本环池；配置了故事池但缺少本环池会明确报错，不回落到其他环。旧内容未配置故事池时保留唯一战斗推导。显式战斗 ID 为调试入口，不经过随机池。
- 胜利记录保存真实 `BattleId` 与 `Ring`。同环已有胜利记录则拒绝再次开战；旧存档 `Ring = 0` 时兼容 `battle_r{ring}` 记录。胜利进入 RingEnd，下一环才能再开战；失败可以重试。
- 肉鸽模式 `base-rogue` 的 ring1 池加入「初启的兄弟」(`awakening_brothers`)，权重 1；其他环不含此战斗。当前只配置这一项，加入其他候选后按权重随机。胜利奖励暂为空，等待后续内容设计，不擅自添加金币或卡牌。
- ring2 池加入「森林黑熊来袭」(`forest_black_bears`)，权重1，其他环不含此战斗；包含三波黑熊与精英／首领多生命条，具体行为见战斗规格。每环仍只进行一场战斗；当前 ring1、ring2 各只有一个候选。黑熊战斗奖励暂为空。
- ring3 池加入「发现不死恶灵」(`undead_discovery`)，权重1，其他环不含此战斗；两波、恶念三条生命与动态召唤，具体行为见战斗规格。ring3 当前也只有一个候选，胜利奖励暂为空。

### 接口

```csharp
public sealed class RunRewardDistributor
{
    // 创建Run时的初始角色奖励
    public CharacterSelectionResult SelectInitialCharacters(
        IReadOnlyList<CharacterDto> candidatePool, int pickCount, HostRng rng);

    // 一次 Reward 生成 K 次细粒度奖励（不绑槽，进共享层；K 默认 3，可被故事覆盖）
    public SoloRewardSet GenerateSoloRewards(
        RunMod run,
        GameDefinitionRegistry definitions,
        int ringIndex,
        int rewardCount,   // = K
        HostRng rng);

    // 应用单个玩家选择
    public void ApplyReward(PlayerRunState player, RewardOptionsDto options, int selectedIndex);
}
```

> 联机绑槽路径 `GenerateRewards(playerStates, ...)` 已随单机重构移除，历史见归档。**待人工确认**：`RunRewardDistributor` 本身当前未在代码中实装（`Src/mod/run/reward/` 为空目录，全仓无引用），本节保留其设计契约。

### 奖励类型与归属

| 奖励类型 | 归属 | 说明 |
|---|---|---|
| Character | 全队共享 CharacterPool | 新人入池（星级 0）+ 初始卡写入；重复 → 星级 +1（上限 2）；满星后再重复静默（总规格 4.5 / §4.5.2） |
| Card | 全队共享 CardCollection | 投放链 **最低 id**；重复则链升级并 **自动替换卡组**；满级移出投放池（总规格 4.6） |
| Gold | 全队共享 SharedGold | 首发仍投放；花费面见商店·道具规格；落地前默认不可耗尽 |
| Modifier | 全队共享 SharedModifiers | 技能引用 + charges（总规格 4.7） |
| Heal | **已废除** | 非战斗无 SharedHp；开战恒满血。战前增益改用修饰或开战技能 |
| Potion/Item | 外移商店·道具规格 | 总规格仅占位；若已实装则失败回滚含其状态 |

### 分发策略

- **不绑槽**：每次 Reward 默认 **K=3** 次细粒度奖励进入共享层（`CardCollection` / `SharedGold` / `SharedModifiers` 等）。K 可由故事白名单覆盖，**不以「每槽一份」为权威**。
- **Init 特例（开局）**：原「每槽角色 3 选 1、凑不出 4 人 Fatal」流程已随单机三人队重构取消（总规格 §4.5.4）；开局角色池为空，由故事脚本与中途奖励填充。
- 旧表述「遍历 4 槽各 1 份 = 4 份」与联机绑槽策略（`rng.Fork("reward.p{slot}")`）均已废弃。
- **空 Reward**：单次细粒度抽取可发空；不强制用金币等类型凑满 K。

### RunModifier 在战斗中的生效

> **已对齐总规格 4.7 / 2.2**：废除「Dictionary 数值袋注入 ASC」。修饰在 BattleStart 经技能管线释放。

```
RunController.StartBattle()
├── 创建 CombatSimulation（party / runSeed / …；无 runModifierValues 数值袋）
├── BattleStart 自动技能（顺序写死）：
│       1) 被动：槽 0→2，角色当前星级已解锁被动
│       2) 修饰：全队 SharedModifiers（List<RunSharedModifierDto>）按插入序释放 SkillId
│       3) 遗物：BattleStartSkillRefs
│       4) 冻结并补满队伍共享 HP（MaxSharedHp）
└── 进入首个玩家阶段
```

- **charges 扣减**：仅在 **战斗胜利不可逆结算** 时对 `charges >= 1` 的条目 `-1`，结果 `< 1` 则移除；`charges <= 0` 常驻不扣；同时把本场战斗写入 `ExperiencedBattles`（供 `RingBattleSelector` 同 Run 优先去重，全打过时回落全池）并在 `BattleRecordDto` 记录实际 `TurnsUsed`。
- **失败回滚**：战前快照恢复修饰列表（含 charges）与 `ExperiencedBattles`，与消耗品/金币一致。

---

## 6. RunController 内部状态机

### 私有字段

```csharp
public sealed class RunController : BaseController<RunMod>
{
    private RunDto? _battleSnapshot;      // 战斗前快照
    private CombatSimulation? _simulation; // 当前战斗引用
    private RunSaveService? _autoSaveService; // 自动保存服务（可选注入）
}
```

### 控制权管理方法内部逻辑

> 联机已移除，历史见归档：`AssignSlot` / `OnPlayerDisconnected` / `SwapSlotOwnership` 及其 `SlotOwnership` / `PlayerControllers` 依赖在代码中已不存在。

### 关键方法内部逻辑

**CreateRun：**
1. `RunId = Guid.NewGuid()`；固化 `StoryId`（未提供合法故事脚本 id → 拒绝创建）
2. `RunSeed = rng.RunSeed`（`HostRng` 暴露构造时传入的 seed；**手写 seed 语义**：UI 用用户输入 seed 构造 `HostRng`，`>= 0` 原样落库；`-1` 随机时由上层以随机值构造）；`MaxRing` 缺省取 `RunConstants.DefaultMaxRings`
3. 清空共享金币 / 道具 / 地图 / 保留事件 / 已历战斗 / 共享修饰；**不预置角色池**（`candidates` 当前只做非空校验、不消费；角色由故事脚本与中途奖励填充，见总规格 §4.5.4）
4. `Phase = Event`，`CurrentRing = 1`，随后自动保存

**StartBattle：**
1. `ValidateParty()` — 全部 3 个槽位的 `ActiveCharacter` 必须非 null；卡组通过 4.6 校验
2. `_battleSnapshot = Model.ToDto()` — 保存快照
3. 创建 `CombatSimulation`；BattleStart：先被动后修饰（总规格 2.2 / 4.7）
4. `Phase = Battle`

**EndBattle：**
1. `_simulation.Dispose()`
2. 胜利：收集战利品 → 共享 `CardCollection` / 星级 / SharedGold·SharedModifiers（charges 扣减）更新；**该战斗定义 id 写入 `ExperiencedBattles`**（不可逆入账，总规格 4.3），`Phase = RingEnd`
3. 失败：`Model.RestoreFrom(_battleSnapshot)`（完整回滚，含修饰 charges），**不写入账本**，`Phase = Event`

**账本写入（总规格 4.3）：**
- 战斗：仅胜利进入不可逆结算时写 `ExperiencedBattles`；失败回滚不入账，同战可再遇。
- 事件：现行实现于地图生成时把入选事件写入 `ReservedEventIds` 去重（含未选择路线），不区分「已生效」与「仅刷新」；原设计中的 `ExperiencedEvents` 账本与 `ApplyEventRewards` 提交点尚未落地。
- 卡牌 / 药水允许重复刷新，不进账本（升级链另按总规格 4.6）。

**AbandonRun：**
1. 如果有活跃的 `_simulation`，先 `Dispose()` 并丢弃战斗结果（不回滚）
2. `Phase = Finished`

---

## 7. 多人与控制权管理

> 联机已移除，历史见归档（`Doc/archive/superpowers/specs/2026-05-11-kemo-card-co-op-roguelike-design.md`、`2026-08-04-multiplayer-save-impact.md`）：控制权模型 / 阶段约束 / 金币分槽 / 掉线处理 / RPC 通信全部内容对应的代码成员（`SlotOwnership` / `PlayerControllers` / `AllSlotsAssigned` / `AssignSlot` / `OnPlayerDisconnected` / `SwapSlotOwnership` / `TransferGold`）已不存在。
>
> 本章原「阶段约束」表中仍然生效的两条已并入现行章节：`Phase ∈ {Battle, BattleEnd, Finished}` 禁止队伍编辑 → §12.5；Battle / BattleEnd 阶段禁用保存系按钮与「保存并退出」 → §10.5.3、§11.2。

---

## 8. 与现有模块的对接点

| 对接点 | 说明 |
|---|---|
| `CombatSimulationFactory.TryCreate()` | 传入 ActiveParty + RunSeed 等创建战斗；**不再**传入 float 修饰数值袋。BattleStart 被动/修饰由 RunController 按总规格顺序经技能管线触发 |
| `CharacterInstance` | 角色池成员类型，已完整支持定义绑定和卡组管理 |
| `GlobalSaveService` | RunSaveService 复用其原子写模式 |
| `BaseMod / BaseController` | 继承项目 MVC 基础框架 |
| `GlobalModController` / 条件引擎 | 选故事时经 `GlobalPersistentCondContext` 求值 `StoryDto.unlock`（见条件规格 §8） |
| `UIManager` | 选故事（Dialog）与 Run 主界面（Window）经 `RunMod.GetUIRegistrations()` 注册 |

---

## 9. Run 界面流程（选故事 → 主界面）

| 步骤 | 界面 | 行为 |
|---|---|---|
| 1 | 主菜单「新游戏」 | 打开选故事 Dialog（`Src/mod/run/Ui/StorySelectDlg`） |
| 2 | 选故事 | 列表 = `GameDefinitionStore.Stories` 全量；按 `StoryDto.unlock` + Persistent 条件求值判定可玩；**未通过可选中预览详情，但确定按钮不可用**；右侧显示故事名 / 作者 / 所属 Mod（Registry owner）/ 模式 / 描述，未满足条件时显示条件提示。模式取 `StoryDto.singlePlayerOnly`（`UI_STORY_MODE_SINGLE` / `UI_STORY_MODE_COOP`）——**历史残留字段，无联机实现** |
| 3 | 选故事 · Seed | 输入默认 `-1`（随机），`>= 0` 视为手写 seed（精确成为 `RunSeed`） |
| 4 | 确定 | `RunRuntime.CreateNew(storyId, seed, candidates)`（`candidates` 暂空）→ 关闭选故事 → 打开 Run 主界面 Window（`RunMainWin`） |
| 5 | Run 主界面（壳） | 显示故事名、阶段、环/MaxRing、Seed、金币（`SharedGold`）；右下角「保存 / 保存并返回主菜单 / 快速读取存档 / 放弃 Run」（实现修订 2026-08-04）；战斗中（Battle/BattleEnd）保存系按钮禁用；放弃 → 确认 Alert → `RunRuntime.Abandon()`（删档）→ 回主菜单 |
| 6 | 后置 | 环地图、事件 / 奖励 / 编队 / 战斗入口、开局选人：后续里程碑落地，不在本界面范围 |

- `RunRuntime`（`Src/mod/run/RunRuntime.cs`）为当前 Run 会话门面：持有 `RunController` 单例，`CreateNew` 销毁旧会话并构造新 `HostRng`。
- 运行期状态读取走 `RunRuntime.Current`，UI 不直接构造 `RunController`。
- **存档门面（实现修订 2026-08-04）**：`RunRuntime.SaveService` / `HasSave` / `SaveCurrent()` / `TryLoadLatest()` / `ClearSave()`；`CreateNew` 前删旧档并 `EnableAutoSave`；`Abandon` 删档。主菜单「继续游戏」（`MenuWin.LoadBtn`）经 `HasSave` 置灰、`TryLoadLatest` 恢复。

> **2026-09-21 合并（界面增补）**：步骤 5 的右下角按钮列表此后继续追加 **「队伍」（`UI_RUN_TEAM_EDIT`）**（见 §12.1）；步骤 5/6 的按钮布局、交互与禁用规则全文见 §10.5；Run 内随时按 ESC 的系统菜单见 §11；保存/继续的存储模型与自动保存时机见 §10.2 / §10.4。

---

## 10. Run 存档闭环（保存 / 继续 / 自动保存）

> **来源**：整篇并入 `2026-08-04-run-save-continue-design.md`（原件 §1–§9 → 本节 10.1–10.9），状态：**已实装**。联机影响评估见归档 `2026-08-04-multiplayer-save-impact.md`（非实现规格）。

将当前「只写 `RunSaveService` 却从未接线」的存档基础设施落地为完整闭环：Run 主界面新增保存/快速读取/保存并返回按钮，主菜单「继续游戏」入口接线，阶段切换与退出自动保存，放弃 Run 删除存档。战斗中禁止保存。

### 10.1 目标与非目标（原 §1）

**目标**

- **单存档槽**：`user://saves/run/`，覆盖式写入，原子写 + 备份（复用既有 `RunSaveService`）。
- **RunMainWin 新增按钮**（右下角纵向四连）：
  1. 保存（弹 Toast）
  2. 保存并返回主菜单（不弹 Toast）
  3. 快速读取存档（不弹 Toast；失败弹 Toast）
  4. 放弃 Run（既有，确认弹窗）
- **MenuWin「继续游戏」**：绑定加载最近存档；无存档时按钮置灰。
- **自动保存**：阶段切换逐处调用 + 退出前非战斗再存一次；**静默不弹 Toast**。
- **放弃 Run → 删档**。
- **战斗（Battle/BattleEnd）禁存**：保存系按钮禁用。

**非目标**

- 多存档槽位、存档命名/列表 UI。
- 战斗中保存（战斗进度序列化）——战斗中按钮禁用。
- 自动保存的 Toast / 保存时间角标。
- 联机存档权威、掉线恢复（已随联机移除，历史见归档）。

### 10.2 存储模型（原 §2）

#### 目录与文件（原 §2 目录与文件）

```
user://saves/run/          ← RunRuntime 静态持有
├── <run_id>.json          # 运行中存档
├── <run_id>.bak.json      # 备份（原子替换保留）
└── <run_id>.tmp.json      # 临时文件
```

- 复用 `RunSaveService`（原子写：tmp → File.Replace → bak；损坏降级 bak）。
- `RunRuntime` 静态持有 `RunSaveService`，构造目录 `ProjectSettings.GlobalizePath("user://saves/run")`。

#### 单槽语义（原 §2 单槽语义）

- `RunSaveService.Exists` 判定是否有存档。
- 新增 Run 时覆盖写（同一个 RunId 文件），同一时刻只有最近一局有效。
- 加载走 `RunSaveService.LoadOrDefault()`。

### 10.3 运行时会话门面（RunRuntime 扩展）（原 §3）

`RunRuntime`（`Src/mod/run/RunRuntime.cs`）新增：

```csharp
private static RunSaveService? _saveService;

public static RunSaveService SaveService => _saveService ??= new(GetRunSaveDir());

public static bool HasSave => SaveService.Exists;

public static void SaveCurrent()   // 若 Current != null：Current.Save(SaveService)
public static bool TryLoadLatest() // 读档恢复，成功返回 true
public static void ClearSave()     // 删除存档
```

#### 行为约定（原 §3 行为约定）

| 方法 | 行为 |
|------|------|
| `CreateNew` | 保留现有：`_current?.Dispose()` → 新建。可选：创建成功后立即自动保存一次（原 §4 阶段切换，即本文 §10.4） |
| `Abandon()` | 保留现有：`_current?.Dispose()`；**新增 `ClearSave()` 删档** |
| `TryLoadLatest()` | 读 `SaveService.LoadOrDefault()`；无 RunId 返回 false；有则 `LoadRun` 恢复为当前会话 |
| `SaveCurrent()` | 当前会话 `Save(SaveService)` |

### 10.4 自动保存时机（原 §4）

决议：**阶段切换自动存 + 退出前非战斗再存；逐处调用；静默不弹 Toast**。

#### 10.4.1 阶段切换自动存（原 §4.1）

在 `RunController` 的阶段切换点逐处调用（方案 A）：

- `CreateRun` 末尾（新建后立即落盘）
- `NextRing`（进入新环）
- `EndBattle` 胜利（Phase = RingEnd）后落盘；**失败不做自动保存**（存档保持战前状态，失败视为纯时间成本、进度不推进，不落盘）

实现方式：`RunController` 新增可选 `RunSaveService? _autoSaveService` 字段 + `EnableAutoSave(RunSaveService)` 方法；各切换点调用 `AutoSaveIfSettled()`（非战斗阶段才真正 Save）。测试注入临时目录 RunSaveService。

#### 10.4.2 退出前自动存（原 §4.2）

- **正常返回主菜单（含「保存并返回」按钮路径）**：`RunMainWin.OnClose()` 中若 `RunRuntime.Current != null` 且 Phase 非 Battle/BattleEnd 且非 Finished → `RunRuntime.SaveCurrent()`。
- **放弃 Run**：走 `RunRuntime.Abandon()` → 删档，不保存。

#### 10.4.3 静默（原 §4.3）

- 自动保存不弹 Toast，不打断流程。

### 10.5 RunMainWin 按钮布局与交互（原 §5）

#### 布局（右下角 `Panel/VBoxContainer`）（原 §5 布局）

```
VBoxContainer（右下角）
├── BtnSave           # 保存
├── BtnSaveExit       # 保存并返回主菜单
├── BtnQuickLoad      # 快速读取存档
└── BtnAbandon        # 放弃 Run（既有）
```

#### 交互（原 §5 交互）

| 按钮 | 逻辑 | Toast |
|------|------|-------|
| 保存 | `RunRuntime.SaveCurrent()` | `UI_RUN_SAVED` |
| 保存并返回主菜单 | `RunRuntime.SaveCurrent()` → `Close()` → `GlobalModController.OpenMenuAsync()` | 无 |
| 快速读取 | `RunRuntime.TryLoadLatest()` → 成功刷新视图；失败 Toast | 失败时 `UI_RUN_LOAD_FAILED` |
| 放弃 | 既有确认弹窗 → `RunRuntime.Abandon()` → `Close()` → 主菜单 | 无 |

#### 战斗中禁用（原 §5 战斗中禁用）

- `UpdateView()` 中依据 `state.Phase`：Battle / BattleEnd 时禁用 **保存、保存并返回、快速读取** 三按钮（`Disabled = true`）。
- 快速读取在战斗中禁用：战斗状态在 `CombatSimulation` 中，不在 RunDto，读档会丢战斗进度；且战斗中本由新 Win 覆盖 RunMainWin，按钮不可见为常态。

> **2026-09-21 合并（判定统一）**：战斗阶段的判定统一走 `ERunPhaseExtensions.IsCombatPhase()`（与 §11.2「保存并退出」同一处定义）；§12.1 追加的「队伍」按钮与此四连按钮同处一个右下角按钮列表。

### 10.6 MenuWin「继续游戏」（原 §6）

- `MenuWin.LoadBtn`（场景已存在，翻译键 `UI_MENU_CONTINUE`）接线。
- `OnOpen`：`LoadBtn.Disabled = !RunRuntime.HasSave`（无档置灰）。
- 点击：`RunRuntime.TryLoadLatest()` → 成功则 `Close()` 菜单并 `RunUiController.OpenRunMainAsync()`；失败不动作（理论上不会发生，因无档时按钮已禁用）。

### 10.7 Toast 对接（原 §7）

- 新建 Toast 组件（见 `2026-08-04-toast-component-design.md`）。
- RunMainWin 手动保存成功 → `ToastService.Show("UI_RUN_SAVED")`。
- 快速读取失败 → `ToastService.Show("UI_RUN_LOAD_FAILED")`。

### 10.8 翻译键新增（原 §8）

`Resource/Locale/strings.csv`：

```csv
UI_RUN_SAVE,保存,Save
UI_RUN_SAVE_AND_EXIT,保存并返回主菜单,Save & Return to Menu
UI_RUN_QUICK_LOAD,快速读取存档,Quick Load
UI_RUN_SAVED,已保存,Saved
UI_RUN_LOAD_FAILED,没有可读取的存档,No save to load
```

> `UI_MENU_CONTINUE`（继续游戏）已存在。（ESC 系统菜单新增的 `UI_PAUSE_*` 键见 §11.3。）

### 10.9 边界与异常（原 §9）

- **战斗中禁存**：任何保存入口在 Battle/BattleEnd 阶段不落盘。
- **放弃删档**：`Abandon()` 连带 `ClearSave()`，避免「继续游戏」读到已放弃的档。
- **损坏档降级**：`RunSaveService` 已处理（primary 坏读→bak，仍坏→默认空 RunDto）。
- **无存档加载**：`LoadOrDefault` 返回空 RunDto → `TryLoadLatest` 返回 false → MenuWin 按钮置灰 / 快速读取弹 Toast。
- **单槽覆盖**：新 run 覆盖写同目录，不残留多档。

---

## 11. ESC 系统菜单（`RunPauseDlg`）

> **来源**：并入 `2026-09-21-pause-menu-and-glossary-design.md` 中属于 **ESC 系统菜单 / 暂停菜单 / 保存并退出到主菜单 / 退出到桌面 / 阶段门闩** 的全部章节（原件 §1 目标 1–2、§2、§4 的 ESC 部分、§5 的 ESC 与退出边界）；原文档标题「ESC 系统菜单 + 词典 设计」，状态：**已实装**（2026-09-21）。
>
> **未并入**（归 Global 功能规格）：原件 §1 目标 3、§3 词典（`GlossaryDlg`）整篇、§4 的 `UI_GLOSSARY_*` / `KW_*` 键与 `GlossaryBuilder` 守卫、§5 的词典热更条目。本文仅在 §11.2 保留「打开词典」作为菜单入口。
>
> **关系（原件文档头）**：服从[总规格](2026-05-11-kemo-card-design.md)与 [UI 管理器规格](2026-05-15-ui-manager-design.md)（§13 场景约定、§13.2 `node_paths`）；界面归属与订阅生命周期见 [ui-mod-binding 规格](2026-05-15-ui-manager-design.md)；视觉沿用 [UI 主题规格](2026-09-21-global-mod-design.md) 与[羊皮纸重设计](2026-09-21-global-mod-design.md)。

### 11.1 目标（原 §1 目标 1–2）

1. **Run 内随时按 ESC** 打开一个系统菜单；再按一次关闭（切换语义，不做"按 ESC 一定关掉最上层"的隐式栈操作）。
2. 菜单提供五个固定入口：**打开设置 / 打开图鉴 / 打开词典 / 保存并退出到主菜单 / 退出到桌面**；战斗中额外显示 **退出战斗**（回滚到战前快照并返回 Run 界面）。

> 原 §1 目标 3（词典汇总充能、属性球、共享血量、团体潜能等关键词的查阅界面）归 Global 功能规格，不并入本文。

### 11.2 ESC 系统菜单（`RunPauseDlg`，归属 Run 功能）（原 §2）

- **输入捕获**：挂在 `RunMainWin._UnhandledInput`（Run 会话期间它常驻）。用 `_UnhandledInput` 而不是 `_Input`：被弹窗/下拉框消费掉的 ESC（例如关掉 `OptionButton` 的弹出列表）不该同时把系统菜单也开起来；命中后 `SetInputAsHandled()`。
- **开/关的唯一判据**：`RunUiController.IsPauseMenuOpen()`（`UIManager.GetUIVo(id) is { IsOpen: true }`）。界面侧不另存状态，避免"两份状态不同步"。`UIVo.IsOpen` 覆盖「正在创建 → 已打开」的窗口期，因此连按 ESC 不会叠出两个实例。
- **注册**：`UIRegistration.Dialog(FeatureId, RunUiIds.PauseMenu, "Src/mod/run/Ui")` + `CacheTime = 0`（每次打开都重读当前阶段）。
- **按钮**：

| 按钮 | 行为 |
| --- | --- |
| 继续游戏 | 关闭菜单（`BaseWin.Close`） |
| 打开设置 / 打开图鉴 / 打开词典 | `GlobalModController.OpenSettingAsync / OpenCodexAsync / OpenGlossaryAsync`——三者都叠在菜单之上，关掉后回到菜单 |
| 保存并退出到主菜单 | `RunUiController.SaveAndExitToMenuAsync`：落盘 → `CloseByOwner(run, destroy: true)`（连菜单一起关）→ 回主菜单 |
| 退出战斗（仅战斗阶段显示） | 先 `AlertDlg` 二次确认（说明"放弃当前战斗、回到战前状态"）；确认后 `RunController.EndBattle(won: false)`：回滚到战前快照 → 阶段离开战斗 → `CombatWin` 随阶段自关闭 → `Close()` 本菜单，回到 Run 界面 |
| 退出到桌面 | 先 `AlertDlg` 确认（说明"最近一次自动保存之后的进度会丢失"），确认后 `GetTree().Quit()` |

- **战斗阶段禁用「保存并退出」**并说明原因：战斗态（模拟器、手牌、充能球队列）不在 Run 存档模型里，中途落盘得到的是读不回来的档。判定统一走 `ERunPhaseExtensions.IsCombatPhase()`（与 `RunMainWin` 的保存按钮、以及「退出战斗」按钮的显示条件同一处定义）。
- **跨功能调用**：Run 的界面直接调 Global 的静态打开入口。这与 `MenuWin`（Global）调 `RunUiController.OpenStorySelectAsync` 是对称的既有做法；本轮不引入新的门面层，避免为 3 个入口造一套路由。

> **与本文既有段落的关系**：「保存并退出到主菜单」是 §10.5.2 中「保存并返回主菜单」（`BtnSaveExit`：`SaveCurrent()` → `Close()` → 打开主菜单）的 ESC 菜单版入口，两者共用同一次落盘语义；战斗阶段禁用与 §10.5.3「保存系按钮禁用」同源（`ERunPhaseExtensions.IsCombatPhase()`），无冲突。

### 11.3 文案与导入（原 §4 的 ESC 部分）

- 新增键写在 `Resource/Locale/strings.csv`（原件本轮共 33 行：`UI_PAUSE_*`、`UI_GLOSSARY_*`、`KW_*`；其中 Run 归属的为 **`UI_PAUSE_*`**，含 §11.2 的禁用原因键）。
- **CSV 改动必须重新导入**才会进 `.translation`（`project.godot` 的 `locale/translations` 指向生成物）：
  `godot --headless --path . --import`。忘记这一步的表现是界面显示原始键名。
- 守卫：`LocaleIntegrityTests` 原有扫描覆盖 `Tr("KEY")` 与场景 `text = "KEY"`；本轮补一条
  `Pause_and_glossary_literal_keys_exist_in_resource_csv`，覆盖"先存进常量/局部变量再翻译"的键
  （`GlossaryBuilder` 的分组/正文键、`RunPauseDlg` 的禁用原因键），这类键原有扫描匹配不到。

> 该守卫同时覆盖词典键（`GlossaryBuilder` 的分组/正文键），其词典侧归属见 Global 功能规格；本文只声明 `RunPauseDlg` 的禁用原因键属于 Run 侧。

### 11.4 已知边界（原 §5 的 ESC / 退出部分）

- ESC 在**任何** Run 界面之上都能开菜单（含图鉴/词典/详情弹窗之上），这是"随时"的字面语义；若要改成"先关最上层"，应走 `UIStack`/`BackAsync` 的导航栈语义，另案处理。
- 「退出到桌面」不做保存：它的语义就是退出，确认框负责告知代价；战斗外每次阶段推进已有自动保存兜底（见 §10.4）。

> 原 §5 另一条「词典内容在**打开时**现算，运行中热更内容后重开即可看到新条目（无需重启）」随词典一并归 Global 功能规格。

---

## 12. Run 队伍编辑界面

> **来源**：整篇并入 `2026-09-21-run-team-editor-design.md`（原件 §1–§8 → 本节 12.1–12.8）；原文档标题「Run 队伍编辑界面 设计」，状态：**已实装**（2026-09-21）。
> **关系（原件文档头）**：服从 [2026-05-11 总规格](2026-05-11-kemo-card-design.md)（§4.5 角色池/上场、§4.6 卡牌构筑）、本文（原 2026-06-22 Run 模块规格，即本文 §1–§9）；界面层遵循 [2026-05-15 UI 管理器规格](2026-05-15-ui-manager-design.md) 与 [2026-09-19 UI 主题规格](2026-09-21-global-mod-design.md)。

### 12.1 入口（原 §1）

`RunMainWin` 右下角按钮列表末尾新增 **「队伍」（`UI_RUN_TEAM_EDIT`）** → `RunUiController.OpenTeamEditAsync()`。
入口始终可点（战斗中也能查看当前队伍），**是否允许编辑由服务层门闩判定**。

### 12.2 分层（沿用 RunDebugDlg 的成熟分工）（原 §2）

| 层 | 职责 |
|---|---|
| `RunTeamEditService`（`Src/mod/run/team/`，**不依赖 Godot**） | 槽位/角色池视图、上阵/下阵、卡组增删与校验、门闩判定、脏标记 |
| `RunTeamEditDlg` | 一级界面：槽位选项卡 + 当前上阵 + 角色池 + 详情预览；悬停刷新预览、单击进二级 |
| `RunCharacterDeckDlg` | 二级界面：该角色卡组编辑 + 上阵 |

因此全部规则都能被 NUnit 直接覆盖（`RunTeamEditServiceTests`，21 条）。

### 12.3 一级界面（原 §3）

- **顶部 3 个槽位选项卡**（`TabBar`）：标题 = 「槽位 N」+（已上阵时）角色名；点击切换当前槽位。
- **左：当前上阵**：该槽角色的头像件（`BaseCharacterItem`）+「下阵」按钮（清空槽位；开战前由 `ValidateParty` 校验满编）。
- **左栏角色成长区**：显示该角色的**星级**（`CharacterInstance.Stars` / `MaxStars`）与各被动的星级门槛 / 解锁状态（`RunTeamEditService.GetPassiveViews` + `FormatPassiveText`）；被动在 `Stars >= RequiredStars` 时**自动解锁**，无需手动操作（§12.4 被动区随之刷新）。原「团队池潜能分配 / 扣除」界面已随潜能移除（见 §13）。
- **中：可上阵角色**（`VirtualList` + `BaseCharacterItem` 模板）：显示**全部**角色池实例；已在其它槽上阵的加「已在槽位 N」徽标。
- **右：详细信息预览**：`CharacterPresenter` 立绘/动画（预留高度 120，2026-09-27 从 150 收窄，让位给下方两栏）+ 名字 + 元素/种族/职业，其下是**属性 / 技能两栏**（`SplitRow`，宽度比 **0.35 : 0.65**、**各自独立滚动**，2026-09-27）：左栏 **属性**（由当前卡组换算的 `ComputeAttributeMap`，属性名与展示顺序走 Global 的 `AttributeLabels`，`attr.<snake_case>.name`，缺键回落原始 id；核心属性在前；2026-09-25 起与卡牌详情的「卡组属性加成」共用同一口径，见 Global 规格 §12.4）；右栏 **技能** = **主动技**（`ActiveSkillTextBuilder` 逐档「名称 + 技能门槛 + 描述」，与角色详情 / 卡组编辑 / 角色悬停摘要共用）+ **被动**（`RunTeamEditService.GetPassiveViews` + `FormatPassiveText`：星级门槛 + 解锁状态 + 描述，见 Global 规格 §12.5），技能区无内容时整块隐藏、不留空标题。最下方是卡组缩略（水平 `VirtualList` + `BaseCardItem`，**悬停显示卡牌摘要**、单击打开详情），固定不随两栏滚动。
- **悬停**任一角色头像刷新预览（离开时清空 -> 回落为显示当前槽位角色）；**单击**进入二级界面。

### 12.4 二级界面（角色 → 卡组 / 上阵）（原 §4）

- 顶部：角色名标题 +「新建卡组」+ **卡组选项卡**（多套卡组，`CharacterInstance.Decks` ≤ 10 套 + `CurrentDeckIndex`），切页签即切换当前卡组。
- 左栏（Rail）：角色名标题、操作提示、**主动技区 / 被动区**、状态文案、上阵 / 关闭。
  主动技区（2026-09-26 新增）在被动区之上：技能定义经 `RunTeamEditService.GetSkill` 解析，文案口径
  `ActiveSkillTextBuilder`（名称 + 技能门槛 + 描述，与角色详情 / 角色悬停摘要共用，见 Global 规格 §12.6）；
  固定在左栏中部、内容超高时内部滚动（`RichTextLabel.scroll_active`），**没有主动技的角色整块隐藏**。
  被动区取 `RunTeamEditService.GetPassiveViews`（描述键 + 星级门槛 + 解锁状态），文案口径 `RunTeamEditService.FormatPassiveText`
  （与角色详情共用门槛前缀，见 Global 规格 §12.5）；固定在左栏中部、内容超高时内部滚动（`RichTextLabel.scroll_active`），
  **没有被动的角色整块隐藏**；解锁状态与开战挂载共用 `CharacterInstance.IsPassiveUnlocked`（判定 = `Stars >= RequiredStars`）。
- 左：当前卡组的卡片（`BaseCardItem`）——**单击移出卡组**、**长按查看卡牌详情**；显示 `n/上限` 计数与"有 N 张牌当前不可用"的校验提示。
- 右：可加入卡牌池 = **收藏 ∪ 角色专属卡**（`GetBuildableCardIds`，与 `DeckPreset` 校验同集合）——**单击加入**、**长按看详情**。
  **已在当前卡组内的牌必须显式标出**：`RunTeamEditService.GetPoolCards` 逐条给出 `InDeck`，界面据此给卡面加
  整卡遮罩（`BaseCardItem.SetOverlay`，纸色半透明 + 居中提示「卡组中已有该牌」，复用 `UI_TEAM_DECK_DUPLICATE` 文案）
  并**不再挂 `Clicked`**——卡组不允许重复，点下去只会拿到一句失败提示。遮罩由 `SetData` 自动清除，
  对象池复用与换卡组都不会残留。
- 底部：「上阵到槽位 N」按钮（已在当前槽位时显示「已在该槽位」）。

### 12.5 规则要点（原 §5）

- **门闩**：`Phase ∈ {Battle, BattleEnd, Finished}` 禁止编辑（服务返回 `UI_TEAM_EDIT_BLOCKED`）；同时 `RunController.StartBattle/EndBattle` 会锁定/解锁全部角色卡组（`CharacterInstance.IsDeckLocked`，此前是无人调用的死 API）。
- **自动迁移**：把已在其它槽上阵的角色上阵到当前槽时，原槽自动清空——同一实例永不占多槽（总规格 §4.5.1）。
- **卡组规则**：上限 10 张、不可重复、必须属于可构筑集合、至少保留 1 张；失败一律返回可翻译的原因键（已满/重复/不可构筑/卡组为空/战斗中锁定）。
- **保存**：服务维护 `IsDirty`，一级界面**关闭时**统一 `RunRuntime.SaveCurrent()`（与现有保存按钮同一入口）。

### 12.6 复用与新增的公共件（原 §6）

- `VirtualList`（虚拟列表）：角色池（垂直）、卡组缩略（水平）、卡牌列表（垂直）。
  **模板与行高都由场景配置**（`ItemTemplate` / `ItemSize`，编辑器可随时换预制体），代码不写死 `res://` 路径。
- **`VirtualList` 的三个必修缺陷**（首次被本界面真正使用后暴露）：
  1. **节点引用属性必须同时写进 `node_paths`**：`ScrollArea` 是节点类型导出，`.tscn` 里除了
     `ScrollArea = NodePath("Scroll")`，所属节点还必须声明
     `node_paths=PackedStringArray("ScrollArea")`，且路径**相对该节点自身**（不是场景根）。
     缺任一项都会被静默忽略 → `_Ready` 时 `ScrollArea` 为 null → `SetData` 一个列表项都不建（列表全空）。
  2. **入树同帧的可视区尺寸为 0**：宿主界面在 `OnOpen` 同帧调用 `SetData` 时布局尚未跑完，
     只能算出 1 个可见项。现在 `VirtualList` 订阅自身与 `ScrollArea` 的 `Resized`，
     布局完成后自动 `Refresh()` 重算。
  3. **不得按"格子尺寸"给条目 `set_size`**：立绘/卡面是固定尺寸预制体（160×208，子节点 full-rect 锚点），
     按列表宽度拉伸会让卡面变形。现在的契约是：
     **条目尺寸一律由 `ItemTemplate` 决定，`ItemSize` 只是滚动方向的步长（行距/列距）**，
     `Spacing` 为额外间距；只有"整行文本条"这类条目才打开 `StretchItemAcrossAxis`。
     「当前上阵」项也不再锚成 full-rect，保持 160×208 并在槽位区水平居中。
- `BaseCharacterItem` 新增：`Hovered` / `Clicked` 回调、`SetBadge(text)` 名称后缀、`ECharacterClickAction.Emit`（默认 `OpenDetails` 行为不变）。
- `BaseCardItem` 新增：`Hovered` / `Clicked` / `LongPressed` 回调、`EnableLongPress` + `LongPressSec`、`ECardClickAction.Emit`（长按后抬起不再触发单击）。
- 「当前上阵」的角色项也改成**场景内预置实例**（`CurrentHolder/CurrentCharacter`），不再由代码
  从硬编码路径实例化。
- `GlobalModController.OpenCardDetailsAsync(cardId)`：卡牌详情统一入口（组件与二级界面共用）。
- **刷新走 Run 功能内部总线**（`RunMod.InternalBus`，事件表在 `RunEventBus.cs`），界面之间不互相引用：
  - `RunCharacterAssigned`（载荷 `SlotIndex` / `PreviousInstanceId` / `CurrentInstanceId`）：由 `RunController.SetActiveCharacter` / `UnsetActiveCharacter` 广播（调试面板上阵同样经过它）。
  - `RunDeckChanged`（载荷 `InstanceId` / `DeckIndex`）：卡组编辑入口不在 Controller（走 `CharacterInstance.TryEditDeck` / `TryCreateDeck` / `TrySetCurrentDeck`），故由写入方（`RunTeamEditService`、`RunDebugService`）在写成功后调用 `RunController.NotifyDeckChanged` 广播。
  - 一级界面在 `InitEvent` 里以 `caller = this` 订阅，订阅经 `BindingScope` 登记、离场自动 `Off()`；失败写操作不广播。

### 12.7 读档时的角色定义还原（本次一并修掉）（原 §7）

`RunMod.RestoreFrom` 原先用「`definitionId` + 存档内卡表」拼一个最小 `CharacterDto` 重建角色实例，
于是读档后 `CharacterInstance.Definition` 丢失**显示名 / 元素 / 种族 / 职业 / 能量 / 被动**，
在队伍编辑界面里就是"没有名字、没有元素的空壳"，角色级能量保底也随之消失。

现在 `RestoreFrom` 接受 `definitionResolver`：读档时按 `definitionId` 从内容注册表取回完整定义，
取不到才回落到存档内的最小快照。组合根（`RunRuntime.CreateController`）注入解析函数，
`RunController` 的 `LoadRun` / `TryLoad` / 战斗快照回滚三条路径都会带上它——
Run 层自身仍然不直接访问内容注册表。

> **与本文既有段落的关系（实现修订）**：本文 §4「快照与回滚」的 `RunMod.RestoreFrom(RunDto)` 与 §3「关键设计决策·存档不存完整 CharacterInstance」的旧表述，已按本节扩充为接受 `definitionResolver`；两处均在同节补齐了指向本节的说明，无规则冲突。

### 12.8 明确后置项（原 §8）

- **卡组重命名 / 删除**（当前只有新建与切换）。
- **拖拽式编排**（当前是点击式增删）。
- **换人门闩的"仅环间/特定事件"细分**：目前按"非战斗即可编辑"统一处理，尚未区分环内事件阶段。
- **美术**：角色立绘缺失（如 chalux 无 `artPath`）时预览区只有名字与文本（列表项同理，只剩名字与元素底色），等美术补齐。
- **正式战斗界面内的队伍入口**：战斗界面已落地（§14），但界面内不提供队伍编辑入口（战斗中禁止编辑），仍以 `RunMainWin` 的入口为准。
- **开局的角色池**：`StorySelectDlg` 目前以空候选列表创建 Run，且 `RunController.CreateRun` 忽略 `candidates`，
  因此新开一局角色池为空（只能靠调试面板授予角色）。队伍编辑界面此时会显示"角色池为空"的显式提示；
  真正的开局选人（3 选 1 或直接入池）已随单机重构取消（总规格 §4.5.4）；角色获取内容（故事脚本 / 中途奖励）接入前，空池状态无法开战。

---

## 13. 团体潜能（已移除）

> 团体潜能（团队池、槽位账本、`PotentialService`、联机表决、`requiredPotential`）已随单机重构整体移除，代码中不存在对应成员；被动解锁现由**局内星级**承担（见[总规格 §4.5.2](2026-05-11-kemo-card-design.md)）。原 §13.1–§13.3 正文见归档 `Doc/archive/superpowers/specs/2026-09-19-buff-potential-chain-system-design.md` §4。

### 13.4 存档容错（`RunDto.Normalize()`）

- 现行 `RunDto.CurrentSchemaVersion = 5`；读档时**拒绝版本不匹配**的存档（照默认值反序列化会得到「看似合法但错」的 Run）。
- `Normalize()` 对显式 `null` 容错（`playerStates` / `cardCollection` / `battleHistory` / `relics` / `consumables` / `reservedEventIds` / `sharedModifiers` / `experiencedBattles`），并把 `PlayerStates` 补齐到 `RunConstants.SlotCount`；该方法在 `RunSaveService` 的 try 之外执行，必须自己容错，否则坏档不走「归档」路径而是把 NRE 抛给上层。

---

## 14. 战斗界面（`CombatWin`）（2026-09-24）

**归属**：Run 功能（`OwnerModId = "run"`），`UIRegistration.Window(FeatureId, RunUiIds.Combat, "Src/mod/run/Ui/Combat")`，`CacheTime = 0`（随一场战斗存亡）。战斗规则与表现事件的权威在 [战斗规格](2026-07-21-combat-system-design.md)（§16 表现事件流）；本节只定界面。

### 14.1 打开 / 关闭

- `RunMainWin` 订阅 `OnRunPhaseChanged`：阶段进入 `Battle` 且 `CombatWin` 未打开 → `RunUiController.OpenCombatAsync()`；`OnOpen` 时若已在战斗同样补开（调试面板开战 / 读档进战斗场景）。
- `CombatWin` 自己订阅 `OnRunPhaseChanged`：阶段离开战斗（`!IsCombatPhase()`）→ `Close()`。
- 胜负：播放队列排空后若 `Simulation.Phase` 为 `Victory` / `Defeat` → `AlertDlg`（胜利 / 失败）→ `RunController.EndBattle(won)`（阶段变化触发自关闭）。弹窗只弹一次（`_endHandled`），因此**确定 / 取消 / 其它关闭路径都要收尾**：任何"关掉弹窗但没结束战斗"的路径都会把界面永久留在终局（全部禁用、无法脱身）。实现上 `OkCallback` / `CancelCallback` 同指向 `EndBattle`，并设 `CallbackWhenClose = AlertClosePolicy.Ok` 兜住其它关闭方式。
- ESC / 右上角暂停按钮 → `RunUiController.TogglePauseMenuAsync()`（同一 `RunPauseDlg`）。有待出牌态时 ESC 先取消待出牌，不开菜单；两处都 `SetInputAsHandled`，避免穿透到下层 `RunMainWin`。

### 14.2 布局（场景编辑器摆放，代码只写逻辑）

```
CombatWin
├─ Bg (PageBg)
└─ FitScale (FitScaleBox：四边 16/12 安全留白；空间不足时整体等比缩小并居中)
   └─ Root (VBox)
      ├─ ItemBanner        共享道具横幅：左侧 5 个药水槽（遗物列表尚未实装）
      ├─ Middle (HBox)
      │  ├─ PartyRail      HpBarCmp（队伍总血 SharedHp/MaxHp）+ 3 × PartyMemberCmp（非当前操控角色）
      │  ├─ Stage          左：3 × AllyUnitCmp；右：EnemyUnitCmp × 敌人数（动态实例化）
      │  └─ RightRail      BtnPause + OrbQueueCmp（充能球）
      └─ BottomBar (HBox)  ActorInfoCmp | CardPileCmp(卡组) | HandFan（三名角色共用）| CardPileCmp(墓地) | BtnPlayConfirm / BtnConfirm
```

> **设计区兜底**（2026-09-25）：`Root` 的合并最小尺寸超过 1280×720 设计区（无敌人 1264×686、
> 3 敌人 1384×686），由 `FitScale`（`FitScaleBox`）在空间不足时整体等比缩小并居中，任何宽高比下不裁切、不错位
> （约定见 [UI 与运行时规格](2026-05-15-ui-manager-design.md) §13.5）。组件最小尺寸按设计区预算收敛：
> `HandSlotCmp` 128×214、`CardPileCmp` 92×126、`ActorInfoCmp` 210×244、`AllyUnitCmp` 112×160、
> `EnemyUnitCmp` 128×212、`OrbQueueCmp` 184、`PartyMemberCmp` 高 104、侧栏 230 / 190；常态（≤2 敌人）缩放约 0.97。
>
> **`ActorInfoCmp` 的最小尺寸传播（2026-09-26 修正）**：底栏最左的操控角色卡原先根节点是普通 `Control`
> （最小尺寸只有 `custom_minimum_size`，不含子内容），内容一旦变宽就会溢出卡片——右侧文本穿出边框，
> 内层 `MarginContainer` 按锚点对称外扩还会把整卡左移出屏。现在根节点改为 **`PanelContainer`**（同一套 `card` 样式），
> 最小尺寸从内容向上传播、卡片随内容增长，不会再溢出；同时把「能量 / 技能」两行拆开（原先并排 228px 超出 210 预算），
> 让卡片回到预算内。「能量 / 技能」两行拆开后底栏高度 214 → 244，整体缩放随之从 ~0.99 变为 ~0.97；
> 2026-09-27 再加主动技状态行 `SkillHint`（常驻占位，含释放按钮行高）后高度 244 → ~268、整体缩放 ~0.97 → ~0.94。

组件全部继承 `BaseCmp`（订阅写 `InitEvent`）：

| 组件 | 显示 | 交互 |
|---|---|---|
| `HpBarCmp` | 当前 / 最大 + 进度条；`AnimateTo(value)` 供动画过渡 | — |
| `BuffListCmp` / `BuffIconCmp` | `BuffContainer.Visible` 的图标（`iconPath` 缺失回落短名）、层数、剩余回合 | 悬停显示名字 / 描述（BBCode 渲染，`[url=kw:id]` 关键词高亮）/ 剩余时间（按 `durationType` 分派文案）/ 层数「当前 / 上限」（无上限或可无限叠显示 ∞）；描述引用的关键词效果以附加块列在下方（`KeywordTipService.BuildKeywordEffectTips`）（`ShowCustomTips`） |
| `PartyMemberCmp` | 名字、攻击 / 防御、回复量、护盾、已确认标记、本回合普攻/追打标识、**嘲讽 Crosshair**、**已标记卡牌条**（右侧浮层） | 点击切换操控（仅有权控制的槽位；无权 / 播放期禁用）；**悬停：该角色主动技**（每一档 + 当前可释放档高亮）；**常驻「释放」按钮，未准备好或当前不可操作时灰显**（二次确认后释放） |
| `AllyUnitCmp` | 边框 + `CharacterPresenter`（有 `presentation` 播序列帧，否则立绘 / 空白）；当前操控 / 已确认 / 合法目标高亮；**嘲讽 Crosshair** | 选目标态点击 = 选为目标；`MoveTo/ReturnHome/Play(anim)` 由动画驱动 |
| `EnemyUnitCmp` | 边框占位（**预留** `BindPresentation(CharacterPresentationDto?)`，`EnemyDto` 暂无字段）+ 常驻 `HpBarCmp` + 下一行动意图（技能名/行动计数，悬停查看技能说明）+ `BuffListCmp` + **嘲讽 Crosshair**；合法目标高亮；**阵亡即退场**（淡出到全透明后隐藏，存活敌人自动重排，2026-09-26） | 悬停：名字 / 种族·定位 / 剩余生命 / 攻击 / 防御；点击 = 选为目标 |
| `OrbQueueCmp` | 7 球位 FIFO 上色 + `n/7` + 提示 + 触发按钮；**悬停球位**：球名 + 触发效果（与词典共用同一份正文键 `UI_GLOSSARY_ORB_BODY_*`）+ 产球者（`CombatOrbTips`；产球者取 `OrbInstance.ProducerIndex`，无产球者回落「触发时按全队最高攻击者」） | 触发 → `TriggerOrbsCommand` |
| `ActorInfoCmp` | 当前操控：名字、元素·定位、能量 可用/当前/上限、`S`/Cap + **主动技状态行**（达标 → 「主动技能可用」/ 满档 → 「主动技能最大」）、攻击 / 防御 + 回复 + 护盾、buff 列表、本回合普攻/追打标识；根节点为 `PanelContainer`（最小尺寸随内容传播，2026-09-26） | **悬停：该角色主动技**（每一档 + 当前可释放档高亮）；**常驻「释放」按钮，未准备好或当前不可操作时灰显**（二次确认后释放） |
| `HandSlotCmp` | 卡面、所属角色和待选高亮。公共手牌按角色及槽位顺序呈扇形排列，空槽收拢，悬停抬起牌面并显示摘要 | 单击或拖动出牌，长按查看详情，主动技能选弃牌时单击切换选择 |
| `CardPileCmp` | 标题 + 张数 | — |

> **敌人生命条与意图（2026-10-11）**：名字不带「生命条1/2」。当前血条按剩余管数（含当前管）着色：1白、2绿、3橙、4紫、5及以上红；打掉一管后退一级颜色，白色恒为最后一管。两管叠加显示：上层当前血条随当前生命值缩短，下层保持下一管的满血颜色；倒数第二管为绿覆盖白，最后一管为白覆盖透明，受伤后露出底层。换管时同时更新上下层，待换管的零血状态仍保留下一管底色。单独复制 fill 与 background 样式，最后一管 background 使用空样式，不能修改共用主题或队伍血条。意图常驻敌人框内，显示预定技能和行动计数；无技能显示无行动，待换条显示切换血条后行动。技能描述在悬停时提供，数值事件由动画逐条更新，播放结束按 `EnemyUnit.Intent` 对账。

> **普攻标识**（2026-09-25）：本回合普攻归属者（`(回合-1) % 队伍人数`）显示「普攻」；持有 `trait.follow_up` 的**非归属者**显示「追打」（归属者持有追打也不重复出手，故归属者恒为「普攻」）。队友卡与当前操控角色卡各一处；判定在 `CombatActionMarks.Resolve`（纯函数，有单测），文案 / 配色由 `CombatActionMarks.Apply` 统一下发。

> **嘲讽 Crosshair**（2026-09-26 / 2026-11-30 四端统一）：给"当前嘲讽值最高"的友方或敌方单位打准星（`Resource/Asset/Icon/crosshair.svg`）——
> 同阵营存活单位嘲讽值全为 0 时谁都不标；只要存在任意非 0 嘲讽值（含最高为 0 而有人被减成负数、或全员为负的情况），标出**所有等于最大嘲讽值**的单位（并列最高全部显示）。
> 判定统一走 `CombatTauntPolicy`，由 `CombatTauntMarks.Resolve`（友方）与 `CombatTauntMarks.ResolveEnemies`（敌方）供 `CombatWin.SyncFromState` 落笔到 `AllyUnitCmp`、`PartyMemberCmp` 与 `EnemyUnitCmp` 的 `Crosshair` 节点，与敌方 AI / 玩家选目标 / 弹珠目标标记完全同口径。
>
> **已标记卡牌条与槽位充能（已随即时出牌废止，2026-11-30 清理）**：`MarkedCardIconCmp` 与 `SlotChargeCmp` 死代码及场景文件已删除。
>
> **属性行「标签 + 值」成对显示**（2026-09-26；2026-12-02 统一为攻击/防御）：
> 战斗面板（`ActorInfoCmp` / `PartyMemberCmp`）与敌方悬停的属性一律按「攻击 12 · 防御 4」呈现。
> 文案键 `UI_COMBAT_STAT_ATTACK` / `UI_COMBAT_STAT_DEFENSE`（悬停为 `UI_COMBAT_TIP_ATTACK` / `..._DEFENSE`，
> 各一个占位符），数值拼接口径在 `CombatUnitFormat`。
>
> **主动技提示**（2026-09-27）：悬停队友卡或操控角色面板显示该角色的主动技——**每一档都列出**
> （名称 + 累计门槛 + 描述，与角色详情 / 卡组编辑共用 `ActiveSkillTextBuilder`），只有当前可释放的档
> （`CharacterBattleInstance.ResolveCastableTier`，自动最高档）加【可用】标记并整体高亮（`CombatActiveSkillTips`；
> 高亮色取 `KemoPalette.TextOnAccent`）。**技能名只用字号（`[font_size=16]`）强调、不加粗**——窄提示里加粗会挤成一团。
> 操控角色面板的技能进度后另加**主动技状态行**（`SkillHint`）：
> `S` 达 `Cap` → 「主动技能最大」，否则有可释放档 → 「主动技能可用」（满档优先；单档角色的「可用」即「满档」，
> 只提示最大）。状态行**常驻占位**（空文本也保留一行高度），避免卡片高度随状态变化 → FitScale 整屏缩放抖动。
>
> **主动技释放按钮**（2026-10-11）：队友卡（表头右侧）与操控角色面板（技能状态行右侧）常驻显示「释放」；
> 只有 `CombatActiveSkillTips.CanRelease`（有可释放档）且处于玩家阶段、未锁输入、有权控制、未封印时启用，否则禁用并灰显，无主动技的角色也保留禁用按钮。按钮走主题 `Compact` 变体。
> 多档主动技在按钮上方显示充能圆点，每个累计冷却门槛对应一颗；达到门槛为实心，未达到为空心，例如四档且达到第一档显示 `● ○ ○ ○`。单档和无主动技不显示圆点。释放后按扣除进度的剩余量重绘，不等分累计冷却时间。
> 点击弹 `AlertDlg` 二次确认（正文带角色名、**将释放档位**的技能名与**技能效果**——效果先剥掉
> 关键词标记再进 Label，走 `AlertDlgPayload.DescArgs`），
> 确认后发 `CastActiveSkillCommand(index, [])`——目标传空集，由状态机按该档 `targetOverride` 解析
> （当前内容全部 `Self/Self`；非自指档位缺目标会得到可读错误 → Toast）。释放即时结算、不入队、不占已行动。

> **护盾显示（2026-10-11）**：操控角色面板与队友卡属性区常驻显示各自的护盾余量（包括0）；战场角色框内在护盾大于0时显示「护盾 N」，耗尽隐藏。护盾按角色独立读取，不合成队伍护盾；获得/吸收/耗尽后按模拟器终值对账。

### 14.3 交互状态（`CombatUiState`，纯 C#）

- 战斗底栏的牌堆与墓地张数均读取队伍共享牌堆。切换操控角色时更新该角色的能量、属性与技能。战前队伍编辑仍分别配置三名角色的构筑。

- **选牌弃置（2026-10-08）**：主动释放确认后，若需要非随机弃牌，切换操控到该角色并进入 `PickDiscard`。点击非空手牌（含已标记）切换选择，选中高亮，确认按钮显示“确认弃牌并释放”，提示显示允许数量及已选数量；确认前不改模拟器。固定数量与至多数量由内容规则决定，未达到最小值时确认禁用；ESC/切换角色清空选牌态。确认发送不可变的 `DiscardSlots` 快照，状态机先验证再扣进度。

- **操控槽**：`ControlledSlot` 初始为首个可控槽位（`FirstControllableSlot()`）；`CanControl(slot)` 由构造时注入的 `canControl` 委托判定（单机全槽可控）。
- **待操作**：`PendingMode ∈ { None, PickTarget, PickDiscard, PickActiveTarget }`。选定的手牌以角色索引和运行时实例 ID 标识。
- **主动技能选目标（2026-10-09）**：释放确认后，非自身的单体主动技能进入 `PickActiveTarget`，切换到施法角色，高亮合法目标，点击目标后发送 `CastActiveSkillCommand`。选目标前不扣进度，ESC / 切换角色清除待操作。嘉极目标锁定走此路径；合法池与指令共用敌方嘲讽筛选，全体技能不受嘲讽限制。
- **定时槽位展示（2026-10-09）**：定时为普通槽位 Buff 图标，下方显示剩余回合，悬停附加实例倒计时与引爆伤害；与充能光晕/进度条同时存在，互不替代。
  - 单击单体指向牌进入 `PickTarget`，再点合法单位出牌。单击自动选目标的牌直接出牌。
  - 拖动单体指向牌时显示瞄准箭头，在合法单位上松手出牌。自动选目标的牌跟随指针，在中央战场松手出牌。拖回手牌、在无效位置松手、右键或 Esc 均取消。出牌指令携带原牌的拥有者、槽位和运行时实例 ID。
  - 再点同一张 / 点别的牌 / ESC / 切换角色 → 清待出牌态。
- **确定按钮**：当前角色未确认 → `ConfirmCharacterCommand`；已确认 → 显示「取消确认」→ `UnconfirmCharacterCommand`。
- **播放锁**：`InputLocked` 为真时手牌 / 单位 / 确定 / 触发球全部禁用，暂停可用。
- 命令失败（`CombatApplyResult.Error`）一律 Toast，不弹窗。

### 14.4 表现管线（`Src/mod/run/Ui/Combat/Presentation/`）

- `CombatPresentationDirector`（纯 C#）：`Enqueue(events)` + `PlayAsync(ICombatEventPlayer)` 顺序播放，播放中可继续追加，`IsPlaying`。
- `CombatAnimator`（`Node`，Godot Tween）实现 `ICombatEventPlayer`，按事件类型分派；未处理类型零时长完成。时长常量集中在 `CombatAnimationTiming`。
- **敌方攻击水泡**：每个 `EnemyAttackHitEvent` 从来源敌人的展示区域中心向实际目标角色中心播放蓝色水泡，带小泡尾迹、弧线飞行和命中水滴破裂；完成后才播放该次损血事件。多段、随机重复命中和全体攻击逐目标播放；护盾或减伤完全抵消仍播放命中，机制扣血与非攻击增益不触发。特效坐标转换兼容窗口缩放，播放完成或舞台离场时清理。
- **舞台单位位移**：`AllyUnitCmp` 的「到目标面前再回原位」与单位受击抖动统一走 `UnitTweens` 的 Godot 4.7 **offset transform**（纯视觉偏移，不改布局、不移点击判定区域）；不要直接 tween `position` / `global_position`，否则容器重排（排序 / 尺寸变化）会覆盖位移。
- **敌人阵亡即退场**（2026-09-26）：`EnemyUnitCmp.Refresh` 对 `IsAlive == false` 的敌人直接 `Visible = false`（死亡表现先由 `FadeOutAsync` 淡到全透明），释放 HBox 占位、存活敌人自动重排；不再保留 35% 透明度的"幽灵"。逻辑侧同时"全灭即结算"（战斗规格 §2.1 / §12.2）。
- **事件到达时模拟器已推进到该批次的终态**（逻辑同步跑完才播动画），因此"按状态重绘"只能画终值；凡是被后续结算覆盖掉的增量，必须由事件载荷提供。例：`OrbGainedEvent` 带 `QueueCount` / `OrbTypeId`，满员自动触发已把队列清空，界面只能用载荷单独上色这一格（`PaintOrb`），不能读队列。
- `CombatWin` 流程：`TryApply` 成功 → `Simulation.AdvanceAutomaticPhases()`（把卡牌执行 / 敌方相位同步推进到回到玩家阶段或终局；状态机本身只切相位不自动执行）→ `Enqueue(Simulation.Presentation.Drain())` → 若未在播放则锁输入（只刷可交互态，**不对账**，否则动画没有落差可播）并 `PlayAsync` → 播完 `SyncFromState()` 全量对账 → 胜负判定。
- **弹珠 6 色表现、血条预览与双结算过场（2026-12-03）**：`MarbleBoardCmp` 按 `MarbleColor` 6 色（白/红/黄/绿/蓝/粉，替换原点数阶梯着色）渲染球体、拖尾、撞钉、冲击波与飘字，并在 `MarblePanelCmp` 统计栏 / `MarbleQueueText` 待发队列中同步展示双计数与弹珠颜色；弹珠阶段中 `HpBarCmp` 在己方共享血条上实时预览 `HealCount` 预计回血；阶段结束同时存在治疗与普攻两段揭示过场时，主盘面留在背景上等 1 次 `MarbleSettlementPreDelay` 后先播粉色治疗过场，紧接直接播普攻过场（跳过第二次前摇等待），两段播完后再收起主盘面并按舞台事件流依次播回血与攻击动作。

### 14.5 明确后置项

- 敌方序列帧字段与资源；回合结算摘要；动画美术化与音效。

## 15. 共享道具、双路线地图与事件 / 商店框架（2026-10-11）

- 道具、随机事件与商店仍以框架为主，不新增正式遗物或随机事件定义；明文事件按下述已确认规则投放金币、卡包或遗物选择。已有生命药水样例改为队伍目标，保留原有恢复量。
- 道具全队共享，库存进入 Run 快照。遗物不限数量、同种唯一、不可主动丢弃；每场战斗在角色被动挂载之后、冻结补满生命之前释放 `battleStartSkillRefs`，持续触发通过技能安装的 Buff 实现。
- 药水固定 5 槽，每槽一瓶、不堆叠；同种可占多个槽。空槽圆点固定显示，药水图标或缺图时的名称覆盖在圆点之上。战斗顶部显示药水槽；遗物列表与横向滚动 / 悬停详情尚未实装。
- 药水仅玩家操作阶段使用，不耗能量、不占角色行动，不触发主动技能释放钩子。通过 `UseConsumableCommand` 检查槽位内道具身份、技能与目标后消耗并执行技能载荷；无效操作不消耗。播放中禁用操作。战斗外可丢弃，战斗中仅玩家操作阶段可丢弃。
- 槽满时获取新药水允许选择替换旧瓶或放弃新瓶。商店放弃则不扣款、不售罄；事件放弃新药水仍提交所选选项的其他结果并完成事件。事件结果先在库存副本和金币范围上验证，验证失败不部分发奖、不推进地图。
- 每环 2 条路线，每条严格 3 个节点：1 个随机事件 + 1 个明文事件 + 1 个商店。先显式二选一，选定后不可换线；该路线上的节点可以自由安排触发顺序。每个事件完成后不能重进，商店可以反复进入且不重置货架或售罄状态。完成随机事件和明文事件后开放本环唯一 BOSS，商店访问不是前置条件。胜利可进入下一环，战败恢复战前道具和完整路线状态，直接允许重试 BOSS。
- 地图生成用 `RunSeed` 派生的独立流，生成结果写入存档。事件按故事 `ringEventPools` 权重不放回抽取；整局已分配过的事件不再分配，包括另一条未选择路线，不因读档重抽。池不足时保留明确的未配置节点，可继续前进，不复用事件凑数。
- 第一版事件仅 Data、单页、确定性结果。条件全部满足才启用选项，否则灰显并列出每条条件、当前进度；未知条件关闭选项。条件框架支持 `GoldAtLeast {amount}`、`HasItem {itemId}`、`HasFlag {flag}`、`RingAtLeast {amount}`。提交时重新检查条件。
- 第一版结果接口支持金币 `GainResource` 的 `resource: Gold` 效果与 `EventOptionDto.itemRewards`；其他尚未支持的效果、多页跳转明确禁用，不静默执行一半。事件完成写入 `event.completed:<id>` 标记。
- 商店框架由故事 `shopItemIds` 指定道具候选、`ItemDto.shopPrice` 定价；两条路线各有独立货架，购买后对应商品售罄。校验金币、唯一遗物、药水槽位后才扣款；货架与售罄状态一起存档，离开商店返回地图，重进不刷新。未配置货架显示空商店，可离开；暂不加入刷新、出售、折扣、角色或卡牌服务。
- Run 存档当前为 **v5**，地图节点包含 `VisibleEvent` 与 `visibleReward`（类型、预告定位、是否已抽取、卡牌与遗物候选）。加载时版本不等于 5 直接拒绝并回退，**不提供 v1–v4 自动迁移**。地图的 `position` 仅保留为当前打开节点编号，不再表达路线进度；以各事件节点的 `completed` 判断 BOSS 开放。快照深复制地图节点、货架和库存，战败回滚含战斗中使用或丢弃的药水。

### 15.1 明文事件与卡包投放

- 两条路线各有一个明文事件槽。现行实现从三种奖励等概率抽取：150 金币、随机一个定位的 5 张卡包、全部定位混合的 5 张卡包；遗物选择 `RelicChoice` 仅保留旧档兼容，地图升级时会转换为金币，运行时不再投放。明文奖励可在两路线或后续环重复出现，不进入随机事件去重账本。
- 地图生成时确定奖励类型和单定位卡包的定位，路线节点直接显示这些信息；`ERole` 当前有 **3 个非 None 定位**（主攻 / 防御 / 治疗），全定位卡包抽取 5 张，不保证每定位各一张。卡包全部领取，加入共享收藏，包内不重复；不自动把首次获得的卡加入卡组。
- 卡包只抽非专属、非隐藏卡，按升级链只投放最低 ID。未持有可抽；已持有且仍有下一阶可抽；已满级或无升级链的已持有卡排除。领取可升级重复卡时解锁下一阶，收藏保留最高阶，所有角色卡组的旧阶卡在原位置替换且去重；队伍编辑不再提供低阶卡。
- 进入节点时从当前合法卡池抽取具体卡牌；遗物候选逻辑仅保留旧档兼容，不参与现行明文奖励。类型、定位与卡包一起存档，读档不重抽。提交前重新校验，领取只提交一次，卡包失败不部分发奖。
- 卡池不足以满足完整卡包或奖励无法领取时，明确显示不可用原因并允许跳过节点，不暗改金币、不发半包；当前正式内容尚无非专属卡（88 张卡全部标记为专属），因此卡包奖励在现行内容下通常为空，未来内容定义可直接进入奖励池。
- 旧 v3 地图转换不再执行：版本不等于 5 的存档直接拒绝加载（见上）。
