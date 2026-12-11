# 弹珠种族机制改动审查（2026-12-11）

> **范围**：当前工作区中与不死族 / 植物族弹珠机制、战斗调试面板「玉米粒首撞」相关的代码改动。
> **目标**：不只看当前用例，检查复用边界、可扩展性与后续维护成本。
> **结论**：已把重复的弹珠 / 特殊碰撞物推进逻辑收敛为同一套活动体管线，并把生成预设、数量上限、离场原因与来源类别抽成可复用数据；剩余耦合点列在 §3，暂未扩大改动。

---

## 1. 本轮已完成的复用 / 扩展性重构

### 1.1 活动体推进统一

**问题**：弹珠与特殊碰撞物原本各自维护一份「物理推进 + 撞钉接触 + 离场判断」循环，后续新增活动体（玉米粒、石榴籽之外的植物造物、飞刀等）需要复制第二份、第三份。

**改动**：
- `MarbleBoard.AdvanceStep` 只负责按顺序遍历 `_balls` / `_specialObjects`。
- 新增 `AdvanceBody(body, MarbleBodyKind, ...)` 统一处理：
  - 连续碰撞推进、重力 / 墙壁 / 撞钉反弹、生命周期、困球；
  - 首次碰撞附魔 `FirstHitSpawn`；
  - 撞钉接触、离场事件。
- `MarbleBodyKind { Ball, SpecialObject }` 是唯一分支点：弹珠走钩子 1 + CP / SCP / 球侧效果；特殊碰撞物只走撞钉「被命中 / 记分」。
- 新增 `EmitBodyRemoved`，统一把离场原因映射到弹珠 / 特殊碰撞物事件。

**收益**：新增活动体只需扩展 `MarbleBodyKind` 与对应接触策略，不再复制整段步进循环。

### 1.2 撞钉接触携带来源类别

**问题**：原 `MarblePegContact` 只有 `GrowRadius` 布尔值，未来再出现「不记分但触发命中」「只触发钩子 1」等来源时需要不断加布尔字段。

**改动**：
- `MarblePegContact` 改为携带 `MarblePegHitSourceKind SourceKind`（默认 `Ball`）。
- `ApplyStepPegEffectsAndMerge` 从来源类别推导：
  - 半径成长：仅 `Ball`；
  - 播种：`Ball` / `Projectile`；
  - 点数成长 / 附加效果：按现有命中链路。
- `ApplyPegHitGrowthAndEffect` 的 `growRadius` 改为必填参数，避免新增调用点时漏传而误膨胀。

**收益**：来源策略集中在一处，新增来源不需要再扩展 `MarblePegContact` 字段。

### 1.3 特殊碰撞物生成规格与预设

**问题**：玉米粒 / 石榴籽参数在 `SkillActionExecutor` 与调试面板各写一遍，改一个默认值要改多处；`MarblePegSpawnSpec` 里同时保留 `Charges` 与 `MarblePegEffect.RemainingTriggers`，两份触发次数容易漂移。

**改动**：
- `MarblePegSpawnSpec` 增加 `MaxCount` 与 `Corn(count)` / `Pomegranate(count)` 预设；调试面板与内容动作共用同一预设。
- 删除 `MarblePegSpawnSpec.Charges`：触发次数统一由 `MarblePegEffect.RemainingTriggers`（内容参数 `spawnCharges` / `charges`）承载。
- 单次生成数量统一夹紧到 `MaxCount`。

**收益**：预设、上限、参数语义各只有一处权威定义。

### 1.4 数量上限与离场原因可配置 / 可复用

- 特殊碰撞物数量上限从 `MarbleBoard` 常量移到 `MarblePhysicsConfig.MaxSpecialObjects`（0–40，配置只能下调），与 `MaxActiveBalls` 同口径。
- `MarbleSpecialObjectRemovalReason` 收敛为 `MarbleBodyRemovalReason`，弹珠与特殊碰撞物共用离场原因。

### 1.5 首次碰撞附魔

- `MarbleBallSpec.FirstHitSpawn` 是通用字段，不在调试面板里写死；`MarbleQueue.SetFirstBallFirstHitSpawn` / `MarbleRuntime.SetNextBallFirstHitSpawn` 可被卡牌、消耗品或后续调试选项复用。
- 调试服务 `AddCornOnNextBallFirstHit` 只负责组装 `Corn(count)` 预设，不复制生成逻辑。
- 首次碰撞支持墙壁或撞钉；若首次接触来自已贴合撞钉，则由接触链路兜底消耗，仍只触发一次。

### 1.6 遍历安全

- `AdvanceStep` 对 `_balls` / `_specialObjects` 先捕获数量再按索引推进；单步内派生效果追加的新活动体从下一步开始推进，避免在 `foreach` 中修改集合。

---

## 2. 验证

- `dotnet build kemo_card.csproj`：成功。
- `dotnet test Tests/kemo_card.Ui.Tests`：**1483 通过，0 失败**。
- 新增 / 更新测试覆盖：
  - 特殊碰撞物命中不触发钩子 1、不增加 CP / SCP、不增加撞钉半径；
  - 镭射 / 爆弹 / 连锁同样不膨胀撞钉；
  - 特殊碰撞物数量上限可配置；
  - 下一颗弹珠首撞生成 X 个玉米粒；
  - 虚无 / 幽体 / 移除重力 / 生育 / 撞钉成长。

---

## 3. 仍可继续收敛的点（未在本轮改动）

1. **`MarbleBall` 同时承担弹珠与特殊碰撞物**：当前字段与物理完全一致，复用成本低；若后续出现第三类活动体（例如不参与撞钉的飘浮物），再抽 `MarbleBody` 基类或接口，而不是继续加 `bool` 分支。
2. **命中策略仍是布尔 + switch**：若来源继续增加（例如「只记分不触发附加效果」的新来源），建议把 `allowSpawn` / `growRadius` / `allowAttachedEffect` 收成 `MarblePegHitPolicy` 表，而不是继续加参数。
3. **`FirstHitSpawn` 只支持播撒**：若未来需要「首次碰撞施加 Buff」「首次碰撞分裂」等效果，应把它泛化为 `FirstHitEffect` 列表或效果引用，而不是在 `MarbleBallSpec` 上继续堆字段。
4. **`MarbleBoard` 体量**：当前已拆 `Mechanics` / `Forecast` partial；活动体推进与特殊碰撞物生成继续增长时，可再拆 `MarbleBoard.Bodies.cs`，保持单文件可读性。
5. **UI 绘制重复**：`DrawActiveBalls` 与 `DrawSpecialObjects` 都有点数标签 / 高光逻辑；若活动体视觉继续分化，抽出共享的点数标签 / 光环绘制 helper。
6. **调试服务入口**：`AddCornOnNextBallFirstHit` 仍是任务专用入口；后续调试若需要其它首次碰撞效果，直接复用 `MarbleRuntime.SetNextBallFirstHitSpawn(spec)`，不要再加专用方法。
