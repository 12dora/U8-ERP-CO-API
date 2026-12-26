#Requires -Version 5.1
# 在装桥的计算机上导出连接文件（*.u8co-connect），给另一台计算机上的 u8co-api setup 用。
# 文件里有共享密钥：只给当前账户、SYSTEM 和 Administrators 读；经安全渠道传给目标计算机，导入后两边都删除。
# -ClientAddress 把目标计算机的 IP 加进桥的 allowedClients（经 set-access.ps1，会重启服务）。
[CmdletBinding()]
param(
    [string]$OutFile = "",
    # 目标计算机的 IP（桥看到的来源地址），逗号分隔。不给则不改访问名单。
    [string[]]$ClientAddress = @(),
    # 目标计算机访问本机用的地址（IP 或主机名）。不给时按到目标计算机的路由取本机地址。
    [string]$BridgeHost = "",
    # 写进文件的账套，缺省为桥允许的全部账套。
    [string[]]$Accounts = @(),
    # 口令保护：-AskPassword 现场输入两次，-PasswordFile 读文件第一行（从标准输入读时写 -PasswordFile:-）。
    [switch]$AskPassword,
    [string]$PasswordFile = "",
    # 覆盖已有的文件。
    [switch]$Force,
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    [string]$U8Home = "C:\U8SOFT",
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII）。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$here = $PSScriptRoot
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "ConnectionFile.ps1")

function Read-BridgeFacts {
    if ([string]::IsNullOrWhiteSpace($script:BridgeRoot)) { $script:BridgeRoot = Get-DefaultRuntimeRoot }
    if (-not [System.IO.File]::Exists((Join-Path $script:BridgeRoot "config.json"))) { Stop-Script "invalid" ("本机未找到桥的配置：" + $script:BridgeRoot) }
    $cfg = Read-BridgeConfig $script:BridgeRoot
    $secretFile = Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot "secret.hex")
    $secret = ([System.IO.File]::ReadAllText($secretFile)).Trim()
    if ($secret -cnotmatch '^[0-9a-f]{64}$') { Stop-Script "invalid" "secret.hex 的内容必须是 64 位小写十六进制" }
    $exe = Join-Path $script:BridgeRoot "bin\u8co-bridge.exe"
    $version = ""
    if ([System.IO.File]::Exists($exe)) { $version = [string][System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion }
    return [pscustomobject]@{ Config = $cfg; Prefix = (Get-ListenPrefix $cfg); Secret = $secret; Version = $version }
}

# 账套名单：桥允许的账套，-Accounts 只能从中挑。
function Get-ExportAccounts($Config) {
    $allowed = @($Config.allowedAccounts | Where-Object { $_ })
    if ($allowed.Count -eq 0) { Stop-Script "invalid" "桥尚未允许任何账套，请先使用 set-access.ps1 -Accounts 开放" }
    $chosen = @(Split-List $Accounts | ForEach-Object { $_ })
    if ($chosen.Count -eq 0) { $chosen = $allowed }
    foreach ($item in $chosen) { if ($allowed -notcontains $item) { Stop-Script "invalid" ("账套 " + $item + " 不在桥允许的账套中") } }
    $readOnly = @($Config.readOnlyAccounts | Where-Object { $_ -and $chosen -contains $_ })
    return [pscustomobject]@{ All = [string[]]$chosen; ReadOnly = [string[]]$readOnly }
}

# 到 $Target 走哪个本机地址；UDP 连接只查路由，不发数据。
function Get-LocalAddressTo([string]$Target) {
    $ip = [System.Net.IPAddress]::Parse($Target)
    $client = [System.Net.Sockets.UdpClient]::new($ip.AddressFamily)
    try {
        $client.Connect($ip, 9)
        return ([System.Net.IPEndPoint]$client.Client.LocalEndPoint).Address.ToString()
    } finally { $client.Close() }
}

function Get-BridgeUrl([string]$Prefix, [string[]]$Clients) {
    $listen = [regex]::Match($Prefix, '^https?://(\[[^\]]+\]|[^:/]+)').Groups[1].Value
    if ($listen -in "127.0.0.1", "localhost", "[::1]") { Stop-Script "invalid" ("桥仅监听本机地址（" + $Prefix + "），其他计算机无法连接，请按 install.ps1 的 -ListenHost 重新安装") }
    $name = $BridgeHost.Trim()
    if ($name -eq "" -and $listen -notin "+", "*", "0.0.0.0", "[::]") { $name = $listen }
    if ($name -eq "" -and $Clients.Count -gt 0) { $name = Get-LocalAddressTo $Clients[0] }
    if ($name -eq "") { Stop-Script "invalid" "请使用 -BridgeHost 指定目标计算机访问本机的地址，或使用 -ClientAddress 指定目标计算机的 IP" }
    if ($name.Contains(":") -and -not $name.StartsWith("[")) { $name = "[" + $name + "]" }
    return ("http://" + $name + ":" + (Get-PortFromPrefix $Prefix) + "/u8co")
}

