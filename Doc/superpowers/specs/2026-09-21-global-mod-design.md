# Global 功能规格（主菜单 · 图鉴 · 详情 · 设置 · 词典 · 界面主题）

**日期**：2026-09-21
**最后修订**：2026-12-11（精简：删除段号索引表，两套历史主题收为指针，Toast 与被动展示章节按现行实现重写）
**状态**：已实装
**关系**：服从 [总规格](./2026-05-11-kemo-card-design.md) 与 [UI 与运行时规格](./2026-05-15-ui-manager-design.md)；界面归属与订阅生命周期以后者为准。

---

## 本文承载的下级规格（2026-09-21 合并并归档）

本文是 **Global 功能 Mod**（`Src/mod/global/`，`GlobalMod.FeatureId = "global"`）的**唯一权威文档**。原分散在 5 份下级规格里的 Global 侧内容已整篇合并进来，原件已归档到 `Doc/archive/superpowers/specs/`。

| 原规格 | 归档路径 | 并入本文 |
|---|---|---|
| `2026-09-21-ui-parchment-redesign-design.md` | `Doc/archive/superpowers/specs/2026-09-21-ui-parchment-redesign-design.md` | **§3**（整篇，原 §1–§7）——**已被 §2.4 像素街机主题取代**，仅留指针 |
| `2026-09-19-ui-theme-and-debug-panel.md` | `Doc/archive/superpowers/specs/2026-09-19-ui-theme-and-debug-panel.md` | **§4**（原 §1–§2，**已被取代**）、**§5**（原 §3）、**§6**（原 §4）、**§7**（原 §5）、**§8**（原 §6）、**§9**（原 §7） |
| `2026-08-04-toast-component-design.md` | `Doc/archive/superpowers/specs/2026-08-04-toast-component-design.md` | **§10**（整篇，原「概述」+ §1–§8） |
| `2026-09-21-pause-menu-and-glossary-design.md` | `Doc/archive/superpowers/specs/2026-09-21-pause-menu-and-glossary-design.md` | **§11**（仅**词典**章节：原 §3 / §4 / §5 整篇并入） |
| `2026-09-21-reinhardt-and-normal-attack-extensions.md` | `Doc/archive/superpowers/specs/2026-09-21-reinhardt-and-normal-attack-extensions.md` | **§12**（仅**原 §12.2 的 UI 部分**） |

> **段号保真**：被并入的章节一律保留**原段号**注记（形如「§3.2 调色板（原 §2）」），按旧段号引用的注释扫描标题即可定位；本文不再单列索引表（原 §13 已收为空号）。

> ESC 系统菜单部分归 [Run 规格](./2026-06-22-run-mod-design.md)。

---

## 1. 本文定位与 Global 功能边界

Global 功能 Mod 是**启动期常驻、跨越所有 Run 会话**的那一半：主菜单、图鉴、卡牌/角色详情、设置、通用 Alert、词典、Toast、词条提示，以及被所有界面复用的**主题资源与按钮基类**。Run 侧的界面（选故事、Run 主界面、队伍编辑、只读卡组界面、ESC 系统菜单）与调试面板**语义层**不在本文的界面上，归 [Run 规格](./2026-06-22-run-mod-design.md)。

### 1.1 代码归属

```
Src/mod/global/
├── GlobalMod.cs                  # Global 功能 Mod（BaseMod；FeatureId = "global"）+ 界面注册声明
├── GlobalModController.cs        # 门面：存档读写、设置项、解锁、各界面静态打开入口
├── Condition/                    # 全局条件域
├── Def/                          # 全局 UI 定义辅助（颜色 / 卡面等；CharacterDto 在 Src/domain/content/definitions）
├── Events/                       # Global 侧事件
├── Glossary/                     # 词典语义层（GlossaryBuilder 等，可单测）
├── Save/                         # 全局存档（GlobalSaveService / GlobalSaveDto）
└── Ui/                           # 全部界面（见 §2 界面清单）
    ├── Themes/KemoTheme.cs       # 色板代码镜像 + 主题资源路径
    ├── Comp/                     # 复用组件：BaseKemoButton / BaseCardItem / BaseCharacterItem /
    │                             #   BaseDlgComp / BasePager / Setting*Row / CharacterPresenter
    ├── Tip/                      # 词条提示层（KeywordTipLayer.tscn / KeywordTipService / KeywordTipPanel）
    └── Toast/                    # Toast 通用组件（ToastService / ToastLayer / ToastItem）
```

> 界面命名与路径由 `GlobalUiIds`（`Src/mod/global/Ui/GlobalUiIds.cs`）与各界面自己的 `UIDir` 决定，**不另立第二套命名**。

### 1.2 与其它规格的关系

- **界面归属与订阅生命周期**：[UI 与运行时规格](./2026-05-15-ui-manager-design.md)（§13 场景约定、§13.2 `node_paths`）与 [ui-mod-binding 规格](./2026-05-15-ui-manager-design.md)（UI 与运行时规格 §14）为上层约束，本文只写 Global 侧的**具体值**。
- **玩法数据**：卡牌/角色/充能球等定义来自内容管线（[内容 Mod 规格](./2026-05-17-content-mod-manager-design.md)），Global 界面只**读**不**写**。
- **Run 侧界面**：[Run 规格](./2026-06-22-run-mod-design.md)；ESC 系统菜单、调试面板归属 Run，本文仅在调用点出现时给出入口名。
- **UI 框架**：视觉改造**不改 UI 代码框架**（`Src/frame/ui` 不动）；主题资源与色板的分工见 §4。

---

## 2. 界面清单（权威表）

本节由代码逐一核对生成，是「Global 有哪些界面、谁归属、从哪开、缓存多久」的**唯一权威表**。核对依据（文件:行）：

| 依据 | 位置 |
|---|---|
| 功能 Mod 登记入口 | `Src/mod/FeatureModCatalog.cs:30-34`（`FeatureModCatalog.Features`，逐行 `new(GlobalMod.FeatureId, GlobalMod.GetUIRegistrations)`） |
| Global 界面注册声明 | `Src/mod/global/GlobalMod.cs:44-56`（`GlobalMod.GetUIRegistrations()`） |
| 界面 id 常量 | `Src/mod/global/Ui/GlobalUiIds.cs:5-13` |
| 场景路径规则 | `Src/frame/ui/UIRuntimeRegistry.cs:32` 与 `Src/frame/ui/Base/BaseUI.cs:47`：`res://{Dir}/{Id}.tscn` |
| 默认打开参数 | `Src/frame/ui/Def/DefaultUIOpenOpt.cs:9-51`、`Src/frame/ui/Def/UIOpenOpt.cs:51,125` |
| 注册项类型 | `Src/frame/ui/UIRegistration.cs:24-62`（`Page` / `Dialog` / `Window` / `Popup`） |
| 门面解析 | `Src/frame/ui/IUiFacadeProvider.cs:12-19`；实现 `Src/mod/ModFactory.cs:32,65-70` |

