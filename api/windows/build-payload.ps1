#Requires -Version 5.1
# 生成 API 服务和事件推送服务共用的离线包：python-build-standalone 的 Python（固定版本和 SHA-256，去掉用不到的部分）、构建机 Windows SDK 的
# Universal CRT、api/uv.lock 和 events/uv.lock 锁定的依赖（核对哈希，只用现成的 wheel）、两个服务本身和各自的宿主程序、各部分的许可文件、
# version.json 和 SHA256SUMS。需要联网、uv 和 Windows SDK；安装时不再下载。
# 在 Windows 10 1803 / Server 2019 以上运行（用系统自带的 tar）。在其他系统上只能用 -SkipHost 检查依赖和许可部分，那样的包不能安装。
param(
    # 输出目录。已存在时必须是空的或本脚本以前生成的（有 version.json），会清空重建。
    [string]$OutDir = "",
    # 已下载的 Python 压缩包（payload.lock.json 指定的那个）；不给就下载。两种情况都核对 SHA-256。
    [string]$PythonArchive = "",
    # Universal CRT 的可再发行目录（含 ucrtbase.dll）；不给就从已装的 Windows SDK 里找。
    [string]$UcrtDir = "",
    [switch]$SkipHost
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
$apiDir = Split-Path -Parent $here
$repo = Split-Path -Parent $apiDir
$eventsDir = Join-Path $repo "events"
. (Join-Path $repo "co/SafePath.ps1")
. (Join-Path $repo "co/InstallCommon.ps1")
. (Join-Path $here "ApiCommon.ps1")
. (Join-Path $here "PayloadCommon.ps1")
Initialize-ScriptResult "build-payload" ""
$pin = (Get-Content -LiteralPath (Join-Path $here "payload.lock.json") -Encoding UTF8 -Raw | ConvertFrom-Json).python
if ($OutDir -eq "") { $OutDir = Join-Path $here "out/payload" }
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("u8co-payload-" + [guid]::NewGuid().ToString("n"))
$runtime = Join-Path $OutDir "runtime"
$site = Join-Path $runtime "Lib/site-packages"
$licenses = Join-Path $OutDir "licenses"

function Reset-OutDir {
    if ([System.IO.Directory]::Exists($OutDir)) {
        $used = [System.IO.Directory]::GetFileSystemEntries($OutDir).Count -gt 0
        if ($used -and -not [System.IO.File]::Exists((Join-Path $OutDir "version.json"))) { throw ("输出目录中包含其他内容，拒绝清空：" + $OutDir) }
        [System.IO.Directory]::Delete($OutDir, $true)
    }
    foreach ($dir in @($OutDir, $licenses, $work)) { [void][System.IO.Directory]::CreateDirectory($dir) }
    # 先写一份，半途失败后重跑能认出这是自己的目录。
    Write-Utf8 (Join-Path $OutDir "version.json") "{}"
}

function Expand-Python {
    $archive = $PythonArchive
    if ($archive -eq "") {
        $archive = Join-Path $work "python.tar.gz"
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri $pin.url -OutFile $archive
    }
    $sum = Get-FileSha256 $archive
    if ($sum -cne $pin.sha256) { throw ("Python 压缩包的 SHA-256 不符：" + $sum) }
    # Windows 上指定系统自带的 tar：PATH 里的其他 tar 会把盘符当成主机名。
    $tar = "tar"
    if ($env:WINDIR) { $tar = Join-Path $env:WINDIR "System32\tar.exe" }
    & $tar -xzf ([System.IO.Path]::GetFullPath($archive)) -C $OutDir
    if ($LASTEXITCODE -ne 0) { throw ("解压 Python 失败，退出码 " + $LASTEXITCODE) }
    [System.IO.Directory]::Move((Join-Path $OutDir "python"), $runtime)
    Remove-PythonExtras $runtime
    Write-Utf8 (Join-Path $runtime (Get-PthName $pin.version)) (Get-PthText)
}

function Get-KitsRoot {
    foreach ($key in @("HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots", "HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots")) {
        $found = Get-ItemProperty -Path $key -Name "KitsRoot10" -ErrorAction SilentlyContinue
        if ($null -ne $found) { return $found.KitsRoot10 }
    }
    return ""
}

# 返回写进 version.json 的 Universal CRT 版本和文件清单；-SkipHost 且没给 -UcrtDir 时为 $null。
function Add-Ucrt {
    $from = $UcrtDir
    if ($from -eq "") {
        if ($SkipHost) { return $null }
        $kits = Get-KitsRoot
        if ($kits -ne "") { $from = Find-UcrtDir $kits }
        if ($from -eq "") { throw "未找到 Windows SDK 的 Universal CRT 可再发行文件；请安装 Windows SDK，或使用 -UcrtDir 指定" }
    }
    $from = [System.IO.Path]::GetFullPath($from)
    $files = @(Copy-Ucrt $from $runtime)
    $version = (Get-Item -LiteralPath (Join-Path $from "ucrtbase.dll")).VersionInfo.FileVersion
    return [ordered]@{ version = [string]$version; files = $files }
}

function Invoke-Uv([string[]]$Arguments) {
    # 检查脚本输出中文，系统代码页不是中文时也要能写出。
    $env:PYTHONUTF8 = "1"
    & uv @Arguments
    if ($LASTEXITCODE -ne 0) { throw ("uv " + $Arguments[0] + " 失败，退出码 " + $LASTEXITCODE) }
}

# 依赖按 uv.lock 的哈希安装到指定目录，只取 win_amd64 和纯 Python 的 wheel，不在本机编译。
function Install-Wheels {
    $list = Join-Path $work "requirements.txt"
    $texts = @(foreach ($project in @($apiDir, $eventsDir)) {
        Invoke-Uv @("export", "--quiet", "--project", $project, "--frozen", "--no-dev", "--no-emit-project", "--format", "requirements-txt", "--output-file", $list) | Out-Host
        [System.IO.File]::ReadAllText($list)
    })
    Write-Utf8 $list (Merge-Requirements $texts)
    $target = @("--target", $site, "--python-platform", "x86_64-pc-windows-msvc", "--python-version", "3.12", "--only-binary", ":all:", "--no-deps", "--link-mode", "copy", "--python", "3.12")
    Invoke-Uv (@("pip", "install", "--require-hashes", "--requirement", $list) + $target)
    $wheels = Join-Path $work "wheels"
    foreach ($project in @($apiDir, $eventsDir)) { Invoke-Uv @("build", "--wheel", "--out-dir", $wheels, $project) }
    $own = @([System.IO.Directory]::GetFiles($wheels, "*.whl"))
    if ($own.Count -ne 2) { throw "未生成两个服务的 wheel" }
    Invoke-Uv (@("pip", "install") + $own + $target)
    Copy-ClientModules $repo $site
    # 命令行入口是按构建机生成的程序，离线包用不到。
    foreach ($name in @("bin", "Scripts", "__pycache__")) {
        $dir = Join-Path $site $name
        if ([System.IO.Directory]::Exists($dir)) { [System.IO.Directory]::Delete($dir, $true) }
    }
    # direct_url.json 记着构建机上的路径。
    foreach ($file in [System.IO.Directory]::GetFiles($site, "direct_url.json", [System.IO.SearchOption]::AllDirectories)) { [System.IO.File]::Delete($file) }
    $lock = Join-Path $site ".lock"
    if ([System.IO.File]::Exists($lock)) { [System.IO.File]::Delete($lock) }
}

# 两个宿主程序用同一套源码，只有入口（ServiceSpec 的子类）不同。
function Build-ServiceHost {
    if ($SkipHost) { return }
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not [System.IO.File]::Exists($csc)) { throw ("未找到 64 位 csc：" + $csc) }
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $here "src") -File | Where-Object { $_.Extension -ceq ".cs" } | Sort-Object Name | ForEach-Object { $_.FullName })
    $arguments = @("/nologo", "/utf8output", "/platform:x64", "/target:exe", "/optimize+", "/codepage:65001",
        "/reference:System.dll", "/reference:System.Core.dll", "/reference:System.ServiceProcess.dll", "/reference:System.Web.Extensions.dll")
    $entries = [ordered]@{ "u8co-api-service.exe" = "ApiSpec"; "u8co-events-service.exe" = "EventsSpec" }
    foreach ($name in $entries.Keys) {
        $exe = Join-Path $OutDir $name
        & $csc @arguments ("/out:" + $exe) ("/main:U8Co.ServiceHost." + $entries[$name]) @sources
        if ($LASTEXITCODE -ne 0) { throw ($name + " 编译失败，退出码 " + $LASTEXITCODE) }
        & $exe --selftest
        if ($LASTEXITCODE -ne 0) { throw ($name + " 自检失败") }
    }
}

