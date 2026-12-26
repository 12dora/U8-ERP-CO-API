#Requires -Version 7.4
#Requires -PSEdition Core
# 发布用的 Windows 构建，在 Windows 构建机上运行，不需要安装 U8。
# 步骤：桥（编译、自检）→ 接口服务离线包 → 管理工具 → 安装程序。
# 后三步各由自己目录的脚本完成：脚本存在就调用；给了 -RequireAll 时缺任何一个都失败。
# 输出：<OutDir>/work 是各部分的构建结果，<OutDir>/release 是要发布的文件。
# 各部分脚本按需声明参数 -Version、-OutDir、-BridgeDir、-ApiDir、-ManagerDir，只传它声明了的；
# 没有声明 -OutDir 的脚本，结果取它所在目录的 out/。
param(
    [Parameter(Mandatory = $true)][string]$OutDir,
    [switch]$RequireAll
)
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false

$RepoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../.."))
. (Join-Path $RepoRoot "co/Version.ps1")
$Version = Get-ProductVersion
if ($Version -eq "") {
    throw "仓库根目录没有 VERSION"
}
$Out = [System.IO.Path]::GetFullPath($OutDir)
$Work = Join-Path $Out "work"
$Release = Join-Path $Out "release"
$Parts = @{
    api       = "api/windows/build-payload.ps1"
    manager   = "co/manager/build.ps1"
    installer = "installer/build.ps1"
}

function New-Dir([string]$Dir) {
    [void][System.IO.Directory]::CreateDirectory($Dir)
    return $Dir
}

# 目录内容连同许可证文件打成 release 下的压缩包。
function Compress-Part([string]$Dir, [string]$Name) {
    foreach ($file in @("LICENSE", "NOTICE", "THIRD-PARTY-NOTICES.txt")) {
        Copy-Item -LiteralPath (Join-Path $RepoRoot $file) -Destination $Dir -Force
    }
    $zip = Join-Path $Release ($Name + "-" + $Version + ".zip")
    Compress-Archive -Path (Join-Path $Dir "*") -DestinationPath $zip -Force
    Write-Host "已生成 $zip"
}

# 桥的发布包按 install.ps1 要求的布局：公共脚本在上一级，程序在 bridge/out/。
function New-BridgePackage([string]$Built) {
    $stage = New-Dir (Join-Path $Work "bridge-package")
    $bridge = New-Dir (Join-Path $stage "bridge")
    $exeDir = New-Dir (Join-Path $bridge "out")
    foreach ($name in @("u8co-bridge.exe", "u8co-bridge.exe.config")) {
        Copy-Item -LiteralPath (Join-Path $Built $name) -Destination $exeDir -Force
    }
    Get-ChildItem -LiteralPath (Join-Path $RepoRoot "co") -File -Filter "*.ps1" |
        Copy-Item -Destination $stage -Force
    Get-ChildItem -LiteralPath (Join-Path $RepoRoot "co/bridge") -File |
        Where-Object { $_.Name -in @("install.ps1", "uninstall.ps1", "config.example.json", "README.md") } |
        Copy-Item -Destination $bridge -Force
    Compress-Part $stage "u8co-bridge"
}

# 接口服务的发布包按安装脚本要求的布局：公共脚本在 co/，安装脚本在 api/windows/，离线包在它的 out/payload/。
function New-ApiPackage([string]$Payload) {
    $stage = Join-Path $Work "api-package"
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    $common = New-Dir (Join-Path $stage "co")
    $scripts = New-Dir (Join-Path $stage "api/windows")
    foreach ($name in @("SafePath.ps1", "InstallCommon.ps1")) {
        Copy-Item -LiteralPath (Join-Path $RepoRoot ("co/" + $name)) -Destination $common -Force
    }
    Get-ChildItem -LiteralPath (Join-Path $RepoRoot "api/windows") -File -Filter "*.ps1" |
        Where-Object { $_.Name -notin @("build-payload.ps1", "PayloadCommon.ps1") -and $_.Name -notlike "test-*" } |
        Copy-Item -Destination $scripts -Force
    [void](New-Dir (Join-Path $scripts "out"))
    Copy-Item -LiteralPath $Payload -Destination (Join-Path $scripts "out/payload") -Recurse -Force
    Compress-Part $stage "u8co-api-windows"
}

function Build-Bridge {
    $dir = Join-Path $Work "bridge"
    & (Join-Path $PSScriptRoot "build-cs.ps1") -OutDir $dir
    New-BridgePackage $dir
    return $dir
}

# 调用一个部分的构建脚本，返回它的输出目录；脚本不存在时返回空串。
function Invoke-Part([string]$Name, [hashtable]$Offer) {
    $script = Join-Path $RepoRoot $Parts[$Name]
    if (-not (Test-Path -LiteralPath $script -PathType Leaf)) {
        if ($RequireAll) {
            throw ("缺少构建脚本 " + $Parts[$Name])
        }
        Write-Warning ("跳过：没有 " + $Parts[$Name])
        return ""
    }
    $declared = (Get-Command -Name $script).Parameters
    $given = @{}
    foreach ($key in @($Offer.Keys)) {
        if ($declared.ContainsKey($key)) {
            $given[$key] = $Offer[$key]
        }
    }
    $global:LASTEXITCODE = 0
    & $script @given | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw ($Parts[$Name] + " 失败,退出码 " + $LASTEXITCODE)
    }
    $result = if ($given.ContainsKey("OutDir")) { $given["OutDir"] } else { Join-Path (Split-Path -Parent $script) "out" }
    if (@(Get-ChildItem -LiteralPath $result -File -Recurse -ErrorAction SilentlyContinue).Count -eq 0) {
        throw ($Parts[$Name] + " 没有产出文件: " + $result)
    }
    return $result
}

# 复制到打包目录时去掉编译中间文件。
function New-PartPackage([string]$Built, [string]$Name) {
    $stage = New-Dir (Join-Path $Work ($Name + "-package"))
    Copy-Item -Path (Join-Path $Built "*") -Destination $stage -Recurse -Force
    Get-ChildItem -LiteralPath $stage -File -Recurse |
        Where-Object { $_.Name -like "*.g.cs" -or $_.Extension -in @(".pdb", ".rsp") } |
        Remove-Item -Force
    Compress-Part $stage $Name
}

[void](New-Dir $Work)
[void](New-Dir $Release)
$bridgeDir = Build-Bridge

$apiDir = Invoke-Part "api" @{ Version = $Version; OutDir = (Join-Path $Work "api") }
if ($apiDir -ne "") {
    New-ApiPackage $apiDir
}
$managerDir = Invoke-Part "manager" @{ Version = $Version; OutDir = (Join-Path $Work "manager") }
if ($managerDir -ne "") {
    New-PartPackage $managerDir "u8co-manager"
}
$installerDir = Invoke-Part "installer" @{
    Version    = $Version
    OutDir     = (Join-Path $Work "installer")
    BridgeDir  = $bridgeDir
    ApiDir     = $apiDir
    ManagerDir = $managerDir
}
if ($installerDir -ne "") {
    # 输出目录里还有编译工具的下载文件，只取安装程序。
    $setups = @(Get-ChildItem -LiteralPath $installerDir -File -Filter "U8-ERP-CO-API-setup-*.exe")
    if ($setups.Count -eq 0) {
        throw "安装程序没有生成 .exe"
    }
    $setups | Copy-Item -Destination $Release -Force
}
Write-Host "发布文件在 $Release"