### 2.1 权威表

| 界面 id | 类与场景路径 | 归属 Mod（`OwnerModId`） | 打开入口 | 缓存策略 | 备注 |
|---|---|---|---|---|---|
| `MenuWin` | `MenuWin : BaseWin`<br>`res://Src/mod/global/Ui/MenuWin.tscn` | `global` | `GlobalModController.OpenMenuAsync()`；启动期由 `MainRoot` 调一次（`Src/MainRoot.cs:93`） | 默认缓存 30000 ms；`EUIType.Win` → `Layer = Win`、`Align = Full`、`HideBelow = true` | 注册为 `UIRegistration.Window`（`GlobalMod.cs:46`）；按钮：新游戏 / 继续 / 设置 / 图鉴 / 退出（`MenuWin.cs:19-45`）。**当前无词典入口** |
| `CodexDlg` | `CodexDlg : BaseDlg`<br>`res://Src/mod/global/Ui/CodexDlg.tscn` | `global` | `GlobalModController.OpenCodexAsync()`（`GlobalModController.cs:91`）；调用点 `MenuWin.cs:38`、`RunPauseDlg.cs:40` | 默认缓存 30000 ms；`EUIType.Dlg` → `Layer = Dlg`、`Align = Center`、`AnimType = SkipReOpen` | 注册为 `UIRegistration.Dialog`（`GlobalMod.cs:48`）。页签页：卡牌页 = 左筛选栏 + 4×2 卡面 + `BasePager`（自动隐藏已屏蔽角色的专属卡）；角色页 = `BaseCharacterItem` 网格（默认隐藏 `disabled` 角色，仅调试构建 `OS.IsDebugBuild()` 下提供「已屏蔽」筛选条件并对已屏蔽角色显示角标）；名词页（`UI_TERM`）= 分类/搜索筛选栏 + `BaseTermItem` 网格 + 悬停 Tip（释义/来源/关联内容） |
| `CardDetailsDlg` | `CardDetailsDlg : BaseDlg`<br>`res://Src/mod/global/Ui/CardDetailsDlg.tscn` | `global` | `GlobalModController.OpenCardDetailsAsync(string cardId, int? displayValue = null)`（`GlobalModController.cs:120`）；另有组件级自开：`BaseCardItem.cs:202` | 默认缓存 30000 ms | 注册为 `UIRegistration.Dialog`（`GlobalMod.cs:49`）。载荷 `CardDetailsDlgPayload { CardId, DisplayValue }`；调用点 `RunCharacterDeckDlg.cs:268` |
| `CharacterDetailsDlg` | `CharacterDetailsDlg : BaseDlg`<br>`res://Src/mod/global/Ui/CharacterDetailsDlg.tscn` | `global` | **无 Controller 入口**：由组件 `BaseCharacterItem` 直接 `UIManager.OpenAsync(UiId<CharacterDetailsDlgPayload>(GlobalUiIds.CharacterDetails), …)`（`Comp/BaseCharacterItem.cs:130-135`） | 默认缓存 30000 ms | 注册为 `UIRegistration.Dialog`（`GlobalMod.cs:50`）。载荷 `CharacterDetailsDlgPayload { CharacterId }`；专属卡牌区见 §12 |
| `SettingDlg` | `SettingDlg : BaseDlg`<br>`res://Src/mod/global/Ui/SettingDlg.tscn` | `global` | `GlobalModController.OpenSettingAsync()`（`GlobalModController.cs:96`）；调用点 `MenuWin.cs:33`、`RunPauseDlg.cs:39` | 默认缓存 30000 ms | 注册为 `UIRegistration.Dialog`（`GlobalMod.cs:51`）。写入走 `GlobalModController.SetSetting(key, value)`；行组件 `SettingToggleRow` / `SettingSliderRow` / `SettingDropdownRow` |
| `AlertDlg` | `AlertDlg : BaseDlg`<br>`res://Src/mod/global/Ui/AlertDlg.tscn` | `global` | `GlobalModController.OpenAlertAsync(AlertDlgPayload payload)`（`GlobalModController.cs:110`）；调用点 `RunPauseDlg.cs:83`、`RunMainWin.cs:263`、`SettingDlg.cs:450` | 默认缓存 30000 ms | 注册为 `UIRegistration.Dialog`（`GlobalMod.cs:52`）。`AlertDlgPayload`：`TitleKey` / `DescKey` / `DescArgs` / `OkTextKey` / `CancelTextKey` / `OkCallback` / `CancelCallback` / `CallbackWhenClose` / `Time`（秒，≤0 = 无倒计时）；可选 `CheckboxTextKey` / `CheckboxDefaultChecked` / `OkCallbackWithCheckbox` 在按钮行左侧显示附加勾选（如「本局不再提醒」），确认时把勾选状态回传 |
| `GlossaryDlg` | `GlossaryDlg : BaseDlg`<br>`res://Src/mod/global/Ui/GlossaryDlg.tscn` | `global` | `GlobalModController.OpenGlossaryAsync()`（`GlobalModController.cs:104`）；调用点 `RunPauseDlg.cs:41` | 默认缓存（`GlobalMod.cs:54` 注释明确保留默认缓存） | 注册为 `UIRegistration.Dialog`（`GlobalMod.cs:55`）。无载荷；内容在 `OnOpen` 时由 `GlossaryBuilder.Build(store)` 现算（见 §11） |

