# 文档与代码一致性审查（2026-12-11）

> **当前状态（2026-12-27）**：仍保留在 `Doc/reviews/`（§1 文档修正与部分 §2 项如牌组编辑移除、`StorySelectDlg` 经 `RunRuntime` 路由已解决；`ERunPhase.Reward`/`RunRewardDistributor`、`onCardExecutionEnd`、`StoryScriptInvoker` 接线等 §2 缺口仍待后续排期）。

> **范围**：`Doc/AGENT.md`、`Doc/INDEX.md`、6 份活规格（总规格 / 战斗 / Run / Global / 内容与数据 / UI 与运行时）与 `Doc/race-design-reference.md`。
> **方法**：逐条读取规格中的可验证声明，按 `file:line` 核对 `Src/**` 与 `Config/mods/base-game/content/**`；只记录能明确证伪的矛盾，不收录措辞偏好、历史备注或规格已标注为「计划 / 未实现」的内容。
> **结论**：文档侧共修正 40 余处已过时的字段、路径、数量与接口名；仍有一批**规格承诺但代码未落地**的功能缺口与约定违规，列在 §2，未在本轮擅自改动玩法范围。

---

## 1. 本轮已回写的文档修正

| 文档 | 修正 |
|---|---|
| 总规格 | `PlayerStates` / 槽位 4 → 3；`ExperiencedEvents` 标注未落地；`onSlotCardPlayed` 标注已随固定手牌槽停用；开战注入顺序改为「被动 → 共享开战技能 → 冻结 SharedHp」；`ownerCharacterId` 改为 `isExclusive` + 角色定义 `cards`；`RunDto.Normalize()` 职责改为只补 null 集合 / 槽位长度，消耗品扩容归 `CombatItemInventory.Restore` |
| Run 规格 | 4 槽 → 3 槽；药水 3 槽 → 5 槽；`SlotCount = 4` → 3；schema v4 → v5 且明确旧档拒绝；`RunModifierDto` 拆为 `RunSharedModifierDto`（现行）+ 历史 float 袋；`Save` 返回 `bool`；`LoadFromSave` → `TryLoad`；`UsePotionCommand` → `UseConsumableCommand`；事件账本改为 `ReservedEventIds` 现状；明文奖励改为现行三种（遗物选择仅旧档兼容）；「12 个非 None 定位」→ 3 个；`RunTeamEditServiceTests` 13 → 21 条；布局与遗物 UI 标注现状 |
| 内容与数据规格 | Mod 根 `user://mods` → `user://content_mods`；出货故事补 `combat-tutorial`；`Loader.LoadEach` → `ContentModLoader.Load`；`CardDto` 删除不存在的 `Priority` 并补真实字段；威龙 / 母机 / 花伶 / 玄羽职业名改为现行 `Defense` / `Support` / `Attack` |
| Global 规格 | `AlertDlgPayload` 补 `DescArgs`；Run UI 缓存说明补 `StorySelect` 例外；`RunUiController` / `RunRuntime` 路径与行号；卡面预制体去掉不存在的 `custom_minimum_size`；主动技格式改为 `[font_size=16]`；角色详情 y 区间与 `anchor` 改为场景实际值；`Def/` 说明改为 UI 定义辅助 |
| UI 与运行时规格 | 启动顺序改为先 `BootstrapServices()` 再 `InitUIManager()`；`EUILayer` 渲染顺序改由 `Layers` / `TopLayers` 数组决定；`UIMaskOpt` 标注仅 `Runtime` 被消费；`TickCacheDestroy` → `UIVoRegistry.Tick(delta)`；`UIOpenChildAsync` → `OpenChildAsync`；`UIRuntimeRegistry.TryGet` → `Get`；`Binder.OnBusEvent/OnGlobalEvent` → `Binder.BindDecorated` / `On(..., caller: this)`；信号糖列表按 `BindingScopeSignals` 实际签名重写；`BindingScope` 解绑后可复用；`Contains` 注册表 7 → 15 类；脚本根 `user://mods` → `user://content_mods` |
| 种族设计参考 | 不死 / 植物从「预留」改为独立机制行；新增虚无 / 地形改造、弹珠特殊改造、特殊碰撞物生成、撞钉数值成长原语；敌人 `race` 改为可多值；`AddPeg` / `ResetMarbleBoard` → `TryAddPeg` / `ResetBoard`；筛选条件补 `PartyCountAtLeast` / `CardPlayedThisTurn` / `SettledCardMatches`；`fantasy_race_resonance` 标注为未引用样例；职业显示名统一为「支援」、人族 |
| 战斗规格 | §12.4 / §12.6 补虚无例外；§16 事件表补 `MarbleBallExpiredEvent` / `MarbleVoidStateChangedEvent` / `MarbleBallTraitsAppliedEvent` / `MarbleSpecialObjectSpawnedEvent` / `MarbleSpecialObjectRemovedEvent`；2026-12-07 附录删除爆弹「按敌方存活人数」错误口径，并把 `TriggerChain` / `AttachChargePeg` 改为实际 `modifyMarbleBoard` / 撞钉效果入口；三组敌人数值（兄弟 / 黑熊 / 不死）按内容与测试回写；首回合抽牌、被动挂载顺序、敌方领域 `turns`、`GainResource` 的 `targetFilter`、`CardsDrawnEvent` 发射点、`CardSettleEndedEvent` 载荷、`BuffHolderRef` 字段、`onCardExecutionEnd` 实现缺口均已回写；新增 2026-12-11 不死族 / 植物族机制附录 |

