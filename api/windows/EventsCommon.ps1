#Requires -Version 5.1
# 事件推送服务的安装、卸载、改设置、换密钥、备份和还原脚本共用的函数。dot-source SafePath.ps1 和 InstallCommon.ps1 之后再加载。
# $script:EventsRoot 是事件推送服务的运行目录，本机没有装时为空串；$script:BridgeRoot 是本机桥的。
# 它与换密钥、备份、还原脚本的参数 -EventsRoot 是同一个变量，由 Initialize-* 赋值，加载本文件时不能动它。

. (Join-Path $PSScriptRoot "ServiceCommon.ps1")

$script:EventsExeName = "u8co-events-service.exe"
$script:EventsLabel = "事件推送服务"
$script:EventsPortAdvice = "换一个端口：首次安装用 install-events.ps1 -HealthPort，已安装的用 set-events.ps1 -HealthPort"
# 开机时 Redis 或网络可能晚于服务就绪：两次 60 秒，之后每次 300 秒，一直重试。
$script:EventsRecovery = "restart/60000/restart/60000/restart/300000"

function Get-DefaultEventsRoot {
    return (Join-Path (Split-Path -Parent (Get-DefaultRuntimeRoot)) "events")
}

# 安装、改设置、卸载用：-Root 就是事件推送服务的运行目录。
function Initialize-EventsHome([string]$ScriptDir, [string]$Root, [string]$BridgeRoot, [string]$U8Home, [bool]$Explicit) {
    if ($Root -eq $script:NotInstalled) { Stop-Script "invalid" "-Root 要给事件推送服务的运行目录" }
    if ([string]::IsNullOrWhiteSpace($Root)) { $Root = Get-DefaultEventsRoot }
    Initialize-ServiceRoot $ScriptDir $Root $BridgeRoot @{ Label = $script:EventsLabel; Home = $U8Home; Explicit = $Explicit }
    if ([System.IO.File]::Exists((Get-RuntimePath "config\api.env"))) { Stop-Script "invalid" ("这是 API 服务的运行目录：" + $script:RuntimeRoot) }
    $script:EventsRoot = $script:RuntimeRoot
}

# 本机装了的桥和 API 是不是都在缺省目录。
function Test-DefaultRoots {
    if ($script:BridgeRoot -ne "" -and $script:BridgeRoot -ne (Get-DefaultRuntimeRoot)) { return $false }
    return ($script:ApiAbsent -or $script:RuntimeRoot -eq (Get-DefaultApiRoot))
}

# 换密钥、备份、还原用，在 Initialize-ApiRoot 之后调用。省略目录时，只有桥和 API 都在缺省目录才用缺省的：
# 另一套安装要写明 -EventsRoot，不能动到第一套的事件推送服务。
function Initialize-EventsRoot([string]$Root) {
    $script:EventsRoot = ""
    if ($Root -eq $script:NotInstalled) { return }
    if ([string]::IsNullOrWhiteSpace($Root)) {
        if (-not (Test-DefaultRoots)) { return }
        $Root = Get-DefaultEventsRoot
    }
    $full = Resolve-DriveDir $Root "事件推送服务的运行目录"
    Assert-RuntimeDepth $full
    Assert-DriveSafe $full
    foreach ($other in @($script:BridgeRoot, $script:RuntimeRoot)) {
        if ($other -ne "" -and ((Test-PathWithin $full $other) -or (Test-PathWithin $other $full))) { Stop-Script "invalid" "事件推送服务与桥、API 的运行目录不能相同或互相包含" }
    }
    $script:EventsRoot = $full
}

function Get-EventsPath([string]$Name) {
    return (Assert-UnderRoot $script:EventsRoot (Join-Path $script:EventsRoot $Name))
}

function Test-EventsInstalled {
    if ($script:EventsRoot -eq "") { return $false }
    return [System.IO.File]::Exists((Get-EventsPath "config\config.json"))
}

