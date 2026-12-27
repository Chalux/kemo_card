# Luban 配置表

内容配置的唯一源文件在本目录：

- `Defines/schema.xml`：表结构（bean / table 定义），由程序维护。
- `Data/*.xlsx`：策划表格，一行一个定义（`id` 为主键）；结构化字段（列表/嵌套对象）在单元格里用 JSON 文本填写（表头带 `#format=json`），`paramsJson` / `unlock` / `attributes` / `baseAttributes` / `routes` 列保存原始 JSON 文本。
- `tools/convert_legacy_json_to_tables.py`：从旧的逐文件 JSON 配置迁移到 xlsx 的一次性脚本（留档）。
- `luban.conf`：两个导出目标：`dev`（`KemoCard.Config.Json` + JSON 数据）与 `release`（`KemoCard.Config.Bin` + 二进制数据）。

## 工作流

1. 修改 `Data/*.xlsx`（或 `Defines/schema.xml`）。
2. 运行生成脚本（需要 `Tools/luban` 与 .NET 10 SDK）：

```powershell
pwsh Config/Luban/gen.ps1              # 同时生成 dev JSON 与 release 二进制
pwsh Config/Luban/gen.ps1 -Format dev  # 仅开发用 JSON 表
pwsh Config/Luban/gen.ps1 -Format release # 仅打包用二进制表
```

脚本会把表数据输出到 `Config/mods/base-game/content/tables/json` 与 `tables/bin`，并把生成的 C# 读取代码写入 `Src/domain/content/LubanGenerated/Json` 与 `Bin`（两套代码都要保留，运行时按构建类型选择）。

## 运行时读取格式

`MainRoot` 根据 `OS.IsDebugBuild()` 注入 `ContentDataFormat`：

- 开发/调试构建：读取 `content/tables/json/*.json`，方便直接查看和调试。
- 导出/打包构建（Release）：读取 `content/tables/bin/*.bytes` 二进制表。

需要重新生成时请确保两种格式都已导出。注意仓库根 `.gitignore` 忽略了 `**/bin/`，因此 `Config/mods/base-game/content/tables/bin/*.bytes` 与 `Src/domain/content/LubanGenerated/Bin/*.cs` 为本地导出/构建产物（不入库，打包或本地验证前按需重新运行生成脚本）；仅提交 JSON 表与 `LubanGenerated/Json/*.cs`。