function Write-PythonLicense($Lines) {
    $name = "python-" + $pin.version
    $dir = Join-Path $licenses $name
    [void][System.IO.Directory]::CreateDirectory($dir)
    [System.IO.File]::Copy((Join-Path $runtime "LICENSE.txt"), (Join-Path $dir "LICENSE.txt"), $true)
    foreach ($file in [System.IO.Directory]::GetFiles((Join-Path $here "licenses"), "*.txt")) {
        [System.IO.File]::Copy($file, (Join-Path $dir ([System.IO.Path]::GetFileName($file))), $true)
    }
    $Lines.Add("Python " + $pin.version + "（python-build-standalone " + $pin.release + " 构建）  PSF-2.0  licenses/" + $name + "/LICENSE.txt")
    $Lines.Add("  其中的 OpenSSL、SQLite、libffi、zlib、bzip2、liblzma、expat、mpdecimal  各自的许可  licenses/" + $name + "/")
    $Lines.Add("Microsoft Visual C++ 运行库（vcruntime140*.dll）  Microsoft 可再发行代码  条件见 licenses/" + $name + "/LICENSE.txt")
}

# Universal CRT 的说明和（构建机上有时）Windows SDK 的许可条款。
function Write-UcrtLicense($Lines, $Ucrt) {
    if ($null -eq $Ucrt) { return }
    $dir = Join-Path $licenses "ucrt"
    [void][System.IO.Directory]::CreateDirectory($dir)
    $note = "ucrtbase.dll、api-ms-win-crt-*.dll 是 Microsoft Universal C Runtime，版本 " + $Ucrt.version + "，版权归 Microsoft Corporation。`r`n" +
        "取自 Windows SDK 的可再发行目录，按 Windows SDK 许可条款随本软件分发，只用于 Windows。`r`n"
    Write-Utf8 (Join-Path $dir "NOTICE.txt") $note
    $kits = Get-KitsRoot
    if ($kits -ne "") {
        $terms = @(Get-ChildItem -Path (Join-Path $kits "Licenses\*\sdk_license.rtf") -ErrorAction SilentlyContinue | Sort-Object FullName)
        if ($terms.Count -gt 0) { Copy-Item -LiteralPath $terms[-1].FullName -Destination $dir -Force }
    }
    $Lines.Add("Microsoft Universal C Runtime " + $Ucrt.version + "  Windows SDK 可再发行文件  licenses/ucrt/")
}