---

## 2. 代码缺口与约定违规（未在本轮修改）

### 2.1 高优先级（玩法 / 规则未落地）

| # | 领域 | 规格承诺 | 代码事实 | 建议 |
|---|---|---|---|---|
| 1 | Run | 每次 Reward 默认 K=3 次细粒度奖励，结果进共享层 | `ERunPhase.Reward` 无生产赋值，胜利直接 `RingEnd`；`Src/mod/run/reward/` 为空；`BattleDto.Rewards` 只被校验、从不消费 | 先定奖励服务与共享层提交点，再接线 |
| 2 | Run | 故事在 `MaxRing` 内宣告胜利；超时 / 无胜利为 Fatal，可重试为 Recoverable | 无胜利宣告 API、无 Fatal/Recoverable 检测；最后一环只停在 `RingEnd` 并显示「已完成」 | 需要终局状态机与故事脚本契约 |
| 3 | Run / 战斗 | 卡组按 `ownerCharacterId` / `ERole` / 升级链最高阶 / 每 id≤1 校验 | `CharacterInstance.GetBuildableCardIds` 仅 `CardCollection ∪ Definition.Cards`；`DeckPreset.Validate` 只查数量 / 重复 / 成员；`RunTeamEditService.AddCard` 只过滤低阶 | 在共享构建器里补职业 / 专属 / 最高阶判定 |
| 4 | 内容 | 明文卡包奖励可抽到非专属卡 | 88 张 base-game 卡全部 `isExclusive: true`、`rarity: Exclusive` 且无 `cardGroupId`；`RunCardPackRewards.IsPackCard` 将其全部排除 | 需要一批非专属通用卡，或明确关闭卡包奖励 |
| 5 | Run | 角色入池 / 上阵时初始卡写入共享 `CardCollection` | `RunController.AddToCharacterPool` / `RunMod.AddToCharacterPool` 只加角色实例，未写共享收藏 | 在入池提交点补 `CardCollection` 写入与升级链归一 |
| 6 | Run | `ExperiencedEvents` 在不可逆提交点写入 | 无该字段；地图生成即写 `ReservedEventIds`，未选择路线也会入账；`ChooseOption` 不记账 | 二选一：保留现状并改规格，或补提交点账本 |
| 7 | Run | 存档携带内容定义版本 / 哈希并在不一致时提示 | `RunDto` 无版本摘要；`RunSaveService` 只校验 schema；`ContentVersionHash` 只进全局存档 | 在 Run 存档写入并比较哈希 |
| 8 | Run | 故事白名单可覆盖 `MaxRing` / 每环事件数 / 强制战 / K | `StoryDto` 无这些字段；`RunRuntime` 从战斗池最高环推断 `maxRing`；地图固定 3 节点 | 扩 `StoryDto` 与地图生成 |
| 9 | 战斗 | `onSlotCardPlayed` 由 buff 运行时统一分发 | `BuffRuntime` 无 `FireSlotCardPlayed`；两个 base-game Buff 声明了该钩子但从不触发 | 规格已改为停用；如保留内容需删除或补分发 |
| 10 | Run | 流程 `Battle → BattleEnd → RingEnd` | 生产代码从不进入 `BattleEnd`；`EndBattle(true)` 直接 `RingEnd` | 明确 `BattleEnd` 是否仍需保留 |
| 11 | Global | 界面统一经 `BaseWin.Facade<TFacade>()`，不得直接访问 `AppRoot.Services` | `CharacterDetailsDlg`、`CardDetailsDlg`、`GlossaryDlg`、`BaseCardItem`、`BaseCharacterItem`、`CardArtLoader`、`CharacterArtLoader` 直接读 `AppRoot.Services` | 逐步改走 `GlobalModController` 门面；`BaseCmp` 目前无 `Facade<T>`，需先补框架 API |
| 12 | 内容 | 内容管线 Fatal 级（Mod 根不可读 / 无有效基础内容）阻止开新 Run | `ModFactory` 明确注释 Fatal 未实现；只 `LogContentReportIssues` 警告，不阻断 | 在 Bootstrap 后增加 Fatal 判定与主菜单强提示 |
| 13 | UI 运行时 | 覆盖全部 `scriptPath`，含故事脚本 | `ModScriptPathCollector` 不收集 `Store.Stories`；`StoryScriptInvoker` 构造后无调用点 | 补故事路径与调用接线，或从规格删除 |
| 14 | UI 运行时 | `UIMaskOpt` 的 `Alpha` / `ClickClose` / `Color` 生效 | 框架只消费 `Runtime`；无生产 `BaseMask` 子类 | 规格已标注预留；如需要应实现 |
| 15 | UI 运行时 | `UIOpenCoordinator` 对 Pop/Page 也做 10s 加载超时 | `UiManager.Pge` / `Pop` 直接置 `Load`，不进 `_currOpening`；超时只看 `_currOpening` | 明确是否给 Pop/Page 单独超时 |
| 16 | UI 运行时 | 同一 Id 被不同 owner 注册报错；同 owner 重复注册告警 | 跨 owner 报错；同 owner 静默覆盖，无告警 | 补 `WarningHandler` |
| 17 | UI 约定 | 禁止业务 C# `AddThemeColorOverride` / `AddThemeConstantOverride` / 散落颜色魔数 | `CardPileCmp`、`MarbleCCountListCmp`、`HpBarCmp`、`MarbleBoardCmp`、`MarblePanelCmp` 仍存在覆写与字面颜色 | 逐项迁回主题 / `KemoPalette` |
| 18 | UI 约定 | 非 `BaseUI` 节点的 `_ExitTree` 必须 `sealed` 或走统一 6 行模式 | `ToastLayer`、`ActiveSkillReleaseCmp`、`OrbSlotCmp`、`RunMapBranchCmp` 直接 override 且非 sealed | 统一生命周期入口 |
| 19 | UI 约定 | 避免 C# 硬编码 `res://...tscn` | `KeywordTipService`、`ToastService` 仍以常量场景路径兜底 | 改为注册表 / 资源引用 |
| 20 | 战斗 | `onCardExecutionEnd` 在本回合全部卡牌结算后触发一次 | `BuffEffectHooksDto` 无该字段，`Src` 无分发实现；规格已标注实现缺口 | 补 DTO 字段与 `CardExecution` 分发点 |

