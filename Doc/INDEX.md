# 文档索引

> Agent 请先读 [AGENT.md](AGENT.md)。本文列出活规格、进行中计划、导读与归档入口。

**最后修订**：2026-12-24（新增框架代码全面审查记录）

---

## 活规格（`Doc/superpowers/specs/`，固定 6 份）

权威链与上位关系见 [AGENT.md §4](AGENT.md)。新功能落地时把耐用规则并入对应规格、原文档 `git mv` 进归档——**不再新增活规格**，除非它属于全新领域并同时更新 AGENT §4 与本表。

| 文档 | 角色 |
|------|------|
| [2026-05-11-kemo-card-design.md](superpowers/specs/2026-05-11-kemo-card-design.md) | **权威总规格**：单机三人队 / 产品形态 / 宿主·Mod 分界 / Run 环与账本 / 卡牌双层 / 角色池与被动 / 消耗品边界 |
| [2026-07-21-combat-system-design.md](superpowers/specs/2026-07-21-combat-system-design.md) | **战斗规格**（`Src/mod/combat`） |
| [2026-06-22-run-mod-design.md](superpowers/specs/2026-06-22-run-mod-design.md) | **Run 规格**（`Src/mod/run`） |
| [2026-09-21-global-mod-design.md](superpowers/specs/2026-09-21-global-mod-design.md) | **Global 规格**（`Src/mod/global`） |
| [2026-05-17-content-mod-manager-design.md](superpowers/specs/2026-05-17-content-mod-manager-design.md) | **内容与数据规格**：内容 Mod 管道 + 内容定义 DTO + 角色/战斗实例 |
| [2026-05-15-ui-manager-design.md](superpowers/specs/2026-05-15-ui-manager-design.md) | **UI 与运行时规格**（`Src/frame` + `Src/domain`）：UI 管理器与 BaseUI / 界面归属 + `BindingScope` / 事件分发器 / 条件系统（引擎在 `frame`，域契约在 `domain`） / Mod 脚本运行时（宿主在 `frame`，调用器在 `domain`） |

被并入章节的原段号保留在标题里（「（原 §N）」），代码注释按旧段号引用时扫描标题即可定位。

## 进行中计划（`Doc/superpowers/plans/`）

- [首批屏蔽角色重做](superpowers/plans/2026-12-23-character-rework-01.md)（参宿四、卡特、克鲁克斯、克罗塞尔）。已完成实现、导出与全量测试（1560/1560），已解除屏蔽。
- [第二批屏蔽角色重做](superpowers/plans/2026-12-23-character-rework-02.md)（丘比特、德古拉、爱因斯坦、恩尼格玛）。已完成实现、导出与全量测试（1647/1647），已解除屏蔽。
- [第三批：剩余 20 名屏蔽角色重做设计稿](superpowers/plans/2026-12-23-character-rework-03-remaining-20.md)（海山二等 20 人，分 5 组）。首版设计与文案已更新，仍保持 `disabled: true`，待逐组审阅确认后实现。
- [2026-11-30-combat-flow-audit-and-alignment-implementation-plan.md](superpowers/plans/2026-11-30-combat-flow-audit-and-alignment-implementation-plan.md)：战斗全链路审查与对齐，仍有未落地任务。

新计划放此目录；完成后 `git mv` 至归档并更新引用。

## 新手导读与教程（`Doc/guides/`）

- [战斗系统新手导读](guides/combat-beginner-guide.md)：核心战斗流程图、关键概念、界面操作路径与常见决策点
- [战斗新手教程故事](guides/combat-tutorial-story.md)：对应游戏内 `combat-tutorial` 故事的分步骤强引导

> 同步约束：战斗规则、伤害/DOT/弹珠机制或 `CombatWin` 界面交互变更时，需同步更新这两份文档。

## 设计参考（`Doc/`）

- [种族特色设计参考](race-design-reference.md)：各族核心定位、可搭载的通用机制原语与落地锚点；设计新角色 / 卡牌 / 被动时查阅（非权威规格，结算规则仍以规格为准）。

## 归档（`Doc/archive/superpowers/`）

已落地功能级设计与实现计划，正文保留备查。

- 规格归档：[archive/superpowers/specs/](archive/superpowers/specs/)
- 计划归档：[archive/superpowers/plans/](archive/superpowers/plans/)

仍常被引用的归档文档：

- [单机三人队与即时出牌重构决策](archive/superpowers/specs/2026-11-18-single-player-refactor-decisions.md)、[弹珠阶段与轮值普攻设计](archive/superpowers/specs/2026-11-23-marble-phase-design.md)：规则已并入总规格与战斗规格
- [种族玩法与全角色重构设计](archive/superpowers/plans/2026-12-07-race-and-character-refactor-design.md)
- [弹珠与撞钉颜色及治疗 Count 设计](archive/superpowers/plans/2026-12-03-marble-color-and-heal-design.md)
- [战斗规格对齐交接](archive/superpowers/plans/2026-07-28-combat-spec-alignment-handoff.md)

## 审查记录（`Doc/reviews/`）

[战斗审查](reviews/2026-10-06-combat-audit.md)、[Git 差异复查](reviews/2026-10-06-git-diff-review.md)、[UI 框架审查](reviews/2026-10-06-ui-framework-audit.md)、[UI 框架复查](reviews/2026-10-18-ui-framework-review.md)、[文档与代码一致性审查](reviews/2026-12-11-doc-code-consistency-audit.md)、[弹珠种族机制改动审查](reviews/2026-12-11-marble-race-change-review.md)、[框架代码审查](reviews/2026-12-24-frame-code-audit.md)、[全模块代码审查](reviews/2026-12-24-full-module-code-review.md)；真实 Godot 节点检查入口见 [headless 回归说明](../Tests/kemo_card.Ui.Headless/README.md)。

## 维护

更新地图或归档策略时使用 skill `.cursor/skills/maintain-agent-doc/`，并同步本 INDEX（若增删活规格/归档类别）。