function Write-Licenses($Ucrt) {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("本离线包包含的软件和许可：")
    $lines.Add("")
    Write-PythonLicense $lines
    Write-UcrtLicense $lines $Ucrt
    $own = Join-Path $licenses "u8co-api"
    [void][System.IO.Directory]::CreateDirectory($own)
    foreach ($name in @("LICENSE", "NOTICE")) { [System.IO.File]::Copy((Join-Path $repo $name), (Join-Path $own $name), $true) }
    $lines.Add("u8co-api、u8co-events 及其宿主程序  Apache-2.0  licenses/u8co-api/")
    foreach ($dir in (Get-DistInfoDirs $site)) {
        if ([System.IO.Path]::GetFileName($dir) -like "u8co_*") { continue }
        $lines.Add((Copy-WheelLicense $dir $licenses))
    }
    Write-Utf8 (Join-Path $OutDir "THIRD-PARTY-LICENSES.txt") (($lines -join "`r`n") + "`r`n")
}

# 每个 .dll、.pyd、.exe 引入的系统函数，Server 2012 R2 上都要有（系统自带的，或包里的 Universal CRT）。
function Test-SystemImports($Ucrt) {
    $arguments = @("run", "--no-project", "--python", "3.12", "python", (Join-Path $here "check_imports.py"), $OutDir)
    if ($null -eq $Ucrt) { $arguments += "--no-ucrt" }
    Invoke-Uv $arguments
}

# 服务账户对程序目录只读，运行时不写 .pyc；在这里先编译好。按内容校验，不受文件时间影响。
function Build-Bytecode {
    if ($SkipHost) { return }
    $python = Join-Path $OutDir "runtime\python.exe"
    & $python -X utf8 -m compileall -q --invalidation-mode unchecked-hash (Join-Path $runtime "Lib")
    if ($LASTEXITCODE -ne 0) { throw "预编译失败" }
    & $python -X utf8 -c "import u8co_api.main, u8co_events.main, redis, cryptography.hazmat.bindings._rust, pydantic_core, sqlite3, ssl"
    if ($LASTEXITCODE -ne 0) { throw "离线包中的模块无法全部载入" }
}

try {
    Reset-OutDir
    Expand-Python
    $ucrt = Add-Ucrt
    Install-Wheels
    Build-ServiceHost
    Write-Licenses $ucrt
    Test-SystemImports $ucrt
    Build-Bytecode
    $version = Get-PackageVersion $site "u8co-api"
    if ((Get-PackageVersion $site "u8co-events") -cne $version) { throw "两个服务的版本号不同" }
    $info = [ordered]@{ name = "u8co-api"; version = $version; python = $pin.version; platform = "win_amd64" }
    if ($null -ne $ucrt) { $info["ucrt"] = $ucrt }
    Write-Utf8 (Join-Path $OutDir "version.json") ((ConvertTo-Json $info -Depth 4 -Compress) + "`n")
    $sums = Get-PayloadSums $OutDir
    Write-Utf8 (Join-Path $OutDir $script:SumsName) (($sums -join "`n") + "`n")
    Write-Host ("已生成 " + $OutDir + "，版本 " + $version + "，文件 " + @($sums).Count + " 个")
} finally {
    if ([System.IO.Directory]::Exists($work)) { [System.IO.Directory]::Delete($work, $true) }
}