### 2.2 已核实但属于「实现与规格同名不同义」的条目

| 领域 | 说明 |
|---|---|
| Run | `RunModifierDto`（每槽位 float 袋）与 `RunSharedModifierDto`（共享技能引用）并存；前者仅旧档兼容，运行时不写入 |
| Run | 旧档迁移：v1–v4 不再迁移，`SchemaVersion != 5` 直接拒绝；文档已按此回写 |
| 战斗 | 爆弹 SCP 档位只按每球撞击次数递进、半径缩放与「激烈」重置，不含敌方存活人数因子；文档已回写 |
| 种族 | `IdentityMatch` 不是唯一筛选入口；`PartyCountAtLeast` / `CardPlayedThisTurn` / `SettledCardMatches` 也消费 `raceAny`；文档已回写 |

---

## 3. 分规格逐条明细

### 3.1 总规格（2026-05-11）

| 级别 | 规格声明 | 代码事实 | 处理 |
|---|---|---|---|
| 高 | Reward 阶段与 K=3 奖励 | 阶段未赋值；奖励目录为空；`BattleDto.Rewards` 未消费 | 代码缺口 #1 |
| 高 | 故事胜利宣告 / Fatal / Recoverable | 无 API 与检测 | 代码缺口 #2 |
| 高 | 卡组 owner / ERole / 最高阶校验 | 构建集只做并集，校验只查数量 / 重复 / 成员 | 代码缺口 #3 |
| 高 | 卡包奖励可抽非专属卡 | 88 张卡全部专属，卡包恒空 | 代码缺口 #4 |
| 中 | 初始卡写入共享 `CardCollection` | 入池路径未写 | 代码缺口 #5 |
| 中 | `ExperiencedEvents` 提交点 | 无字段；生成时写 `ReservedEventIds` | 代码缺口 #6 / 文档已标注 |
| 中 | 内容版本摘要 | Run 存档无哈希 | 代码缺口 #7 |
| 中 | 故事白名单覆盖 | `StoryDto` 无字段 | 代码缺口 #8 |
| 中 | `ownerCharacterId` | 字段不存在；专属用 `isExclusive` + 角色 `cards` | 文档已回写 |
| 中 | `onSlotCardPlayed` 分发 | 无 dispatcher | 文档已标注停用；代码缺口 #9 |
| 低 | §4.5.3 被动挂载顺序 | 实际为被动先于共享开战技能 | 文档已回写 |
| 低 | `RunDto.Normalize()` 补消耗品槽 | 实际由 `CombatItemInventory.Restore` 扩容 | 文档已回写 |