**缓存策略的统一口径**：`GlobalMod.GetUIRegistrations()` 的注册大多不设置 `UIRegistration.OpenOpt`，因此落在 `DefaultUIOpenOpt.ForType(EUIType)` + `UIOpenOpt.DefaultCacheTime = 30000`（`UIOpenOpt.cs:51`、`DefaultUIOpenOpt.cs:12`）上：**关闭后保留 30 秒，超时销毁**；重开（`SkipReOpen`）复用缓存实例，界面生命周期方法照常按缓存语义重跑（订阅挂在 `_EnterTree`，见 §5）。对比 Run 侧：`RunMod` 为其界面显式设 `OpenOpt = new UIOpenOpt { CacheTime = 0 }`（`Src/mod/run/RunMod.cs:191-221`；`StorySelect` 例外，保留默认缓存），Run 结束时另有 `UIManager.CloseByOwner(RunMod.FeatureId, destroy: true)`（`Src/mod/run/Ui/RunUiController.cs:148`、`Src/mod/run/RunRuntime.cs:95`）——Global 界面**不参与**这套销毁，跨 Run 常驻。

### 2.2 门面与打开入口

- 启动期由 `FeatureModCatalog.Features` 迭代注册（`FeatureModCatalog.cs:30-34`），`GlobalMod` 用 `GlobalMod.FeatureId` 作为 `OwnerModId`（`GlobalMod.cs:33,46-55`）。
- 门面解析：`ModStartupResult : IUiFacadeProvider` 按 `OwnerModId` 分发，`GlobalMod.FeatureId => GlobalController`（`Src/mod/ModFactory.cs:65-70`）；界面侧统一经 `BaseWin.Facade<TFacade>()` 取用，**不得直接访问 `AppRoot.Services`**（`IUiFacadeProvider.cs:10`）。
- 跨功能入口：Run 界面直接调 `GlobalModController` 的静态打开入口（对称地，`MenuWin`（Global）调 `RunUiController.OpenStorySelectAsync`），本轮不引入新的门面层（见 §11.1）。

### 2.3 未纳入注册表的界面件（存目）

以下构件随 Global 一起存在，但**不是** `UIRegistration`，因此不占上表一行：

| 构件 | 挂载方式 | 依据 |
|---|---|---|
| 词条提示层 `KeywordTipLayer.tscn` | 由根节点直接加为子节点（`EnsureKeywordTipLayer()`），不注册 UIId | `Src/MainRoot.cs:56,199`；组件 `Ui/Tip/KeywordTipService.cs` |
| Toast（`ToastService` / `ToastItem`） | 挂 `EUILayer.Notice`，经 `ToastLayer.tscn` 预制体 + `UiNodePool` 复用（见 §10） | 见 §10.3 / §10.5 |
| 复用组件（`BaseKemoButton` / `BaseCardItem` / `BaseCharacterItem` / `BaseDlgComp` / `BasePager` / `Setting*Row` / `CharacterPresenter` / `VirtualList`） | 场景内实例化，不是独立界面 | 见 §5 / §12 |

---

### 2.4 当前 UI 主题（像素街机）

共享主题由 `Resource/Asset/Theme/kemo_theme.tres` 挂载。深紫用于页面与面板，薄荷绿用于选中和主操作，暖橙用于「结束出牌」。共享按钮和卡框使用独立的九宫格纹理；界面布局、文案、交互区和状态由场景与控件管理。

- 主菜单由独立的像素遗迹底图和三个卡牌部件组成。卡框与剑、盾、火焰图标可单独更新。缺少专属卡图时，卡牌按类型显示剑、盾、符文或支援图标。
- 肉鸽界面的顶部栏展示章节、环数、阶段、金币、种子、队伍与保存入口。地图底图在节点和连线下方，路线分组沿用原有规则。
- 战斗的队伍生命、道具和暂停位于顶部。舞台底图、角色层、手牌和弹珠控件分别由场景节点承载。战斗单位缺少立绘时显示独立的占位图标。
- `Resource/Asset/Ui/Arcade/run_backdrops.tres` 配置地图和战斗各自的默认背景。地图可按环数覆盖，战斗可按战斗 ID 覆盖。当前第二环使用沼泽，`undead_discovery` 使用落日峡谷。直接调整该资源即可更换配图。
- 背景素材由内置 ImageGen 生成。图像提示以已确认的像素街机稿为风格参考，只生成无界面元素的场景纹理。五张贴图分别是主菜单深紫夜色遗迹、地图夜色群山与沼泽、战场石拱廊与落日峡谷。

## 3. UI 主题（历史实现：羊皮纸）（原 2026-09-21 羊皮纸重构规格 §1–§7）

> 本节已被 §2.4 的**像素街机**主题整体取代（现行主题资源 `Resource/Asset/Theme/kemo_theme.tres` 与 `KemoPalette` 均为像素街机色板）。原「暖色卡桌·羊皮纸」的调色板、主题资源覆盖清单、页面解剖（Rail / 活页夹 / 居中小窗）与代码侧改动清单见归档 `Doc/archive/superpowers/specs/2026-09-21-ui-parchment-redesign-design.md` §1–§7；本节只保留空号以维持原段号对应（§3.1–§3.7）。

## 4. 主题资源与色板分工（原 2026-09-19 UI 主题规格 §1–§2）

> 原「深蓝夜色 + 琥珀金」调色板与样式值已被 §2.4 的像素街机主题取代（旧值见归档 `Doc/archive/superpowers/specs/2026-09-19-ui-theme-and-debug-panel.md` §1–§2）。下列分工与约束**现行仍生效**：

- **主题是资源文件，不在运行时动态构建**：`Resource/Asset/Theme/kemo_theme.tres`（StyleBox 全部 `SubResource` 内联），由 `project.godot` 的 `[gui] theme/custom` 挂载，引擎启动即作用于所有 Control；代码不再调用 `GetWindow().Theme = ...`。
- `KemoTheme`（`Src/mod/global/Ui/Themes/KemoTheme.cs`）只保留常量：`ResourcePath` 与类型变体名（`Primary` / `MapNode` / `Selected` / `Caption` / `DangerText` / `QuietText`）。
- `KemoPalette` 是**代码侧动态着色的唯一色源**（如开关轨道、血条色阶）；**禁止在场景 / 代码里内联魔法色值**，`RunDebugDlg` 的调试专用色是唯一豁免。场景侧样式（StyleBox / 字体色）写进主题资源。
- `project.godot` 显示基线：1280×720 viewport、`canvas_items` stretch、`expand` aspect。

---

## 5. BaseKemoButton 重构（原 2026-09-19 §3）

`Src/mod/global/Ui/Comp/BaseKemoButton.cs`：项目按钮基类，**所有界面按钮必须挂载**（原生 Button 一律禁止）。

