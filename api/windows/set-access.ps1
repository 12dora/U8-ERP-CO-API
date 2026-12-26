#Requires -Version 5.1
# 一次改好允许的账套、允许访问的计算机和监听范围：桥的 config.json、API 的 api.env、两条防火墙规则，再重启两个服务。
# 任何一步失败都全部放回原样。没给的参数表示不改。只装了桥或只装了 API 时只改装了的那个。
[CmdletBinding()]
param(
    # 允许的账套（3 位数字，逗号分隔），整体替换原名单。none 表示清空。
    [string[]]$Accounts = @(),
    # 其中只读的账套，整体替换原名单。none 表示清空。
    [string[]]$ReadOnlyAccounts = @(),
    # 由只读改为可写的账套必须在这里逐个写明。
    [string[]]$MakeWritable = @(),
    # 可以直接调用桥的计算机 IP。本机的 API 服务需要 127.0.0.1。
    [string[]]$BridgeClients = @(),
    # 写入前检查操作员的 U8 功能权限：off 不检查，log 只记入审计日志，enforce 缺权限时拒绝。
    [ValidateSet("", "off", "log", "enforce")][string]$WritePermission = "",
    # API 的监听范围：Local 只供本机，Network 供其他计算机（要先配置 HTTPS 证书）。
    [ValidateSet("", "Local", "Network")][string]$ListenScope = "",
    # 可以调用 API 的计算机 IP（防火墙规则）。none 表示清空。
    [string[]]$ApiClients = @(),
    # 桥和 API 服务的运行目录，缺省 %ProgramData%\U8Co 下的 u8co、api。写 none 表示本机没有装这一侧。
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    # API 服务的运行目录和服务名。
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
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
$script:Bound = @($PSBoundParameters.Keys)

function Test-Given([string]$Name) {
    return ($script:Bound -contains $Name)
}

# 名单参数；none 是空名单。
function Get-GivenList([string[]]$Items) {
    $list = Split-List $Items
    if ($list.Count -eq 1 -and $list[0] -eq "none") { return , @() }
    return , $list
}

function Get-BridgeChanges {
    $changes = [ordered]@{}
    if (Test-Given "Accounts") { $changes["accounts"] = @(Get-GivenList $Accounts | ForEach-Object { $_ }) }
    if (Test-Given "ReadOnlyAccounts") { $changes["read_only_accounts"] = @(Get-GivenList $ReadOnlyAccounts | ForEach-Object { $_ }) }
    if (Test-Given "BridgeClients") { $changes["clients"] = @(Get-GivenList $BridgeClients | ForEach-Object { $_ }) }
    if ($WritePermission -ne "") { $changes["write_permission"] = $WritePermission.ToLowerInvariant() }
    if ($changes.Count -gt 0 -and (Test-Given "MakeWritable")) { $changes["make_writable"] = @(Get-GivenList $MakeWritable | ForEach-Object { $_ }) }
    return $changes
}

# 桥的名单由桥自己的命令校验和写入，这里不重复规则。
function Set-BridgeAccess($Changes) {
    $exe = Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot "bin\u8co-bridge.exe")
    $run = Invoke-Captured $exe @("--set-access", "--root", $script:BridgeRoot, "--json") (ConvertTo-AsciiJson $Changes)
    if ($run.Out.Length -eq 0) { throw ("改桥的配置失败：" + $run.Err) }
    $answer = ConvertFrom-LastLine $run.Out
    if (-not $answer.ok) { Stop-Script "invalid" ("桥的配置：" + $answer.message) }
    foreach ($text in @($answer.warnings | Where-Object { $_ })) { Write-Warn $text }
    Set-AdminOwner (Join-Path $script:BridgeRoot "config.json")
    $script:Result["bridge"] = $answer
}

function Get-ApiChanges($Settings) {
    $changes = [ordered]@{}
    $allowed = Split-List @([string]$Settings.U8CO_ACCOUNTS)
    $oldReadOnly = Split-List @([string]$Settings.U8CO_READONLY_ACCOUNTS)
    $readOnly = $oldReadOnly
    if (Test-Given "Accounts") {
        $allowed = Get-GivenList $Accounts
        $changes["U8CO_ACCOUNTS"] = $allowed -join ","
    }
    if (Test-Given "ReadOnlyAccounts") { $readOnly = Get-GivenList $ReadOnlyAccounts }
    # 只读名单必须是允许名单的一部分，去掉的账套同时从只读名单去掉。
    elseif (Test-Given "Accounts") { $readOnly = @($oldReadOnly | Where-Object { $allowed -contains $_ }) }
    if ((Test-Given "ReadOnlyAccounts") -or (Test-Given "Accounts")) { $changes["U8CO_READONLY_ACCOUNTS"] = $readOnly -join "," }
    Assert-ApiAccounts $allowed $readOnly $oldReadOnly
    $listen = Get-ListenChange $Settings
    if ($listen -ne "") { $changes["U8CO_API_HOST"] = $listen }
    return $changes
}

# 要写的监听地址；空串为不改。已经监听某个网络地址时 Network 不改它。
function Get-ListenChange($Settings) {
    if ($ListenScope -eq "") { return "" }
    if ($ListenScope -eq "Local") { return "127.0.0.1" }
    if (-not (Test-ApiTls $Settings)) { Stop-Script "invalid" "供其他计算机调用要先配置 HTTPS 证书（install-api.ps1 的 -TlsPfx 或 -TlsCertFile）" }
    if (Test-LoopbackListen $Settings) { return "0.0.0.0" }
    return ""
}