### 3.2 Run 规格（2026-06-22）

| 级别 | 规格声明 | 代码事实 | 处理 |
|---|---|---|---|
| 高 | `PlayerStates[4]` / 0–3 | `CombatConstants.SlotCount = 3` | 文档已回写 |
| 高 | 药水固定 3 槽 | `ConsumableCapacity = 5` | 文档已回写 |
| 中 | `RunModifierDto` 技能 + charges | 共享层已拆 `RunSharedModifierDto`；每槽位仍保留历史 float 袋 | 文档已回写 |
| 中 | schema v4 | `CurrentSchemaVersion = 5` | 文档已回写 |
| 中 | v1/v2/v3 自动迁移 | 版本不等于 5 直接拒绝 | 文档已回写 |
| 中 | 遗物列表 / 四种奖励 / 12 定位 | 无遗物 UI；现行 3 种奖励、3 个非 None 定位 | 文档已回写 |
| 中 | `Save` 返回 void / `LoadFromSave` / `UsePotionCommand` | `bool Save` / `TryLoad` / `UseConsumableCommand` | 文档已回写 |
| 中 | `ExperiencedEvents` / `ApplyEventRewards` | 未落地 | 代码缺口 #6 / 文档已回写 |
| 低 | 布局 4×AllyUnitCmp / 3 药水槽 | 3× / 5 槽 | 文档已回写 |
| 低 | 暂停菜单五入口 | 另有重开回合 / 重开战斗按钮 | 文档未逐条重写；以场景为准 |
| 低 | `RunTeamEditServiceTests` 13 条 | 21 条 | 文档已回写 |

### 3.3 内容与数据规格（2026-05-17）

