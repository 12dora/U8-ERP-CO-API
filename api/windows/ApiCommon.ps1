#Requires -Version 5.1
# API 服务的安装、卸载、改密钥、改访问范围脚本共用的函数。dot-source SafePath.ps1 和 InstallCommon.ps1 之后再加载。
# $script:RuntimeRoot 是 API 的运行目录；$script:BridgeRoot 是本机桥的运行目录，没有桥时为空串。

$script:ApiExeName = "u8co-api-service.exe"
$script:SumsName = "SHA256SUMS"
# -Root、-BridgeRoot 写 none：本机没有装这一侧，不按缺省目录去找（那里可能是另一套安装）。
$script:NotInstalled = "none"
$script:ApiAbsent = $false

function Get-DefaultApiRoot {
    return (Join-Path (Split-Path -Parent (Get-DefaultRuntimeRoot)) "api")
}

# 有本机桥时先按它的 config.json 决定保护哪个 U8 目录和盘（与桥的脚本同一套检查），再定 API 的运行目录。
function Initialize-ApiRoot([string]$ScriptDir, [string]$Root, [string]$BridgeRoot, [string]$U8Home, [bool]$Explicit) {
    $script:ApiAbsent = ($Root -eq $script:NotInstalled)
    $noBridge = ($BridgeRoot -eq $script:NotInstalled)
    if ([string]::IsNullOrWhiteSpace($Root) -or $script:ApiAbsent) { $Root = Get-DefaultApiRoot }
    if ([string]::IsNullOrWhiteSpace($BridgeRoot) -or $noBridge) { $BridgeRoot = Get-DefaultRuntimeRoot }
    $bridge = Resolve-DriveDir $BridgeRoot "桥的运行目录"
    $api = Resolve-DriveDir $Root "运行目录"
    if ((Test-PathWithin $api $bridge) -or (Test-PathWithin $bridge $api)) { Stop-Script "invalid" "API 与桥的运行目录不能相同或互相包含" }
    $script:BridgeRoot = ""
    if (-not $noBridge -and [System.IO.File]::Exists((Join-Path $bridge "config.json"))) {
        Initialize-BridgeStaging $ScriptDir $bridge $U8Home $Explicit
        $script:BridgeRoot = $bridge
        Set-RuntimeRoot $api
    } else {
        Initialize-Staging $ScriptDir $api $U8Home
    }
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

# 服务 SID 由服务名算出：S-1-5-80 加「大写服务名的 UTF-16LE 的 SHA-1」按小端分成的五个数。不依赖服务已登记，也不依赖系统语言。
function Get-ServiceSid([string]$Name) {
    $sha = [System.Security.Cryptography.SHA1]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::Unicode.GetBytes($Name.ToUpperInvariant())) } finally { $sha.Dispose() }
    $parts = @(0, 4, 8, 12, 16 | ForEach-Object { [System.BitConverter]::ToUInt32($hash, $_) })
    return ("S-1-5-80-" + ($parts -join "-"))
}

# ---- 目录与权限 ----

# 只给 SYSTEM、Administrators 完全控制，服务账户 $Right（RX、R 或 M）；子项继承。
function Set-DirAccess([string]$Dir, [string]$ServiceSid, [string]$Right) {
    [void][System.IO.Directory]::CreateDirectory($Dir)
    # 不用 icacls：服务登记之前，Windows Server 2012 R2 的 icacls 认不出它的 SID（No mapping between account names and security IDs）。
    $names = @{ R = "Read"; RX = "ReadAndExecute"; M = "Modify" }
    $grants = @{ "S-1-5-18" = "FullControl"; "S-1-5-32-544" = "FullControl"; $ServiceSid = $names[$Right] }
    Set-Acl -LiteralPath $Dir -AclObject (New-ClosedAcl $grants $true)
}

# 目录里的文件一律改为继承目录的权限（移动进来的文件会带着原来的权限），所有者改为 Administrators。
function Reset-FileAccess([string]$Dir) {
    foreach ($file in [System.IO.Directory]::GetFiles($Dir)) {
        & icacls.exe $file /reset | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ("icacls 授权失败 " + $file) }
    }
    Set-AdminOwner $Dir
}

