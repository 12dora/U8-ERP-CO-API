#Requires -Version 5.1
# build-payload.ps1 用的函数。只处理文件，不依赖 Windows，可在 Linux 的 PowerShell 上测试。

# python-build-standalone 里运行两个服务用不到的部分（相对 runtime/，末级可用通配符）：tcl/tk、IDLE、测试、编译用文件、pip。
$script:PythonExtras = @(
    "include", "libs", "Scripts", "tcl", "pythonw.exe",
    "Lib/ensurepip", "Lib/idlelib", "Lib/test", "Lib/tkinter", "Lib/turtledemo", "Lib/turtle.py", "Lib/venv",
    "Lib/site-packages/pip", "Lib/site-packages/pip-*.dist-info",
    "DLLs/_tkinter.pyd", "DLLs/tcl86t.dll", "DLLs/tk86t.dll", "DLLs/zlib1.dll", "DLLs/_test*.pyd", "DLLs/_ctypes_test.pyd"
)

function Remove-PythonExtras([string]$Runtime) {
    foreach ($item in $script:PythonExtras) {
        $parent = Join-Path $Runtime (Split-Path -Parent $item)
        if (-not [System.IO.Directory]::Exists($parent)) { continue }
        @(Get-ChildItem -LiteralPath $parent -Filter (Split-Path -Leaf $item) -Force) |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
    }
    # 字节码在最后统一按内容校验方式生成。
    @(Get-ChildItem -LiteralPath $Runtime -Filter "__pycache__" -Directory -Recurse -Force) |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
}

# Windows SDK 里可再发行的 Universal CRT（x64）：Redist 下版本最高的一份；没有时返回空串。
function Find-UcrtDir([string]$KitsRoot) {
    $redist = Join-Path $KitsRoot "Redist"
    if (-not [System.IO.Directory]::Exists($redist)) { return "" }
    $versions = @([System.IO.Directory]::GetDirectories($redist) |
        Where-Object { [System.IO.Path]::GetFileName($_) -match '^\d+(\.\d+){3}$' } |
        Sort-Object { [version][System.IO.Path]::GetFileName($_) } -Descending)
    foreach ($base in ($versions + $redist)) {
        $dir = Join-Path $base "ucrt/DLLs/x64"
        if ([System.IO.File]::Exists((Join-Path $dir "ucrtbase.dll"))) { return $dir }
    }
    return ""
}

# 应用本地部署：复制到 python.exe 所在目录；Windows 10 起系统用自己的那份。返回每个文件的名称和 SHA-256。
function Copy-Ucrt([string]$From, [string]$To) {
    $sets = @([System.IO.Directory]::GetFiles($From, "api-ms-win-crt-*.dll"))
    $base = Join-Path $From "ucrtbase.dll"
    if (-not [System.IO.File]::Exists($base) -or $sets.Count -eq 0) { throw ("目录里没有完整的 Universal CRT：" + $From) }
    foreach ($file in (@($base) + $sets | Sort-Object { [System.IO.Path]::GetFileName($_) })) {
        $name = [System.IO.Path]::GetFileName($file)
        [System.IO.File]::Copy($file, (Join-Path $To $name), $true)
        [ordered]@{ name = $name; sha256 = (Get-FileSha256 $file) }
    }
}

# 有 ._pth 时 Python 只按它找模块，不看环境变量和注册表。
function Get-PthName([string]$PythonVersion) {
    $parts = $PythonVersion.Split(".")
    return ("python" + $parts[0] + $parts[1] + "._pth")
}

function Get-PthText {
    return "DLLs`nLib`nLib/site-packages`n"
}

# uv export 的 requirements.txt 文本：每个包一段（名称==版本，后面是哈希）。返回名称、版本和整段文本。
function Read-Requirements([string]$Text) {
    $found = New-Object System.Collections.Generic.List[object]
    foreach ($line in ($Text -split "\r?\n")) {
        if ($line -match '^\s*(#|$)') { continue }
        if ($line -match '^([A-Za-z0-9._-]+)==([^\s;\\]+)') {
            $found.Add([pscustomobject]@{ Name = $Matches[1].ToLowerInvariant(); Version = $Matches[2]; Text = $line })
        } elseif ($line -match '^\s+--hash=' -and $found.Count -gt 0) {
            $found[$found.Count - 1].Text += "`n" + $line
        } else { throw ("requirements.txt 里有不认识的行：" + $line) }
    }
    return $found.ToArray()
}