| 级别 | 规格声明 | 代码事实 | 处理 |
|---|---|---|---|
| 高 | Fatal 级阻断开新 Run | 未实现，仅警告 | 代码缺口 #12 |
| 中 | 出货故事只有 `base-rogue` | 另有 `combat-tutorial` | 文档已回写 |
| 中 | `CardDto.priority` | 字段不存在；另有 `displayNameId` / `artistNameId` / `baseValue` / `stats` / `costModifiers` | 文档已回写 |
| 中 | Mod 根 `user://mods` | 实际 `user://content_mods` | 文档已回写 |
| 中 | `Loader.LoadEach` | 实际 `ContentModLoader.Load(entry)` | 文档已回写 |
| 中 | 威龙 Shield / 母机 Healer / 花伶 Controller / 玄羽 Wizard | 现行 `ERole` 仅有 Attack / Defense / Support；内容分别 `Defense` / `Support` / `Attack` / `Attack` | 文档已回写 |
| 低 | `CharacterDto` / `EnemyDto` / `BattleDto` 表缺字段 | 分别缺 `portraits` / `presentation`、`baseAttributes`、`combatRuleIds` | 文档未逐表重写；以 DTO 为准 |
| 低 | DTO 转换器数量 | `EContentCategory` 当前 15 类 | 文档已回写（UI 规格） |

### 3.4 Global 规格（2026-09-21）

| 级别 | 规格声明 | 代码事实 | 处理 |
|---|---|---|---|
| 高 | 界面不得直接访问 `AppRoot.Services` | 多个 Global 界面直接访问 | 代码缺口 #11 |
| 中 | 主动技 `[b]名称[/b]（技能 N）` | 实际 `[font_size=16]名称[/font_size]`，不加粗 | 文档已回写 |
| 中 | `RunUiController.cs` / `RunRuntime.cs:75` | 实际 `Ui/RunUiController.cs:148` / `RunRuntime.cs:95` | 文档已回写 |
| 中 | Run 全部界面 `CacheTime = 0` | `StorySelect` 保留默认 30s | 文档已回写 |
| 中 | 卡面 `custom_minimum_size = 160×208` | 场景无该属性，仅 offset | 文档已回写 |
| 中 | `AlertDlgPayload` 字段表 | 缺 `DescArgs` | 文档已回写 |
| 低 | 右侧栏 `anchor = 0.7` / y 106..130 | 实际 `0.69` / 92..114，动画 118..154 | 文档已回写 |
| 低 | `Def/` 存放 `CharacterDto` | `CharacterDto` 在 `Src/frame/content/definitions` | 文档已回写 |
| 低 | 多处 `file:line` 锚点过期 | 行为不受影响 | 未逐条重写；以代码为准 |

### 3.5 UI 与运行时规格（2026-05-15）

| 级别 | 规格声明 | 代码事实 | 处理 |
|---|---|---|---|
| 高 | 禁止主题覆写 / 颜色魔数 | 业务 UI 仍有多处 | 代码缺口 #17 |
| 中 | `InitUIManager` 在 Bootstrap 之前 | 实际 Bootstrap 之后（且必须如此） | 文档已回写 |
| 中 | `Binder.OnBusEvent` / `OnGlobalEvent` | 不存在；实际 `BindDecorated` / `On(caller: this)` | 文档已回写 |
| 中 | 脚本根 `user://mods` | 实际 `user://content_mods` | 文档已回写 |
| 中 | 覆盖全部 `scriptPath`（含故事） | 未收集故事；`StoryScriptInvoker` 无调用点 | 代码缺口 #13 |
| 中 | `UIMaskOpt.Alpha/ClickClose/Color` 生效 | 仅 `Runtime` 被消费 | 代码缺口 #14 / 文档已标注 |
| 中 | Pop/Page 也走 10s 加载超时 | 不进入 `_currOpening` | 代码缺口 #15 |
| 中 | 信号糖 `Action<long>` 等签名 | 实际为 Godot 专用委托；无 `OnTreeItemActivated` | 文档已回写 |
| 低 | `TickCacheDestroy` | 实际 `UIVoRegistry.Tick(delta)` | 文档已回写 |
| 低 | `EUILayer` 枚举顺序决定渲染 | 实际由 `Layers` / `TopLayers` 位置决定 | 文档已回写 |
| 低 | `BindingScope` 解绑后 `Bind` 抛异常 | 实际允许复用 | 文档已回写 |
| 低 | `UIRuntimeRegistry.TryGet` / `UIOpenChildAsync` / 七大注册表 | 实际 `Get` / `OpenChildAsync` / 15 类 | 文档已回写 |
| 低 | 同 owner 重复注册告警 | 静默覆盖 | 代码缺口 #16 |
| 低 | 非 BaseUI 的 `_ExitTree` sealed | 4 个节点未 sealed | 代码缺口 #18 |