- 动效：悬停缩放（Back 缓动过冲）+ 提亮、按压缩放（短于悬停）、禁用降不透明度；全部可经 Export 关闭/调参。
- 主按钮：勾选 `Primary` 应用主题资源里的主操作变体（`KemoTheme.PrimaryVariation` = 资源中的同名 TypeVariation）。

> 现行像素街机主题下 `Primary` 变体为琥珀橙主操作按钮；`Primary` 的**语义**（主操作按钮）与本节其余描述不变。

- 词条提示：`KeywordIds` 导出数组 + `KeywordCatalog`，悬停延迟（`TipDelaySec`）后弹出 Tip 组件。
- **订阅生命周期**：全部订阅经 `BindingScope` 登记（ui-mod-binding 规格 §4.3 → [UI 与运行时规格 §14](./2026-05-15-ui-manager-design.md)），且挂在 `_EnterTree` 而非 `_Ready`——界面进缓存走 `RemoveChild`，重开时 `AddChild` 不会再触发 `_Ready`（缓存重开后悬停/词条不失效的关键）。

## 6. EElement 精简：阴阳移除（原 2026-09-19 §4）

`ContentEnums.cs::EElement` 收敛为四色 `[Flags]`：`Red=1 / Blue=2 / Green=4 / Yellow=8`（`None=0`）。

- 移除旧设计的阴/阳二分；内容 JSON（`Config/mods/base-game/content/**`）与连携统计、`targetFilter.elementAny` 筛选同步四色。
- 该变更与连携系统（[战斗规格 §13](./2026-07-21-combat-system-design.md)）同批落地。

> 归属说明：本条是**内容侧**规则，因原规格整篇合并而保留在本文；元素四色本身归内容规格与 `ColorDefinitions`，不在本文范围。

## 7. Run 调试面板（RunDebugDlg + RunDebugService）（原 2026-09-19 §5）

- `RunDebugDlg`（`EUILayer.Debug` 顶层，`CacheTime = 0`）：Tab 分组——卡牌（取卡/入卡组/回收）、角色（入池/上阵/一键满编）、战斗（开战/胜/负/充能球授予与触发/战斗检查）、事件（触发）、通用（金币/环数/阶段）。潜能页已随潜能系统移除。
- **语义全部在 `RunDebugService`**（可单测、不依赖 Godot）；对话框只做取值 + 显示 + 收集参数。调试操作走正式管线（入池 / 上阵 / 开战 / 结算 / 事件触发 / 资源调整），不走旁路。
- 入口按钮在 `RunMainWin`：**仅 `OS.IsDebugBuild()` 显示**（release 隐藏，不留死按钮）。
- 语义测试见 `Tests/.../Run/RunDebugServiceTests.cs`（角色入池与重复保留、战斗检查输出、事件与资源操作）。

> 归属说明：`RunDebugDlg` 界面与 `RunDebugService` **归 Run 功能**（[Run 规格](./2026-06-22-run-mod-design.md)）；本条保留在本文是因为「调试面板明确豁免主题一致」是与主题规格成对的约束，`RunDebugDlg` 的取数也复用本文 §5 的按钮基类。

## 8. 本地化完整性守卫（同批修复）（原 2026-09-19 §6）

`Tests/kemo_card.Ui.Tests/Core/LocaleIntegrityTests.cs` 防回归（由 CSV 追加行未换行导致"前一行吞键"的事故催生）：

- 两份 CSV（`Resource/Locale/strings.csv` UI 键 + `Config/mods/base-game/content/translations/strings.csv` 内容键）结构校验：列数 ≥3、键非空唯一、zh/en 双语非空、文件以换行收尾。
- 引用完整性：场景 `text = "KEY"` 与代码 `Tr("KEY")` 的全大写键 → Resource CSV；`BuiltinKeywords` 词条标题/描述键 → Resource CSV；base-game 内容 JSON 的 `displayNameId/descId/artistNameId/textId/labelId` → mod CSV。
- `.translation` 二进制由 Godot 导入管线从 CSV 重新编译，不得手改。

> 2026-09-21 追加：本轮另补一条 `Pause_and_glossary_literal_keys_exist_in_resource_csv`（覆盖「先存进常量/局部变量再翻译」的键），并入本文 §11.2。

## 9. 明确后置项（原 2026-09-19 §7）

- 战斗界面的连携档位显示（连携重做后才有内容；`BuffContainer.Visible` 已预留展示集）。
- 主题热切换 / 玩家侧主题设置（当前为单主题资源写死；多主题时按 `KemoTheme.ResourcePath` 的同类资源切换即可）。
- 主题资源的 UID：当前以路径引用（`gui/theme/custom`），编辑器首次保存会自动补 `uid`，不需要手工写。

---

## 10. Toast 通用组件（原 2026-08-04 Toast 组件规格「概述」+§1–§8）

> 代码归属 `Src/mod/global/Ui/Toast/`；由 Global 功能承载（**不是** `UIRegistration` 界面，见 §2.3）。本节按现行实现描述——原规格的「`ToastService` 自建容器 + `Stack<ToastItem>` 池」已改为**存盘预制体 + `UiNodePool`**。

### 10.1 概述（原 概述）

全局轻量提示：纵向堆叠在屏幕上方约 25% 高度处，支持实例复用与「弹入 → 停留 → 上移淡出」动画。定位为通用基础设施（保存成功、设置已应用、战斗指令被拒等）。

### 10.2 目标与非目标（原 §1）

- 目标：公共入口 `ToastService.Show(textKey, args?)`；纵向堆叠；实例复用；文案走翻译键。
- 非目标：不承担输入 / 按钮交互（那是 Alert / 弹窗的职责）；不接入 UIManager 的 Open/Close 状态机（见 §10.5）。

### 10.3 架构（原 §2）

| 类型 | 职责 |
|---|---|
| `ToastService`（静态门面） | `Configure(noticeLayer, layerScene?)` 启动时把 `ToastLayer.tscn` 挂进 Notice 层（幂等）；`Show(textKey, params string?[]? args)` 翻译并转发 |
| `ToastLayer`（存盘预制体） | 持有堆叠容器 `ToastContainer`（`anchor_top = 0.25`）、条目场景与动画参数，用 `UiNodePool<ToastItem>` 复用条目 |
| `ToastItem`（存盘预制体） | 单条提示：`ShowText` 弹入、`PlayRecycle(stayMs, fadeMs, risePx, onRecycle)` 停留后并行上移 + 淡出、`StopAndReset` 复位 |