# 几个服务的依赖装在同一个目录里，同一个包只能有一个版本；不同时报错，列出全部冲突。
function Merge-Requirements([string[]]$Texts) {
    $versions = @{}
    $kept = New-Object System.Collections.Generic.List[string]
    $conflicts = New-Object System.Collections.Generic.List[string]
    foreach ($item in @($Texts | ForEach-Object { Read-Requirements $_ })) {
        if (-not $versions.ContainsKey($item.Name)) {
            $versions[$item.Name] = $item.Version
            $kept.Add($item.Text)
        } elseif ($versions[$item.Name] -cne $item.Version) {
            $conflicts.Add($item.Name + " " + $versions[$item.Name] + " / " + $item.Version)
        }
    }
    if ($conflicts.Count -gt 0) { throw ("两份 uv.lock 锁定的版本不同，先统一再生成离线包：" + ($conflicts -join "，")) }
    return (($kept -join "`n") + "`n")
}

# 事件服务运行时引用的 co/client（签名、口令加密和各读取接口），不含它的测试。
function Copy-ClientModules([string]$Repo, [string]$SitePackages) {
    $target = Join-Path $SitePackages "co/client"
    [void][System.IO.Directory]::CreateDirectory($target)
    [System.IO.File]::Copy((Join-Path $Repo "co/__init__.py"), (Join-Path $SitePackages "co/__init__.py"), $true)
    foreach ($file in [System.IO.Directory]::GetFiles((Join-Path $Repo "co/client"), "*.py")) {
        [System.IO.File]::Copy($file, (Join-Path $target ([System.IO.Path]::GetFileName($file))), $true)
    }
}

# dist-info 的 METADATA 头部（第一个空行之前）。License 可能是整篇许可全文，只取一行的写法。
function Read-WheelMetadata([string]$Text) {
    $found = @{ Name = ""; Version = ""; "License-Expression" = ""; License = ""; Classifier = "" }
    foreach ($line in ($Text -split "\r?\n")) {
        if ($line.Length -eq 0) { break }
        if ($line -match '^(Name|Version|License-Expression): (.+)$') { $found[$Matches[1]] = $Matches[2].Trim() }
        elseif ($line -match '^(License): (.{1,60})$') { $found["License"] = $Matches[2].Trim() }
        elseif ($line -match '^(Classifier): License :: (?:OSI Approved :: )?(.+)$') { $found["Classifier"] = $Matches[2].Trim() }
    }
    if ($found["Name"] -eq "" -or $found["Version"] -eq "") { throw "METADATA 缺少名称或版本" }
    # 依次取许可表达式、一行的许可名称、分类标签。
    $license = @(@($found["License-Expression"], $found["License"], $found["Classifier"]) | Where-Object { $_ -ne "" }) + ""
    return [pscustomobject]@{ Name = $found["Name"]; Version = $found["Version"]; License = $license[0] }
}

function Test-LicenseFile([string]$Name) {
    return ($Name -match '^(LICEN[CS]E|COPYING|NOTICE|AUTHORS)([.\-_].*)?$')
}

# 把一个包 dist-info 里的许可文件复制到 licenses/<名称>-<版本>/，返回清单的一行。没有许可文件或许可名称时报错：不能带着不明许可的内容分发。
function Copy-WheelLicense([string]$DistInfo, [string]$LicenseDir) {
    $meta = Read-WheelMetadata ([System.IO.File]::ReadAllText((Join-Path $DistInfo "METADATA")))
    $target = Join-Path $LicenseDir ($meta.Name + "-" + $meta.Version)
    $count = 0
    foreach ($file in [System.IO.Directory]::GetFiles($DistInfo, "*", [System.IO.SearchOption]::AllDirectories)) {
        $name = [System.IO.Path]::GetFileName($file)
        if (-not (Test-LicenseFile $name)) { continue }
        [void][System.IO.Directory]::CreateDirectory($target)
        [System.IO.File]::Copy($file, (Join-Path $target $name), $true)
        $count++
    }
    if ($count -eq 0 -or $meta.License -eq "") { throw ("没有找到许可信息：" + $meta.Name) }
    return ($meta.Name + " " + $meta.Version + "  " + $meta.License + "  licenses/" + $meta.Name + "-" + $meta.Version + "/")
}

function Get-DistInfoDirs([string]$SitePackages) {
    return @([System.IO.Directory]::GetDirectories($SitePackages, "*.dist-info") | Sort-Object)
}

# 目录里某个包的版本号。
function Get-PackageVersion([string]$SitePackages, [string]$Name) {
    foreach ($dir in (Get-DistInfoDirs $SitePackages)) {
        $meta = Read-WheelMetadata ([System.IO.File]::ReadAllText((Join-Path $dir "METADATA")))
        if ($meta.Name -eq $Name) { return $meta.Version }
    }
    throw ("依赖目录里没有 " + $Name)
}

function Write-Utf8([string]$Path, [string]$Text) {
    [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding $false))
}
