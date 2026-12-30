#Requires -Version 5.1
# 与目标 Linux 主机在线配对：核对条件、放行目标 IP、复用 U8 连接服务端口（/u8co-pair/）等待单次领取加密连接文档。
# 不使用 Invoke-LoggedScript / Start-Transcript，配对码与安装命令绝不写入任何日志文件。
[CmdletBinding()]
param(
    # 目标 Linux 主机的 IP 地址（必填，单个规范 IP）。
    [string]$ClientAddress = "",
    # 目标计算机访问本机使用的地址（IP 或主机名）；留空时按路由自动选择。
    [string]$BridgeHost = "",
    # 写入连接文档的账套，留空表示 U8 连接服务允许的全部账套。
    [string[]]$Accounts = @(),
    # 配对码有效期（分钟，1 到 60，缺省 10）。
    [int]$Minutes = 10,
    # 仅执行前置检查与连接状态检测，不修改配置也不启动监听。
    [switch]$TestOnly,
    # 安装脚本发布基地址；留空时按已安装 U8 连接服务的版本号指向官方发布页。
    [string]$ReleaseUrl = "",
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    [string]$U8Home = "",
    # 按行输出纯 ASCII JSON 事件与最终结果。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$here = $PSScriptRoot
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "ConnectionFile.ps1")
. (Join-Path $here "ConnectionCommon.ps1")

$script:PairMaxBodyBytes = 1024
$script:PairBodyTimeoutMs = 5000
$script:PairDefaultReleaseBase = "https://github.com/12dora/U8-ERP-CO-API/releases"

# ---- 安装命令（唯一来源）----

function Resolve-ReleaseUrl([string]$Override, [string]$BridgeVersion) {
    $url = $Override.Trim().TrimEnd("/")
    if ($url -ne "") {
        if ($url -notmatch '^(?i:https?)://[^\s''"`\\;$|&<>()]+\z') {
            Stop-Script "invalid" "-ReleaseUrl 须为有效的 http 或 https 地址，且不含空白或特殊字符"
        }
        return $url
    }
    $ver = ($BridgeVersion.Trim() -split '\+')[0]
    if ($ver -match '^\d+\.\d+\.\d+\z') {
        return ($script:PairDefaultReleaseBase + "/download/v" + $ver)
    }
    return ($script:PairDefaultReleaseBase + "/latest/download")
}

function Get-PairInstallCommand([string]$Address, [string]$ShownCode, [string]$ResolvedReleaseUrl) {
    return ("curl -fsSLo install.sh " + $ResolvedReleaseUrl + "/install.sh && sudo sh install.sh --pair " + $Address + " --pair-code " + $ShownCode)
}

# ---- 输出与前置检查 ----

function Write-PairStdout([string]$Line) {
    [Console]::Out.WriteLine($Line)
    [Console]::Out.Flush()
}

function Write-JsonEvent($Payload) {
    Write-PairStdout (ConvertTo-AsciiJson $Payload)
}

function Write-CheckEvent([string]$Level, [string]$Text, [bool]$AsJson) {
    if ($AsJson) {
        Write-JsonEvent ([ordered]@{ event = "check"; level = $Level; text = $Text })
    } else {
        $tag = switch ($Level) { "ok" { "[正常] " } "warn" { "[警告] " } default { "[失败] " } }
        Write-Host ($tag + $Text)
    }
    return [pscustomobject]@{ Level = $Level; Text = $Text }
}

function Test-PairServiceCheck([string]$Name, [bool]$AsJson) {
    $status = Get-BridgeServiceStatus $Name
    if ($status -eq "") {
        return (Write-CheckEvent "fail" ("未找到 U8 连接服务 " + $Name + "。请确认已安装 U8 连接服务。") $AsJson)
    }
    if ($status -ne "Running") {
        return (Write-CheckEvent "fail" ("U8 连接服务 " + $Name + " 未运行（当前状态：" + $status + "）。请启动服务后重试。") $AsJson)
    }
    return (Write-CheckEvent "ok" ("U8 连接服务 " + $Name + " 正在运行") $AsJson)
}

function Test-PairPrefixCheck([string]$Prefix, [bool]$AsJson) {
    $listen = Get-ListenHost $Prefix
    if (Test-LoopbackListenHost $listen) {
        return (Write-CheckEvent "fail" ("U8 连接服务仅监听本机地址（" + $Prefix + "），其他计算机无法连接。请修改监听地址并重新启动服务。") $AsJson)
    }
    return (Write-CheckEvent "ok" ("U8 连接服务监听地址可接受远程连接（" + $Prefix + "）") $AsJson)
}

