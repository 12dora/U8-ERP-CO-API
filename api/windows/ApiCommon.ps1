#Requires -Version 5.1
# API 服务的安装、卸载、改密钥、改访问范围脚本共用的函数。dot-source SafePath.ps1 和 InstallCommon.ps1 之后再加载。
# $script:RuntimeRoot 是 API 的运行目录；$script:BridgeRoot 是本机桥的运行目录，没有桥时为空串。

. (Join-Path $PSScriptRoot "ServiceCommon.ps1")

$script:ApiExeName = "u8co-api-service.exe"
$script:ApiAbsent = $false

function Get-DefaultApiRoot {
    return (Join-Path (Split-Path -Parent (Get-DefaultRuntimeRoot)) "api")
}

# -Root、-BridgeRoot 写 none：本机没有装这一侧。
function Initialize-ApiRoot([string]$ScriptDir, [string]$Root, [string]$BridgeRoot, [string]$U8Home, [bool]$Explicit) {
    $script:ApiAbsent = ($Root -eq $script:NotInstalled)
    if ([string]::IsNullOrWhiteSpace($Root) -or $script:ApiAbsent) { $Root = Get-DefaultApiRoot }
    Initialize-ServiceRoot $ScriptDir $Root $BridgeRoot @{ Label = "API"; Home = $U8Home; Explicit = $Explicit }
}

function Test-ApiInstalled {
    if ($script:ApiAbsent) { return $false }
    return [System.IO.File]::Exists((Get-RuntimePath "config\api.env"))
}

