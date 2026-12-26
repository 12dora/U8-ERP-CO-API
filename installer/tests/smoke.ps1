#Requires -Version 5.1
# 在干净的 Windows 上核对安装程序：无人值守安装、健康检查、密钥、更新、管理工具调用脚本、卸载保留设置、卸载删除设置。以管理员身份运行。
# 只装 API 服务、事件推送服务和管理工具，不需要 U8；事件推送服务在更新之后才添加。使用单独的服务名和端口，不影响已有的安装。
param(
    [Parameter(Mandatory = $true)][string]$Setup,
    [string]$Service = "u8co-smoke",
    [int]$Port = 18190,
    [int]$EventsPort = 18191,
    [string]$WorkDir = (Join-Path ([System.IO.Path]::GetTempPath()) "u8co 安装 test")
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$apiService = $Service + "-api"
$apiRoot = Join-Path ([Environment]::GetFolderPath("CommonApplicationData")) ("U8Co\" + $apiService)
$eventsService = $Service + "-events"
$eventsRoot = Join-Path ([Environment]::GetFolderPath("CommonApplicationData")) ("U8Co\" + $eventsService)
$eventsPassword = "smoke-口令-7Qz"
$pushToken = "smoke-token-7Qz"
$appDir = Join-Path $env:ProgramFiles ("U8-ERP-CO-API-" + $Service)
$keyFile = Join-Path $WorkDir "key.txt"
$logs = Join-Path $WorkDir "logs"

function Assert-True([bool]$Value, [string]$What) {
    if (-not $Value) { throw ("未通过：" + $What) }
    Write-Host ("通过 " + $What)
}

function Invoke-Program([string]$File, [string[]]$Arguments) {
    $process = Start-Process -FilePath $File -ArgumentList $Arguments -PassThru
    [void]$process.Handle
    if (-not $process.WaitForExit(900000)) { throw ("超时：" + $File) }
    return $process.ExitCode
}

function Invoke-Setup([string]$Name, [string[]]$Extra) {
    $log = Join-Path $logs ($Name + ".log")
    $arguments = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", ('/LOG="' + $log + '"'), ("/SERVICE=" + $Service)) + $Extra
    return (Invoke-Program $Setup $arguments)
}

function Write-Answers {
    $secret = Join-Path $WorkDir "bridge.hex"
    [System.IO.File]::WriteAllText($secret, "0123456789abcdef" * 4)
    $lines = @("# 应答文件", "BRIDGEURL=http://127.0.0.1:9/u8co", ("BRIDGEKEYFILE=" + $secret), "ACCOUNTS=801,802", "WRITABLEACCOUNTS=802",
        ("APIPORT=" + $Port), "KEYNAME=demo-app", ("KEYOUTFILE=" + $keyFile))
    $path = Join-Path $WorkDir "answers.txt"
    [System.IO.File]::WriteAllLines($path, [string[]]$lines, (New-Object System.Text.UTF8Encoding $true))
    return $path
}

function Write-Json([string]$Name, $Value) {
    $path = Join-Path $WorkDir $Name
    [System.IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $Value -Depth 4))
    return $path
}

function Write-PushFile {
    $account = [ordered]@{ acc = "801"; operator = "op001"; password = $eventsPassword }
    return (Write-Json "push.json" ([ordered]@{ accounts = [object[]]@($account) }))
}

# 桥的地址和密钥不写：沿用本机 API 服务的连接。推送地址带令牌，由安装程序并入设置文件。
function Write-PushAnswers {
    $path = Join-Path $WorkDir "push-answers.txt"
    [System.IO.File]::WriteAllLines($path, [string[]]@(("EVENTSPORT=" + $EventsPort), ("EVENTSSETTINGSFILE=" + (Write-PushFile)),
            ("PUSHURL=http://127.0.0.1:9/events?token=" + $pushToken)))
    return $path
}

function Get-Status([string]$Path, [string]$Token, [int]$At = $Port) {
    $request = [System.Net.WebRequest]::Create("http://127.0.0.1:" + $At + $Path)
    $request.Proxy = $null
    $request.Timeout = 30000
    if ($Token -ne "") { $request.Headers.Add("Authorization", "Bearer " + $Token) }
    try { $response = $request.GetResponse() }
    catch [System.Net.WebException] { $response = $_.Exception.Response }
    if ($null -eq $response) { return 0 }
    $code = [int]$response.StatusCode
    $response.Close()
    return $code
}

function Assert-Running([string]$Token, [string]$When) {
    Assert-True ((Get-Service -Name $apiService).Status -eq "Running") ($When + "：服务在运行")
    Assert-True ((Get-Status "/healthz" "") -eq 200) ($When + "：/healthz")
    Assert-True ((Get-Status "/v1/co/health" ($Token.Substring(0, 22) + ("A" * 43))) -eq 401) ($When + "：拒绝错误的密钥")
    Assert-True (@(0, 401, 403) -notcontains (Get-Status "/v1/co/health" $Token)) ($When + "：接受正确的密钥")
}

# 桥的地址连不上，运行一段时间后 /healthz 会变成 503，两种应答都说明服务在工作。
function Assert-EventsRunning([string]$When) {
    Assert-True ((Get-Service -Name $eventsService).Status -eq "Running") ($When + "：事件推送服务在运行")
    Assert-True (@(200, 503) -contains (Get-Status "/healthz" "" $EventsPort)) ($When + "：事件推送服务的 /healthz")
}

# 复制文件之前就拒绝，日志里写明原因。
function Assert-Refused([string]$Name, [string[]]$Extra, [string]$Reason) {
    $code = Invoke-Setup $Name (@("/COMPONENTS=api,events,manager", ('/ANSWERS="' + $answers + '"'), ('/EVENTSSETTINGSFILE="' + (Write-PushFile) + '"')) + $Extra)
    $text = [System.IO.File]::ReadAllText((Join-Path $logs ($Name + ".log")))
    Assert-True ($code -eq 7 -and $text.Contains($Reason) -and -not (Test-Path -LiteralPath $appDir)) ("不安装：" + $Reason)
}

function Test-Preflight {
    Assert-Refused "same-port" @("/EVENTSPORT=" + $Port) "的端口相同"
    Assert-Refused "same-root" @('/EVENTSROOT="' + (Join-Path $apiRoot "events") + '"') "的运行目录相同或互相包含"
    $connect = Write-Json "demo.u8co-connect" ([ordered]@{ format = "u8co-connect"; version = 1; bridge_url = "http://127.0.0.1:9/u8co"
            secret = ("0123456789abcdef" * 4); accounts = [object[]]@("802") })
    Assert-Refused "account" @(('/CONNECTFILE="' + $connect + '"'), "/ACCOUNTS=802") "不在 U8 连接服务允许访问的账套中：801"
}

# 始终用 Windows PowerShell 5.1，与管理工具运行脚本的版本相同。
function Test-Manager {
    $shell = Join-Path ([Environment]::SystemDirectory) "WindowsPowerShell\v1.0\powershell.exe"
    & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "smoke-manager.ps1") `
        -Exe (Join-Path $appDir "manager\u8co-manager.exe") -ApiService $apiService -WorkDir $WorkDir `
        -PushUrl ("http://127.0.0.1:9/changed?token=" + $pushToken) | Out-Host
    Assert-True ($LASTEXITCODE -eq 0) "管理工具的操作"
}

function Get-EventsFile([string]$Name) {
    return [System.IO.File]::ReadAllText((Join-Path $eventsRoot $Name))
}

function Assert-NotLogged([string]$Token) {
    foreach ($file in @(Get-ChildItem -LiteralPath $logs, $appDir -File -Recurse | Where-Object { $_.Extension -in ".log", ".txt" })) {
        if ([System.IO.File]::ReadAllText($file.FullName).Contains($Token)) { throw ("日志里有密钥：" + $file.FullName) }
    }
}

function Assert-NoSecret([string]$Token) {
    Assert-NotLogged $Token
    $sids = @((Get-Acl -LiteralPath $keyFile).GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | ForEach-Object { $_.IdentityReference.Value })
    Assert-True (@($sids | Where-Object { $_ -notin "S-1-5-18", "S-1-5-32-544" }).Count -eq 0) "密钥文件只有 SYSTEM 和 Administrators 能读"
}

function Invoke-Uninstall([string[]]$Extra) {
    $code = Invoke-Program (Join-Path $appDir "unins000.exe") (@("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART") + $Extra)
    # 卸载程序把自己复制到临时目录后继续执行，等服务和目录消失。
    for ($i = 0; $i -lt 120 -and (Test-Path -LiteralPath $appDir); $i++) { Start-Sleep -Seconds 1 }
    Assert-True ($code -eq 0) "卸载退出码"
    Assert-True ($null -eq (Get-Service -Name $eventsService -ErrorAction SilentlyContinue)) "事件推送服务已删除"
    Assert-True ($null -eq (Get-Service -Name $apiService -ErrorAction SilentlyContinue)) "服务已删除"
}

if (Test-Path -LiteralPath $WorkDir) { throw ("工作目录已存在：" + $WorkDir) }
[void][System.IO.Directory]::CreateDirectory($logs)
$Setup = [System.IO.Path]::GetFullPath($Setup)
$answers = Write-Answers
$components = "/COMPONENTS=api,manager"
$wrong = Join-Path $WorkDir "wrong.txt"
[System.IO.File]::WriteAllText($wrong, "WRONGNAME=1")
Assert-True ((Invoke-Setup "bad" @($components, ('/ANSWERS="' + $wrong + '"'))) -eq 1) "拒绝不认识的参数"
Test-Preflight
Assert-True ((Invoke-Setup "install" @($components, ('/ANSWERS="' + $answers + '"'))) -eq 0) "安装退出码"
$token = [System.IO.File]::ReadAllText($keyFile).Trim()
Assert-Running $token "安装后"
Assert-NoSecret $token
$settings = [System.IO.File]::ReadAllText((Join-Path $apiRoot "config\api.env"))
Assert-True ($settings.Contains("U8CO_READONLY_ACCOUNTS=801")) "未列为可写入的账套为只读"
Assert-True ((Invoke-Setup "update" @()) -eq 0) "更新退出码"
Assert-Running $token "更新后"
Assert-True ([System.IO.File]::ReadAllText((Join-Path $apiRoot "config\api.env")) -ceq $settings) "更新后设置不变"
Assert-True (-not (Test-Path -LiteralPath $eventsRoot)) "更新没有带上事件推送服务"
$components = "/COMPONENTS=api,events,manager"
Assert-True ((Invoke-Setup "events-missing" @($components)) -eq 7) "没有推送设置时不安装"
$pushAnswers = Write-PushAnswers
Assert-True ((Invoke-Setup "events" @($components, ('/ANSWERS="' + $pushAnswers + '"'))) -eq 0) "添加事件推送服务的退出码"
Assert-EventsRunning "添加后"
Assert-Running $token "添加后"
Test-Manager
Assert-EventsRunning "用管理工具改动后"
Assert-Running $token "用管理工具改动后"
$eventsConfig = Get-EventsFile "config\config.json"
Assert-NotLogged (Get-EventsFile "config\push.secret").Trim()
Assert-NotLogged $eventsPassword
Assert-NotLogged $pushToken
Assert-True ((Invoke-Setup "events-update" @()) -eq 0) "事件推送服务更新退出码"
Assert-EventsRunning "更新后"
Assert-True ((Get-EventsFile "config\config.json") -ceq $eventsConfig) "更新后推送设置不变"
Invoke-Uninstall @()
Assert-True (Test-Path -LiteralPath (Join-Path $apiRoot "keys\caller-keys.json")) "卸载后保留设置和密钥"
Assert-True ((Test-Path -LiteralPath (Join-Path $eventsRoot "data\state.sqlite3")) -and (Get-EventsFile "config\config.json") -ceq $eventsConfig) "卸载后保留推送设置和进度"
Assert-True ((Invoke-Setup "again" @($components)) -eq 0) "再次安装退出码"
Assert-Running $token "再次安装后"
Assert-EventsRunning "再次安装后"
Invoke-Uninstall @("/REMOVELOGS=1")
Assert-True ((Test-Path -LiteralPath (Join-Path $eventsRoot "data\state.sqlite3")) -and -not (Test-Path -LiteralPath (Join-Path $eventsRoot "logs"))) "只删日志时保留推送进度"
Assert-True ((Invoke-Setup "third" @($components)) -eq 0) "第三次安装退出码"
Invoke-Uninstall @("/REMOVECONFIG=1", "/REMOVELOGS=1")
Assert-True (-not (Test-Path -LiteralPath $apiRoot) -and -not (Test-Path -LiteralPath $eventsRoot)) "卸载时删除设置和日志"
Write-Host ("全部通过。日志在 " + $logs)
