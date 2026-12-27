#Requires -Version 7.0
param([Parameter(Mandatory)][string] $GodotPath)
$ErrorActionPreference = 'Stop'
$engine = (Resolve-Path -LiteralPath $GodotPath).Path
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../Src/frame')).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$name = 'FrameSmoke-' + [Guid]::NewGuid().ToString('N')
$work = (New-Item -ItemType Directory -Path (Join-Path $temp $name)).FullName
try {
    # 迁移到不同的相对路径。故意不复制宿主代码、缓存、编译产物和可选适配器。
    foreach ($file in Get-ChildItem -LiteralPath $root -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
        if ($relative -match '(^|/)(bin|obj|Generators|LubanRuntime)/|^build/(Scripting|Luban)/|^scripting/') { continue }
        $dest = Join-Path $work "framework/$relative"
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest)) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $dest
    }
    [IO.Directory]::CreateDirectory((Join-Path $work 'views')) | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot Smoke.cs) -Destination $work
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot Sample.cs) -Destination (Join-Path $work views)
    @'
<Project Sdk="Godot.NET.Sdk/4.7.2">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>
  <Import Project="framework/Frame.Godot.props" />
</Project>
'@ | Set-Content -LiteralPath (Join-Path $work FrameSmoke.csproj)
    @'
config_version=5
[application]
config/name="FrameSmoke"
run/main_scene="res://Smoke.tscn"
[dotnet]
project/assembly_name="FrameSmoke"
'@ | Set-Content -LiteralPath (Join-Path $work project.godot)
    foreach ($script in 'Smoke','views/Sample') {
        @"
[gd_scene load_steps=2 format=3]
[ext_resource type="Script" path="res://$script.cs" id="1"]
[node name="View" type="Control"]
script = ExtResource("1")
"@ | Set-Content -LiteralPath (Join-Path $work "$script.tscn")
    }
    dotnet build (Join-Path $work FrameSmoke.csproj) -v q -p:NuGetAudit=false -warnaserror
    if ($LASTEXITCODE) { throw 'Isolated build failed' }
    $PSNativeCommandUseErrorActionPreference = $false
    $previousErrorAction = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $log = & $engine --headless --path $work --log-file (Join-Path $work smoke.log) --quit-after 300 2>&1
    }
    finally {
        $ErrorActionPreference = $previousErrorAction
    }
    if ($LASTEXITCODE -or !(($log -join "`n").Contains('FRAME_SMOKE_PASS'))) {
        $log | Write-Output
        throw 'Isolated UI lifecycle failed'
    }
    Write-Output 'FRAME_SMOKE_PASS'
}
finally {
    $created = Get-Item -LiteralPath $work
    if ($created.FullName -ne (Join-Path $temp $name) -or $created.LinkType -or $created.Name -ne $name) {
        throw 'Unexpected temporary directory'
    }
    Remove-Item -LiteralPath $created.FullName -Recurse -Force
}