# 访问名单的写入、防火墙和重启都归 set-access.ps1，这里只算出新名单。
function Add-BridgeClients($Config, [string[]]$Added) {
    $list = @(Get-ClientList $Config | ForEach-Object { $_ })
    $missing = @($Added | Where-Object { $list -notcontains $_ })
    if ($missing.Count -eq 0) { return $list }
    $list += $missing
    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $here "set-access.ps1"),
        "-BridgeClients", ($list -join ","), "-BridgeRoot", $script:BridgeRoot, "-BridgeServiceName", $BridgeServiceName,
        "-ServiceName", $ServiceName, "-U8Home", $U8Home, "-Json")
    # 桥不在缺省目录又没给 -Root 时，缺省目录下的是另一套 API 服务，不去动它。
    $apiRoot = $Root
    if ($apiRoot -eq "" -and $script:BridgeRoot.TrimEnd("\") -ne (Get-DefaultRuntimeRoot)) { $apiRoot = "none" }
    if ($apiRoot -ne "") { $arguments += @("-Root", $apiRoot) }
    $run = Invoke-Captured (Get-Process -Id $PID).Path $arguments
    if ($run.Out.Length -eq 0) { Stop-Script "failed" ("改访问名单失败：" + $run.Err) }
    $answer = ConvertFrom-LastLine $run.Out
    if (-not $answer.ok) { Stop-Script "failed" ("改访问名单失败：" + $answer.error.message) }
    return $list
}

function ConvertFrom-Secure([securestring]$Value) {
    $pointer = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try { return [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
}

function Get-ExportPassword {
    if ($AskPassword -and $PasswordFile -ne "") { Stop-Script "invalid" "-AskPassword 和 -PasswordFile 仅可使用一项" }
    if ($PasswordFile -ne "") {
        $line = Read-PasswordLine $PasswordFile
        if ($line -eq "") { Stop-Script "invalid" "口令文件或标准输入的第一行为空" }
        return $line
    }
    if (-not $AskPassword) { return "" }
    $first = ConvertFrom-Secure (Read-Host "连接文件口令" -AsSecureString)
    if ($first -eq "" -or $first -cne (ConvertFrom-Secure (Read-Host "再输入一次" -AsSecureString))) { Stop-Script "invalid" "口令为空或两次输入不一致" }
    return $first
}

function Get-OutputPath {
    $path = $OutFile
    if ($path -eq "") { $path = "u8co.u8co-connect" }
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path)
    if ((Test-Path -LiteralPath $path) -and -not $Force) { Stop-Script "invalid" ("文件已存在，如需覆盖请加 -Force：" + $path) }
    return $path
}

function Export-Connection {
    if (-not (Test-Elevated)) { Stop-Script "not_admin" "请以管理员身份运行。" }
    Assert-PowerShell64
    $clients = @(Split-List $ClientAddress | ForEach-Object { $_ })
    foreach ($item in $clients) { if (-not (Test-ClientIp $item)) { Stop-Script "invalid" ("-ClientAddress 须填写 IP 地址：" + $item) } }
    $path = Get-OutputPath
    $facts = Read-BridgeFacts
    $accountList = Get-ExportAccounts $facts.Config
    $url = Get-BridgeUrl $facts.Prefix $clients
    $password = Get-ExportPassword
    $allowed = @(Add-BridgeClients $facts.Config $clients)
    if (@($allowed | Where-Object { $_ -and $_ -ne "127.0.0.1" -and $_ -ne "::1" }).Count -eq 0) {
        Write-Warn "桥的 allowedClients 中无其他计算机，目标计算机将被拒绝：请使用 -ClientAddress 添加其 IP"
    }
    $connection = @{
        bridge_url = $url; secret = $facts.Secret; accounts = $accountList.All; read_only_accounts = $accountList.ReadOnly
        bridge_version = $facts.Version; created_at = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", [Globalization.CultureInfo]::InvariantCulture)
    }
    Write-PrivateText $path (ConvertTo-ConnectionContent $connection $password)
    if ($password -eq "") { Write-Warn "连接文件未受口令保护，获取该文件即可获得桥的共享密钥" }
    Write-Host ("已写入 " + $path)
    Write-Host "请经安全渠道传至目标计算机，导入（u8co-api setup --connect）后删除双方文件。"
    $script:Result["file"] = $path
    $script:Result["bridge_url"] = $url
    $script:Result["accounts"] = @($accountList.All)
    $script:Result["protected"] = ($password -ne "")
    $script:Result["clients"] = @($allowed)
}

Initialize-ScriptResult "export-connection" $BridgeServiceName
try {
    if ($PasswordFile -ne "" -and $PasswordFile -ne "-") { $PasswordFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PasswordFile) }
    Export-Connection
    Write-ScriptResult $Json
} catch {
    Write-Host ("错误: " + $_.Exception.Message)
    Complete-Failure $_ $Json
}
exit $script:ExitCode