挂载层级：`EUILayer.Notice`（`MainRoot` 注册为 TopLayer，不受 `HideBelow` 影响）；启动接线见 `Src/MainRoot.cs`。

### 10.4 ToastItem（原 §3）

- 布局全部在 `ToastItem.tscn`（`Center/Panel/Margin/Label`，`Panel` 用 `ToastSurface` 主题变体），代码只写逻辑。
- 动画：弹入走 `UiJuice.PlaySheetEnter`（0.2s）；随后停留 `stayMs`，再并行淡出 `fadeMs` 与上移 `risePx`（默认值由 `ToastLayer` 导出：1000 / 2000 / 100）。
- 位移动画作用于内部视觉容器，避免与父级 `VBoxContainer` 排版互相覆盖。

### 10.5 与 UIManager 的关系（原 §4）

`UIVoRegistry` 与 `UILayer.AddUI` 都按 UIId 维护**单实例**，而 Toast 需要同屏多实例堆叠，因此不走 UIManager 状态机：`ToastService.Configure` 把 `ToastLayer` 预制体直接 `AddChild` 到 Notice 层，池化由 `ToastLayer` 自管，项目关闭时随场景树销毁。

### 10.6 对象池策略（原 §5）

`UiNodePool<ToastItem>`：回收节点保持挂树并置 `Visible = false`（不产生离树孤儿节点），`onReset` 调 `StopAndReset`；池空时按条目场景新建。`Show` 时把新条目 `MoveChild` 到容器末尾，保证最新提示排在最下方。

### 10.7 公共入口（原 §6）

```csharp
ToastService.Show("UI_RUN_SAVED");                       // 无参
ToastService.Show("UI_COMBAT_COMMAND_FAILED", reason);   // 格式化占位符 {0} {1}
```

`args` 传入时用 `string.Format` 格式化翻译串；无参时直接 `Localization.Tr`（避免含字面量 `{` 的翻译串被 Format 误解析）。仅 UI 主线程调用。

### 10.8 现行调用点（原 §7）

- `RunMainWin`：保存成功 `UI_RUN_SAVED`、快速读取失败 `UI_RUN_LOAD_FAILED`。
- `CombatWin`：出牌 / 指令被拒（`UI_COMBAT_ILLEGAL_TARGET`、`UI_COMBAT_COMMAND_FAILED` 等）。

### 10.9 （空号：原「待实现确认点」）

原「容器 25% 定位放在场景还是运行时」「池最大容量」两处待定项已随存盘预制体 + `UiNodePool` 落定：锚点在 `ToastLayer.tscn`，池不设容量上限。

---

## 11. 词典（Glossary）（原 2026-09-21 ESC 系统菜单 + 词典规格 §3–§5）

> ESC 系统菜单部分归 [Run 规格](./2026-06-22-run-mod-design.md)。
>
> 来源（原规格头部）：**日期** 2026-09-21；**状态** 已实装；**关系** 服从[总规格](./2026-05-11-kemo-card-design.md)与 [UI 与运行时规格](./2026-05-15-ui-manager-design.md)（§13 场景约定、§13.2 `node_paths`）；界面归属与订阅生命周期见 [ui-mod-binding 规格](./2026-05-15-ui-manager-design.md)（UI 与运行时规格 §14）；视觉沿用本文 §2.4 的像素街机主题。
> 本节只并入**词典**章节（原 §3 / §4 / §5）。原规格的 §1 目标、§2 ESC 系统菜单（`RunPauseDlg`）**不并入本文**，存目见 §14。

### 11.1 词典（`GlossaryDlg`，归属 Global 功能）（原 §3）

- **数据来源两处**：
  1. **机制词条**：`KeywordCatalog`（本轮新增 `Entries` 枚举，按**注册顺序**输出）。词条本身是既有设施（卡面 `[url=kw:*]` 提示复用同一份），词典只是把它们列出来。
  2. **内容侧玩法元素**：充能球类型（`GameDefinitionStore.OrbTypes`，按 id 字典序），正文优先读取非空 `OrbTypeDto.DescId`，缺省时按伤害类型/是否纯效果球取内置文案键。
- **分层**（沿用"语义层可单测、界面只渲染"的约定）：

| 层 | 职责 | 测试 |
| --- | --- | --- |
| `GlossaryBuilder`（`Src/mod/global/Glossary/`） | 把词条表 + 充能球拼成分组；只产出**翻译键 + 形式参数**，不产出成品文案 | `GlossaryBuilderTests`（6 例） |
| `GlossaryView`（`Src/mod/global/Ui/`） | 搜索过滤（标题或正文命中）、空分组不出标题、按 id 定位与回落选中 | `GlossaryViewTests`（6 例） |
| `GlossaryDlg` | 渲染成 `ItemList` + `RichTextLabel`，翻译与跳转 | Godot 探针（接线 + 文案） |

- **只带键不带文案**：一是切语言不必重建模型，二是模型可在无引擎环境下单测。键查不到时 `TranslationServer.Translate` 原样返回键，因此 `TitleKey` 允许直接塞内容 id（没有显示名的球）。
- **正文跳转**：正文里的 `[url=kw:<id>]` 与卡面描述同一格式（解析复用 `CardDescBuilder.TryParseKeywordMeta`），点击后跳词典内对应条目；目标被当前搜索挡住时先清空搜索再定位。
- **词条范围**（`Src/mod/global/Def/BuiltinKeywords.cs`，当前共 **43** 个词条）：涵盖核心战斗机制（`shared_hp`、`character_passive`、`seal`、`action_count`、`domain`、`crescendo`、`decrescendo`、`normal_attack`、`follow_up`、`c_skill`、`bomb`、`laser`、`chain_link`、`destruction`、`charge_peg`、`orb`、`orb_element`、`eternal`、`dot`、`burn`、`poison`、`virus`、`mark` 等）及 2026-12 新增的角色重做与撞钉词条（`non_special`、`void`、`ghost`、`peg_spawn`、`peg_growth`、`starburst`、`tide`、`leap`、`devour_life`、`glacial_dragon_might`、`crimson_pact`、`blessing`、`lightweight`、`elation`、`mirror`、`sacrifice` 等，以代码表为准）。
  - **2026-12-08 清理与补充**：移除了过期/未实装词条（`exhaust`、`retain`、`deal_damage`、`chain`、`slot_storm`、`high_cost`、`team_potential`）以及图鉴“名词”页与词典中的所有种族条目（`ETermCategory.Race` / `race_*`）；各“种族绑定机制”仅表示该种族的代表性玩法特色，并非种族独占，机制词条本身按通用规则面向全部角色与构筑。同时，名词图鉴不再抓取具体内容 Buff（如`秘焰灼蚀`、`猎踪标记`等特例），统一展示基础通用状态概念（`dot`、`burn`、`poison`、`virus`、`mark`），并补充了与渐强相对的 `decrescendo`（渐弱）。
