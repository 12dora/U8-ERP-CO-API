# dev.ps1 冒烟，用 Windows PowerShell 5.1：编译桥并自检；启动 API 和模拟桥，按横幅给出的密钥读一次健康检查，再连同子进程结束。
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root "dev.ps1") build-bridge
if ($LASTEXITCODE -ne 0) { throw "dev.ps1 build-bridge 失败,退出码 $LASTEXITCODE" }
# 运行机工作目录的 ACL 因机器而异，有的允许其他账户写入，建密钥时会按设计被拒绝；先收紧 .dev，不依赖运行机。
& icacls.exe $root
$devFolder = Join-Path $root ".dev"
New-Item -ItemType Directory -Force -Path $devFolder | Out-Null
& icacls.exe $devFolder /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "icacls 失败" }
$port = 18480
$arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $root "dev.ps1"),
    "run", "--port", "$port", "--bridge-port", "18490")
$process = Start-Process -FilePath "powershell.exe" -ArgumentList $arguments -PassThru -NoNewWindow
try {
    $keyFile = Join-Path $root ".dev/simulated/api-key"
    $health = $null
    for ($try = 0; $try -lt 90 -and $null -eq $health; $try++) {
        if ($process.HasExited) { throw "dev.ps1 已退出,退出码 $($process.ExitCode)" }
        Start-Sleep -Seconds 1
        try {
            $headers = @{ Authorization = "Bearer " + [System.IO.File]::ReadAllText($keyFile) }
            $health = Invoke-RestMethod -Uri "http://127.0.0.1:$port/v1/co/health" -Headers $headers -TimeoutSec 5
        }
        catch { Write-Host "等待启动" }
    }
    if ($null -eq $health -or -not $health.simulated) { throw "90 秒内没有连上模拟桥" }
    Write-Host "dev.ps1 run 正常"
}
finally {
    & taskkill.exe /T /F /PID $process.Id | Out-Null
}
exit 0
