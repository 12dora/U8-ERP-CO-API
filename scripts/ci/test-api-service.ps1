#Requires -Version 5.1
# CI 用（Windows）：用离线包在临时目录里以前台方式启动 API 服务，桥地址指向没有监听的端口；/healthz 有应答、能正常停止。
# 不登记服务，不改防火墙。离线包先由 api/windows/build-payload.ps1 生成。
param(
    [string]$Payload = "",
    [string]$WorkDir = (Join-Path ([System.IO.Path]::GetTempPath()) "u8co 接口 test")
)
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ($Payload -eq "") { $Payload = Join-Path $repo "api\windows\out\payload" }
$exe = Join-Path $Payload "u8co-api-service.exe"
$stopName = "u8co-api-ci-" + [guid]::NewGuid().ToString("n")

function Get-FreePort {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    return $port
}

function Write-TestRoot {
    foreach ($name in @("config", "logs", "data")) { [void][System.IO.Directory]::CreateDirectory((Join-Path $WorkDir $name)) }
    & icacls.exe $WorkDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "icacls 失败" }
    $utf8 = New-Object System.Text.UTF8Encoding $false
    $secret = Join-Path $WorkDir "config\bridge-secret.hex"
    $trust = Join-Path $WorkDir "config\u8co-trust.json"
    [System.IO.File]::WriteAllText($secret, ("0123456789abcdef" * 4), $utf8)
    [System.IO.File]::WriteAllText($trust, "[]", $utf8)
    $lines = @("# 测试", "U8CO_API_HOST=127.0.0.1", ("U8CO_API_PORT=" + (Get-FreePort)), ("U8CO_BRIDGE_URL=http://127.0.0.1:" + (Get-FreePort) + "/u8co"),
        ("U8CO_BRIDGE_SECRET_FILE=" + $secret), ("U8CO_TRUST_FILE=" + $trust), "U8CO_ACCOUNTS=801", "U8CO_SHUTDOWN_GRACE=10")
    [System.IO.File]::WriteAllText((Join-Path $WorkDir "config\api.env"), ($lines -join "`r`n"), $utf8)
}

function Invoke-Host([string]$Mode) {
    & $exe --root $WorkDir $Mode | Out-Host
    return $LASTEXITCODE
}

function Wait-Healthy($Process) {
    for ($i = 0; $i -lt 60; $i++) {
        if ($Process.HasExited) { throw ("宿主程序提前结束，退出码 " + $Process.ExitCode) }
        if ((Invoke-Host "--health") -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw "健康检查失败"
}

& $exe --selftest
if ($LASTEXITCODE -ne 0) { throw "--selftest 失败" }
Write-TestRoot
if ((Invoke-Host "--check-config") -ne 0) { throw "--check-config 失败" }
$process = Start-Process -FilePath $exe -ArgumentList ('--console --root "' + $WorkDir + '" --stop-event ' + $stopName) -PassThru -NoNewWindow
# 先取句柄，进程结束后才读得到退出码。
[void]$process.Handle
try {
    Wait-Healthy $process
    [void][System.Threading.EventWaitHandle]::OpenExisting($stopName).Set()
    if (-not $process.WaitForExit(30000)) { throw "没有在期限内停止" }
    if ($process.ExitCode -ne 0) { throw ("停止不正常，退出码 " + $process.ExitCode) }
} finally {
    if (-not $process.HasExited) { $process.Kill() }
    Get-ChildItem -LiteralPath (Join-Path $WorkDir "logs") -Filter "service-*.log" | ForEach-Object { Get-Content -LiteralPath $_.FullName -Encoding UTF8 }
}
if (@(Get-ChildItem -LiteralPath (Join-Path $WorkDir "logs") -Filter "service-*.log").Count -ne 1) { throw "没有服务日志" }
$left = @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($Payload, [System.StringComparison]::OrdinalIgnoreCase) })
if ($left.Count -gt 0) { throw "停止后还有进程留下" }
Write-Host "宿主程序测试通过"
