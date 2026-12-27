#!/usr/bin/env bash
# 生成 Luban 表数据与 C# 读取代码（与 gen.ps1 等价）。
# 用法: bash Config/Luban/gen.sh [all|dev|release]
set -euo pipefail

FORMAT="${1:-all}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
CONF="$SCRIPT_DIR/luban.conf"
LUBAN_PROJECT="$REPO_ROOT/Tools/luban/src/Luban/Luban.csproj"
LUBAN_DLL="$REPO_ROOT/Tools/luban/src/Luban/bin/Release/net10.0/Luban.dll"

if [[ ! -f "$LUBAN_DLL" ]]; then
    if [[ ! -f "$LUBAN_PROJECT" ]]; then
        echo "找不到 Luban 工具：请把 luban 仓库放到 Tools/luban（需要 .NET 10 SDK）。" >&2
        exit 1
    fi
    dotnet build "$LUBAN_PROJECT" -c Release --nologo -v q
fi

run_luban() {
    local target="$1" code_target="$2" data_target="$3" code_dir="$4" data_dir="$5"
    mkdir -p "$code_dir" "$data_dir"
    dotnet "$LUBAN_DLL" --conf "$CONF" -t "$target" -c "$code_target" -d "$data_target" \
        --strict --errorFormat json \
        -x "outputCodeDir=$code_dir" -x "outputDataDir=$data_dir"
}

JSON_CODE_DIR="$REPO_ROOT/Src/domain/content/LubanGenerated/Json"
BIN_CODE_DIR="$REPO_ROOT/Src/domain/content/LubanGenerated/Bin"
JSON_DATA_DIR="$REPO_ROOT/Config/mods/base-game/content/tables/json"
BIN_DATA_DIR="$REPO_ROOT/Config/mods/base-game/content/tables/bin"

if [[ "$FORMAT" == "all" || "$FORMAT" == "dev" ]]; then
    run_luban dev cs-dotnet-json json "$JSON_CODE_DIR" "$JSON_DATA_DIR"
fi

if [[ "$FORMAT" == "all" || "$FORMAT" == "release" ]]; then
    run_luban release cs-bin bin "$BIN_CODE_DIR" "$BIN_DATA_DIR"
fi
