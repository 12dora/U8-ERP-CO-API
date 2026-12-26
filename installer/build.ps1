#Requires -Version 5.1
# 编译安装程序 U8-ERP-CO-API-setup-<版本>.exe。先分别编译桥、API 离线包和管理工具，再运行本脚本。
# Windows PowerShell 5.1 与 PowerShell 7 都能运行，不需要管理员。
# 不给 -Iscc 时下载官方 Inno Setup（固定版本，核对 SHA-256），解到 out\inno，不影响系统里已安装的版本。
[CmdletBinding()]
param(
    # 版本号 x.y.z。不给时读仓库根目录的 VERSION。
    [string]$Version = "",
    [string]$OutDir = "",
    # 三个部分的构建结果，缺省为各自目录下的 out。
    [string]$BridgeDir = "",
    [string]$ApiDir = "",
    [string]$ManagerDir = "",
    # 现成的 ISCC.exe（Inno Setup 6.7）。
    [string]$Iscc = ""
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$here = $PSScriptRoot
$repo = Split-Path -Parent $here
. (Join-Path $repo "co\Version.ps1")
$InnoVersion = "6.7.4"
$InnoUrl = "https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe"
$InnoSha256 = "a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c"

function Get-Default([string]$Value, [string]$Relative) {
    if ($Value -ne "") { return [System.IO.Path]::GetFullPath($Value) }
    return (Join-Path $repo $Relative)
}

function Get-SetupVersion {
    $value = $Version
    if ($value -eq "") { $value = Get-ProductVersion }
    if ($value -notmatch '^\d+\.\d+\.\d+$') { throw "版本号应为 x.y.z：$value" }
    return $value
}

function Assert-File([string]$Path, [string]$Hint) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "缺少 $Path。$Hint" }
}

function Copy-Into([string]$Source, [string]$TargetDir, [string]$Name = "") {
    [void][System.IO.Directory]::CreateDirectory($TargetDir)
    if ($Name -eq "") { $Name = Split-Path -Leaf $Source }
    Copy-Item -LiteralPath $Source -Destination (Join-Path $TargetDir $Name) -Force
}

function Copy-Scripts([string]$From, [string]$To, [string[]]$Skip) {
    foreach ($file in @(Get-ChildItem -LiteralPath $From -File | Where-Object { $_.Extension -eq ".ps1" -and $Skip -notcontains $_.Name })) {
        Copy-Into $file.FullName $To
    }
}

function Copy-Payload([string]$From, [string]$To) {
    Assert-File (Join-Path $From "SHA256SUMS") "先运行 api\windows\build-payload.ps1。"
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $To))
    Copy-Item -LiteralPath $From -Destination $To -Recurse -Force
}

# 目录结构与各脚本里的相对路径一致；编译用的脚本不打包。
function New-Kit([string]$Kit) {
    if (Test-Path -LiteralPath $Kit) { Remove-Item -LiteralPath $Kit -Recurse -Force }
    $bridge = Get-Default $BridgeDir "co\bridge\out"
    foreach ($name in @("u8co-bridge.exe", "u8co-bridge.exe.config")) {
        Assert-File (Join-Path $bridge $name) "先编译桥。"
        Copy-Into (Join-Path $bridge $name) (Join-Path $Kit "co\bridge\out")
    }
    $manager = Join-Path (Get-Default $ManagerDir "co\manager\out") "u8co-manager.exe"
    Assert-File $manager "先运行 co\manager\build.ps1。"
    Copy-Into $manager (Join-Path $Kit "manager")
    if (Test-Path -LiteralPath ($manager + ".config")) { Copy-Into ($manager + ".config") (Join-Path $Kit "manager") }
    Copy-Scripts (Join-Path $repo "co") (Join-Path $Kit "co") @("Version.ps1")
    Copy-Scripts (Join-Path $repo "co\bridge") (Join-Path $Kit "co\bridge") @("build.ps1", "test-instance.ps1")
    Copy-Scripts (Join-Path $repo "api\windows") (Join-Path $Kit "api\windows") @("build-payload.ps1", "PayloadCommon.ps1", "test-connection-file.ps1")
    foreach ($name in @("remove-data.ps1", "read-connection.ps1", "check-logins.ps1")) { Copy-Into (Join-Path $here $name) (Join-Path $Kit "installer") }
    Assert-File (Join-Path $Kit "api\windows\ConnectionFile.ps1") "安装程序用它读取连接文件。"
    Copy-Payload (Get-Default $ApiDir "api\windows\out\payload") (Join-Path $Kit "api\windows\out\payload")
    Copy-Into (Join-Path $repo "LICENSE") $Kit "LICENSE.txt"
    Copy-Into (Join-Path $repo "NOTICE") $Kit "NOTICE.txt"
    Copy-Into (Join-Path $repo "THIRD-PARTY-NOTICES.txt") $Kit
}

function Get-Iscc([string]$Work) {
    if ($Iscc -ne "") {
        Assert-File $Iscc ""
        return $Iscc
    }
    $dir = Join-Path $Work "inno"
    $exe = Join-Path $dir "ISCC.exe"
    if (Test-Path -LiteralPath $exe) { return $exe }
    [void][System.IO.Directory]::CreateDirectory($Work)
    $setup = Join-Path $Work ("innosetup-" + $InnoVersion + ".exe")
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $InnoUrl -OutFile $setup -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $InnoSha256) {
        Remove-Item -LiteralPath $setup -Force
        throw "Inno Setup 的 SHA-256 不符：$actual"
    }
    # /PORTABLE=1：只解出文件，不写注册表和开始菜单。
    $run = Start-Process -FilePath $setup -ArgumentList @("/PORTABLE=1", "/CURRENTUSER", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", ('/DIR="' + $dir + '"')) -Wait -PassThru
    if ($run.ExitCode -ne 0) { throw "Inno Setup 解出失败，退出码 $($run.ExitCode)" }
    Assert-File $exe ""
    return $exe
}

$setupVersion = Get-SetupVersion
$out = $OutDir
if ($out -eq "") { $out = Join-Path $here "out" }
$out = [System.IO.Path]::GetFullPath($out)
$kit = Join-Path $out "kit"
New-Kit $kit
$compiler = Get-Iscc $out
$defines = @("/DAppVersion=$setupVersion", "/DKitDir=$kit", "/DOutputDir=$out")
$icon = Join-Path $repo "co\manager\app.ico"
if (Test-Path -LiteralPath $icon) { $defines += "/DIconFile=$icon" }
& $compiler /Qp @defines (Join-Path $here "setup.iss")
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }
$result = Join-Path $out "U8-ERP-CO-API-setup-$setupVersion.exe"
Assert-File $result ""
Write-Host "已生成 $result"
