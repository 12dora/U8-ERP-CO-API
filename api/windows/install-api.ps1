#Requires -Version 5.1
# 安装或更新 API 服务（Windows 服务方式，不需要另装 Python，安装时不下载）。以管理员身份运行，先准备好离线包（build-payload.ps1）。
# 桥可以在本机，也可以在另一台计算机（给 -BridgeUrl 和 -BridgeSecretFile）。
# 设置写在 <Root>\config\api.env，只在文件不存在时写；要改就编辑它再重跑本脚本，或用 set-access.ps1。
[CmdletBinding()]
param(
    # 运行目录：程序、设置、密钥、数据、日志。缺省 %ProgramData%\U8Co\api。
    [string]$Root = "",
    # 服务名。防火墙规则同名（分组 U8Co）；登录账户为 NT SERVICE\<服务名>。
    [string]$ServiceName = "u8co-api",
    [ValidateRange(1, 65535)][int]$Port = 18090,
    # 离线包目录，缺省为脚本目录下的 out\payload。
    [string]$Payload = "",
    # 本机桥的运行目录。有桥时桥地址、共享密钥、账套名单都从这里取。
    [string]$BridgeRoot = "",
    # 桥在另一台计算机时给出，形如 http://192.0.2.10:18089/u8co。
    [string]$BridgeUrl = "",
    # 桥的共享密钥所在文件；- 为标准输入的第一行。
    [string]$BridgeSecretFile = "",
    # 允许的账套和其中只读的账套（3 位数字），逗号分隔。
    [string[]]$AllowedAccounts = @(),
    [string[]]$ReadOnlyAccounts = @(),
    # 127.0.0.1 只供本机调用；0.0.0.0 供其他计算机调用，必须同时配置 HTTPS 证书。
    [ValidateSet("127.0.0.1", "0.0.0.0")][string]$ListenAddress = "127.0.0.1",
    # 防火墙放行的来源 IP，逗号分隔。重跑时不给则保留现有规则。
    [string[]]$AllowedClients = @(),
    # HTTPS 证书：PEM 证书加私钥，或一个 PFX。重跑时给出即替换（续期）。
    [string]$TlsCertFile = "",
    [string]$TlsKeyFile = "",
    [string]$TlsKeyPasswordFile = "",
    [string]$TlsPfx = "",
    # PFX 口令所在文件；- 为标准输入的第一行。
    [string]$TlsPfxPasswordFile = "",
    # 第一个调用方密钥，只在还没有任何密钥时创建。账套为 all 或名单；权限取自 read、write、mgmt。
    [string]$KeyName = "",
    [string[]]$KeyAccounts = @(),
    [string[]]$KeyPermissions = @("read"),
    # U8 安装目录：脚本拒绝写这里以及它所在的非系统盘。有本机桥时以桥的 config.json 为准。
    [string]$U8Home = "C:\U8SOFT",
    # 只核对参数和本机环境，不改任何东西；结果的 JSON 形状与安装时相同。
    [switch]$ValidateOnly,
    # 只和 -ValidateOnly 一起用：本机的桥随后才安装，现在不读它的地址、账套和密钥。
    [switch]$BridgeLater,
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
# 只在写新 api.env 时用到的参数。
$SettingParams = @("Port", "BridgeUrl", "BridgeSecretFile", "AllowedAccounts", "ReadOnlyAccounts", "ListenAddress")
$script:AppMoved = $false
$script:Installed = $false

function Assert-WindowsVersion {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    $version = [version]$os.Version
    if ([Environment]::Is64BitOperatingSystem -and $version -ge [version]"6.3") { return }
    Stop-Script "unsupported_windows" ("API 服务需要 64 位 Windows Server 2012 R2、Windows 8.1 或更新的系统，本机版本 " + $os.Version)
}

function Assert-TlsParams {
    if (($TlsCertFile -ne "") -ne ($TlsKeyFile -ne "")) { Stop-Script "invalid" "-TlsCertFile 和 -TlsKeyFile 要一起给" }
    if ($TlsPfx -ne "" -and $TlsCertFile -ne "") { Stop-Script "invalid" "-TlsPfx 和 -TlsCertFile 只能给一种" }
    if ($TlsPfxPasswordFile -eq "-" -and $BridgeSecretFile -eq "-") { Stop-Script "invalid" "标准输入只能给一项：-BridgeSecretFile 或 -TlsPfxPasswordFile" }
    foreach ($file in @($TlsCertFile, $TlsKeyFile, $TlsKeyPasswordFile, $TlsPfx, $TlsPfxPasswordFile)) {
        if ($file -ne "" -and $file -ne "-" -and -not [System.IO.File]::Exists($file)) { Stop-Script "invalid" ("文件不存在：" + $file) }
    }
}

function Test-TlsGiven {
    return ($TlsCertFile -ne "" -or $TlsPfx -ne "")
}

function Assert-KeyParams {
    if ($KeyName -eq "") { return }
    # 与 caller_keys_file.py 的规则相同：先在这里挡住，不等服务装好才发现。
    if ($KeyName -cnotmatch '^[A-Za-z][A-Za-z0-9_-]{0,62}\z') { Stop-Script "invalid" "密钥名称必须以字母开头，只含字母、数字、下划线、连字符，最多 63 个字符" }
    $accounts = Split-List $KeyAccounts
    if ($accounts.Count -eq 0) { Stop-Script "invalid" "-KeyName 要和 -KeyAccounts 一起给" }
    if (($accounts -join ",") -cne "all") { Assert-AccountCodes $accounts "-KeyAccounts" }
    $allowed = @("read", "write", "mgmt")
    $given = Split-List $KeyPermissions
    if ($given.Count -eq 0 -or @($given | Where-Object { $allowed -cnotcontains $_ }).Count -gt 0) { Stop-Script "invalid" "-KeyPermissions 只能取 read、write、mgmt" }
}

# 没给 -BridgeUrl 时地址取自本机桥，没给的账套名单也取自它。
function Get-LocalBridgeSettings([string[]]$Allowed, [string[]]$ReadOnly) {
    if ($script:BridgeRoot -eq "") { Stop-Script "invalid" "本机没有找到桥。桥在另一台计算机时给 -BridgeUrl 和 -BridgeSecretFile；桥在本机的其他目录时给 -BridgeRoot" }
    $cfg = Read-BridgeConfig $script:BridgeRoot
    if ($script:Bound -notcontains "AllowedAccounts") { $Allowed = @($cfg.allowedAccounts | Where-Object { $_ }) }
    if ($script:Bound -notcontains "ReadOnlyAccounts") { $ReadOnly = @($cfg.readOnlyAccounts | Where-Object { $_ -and $Allowed -contains $_ }) }
    if ((Get-ClientList $cfg) -notcontains "127.0.0.1") { Write-Warn "桥没有允许本机 127.0.0.1 调用。用 set-access.ps1 -BridgeClients 把它加进去" }
    return [ordered]@{ Url = (Get-LocalBridgeUrl (Get-ListenPrefix $cfg)).TrimEnd("/"); Accounts = @($Allowed); ReadOnly = @($ReadOnly) }
}

function Assert-NewAccounts([string[]]$Allowed, [string[]]$ReadOnly) {
    Assert-AccountCodes $Allowed "-AllowedAccounts"
    Assert-AccountCodes $ReadOnly "-ReadOnlyAccounts"
    foreach ($item in $ReadOnly) { if ($Allowed -notcontains $item) { Stop-Script "invalid" ("只读账套 " + $item + " 不在允许的账套里") } }
}

# 新设置的内容。
function Get-NewSettings {
    $new = [ordered]@{ Url = $BridgeUrl; Accounts = (Split-List $AllowedAccounts); ReadOnly = (Split-List $ReadOnlyAccounts) }
    if ($BridgeUrl -eq "") { $new = Get-LocalBridgeSettings $new.Accounts $new.ReadOnly }
    $new.Url = $new.Url.TrimEnd("/")
    if (-not (Test-BridgeUrl $new.Url)) { Stop-Script "invalid" "-BridgeUrl 应形如 http://192.0.2.10:18089/u8co，端口在 1 到 65535 之间" }
    Assert-NewAccounts $new.Accounts $new.ReadOnly
    if ($new.Accounts.Count -eq 0) { Write-Warn "没有允许的账套，所有业务请求都会被拒绝" }
    return $new
}

function Get-EnvText($New) {
    $root = $script:RuntimeRoot
    $lines = @(
        "# API 服务的设置：一行一个 名称=值，值不加引号。名称见文档「配置参考」的「API 服务」。改后重启服务。",
        ("U8CO_API_HOST=" + $ListenAddress),
        ("U8CO_API_PORT=" + $Port),
        ("U8CO_BRIDGE_URL=" + $New.Url),
        ("U8CO_BRIDGE_SECRET_FILE=" + $root + "\config\bridge-secret.hex"),
        ("U8CO_ACCOUNTS=" + ($New.Accounts -join ",")),
        ("U8CO_READONLY_ACCOUNTS=" + ($New.ReadOnly -join ",")),
        ("U8CO_KEYS_FILE=" + $root + "\keys\caller-keys.json"),
        ("U8CO_TRUST_FILE=" + $root + "\config\u8co-trust.json"),
        "U8CO_AUDIT_LOG=off",
        ("U8CO_AUDIT_DIR=" + $root + "\logs\audit"),
        ("U8CO_STATS_DB=" + $root + "\data\stats.db")
    )
    return (($lines -join "`r`n") + "`r`n")
}

function Write-NewFile([string]$Name, [string]$Text) {
    $path = Get-RuntimePath $Name
    if ([System.IO.File]::Exists($path)) { return $false }
    [System.IO.File]::WriteAllText($path, $Text, (New-Object System.Text.UTF8Encoding $false))
    Write-Host ("已写入 " + $Name)
    return $true
}

function Write-Settings($New) {
    if ($null -eq $New) {
        Write-Host "api.env 已存在，未覆盖"
        foreach ($key in $SettingParams) {
            if ($script:Bound -contains $key) { Write-Warn ("api.env 已存在，参数 -" + $key + " 未写入") }
        }
        return
    }
    [void](Write-NewFile "config\api.env" (Get-EnvText $New))
}

function Copy-BridgeSecret([string]$Secret) {
    $path = Get-RuntimePath "config\bridge-secret.hex"
    if (-not [System.IO.File]::Exists($path)) {
        if ($Secret -eq "") { Stop-Script "invalid" "没有保存过桥的共享密钥，要给 -BridgeSecretFile" }
        Write-SecretFile $script:RuntimeRoot $path $Secret
        Write-Host "已保存桥的共享密钥"
        return
    }
    if ($Secret -ne "" -and [System.IO.File]::ReadAllText($path).Trim() -cne $Secret) { Write-Warn "桥的共享密钥与 API 保存的不同，未覆盖。用 rotate-secret.ps1 统一更换" }
}

# 首次安装必须取得密钥；重跑时有本机桥就顺带比对。
function Read-BridgeSecret([bool]$First) {
    if ($BridgeSecretFile -ne "") { return (Read-SecretInput $BridgeSecretFile) }
    if ($BridgeUrl -eq "" -and $script:BridgeRoot -ne "") { return (Read-SecretInput (Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot "secret.hex"))) }
    if ($First) { Stop-Script "invalid" "桥在另一台计算机时要给 -BridgeSecretFile" }
    return ""
}