### 3.6 种族设计参考（2026-12-11）

| 级别 | 规格声明 | 代码事实 | 处理 |
|---|---|---|---|
| 中 | 敌人 `race` 单值 | `undead_ghost` / `evil_thought` 为 `Undead, Unknown`；`EnemyDto.Race` 为 Flags | 文档已回写 |
| 中 | `AddPeg` / `ResetMarbleBoard` 已落地 | 实际 `TryAddPeg` / `ResetBoard`；后者仅预留 | 文档已回写 |
| 中 | 筛选一律走 `IdentityMatch` | `PartyCountAtLeast` / `CardPlayedThisTurn` / `SettledCardMatches` 也消费 `raceAny` | 文档已回写 |
| 低 | 爆弹 / 镭射 / 连锁锚点 | 实际几何与命中在 `MarbleBoard.Mechanics.cs` | 文档已回写 |
| 低 | `fantasy_race_resonance` 为现行示例 | 定义存在但无引用 | 文档已回写 |
| 低 | 职业 / 种族显示名「治疗 / 人类」 | 游戏内为「支援 / 人族」 | 文档已回写 |

### 3.7 战斗规格（2026-07-21）

| 级别 | 规格声明 | 代码事实 | 处理 |
|---|---|---|---|
| 高 | `onCardExecutionEnd` 钩子节点 | `BuffEffectHooksDto` 无字段，无分发 | 代码缺口 #20 / 文档已标注 |
| 高 | 不死恶灵幽灵 800 / 恶念 1800→2400→2800 / 50 物伤 | 内容与测试为幽灵 1200、恶念 1600→2000→2400、145×2 与 75 | 文档已回写 |
| 高 | 黑熊 600 / 首领 1200→1500 | 内容与测试为 800 / 1100→1300 | 文档已回写 |
| 高 | 佐治 400→600、物攻 5、`15 + 100% 魔攻` | 内容与测试为 400→500、物攻 10、`30 + 100% 物攻` | 文档已回写 |
| 中 | 敌方领域不支持 `turns` | `TrySetEnemyDomain(..., turns)` + `TickEnemyDomainDuration` 已支持 | 文档已回写 |
| 中 | `GainResource` 不吃 `targetFilter` | 实际会重解析；内容依赖该行为 | 文档已回写 |
| 中 | `BuffHolderRef(Target, HandSlotIndex)` | 现行仅 `(Target)` | 文档已回写 |
| 低 | `CardSettleEndedEvent` 携带 `Targets` | 只有 Started 携带；Ended 仅三字段 | 文档已回写 |
| 低 | 不得用 `marked` 表示聚焦 | `CombatTargetSelector` 仍接受 `randomEnemyPreferMarked` | **代码已删除该别名** |
| 低 | §13.1.3 被动挂载顺序 | 实际先被动、再共享开战技能 | 文档已回写 |
| 低 | `CardsDrawnEvent` 由 `RunBattleStart` 开局抽满 | 首回合抽牌统一走 `PlayerPhasePipeline` | 文档已回写 |
| 低 | §8 首回合跳过常规补牌 | 首回合同样按抽牌数 + `FirstTurnExtraDraw` | 文档已回写 |

---

## 4. 本轮新增 / 扩展的种族机制（不死族 · 植物族）

### 4.1 不死族

