#Requires -Version 5.1
# 连接文件导出（export-connection.ps1）与授权码（pair-connection.ps1）共用的函数。
# 先 dot-source SafePath.ps1、InstallCommon.ps1、ConnectionFile.ps1 之后再加载。

function Read-BridgeFacts([string]$BridgeRoot) {
    $root = $BridgeRoot
    if ([string]::IsNullOrWhiteSpace($root)) { $root = Get-DefaultRuntimeRoot }
    if (-not [System.IO.File]::Exists((Join-Path $root "config.json"))) {
        Stop-Script "invalid" ("未找到 U8 连接服务的配置：" + $root)
    }
    $cfg = Read-BridgeConfig $root
    $secretFile = Assert-UnderRoot $root (Join-Path $root "secret.hex")
    $secret = ([System.IO.File]::ReadAllText($secretFile)).Trim()
    if ($secret -cnotmatch '^[0-9a-f]{64}\z') {
        Stop-Script "invalid" "secret.hex 的内容须为 64 位小写十六进制"
    }
    $exe = Join-Path $root "bin\u8co-bridge.exe"
    $version = ""
    if ([System.IO.File]::Exists($exe)) {
        $version = [string][System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
    }
    return [pscustomobject]@{
        Root    = $root
        Config  = $cfg
        Prefix  = (Get-ListenPrefix $cfg)
        Secret  = $secret
        Version = $version
    }
}

# 账套名单：仅可从 U8 连接服务允许的账套中选择，留空表示全部。
function Get-ExportAccounts($Config, [string[]]$Accounts) {
    $allowed = @($Config.allowedAccounts | Where-Object { $_ })
    if ($allowed.Count -eq 0) {
        Stop-Script "invalid" "U8 连接服务尚未允许任何账套，请先使用 set-access.ps1 -Accounts 开放"
    }
    $chosen = @(Split-List $Accounts | ForEach-Object { $_ })
    if ($chosen.Count -eq 0) { $chosen = $allowed }
    foreach ($item in $chosen) {
        if ($allowed -notcontains $item) {
            Stop-Script "invalid" ("账套 " + $item + " 不在 U8 连接服务允许的账套中")
        }
    }
    $readOnly = @($Config.readOnlyAccounts | Where-Object { $_ -and $chosen -contains $_ })
    return [pscustomobject]@{ All = [string[]]$chosen; ReadOnly = [string[]]$readOnly }
}

# 查找到达 $Target 的本机路由地址；UDP Connect 仅查询路由表，不发送数据包。
function Get-LocalAddressTo([string]$Target) {
    $ip = [System.Net.IPAddress]::Parse($Target)
    $client = [System.Net.Sockets.UdpClient]::new($ip.AddressFamily)
    try {
        $client.Connect($ip, 9)
        return (ConvertTo-NormalizedIp ([System.Net.IPEndPoint]$client.Client.LocalEndPoint).Address)
    } finally {
        $client.Close()
    }
}

# IPv4 映射的 IPv6 地址（如 ::ffff:192.0.2.20）按 IPv4 规范化。
function ConvertTo-NormalizedIp([System.Net.IPAddress]$Address) {
    if ($null -eq $Address) { return "" }
    if ($Address.IsIPv4MappedToIPv6) { return $Address.MapToIPv4().ToString() }
    return $Address.ToString()
}

function Get-ListenHost([string]$Prefix) {
    return [regex]::Match($Prefix, '^https?://(\[[^\]]+\]|[^:/]+)').Groups[1].Value
}

function Test-LoopbackListenHost([string]$HostName) {
    if ([string]::IsNullOrWhiteSpace($HostName)) { return $false }
    $bare = $HostName.Trim()
    if ($bare.StartsWith("[") -and $bare.EndsWith("]")) {
        $bare = $bare.Substring(1, $bare.Length - 2)
    }
    if ($bare -ieq "localhost") { return $true }
    $ip = $null
    if ([System.Net.IPAddress]::TryParse($bare, [ref]$ip)) {
        if ($ip.IsIPv4MappedToIPv6) { $ip = $ip.MapToIPv4() }
        return [System.Net.IPAddress]::IsLoopback($ip)
    }
    return $false
}

function Test-WildcardListenHost([string]$HostName) {
    return ($HostName -in "+", "*", "0.0.0.0", "[::]")
}

function Format-HostPort([string]$HostName, [string]$Port) {
    $name = $HostName.Trim()
    if ($name.Contains(":") -and -not $name.StartsWith("[")) {
        $name = "[" + $name + "]"
    }
    return ($name + ":" + $Port)
}

function Resolve-BridgeEndpoint([string]$Prefix, [string]$BridgeHost, [string[]]$Clients) {
    $listen = Get-ListenHost $Prefix
    if (Test-LoopbackListenHost $listen) {
        Stop-Script "invalid" ("U8 连接服务仅监听本机地址（" + $Prefix + "），其他计算机无法连接，请按 install.ps1 的 -ListenHost 重新安装")
    }
    $name = $BridgeHost.Trim()
    if ($name -eq "" -and -not (Test-WildcardListenHost $listen)) { $name = $listen }
    if ($name -eq "" -and @($Clients).Count -gt 0) { $name = Get-LocalAddressTo $Clients[0] }
    if ($name -eq "") {
        Stop-Script "invalid" "请使用 -BridgeHost 指定目标计算机访问本机的地址，或使用 -ClientAddress 指定目标计算机的 IP"
    }
    $port = Get-PortFromPrefix $Prefix
    $address = Format-HostPort $name $port
    return [pscustomobject]@{
        Host    = $name
        Port    = $port
        Address = $address
        Url     = ("http://" + $address + "/u8co")
    }
}

function Get-BridgeUrl([string]$Prefix, [string]$BridgeHost, [string[]]$Clients) {
    return (Resolve-BridgeEndpoint $Prefix $BridgeHost $Clients).Url
}

function New-BridgeConnection([string]$Url, $Facts, $AccountList) {
    return @{
        bridge_url         = $Url
        secret             = $Facts.Secret
        accounts           = $AccountList.All
        read_only_accounts = $AccountList.ReadOnly
        bridge_version     = $Facts.Version
        created_at         = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", [Globalization.CultureInfo]::InvariantCulture)
    }
}

# 访问名单的写入、防火墙与服务重启均归 set-access.ps1；目标地址已在名单中时不修改也不重启。
function Add-BridgeClients([string]$ScriptDir, $Config, [string[]]$Added, $Options) {
    $list = @(Get-ClientList $Config | ForEach-Object { $_ })
    $missing = @($Added | Where-Object { $list -notcontains $_ })
    if ($missing.Count -eq 0) { return $list }
    $list += $missing
    $arguments = @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $ScriptDir "set-access.ps1"),
        "-BridgeClients", ($list -join ","), "-BridgeRoot", $Options.BridgeRoot,
        "-BridgeServiceName", $Options.BridgeServiceName, "-ServiceName", $Options.ServiceName,
        "-Json"
    )
    $u8Home = [string]$Options.U8Home
    if (-not [string]::IsNullOrWhiteSpace($u8Home)) { $arguments += @("-U8Home", $u8Home) }
    # 桥不在缺省目录且未指定 -Root 时，缺省目录下为另一套 API 服务，不予修改。
    $apiRoot = [string]$Options.Root
    if ($apiRoot -eq "" -and $Options.BridgeRoot.TrimEnd("\") -ne (Get-DefaultRuntimeRoot)) { $apiRoot = "none" }
    if ($apiRoot -ne "") { $arguments += @("-Root", $apiRoot) }
    $run = Invoke-Captured (Get-Process -Id $PID).Path $arguments
    if ($run.Out.Length -eq 0) { Stop-Script "failed" ("更新访问名单失败：" + $run.Err) }
    $answer = ConvertFrom-LastLine $run.Out
    if (-not $answer.ok) { Stop-Script "failed" ("更新访问名单失败：" + $answer.error.message) }
    return $list
}

# 从桥的 listenPrefix（支持 +、*、IP、主机名、[IPv6]）推导授权码领取地址的 http.sys 前缀。
function ConvertTo-PairPrefix([string]$Prefix) {
    $match = [regex]::Match($Prefix, '^http://(\+|\*|[A-Za-z0-9.\-]+|\[[0-9A-Fa-f:.]+\]):([0-9]{1,5})/u8co/?\z')
    if (-not $match.Success) { Stop-Script "invalid" ("listenPrefix 格式无效：" + $Prefix) }
    $hostPart = $match.Groups[1].Value
    if ($hostPart.StartsWith("[")) {
        $ip = $null
        $inner = $hostPart.Substring(1, $hostPart.Length - 2)
        if (-not [System.Net.IPAddress]::TryParse($inner, [ref]$ip) -or $ip.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetworkV6) {
            Stop-Script "invalid" ("listenPrefix 中的 IPv6 地址无效：" + $Prefix)
        }
    }
    $port = [int]$match.Groups[2].Value
    if ($port -lt 1 -or $port -gt 65535) { Stop-Script "invalid" ("listenPrefix 端口无效：" + $Prefix) }
    return ("http://" + $hostPart + ":" + $port + "/u8co-pair/")
}

# ---- 运行状态、网络可达性与对端连接记录 ----

function Get-BridgeServiceStatus([string]$Name) {
    $svc = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $svc) { return "" }
    return [string]$svc.Status
}