function Set-Layout([string]$Sid) {
    Lock-RootDir @($Sid)
    Set-DirAccess (Get-RuntimePath "config") $Sid "R"
    Set-DirAccess (Get-RuntimePath "keys") $Sid "R"
    Set-DirAccess (Get-RuntimePath "data") $Sid "M"
    Set-DirAccess (Get-RuntimePath "logs") $Sid "M"
    [void][System.IO.Directory]::CreateDirectory((Get-RuntimePath "logs\audit"))
}

function Install-PemFiles {
    [System.IO.File]::Copy($TlsCertFile, (Get-RuntimePath "config\server.crt"), $true)
    [System.IO.File]::Copy($TlsKeyFile, (Get-RuntimePath "config\server.key"), $true)
    $password = Get-RuntimePath "config\server.key.pass"
    if ($TlsKeyPasswordFile -ne "") { [System.IO.File]::Copy($TlsKeyPasswordFile, $password, $true) }
    elseif ([System.IO.File]::Exists($password)) { [System.IO.File]::Delete($password) }
}

function Import-Pfx {
    $password = ""
    if ($TlsPfxPasswordFile -eq "-") { $password = $script:PfxPassword }
    elseif ($TlsPfxPasswordFile -ne "") { $password = Read-PasswordLine $TlsPfxPasswordFile }
    $arguments = @("--run", "tls", "import-pfx", $TlsPfx, "--cert", (Get-RuntimePath "config\server.crt"), "--key", (Get-RuntimePath "config\server.key"), "--password-file", "-")
    $run = Invoke-ApiHost "app" $arguments ($password + "`n") -Utf8
    Assert-HostOk $run "导入 PFX 证书"
    $old = Get-RuntimePath "config\server.key.pass"
    if ([System.IO.File]::Exists($old)) { [System.IO.File]::Delete($old) }
}