- **入口**：Run 的 ESC 菜单；`GlobalModController.OpenGlossaryAsync()` 是唯一打开入口（主菜单后续要加入口时直接复用）。

### 11.2 文案与导入（原 §4）

- 新增键写在 `Resource/Locale/strings.csv`（33 行：`UI_PAUSE_*`、`UI_GLOSSARY_*`、`KW_*`）。
- **CSV 改动必须重新导入**才会进 `.translation`（`project.godot` 的 `locale/translations` 指向生成物）：
  `godot --headless --path . --import`。忘记这一步的表现是界面显示原始键名。
- 守卫：`LocaleIntegrityTests` 原有扫描覆盖 `Tr("KEY")` 与场景 `text = "KEY"`；本轮补一条
  `Pause_and_glossary_literal_keys_exist_in_resource_csv`，覆盖"先存进常量/局部变量再翻译"的键
  （`GlossaryBuilder` 的分组/正文键、`RunPauseDlg` 的禁用原因键），这类键原有扫描匹配不到。

### 11.3 已知边界（原 §5）

- ESC 在**任何** Run 界面之上都能开菜单（含图鉴/词典/详情弹窗之上），这是"随时"的字面语义；若要改成"先关最上层"，应走 `UIStack`/`BackAsync` 的导航栈语义，另案处理。
- 词典内容在**打开时**现算，运行中热更内容后重开即可看到新条目（无需重启）。
- 「退出到桌面」不做保存：它的语义就是退出，确认框负责告知代价；战斗外每次阶段推进已有自动保存兜底。

> 边界归属：本节前两条与词典/图鉴相关，保留在本文；第三条「退出到桌面」属 ESC 系统菜单（Run），存目见 §14。

---

## 12. 角色详细界面：专属卡牌区与身份行（原 2026-09-21 莱因哈特规格 §12.2 的 UI 部分）

> 来源（原规格）：`2026-09-21-reinhardt-and-normal-attack-extensions.md` §12.2「角色简介移除」。本节只并入其 **UI 部分**；`CharacterDto.descId` 删除属 **DTO/内容**事实，归内容规格，本文仅存目不展开（原句保留如下）。

`CharacterDto.descId` 删除（字段、内容、翻译行、图鉴文本检索、DTO 文档一并清理）。
**角色详细界面改为展示专属卡牌**：`CharacterDetailsDlg` 原简介区改列该角色 `cards` 中 `isExclusive: true` 的卡，
标题键 `UI_CHARACTER_CARDS_TITLE`（无专属卡时连标题一起收起）。

展示形态是**横向虚拟列表**（`VirtualList`，`IsVertical = false`、`ItemSize = 160`、`Spacing = 10`，
条目模板 `BaseCardItem.tscn`），条目尺寸由卡面预制体决定、列表不拉伸它。
单击卡面即打开既有的卡牌详情（`ECardClickAction.OpenDetails`），**不再把卡名与描述拼成文本**——
文字与卡面重复表达同一件事，且描述原文在卡牌详情里能读得更全。

### 12.1 实装值与代码依据

| 事实 | 值 | 依据（文件:行） |
|---|---|---|
| 列表方向 | `IsVertical = false`（横向滚动） | `Src/mod/global/Ui/CharacterDetailsDlg.tscn:178` |
| 步长 / 间距 | `ItemSize = 160.0`、`Spacing = 10.0` | 同上 `:176-177` |
| 条目模板 | `BaseCardItem.tscn`（`ItemTemplate = ExtResource("5_carditem")`，`ScrollArea = NodePath("Scroll")`） | 同上 `:174-175`、`:7` |
| 卡面尺寸固定 | 预制体 `offset_right = 160.0`、`offset_bottom = 208.0`（场景未声明 `custom_minimum_size`，最小尺寸由内容与布局约束保证） | `Src/mod/global/Ui/Comp/BaseCardItem.tscn:32-33` |
| **列表不拉伸条目** | 条目尺寸由预制体决定；`StretchItemAcrossAxis` 默认关闭，`PositionItem` **只设位置、不改尺寸** | `Src/mod/global/Ui/VirtualList.cs:27-36,49-56,523-566` |
| 数据来源 | 角色的 `Cards` 中 `store.TryGetCard(...) && card.IsExclusive` 才入列 | `Src/mod/global/Ui/CharacterDetailsDlg.cs:140-152` |
| 单击行为 | 渲染回调每次显式重置交互契约后设 `ClickAction = ECardClickAction.OpenDetails` + `EnableHoverTip = true` | `Src/mod/global/Ui/CharacterDetailsDlg.cs:155-169` |
| 打开卡牌详情 | `ECardClickAction.OpenDetails` → `BaseCardItem.TryOpenDetails()` → `UIManager.OpenAsync(UiId<CardDetailsDlgPayload>(GlobalUiIds.CardDetails), …)` | `Src/mod/global/Ui/Comp/BaseCardItem.cs:143-153,188-209` |
| 无专属卡时收起标题 | `_lblCardsCaption.Visible = _cardIds.Count > 0`（不显示空标题） | `Src/mod/global/Ui/CharacterDetailsDlg.cs:104-108` |
| 标题键 | 场景 `text = "UI_CHARACTER_CARDS_TITLE"` | `Src/mod/global/Ui/CharacterDetailsDlg.tscn:160` |

> 对象池提醒：列表条目是**复用**的（`VirtualList` 对象池），因此交互契约（`Clicked` / `LongPressed` / `EnableLongPress` / `ClickAction` / `EnableHoverTip`）必须**每次渲染显式重置**，不能让上一张牌留下的闭包或开关生效（`CharacterDetailsDlg.cs:155-169`）。

### 12.3 身份行：元素 / 定位 / 种族（2026-09-23 新增）

> 段号提醒：本节号是本文新分配的；本章标题里的「原规格 §12.2」指的是**被并入的原规格段号**（角色简介移除），不是本节。

