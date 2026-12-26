#Requires -Version 5.1
# 编译 U8 接口管理工具，输出 out\u8co-manager.exe。只用 Windows 自带的 .NET Framework 4（MSBuild、csc、WPF），不下载任何东西。
# Windows PowerShell 5.1 与 PowerShell 7 都能运行；不需要管理员，不需要安装 U8。
# -Version：写进程序的版本号。不给时读仓库根目录的 VERSION，没有该文件时为 0.0.0。
# -OutDir：输出目录，缺省为本目录的 out。中间文件放在本目录的 obj。
param([string]$Version = "", [string]$OutDir = "")
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot

function Get-ToolVersion {
    if ($Version -ne "") { return $Version }
    $file = Join-Path $here "..\..\VERSION"
    if (Test-Path -LiteralPath $file) { return ([IO.File]::ReadAllText($file)).Trim() }
    return "0.0.0"
}

function Write-VersionSource([string]$Value) {
    if ($Value -notmatch '^\d+\.\d+\.\d+$') { throw "版本号应为 x.y.z：$Value" }
    $dir = Join-Path $here "obj\gen"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $text = @(
        'using System.Reflection;'
        '[assembly: AssemblyTitle("U8 接口管理工具")]'
        '[assembly: AssemblyProduct("U8 接口管理工具")]'
        "[assembly: AssemblyVersion(`"$Value.0`")]"
        "[assembly: AssemblyFileVersion(`"$Value.0`")]"
        "[assembly: AssemblyInformationalVersion(`"$Value`")]"
    )
    [IO.File]::WriteAllLines((Join-Path $dir "AssemblyVersion.g.cs"), [string[]]$text, (New-Object Text.UTF8Encoding($true)))
}

$msbuild = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\MSBuild.exe"
if (-not (Test-Path -LiteralPath $msbuild)) { throw "找不到 MSBuild：$msbuild" }
Write-VersionSource (Get-ToolVersion)
if ($OutDir -eq "") { $OutDir = Join-Path $here "out" }
$OutDir = [IO.Path]::GetFullPath($OutDir).TrimEnd("\")
# 路径可能有空格：末尾的反斜杠会吃掉引号，写成两个。
& $msbuild (Join-Path $here "u8co-manager.csproj") "/property:OutputPath=$OutDir\\" /nologo /verbosity:minimal /target:Rebuild | Out-Host
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }
$exe = Join-Path $OutDir "u8co-manager.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "没有生成 $exe" }
Write-Host "已生成 $exe"