function Test-ClientPing([string]$Target) {
    $ping = New-Object System.Net.NetworkInformation.Ping
    try {
        $reply = $ping.Send($Target, 1500)
        return [pscustomobject]@{ Ok = ($reply.Status -eq [System.Net.NetworkInformation.IPStatus]::Success); Ms = [int]$reply.RoundtripTime }
    } catch {
        return [pscustomobject]@{ Ok = $false; Ms = 0 }
    } finally {
        $ping.Dispose()
    }
}

function Get-BridgePeerReport([string]$Root) {
    $exe = Join-Path $Root "bin\u8co-bridge.exe"
    if (-not [System.IO.File]::Exists($exe)) { return $null }
    try {
        $run = Invoke-Captured $exe @("--peers", "--root", $Root, "--json")
        if ($run.Code -ne 0 -or $run.Out.Length -eq 0) { return $null }
        $answer = ConvertFrom-LastLine $run.Out
        if (-not $answer.ok) { return $null }
        return , @($answer.peers)
    } catch {
        return $null
    }
}

function Format-PeerProblemReason($Problem) {
    $kind = [string]$Problem.kind
    switch ($kind) {
        "signature" { return "连接密钥不一致" }
        "clock" { return ("时间偏差 " + [Math]::Abs([int]$Problem.skew) + " 秒") }
        "address" { return "来源地址不在允许名单" }
        default { return $kind }
    }
}