function Test-PairRouteCheck([string]$Prefix, [string]$HostOverride, [string]$ClientIp, [bool]$AsJson) {
    $listen = Get-ListenHost $Prefix
    $localIp = ""
    try { $localIp = Get-LocalAddressTo $ClientIp } catch { $localIp = "" }
    if ($localIp -eq "" -and $HostOverride.Trim() -eq "") {
        $ev = Write-CheckEvent "fail" ("未能查找到达 " + $ClientIp + " 的本机路由地址。请检查网络路由或指定 -BridgeHost。") $AsJson
        return [pscustomobject]@{ Event = $ev; Endpoint = $null }
    }
    if ($localIp -eq "") {
        $ev = Write-CheckEvent "warn" ("未能查找到达 " + $ClientIp + " 的本机路由地址，将使用 -BridgeHost：" + $HostOverride.Trim()) $AsJson
    } elseif ($HostOverride.Trim() -eq "" -and -not (Test-WildcardListenHost $listen) -and -not (Test-LoopbackListenHost $listen) -and $listen -cne $localIp) {
        $ev = Write-CheckEvent "warn" ("到达 " + $ClientIp + " 的本机地址为 " + $localIp + "，与监听地址 " + $listen + " 不一致") $AsJson
    } else {
        $ev = Write-CheckEvent "ok" ("到达 " + $ClientIp + " 的本机地址：" + $localIp) $AsJson
    }
    $endpoint = $null
    if (-not (Test-LoopbackListenHost $listen)) {
        $endpoint = Resolve-BridgeEndpoint $Prefix $HostOverride @($ClientIp)
    }
    return [pscustomobject]@{ Event = $ev; Endpoint = $endpoint }
}

function Test-PairPingCheck([string]$ClientIp, [bool]$AsJson) {
    $res = Test-ClientPing $ClientIp
    if ($res.Ok) {
        return (Write-CheckEvent "ok" ("目标计算机 " + $ClientIp + " 响应 Ping（" + $res.Ms + " ms）") $AsJson)
    }
    return (Write-CheckEvent "warn" ("目标计算机 " + $ClientIp + " 未响应 Ping（可能已禁用 ICMP）") $AsJson)
}

function Test-PairAllowedCheck($Config, [string]$ClientIp, [bool]$AsJson) {
    $allowed = @(Get-ClientList $Config | ForEach-Object { $_ })
    if ($allowed -contains $ClientIp) {
        return (Write-CheckEvent "ok" ("U8 连接服务允许名单已包含 " + $ClientIp) $AsJson)
    }
    return (Write-CheckEvent "warn" ("U8 连接服务允许名单尚未包含 " + $ClientIp) $AsJson)
}

function Invoke-PairChecks($Facts, [string]$ClientIp, [string]$HostOverride, [string]$SvcName, [bool]$AsJson) {
    $events = New-Object System.Collections.Generic.List[object]
    $events.Add((Test-PairServiceCheck $SvcName $AsJson))
    $events.Add((Test-PairPrefixCheck $Facts.Prefix $AsJson))
    $route = Test-PairRouteCheck $Facts.Prefix $HostOverride $ClientIp $AsJson
    $events.Add($route.Event)
    $events.Add((Test-PairPingCheck $ClientIp $AsJson))
    $events.Add((Test-PairAllowedCheck $Facts.Config $ClientIp $AsJson))
    $peerResult = Get-PeerCheckResult (Get-BridgePeerReport $Facts.Root) $ClientIp
    if ($null -ne $peerResult) {
        $events.Add((Write-CheckEvent $peerResult.Level $peerResult.Text $AsJson))
    }
    $failed = (@($events | Where-Object { $_.Level -eq "fail" }).Count -gt 0)
    return [pscustomobject]@{ Failed = $failed; Endpoint = $route.Endpoint }
}

# ---- HTTP 配对服务 ----

function Set-PairListenerTimeouts($Listener, [int]$BodyTimeoutMs) {
    $bodySec = [Math]::Max(2, [int][Math]::Ceiling($BodyTimeoutMs / 1000.0))
    try {
        $Listener.TimeoutManager.HeaderWait = [TimeSpan]::FromSeconds($bodySec)
        $Listener.TimeoutManager.EntityBody = [TimeSpan]::FromSeconds($bodySec)
        $Listener.TimeoutManager.DrainEntityBody = [TimeSpan]::FromSeconds($bodySec)
        $Listener.TimeoutManager.IdleConnection = [TimeSpan]::FromSeconds(10)
        $Listener.TimeoutManager.RequestQueue = [TimeSpan]::FromSeconds(10)
    } catch [System.PlatformNotSupportedException] {
        # Linux 托管 HttpListener 不支持 TimeoutManager，正文超时由 Read-PairRequestBody 单独执行。
        Write-Verbose "TimeoutManager unsupported on this platform"
    }
}

