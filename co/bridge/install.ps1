#Requires -Version 5.1
# 安装或更新桥服务。以管理员身份在 U8 应用服务器上运行，先运行 build.ps1。
# 站点相关的值都从参数来，脚本里没有内置的服务器地址、账套或来源 IP。
# 首次安装（运行目录里还没有 config.json）必须给 -U8Server 和 -AllowedClients。
# -AllowedAccounts 不给就是空名单：服务能启动，但所有账套的请求都会被拒绝。
# config.json 已存在时不覆盖，写配置用的参数不生效（会逐个提示）。要改配置就直接编辑 config.json，再重跑本脚本。
[CmdletBinding()]
param(
    # 运行目录：程序、config.json、secret.hex、日志。缺省 %ProgramData%\U8Co\u8co。
    [string]$Root = "",
    # 服务名。防火墙规则同名（分组 U8Co），显示名为「U8 CO Bridge (服务名)」。已有同名服务必须是本运行目录的桥。
    [string]$ServiceName = "u8co",
    # U8 应用服务器（U8 登录时填的服务器名或 IP）。首次安装必填。
    [string]$U8Server = "",
    # 允许调用桥的来源 IP，逗号分隔。首次安装必填；同时用作防火墙规则的远程地址。
    [string[]]$AllowedClients = @(),
    # 允许登录的账套号（3 位数字），逗号分隔。缺省为空，拒绝所有账套。
    [string[]]$AllowedAccounts = @(),
    # 测试账套（3 位数字），逗号分隔，写进 testAccounts。缺省为空。只写测试账套。
    # 第二级写入（月末结账、存货核算、期初等）要同时给 -EnableReplicatedWrites 才对这些账套开放。
    [string[]]$TestAccounts = @(),
    # 监听端口和主机部分，组成 listenPrefix = http://<ListenHost>:<Port>/u8co/。
    [ValidateRange(1, 65535)][int]$Port = 18089,
    [string]$ListenHost = "+",
    # U8 安装目录。桥只从这里读程序集和 EAI 字段表；安装脚本拒绝在这里（以及它所在的非系统盘）写文件。
    # 已有 config.json 时以其中的 u8Home 为准，不给本参数即可；给了不一致的值会拒绝。
    [string]$U8Home = "C:\U8SOFT",
    # 写入 mobilePush=true：经本服务审批时推送 U8 移动审批（友空间）。不给就是 false，不推送。
    [switch]$MobilePush,
    # 写入 enableReplicatedWrites=true：打开第二级写入总开关，仍只对 testAccounts 开放。不给就不写这个键（等同 false）。
    [switch]$EnableReplicatedWrites,
    # 只核对参数和本机环境，不改任何东西；结果的 JSON 形状与安装时相同。
    [switch]$ValidateOnly,
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII），供安装程序和管理工具读取。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$ProgressPreference = "SilentlyContinue"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
Set-Location -LiteralPath $here
$common = Split-Path -Parent $here
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
Initialize-ScriptResult "install" $ServiceName
try {
    Initialize-BridgeStaging $here $Root $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
$RuntimeDir = $script:RuntimeRoot
# 只在写新 config.json 时用到的参数。config.json 已存在时逐个提示未生效。
$ConfigKeysParams = @("U8Server", "AllowedClients", "AllowedAccounts", "TestAccounts", "Port", "ListenHost", "U8Home", "MobilePush", "EnableReplicatedWrites")
$script:BoundKeys = @($PSBoundParameters.Keys)
$BridgeFiles = @("u8co-bridge.exe", "u8co-bridge.exe.config")

function Write-Rollback {
    Write-Host "回滚：以管理员运行 uninstall.ps1（-Root、-ServiceName 与安装时相同）"
    Write-Host ("  或：Stop-Service " + $ServiceName + "; sc.exe delete " + $ServiceName)
    Write-Host "  netsh http delete urlacl url=<config.json 中的 listenPrefix>"
    Write-Host ("  Remove-NetFirewallRule -Name '" + $ServiceName + "'（分组 " + $FirewallGroup + "）")
    Write-Host "  config.json 与 secret.hex 默认保留，避免调用方的密钥对不上"
}

function Ensure-Layout {
    Lock-U8CoRoot
    [void][System.IO.Directory]::CreateDirectory((Get-RuntimePath "bin"))
    [void][System.IO.Directory]::CreateDirectory((Get-RuntimePath "logs"))
}

function Get-BuiltFile([string]$Name) {
    $src = Assert-UnderStaging (Join-Path $here ("out\" + $Name))
    if (-not [System.IO.File]::Exists($src)) { throw "请先运行 build.ps1" }
    return $src
}

function Copy-BridgeFile([string]$Name) {
    [System.IO.File]::Copy((Get-BuiltFile $Name), (Get-RuntimePath ("bin\" + $Name)), $true)
    Write-Host ("已复制 " + $Name)
}

function Assert-SiteParams([string[]]$Clients, [string[]]$Accounts) {
    if ([string]::IsNullOrWhiteSpace($U8Server)) { throw "首次安装必须给 -U8Server（U8 应用服务器的计算机名或 IP）" }
    if ($U8Server -match '[\s"'';<>&|]') { throw "-U8Server 不能含空白、引号、分号等字符" }
    if ($Clients.Count -eq 0) { throw "首次安装必须给 -AllowedClients（允许调用桥的来源 IP，逗号分隔）" }
    foreach ($item in $Clients) {
        if (-not (Test-ClientIp $item)) { throw ("-AllowedClients 仅可填写单个 IP 的规范格式：" + $item) }
    }
    Assert-AccountCodes $Accounts "-AllowedAccounts"
    if ($ListenHost -notmatch '^(\+|\*|[A-Za-z0-9.\-]+)$') { throw "-ListenHost 仅可为 +、* 或主机名/IP" }
}

function New-ConfigJson([string[]]$Clients, [string[]]$Accounts, [string[]]$Tests) {
    $u8 = Resolve-DriveDir $U8Home "-U8Home"
    $cfg = [ordered]@{
        listenPrefix    = "http://" + $ListenHost + ":" + $Port + "/u8co/"
        u8Server        = $U8Server
        allowedAccounts = @($Accounts)
        testAccounts    = @($Tests)
        allowedClients  = @($Clients)
        u8Home          = $u8
        mobilePush      = [bool]$MobilePush
        writePermission = "enforce"
    }
    if ($EnableReplicatedWrites) { $cfg["enableReplicatedWrites"] = $true }
    return ($cfg | ConvertTo-Json -Depth 3)
}

function Write-IgnoredParams {
    foreach ($key in $ConfigKeysParams) {
        if ($script:BoundKeys -notcontains $key) { continue }
        Write-Warn ("config.json 已存在，参数 -" + $key + " 未写入；需要时直接编辑 config.json")
    }
}

# 首次安装写进 config.json 的名单，写之前核对。
function Get-SiteLists {
    $lists = [pscustomobject]@{ Clients = (Split-List $AllowedClients); Accounts = (Split-List $AllowedAccounts); Tests = (Split-List $TestAccounts) }
    Assert-SiteParams $lists.Clients $lists.Accounts
    Assert-AccountCodes $lists.Tests "-TestAccounts"
    return $lists
}

function Write-DefaultConfig {
    $path = Get-RuntimePath "config.json"
    if ([System.IO.File]::Exists($path)) {
        Write-Host "config.json 已存在，未覆盖"
        Write-IgnoredParams
        return
    }
    $site = Get-SiteLists
    $accounts = $site.Accounts
    $tests = $site.Tests
    $json = New-ConfigJson $site.Clients $accounts $tests
    $utf8 = New-Object System.Text.UTF8Encoding $false
    [System.IO.File]::WriteAllText($path, $json.Trim() + "`r`n", $utf8)
    Write-Host "已写入 config.json"
    if ($accounts.Count -eq 0) { Write-Warn "allowedAccounts 为空，所有账套的请求将被拒绝。需要时请编辑 config.json 后重新运行本脚本" }
    if ($tests.Count -gt 0 -and -not $EnableReplicatedWrites) {
        Write-Host "提示: 未指定 -EnableReplicatedWrites，第二级写入一律 403 feature_disabled；需要时请在 config.json 中设 enableReplicatedWrites 为 true 后重新运行本脚本"
    }
}

function Write-SecretHex {
    $final = Get-RuntimePath "secret.hex"
    if ([System.IO.File]::Exists($final)) {
        Write-Host "secret.hex 已存在，未改内容"
        return
    }
    Write-SecretFile $script:RuntimeRoot $final (New-SecretHex)
    Write-Host "已生成 secret.hex"
}

function Lock-RuntimeFile([string]$Name) {
    $path = Get-RuntimePath $Name
    if (-not [System.IO.File]::Exists($path)) { return }
    & icacls.exe $path /inheritance:r /grant:r "*S-1-5-18:(F)" "*S-1-5-32-544:(F)"
    if ($LASTEXITCODE -ne 0) { throw "权限设置失败" }
}

function Get-BinaryPath {
    $exe = Get-RuntimePath "bin\u8co-bridge.exe"
    return ('"' + $exe + '" --root "' + $RuntimeDir + '" --service-name ' + $ServiceName)
}

function Get-ServiceText {
    return @{
        Display     = "U8 CO Bridge (" + $ServiceName + ")"
        Description = "U8 CO 桥：审批流与单据读写。账套不在 allowedAccounts 内不会登录 U8。"
    }
}

function Install-BridgeService {
    $text = Get-ServiceText
    # 再核对一次：前面各步之间服务可能被别人登记或改过。
    $exists = Assert-BridgeService $ServiceName
    Set-ServiceEntry $ServiceName (Get-BinaryPath) "LocalSystem" $text $exists
    # 「登录状态不是 0」自愈的第二步要求第一条是重启（WedgedRestart.FailureMode）。
    Set-ServiceFailure $ServiceName
    Write-Host ("服务 " + $ServiceName + " 已登记")
}

function Invoke-CheckConfig {
    $exe = Get-RuntimePath "bin\u8co-bridge.exe"
    & $exe --check-config --root $RuntimeDir --service-name $ServiceName
    if ($LASTEXITCODE -ne 0) { throw "配置检查失败" }
}

# COM 签名自检：只读注册表和类型库，核对桥调用的 U8 组件成员签名。结果只打印，不影响安装结果。
function Invoke-SignatureCheck {
    $exe = Get-RuntimePath "bin\u8co-bridge.exe"
    try {
        $text = (& $exe --check-signatures | Out-String)
        $report = $text | ConvertFrom-Json
        Write-Host ("签名自检: " + [string]$report.summary)
        $script:Result["signature"] = [string]$report.summary
        if ($null -eq $report.features) { return }
        foreach ($prop in $report.features.PSObject.Properties) {
            if ($prop.Value.status -eq "ok") { continue }
            Write-Host ("  " + $prop.Name + ": " + [string]$prop.Value.status)
        }
    } catch {
        Write-Warn ("签名自检未完成：" + $_.Exception.Message)
    }
}

# -ValidateOnly：同名服务、编译好的程序、首次安装的站点参数或现有配置。
function Test-InstallParams {
    [void](Assert-BridgeService $ServiceName)
    foreach ($name in $BridgeFiles) { [void](Get-BuiltFile $name) }
    if (-not [System.IO.File]::Exists((Get-RuntimePath "config.json"))) {
        [void](Get-SiteLists)
        return
    }
    Write-IgnoredParams
    [void](Get-ListenPrefix (Read-BridgeConfig $script:RuntimeRoot))
}

function Install-Bridge {
    Write-Rollback
    # 停、改、删服务之前，先确认同名服务（若已存在）就是这个运行目录的桥。
    $ownService = Assert-BridgeService $ServiceName
    $programs = @()
    if ($ownService) { $programs = @(Save-FileState $script:RuntimeRoot @($BridgeFiles | ForEach-Object { "bin\" + $_ })) }
    $wasRunning = Stop-ServiceIfRunning $ServiceName 30
    if ($wasRunning) { Write-Host "已停止服务以便更新程序" }
    try {
        Update-Bridge $ownService
    } catch {
        $problem = $_
        if ($wasRunning) { Restore-Bridge $programs }
        throw $problem
    }
}

# 更新没有成功：换回原来的程序并重新启动，不让原来能用的桥停着。
function Restore-Bridge($Programs) {
    try {
        [void](Stop-ServiceIfRunning $ServiceName 30)
        Restore-FileState $Programs
        Start-ServiceAndWait $ServiceName 20
        Write-Host "已恢复原程序并重新启动"
    } catch {
        Write-Warn ("恢复原程序失败：" + $_.Exception.Message)
    }
}

function Update-Bridge([bool]$Own) {
    Ensure-Layout
    foreach ($name in $BridgeFiles) { Copy-BridgeFile $name }
    Write-DefaultConfig
    Write-SecretHex
    foreach ($name in @("config.json", "secret.hex", "sql.json")) { Lock-RuntimeFile $name }
    Set-RootOwner
    $cfg = Read-BridgeConfig $script:RuntimeRoot
    $prefix = Get-ListenPrefix $cfg
    Invoke-CheckConfig
    Add-UrlAcl $prefix
    $clients = Get-ClientList $cfg
    Sync-Firewall $ServiceName (Get-PortFromPrefix $prefix) $clients $Own
    Install-BridgeService
    Start-ServiceAndWait $ServiceName 20
    Wait-BridgeHealth $prefix
    Invoke-SignatureCheck
    $script:Result["listen_prefix"] = $prefix
    $script:Result["clients"] = @($clients)
    Write-Host ("完成。运行目录 " + $RuntimeDir + "，服务 " + $ServiceName + "，防火墙来源 " + ($clients -join ","))
}

if ($ValidateOnly) { Invoke-LoggedScript $ServiceName "" { Test-InstallParams } $Json }
else { Invoke-LoggedScript $ServiceName "u8co-install-" { Install-Bridge } $Json }
exit $script:ExitCode
