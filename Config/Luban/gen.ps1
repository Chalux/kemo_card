# 生成 Luban 表数据与 C# 读取代码
# 用法:
#   pwsh Config/Luban/gen.ps1             # 同时生成 dev(JSON) 与 release(Binary)
#   pwsh Config/Luban/gen.ps1 -Format dev # 只生成开发用 JSON 表与 cs-dotnet-json 代码
#   pwsh Config/Luban/gen.ps1 -Format release # 只生成打包用二进制表与 cs-bin 代码
param(
    [ValidateSet("all", "dev", "release")]
    [string]$Format = "all"
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..\..")).Path
$conf = Join-Path $scriptDir "luban.conf"
$lubanProject = Join-Path $repoRoot "Tools\luban\src\Luban\Luban.csproj"
$lubanDll = Join-Path $repoRoot "Tools\luban\src\Luban\bin\Release\net10.0\Luban.dll"

if (-not (Test-Path $lubanDll)) {
    if (-not (Test-Path $lubanProject)) {
        throw "找不到 Luban 工具：请把 luban 仓库放到 Tools/luban（需要 .NET 10 SDK）。"
    }
    dotnet build $lubanProject -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

function Invoke-Luban {
    param(
        [string]$Target,
        [string]$CodeTarget,
        [string]$DataTarget,
        [string]$CodeDir,
        [string]$DataDir
    )

    New-Item -ItemType Directory -Force -Path $CodeDir, $DataDir | Out-Null
    dotnet $lubanDll --conf $conf -t $Target -c $CodeTarget -d $DataTarget `
        --strict --errorFormat json `
        -x "outputCodeDir=$CodeDir" -x "outputDataDir=$DataDir"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$jsonCodeDir = Join-Path $repoRoot "Src\domain\content\LubanGenerated\Json"
$binCodeDir = Join-Path $repoRoot "Src\domain\content\LubanGenerated\Bin"
$jsonDataDir = Join-Path $repoRoot "Config\mods\base-game\content\tables\json"
$binDataDir = Join-Path $repoRoot "Config\mods\base-game\content\tables\bin"

if ($Format -in @("all", "dev")) {
    Invoke-Luban -Target "dev" -CodeTarget "cs-dotnet-json" -DataTarget "json" `
        -CodeDir $jsonCodeDir -DataDir $jsonDataDir
}

if ($Format -in @("all", "release")) {
    Invoke-Luban -Target "release" -CodeTarget "cs-bin" -DataTarget "bin" `
        -CodeDir $binCodeDir -DataDir $binDataDir
}
