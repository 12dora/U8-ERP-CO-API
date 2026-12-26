#Requires -Version 7.4
#Requires -PSEdition Core
# 发布物里的 PowerShell 脚本要能在 Windows Server 2012 R2 起的 Windows PowerShell 5.1 和 PowerShell 7 上运行：
# 用 PSScriptAnalyzer 的兼容性规则检查语法、命令和类型，并要求 UTF-8 BOM。
# 开发和测试通道专用的脚本（co/e2e、co/probe、scripts）要求 PowerShell 7.4，不在检查范围。
# 不带参数时检查仓库里已跟踪的脚本；-Path 只检查给出的文件。
param([string[]]$Path = @())
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../.."))
$AnalyzerVersion = "1.24.0"
$AnalyzerSha256 = "e86c97d44bb1bc8a1de35e753b85ea1d938f6f9f881639a181507e079bca4556"
$DevOnly = @("co/e2e/", "co/probe/", "scripts/")
# 目标系统按模块自带档案的文件名挑选（内部版本号 + PowerShell 版本）：2012 R2、2016、2019 和 PowerShell 7。
# 模块不带 2012 R2 上 5.1 的档案，用它的 4.0 档案作下限，另放行 5.x 起才有的命令。
$ProfilePatterns = @("*.9600.0_4.0_*", "*.14393.0_5.1.*", "win-8_*.17763.0_5.1.*", "win-8_*.17763.0_7.0.0_*")
$SinceFive = @("Compress-Archive", "Expand-Archive")

function Import-Analyzer {
    $dir = Join-Path ([System.IO.Path]::GetTempPath()) ("pssa-" + $AnalyzerVersion)
    $package = $dir + ".zip"
    if (-not (Test-Path -LiteralPath $package)) {
        $url = "https://www.powershellgallery.com/api/v2/package/PSScriptAnalyzer/" + $AnalyzerVersion
        Invoke-WebRequest -Uri $url -OutFile $package
    }
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $AnalyzerSha256) {
        Remove-Item -LiteralPath $package -Force
        throw "PSScriptAnalyzer 安装包的 sha256 与固定值不一致"
    }
    Expand-Archive -LiteralPath $package -DestinationPath $dir -Force
    Import-Module (Join-Path $dir "PSScriptAnalyzer.psd1") -Force
    return $dir
}

# 每个模式必须正好对上一个档案，避免升级模块后悄悄少查一个系统。
function Get-ProfileName([string]$ModuleDir) {
    $dir = Join-Path $ModuleDir "compatibility_profiles"
    foreach ($pattern in $ProfilePatterns) {
        $found = @(Get-ChildItem -LiteralPath $dir -File -Filter ($pattern + ".json"))
        if ($found.Count -ne 1) {
            throw ("兼容性档案 " + $pattern + " 应正好一个，实际 " + $found.Count)
        }
        $found[0].BaseName
    }
}

function Get-ShippedScript {
    $tracked = & git -C $RepoRoot ls-files "*.ps1"
    if ($LASTEXITCODE -ne 0) {
        throw "git ls-files 失败"
    }
    foreach ($name in $tracked) {
        if (@($DevOnly | Where-Object { $name.StartsWith($_) }).Count -eq 0) {
            Join-Path $RepoRoot $name
        }
    }
}

function Test-Utf8Bom([string]$File) {
    $bytes = [System.IO.File]::ReadAllBytes($File)
    return $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
}

function Get-Finding([string]$File, [string[]]$Profiles) {
    $settings = @{
        IncludeRules = @("PSUseCompatibleSyntax", "PSUseCompatibleCommands", "PSUseCompatibleTypes")
        Rules        = @{
            PSUseCompatibleSyntax   = @{ Enable = $true; TargetVersions = @("5.1", "7.0") }
            PSUseCompatibleCommands = @{ Enable = $true; TargetProfiles = $Profiles; IgnoreCommands = $SinceFive }
            PSUseCompatibleTypes    = @{ Enable = $true; TargetProfiles = $Profiles }
        }
    }
    if (-not (Test-Utf8Bom $File)) {
        "${File}:1 缺少 UTF-8 BOM"
    }
    foreach ($item in @(Invoke-ScriptAnalyzer -Path $File -Settings $settings)) {
        "${File}:$($item.Line) $($item.RuleName) $($item.Message)"
    }
}

$profiles = @(Get-ProfileName (Import-Analyzer))
$files = if ($Path.Count -gt 0) { $Path } else { @(Get-ShippedScript) }
$found = @(foreach ($file in $files) { Get-Finding ((Resolve-Path -LiteralPath $file).Path) $profiles })
$found | ForEach-Object { Write-Host $_ }
if ($found.Count -gt 0) {
    Write-Host ("ps-compat FAIL " + $found.Count)
    exit 1
}
Write-Host ("ps-compat OK " + @($files).Count)