角色详情的名称下方固定一行身份信息（`LblMeta`，Caption 14），文案形如
「元素：蓝 · 定位：战士 · 种族：动物、龙族」——**三项全取自角色定义、不依赖 Run**，
因此从图鉴点开的角色（尚未进 Run 角色池）与队伍编辑预览显示同一套值。

| 事实 | 值 | 依据（文件:行） |
|---|---|---|
| 唯一拼接口径 | `CharacterIdentityLabels`（`Element` / `Race` / `Role` / `MetaLine`），角色详情、队伍编辑信息行、角色悬停摘要三处共用 | `Src/mod/global/Ui/CharacterIdentityLabels.cs:17-108` |
| 字段标签键 | `UI_CHARACTER_META_ELEMENT` / `UI_CHARACTER_META_ROLE` / `UI_CHARACTER_META_RACE` | `Resource/Locale/strings.csv:101-103` |
| 整行模板键 | `UI_CHARACTER_META_FIELD` = `{0}：{1}`（zh）/ `{0}: {1}`（en）；**必须带两个占位符** | `Resource/Locale/strings.csv:100`；守卫 `Tests/kemo_card.Ui.Tests/Core/LocaleIntegrityTests.cs` |
| 显示名来源 | 元素 / 定位 / 种族一律走 `CodexFilterDefinitions` 的 `UI_ELEMENT_*` / `UI_ROLE_*` / `UI_RACE_*`（与图鉴筛选同一套键），缺键才回落枚举原名 | `Src/mod/global/Def/CodexFilterDefinitions.cs:30-113` |
| 多标志 | 元素与种族是 Flags，按**枚举声明顺序**以 `、` 连接（与内容 JSON 的书写顺序无关） | `CharacterIdentityLabels.cs:29-62` |
| 空值口径 | 无元素/无种族 → 整段省略；`ERole.None` 在 `MetaLine` 里同样省略，但 `Role()` 本身返回「无」——队伍编辑的信息行是「值 / 值 / 值」，仍要显示「无」与 `-` | `CharacterIdentityLabels.cs:71-97`；`Src/mod/run/Ui/RunTeamEditDlg.cs:400-421` |
| 绑定点 | `BindCharacter` 在名字之后调 `BindMeta`（`_lblMeta.Text = MetaLine(...)`） | `Src/mod/global/Ui/CharacterDetailsDlg.cs:100,122-130` |
| 场景节点 | `BaseDlgComp/LblMeta`，右侧栏 y 92..114（名字 60..104 之下、动画选择行 118..154 之上） | `Src/mod/global/Ui/CharacterDetailsDlg.tscn:102-123` |
| 右侧栏分隔点 | 专属卡牌区下沿 / 被动区上沿用 `anchor = 0.69`：身份行占去 10px，从被动区挪回，卡牌列表净高维持 226（卡面 208 + 横向滚动条） | `CharacterDetailsDlg.tscn:171-209` |

> 场景断链守卫（2026-09-23 新增）：`node_paths` 里登记了属性名却没有 `NodePath` 赋值行、或路径指向不存在的节点，
> Godot 都**不报错**（该字段静默为 `null`，界面上什么都不显示；`--headless` 加载场景同样静默通过）。
> `Tests/kemo_card.Ui.Tests/Ui/UiSceneNodePathTests.cs:35` 因此在纯文本层面扫全仓 `.tscn` 兜住这两类断链——
> 手改场景后请跑 `dotnet test`，不要只依赖「能打开编辑器」。

### 12.4 卡组属性加成（卡牌详情，2026-09-25 新增）

卡牌详情右栏底部展示**这张卡为卡组/角色面板贡献的属性**（内容规格 §15.3 的卡组属性预算口径：
卡组属性 = 各卡 `stats.attributes` 逐项求和），文案形如「生命上限 +30 · 攻击 +1」。
无属性贡献的卡整块隐藏（标题 + 数值一起），不留空标题。

| 事实 | 值 | 依据（文件:行） |
|---|---|---|
| 唯一拼接口径 | `AttributeLabels`（`Name` / `Order` / `FormatContributions` / `Separator`），卡牌详情与队伍编辑属性行共用 | `Src/mod/global/Ui/AttributeLabels.cs` |
| 属性名 | 内容侧键 `attr.<snake_case>.name`，缺键回落原始 id | 同上（与 Run 规格 §12.3 队伍编辑属性行同口径） |
| 展示顺序 | `PreferredOrder`：最大生命 → 攻击 → 防御 → 回复量 → …，未知属性按 id 序排最后（与战斗面板「攻击 / 防御 / 回复量」阅读顺序一致） | 同上 |
| 数值口径 | 带符号（正数补 `+`，如 `+20` / `-1`；`0.##`、不变文化）；连接符 ` · ` | 同上 |
| 数据口径 | `AttributeContributionMapper.MapCardStats(card.Stats)`，与 `CharacterInstance.ComputeAttributeMap` 同源（内容规格 §15.3） | `Src/domain/gas/AttributeContributionMapper.cs` |
| 绑定点 | `CardDetailsDlg.BindDeckAttributes`（`OnOpen` / `UpdateView` 经 `BindCard` 调用） | `Src/mod/global/Ui/CardDetailsDlg.cs` |
| 场景节点 | `BaseDlgComp/LblAttrsCaption`（y −108..−86）+ `BaseDlgComp/LblAttrs`（y −82..−40），描述区下沿相应收至 −116 | `Src/mod/global/Ui/CardDetailsDlg.tscn` |
| 标题键 | `UI_CARD_DETAILS_DECK_ATTRS` = 「卡组属性加成」/「Deck Attribute Bonus」 | `Resource/Locale/strings.csv` |
| 单测 | 取键/回落、展示顺序、带符号文案与空值 | `Tests/kemo_card.Ui.Tests/Codex/AttributeLabelsTests.cs` |

> 新增/修改 `Resource/Locale/strings.csv` 后必须让 Godot 重新导入，否则运行时读到的还是旧的
> `strings.zh_CN.translation` / `strings.en.translation`（界面上直接显示原始键名）；本地验证用
> `Godot --headless --import`，两个 `.translation` 文件随仓库提交。

### 12.5 角色被动展示（2026-12-11 现行）