- **虚无（Void）**：`MarbleBoard.SetVoidField` 在盘底上方建立仅反弹弹珠的底墙；虚无期间球不再离盘，并获得默认 6 秒生命周期，耗尽后发 `MarbleBallExpiredEvent` 并保留已得 `Count` / `HealCount`。关闭虚无只清除自动赋予的生命周期，不覆盖内容显式指定的生命周期。
- **地形改造**：`MoveVoidFloor` / `setvoidfield` / `movevoidfloor` 支持开关与移动底墙；底墙高度受盘面几何校验。
- **弹珠特殊改造**：`MarbleBallTraits.IgnoreGravity`（移除重力）与 `GhostThroughPegs`（幽体穿钉：不反弹、不被推出，但仍触发撞钉三段式钩子、CP/SCP、爆弹 / 连锁 / 充能 / 播种与记分）。可在 `EnqueueMarbleBall` 入队时指定，或用 `applyballtraits` 对 queued / active / all 追加 / 覆盖；分裂球继承母球改造与生命周期。
- **表现**：盘面绘制虚无底墙、球体生命周期环与幽体光环；新增 `MarbleVoidStateChangedEvent` / `MarbleBallTraitsAppliedEvent`。
- **名词**：新增 `KW_VOID_TITLE/DESC`（虚无）及 `void` 词条分类。

### 4.2 植物族

- **特殊碰撞物生成**：`EMarblePegEffectKind.Spawn`。直击时按 `MarblePegSpawnSpec` 在父钉周围播撒类似弹珠的独立飞行碰撞物（玉米粒 / 石榴籽），支持点数、半径比例、散布、初速度、生命周期、次数与颜色继承；它们与弹珠共用碰撞物理，但撞钉接触只走「被命中 / 记分 / 非半径附加效果」，不触发「被弹珠撞击」与弹珠侧 CP / SCP / 球爆弹 / 连锁 / 充能，**也不增加撞钉半径**；爆弹 / 连锁等派生命中不触发、不消耗次数。
- **撞钉数值成长**：`SetPegGrowth(pointsOnHit, pointsPerTurn, radiusPerTurn)`。命中加点、回合末全钉加点 / 加半径，半径受 `MaxPegRadius` 约束并触发合并。
- **内容入口**：`ModifyMarbleBoard` 新增 `spawnspecialpeg`（`corn` / `pomegranate` 预设）与 `setpeggrowth`；`TryReadPegEffect` 读取 `spawnCount` / `spawnPoints` / `spawnRadiusScale` / `spawnSpread` / `spawnSpeed` / `spawnLifetimeSeconds` / `spawnCharges` / `spawnInheritColor`。
- **表现**：`MarbleSpecialObjectSpawnedEvent` / `MarbleSpecialObjectRemovedEvent` 驱动播撒冲击波、种子火花与消散特效。
- **名词**：新增 `KW_PEG_SPAWN_TITLE/DESC`（特殊碰撞物）与 `KW_PEG_GROWTH_TITLE/DESC`（撞钉成长）。

### 4.3 验证

- `dotnet build kemo_card.csproj`：0 error。
- `dotnet test Tests/kemo_card.Ui.Tests`：全量 1483 通过；新增 `MarbleRaceMechanicsTests` 13 条覆盖虚无底墙 / 生命周期、关闭虚无、移除重力、幽体穿钉、飞行特殊碰撞物、撞钉命中链路与不增半径、镭射 / 爆弹 / 连锁不膨胀撞钉、撞钉成长、批量改造、虚无跨回合保留、特殊碰撞物配置上限、下一颗弹珠首撞生成玉米粒与内容参数。

---

## 5. 后续建议

1. 先处理 §2.1 的 #1–#5（奖励、终局、卡组校验、卡包内容、初始卡入收藏），它们直接决定 Run 环是否闭环。
2. 再处理 #11 / #17 / #18 的 UI 约定违规，避免继续扩大主题与门面债务。
3. 规格中已标注「未落地」的字段（`ExperiencedEvents`、`DefinitionVersions`、遗物 UI、旧档迁移）应在下一次重构时二选一：补实现或删除契约。
