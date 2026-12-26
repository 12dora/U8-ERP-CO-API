#Requires -Version 5.1
# 改事件推送服务的推送地址、签名密钥、账套和操作员、状态地址的端口，然后重启它。没给的参数表示不改；
# config.json 里的其他设置原样保留。任何一步失败都放回原来的设置。
[CmdletBinding()]
param(
    # 运行目录和服务名，与安装时相同。
    [string]$Root = "",
    [string]$ServiceName = "u8co-events",
    # 接收事件的地址。地址带令牌时写进设置文件的 push_url，不要放在命令行。
    [string]$PushUrl = "",
    # JSON 设置文件：push_url、push_secret、accounts；从标准输入读时写 -SettingsFile:-。accounts 里已有的账套更新，没有的增加。
    [string]$SettingsFile = "",
    # 生成新的签名密钥。
    [switch]$NewPushSecret,
    # 停止推送的账套（逗号分隔）。
    [string[]]$RemoveAccounts = @(),
    # 状态地址的端口。
    [ValidateRange(0, 65535)][int]$HealthPort = 0,
    # 本机桥的运行目录，只用来取得 U8 安装目录。
    [string]$BridgeRoot = "",
    [string]$U8Home = "C:\U8SOFT",
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII），供安装程序和管理工具读取。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$ProgressPreference = "SilentlyContinue"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "EventsCommon.ps1")
. (Join-Path $here "EventsSettings.ps1")
$script:NewSecret = ""
$script:Applied = $false

function Set-PushChanges($Config, $Given, $Files) {
    $key = $Given.PushSecret
    if ($NewPushSecret) {
        if ($key -ne "") { Stop-Script "invalid" "-NewPushSecret 不能与设置文件的 push_secret 同时指定" }
        $key = New-PushSecret
        $script:NewSecret = $key
    }
    if ($Given.PushUrl -eq "" -and $key -eq "") { return }
    if ([string]$Config.publisher.kind -cne "http") { Stop-Script "invalid" "config.json 的 publisher.kind 不是 http，无可修改的推送地址和签名密钥" }
    if ($Given.PushUrl -ne "") {
        Set-EventsPushUrl $Config $Given.PushUrl
        "push_url"
    }
    if ($key -ne "") {
        Set-EventsPushSecret $Config $key $Files
        "push_secret"
    }
}

# 改 $Config 和 $Files，返回改了哪几项。
function Set-GivenChanges($Config, $Files) {
    $given = Read-EventsSettings $SettingsFile $PushUrl
    $removed = Split-List $RemoveAccounts
    Assert-AccountCodes $removed "-RemoveAccounts"
    foreach ($row in $given.Accounts) { if ($removed -ccontains $row.acc) { Stop-Script "invalid" ("账套 " + $row.acc + " 同时出现在设置文件和 -RemoveAccounts 中") } }
    Set-PushChanges $Config $given $Files
    Set-EventsAccounts $Config $given.Accounts $Files
    if ($removed.Count -gt 0) { Remove-EventsAccounts $Config $removed $Files }
    if ($given.Accounts.Count + $removed.Count -gt 0) { "accounts" }
    if ($HealthPort -gt 0) {
        Set-EventsPort $Config $HealthPort
        "health"
    }
}

function Set-Events($Files, [bool]$Running) {
    $saved = @(Save-FileState $script:EventsRoot @($Files.Keys))
    try {
        [void](Stop-EventsService $ServiceName)
        Write-EventsFiles $Files
        Assert-StoppedEventsConfig $ServiceName "配置检查"
        if ($Running) { Start-EventsService $ServiceName }
    } catch {
        $problem = $_
        Invoke-RecoveryStep "放回设置" { Restore-FileState $saved }
        Invoke-RecoveryStep "停止服务" { [void](Stop-EventsService $ServiceName) }
        Invoke-RecoveryStep "启动事件推送服务" { if ($Running) { Start-EventsService $ServiceName } }
        throw $problem
    }
}

function Update-Events {
    Assert-EventsPart $ServiceName
    $config = Read-EventsConfig
    $files = [ordered]@{}
    $changed = [string[]]@(Set-GivenChanges $config $files)
    if ($changed.Count -eq 0) { Stop-Script "invalid" "无待修改内容" }
    $files["config\config.json"] = ConvertTo-EventsText $config
    $running = (Get-Service -Name $ServiceName).Status -eq "Running"
    Set-Events $files $running
    $script:Applied = $true
    $script:Result["changed"] = $changed
    $script:Result["accounts"] = [string[]]@(Get-EventsAccountCodes $config)
    $script:Result["restarted"] = $running
    $script:Result["health_url"] = Get-EventsHealthUrl $config
    Write-Host "事件推送服务的设置已更新"
    if (-not $running) { Write-Warn "事件推送服务未运行，未启动" }
}

# 日志关闭之后执行：生成的签名密钥不进日志。
function Write-NewSecret {
    if ($script:NewSecret -eq "" -or -not $script:Applied) { return }
    $script:Result["push_secret"] = $script:NewSecret
    if ($Json) { return }
    Write-Host "新的签名密钥，接收方须更新为该密钥："
    Write-Host ("  " + $script:NewSecret)
}

Initialize-ScriptResult "set-events" $ServiceName
try {
    if ($SettingsFile -ne "" -and $SettingsFile -ne "-") { $SettingsFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SettingsFile) }
    Initialize-EventsHome $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-events-set-" { Update-Events } $Json { Write-NewSecret }
exit $script:ExitCode