function Install-Tls {
    if (-not (Test-TlsGiven)) { return }
    if ($TlsPfx -ne "") { Import-Pfx } else { Install-PemFiles }
    $changes = [ordered]@{ U8CO_TLS_CERT_FILE = (Get-RuntimePath "config\server.crt"); U8CO_TLS_KEY_FILE = (Get-RuntimePath "config\server.key"); U8CO_TLS_KEY_PASSWORD_FILE = $null }
    if ([System.IO.File]::Exists((Get-RuntimePath "config\server.key.pass"))) { $changes["U8CO_TLS_KEY_PASSWORD_FILE"] = Get-RuntimePath "config\server.key.pass" }
    Set-ApiSettings $changes
    Write-Host "已安装 HTTPS 证书"
}

function Assert-PortFree([string]$ApiPort) {
    $used = @(Get-NetTCPConnection -State Listen -LocalPort ([int]$ApiPort) -ErrorAction SilentlyContinue)
    if ($used.Count -eq 0) { return }
    throw ("端口 " + $ApiPort + " 已被进程 " + $used[0].OwningProcess + " 占用。首次安装换一个 -Port；已安装的改 api.env 的 U8CO_API_PORT")
}

# 换上新程序。旧程序留到新版本健康检查通过，失败时换回来。
function Switch-App {
    Remove-AppDir "app.old"
    if ([System.IO.Directory]::Exists((Get-RuntimePath "app"))) {
        Move-AppDir "app" "app.old"
        $script:AppMoved = $true
    }
    Move-AppDir "app.new" "app"
}