function Assert-ApiAccounts([string[]]$Allowed, [string[]]$ReadOnly, [string[]]$OldReadOnly) {
    Assert-AccountCodes $Allowed "-Accounts"
    Assert-AccountCodes $ReadOnly "-ReadOnlyAccounts"
    $confirmed = Get-GivenList $MakeWritable
    foreach ($item in $ReadOnly) { if ($Allowed -notcontains $item) { Stop-Script "invalid" ("只读账套 " + $item + " 不在允许的账套里") } }
    foreach ($item in $OldReadOnly) {
        if ($Allowed -contains $item -and $ReadOnly -notcontains $item -and $confirmed -notcontains $item) {
            Stop-Script "invalid" ("账套 " + $item + " 将由只读改为可写，要在 -MakeWritable 里写明")
        }
    }
}

function Sync-Rules($Pair, [bool]$Given, [string[]]$Clients) {
    if ($Pair.Bridge) {
        $cfg = Read-BridgeConfig $script:BridgeRoot
        Sync-Firewall $BridgeServiceName (Get-PortFromPrefix (Get-ListenPrefix $cfg)) (Get-ClientList $cfg) $true
    }
    if ($Pair.Api) { Sync-ApiFirewall $ServiceName (Get-ApiSettings) $Given $Clients $true }
}

function Write-AccessResult($Pair, $BridgeChanges, $ApiChanges) {
    $changed = @()
    if ($BridgeChanges.Count -gt 0) { $changed += "bridge" }
    if ($ApiChanges.Count -gt 0) { $changed += "api" }
    if (Test-Given "ApiClients") { $changed += "api_clients" }
    $script:Result["changed"] = $changed
    if ($Pair.Api) {
        $settings = Get-ApiSettings
        $script:Result["api"] = [ordered]@{
            accounts           = @(Split-List @([string]$settings.U8CO_ACCOUNTS) | ForEach-Object { $_ })
            read_only_accounts = @(Split-List @([string]$settings.U8CO_READONLY_ACCOUNTS) | ForEach-Object { $_ })
            listen             = [string]$settings.U8CO_API_HOST
            clients            = @(Get-RuleSources $ServiceName | ForEach-Object { $_ })
        }
    }
    Write-Host "访问范围已更新，服务已重启"
}

function Assert-AccessParams($Pair, [string[]]$Clients) {
    Assert-ClientIps $Clients "-ApiClients"
    if (-not $Pair.Api -and ($ListenScope -ne "" -or (Test-Given "ApiClients"))) { Stop-Script "invalid" "本机没有安装 API 服务" }
    if (-not $Pair.Bridge -and ((Test-Given "BridgeClients") -or $WritePermission -ne "")) { Stop-Script "invalid" "本机没有安装桥" }
}

# 参数在停服务之前全部核对；桥自己的校验在 Set-BridgeAccess 里，API 的新设置连同保留的分流路由和只读例外
# 由宿主程序在写之前核对，不通过时放回原样。
function Update-Access {
    Assert-ServiceName $BridgeServiceName
    $script:Result["bridge"] = $null
    $script:Result["api"] = $null
    $pair = New-ServicePair ($script:BridgeRoot -ne "") (Test-ApiInstalled) $BridgeServiceName $ServiceName
    $clients = Get-GivenList $ApiClients
    Assert-AccessParams $pair $clients
    Assert-PairRules $pair
    $bridgeChanges = [ordered]@{}
    $apiChanges = [ordered]@{}
    if ($pair.Bridge) { $bridgeChanges = Get-BridgeChanges }
    if ($pair.Api) { $apiChanges = Get-ApiChanges (Get-ApiSettings) }
    if (($bridgeChanges.Count + $apiChanges.Count) -eq 0 -and -not (Test-Given "ApiClients")) { Stop-Script "invalid" "没有要改的内容" }
    Set-Access $pair $bridgeChanges $apiChanges $clients
    Write-AccessResult $pair $bridgeChanges $apiChanges
}

function Set-Access($Pair, $BridgeChanges, $ApiChanges, [string[]]$Clients) {
    $saved = @()
    if ($Pair.Bridge) { $saved += @(Save-FileState $script:BridgeRoot @("config.json")) }
    $oldClients = @()
    if ($Pair.Api) {
        $saved += @(Save-FileState $script:RuntimeRoot @("config\api.env"))
        $oldClients = Get-RuleSources $ServiceName
    }
    try {
        Stop-ServicePair $pair
        if ($bridgeChanges.Count -gt 0) { Set-BridgeAccess $bridgeChanges }
        if ($apiChanges.Count -gt 0) { Set-ApiSettings $apiChanges }
        Sync-Rules $pair (Test-Given "ApiClients") $clients
        Start-ServicePair $pair
    } catch {
        $problem = $_
        Undo-PairChange $pair { Restore-FileState $saved } { Sync-Rules $pair $true $oldClients }
        throw $problem
    }
}

Initialize-ScriptResult "set-access" $ServiceName
try {
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-access-" { Update-Access } $Json
exit $script:ExitCode