# 只删运行目录下的程序目录这几个名字；里面有重解析点时拒绝。
function Remove-AppDir([string]$Name) {
    if (@("app", "app.new", "app.old") -cnotcontains $Name) { throw ("拒绝删除 " + $Name) }
    $dir = Get-RuntimePath $Name
    if (-not [System.IO.Directory]::Exists($dir)) { return }
    Assert-NoReparse $dir
    foreach ($entry in [System.IO.Directory]::GetFileSystemEntries($dir, "*", [System.IO.SearchOption]::AllDirectories)) { Assert-NoReparse $entry }
    [System.IO.Directory]::Delete($dir, $true)
}

# 服务停止后程序文件可能还被占用片刻（进程收尾、杀毒软件），重试 20 秒。
function Move-AppDir([string]$From, [string]$To) {
    $source = Get-RuntimePath $From
    $target = Get-RuntimePath $To
    for ($i = 0; ; $i++) {
        try {
            [System.IO.Directory]::Move($source, $target)
            return
        } catch [System.IO.IOException] {
            if ($i -ge 20) { throw }
            Start-Sleep -Seconds 1
        }
    }
}

# 执行运行目录里的程序、按其中的内容改服务之前，先核对它的上级和其中对象的所有者。
function Assert-ApiTree([string]$ServiceName) {
    Assert-SafeAncestors $script:RuntimeRoot
    Assert-ExistingOwners $script:RuntimeRoot @(Get-ServiceSid $ServiceName)
}

# ---- 离线包 ----

