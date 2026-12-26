#Requires -Version 5.1
# 卸载服务之后删除运行目录里的设置或日志。只删本项目自己的文件名，其他文件原样留下。
# 由卸载程序调用；服务还在时拒绝执行。
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet("Bridge", "Api", "Events")][string]$Kind,
    # 运行目录，与安装时相同。
    [Parameter(Mandatory = $true)][string]$Root,
    [Parameter(Mandatory = $true)][string]$ServiceName,
    # 设置、调用方密钥、连接密钥、证书和运行状态（含事件推送的进度）。
    [switch]$Config,
    # 日志、操作审计和统计。
    [switch]$Logs,
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$ProgressPreference = "SilentlyContinue"
$here = $PSScriptRoot
Set-Location -LiteralPath $here
$common = Join-Path (Split-Path -Parent $here) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")

$ConfigNames = @{
    Bridge = @("config.json", "secret.hex", "sql.json", "account-ops.hex", "write-quota.json",
        "sql.json.lock", "account-names.json", "account-names.json.lock", "write-policy.json", "write-policy.json.prev", "write-policy.json.lock", "idem", "account-jobs", "compat", "bin", "backup")
    Api    = @("config", "keys", "backup")
    # data 里是推送进度，不是日志：随设置一起删。
    Events = @("config", "data", "backup")
}
$LogNames = @{
    Bridge = @("logs", "unhandled.log", "startup-error.txt")
    Api    = @("logs", "data")
    Events = @("logs")
}

# 有本机桥的设置时按其中的 U8 目录做路径检查，没有时用缺省目录。
function Get-ConfiguredU8Home {
    $path = Join-Path $Root "config.json"
    if ($Kind -ne "Bridge" -or -not [System.IO.File]::Exists($path)) { return "C:\U8SOFT" }
    try { $value = [string](Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json).u8Home } catch { $value = "" }
    if ([string]::IsNullOrWhiteSpace($value)) { return "C:\U8SOFT" }
    return $value
}

function Assert-ServiceGone {
    if ($null -eq (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)) { return }
    Stop-Script "invalid" ("服务 " + $ServiceName + " 仍然存在，未删除任何文件")
}

function Assert-NoLinks([string]$Dir) {
    foreach ($entry in [System.IO.Directory]::GetFileSystemEntries($Dir)) {
        Assert-NoReparse $entry
        if ([System.IO.Directory]::Exists($entry)) { Assert-NoLinks $entry }
    }
}

function Remove-Entry([string]$Name) {
    $path = Get-RuntimePath $Name
    if ([System.IO.Directory]::Exists($path)) {
        Assert-NoReparse $path
        Assert-NoLinks $path
        [System.IO.Directory]::Delete($path, $true)
    } elseif ([System.IO.File]::Exists($path)) {
        [System.IO.File]::Delete($path)
    } else {
        return
    }
    $script:Removed.Add($Name)
    Write-Host ("已删除 " + $Name)
}

# 写这两个文件的中途进程被终止时留下的临时文件（sql.json 的含密码），名字与桥的 AdminFile 一致。
function Get-WriteLeftover([string]$Dir) {
    foreach ($base in "sql.json", "account-names.json") {
        foreach ($file in [System.IO.Directory]::GetFiles($Dir, "$base.*.tmp")) {
            $name = [System.IO.Path]::GetFileName($file)
            if ($name -match ('^' + [regex]::Escape($base) + '\.[0-9a-f]{32}\.tmp$')) { $name }
        }
    }
}

function Remove-Data {
    Assert-ServiceGone
    $names = @()
    if ($Config) { $names += $ConfigNames[$Kind] }
    if ($Logs) { $names += $LogNames[$Kind] }
    $script:Removed = New-Object System.Collections.Generic.List[string]
    if ([System.IO.Directory]::Exists($script:RuntimeRoot)) {
        Assert-SafeAncestors $script:RuntimeRoot
        Assert-NoReparse $script:RuntimeRoot
        foreach ($name in $names) { Remove-Entry $name }
        if ($Config -and $Kind -eq "Bridge") {
            foreach ($name in @(Get-WriteLeftover $script:RuntimeRoot)) { Remove-Entry $name }
        }
        $left = @([System.IO.Directory]::GetFileSystemEntries($script:RuntimeRoot))
        if ($left.Count -eq 0) { [System.IO.Directory]::Delete($script:RuntimeRoot) }
        else { Write-Host ("保留 " + $left.Count + " 项：" + $script:RuntimeRoot) }
    }
    $script:Result["removed"] = @($script:Removed.ToArray())
}

Initialize-ScriptResult "remove-data" $ServiceName
try {
    Initialize-Staging $here $Root (Get-ConfiguredU8Home)
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-remove-data-" { Remove-Data } $Json
exit $script:ExitCode
