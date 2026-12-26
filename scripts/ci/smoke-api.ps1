# Windows 启动冒烟：明文启动一次；用自签 PFX 经 tls import-pfx 转换后以 HTTPS 再启动一次。
# 在 api 目录下运行。不需要 U8：桥地址指向关闭的端口，只看进程能起、/healthz 能答。
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false
$port = 18443
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("u8co-smoke-" + [guid]::NewGuid().ToString("N"))
[void][System.IO.Directory]::CreateDirectory($work)

function Assert-Healthy {
    param([string]$Label)
    $server = Start-Process -FilePath "uv" -ArgumentList @("run", "--frozen", "u8co-api") -PassThru -NoNewWindow
    try {
        for ($try = 0; $try -lt 60; $try++) {
            if ($server.HasExited) { throw "${Label}: 进程已退出,退出码 $($server.ExitCode)" }
            & uv run --frozen python -m u8co_api.healthcheck
            if ($LASTEXITCODE -eq 0) { Write-Host "${Label}: /healthz 正常"; return }
            Start-Sleep -Seconds 1
        }
        throw "${Label}: 60 秒内 /healthz 没有应答"
    }
    finally {
        & taskkill.exe /T /F /PID $server.Id | Out-Null
    }
}

function New-SmokePfx {
    param([string]$Path, [string]$Password)
    $cert = New-SelfSignedCertificate -DnsName "localhost" -CertStoreLocation "Cert:\CurrentUser\My" `
        -KeyExportPolicy Exportable
    try {
        $secure = ConvertTo-SecureString -String $Password -AsPlainText -Force
        [void](Export-PfxCertificate -Cert $cert -FilePath $Path -Password $secure)
    }
    finally {
        Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $cert.Thumbprint)
    }
}

$env:U8CO_API_HOST = "127.0.0.1"
$env:U8CO_API_PORT = "$port"
$env:U8CO_TIMEZONE = "Asia/Shanghai"
$env:U8CO_AUDIT_DIR = Join-Path $work "audit"
Assert-Healthy -Label "HTTP"

$pfx = Join-Path $work "server.pfx"
$password = [guid]::NewGuid().ToString("N")
New-SmokePfx -Path $pfx -Password $password
$env:U8CO_TLS_CERT_FILE = Join-Path $work "server.crt"
$env:U8CO_TLS_KEY_FILE = Join-Path $work "server.key"
$password | & uv run --frozen u8co-api tls import-pfx $pfx --password-file -
if ($LASTEXITCODE -ne 0) { throw "tls import-pfx 失败,退出码 $LASTEXITCODE" }
Assert-Healthy -Label "HTTPS"
Remove-Item -LiteralPath $work -Recurse -Force
exit 0