function Get-RequestClientIp($Request) {
    if ($null -eq $Request.RemoteEndPoint -or $null -eq $Request.RemoteEndPoint.Address) { return "" }
    return (ConvertTo-NormalizedIp $Request.RemoteEndPoint.Address)
}

function Test-JsonContentType([string]$ContentType) {
    if ([string]::IsNullOrWhiteSpace($ContentType)) { return $false }
    $media = ($ContentType.Split(';')[0]).Trim()
    return ($media -ieq "application/json")
}

function Read-PairRequestBody($Request, [int]$MaxBytes, [int]$TimeoutMs) {
    if ($Request.ContentLength64 -gt $MaxBytes) {
        return [pscustomobject]@{ Status = "too_large"; Text = "" }
    }
    $stream = $Request.InputStream
    $ms = New-Object System.IO.MemoryStream
    $buf = New-Object byte[] 256
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        while ($true) {
            $left = $TimeoutMs - [int]$sw.ElapsedMilliseconds
            if ($left -le 0) { return [pscustomobject]@{ Status = "timeout"; Text = "" } }
            $task = $stream.ReadAsync($buf, 0, $buf.Length)
            if (-not $task.Wait($left)) { return [pscustomobject]@{ Status = "timeout"; Text = "" } }
            $read = $task.Result
            if ($read -le 0) { break }
            $ms.Write($buf, 0, $read)
            if ($ms.Length -gt $MaxBytes) { return [pscustomobject]@{ Status = "too_large"; Text = "" } }
        }
        return [pscustomobject]@{ Status = "ok"; Text = [System.Text.Encoding]::UTF8.GetString($ms.ToArray()) }
    } catch {
        return [pscustomobject]@{ Status = "error"; Text = "" }
    } finally {
        $ms.Dispose()
    }
}

function Test-ClaimVersion($Value) {
    if ($null -eq $Value) { return $false }
    if ($Value -is [int] -or $Value -is [long]) { return ([int]$Value -eq 1) }
    return $false
}

function ConvertFrom-ClaimBody([string]$Text) {
    if ([string]::IsNullOrWhiteSpace($Text)) { return "" }
    try { $obj = $Text | ConvertFrom-Json } catch { return "" }
    if ($null -eq $obj -or -not ($obj -is [System.Management.Automation.PSCustomObject])) { return "" }
    if (-not (Test-ClaimVersion $obj.version)) { return "" }
    $proof = $obj.proof
    if (-not ($proof -is [string]) -or $proof -cnotmatch '^[0-9a-f]{64}\z') { return "" }
    return $proof
}

function Write-PairResponseStream($Response, [byte[]]$Bytes) {
    $Response.OutputStream.Write($Bytes, 0, $Bytes.Length)
    $Response.OutputStream.Flush()
    $Response.OutputStream.Close()
    $Response.Close()
}

function Close-PairResponseAbort($Response) {
    try { $Response.StatusCode = 404; $Response.KeepAlive = $false } catch { Write-Verbose "status ignored" }
    try { $Response.Abort() } catch { Write-Verbose "abort ignored" }
}

function Send-PairResponse($Response, [int]$StatusCode, [byte[]]$Bytes) {
    try {
        $Response.StatusCode = $StatusCode
        $Response.ContentType = "application/json; charset=utf-8"
        $Response.ContentLength64 = $Bytes.Length
        Write-PairResponseStream $Response $Bytes
        return $true
    } catch {
        Close-PairResponseAbort $Response
        return $false
    }
}

function Send-PairError($Response, [int]$StatusCode, [string]$Code, [string]$Message) {
    $body = [ordered]@{ error = [ordered]@{ code = $Code; message = $Message } }
    $bytes = [System.Text.Encoding]::ASCII.GetBytes((ConvertTo-AsciiJson $body))
    [void](Send-PairResponse $Response $StatusCode $bytes)
}