function Get-FileSha256([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try { return [System.BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "").ToLowerInvariant() }
    finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}

# 每行「SHA-256、两个空格、用 / 分隔的相对路径」，按路径排序；不含清单自己。
function Get-PayloadSums([string]$Dir) {
    $base = [System.IO.Path]::GetFullPath($Dir).TrimEnd("\", "/")
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($file in [System.IO.Directory]::GetFiles($base, "*", [System.IO.SearchOption]::AllDirectories)) {
        $name = $file.Substring($base.Length + 1).Replace("\", "/")
        if ($name -cne $script:SumsName) { $names.Add($name) }
    }
    $names.Sort([System.StringComparer]::Ordinal)
    return @($names | ForEach-Object { (Get-FileSha256 (Join-Path $base $_)) + "  " + $_ })
}

function Read-PayloadSums([string]$Dir) {
    $path = Join-Path $Dir $script:SumsName
    if (-not [System.IO.File]::Exists($path)) { Stop-Script "invalid" ("离线包不完整，缺少 " + $path) }
    foreach ($line in [System.IO.File]::ReadAllLines($path)) {
        if ($line.Length -eq 0) { continue }
        $match = [regex]::Match($line, '^([0-9a-f]{64})  ([^\\:]+)$')
        $name = $match.Groups[2].Value
        if (-not $match.Success -or $name.StartsWith("/") -or @($name.Split("/")) -contains "..") { Stop-Script "invalid" "离线包的 SHA256SUMS 格式不对" }
        [pscustomobject]@{ Name = $name; Sum = $match.Groups[1].Value }
    }
}

# 只复制清单里的文件，逐个核对复制后的内容。
function Copy-Payload([string]$From, [string]$To) {
    $items = @(Read-PayloadSums $From)
    if ($items.Count -eq 0) { Stop-Script "invalid" "离线包是空的" }
    foreach ($item in $items) {
        $source = Join-Path $From $item.Name
        $target = Assert-UnderRoot $To (Join-Path $To $item.Name)
        if (-not [System.IO.File]::Exists($source)) { Stop-Script "invalid" ("离线包缺少 " + $item.Name) }
        [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($target))
        [System.IO.File]::Copy($source, $target, $true)
        [System.IO.File]::SetAttributes($target, [System.IO.FileAttributes]::Normal)
        if ((Get-FileSha256 $target) -cne $item.Sum) { Stop-Script "invalid" ("离线包的文件校验不符：" + $item.Name) }
    }
    [System.IO.File]::Copy((Join-Path $From $script:SumsName), (Join-Path $To $script:SumsName), $true)
    Write-Host ("已复制程序文件 " + $items.Count + " 个")
}

# ---- 宿主程序与设置（api.env 只经宿主程序读写）----

function Invoke-ApiHost([string]$AppName, [string[]]$Arguments, [string]$InputText = "", [switch]$Utf8) {
    $exe = Get-RuntimePath ($AppName + "\" + $script:ApiExeName)
    return (Invoke-Captured $exe (@("--root", $script:RuntimeRoot) + $Arguments) $InputText -Utf8:$Utf8)
}

function Assert-HostOk($Run, [string]$What) {
    if ($Run.Code -eq 0) { return }
    $detail = $Run.Err
    if ($detail.Length -eq 0) { $detail = "退出码 " + $Run.Code }
    throw ($What + "失败：" + $detail)
}

function Get-ApiSettings([string]$AppName = "app") {
    $run = Invoke-ApiHost $AppName @("--get-settings")
    Assert-HostOk $run "读 api.env "
    return (ConvertFrom-LastLine $run.Out)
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

function Write-ServiceLogTail {
    $path = Get-RuntimePath ("logs\service-" + (Get-Date -Format "yyyyMMdd") + ".log")
    if (-not [System.IO.File]::Exists($path)) { return }
    Write-Host ("服务日志最后 20 行（" + $path + "）：")
    Get-Content -LiteralPath $path -Encoding UTF8 -Tail 20 | ForEach-Object { Write-Host ("  " + $_) }
}

function Wait-ApiHealth([string]$Name) {
    for ($i = 0; $i -lt 30; $i++) {
        if ((Get-Service -Name $Name).Status -ne "Running") { break }
        if ((Invoke-ApiHost "app" @("--health")).Code -eq 0) {
            Write-Host "API 健康检查通过"
            return
        }
        Start-Sleep -Seconds 1
    }
    Write-ServiceLogTail
    throw "API 健康检查失败，原因见服务日志"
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

# ---- 桥与 API 一起改（换密钥、改访问范围）----

# 确认要改的服务都是自己的，记下各自是否在运行。先停 API 再停桥，先启动桥再启动 API。
function New-ServicePair([bool]$Bridge, [bool]$Api, [string]$BridgeName, [string]$ApiName) {
    Assert-ServicePair $Bridge $Api $BridgeName $ApiName
    return [pscustomobject]@{
        Bridge = $Bridge; BridgeName = $BridgeName; BridgeRuns = ($Bridge -and (Get-Service -Name $BridgeName).Status -eq "Running")
        Api = $Api; ApiName = $ApiName; ApiRuns = ($Api -and (Get-Service -Name $ApiName).Status -eq "Running")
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

function Stop-ServicePair($Pair) {
    if ($Pair.Api) { [void](Stop-ApiService $Pair.ApiName) }
    # 桥停止时最多等在途的 U8 调用约 90 秒。
    if ($Pair.Bridge) { [void](Stop-ServiceIfRunning $Pair.BridgeName 130) }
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

function Start-ServicePair($Pair) {
    Start-PairBridge $Pair
    Start-PairApi $Pair
}

# 放回原样的一步：出错时记下来，其余各步照做。
function Invoke-RecoveryStep([string]$What, [scriptblock]$Step) {
    try { & $Step } catch {
        $script:Unrecovered += ($What + "：" + $_.Exception.Message)
        Write-Host ("警告: " + $What + "没有成功：" + $_.Exception.Message)
    }
}

# 失败后放回原样，再重启。放回文件、放回防火墙规则、启动服务互不影响，原来的错误仍由调用方抛出。
# 设置只在启动时读，先放回再停，停止超时也不影响放回。
function Undo-PairChange($Pair, [scriptblock]$RestoreFiles, [scriptblock]$RestoreNetwork = {}) {
    Invoke-RecoveryStep "放回文件" $RestoreFiles
    Invoke-RecoveryStep "放回防火墙规则" $RestoreNetwork
    Invoke-RecoveryStep "停止服务" { Stop-ServicePair $Pair }
    Invoke-RecoveryStep "启动桥" { Start-PairBridge $Pair }
    Invoke-RecoveryStep "启动 API 服务" { Start-PairApi $Pair }
    if ($script:Unrecovered.Count -eq 0) { Write-Host "已放回原来的设置" }
}