# 返回服务是否存在。程序和 --root 都要是这个运行目录的；运行目录的程序登记在别的服务名下时拒绝。
function Assert-EventsService([string]$Name) {
    $exe = Get-EventsPath ("app\" + $script:EventsExeName)
    if (Assert-ServiceExe $Name $exe $script:EventsLabel $script:EventsRoot) { return $true }
    foreach ($svc in @(Get-CimInstance -ClassName Win32_Service)) {
        if ((Get-ServiceExe ([string]$svc.PathName)) -eq $exe) { Stop-Script "foreign_service" ("运行目录 " + $script:EventsRoot + " 属于服务 " + $svc.Name + "，不是 " + $Name + "。核对 -ServiceName 和 -Root") }
    }
    return $false
}

# 设置还在，服务也没有卸载。
function Test-EventsService([string]$Name) {
    if (-not (Test-EventsInstalled)) { return $false }
    return (Assert-EventsService $Name)
}

function Assert-EventsTree([string]$ServiceName) {
    Assert-ServiceTree $script:EventsRoot $ServiceName
}

# 与桥、API 一起改之前核对。
function Assert-EventsPart([string]$Name) {
    if (-not (Test-EventsService $Name)) { Stop-Script "invalid" ("事件推送服务不存在：" + $Name) }
    Assert-EventsTree $Name
}

# ---- config.json：只改脚本负责的值，其余原样保留 ----

function Read-EventsConfig {
    return ([System.IO.File]::ReadAllText((Get-EventsPath "config\config.json")) | ConvertFrom-Json)
}

function ConvertTo-EventsText($Config) {
    return ((ConvertTo-Json -InputObject $Config -Depth 12) + "`r`n")
}

function Test-JsonName($Object, [string]$Name) {
    return ($null -ne $Object -and $null -ne $Object.PSObject.Properties[$Name])
}

# $null 表示去掉这个键。
function Set-JsonValue($Object, [string]$Name, $Value) {
    if ($null -eq $Value) { $Object.PSObject.Properties.Remove($Name); return }
    if (Test-JsonName $Object $Name) { $Object.$Name = $Value }
    else { $Object | Add-Member -NotePropertyName $Name -NotePropertyValue $Value }
}

function Get-JsonSection($Config, [string]$Name) {
    if ($null -eq $Config.$Name) { Set-JsonValue $Config $Name ([pscustomobject]@{}) }
    return $Config.$Name
}

# 引用文件的各项：Id（备份里的设置名）、所在的对象、键。没写的不列。
function Get-EventsReferences($Config) {
    $rows = @(
        @("bridge.secret_file", $Config.bridge, "secret_file"), @("push.secret_file", $Config.push, "secret_file"),
        @("push.ca_file", $Config.push, "ca_file"), @("redis.password_file", $Config.redis, "password_file")
    )
    foreach ($account in @($Config.accounts | Where-Object { $_ })) { $rows += , @(("accounts." + $account.acc + ".operator_file"), $account, "operator_file") }
    foreach ($row in $rows) {
        if ([string]($row[1].($row[2])) -eq "") { continue }
        [pscustomobject]@{ Id = $row[0]; Holder = $row[1]; Name = $row[2]; Path = [string]($row[1].($row[2])) }
    }
}

function Get-EventsStatePath($Config) {
    if ($Config.state_path) { return [string]$Config.state_path }
    return (Get-EventsPath "data\state.sqlite3")
}

# 状态地址：主机:端口，关闭时为空串。没写和 null 都用缺省的，与 events/u8co_events/config.py 相同。
function Get-EventsListen($Config) {
    if ($null -eq $Config.health.listen) { return "127.0.0.1:8090" }
    return ([string]$Config.health.listen).Trim()
}

function Get-EventsPort($Config) {
    $listen = Get-EventsListen $Config
    return $listen.Substring($listen.LastIndexOf(":") + 1)
}

function Get-EventsHealthUrl($Config) {
    $listen = Get-EventsListen $Config
    if ($listen -eq "") { return "" }
    return ("http://" + ($listen -replace '^0\.0\.0\.0:', '127.0.0.1:') + "/healthz")
}

# ---- 宿主程序与服务 ----

function Invoke-EventsHost([string[]]$Arguments, [string]$InputText = "", [switch]$Utf8) {
    return (Invoke-Captured (Get-EventsPath ("app\" + $script:EventsExeName)) (@("--root", $script:EventsRoot) + $Arguments) $InputText -Utf8:$Utf8)
}

# 核对时按服务账户的权限看私密文件，要告诉宿主程序服务名。
function Assert-EventsConfig([string]$Name, [string]$What) {
    Assert-HostOk (Invoke-EventsHost @("--check-config", "--service-name", $Name)) $What
}

# 停着服务时用：核对读状态库时 SQLite 可能建出辅助文件，所有者改回 Administrators。
function Assert-StoppedEventsConfig([string]$Name, [string]$What) {
    Assert-EventsConfig $Name $What
    Set-AdminOwner (Get-EventsPath "data")
}

# 停止时服务先等在途的桥调用或推送（两个时限中较长的，再加 10 秒），宿主再加收尾时间。
function Get-EventsStopSeconds($Config) {
    $seconds = 60
    if ($Config.bridge.timeout_seconds) { $seconds = [int]$Config.bridge.timeout_seconds }
    if ($Config.push.timeout_seconds) { $seconds = [Math]::Max($seconds, [int]$Config.push.timeout_seconds) }
    return ($seconds + 40)
}

# 设置读不了时按上限等，不妨碍停止。
function Stop-EventsService([string]$Name) {
    $seconds = 640
    try { $seconds = Get-EventsStopSeconds (Read-EventsConfig) } catch { Write-Warn "事件推送服务的 config.json 读不了，按最长的停机时间等待" }
    return (Stop-ServiceIfRunning $Name $seconds)
}

# 启动之前核对状态地址的端口：别的程序占着时，健康检查可能得到那个程序的应答。
function Start-EventsService([string]$Name) {
    $config = Read-EventsConfig
    $listen = Get-EventsListen $config
    if ($listen -ne "" -and (Get-Service -Name $Name).Status -eq "Stopped") { Assert-PortFree (Get-EventsPort $config) $script:EventsPortAdvice }
    Start-ServiceAndWait $Name 30
    if ($listen -eq "") {
        Write-Warn "事件推送服务的状态地址已关闭（health.listen 为空），没有做健康检查"
        return
    }
    Wait-HostHealth $Name $script:EventsLabel { (Invoke-EventsHost @("--health")).Code -eq 0 } (Get-EventsPath "logs")
}

# 写文件（所有者 Administrators，权限继承所在目录）。$Files：相对路径 = 文本，$null 表示删除。
# 替换文件会沿用原文件的权限，所以先收紧现有文件，再写新内容。
function Write-EventsFiles($Files) {
    Reset-FileAccess (Get-EventsPath "config")
    foreach ($name in @($Files.Keys)) {
        $path = Get-EventsPath $name
        if ($null -eq $Files[$name]) { [System.IO.File]::Delete($path) }
        else { Write-SafeFile $path ((New-Object System.Text.UTF8Encoding $false).GetBytes([string]$Files[$name])) }
    }
    Set-AdminOwner (Get-EventsPath "config")
}

# ---- 与桥共用的密钥 ----

# 事件推送服务读密钥的文件。只换运行目录里的。
function Get-EventsSecretPath {
    return (Assert-UnderRoot $script:EventsRoot ([string](Read-EventsConfig).bridge.secret_file))
}