function Test-PairRequestMeta($Request, $Response, [string]$ClientIp) {
    if ((Get-RequestClientIp $Request) -cne $ClientIp) {
        Send-PairError $Response 403 "wrong_address" "来源地址不在配对目标中。"
        return $false
    }
    if ($Request.Url.AbsolutePath -cne "/u8co-pair/v1/claim") {
        Send-PairError $Response 400 "invalid" "请求路径无效。"
        return $false
    }
    if ($Request.HttpMethod -cne "POST") {
        Send-PairError $Response 400 "invalid" "仅支持 POST 请求。"
        return $false
    }
    if (-not (Test-JsonContentType $Request.ContentType)) {
        Send-PairError $Response 400 "invalid" "Content-Type 须为 application/json。"
        return $false
    }
    return $true
}

function Read-PairClaimProof($Request, $Response, $State, [DateTime]$Deadline) {
    $leftMs = [int][Math]::Floor(($Deadline - [DateTime]::UtcNow).TotalMilliseconds)
    if ($leftMs -le 0) { Close-PairResponseAbort $Response; return "" }
    $body = Read-PairRequestBody $Request $State.MaxBodyBytes ([Math]::Min($State.BodyTimeoutMs, $leftMs))
    if ($body.Status -eq "timeout" -or $body.Status -eq "error") { Close-PairResponseAbort $Response; return "" }
    if ($body.Status -eq "too_large") { Send-PairError $Response 400 "invalid" "请求体超过长度限制。"; return "" }
    $proof = ConvertFrom-ClaimBody $body.Text
    if ($proof -eq "") { Send-PairError $Response 400 "invalid" "请求体格式无效。" }
    return $proof
}

function Invoke-PairRequest($Context, $State, [DateTime]$Deadline) {
    $req = $Context.Request
    $resp = $Context.Response
    try {
        if ([DateTime]::UtcNow -ge $Deadline) { Close-PairResponseAbort $resp; return $false }
        if (-not (Test-PairRequestMeta $req $resp $State.ClientIp)) { return $false }
        $proof = Read-PairClaimProof $req $resp $State $Deadline
        if ($proof -eq "") { return $false }
        if (-not (Test-PairProof $proof $State.ExpectedProof)) {
            Send-PairError $resp 403 "wrong_code" "配对码不正确。"
            return $false
        }
        if ([DateTime]::UtcNow -ge $Deadline) { Close-PairResponseAbort $resp; return $false }
        return (Send-PairResponse $resp 200 $State.DocumentBytes)
    } catch {
        Close-PairResponseAbort $resp
        return $false
    }
}

function Wait-PairContext($Listener, [DateTime]$Deadline) {
    $ar = $Listener.BeginGetContext($null, $null)
    while ([DateTime]::UtcNow -lt $Deadline) {
        $left = [int][Math]::Ceiling(($Deadline - [DateTime]::UtcNow).TotalMilliseconds)
        if ($left -le 0) { return $null }
        if ($ar.AsyncWaitHandle.WaitOne([Math]::Min(250, $left))) {
            return $Listener.EndGetContext($ar)
        }
    }
    return $null
}

function Start-PairServer([string]$PairPrefix, $State, [int]$Seconds, [scriptblock]$OnReady) {
    $listener = New-Object System.Net.HttpListener
    $listener.IgnoreWriteExceptions = $false
    $listener.Prefixes.Add($PairPrefix)
    Set-PairListenerTimeouts $listener $State.BodyTimeoutMs
    try {
        $listener.Start()
    } catch {
        try { $listener.Close() } catch { Write-Verbose "close ignored" }
        Stop-Script "failed" ("无法监听配对地址 " + $PairPrefix + "。请确认未运行其他配对会话，且以管理员身份执行。")
    }
    try {
        if ($null -ne $OnReady) { [void](& $OnReady) }
        $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
        while ([DateTime]::UtcNow -lt $deadline) {
            $ctx = Wait-PairContext $listener $deadline
            if ($null -eq $ctx) { return $false }
            if (Invoke-PairRequest $ctx $State $deadline) { return $true }
        }
        return $false
    } finally {
        try { $listener.Stop() } catch { Write-Verbose "stop ignored" }
        try { $listener.Close() } catch { Write-Verbose "close ignored" }
    }
}

# ---- 参数校验与主流程 ----