function Assert-ApiService([string]$Name) {
    return (Assert-ServiceExe $Name (Get-RuntimePath ("app\" + $script:ApiExeName)) " API 服务")
}

function Assert-LocalBridgeService([string]$Name) {
    return (Assert-ServiceExe $Name (Join-Path $script:BridgeRoot "bin\u8co-bridge.exe") "桥")
}

function Assert-ApiTree([string]$ServiceName) {
    Assert-ServiceTree $script:RuntimeRoot $ServiceName
}

# ---- 宿主程序与设置（api.env 只经宿主程序读写）----

function Invoke-ApiHost([string]$AppName, [string[]]$Arguments, [string]$InputText = "", [switch]$Utf8) {
    $exe = Get-RuntimePath ($AppName + "\" + $script:ApiExeName)
    return (Invoke-Captured $exe (@("--root", $script:RuntimeRoot) + $Arguments) $InputText -Utf8:$Utf8)
}

function Get-ApiSettings([string]$AppName = "app") {
    $run = Invoke-ApiHost $AppName @("--get-settings")
    Assert-HostOk $run "读 api.env "
    return (ConvertFrom-LastLine $run.Out)
}

# api.env 的文字里的设置：程序还没装好、内容还没写到磁盘时用。
function ConvertFrom-EnvText([string]$Text) {
    $map = [ordered]@{}
    foreach ($line in ($Text -split "\r?\n")) {
        $match = [regex]::Match($line, '^\s*([A-Za-z0-9_]+)\s*=\s*(.*?)\s*$')
        if ($match.Success) { $map[$match.Groups[1].Value] = ($match.Groups[2].Value -replace '^"(.*)"$', '$1') }
    }
    return $map
}

# API 服务读共享密钥的文件。$Settings 是 api.env 的设置。没写时服务当作没有配置密钥，没有缺省位置，所以拒绝。
function Get-ApiSecretPath($Settings) {
    $path = ([string]$Settings.U8CO_BRIDGE_SECRET_FILE).Trim()
    if ($path -eq "") { Stop-Script "invalid" "api.env 没有写 U8CO_BRIDGE_SECRET_FILE（共享密钥文件的路径），什么都没改" }
    return [System.IO.Path]::GetFullPath($path)
}

# 核对设置时按服务账户的权限看私密文件，要告诉宿主程序服务名（调用脚本的 $ServiceName）。
function Assert-ApiConfig([string]$What, [string[]]$Options = @()) {
    Assert-HostOk (Invoke-ApiHost "app" (@("--check-config", "--service-name", $ServiceName) + $Options)) $What
}

# 只写文件，不改所有者。
function Write-ApiSettings($Changes) {
    Assert-HostOk (Invoke-ApiHost "app" @("--set-settings", "--service-name", $ServiceName) (ConvertTo-AsciiJson $Changes)) "改 api.env "
}

function Set-ApiSettings($Changes) {
    Write-ApiSettings $Changes
    Set-AdminOwner (Get-RuntimePath "config")
}

function Get-ApiPort($Settings) {
    $port = [string]$Settings.U8CO_API_PORT
    if ($port -eq "") { return "8080" }
    return $port
}

function Test-LoopbackListen($Settings) {
    return (@("127.0.0.1", "::1", "localhost") -contains [string]$Settings.U8CO_API_HOST)
}

function Test-ApiTls($Settings) {
    return (-not [string]::IsNullOrWhiteSpace([string]$Settings.U8CO_TLS_CERT_FILE))
}

function Get-ApiUrl($Settings) {
    $scheme = "http"
    if (Test-ApiTls $Settings) { $scheme = "https" }
    $name = "127.0.0.1"
    if (-not (Test-LoopbackListen $Settings)) { $name = [System.Net.Dns]::GetHostName() }
    return ($scheme + "://" + $name + ":" + (Get-ApiPort $Settings))
}

# 停止时 API 先等在途请求（U8CO_SHUTDOWN_GRACE，缺省 100 秒），宿主再加收尾时间。
function Get-ApiStopSeconds($Settings) {
    $grace = 0
    if (-not [int]::TryParse([string]$Settings.U8CO_SHUTDOWN_GRACE, [ref]$grace) -or $grace -lt 1) { $grace = 100 }
    return ($grace + 30)
}

# 设置读不了时按缺省的停机时间等，不妨碍停止。
function Stop-ApiService([string]$Name) {
    $seconds = 130
    try { $seconds = Get-ApiStopSeconds (Get-ApiSettings) } catch { Write-Warn "api.env 读不了，按缺省的停机时间等待" }
    return (Stop-ServiceIfRunning $Name $seconds)
}

function Wait-ApiHealth([string]$Name) {
    Wait-HostHealth $Name "API" { (Invoke-ApiHost "app" @("--health")).Code -eq 0 } (Get-RuntimePath "logs")
}

# ---- 防火墙 ----

# 现有规则的来源名单，只读：旧版本建的没有分组的规则照读，不是安装脚本建的规则当作没有。
function Get-RuleSources([string]$Name) {
    $rule = @(Get-NetFirewallRule -Name $Name -ErrorAction SilentlyContinue)
    if ($rule.Count -eq 0 -or ($rule[0].Group -and $rule[0].Group -ne $script:FirewallGroup)) { return , @() }
    return , @(($rule[0] | Get-NetFirewallAddressFilter).RemoteAddress)
}

# 只有监听网络地址并且配了 HTTPS 才开防火墙端口。$Given：调用方给了来源名单；没给时保留现有规则的名单，只对齐端口。
function Sync-ApiFirewall([string]$Name, $Settings, [bool]$Given, [string[]]$Clients, [bool]$OwnService) {
    $open = (-not (Test-LoopbackListen $Settings)) -and (Test-ApiTls $Settings)
    if (-not $Given) { $Clients = Get-RuleSources $Name }
    if ($open -and @($Clients).Count -gt 0) {
        Sync-Firewall $Name (Get-ApiPort $Settings) $Clients $OwnService
        return
    }
    if ($Given -and @($Clients).Count -gt 0) { Stop-Script "invalid" "开放给其他计算机要先监听网络地址并配置 HTTPS 证书" }
    Remove-NamedFirewall $Name $OwnService
    if ($open) { Write-Warn "没有允许的来源，未开放防火墙端口，其他计算机连不上" }
}

function Assert-ClientIps([string[]]$Clients, [string]$Name) {
    foreach ($item in $Clients) {
        if (-not (Test-ClientIp $item)) { Stop-Script "invalid" ($Name + " 只能写单个 IP 的规范写法：" + $item) }
    }
}

# ---- 桥与 API 一起改（换密钥、改访问范围、还原）----

# 确认要改的服务都是自己的，记下各自是否在运行。先停调用桥的服务再停桥，启动时反过来。
# 换密钥和还原可能带上事件推送服务（$Events），那些脚本另外加载 EventsCommon.ps1。
function New-ServicePair([bool]$Bridge, [bool]$Api, [string]$BridgeName, [string]$ApiName, [bool]$Events = $false, [string]$EventsName = "") {
    if ($Events) { Assert-EventsPart $EventsName }
    if ($Bridge -or $Api -or -not $Events) { Assert-ServicePair $Bridge $Api $BridgeName $ApiName }
    return [pscustomobject]@{
        Bridge = $Bridge; BridgeName = $BridgeName; BridgeRuns = ($Bridge -and (Get-Service -Name $BridgeName).Status -eq "Running")
        Api = $Api; ApiName = $ApiName; ApiRuns = ($Api -and (Get-Service -Name $ApiName).Status -eq "Running")
        Events = $Events; EventsName = $EventsName; EventsRuns = ($Events -and (Get-Service -Name $EventsName).Status -eq "Running")
    }
}

function Assert-ServicePair([bool]$Bridge, [bool]$Api, [string]$BridgeName, [string]$ApiName) {
    if ($Bridge) {
        if ($script:BridgeRoot -eq "") { Stop-Script "invalid" "本机没有找到桥，核对 -BridgeRoot" }
        if (-not (Assert-LocalBridgeService $BridgeName)) { Stop-Script "invalid" ("桥的服务不存在：" + $BridgeName) }
    }
    if ($Api) {
        if ($script:ApiAbsent -or -not (Assert-ApiService $ApiName)) { Stop-Script "invalid" ("API 服务不存在：" + $ApiName) }
        Assert-ApiTree $ApiName
    }
    if (-not $Bridge -and -not $Api) { Stop-Script "invalid" "本机没有找到桥或 API 服务" }
}

# 随后要改防火墙规则的脚本在停服务之前调用：同名规则不是自己的就在这里拒绝。
function Assert-PairRules($Pair) {
    if ($Pair.Bridge) { [void](Find-OwnRule $Pair.BridgeName $true) }
    if ($Pair.Api) { [void](Find-OwnRule $Pair.ApiName $true) }
}

function Stop-PairEvents($Pair) {
    if ($Pair.Events) { [void](Stop-EventsService $Pair.EventsName) }
}

function Stop-PairApi($Pair) {
    if ($Pair.Api) { [void](Stop-ApiService $Pair.ApiName) }
}

# 桥停止时最多等在途的 U8 调用约 90 秒。
function Stop-PairBridge($Pair) {
    if ($Pair.Bridge) { [void](Stop-ServiceIfRunning $Pair.BridgeName 130) }
}

function Stop-ServicePair($Pair) {
    Stop-PairEvents $Pair
    Stop-PairApi $Pair
    Stop-PairBridge $Pair
}

# 只启动原来在运行的。
function Start-PairBridge($Pair) {
    if (-not $Pair.BridgeRuns) { return }
    Start-ServiceAndWait $Pair.BridgeName 20
    Wait-BridgeHealth (Get-ListenPrefix (Read-BridgeConfig $script:BridgeRoot))
}

function Start-PairApi($Pair) {
    if (-not $Pair.ApiRuns) { return }
    Start-ServiceAndWait $Pair.ApiName 30
    Wait-ApiHealth $Pair.ApiName
}

function Start-PairEvents($Pair) {
    if ($Pair.EventsRuns) { Start-EventsService $Pair.EventsName }
}

function Start-ServicePair($Pair) {
    Start-PairBridge $Pair
    Start-PairApi $Pair
    Start-PairEvents $Pair
}

# 失败后放回原样，再重启。放回文件、放回防火墙规则、每个服务的停止和启动互不影响，原来的错误仍由调用方抛出。
# 设置只在启动时读，先放回再停，停止超时也不影响放回。
function Undo-PairChange($Pair, [scriptblock]$RestoreFiles, [scriptblock]$RestoreNetwork = {}) {
    Invoke-RecoveryStep "放回文件" $RestoreFiles
    Invoke-RecoveryStep "放回防火墙规则" $RestoreNetwork
    Invoke-RecoveryStep "停止事件推送服务" { Stop-PairEvents $Pair }
    Invoke-RecoveryStep "停止 API 服务" { Stop-PairApi $Pair }
    Invoke-RecoveryStep "停止桥" { Stop-PairBridge $Pair }
    Invoke-RecoveryStep "启动桥" { Start-PairBridge $Pair }
    Invoke-RecoveryStep "启动 API 服务" { Start-PairApi $Pair }
    Invoke-RecoveryStep "启动事件推送服务" { Start-PairEvents $Pair }
    if ($script:Unrecovered.Count -eq 0) { Write-Host "已放回原来的设置" }
}
