#Requires -Version 5.1
# CI 用（Windows，管理员）：用离线包运行事件推送服务，对端是模拟桥和本机的推送接收端（events_peers.py）。
# 检查配置的提示；前台方式启动、送达事件、健康检查、在期限内停止；登记成临时服务，Python 被结束后由服务管理器重新启动，再停止并删除。
# 不改防火墙。离线包先由 api/windows/build-payload.ps1 生成。
param(
    [string]$Payload = "",
    [string]$WorkDir = (Join-Path ([System.IO.Path]::GetTempPath()) "u8co 事件 test")
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $repo "api\windows\ServiceCommon.ps1")
if ($Payload -eq "") { $Payload = Join-Path $repo "api\windows\out\payload" }
$Payload = [System.IO.Path]::GetFullPath($Payload)
$exe = Join-Path $Payload "u8co-events-service.exe"
$python = Join-Path $Payload "runtime\python.exe"
$id = [guid]::NewGuid().ToString("n")
$stopName = "u8co-events-ci-" + $id
$serviceName = "u8co-ci-" + $id.Substring(0, 8) + "-events"
# 两个时限都设为 5 秒：服务自己最多用 15 秒，宿主再留 10 秒。
$timeout = 5
$stopLimit = 25
$utf8 = New-Object System.Text.UTF8Encoding $false
$configDir = Join-Path $WorkDir "config"
$configFile = Join-Path $configDir "config.json"
$received = Join-Path $WorkDir "received.txt"

function Get-FreePort {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    return $port
}

function Wait-Listening([int]$Port) {
    for ($i = 0; $i -lt 40; $i++) {
        $client = New-Object System.Net.Sockets.TcpClient
        try { $client.Connect("127.0.0.1", $Port); return } catch { Start-Sleep -Milliseconds 500 } finally { $client.Close() }
    }
    throw ("对端没有启动，端口 " + $Port)
}

function Write-Config($Config) {
    [System.IO.File]::WriteAllText($configFile, (ConvertTo-Json $Config -Depth 5), $utf8)
}

# SYSTEM 和 Administrators 之外只有 $Reader 能读。不用 icacls：它在 Windows Server 2012 R2 上认不出还没有登记的服务的 SID。
function Set-TestAccess([string]$Dir, [string]$Reader) {
    $rules = "O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)"
    if ($Reader -ne "") { $rules += "(A;OICI;FR;;;" + $Reader + ")" }
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm($rules)
    Set-Acl -LiteralPath $Dir -AclObject $acl
}

# 建运行目录和密钥，返回能用的配置。
function New-TestRoot([int]$BridgePort, [int]$PushPort) {
    if ([System.IO.Directory]::Exists($WorkDir)) { [System.IO.Directory]::Delete($WorkDir, $true) }
    # 先收紧再建子目录：只有 SYSTEM 和 Administrators 能访问。
    [void][System.IO.Directory]::CreateDirectory($WorkDir)
    Set-TestAccess $WorkDir ""
    foreach ($name in @("config", "logs", "data")) { [void][System.IO.Directory]::CreateDirectory((Join-Path $WorkDir $name)) }
    $key = [System.Convert]::ToBase64String([System.Text.Encoding]::ASCII.GetBytes("0123456789abcdef" * 2))
    $operator = '{"acc": "801", "operator": "op001", "password": "demo"}'
    [System.IO.File]::WriteAllText((Join-Path $configDir "bridge-secret.hex"), ("0123456789abcdef" * 4), $utf8)
    [System.IO.File]::WriteAllText((Join-Path $configDir "push.secret"), ("whsec_" + $key), $utf8)
    [System.IO.File]::WriteAllText((Join-Path $configDir "operator-801.json"), $operator, $utf8)
    # 与安装脚本一样归管理员组：归某个账户时，以别的账户运行的服务认为这个账户能读而拒绝。
    & icacls.exe $WorkDir /setowner "*S-1-5-32-544" /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls 失败" }
    return [ordered]@{
        state_path            = Join-Path $WorkDir "data\state.sqlite3"
        bridge                = [ordered]@{ base_url = "http://127.0.0.1:$BridgePort/u8co"; secret_file = (Join-Path $configDir "bridge-secret.hex"); timeout_seconds = $timeout }
        accounts              = @([ordered]@{ acc = "801"; operator_file = (Join-Path $configDir "operator-801.json"); types = @("sale_order") })
        poll_interval_seconds = 5
        backfill_events       = $true
        publisher             = [ordered]@{ kind = "http" }
        push                  = [ordered]@{ url = "http://127.0.0.1:$PushPort/hook"; secret_file = (Join-Path $configDir "push.secret"); timeout_seconds = $timeout }
        health                = [ordered]@{ listen = "127.0.0.1:" + (Get-FreePort) }
    }
}

