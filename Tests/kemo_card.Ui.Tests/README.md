# kemo_card.Ui.Tests 编写规范

本工程为不依赖 Godot 引擎的纯 C# NUnit 单元测试套件。

## 目录结构

| 目录 | 职责 |
|---|---|
| `Combat/` | 战斗核心规则、Buff、伤害管线、充能球、弹珠物理/结算、出货内容不变量与角色/Boss 关键联动 |
| `Run/` | 局内流程、调试服务、队伍编辑、存档与恢复 |
| `Gas/` | 属性聚合器、GE 持续时间/标签/伤害执行 |
| `Condition/` | 条件注册、解析、求值与持久化条件域 |
| `Content/` | 内容定义校验、环检测、Mod 发现/激活/管线/翻译加载、JSON 转换器 |
| `Ui/` | UI 框架生命周期、打开参数、路由契约、红点、事件派发、场景静态守卫 |
| `Codex/` | 图鉴与文案构建、关键词目录 |
| `Scripting/` | PuerTS 脚本目录、路径安全加载、运行时生命周期 |
| `Audio/` | 音频设置加载、静音位、Sound 门面 |
| `Core/` | 日志、显示设置、全局存档、RNG、本地化完整性 |
| `TestSupport/` | 公共夹具：`TempTestDirectory`、`TestRepoPaths`、`ContentModTestHelper`、录音/日志替身 |

## 编写约定

1. **按业务域命名，禁止过程命名**：不得新建 `Phase*`、`Audit*`、`DiffReview*`、`ReviewFix*`、`Extended*`、`New*` 等按开发批次/审查轮次命名的测试文件；回归用例直接补进对应的业务域测试类。
2. **区分“不变量守卫”与“策划数值”**：
   - 全量出货内容的结构约束（无校验剔除、主动链合法、4 被动、4 专属卡 40 点预算等）统一写在 `Combat/BaseGameContentInvariantsTests.cs`。
   - **禁止**在单个角色/卡牌测试中逐字段抄写 JSON 数值或重复断言 40 点预算。
   - 机制行为优先使用**合成 DTO** 配合 `CombatSimulationTestBuilder.Create()` 编写，避免耦合策划平衡数值。
3. **测试基础设施与卫生**：
   - 只读访问出货内容一律使用 `BaseGameContent.ReadOnlyRegistry`；需要修改 `Store.*Mutable` 的用例使用 `BaseGameContent.BuildRegistry()`。
   - 需要临时目录时一律使用 `using var root = new TempTestDirectory("prefix");`，禁止在 `Path.GetTempPath()` 下手动建目录不删。
   - 修改静态全局状态（`ConditionDomains`、`LocaleRegistry`、`RedDotService`、`AppLog`、`Sound`）的夹具必须在 `[TearDown]` 中还原。
   - 创建的 `CombatSimulation`、`ModScriptRuntime` 一律加 `using`。
   - 常用目标引用复用 `CombatTestHelper.Player(i)` / `CombatTestHelper.Enemy(i)`；仓库路径复用 `TestRepoPaths`。
4. **保持 `.cs.uid` 配对**：在 `Tests/kemo_card.Ui.Tests` 下删除或移动 `.cs` 文件时，同步删除或移动同名的 `.cs.uid` 文件。
