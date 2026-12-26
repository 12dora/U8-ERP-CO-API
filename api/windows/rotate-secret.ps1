#Requires -Version 5.1
# 更换桥与 API 服务之间的共享密钥：停服务、换密钥、启动、健康检查；任何一步失败都放回原来的密钥。
# 两者在同一台计算机上时一次换好。分开安装时先在桥那台用 -Target Bridge，再把新的 secret.hex 用安全的方式带到
# API 那台，用 -Target Api -SecretFile 换上。其他直接调用桥的客户端也要换成新密钥。
[CmdletBinding()]
param(
    [ValidateSet("Both", "Bridge", "Api")][string]$Target = "Both",
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    # API 服务的运行目录和服务名。
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    # 只用于 -Target Api：新密钥所在文件；- 为标准输入的第一行。
    [string]$SecretFile = "",
    [string]$U8Home = "C:\U8SOFT",
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII），供安装程序和管理工具读取。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$ProgressPreference = "SilentlyContinue"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
Set-Location -LiteralPath $here
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "ApiCommon.ps1")

function Get-NewSecret {
    if ($Target -ne "Api") {
        if ($SecretFile -ne "") { Stop-Script "invalid" "-SecretFile 只用于 -Target Api" }
        return (New-SecretHex)
    }
    if ($SecretFile -eq "") { Stop-Script "invalid" "-Target Api 要给 -SecretFile" }
    return (Read-SecretInput $SecretFile)
}

function Set-NewSecret([string]$Secret) {
    if ($Target -ne "Api") {
        $path = Join-Path $script:BridgeRoot "secret.hex"
        Write-SecretFile $script:BridgeRoot $path $Secret
        Set-AdminOwner $path
    }
    if ($Target -ne "Bridge") {
        $path = Get-RuntimePath "config\bridge-secret.hex"
        Write-SecretFile $script:RuntimeRoot $path $Secret
        Set-AdminOwner $path
    }
}

function Update-Secret {
    Assert-ServiceName $BridgeServiceName
    $pair = New-ServicePair ($Target -ne "Api") ($Target -ne "Bridge") $BridgeServiceName $ServiceName
    $secret = Get-NewSecret
    $saved = @()
    if ($pair.Bridge) { $saved += @(Save-FileState $script:BridgeRoot @("secret.hex")) }
    if ($pair.Api) { $saved += @(Save-FileState $script:RuntimeRoot @("config\bridge-secret.hex")) }
    try {
        Stop-ServicePair $pair
        Set-NewSecret $secret
        Start-ServicePair $pair
    } catch {
        $problem = $_
        Undo-PairChange $pair { Restore-FileState $saved }
        throw $problem
    }
    $script:Result["changed"] = @(@("bridge", "api") | Where-Object { ($_ -eq "bridge" -and $pair.Bridge) -or ($_ -eq "api" -and $pair.Api) })
    Write-Host "已更换共享密钥"
    if ($Target -eq "Bridge") { Write-Warn ("API 服务和其他直接调用桥的客户端要换成新密钥：" + (Join-Path $script:BridgeRoot "secret.hex")) }
}

Initialize-ScriptResult "rotate-secret" $ServiceName
try {
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-rotate-" { Update-Secret } $Json
exit $script:ExitCode