function Invoke-Host([string[]]$Arguments) {
    & $exe --root $WorkDir --service-name $serviceName @Arguments | Out-Host
    return $LASTEXITCODE
}

function Assert-Check([string]$What, [bool]$Ok, [string]$Pattern) {
    $line = @(& $exe --root $WorkDir --check-config --json)[-1]
    $code = $LASTEXITCODE
    Write-Host ($What + "：" + $line)
    $result = ConvertFrom-Json $line
    if ($result.ok -ne $Ok -or $code -ne $(if ($Ok) { 0 } else { 3 })) { throw ("--check-config 的结果不对：" + $What) }
    if (-not $Ok -and ($result.code -ne "config_invalid" -or $result.message -notmatch $Pattern)) { throw ("--check-config 的提示不对：" + $What) }
}

function Test-ConfigMessages($Config) {
    Assert-Check "没有配置文件" $false "config\.json"
    [System.IO.File]::WriteAllText($configFile, "{", $utf8)
    Assert-Check "不是 JSON" $false "JSON"
    $path = $Config.state_path
    $Config.state_path = "data\state.sqlite3"
    Write-Config $Config
    Assert-Check "相对路径" $false "state_path"
    $Config.state_path = $path
    $url = $Config.push.url
    $Config.push.url = "ftp://192.0.2.10/hook"
    Write-Config $Config
    Assert-Check "推送地址不对" $false "push\.url"
    $Config.push.url = $url
    Write-Config $Config
    Assert-Check "正确的配置" $true ""
}

# 等到健康并且收到过 $Event；$Running 返回 $false 时不再等。
function Wait-Working([string]$Event, [scriptblock]$Running) {
    for ($i = 0; $i -lt 60; $i++) {
        if (-not (& $Running)) { throw "服务提前结束" }
        $got = [System.IO.File]::Exists($received) -and @(Get-Content -LiteralPath $received -Encoding UTF8) -contains $Event
        if ($got -and (Invoke-Host @("--health")) -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw ("60 秒内没有正常工作：" + $Event)
}

function Get-ServicePython {
    return @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -eq $python -and $_.CommandLine -like "*-m u8co_events run*" })
}

# 与安装后一样，服务账户能读设置：管理员在前台运行和执行 --run 时都要认得它。
function Test-Console {
    Set-TestAccess $configDir (Get-ServiceSid $serviceName)
    Test-ConsoleRun
    # 下面登记的服务用 LocalSystem 运行，不该有别的账户能读。
    Set-TestAccess $configDir ""
}

function Test-ConsoleRun {
    $process = Start-Process -FilePath $exe -ArgumentList ('--console --root "' + $WorkDir + '" --service-name ' + $serviceName + ' --stop-event ' + $stopName) -PassThru -NoNewWindow
    # 先取句柄，进程结束后才读得到退出码。
    [void]$process.Handle
    try {
        Wait-Working "sale_order created" { -not $process.HasExited }
        if ((Invoke-Host @("--run", "push-test")) -ne 0) { throw "push-test 失败" }
        if ((Invoke-Host @("--run", "status")) -ne 0) { throw "status 失败" }
        [void][System.Threading.EventWaitHandle]::OpenExisting($stopName).Set()
        if (-not $process.WaitForExit($stopLimit * 1000)) { throw "没有在期限内停止" }
        if ($process.ExitCode -ne 0) { throw ("停止不正常，退出码 " + $process.ExitCode) }
    } finally {
        if (-not $process.HasExited) { $process.Kill() }
    }
}