function Assert-PairParams {
    Assert-ServiceName $BridgeServiceName
    $client = $ClientAddress.Trim()
    if ($client -eq "") { Stop-Script "invalid" "须指定 -ClientAddress（目标 Linux 主机的 IP 地址）。" }
    if (-not (Test-ClientIp $client)) { Stop-Script "invalid" ("-ClientAddress 须填写单个 IP 地址：" + $client) }
    $parsed = [System.Net.IPAddress]::Parse($client)
    if ($parsed.IsIPv4MappedToIPv6) { Stop-Script "invalid" ("-ClientAddress 须填写标准 IPv4 或 IPv6 地址：" + $client) }
    if ($Minutes -lt 1 -or $Minutes -gt 60) { Stop-Script "invalid" "-Minutes 须在 1 到 60 之间。" }
    $hostVal = $BridgeHost.Trim()
    if ($hostVal -ne "" -and $hostVal -notmatch '^(?:\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9._\-]+)\z') {
        Stop-Script "invalid" "-BridgeHost 仅可填写主机名或 IP 地址。"
    }
    return $client
}

function Write-WaitingNotice([string]$ShownCode, [string]$Address, [string]$ClientIp, [int]$ExpiresIn, [string]$Command, [bool]$AsJson) {
    if ($AsJson) {
        Write-JsonEvent ([ordered]@{
            event      = "waiting"
            code       = $ShownCode
            address    = $Address
            client     = $ClientIp
            expires_in = $ExpiresIn
            command    = $Command
        })
        return
    }
    Write-Host ("配对码：" + $ShownCode + "（有效期 " + [int]($ExpiresIn / 60) + " 分钟）")
    Write-Host "请在目标 Linux 主机执行以下安装命令："
    Write-Host $Command
    Write-Host "正在等待目标主机连接"
}

function Invoke-PairConnection {
    if (-not (Test-Elevated)) { Stop-Script "not_admin" "请以管理员身份运行。" }
    Assert-PowerShell64
    $clientIp = Assert-PairParams
    $facts = Read-BridgeFacts $BridgeRoot
    $resolvedRelease = Resolve-ReleaseUrl $ReleaseUrl $facts.Version
    $check = Invoke-PairChecks $facts $clientIp $BridgeHost $BridgeServiceName ([bool]$Json)
    if ($TestOnly) {
        $script:Result["client"] = $clientIp
        $script:Result["test_only"] = $true
        if ($null -ne $check.Endpoint) { $script:Result["address"] = $check.Endpoint.Address }
        if ($check.Failed) { Stop-Script "check_failed" "前置检查未通过。" }
        return
    }
    if ($check.Failed) { Stop-Script "check_failed" "前置检查未通过，已停止。" }
    $accountList = Get-ExportAccounts $facts.Config $Accounts
    $options = [pscustomobject]@{
        BridgeRoot = $facts.Root; BridgeServiceName = $BridgeServiceName
        Root = $Root; ServiceName = $ServiceName; U8Home = $U8Home
    }
    $pairPrefix = ConvertTo-PairPrefix $facts.Prefix
    $code = New-PairCode
    $shown = Format-PairCode $code
    $connection = New-BridgeConnection $check.Endpoint.Url $facts $accountList
    $docBytes = [System.Text.Encoding]::UTF8.GetBytes((ConvertTo-ConnectionContent $connection $code))
    $command = Get-PairInstallCommand $check.Endpoint.Address $shown $resolvedRelease
    $state = [pscustomobject]@{
        ClientIp = $clientIp; ExpectedProof = (Get-PairProof $code); DocumentBytes = $docBytes
        MaxBodyBytes = $script:PairMaxBodyBytes; BodyTimeoutMs = $script:PairBodyTimeoutMs
    }
    $seconds = $Minutes * 60
    $paired = Start-PairServer $pairPrefix $state $seconds {
        # 占用监听地址后重新读取名单，不使用检查时的旧内容。
        [void](Add-BridgeClients $here (Read-BridgeConfig $facts.Root) @($clientIp) $options)
        Write-WaitingNotice $shown $check.Endpoint.Address $clientIp $seconds $command ([bool]$Json)
    }
    if (-not $paired) { Stop-Script "expired" "配对码已过期，未收到目标计算机的连接请求。" }
    $script:Result["client"] = $clientIp
    $script:Result["address"] = $check.Endpoint.Address
    if (-not $Json) { Write-Host ("配对已完成，目标主机：" + $clientIp) }
}

Initialize-ScriptResult "pair-connection" $BridgeServiceName
try {
    Invoke-PairConnection
    Write-ScriptResult $Json
} catch {
    if (-not $Json) { Write-Host ("错误: " + $_.Exception.Message) }
    Complete-Failure $_ $Json
}
exit $script:ExitCode
