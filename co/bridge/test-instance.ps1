#Requires -Version 5.1
# 把改过的桥装成独立的测试实例，和在用实例并存。以管理员身份在 U8 应用服务器上运行。
#   up      编译、自检、安装或更新测试实例并启动，给出地址和 dev run --bridge 用的连接文件
#   status  服务状态、账套名单和健康检查
#   logs    审计日志和启动错误的末尾几行
#   down    卸载测试实例；-Purge 连同它的运行目录一起删除
# 测试实例的服务名（u8co-dev）、运行目录（%ProgramData%\U8Co\u8co-dev）和端口（18199）固定。
# 其他桥安装只读取，不停止、不修改、不替换；服务名、运行目录或端口被其他安装占用时拒绝执行。
[CmdletBinding()]
param(
    [Parameter(Position = 0)][ValidateSet("up", "status", "logs", "down")][string]$Command,
    # up 必填：测试实例允许的账套号（3 位数字），逗号分隔。
    [string[]]$Accounts = @(),
    # 在用实例里可写（或在用实例的配置读不了）的账套，要在这里再写一次，测试实例才按可写配置。
    [string[]]$ConfirmShared = @(),
    # 本机以外允许调用测试实例的来源 IP，逗号分隔。不给时只有本机能调用。
    [string[]]$Clients = @(),
    # 把账套按测试账套配置，开放第二级写入（月末结账、存货核算、期初等）。
    [switch]$SecondLevelWrites,
    # 幂等台账的库名（写进配置的 idemLedger）。不给时测试实例不用台账。
    [string]$IdemLedger = "",
    # U8 应用服务器。不给时依次取测试实例已有配置、在用实例配置、主机探测结果。
    [string]$U8Server = "",
    # U8 安装目录。不给时取测试实例已有配置或主机探测结果。
    [string]$U8Home = "C:\U8SOFT",
    # 传给 build.ps1 的附加源码目录。
    [string]$ExtraSourceDir = "",
    # down：删除测试实例的运行目录（配置、密钥、日志、连接文件）。
    [switch]$Purge,
    # logs：最多显示的行数。
    [ValidateRange(1, 500)][int]$Last = 50,
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII）。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$ProgressPreference = "SilentlyContinue"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
$common = Split-Path -Parent $here
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path (Join-Path (Join-Path (Split-Path -Parent $common) "api") "windows") "ConnectionFile.ps1")

$script:TestService = "u8co-dev"
$script:TestPort = 18199
$script:TestPrefix = "http://+:18199/u8co/"

# ---- 判定（不读写系统） ----