角色被动（`CharacterDto.passives`）在三处展示，**只显示 buff 的 `descId` 描述**（被动没有名字）；`requiredStars > 0` 时在描述前加星级门槛前缀。
是否显示**解锁状态**取决于有没有 Run 实例：图鉴 / 角色详情没有实例，队伍编辑 / 只读卡组界面有。

| 场景 | 现行口径 | 依据 |
|---|---|---|
| 门槛前缀 | `UI_CHARACTER_PASSIVE_STAR_PREFIX` = `[{0}星]` / `[{0}-Star]`，仅 `requiredStars > 0` 时加 | `Resource/Locale/strings.csv` |
| 角色详情 | 标题 `UI_CHARACTER_PASSIVES_TITLE` + 逐条「门槛前缀 + 描述」；**不显示解锁状态**（无实例）；无被动时整块隐藏 | `Src/mod/global/Ui/CharacterDetailsDlg.cs:172-203` |
| 卡组 / 队伍编辑 | `RunTeamEditService.GetPassiveViews(instanceId)` → `TeamPassiveView(DescId, RequiredStars, Unlocked)`；`FormatPassiveText` 拼「门槛前缀 + 描述」，未解锁整行灰字并追加 `UI_CHARACTER_PASSIVE_LOCKED_SUFFIX`（`（未解锁）`） | `Src/mod/run/team/RunTeamEditService.cs:241-272`、`RunCharacterDeckDlg.cs`、`RunTeamEditDlg.cs` |
| 解锁判定 | `CharacterInstance.IsPassiveUnlocked`：`Stars >= passive.RequiredStars`；开战挂载（`RunController.BuildPassiveBuffs`）**只挂已解锁被动** | `Src/mod/combat/CharacterInstance.cs:70`、`Src/mod/run/RunController.cs:543` |
| 仅描述键列表 | `RunTeamEditService.GetPassives` 只返回 `descId` 列表，界面未使用（保留为服务接口） | 同上 `:228-239` |

> 原「潜能 N + 解锁状态（`PassiveTextBuilder`）」随整数潜能移除而废止：`PassiveTextBuilder` 已删除，门槛改由**局内星级**承担（总规格 §4.5.2）。

### 12.6 角色主动技展示（2026-09-26 新增）

角色主动技（`CharacterDto.activeSkillChain`，战斗规格 §5.1）在三处展示，**文案口径唯一**：
角色详情的主动技 RichText（`CharacterDetailsDlg.RTSkills`）、只读卡组界面左栏的「主动技」区
（见 Run 规格 §12.4）、角色悬停摘要（`CharacterSummaryBuilder`）。每条格式为
`[font_size=16]名称[/font_size]`（技能 N）换行后接描述（名称 / 描述取技能的 `displayNameId` / `descId`；技能名只用字号强调、不加粗）。

| 事实 | 值 | 依据（文件:行） |
|---|---|---|
| 唯一拼接口径 | `ActiveSkillTextBuilder.Entry` / `Entries` / `Block` 与 `TitleKey` | `Src/mod/global/Ui/ActiveSkillTextBuilder.cs` |
| 门槛 | `UI_CHARACTER_ACTIVE_SKILL_THRESHOLD` = `（技能 {0}）`（zh）/ ` (Skill {0})`（en）；**各档门槛 = `cooldown` 累计值**（第 k 档 = ΣC0..Ck，与 `Cap = sum(cooldown)` 同口径） | `Resource/Locale/strings.csv` |
| 区标题 | `UI_CHARACTER_ACTIVE_SKILL_TITLE` = 「主动技」；角色详情内联在正文首行，只读卡组界面用 Caption 标题 | 同上 |
| 角色详情绑定 | `BindActiveSkills`：`Block(...)`（含标题）；无主动技时整块隐藏 | `Src/mod/global/Ui/CharacterDetailsDlg.cs` |
| 只读卡组界面绑定 | `RefreshActiveSkill`：左栏 `ActiveSkillBox`（SunkenContainer，内部滚动，在 `PassiveBox` 之上），条目之间空行分隔；无主动技时整块隐藏 | `Src/mod/run/Ui/RunCharacterDeckDlg.cs`、`.tscn` |
| 悬停摘要 | `CharacterSummaryBuilder.BuildSkillText` 先列主动技（`StripRichText` 去 BBCode），再保留扁平 `skillRefs` 的旧行为 | `Src/mod/global/Ui/CharacterSummaryBuilder.cs` |
| 单测 | 名称/门槛/描述、逐档累计、解析不到的档位、空链、整块标题 | `Tests/kemo_card.Ui.Tests/Codex/ActiveSkillTextBuilderTests.cs`、`CharacterSummaryBuilderTests.cs` |

---

## 13. （空号：段号索引）

原「原段号 → 本文段号」索引表已删除：被并入章节的标题一律带「（原 §N）」注记，按旧段号引用时扫描标题即可定位。

---

## 14. 未并入本文的内容（存目）

以下内容**故意未并入**本文，避免在 Global 规格里出现第二份权威（替代去向已在表中给出）：

| 未并入内容 | 出处 | 理由 / 去向 |
|---|---|---|
| `RunPauseDlg`（ESC 系统菜单）的全部规则：输入捕获、开/关判据、注册项、按钮表、战斗阶段禁用、跨功能调用 | `2026-09-21-pause-menu-and-glossary-design.md` §1–§2 | 归 **Run 功能**（ESC 系统菜单），由 [Run 规格](./2026-06-22-run-mod-design.md) 处理。本文只保留它的**调用点**（`RunPauseDlg.cs:39-41,83` 调 `GlobalModController.OpenSettingAsync / OpenCodexAsync / OpenGlossaryAsync / OpenAlertAsync`） |
| 「退出到桌面」不做保存的语义 | `2026-09-21-pause-menu-and-glossary-design.md` §5 第三条 | 同上，属 ESC 系统菜单 |
| `2026-09-21-reinhardt-and-normal-attack-extensions.md` §1–§11、§12.1、§13 | 同源规格 | 属内容/战斗/潜能侧（种族收敛、普攻扩展、稀有度档名、莱因哈特/巴赫套件等），不在 Global 范围 |
| `CharacterDto.descId` 的 DTO 删除细节 | 同上 §12.2 | DTO 事实归内容规格；本文 §12 仅存原句与界面侧影响 |
| Toast 与 Alert 的颜色值再描述 | 各源规格 | 不重复：配色以主题资源 `kemo_theme.tres` 与 §2.4 为唯一值源 |