function ConvertFrom-PeerTime([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value)) { return $null }
    $dto = [DateTimeOffset]::MinValue
    $styles = [Globalization.DateTimeStyles]::RoundtripKind -bor [Globalization.DateTimeStyles]::AssumeUniversal
    if ([DateTimeOffset]::TryParse($Value, [Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$dto)) {
        return $dto
    }
    return $null
}

function Format-PeerLocalTime([DateTimeOffset]$Time) {
    return $Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", [Globalization.CultureInfo]::InvariantCulture)
}

function Get-PeerRefusalTime($Peer) {
    $problem = $Peer.problem
    if ($null -eq $problem) { return $null }
    $kind = [string]$problem.kind
    if ($kind -eq "" -or $kind -ceq "replay") { return $null }
    return (ConvertFrom-PeerTime ([string]$problem.time))
}

function Find-PeerByAddress($Peers, [string]$ClientIp) {
    foreach ($item in @($Peers)) {
        $ip = $null
        $addr = [string]$item.address
        if ([System.Net.IPAddress]::TryParse($addr, [ref]$ip)) { $addr = ConvertTo-NormalizedIp $ip }
        if ($addr -ceq $ClientIp) { return $item }
    }
    return $null
}

function Get-PeerCheckResult($Peers, [string]$ClientIp) {
    if ($null -eq $Peers) { return $null }
    $peer = Find-PeerByAddress $Peers $ClientIp
    if ($null -eq $peer) { return $null }
    $accepted = ConvertFrom-PeerTime ([string]$peer.last_accepted)
    $problemTime = Get-PeerRefusalTime $peer
    if ($null -ne $problemTime -and ($null -eq $accepted -or $problemTime -gt $accepted)) {
        $text = "最近一次请求被拒绝（" + (Format-PeerLocalTime $problemTime) + "）：" + (Format-PeerProblemReason $peer.problem)
        return [pscustomobject]@{ Level = "warn"; Text = $text }
    }
    if ($null -ne $accepted) {
        $text = "最近一次通过请求：" + (Format-PeerLocalTime $accepted)
        if (-not [string]::IsNullOrEmpty([string]$peer.client)) { $text += "（" + [string]$peer.client + "）" }
        return [pscustomobject]@{ Level = "ok"; Text = $text }
    }
    return $null
}
