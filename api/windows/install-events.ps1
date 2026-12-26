#Requires -Version 5.1
# 安装或更新事件推送服务（Windows 服务方式，HTTP 推送）。以管理员身份运行，与 API 服务用同一个离线包（build-payload.ps1）。
# 桥可以在本机，也可以在另一台计算机（给 -BridgeUrl 和 -BridgeSecretFile）。不需要装 API 服务。
# 设置写在 <Root>\config\config.json，只在文件不存在时写；要改用 set-events.ps1，或编辑它再重启服务。
[CmdletBinding()]
param(
    # 运行目录：程序、设置、密钥、状态库、日志。缺省 %ProgramData%\U8Co\events。
    [string]$Root = "",
    # 服务名。登录账户为 NT SERVICE\<服务名>。
    [string]$ServiceName = "u8co-events",
    # 状态地址的端口，只监听 127.0.0.1。
    [ValidateRange(1, 65535)][int]$HealthPort = 8090,
    # 离线包目录，缺省为脚本目录下的 out\payload。
    [string]$Payload = "",
    # 本机桥的运行目录和服务名。有桥时桥地址、共享密钥都从这里取。
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    # 桥在另一台计算机时给出，形如 http://192.0.2.10:18089/u8co。
    [string]$BridgeUrl = "",
    # 桥的共享密钥所在文件；从标准输入读第一行时写 -BridgeSecretFile:-。
    [string]$BridgeSecretFile = "",
    # 接收事件的地址。地址带令牌时写进设置文件的 push_url，不要放在命令行。
    [string]$PushUrl = "",
    # JSON 设置文件：push_url、push_secret、accounts（账套、操作员、口令）；从标准输入读时写 -SettingsFile:-。
    [string]$SettingsFile = "",
    # 确认把本机加进桥的允许名单（桥会重启）。已经允许时不起作用。
    [switch]$AllowLocalClient,
    # U8 安装目录：脚本拒绝写这里以及它所在的非系统盘。有本机桥时以桥的 config.json 为准。
    [string]$U8Home = "C:\U8SOFT",
    # 只核对参数和本机环境，不改任何东西。
    [switch]$ValidateOnly,
    # 只和 -ValidateOnly 一起用：本机的桥随后才安装，现在不读它的地址和密钥。
    [switch]$BridgeLater,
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
$script:Bound = @($PSBoundParameters.Keys)
# 只在写新 config.json 时用到的参数。
$SettingParams = @("HealthPort", "BridgeUrl", "BridgeSecretFile", "PushUrl", "SettingsFile")
$script:NewSecret = ""
$script:Installed = $false

function Assert-EventsParams {
    if ($BridgeLater -and -not $ValidateOnly) { Stop-Script "invalid" "-BridgeLater 仅可与 -ValidateOnly 同时使用" }
    if ($BridgeSecretFile -eq "-" -and $SettingsFile -eq "-") { Stop-Script "invalid" "标准输入仅可用于一项：-BridgeSecretFile 或 -SettingsFile" }
    Assert-WindowsVersion $script:EventsLabel
    Assert-ServiceName $BridgeServiceName
}

function Assert-EventsPayload([string]$Source) {
    $names = @(Read-PayloadSums $Source | ForEach-Object { $_.Name })
    if ($names -cnotcontains $script:EventsExeName) { Stop-Script "invalid" ("离线包中缺少 " + $script:EventsExeName) }
}

# ---- 本机的桥 ----

function Get-OwnBridgeUrl {
    if ($script:BridgeRoot -eq "") { return "" }
    return (Get-LocalBridgeUrl (Get-ListenPrefix (Read-BridgeConfig $script:BridgeRoot))).TrimEnd("/")
}

# 桥看到的本机地址：监听地址写的是某个 IP 时为它，否则为 127.0.0.1。
function Get-OwnClient([string]$Url) {
    $name = ([uri]$Url).Host.Trim("[", "]")
    $ip = $null
    if ([System.Net.IPAddress]::TryParse($name, [ref]$ip)) { return $ip.ToString() }
    return "127.0.0.1"
}

# remote：桥不在本机；allowed、missing：桥的名单里有没有本机。
function Get-LocalClientState([string]$Url) {
    if ($Url -eq "" -or $Url -ne (Get-OwnBridgeUrl)) { return "remote" }
    if ((Get-ClientList (Read-BridgeConfig $script:BridgeRoot)) -contains (Get-OwnClient $Url)) { return "allowed" }
    return "missing"
}

# 名单由 set-access.ps1 写入并重启桥，失败时由它放回。
function Add-LocalClient([string]$Url) {
    $clients = (@(Get-ClientList (Read-BridgeConfig $script:BridgeRoot) | ForEach-Object { $_ }) + (Get-OwnClient $Url)) -join ","
    $shell = "powershell.exe"
    if ($PSVersionTable.PSVersion.Major -ge 6) { $shell = "pwsh.exe" }
    $arguments = @("-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $here "set-access.ps1"),
        "-BridgeRoot", $script:BridgeRoot, "-BridgeServiceName", $BridgeServiceName, "-Root", $script:NotInstalled, "-BridgeClients", $clients, "-Json")
    $run = Invoke-Captured (Join-Path $PSHOME $shell) $arguments
    if ($run.Out.Length -eq 0) { throw ("改桥的允许名单失败：" + $run.Err) }
    $answer = ConvertFrom-LastLine $run.Out
    if (-not $answer.ok) { throw ("改桥的允许名单失败：" + $answer.error.message) }
    Write-Host "已将本机加入桥的允许名单"
}

# 需要加名单而没有确认时，首次安装在改动之前拒绝，更新时只警告。
function Assert-LocalClient([string]$State, [bool]$First) {
    if ($State -ne "missing") { return }
    if ($AllowLocalClient) {
        if (-not (Assert-ServiceExe $BridgeServiceName (Join-Path $script:BridgeRoot "bin\u8co-bridge.exe") "桥")) { Stop-Script "invalid" ("桥的服务不存在：" + $BridgeServiceName) }
        return
    }
    if ($First -and -not $ValidateOnly) { Stop-Script "confirm_local_client" "桥未允许本机调用，未作修改；确认后请加 -AllowLocalClient" }
    Write-Warn "桥未允许本机调用，事件推送服务无法读取数据"
}

# ---- 设置 ----

function Get-NewBridgeUrl {
    $url = $BridgeUrl.TrimEnd("/")
    if ($url -eq "") { $url = Get-OwnBridgeUrl }
    if ($url -eq "") { Stop-Script "invalid" "本机未找到桥。桥位于其他计算机时请指定 -BridgeUrl 和 -BridgeSecretFile；桥位于本机其他目录时请指定 -BridgeRoot" }
    if (-not (Test-BridgeUrl $url)) { Stop-Script "invalid" "-BridgeUrl 应形如 http://192.0.2.10:18089/u8co，端口在 1 到 65535 之间" }
    return $url
}

# 首次安装要写的文件：相对路径 = 内容。
function Get-NewFiles([string]$Url, [string]$Secret) {
    $given = Read-EventsSettings $SettingsFile $PushUrl
    if ($given.PushUrl -eq "") { Stop-Script "invalid" "须指定推送地址：-PushUrl 或设置文件的 push_url" }
    if ($given.Accounts.Count -eq 0) { Stop-Script "invalid" "设置文件中须包含至少一个账套及其操作员" }
    $files = [ordered]@{ "config\bridge-secret.hex" = ($Secret + "`r`n") }
    $config = New-EventsConfig $Url $HealthPort
    Set-EventsPushUrl $config $given.PushUrl
    $key = $given.PushSecret
    if ($key -eq "") {
        $key = New-PushSecret
        $script:NewSecret = $key
    }
    Set-EventsPushSecret $config $key $files
    Set-EventsAccounts $config $given.Accounts $files
    Write-AccountWarnings $Url (Get-EventsAccountCodes $config)
    $files["config\config.json"] = ConvertTo-EventsText $config
    return $files
}

function Write-AccountWarnings([string]$Url, [string[]]$Codes) {
    if ((Get-LocalClientState $Url) -eq "remote") { return }
    $allowed = @((Read-BridgeConfig $script:BridgeRoot).allowedAccounts)
    foreach ($code in $Codes) { if ($allowed -notcontains $code) { Write-Warn ("桥未允许账套 " + $code + "，请使用 set-access.ps1 -Accounts 添加") } }
}

function Write-KeptSettings {
    Write-Host "config.json 已存在，未覆盖"
    foreach ($key in $SettingParams) {
        if ($script:Bound -contains $key) { Write-Warn ("config.json 已存在，参数 -" + $key + " 未写入") }
    }
}

# 更新时沿用的设置要能让服务启动，在停服务之前就核对。程序不完整时，补好之后再检查。
function Assert-KeptSettings {
    foreach ($name in @(("app\" + $script:EventsExeName), "app\runtime\python.exe")) { if (-not [System.IO.File]::Exists((Get-EventsPath $name))) { return } }
    if (-not [System.IO.Directory]::Exists((Get-EventsPath "logs"))) { return }
    Assert-EventsConfig $ServiceName "现有配置检查"
}

# ---- 安装 ----

function Set-Layout([string]$Sid) {
    Lock-RootDir @($Sid)
    Set-DirAccess (Get-EventsPath "config") $Sid "R"
    Set-DirAccess (Get-EventsPath "data") $Sid "M"
    Set-DirAccess (Get-EventsPath "logs") $Sid "M"
}

function Update-Events([string]$Source, $Files, [bool]$Own) {
    $sid = Get-ServiceSid $ServiceName
    Set-Layout $sid
    Expand-App $Source $sid
    if ($Files.Count -eq 0) { Write-KeptSettings }
    Write-EventsFiles $Files
    Switch-App $Own
    Assert-StoppedEventsConfig $ServiceName "配置检查"
    $config = Read-EventsConfig
    $text = @{ Display = "U8 CO Events (" + $ServiceName + ")"; Description = "U8 CO 事件推送服务：读取单据变化，推送到指定地址。"; Recovery = $script:EventsRecovery }
    # 再核对一次：前面各步之间服务可能被别人登记或改过。
    Register-HostService $ServiceName $script:EventsExeName $text (Assert-EventsService $ServiceName)
    Start-EventsService $ServiceName
    # 放在最后：前面失败时不用再改一次桥。
    if ($AllowLocalClient -and $script:Result["local_client"] -eq "missing") {
        Add-LocalClient ([string]$config.bridge.base_url)
        $script:Result["local_client"] = "added"
    }
}

# 装到一半失败：设置和程序放回原样；原来有服务的恢复运行状态，原来没有的撤掉刚登记的服务。
# 状态库不动：旧程序能读新程序升级过的库（events/u8co_events/state.py 的 _migrate）。
function Restore-Events([bool]$Own) {
    Invoke-RecoveryStep "放回设置" { Restore-FileState $script:SavedFiles }
    Invoke-RecoveryStep "停止服务" { [void](Stop-ServiceIfRunning $ServiceName $script:StopSeconds) }
    if (-not $Own) { Invoke-RecoveryStep "撤掉服务" { if (Assert-EventsService $ServiceName) { Remove-ServiceEntry $ServiceName $script:StopSeconds } } }
    # 同一步：原来的程序没有放回时不启动，否则运行的是没装成的新程序。
    Invoke-RecoveryStep "恢复并启动原程序" {
        Restore-AppDir $ServiceName $script:StopSeconds
        if ($script:WasRunning) { Start-ServiceAndWait $ServiceName 30 }
    }
}

# 首次安装返回要写的文件；沿用现有设置时返回空表。两种情况都先核对完再改。
function Get-InstallFiles([bool]$First) {
    if ($First) {
        $url = Get-NewBridgeUrl
        $secret = Read-BridgeSecret $true $BridgeSecretFile $BridgeUrl
        $files = Get-NewFiles $url $secret
    } else {
        $config = Read-EventsConfig
        # 没写时服务用缺省目录的状态库，那是另一套安装的。
        if (-not $config.state_path -and $script:EventsRoot -ne (Get-DefaultEventsRoot)) { Stop-Script "invalid" ("config.json 须指定 state_path：" + (Get-EventsPath "data\state.sqlite3")) }
        $url = [string]$config.bridge.base_url
        $files = [ordered]@{}
        Assert-KeptSettings
    }
    $script:Result["local_client"] = Get-LocalClientState $url
    Assert-LocalClient $script:Result["local_client"] $First
    return $files
}

# -ValidateOnly：做与安装相同的核对，读得到的都读一遍。
function Test-InstallParams {
    $own = Assert-EventsService $ServiceName
    $first = -not (Test-EventsInstalled)
    Assert-EventsParams
    Test-PayloadPresent $Payload
    Assert-EventsTree $ServiceName
    $script:Result["configured"] = -not $first
    if ($first -and $BridgeLater) {
        # 桥的地址和密钥还不知道，用占位值核对其余设置。
        [void](Get-NewFiles "" "")
        $script:Result["local_client"] = "later"
    } else {
        [void](Get-InstallFiles $first)
    }
    if ($first -and -not $own) { Assert-PortFree ([string]$HealthPort) $script:EventsPortAdvice }
}

function Install-Events {
    Write-Host "回滚：以管理员运行 uninstall-events.ps1（-Root、-ServiceName 与安装时相同）；设置、状态库和日志保留"
    $own = Assert-EventsService $ServiceName
    $first = -not (Test-EventsInstalled)
    Assert-EventsParams
    $source = Get-PayloadDir $Payload
    Assert-EventsPayload $source
    $version = Read-PayloadVersion $source
    Assert-EventsTree $ServiceName
    $files = Get-InstallFiles $first
    $script:SavedFiles = @()
    if ($first) { $script:SavedFiles = @(Save-FileState $script:EventsRoot @($files.Keys)) }
    $script:StopSeconds = 640
    if (-not $first) { $script:StopSeconds = Get-EventsStopSeconds (Read-EventsConfig) }
    $script:WasRunning = $own -and (Get-Service -Name $ServiceName).Status -ne "Stopped"
    try {
        if ($own) { [void](Stop-ServiceIfRunning $ServiceName $script:StopSeconds) }
        Update-Events $source $files $own
    } catch {
        $problem = $_
        Restore-Events $own
        throw $problem
    }
    Clear-OldApp
    $script:Installed = $true
    Write-InstallResult $own $version
}

function Write-InstallResult([bool]$Upgraded, [string]$Version) {
    $config = Read-EventsConfig
    $script:Result["root"] = $script:EventsRoot
    $script:Result["version"] = $Version
    $script:Result["bridge_url"] = [string]$config.bridge.base_url
    $script:Result["health_url"] = Get-EventsHealthUrl $config
    $script:Result["upgraded"] = $Upgraded
    Write-Host ("完成。版本 " + $Version + "，运行目录 " + $script:EventsRoot + "，服务 " + $ServiceName)
}

# 日志关闭之后执行：生成的签名密钥不进日志。
function Write-NewSecret {
    if ($script:NewSecret -eq "" -or -not $script:Installed) { return }
    $script:Result["push_secret"] = $script:NewSecret
    if ($Json) { return }
    Write-Host "签名密钥（接收方使用该密钥验证来源），请保存至接收方："
    Write-Host ("  " + $script:NewSecret)
}

Initialize-ScriptResult "install-events" $ServiceName
try {
    foreach ($name in "SettingsFile", "BridgeSecretFile") {
        $value = Get-Variable -Name $name -ValueOnly
        if ($value -ne "" -and $value -ne "-") { Set-Variable -Name $name -Value $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($value) }
    }
    Initialize-EventsHome $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
if ($ValidateOnly) { Invoke-LoggedScript $ServiceName "" { Test-InstallParams } $Json }
else { Invoke-LoggedScript $ServiceName "u8co-events-install-" { Install-Events } $Json { Write-NewSecret } }
exit $script:ExitCode