# 装到一半失败：设置、密钥副本和证书放回原样（首次安装就是删掉，可以换参数重跑），
# 原来有服务的换回原程序和运行状态，原来没有的撤掉刚登记的服务和防火墙规则。
function Restore-App([bool]$Own) {
    Restore-FileState $script:SavedFiles
    if (-not $Own) {
        if (Assert-ApiService $ServiceName) {
            Remove-ServiceEntry $ServiceName $script:StopSeconds
            Remove-RuleOnUninstall $ServiceName $true
        }
        return
    }
    if ($script:AppMoved -and [System.IO.Directory]::Exists((Get-RuntimePath "app.old"))) {
        [void](Stop-ServiceIfRunning $ServiceName $script:StopSeconds)
        Remove-AppDir "app"
        Move-AppDir "app.old" "app"
        Write-Host "已换回原来的程序"
    }
    if ($script:WasRunning) { Start-ServiceAndWait $ServiceName 30 }
    else { [void](Stop-ServiceIfRunning $ServiceName $script:StopSeconds) }
}

function Register-ApiService {
    $exe = Get-RuntimePath ("app\" + $script:ApiExeName)
    $binPath = '"' + $exe + '" --root "' + $script:RuntimeRoot + '" --service-name ' + $ServiceName
    $text = @{ Display = "U8 CO API (" + $ServiceName + ")"; Description = "U8 CO 接口服务：校验调用方，转发给桥。" }
    # 再核对一次：前面各步之间服务可能被别人登记或改过。
    Set-ServiceEntry $ServiceName $binPath ("NT SERVICE\" + $ServiceName) $text (Assert-ApiService $ServiceName)
    & sc.exe sidtype $ServiceName unrestricted
    if ($LASTEXITCODE -ne 0) { throw "sc sidtype 失败" }
    Set-ServiceFailure $ServiceName
    Write-Host ("服务 " + $ServiceName + " 已登记")
}

function Update-Api([string]$Source, $New, [string]$Secret, [bool]$Own) {
    $sid = Get-ServiceSid $ServiceName
    Set-Layout $sid
    Remove-AppDir "app.new"
    Set-DirAccess (Get-RuntimePath "app.new") $sid "RX"
    Copy-Payload $Source (Get-RuntimePath "app.new")
    Set-AdminOwner (Get-RuntimePath "app.new")
    Write-Settings $New
    Copy-BridgeSecret $Secret
    [void](Write-NewFile "config\u8co-trust.json" "[]`r`n")
    [void](Write-NewFile "keys\caller-keys.json" "{`"version`": 1, `"keys`": []}`r`n")
    Switch-App
    Install-Tls
    Reset-FileAccess (Get-RuntimePath "config")
    Reset-FileAccess (Get-RuntimePath "keys")
    Assert-ApiConfig "配置检查"
    $settings = Get-ApiSettings
    if (-not (Test-LoopbackListen $settings) -and -not (Test-ApiTls $settings)) { Write-Warn "监听网络地址但没有 HTTPS 证书，密钥会明文传输；不开放防火墙端口" }
    Assert-PortFree (Get-ApiPort $settings)
    Register-ApiService
    Sync-ApiFirewall $ServiceName $settings ($script:Bound -contains "AllowedClients") (Split-List $AllowedClients) $Own
    Start-ServiceAndWait $ServiceName 30
    Wait-ApiHealth $ServiceName
}

function Assert-NetworkParams([bool]$First) {
    $clients = Split-List $AllowedClients
    Assert-ClientIps $clients "-AllowedClients"
    if (-not $First) { return }
    if ($ListenAddress -eq "0.0.0.0" -and -not (Test-TlsGiven)) { Stop-Script "invalid" "监听 0.0.0.0 必须同时给 HTTPS 证书（-TlsPfx 或 -TlsCertFile、-TlsKeyFile）" }
    if ($clients.Count -gt 0 -and $ListenAddress -eq "127.0.0.1") { Stop-Script "invalid" "-AllowedClients 要和 -ListenAddress 0.0.0.0 一起给" }
}

function Write-Rollback {
    Write-Host "回滚：以管理员运行 uninstall-api.ps1（-Root、-ServiceName 与安装时相同）；设置、密钥和数据保留"
}

function Assert-InstallParams([bool]$First) {
    if ($BridgeLater -and -not $ValidateOnly) { Stop-Script "invalid" "-BridgeLater 只和 -ValidateOnly 一起用" }
    Assert-WindowsVersion
    Assert-TlsParams
    Assert-KeyParams
    Assert-NetworkParams $First
}

function Get-PayloadDir {
    $source = $Payload
    if ($source -eq "") { $source = Join-Path $here "out\payload" }
    return [System.IO.Path]::GetFullPath($source)
}

# 安装程序在复制程序文件之前核对设置，那时还没有离线包。
function Test-PayloadPresent {
    $source = Get-PayloadDir
    if ($Payload -eq "" -and -not [System.IO.Directory]::Exists($source)) {
        Write-Warn "没有离线包，安装前先运行 build-payload.ps1"
        return
    }
    [void]@(Read-PayloadSums $source)
}

# 重跑时沿用的设置要能让服务启动，在停服务之前就核对；同时换证书时只不核对现有的证书。程序不完整、没有日志目录，
# 或缺少安装会补上的文件时，补好之后再检查，这里不作判断。
function Assert-KeptSettings([string]$Secret) {
    foreach ($name in @("app\$($script:ApiExeName)", "app\runtime\python.exe")) { if (-not [System.IO.File]::Exists((Get-RuntimePath $name))) { return } }
    if (-not [System.IO.Directory]::Exists((Get-RuntimePath "logs"))) { return }
    $made = @("config\u8co-trust.json", "keys\caller-keys.json")
    if ($Secret -ne "") { $made += "config\bridge-secret.hex" }
    foreach ($name in $made) { if (-not [System.IO.File]::Exists((Get-RuntimePath $name))) { return } }
    $options = @()
    if (Test-TlsGiven) { $options = @("--skip-tls") }
    Assert-ApiConfig "现有配置检查" $options
}

# -ValidateOnly：做与安装相同的核对，读得到的都读一遍。
function Test-InstallParams {
    $own = Assert-ApiService $ServiceName
    $first = -not (Test-ApiInstalled)
    Assert-InstallParams $first
    Test-PayloadPresent
    Assert-ApiTree $ServiceName
    [void](Find-OwnRule $ServiceName $own)
    if (-not $first) {
        $secret = ""
        if (-not $BridgeLater -or $BridgeSecretFile -ne "") { $secret = Read-BridgeSecret $false }
        Assert-KeptSettings $secret
        return
    }
    if ($BridgeLater) {
        Assert-NewAccounts (Split-List $AllowedAccounts) (Split-List $ReadOnlyAccounts)
    } else {
        [void](Get-NewSettings)
        [void](Read-BridgeSecret $true)
    }
    if (-not $own) { Assert-PortFree ([string]$Port) }
}

function Install-Api {
    Write-Rollback
    $own = Assert-ApiService $ServiceName
    $first = -not (Test-ApiInstalled)
    Assert-InstallParams $first
    $source = Get-PayloadDir
    $new = $null
    if ($first) { $new = Get-NewSettings }
    $secret = Read-BridgeSecret $first
    if ($TlsPfxPasswordFile -eq "-") { $script:PfxPassword = Read-PasswordLine "-" }
    $script:StopSeconds = 130
    Assert-ApiTree $ServiceName
    [void](Find-OwnRule $ServiceName $own)
    if (-not $first) { Assert-KeptSettings $secret }
    $script:SavedFiles = @(Save-FileState $script:RuntimeRoot @("config\api.env", "config\bridge-secret.hex", "config\server.crt", "config\server.key", "config\server.key.pass"))
    $script:WasRunning = $false
    if ($own) { $script:WasRunning = Stop-ApiService $ServiceName }
    try {
        Update-Api $source $new $secret $own
    } catch {
        $problem = $_
        Invoke-RecoveryStep "换回原来的程序" { Restore-App $own }
        throw $problem
    }
    Remove-AppDir "app.old"
    $script:Installed = $true
    Write-InstallResult $own
}

function Write-InstallResult([bool]$Upgraded) {
    $settings = Get-ApiSettings
    $version = (Get-Content -LiteralPath (Get-RuntimePath "app\version.json") -Encoding UTF8 -Raw | ConvertFrom-Json).version
    $script:Result["root"] = $script:RuntimeRoot
    $script:Result["version"] = $version
    $script:Result["url"] = Get-ApiUrl $settings
    $script:Result["bridge_url"] = [string]$settings.U8CO_BRIDGE_URL
    $script:Result["upgraded"] = $Upgraded
    Write-Host ("完成。版本 " + $version + "，运行目录 " + $script:RuntimeRoot + "，服务 " + $ServiceName + "，地址 " + $script:Result["url"])
}

# 日志关闭之后执行：密钥只在这里显示一次，不进日志。
function New-FirstKey {
    if ($KeyName -eq "" -or -not $script:Installed) { return }
    try {
        $listed = Invoke-ApiHost "app" @("--run", "keys", "list", "--json") -Utf8
        $current = ConvertFrom-LastLine $listed.Out
        if (-not $current.ok) { throw $current.error.message }
        if (@($current.keys).Count -gt 0) {
            Write-Warn "已有调用方密钥，未创建新的"
            return
        }
        $arguments = @("--run", "keys", "create", "--name", $KeyName, "--accounts", ((Split-List $KeyAccounts) -join ","))
        foreach ($item in (Split-List $KeyPermissions)) { $arguments += ("--" + $item) }
        $made = Invoke-ApiHost "app" ($arguments + "--json") -Utf8
        $created = ConvertFrom-LastLine $made.Out
        if (-not $created.ok) { throw $created.error.message }
        Reset-FileAccess (Get-RuntimePath "keys")
        $script:Result["key"] = $created.key
        $script:Result["token"] = [string]$created.token
        if (-not $Json) {
            Write-Host ("调用方密钥（" + $KeyName + "），只显示这一次，请立即保存：")
            Write-Host ("  " + $created.token)
        }
    } catch {
        $script:Result["key_error"] = [ordered]@{ code = "failed"; message = [string]$_.Exception.Message }
        $script:ExitCode = 3
        Write-Host ("错误: 服务已安装，但没有创建调用方密钥：" + $_.Exception.Message)
    }
}

Initialize-ScriptResult "install-api" $ServiceName
try {
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
    if ($script:ApiAbsent) { Stop-Script "invalid" "-Root 要给 API 服务的运行目录" }
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
if ($ValidateOnly) { Invoke-LoggedScript $ServiceName "" { Test-InstallParams } $Json }
else { Invoke-LoggedScript $ServiceName "u8co-api-install-" { Install-Api } $Json { New-FirstKey } }
exit $script:ExitCode
