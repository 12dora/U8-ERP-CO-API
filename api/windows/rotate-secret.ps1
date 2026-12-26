#Requires -Version 5.1
# 更换桥与 API 服务、事件推送服务之间的共享密钥：停服务、换密钥、启动、健康检查；任何一步失败都放回原来的密钥。
# 都在同一台计算机上时一次换好。分开安装时先在桥那台用 -Target Bridge，再把新的 secret.hex 用安全的方式带到
# 另一台，用 -Target Api -SecretFile 换上（只装了事件推送服务时用 -Target Events）。
# 本机的事件推送服务用的是同一个密钥时总是一起换。其他直接调用桥的客户端也要换成新密钥。
[CmdletBinding()]
param(
    [ValidateSet("Both", "Bridge", "Api", "Events")][string]$Target = "Both",
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    # API 服务的运行目录和服务名。
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    # 事件推送服务的运行目录和服务名。省略目录时，桥和 API 都在缺省目录才用缺省的 %ProgramData%\U8Co\events；none 表示没有装。
    [string]$EventsRoot = "",
    [string]$EventsServiceName = "u8co-events",
    # 只用于 -Target Api、Events：新密钥所在文件；从标准输入读第一行时写 -SecretFile:-。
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
. (Join-Path $here "EventsCommon.ps1")

function Get-NewSecret([bool]$Bridge) {
    if ($Bridge) {
        if ($SecretFile -ne "") { Stop-Script "invalid" "-SecretFile 仅适用于 -Target Api、Events" }
        return (New-SecretHex)
    }
    if ($SecretFile -eq "") { Stop-Script "invalid" ("-Target " + $Target + " 须指定 -SecretFile") }
    return (Read-SecretInput $SecretFile)
}

function Read-SecretText([string]$Path) {
    if (-not [System.IO.File]::Exists($Path)) { return "" }
    return [System.IO.File]::ReadAllText($Path).Trim()
}

# 各侧存密钥的文件，只换运行目录里的；本机没有的一侧为空串。
function Get-SecretPaths {
    $paths = [pscustomobject]@{ Bridge = ""; Api = ""; Events = "" }
    if ($script:BridgeRoot -ne "") { $paths.Bridge = Join-Path $script:BridgeRoot "secret.hex" }
    if (@("Both", "Api") -contains $Target -and (Test-ApiInstalled) -and (Assert-ApiService $ServiceName)) {
        Assert-ApiTree $ServiceName
        $paths.Api = Assert-UnderRuntime (Get-ApiSecretPath (Get-ApiSettings))
    }
    if (Test-EventsService $EventsServiceName) { $paths.Events = Get-EventsSecretPath }
    return $paths
}

# 事件推送服务要不要一起换：它现在的密钥与要换的那一侧相同才换。
function Test-EventsIncluded([bool]$Bridge, $Paths) {
    if ($Target -eq "Events") { return $true }
    if (-not (Test-EventsService $EventsServiceName)) { return $false }
    $path = $Paths.Api
    if ($Bridge) { $path = $Paths.Bridge }
    if ((Read-SecretText $Paths.Events) -ceq (Read-SecretText $path)) { return $true }
    Write-Warn "事件推送服务使用另一组共享密钥，未更换"
    return $false
}

# 要换的各侧：运行目录、密钥文件和读它的服务账户（桥以 SYSTEM 运行，不用另给）。
function Get-SecretFiles($Pair, $Paths) {
    if ($Pair.Bridge) { [pscustomobject]@{ Root = $script:BridgeRoot; Path = $Paths.Bridge; Reader = "" } }
    if ($Pair.Api) { [pscustomobject]@{ Root = $script:RuntimeRoot; Path = $Paths.Api; Reader = (Get-ServiceSid $ServiceName) } }
    if ($Pair.Events) { [pscustomobject]@{ Root = $script:EventsRoot; Path = $Paths.Events; Reader = (Get-ServiceSid $EventsServiceName) } }
}

function Set-NewSecret($Files, [string]$Secret) {
    foreach ($file in $Files) {
        Set-SecretAccess $file.Path $file.Reader
        Write-SecretFile $file.Root $file.Path $Secret
        Set-AdminOwner $file.Path
    }
}

function Update-Secret {
    Assert-ServiceName $BridgeServiceName
    Assert-ServiceName $EventsServiceName
    $bridge = @("Both", "Bridge") -contains $Target
    if ($bridge -and $script:BridgeRoot -eq "") { Stop-Script "invalid" "本机未找到桥，请核对 -BridgeRoot" }
    $paths = Get-SecretPaths
    $events = Test-EventsIncluded $bridge $paths
    # 没有装 API 服务而有事件推送服务时，Both 只换桥和事件推送服务。
    $api = $Target -eq "Api" -or ($Target -eq "Both" -and -not ($events -and -not (Test-ApiInstalled)))
    $pair = New-ServicePair $bridge $api $BridgeServiceName $ServiceName $events $EventsServiceName
    $secret = Get-NewSecret $bridge
    $files = @(Get-SecretFiles $pair $paths)
    $saved = @($files | ForEach-Object { Save-FileState $_.Root @(Get-RelativeName $_.Root $_.Path) })
    try {
        Stop-ServicePair $pair
        Set-NewSecret $files $secret
        Start-ServicePair $pair
    } catch {
        $problem = $_
        Undo-PairChange $pair { Restore-FileState $saved }
        throw $problem
    }
    $script:Result["changed"] = @(@("Bridge", "Api", "Events") | Where-Object { $pair.$_ } | ForEach-Object { $_.ToLowerInvariant() })
    Write-Host "已更换共享密钥"
    if ($Target -eq "Bridge") { Write-Warn ("API 服务及其他直接调用桥的客户端须更新为新密钥：" + (Join-Path $script:BridgeRoot "secret.hex")) }
}

Initialize-ScriptResult "rotate-secret" $ServiceName
try {
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
    Initialize-EventsRoot $EventsRoot
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-rotate-" { Update-Secret } $Json
exit $script:ExitCode