# $Installations：--probe-host 给出的 service、root、port。返回冲突说明；没有冲突返回空串。
function Find-InstallConflict([object[]]$Installations, [string]$Service, [string]$Root, [int]$Port) {
    foreach ($item in $Installations) {
        $sameName = $item.service -eq $Service
        $other = ([string]$item.root).TrimEnd("\")
        if ($sameName -and $other -eq $Root) { continue }
        $label = "另一个桥安装 " + $item.service + "（" + $item.root + "）"
        if ($sameName) { return ($label + " 用了测试实例的服务名") }
        if ((Test-PathWithin $other $Root) -or (Test-PathWithin $Root $other)) { return ($label + " 的运行目录与测试实例重叠") }
        if ($item.port -eq $Port) { return ($label + " 用了测试实例的端口 " + $Port) }
    }
    return ""
}

# $Others：其他安装的 Readable、Allowed、ReadOnly。
# 返回 Refused（在用实例可写、或无法判断，而且没有确认）和 ReadOnly（在用实例只读，测试实例照样只读）。
function Get-AccountPlan([string[]]$Codes, [string[]]$Confirmed, [object[]]$Others) {
    $refused = New-Object System.Collections.Generic.List[string]
    $readOnly = New-Object System.Collections.Generic.List[string]
    $unknown = @($Others | Where-Object { -not $_.Readable }).Count -gt 0
    foreach ($code in $Codes) {
        if ($Confirmed -contains $code) { continue }
        if ($unknown) {
            $refused.Add($code)
            continue
        }
        $using = @($Others | Where-Object { $_.Allowed -contains $code })
        if ($using.Count -eq 0) { continue }
        if (@($using | Where-Object { $_.ReadOnly -notcontains $code }).Count -gt 0) { $refused.Add($code) }
        else { $readOnly.Add($code) }
    }
    return [pscustomobject]@{ Refused = $refused.ToArray(); ReadOnly = $readOnly.ToArray() }
}

# 本脚本每次 up 都重写的键；其他键保留原值（可以在测试实例上试新的配置项）。
function Set-TestConfig($Cfg, $Values) {
    foreach ($key in $Values.Keys) {
        $Cfg | Add-Member -NotePropertyName $key -NotePropertyValue $Values[$key] -Force
    }
    if ($null -eq $Cfg.PSObject.Properties["mobilePush"]) {
        $Cfg | Add-Member -NotePropertyName "mobilePush" -NotePropertyValue $false
    }
    return $Cfg
}

function New-TestConfigValues($Request, $Plan, [string]$Server, [string]$Dir) {
    $tests = @()
    if ($Request.SecondLevel) { $tests = @($Request.Accounts | Where-Object { $Plan.ReadOnly -notcontains $_ }) }
    return [ordered]@{
        listenPrefix           = $script:TestPrefix
        u8Server               = $Server
        allowedAccounts        = [string[]]@($Request.Accounts)
        readOnlyAccounts       = [string[]]@($Plan.ReadOnly)
        testAccounts           = [string[]]$tests
        enableReplicatedWrites = [bool]$Request.SecondLevel
        allowedClients         = [string[]]@($Request.Clients)
        u8Home                 = $Dir
        # 台账库与在用实例同在一台 SQL Server：缺省关闭，要试台账时用 -IdemLedger 给出单独的库名。
        idemLedger             = [string]$Request.Ledger
    }
}

# dev run --bridge 读的连接文件内容；格式由 api/windows/ConnectionFile.ps1 定。
function Get-TestConnection([string]$Secret, [string[]]$Codes, [string[]]$ReadOnly) {
    return New-ConnectionText @{
        bridge_url         = "http://127.0.0.1:" + $script:TestPort + "/u8co"
        secret             = $Secret
        accounts           = $Codes
        read_only_accounts = $ReadOnly
    }
}

function Get-UpRequest {
    $given = Split-List $Accounts
    $codes = @($given | Select-Object -Unique)
    if ($codes.Count -eq 0) { Stop-Script "invalid" "up 必须给 -Accounts" }
    $confirmed = Split-List $ConfirmShared
    Assert-AccountCodes $codes "-Accounts"
    Assert-AccountCodes $confirmed "-ConfirmShared"
    $callers = @("127.0.0.1")
    foreach ($item in (Split-List $Clients)) {
        if (-not (Test-ClientIp $item)) { Stop-Script "invalid" ("-Clients 仅可填写单个 IP 的规范格式：" + $item) }
        if ($callers -notcontains $item) { $callers += $item }
    }
    return [pscustomobject]@{ Accounts = $codes; Confirmed = $confirmed; Clients = $callers; SecondLevel = [bool]$SecondLevelWrites; Ledger = $IdemLedger }
}

# ---- 运行程序和脚本 ----

# 用当前这个版本的 PowerShell 另起进程运行同目录的脚本；输出照样显示，返回标准输出。
function Invoke-SiblingScript([string]$Name, [string[]]$Arguments) {
    $shell = "powershell.exe"
    if ($PSVersionTable.PSVersion.Major -ge 6) { $shell = "pwsh.exe" }
    $all = @("-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $here $Name)) + $Arguments
    $run = Invoke-Captured (Join-Path $PSHOME $shell) $all
    foreach ($line in ($run.Out -split "\r?\n")) {
        if (-not $line.StartsWith("{")) { Write-Host $line }
    }
    if ($run.Err.Length -gt 0) { Write-Host $run.Err }
    return $run
}

# 运行带 -Json 的安装、卸载脚本；失败时沿用它的错误码和说明。
function Invoke-JsonScript([string]$Name, [string[]]$Arguments) {
    $run = Invoke-SiblingScript $Name ($Arguments + @("-Json"))
    $result = ConvertFrom-LastLine $run.Out
    foreach ($text in @($result.warnings)) {
        if ($text) { $script:Warnings.Add([string]$text) }
    }
    if ($result.ok) { return $result }
    Stop-Script ([string]$result.error.code) ($Name + " 失败：" + [string]$result.error.message + "（日志 " + [string]$result.log + "）")
}

function Invoke-Build {
    $arguments = @("-U8Home", $script:U8HomeRoot)
    if ($ExtraSourceDir) { $arguments += @("-ExtraSourceDir", $ExtraSourceDir) }
    $run = Invoke-SiblingScript "build.ps1" $arguments
    if ($run.Code -ne 0) { Stop-Script "build_failed" "编译失败，原因见上面的输出" }
}

function Invoke-SelfTest([string]$Exe) {
    # 自检要建临时目录：放在编译输出目录下，不进在用实例缺省的运行目录。
    $arguments = @("--selftest", "--root", (Assert-UnderStaging (Join-Path $here "out\selftest")))
    if ($script:HomeGiven) { $arguments += @("--u8-home", $script:U8HomeRoot) }
    $run = Invoke-Captured $Exe $arguments
    if ($run.Code -ne 0) { Stop-Script "selftest_failed" ("自检失败：" + $run.Err) }
    Write-Host "自检通过"
}

function Invoke-HostProbe([string]$Exe) {
    $arguments = @("--probe-host", "--json")
    if ($script:HomeGiven) { $arguments += @("--u8-home", $script:U8HomeRoot) }
    $run = Invoke-Captured $Exe $arguments -Utf8
    $probe = ConvertFrom-LastLine $run.Out
    if ($null -eq $probe.PSObject.Properties["installations"]) {
        Stop-Script "probe_failed" ("主机探测未返回已有安装：" + $run.Out + $run.Err)
    }
    return $probe
}

# ---- 其他安装 ----

function Assert-NoConflict($Probe) {
    $list = @($Probe.installations | Where-Object { $null -ne $_ })
    $text = Find-InstallConflict $list $script:TestService $script:RuntimeRoot $script:TestPort
    if ($text) { Stop-Script "conflict" ($text + "，拒绝执行") }
}

# 只读另一个安装的 config.json。读不了时 Readable 为 false。
function Read-OtherInstall($Item) {
    $other = [pscustomobject]@{ Service = $Item.service; Readable = $false; Allowed = @(); ReadOnly = @(); Server = "" }
    try {
        $cfg = Read-BridgeConfig ([System.IO.Path]::GetFullPath([string]$Item.root).TrimEnd("\"))
        $other.Allowed = Split-List @($cfg.allowedAccounts)
        $other.ReadOnly = Split-List @($cfg.readOnlyAccounts)
        $other.Server = [string]$cfg.u8Server
        $other.Readable = $true
    } catch {
        Write-Warn ("无法读取 " + $Item.service + " 的 config.json：" + $_.Exception.Message)
    }
    return $other
}

function Get-OtherInstalls($Probe) {
    $list = New-Object System.Collections.Generic.List[object]
    foreach ($item in @($Probe.installations | Where-Object { $null -ne $_ })) {
        if ($item.service -eq $script:TestService) { continue }
        $list.Add((Read-OtherInstall $item))
    }
    return , $list.ToArray()
}

# ---- up ----

function Read-OwnConfig {
    if (-not [System.IO.File]::Exists((Get-RuntimePath "config.json"))) { return $null }
    return (Read-BridgeConfig $script:RuntimeRoot)
}

function Select-First([string[]]$Values) {
    foreach ($value in $Values) {
        if (-not [string]::IsNullOrWhiteSpace($value)) { return $value }
    }
    return ""
}

function Resolve-Site($Own, $Probe, [object[]]$Others) {
    $server = Select-First (@($U8Server, [string]$Own.u8Server) + @($Others | ForEach-Object { $_.Server }) + @([string]$Probe.u8_server))
    if (-not $server) { Stop-Script "invalid" "探测不到 U8 应用服务器，请给 -U8Server" }
    $dir = $script:U8HomeRoot
    if (-not $script:HomeGiven -and $null -eq $Own) { $dir = Select-First @([string]$Probe.u8_home, $dir) }
    Set-U8Home $dir
    Assert-DriveSafe $script:RuntimeRoot
    Assert-DriveSafe $script:StagingRoot
    return [pscustomobject]@{ Server = $server; Home = $script:U8HomeRoot }
}

# 运行目录里的文件只归 SYSTEM 和 Administrators。
function Write-OwnFile([string]$Name, [string]$Text) {
    $path = Get-RuntimePath $Name
    Write-SecretFile $script:RuntimeRoot $path $Text
    Set-AdminOwner $path
}

function Write-TestConfig($Request, $Plan, $Own, $Site) {
    Lock-U8CoRoot | Out-Host
    $cfg = $Own
    if ($null -eq $cfg) { $cfg = New-Object psobject }
    $values = New-TestConfigValues $Request $Plan $Site.Server $Site.Home
    Write-OwnFile "config.json" (ConvertTo-Json -InputObject (Set-TestConfig $cfg $values) -Depth 20)
}

function Write-Connection($Request, $Plan) {
    $secret = Read-SecretInput (Get-RuntimePath "secret.hex")
    Write-OwnFile "connection.json" (Get-TestConnection $secret $Request.Accounts $Plan.ReadOnly)
    return (Get-RuntimePath "connection.json")
}

function Write-UpResult($Request, $Plan, [string]$Connection) {
    $script:Result["root"] = $script:RuntimeRoot
    $script:Result["url"] = "http://127.0.0.1:" + $script:TestPort + "/u8co"
    $script:Result["connection_file"] = $Connection
    $script:Result["accounts"] = @($Request.Accounts)
    $script:Result["read_only_accounts"] = @($Plan.ReadOnly)
    $script:Result["second_level_writes"] = $Request.SecondLevel
    $script:Result["clients"] = @($Request.Clients)
    Write-Host ("测试实例已启动：" + $script:Result["url"])
    if ($Request.Clients.Count -gt 1) {
        $script:Result["remote_url"] = "http://" + [Environment]::MachineName + ":" + $script:TestPort + "/u8co"
        Write-Host ("其他计算机请使用 " + $script:Result["remote_url"] + "（复制连接文件并修改 bridge_url）")
    }
    if ($Plan.ReadOnly.Count -gt 0) { Write-Host ("在用实例里只读的账套，这里也只读：" + ($Plan.ReadOnly -join ",")) }
    Write-Host ("连接文件（含共享密钥，只有管理员能读）：" + $Connection)
    Write-Host ('下一步: .\dev.ps1 run --bridge "' + $Connection + '"')
}

function Start-TestInstance {
    $request = Get-UpRequest
    [void](Assert-BridgeService $script:TestService)
    Invoke-Build
    $exe = Assert-UnderStaging (Join-Path $here "out\u8co-bridge.exe")
    Invoke-SelfTest $exe
    $probe = Invoke-HostProbe $exe
    Assert-NoConflict $probe
    $others = Get-OtherInstalls $probe
    $plan = Get-AccountPlan $request.Accounts $request.Confirmed $others
    if ($plan.Refused.Count -gt 0) {
        Stop-Script "shared_account" ("在用实例可写或无法判断的账套：" + ($plan.Refused -join ",") + "。换测试账套，或确认后写进 -ConfirmShared")
    }
    $own = Read-OwnConfig
    $site = Resolve-Site $own $probe $others
    Write-TestConfig $request $plan $own $site
    $install = Invoke-JsonScript "install.ps1" @("-Root", $script:RuntimeRoot, "-ServiceName", $script:TestService)
    $script:Result["signature"] = [string]$install.signature
    Write-UpResult $request $plan (Write-Connection $request $plan)
}

# ---- status、logs、down ----

function Test-Health {
    try {
        $url = (Get-LocalBridgeUrl $script:TestPrefix) + "v1/health"
        return ((Get-HttpText $url 5).IndexOf('"ok":true', [System.StringComparison]::Ordinal) -ge 0)
    } catch {
        return $false
    }
}

function Show-TestStatus {
    $installed = Assert-BridgeService $script:TestService
    $state = "not_installed"
    if ($installed) { $state = ([string](Get-Service -Name $script:TestService).Status).ToLowerInvariant() }
    $script:Result["root"] = $script:RuntimeRoot
    $script:Result["installed"] = $installed
    $script:Result["state"] = $state
    $script:Result["healthy"] = $installed -and (Test-Health)
    Write-Host ("服务 " + $script:TestService + "：" + $state + "，健康检查 " + $script:Result["healthy"])
    $cfg = Read-OwnConfig
    if ($null -eq $cfg) { return }
    $script:Result["url"] = "http://127.0.0.1:" + $script:TestPort + "/u8co"
    $script:Result["accounts"] = Split-List @($cfg.allowedAccounts)
    $script:Result["read_only_accounts"] = Split-List @($cfg.readOnlyAccounts)
    $script:Result["test_accounts"] = Split-List @($cfg.testAccounts)
    $script:Result["clients"] = Split-List @($cfg.allowedClients)
    $script:Result["connection_file"] = Get-RuntimePath "connection.json"
    foreach ($key in @("url", "accounts", "read_only_accounts", "test_accounts", "clients", "connection_file")) {
        Write-Host ($key + ": " + ($script:Result[$key] -join ","))
    }
}

function Read-Tail([string]$Path, [int]$Count) {
    if (-not [System.IO.File]::Exists($Path)) { return , @() }
    return , @(Get-Content -LiteralPath $Path -Encoding UTF8 -Tail $Count | ForEach-Object { [string]$_ })
}

# 审计日志里有操作员和来源地址，不进脚本日志：这里只收集，日志关闭后再显示。
function Read-TestLogs {
    Assert-SafeAncestors $script:RuntimeRoot
    Assert-ExistingOwners $script:RuntimeRoot
    $dir = Get-RuntimePath "logs"
    $newest = $null
    if ([System.IO.Directory]::Exists($dir)) {
        $newest = Get-ChildItem -LiteralPath $dir -File -Filter "u8co-*.log" | Sort-Object Name | Select-Object -Last 1
    }
    $lines = @()
    if ($null -ne $newest) { $lines = Read-Tail $newest.FullName $Last }
    $script:Result["file"] = [string]$newest.FullName
    $script:Result["lines"] = @($lines)
    $script:Result["start_error"] = Read-Tail (Get-RuntimePath "startup-error.txt") $Last
}

function Show-TestLogs {
    if ($Json -or -not $script:Result["ok"]) { return }
    foreach ($line in @($script:Result["start_error"])) { Write-Host ("启动错误: " + $line) }
    Write-Host ("审计日志 " + $script:Result["file"])
    foreach ($line in @($script:Result["lines"])) { Write-Host $line }
}

# 卸载按 config.json 的 listenPrefix 删 urlacl：被改成别的值时不能照删。
function Assert-OwnPrefix {
    $cfg = Read-OwnConfig
    if ($null -eq $cfg -or [string]$cfg.listenPrefix -eq $script:TestPrefix) { return }
    Stop-Script "conflict" ("测试实例 config.json 的 listenPrefix 被改过。改回 " + $script:TestPrefix + " 后再执行 down")
}

# 探测用的程序：已装的，其次上次编译的，都没有时编译。
function Get-ProbeExe {
    foreach ($path in @((Get-RuntimePath "bin\u8co-bridge.exe"), (Join-Path $here "out\u8co-bridge.exe"))) {
        if ([System.IO.File]::Exists($path)) { return $path }
    }
    Invoke-Build
    return (Assert-UnderStaging (Join-Path $here "out\u8co-bridge.exe"))
}

function Remove-TestRoot {
    if (-not [System.IO.Directory]::Exists($script:RuntimeRoot)) { return }
    Assert-SafeAncestors $script:RuntimeRoot
    Assert-ExistingOwners $script:RuntimeRoot
    Remove-Item -LiteralPath $script:RuntimeRoot -Recurse -Force
    Write-Host ("已删除 " + $script:RuntimeRoot)
}

function Stop-TestInstance {
    [void](Assert-BridgeService $script:TestService)
    Assert-NoConflict (Invoke-HostProbe (Get-ProbeExe))
    Assert-OwnPrefix
    $arguments = @("-Root", $script:RuntimeRoot, "-ServiceName", $script:TestService, "-Port", [string]$script:TestPort)
    [void](Invoke-JsonScript "uninstall.ps1" ($arguments + @("-U8Home", $script:U8HomeRoot)))
    if ($Purge) { Remove-TestRoot }
    $script:Result["root"] = $script:RuntimeRoot
    $script:Result["purged"] = [bool]$Purge
}

# ---- 入口 ----

function Invoke-TestCommand {
    switch ($Command) {
        "up" { Start-TestInstance }
        "status" { Show-TestStatus }
        "logs" { Read-TestLogs }
        "down" { Stop-TestInstance }
    }
}

# 测试用 dot-source 只取函数。
if ($MyInvocation.InvocationName -eq ".") { return }
if (-not $Command) { throw "用法: test-instance.ps1 up|status|logs|down（up 须指定 -Accounts）" }
Set-Location -LiteralPath $here
Initialize-ScriptResult ("test-" + $Command) $script:TestService
$script:HomeGiven = $PSBoundParameters.ContainsKey("U8Home")
try {
    $root = Join-Path (Split-Path -Parent (Get-DefaultRuntimeRoot)) $script:TestService
    Initialize-BridgeStaging $here $root $U8Home $script:HomeGiven
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
$after = {}
if ($Command -eq "logs") { $after = { Show-TestLogs } }
Invoke-LoggedScript $script:TestService ("u8co-test-" + $Command + "-") { Invoke-TestCommand } $Json $after
exit $script:ExitCode