# 用 LocalSystem 运行，只测宿主程序与服务管理器的配合；正式安装的账户和权限由安装脚本的测试负责。
function Test-Service {
    $command = '"' + $exe + '" --root "' + $WorkDir + '" --service-name ' + $serviceName
    [void](New-Service -Name $serviceName -BinaryPathName $command -StartupType Manual)
    try {
        & sc.exe failure $serviceName reset= 86400 actions= "restart/1000/restart/1000//" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "sc failure 失败" }
        Start-Service -Name $serviceName
        Wait-Working "test ping" { (Get-Service -Name $serviceName).Status -eq "Running" }
        $first = @(Get-ServicePython)
        if ($first.Count -ne 1) { throw "应有一个服务进程" }
        Stop-Process -Id $first[0].ProcessId -Force
        Wait-Restarted $first[0].ProcessId
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        Stop-Service -Name $serviceName
        (Get-Service -Name $serviceName).WaitForStatus("Stopped", [System.TimeSpan]::FromSeconds($stopLimit))
        Write-Host ("服务在 " + [int]$watch.Elapsed.TotalSeconds + " 秒内停止")
    } finally {
        Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue
        & sc.exe delete $serviceName | Out-Null
    }
}

function Wait-Restarted([int]$OldId) {
    for ($i = 0; $i -lt 60; $i++) {
        $now = @(Get-ServicePython | Where-Object { $_.ProcessId -ne $OldId })
        if ($now.Count -eq 1 -and (Invoke-Host @("--health")) -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw "进程被结束后服务没有重新启动"
}

function Assert-Log {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $WorkDir "logs") -Filter "service-*.log")
    if ($files.Count -eq 0) { throw "没有服务日志" }
    $text = @($files | ForEach-Object { Get-Content -LiteralPath $_.FullName -Encoding UTF8 }) -join "`n"
    foreach ($part in @("事件推送进程已启动", "事件推送进程自行结束", "事件推送进程已停止，退出码 0")) {
        if (-not $text.Contains($part)) { throw ("服务日志里没有：" + $part) }
    }
    if ($text.Contains("强制结束")) { throw "服务没有自己停下" }
}

& $exe --selftest
if ($LASTEXITCODE -ne 0) { throw "--selftest 失败" }
$version = [System.IO.File]::ReadAllText((Join-Path $repo "VERSION")).Trim()
if ((& $exe --version) -ne $version) { throw "--version 与 VERSION 不同" }
$bridgePort = Get-FreePort
$pushPort = Get-FreePort
$config = New-TestRoot $bridgePort $pushPort
Test-ConfigMessages $config
$arguments = '-X utf8 "{0}" --bridge-port {1} --bridge-secret-file "{2}" --push-port {3} --push-secret-file "{4}" --out "{5}"' -f
    (Join-Path $PSScriptRoot "events_peers.py"), $bridgePort, $config.bridge.secret_file, $pushPort, $config.push.secret_file, $received
$peers = Start-Process -FilePath $python -ArgumentList $arguments -PassThru -NoNewWindow
try {
    # 对端读完密钥才监听；之后测试会放宽 config 的读取权限，那时再读会被拒绝。
    Wait-Listening $bridgePort
    Wait-Listening $pushPort
    Test-Console
    Test-Service
    Assert-Log
} finally {
    if (-not $peers.HasExited) { $peers.Kill() }
    Get-ChildItem -LiteralPath (Join-Path $WorkDir "logs") -Filter "service-*.log" | ForEach-Object { Get-Content -LiteralPath $_.FullName -Encoding UTF8 }
}
if (@(Get-ServicePython).Count -gt 0) { throw "停止后还有进程留下" }
Write-Host "事件推送服务测试通过"
