#Requires -Version 5.1
# 产品版本号：唯一来源是仓库根的 VERSION。构建脚本经这里读取，写进程序的版本属性。
# Windows PowerShell 5.1 和 PowerShell 7 都能用。

# 仓库里 VERSION 在本文件的上一级；部署套件里和本文件同级。两处都没有时返回空串。
function Get-ProductVersion {
    foreach ($dir in @($PSScriptRoot, (Split-Path -Parent $PSScriptRoot))) {
        $path = Join-Path $dir "VERSION"
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $text = ([System.IO.File]::ReadAllText($path)).Trim()
            if ($text -notmatch '^\d+\.\d+\.\d+$') {
                throw "VERSION 的内容应为 x.y.z: $path"
            }
            return $text
        }
    }
    return ""
}

# 程序里显示的版本号。发布流水线在构建前写 api/u8co_api/build.txt（release，或试构建的提交号），与 API 用同一个文件
# （u8co_api/build_info.py）；其他构建没有这个文件，版本号带 +local。
function Get-DisplayVersion([string]$Version) {
    $path = Join-Path (Split-Path -Parent $PSScriptRoot) "api/u8co_api/build.txt"
    $mark = "local"
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $text = ([System.IO.File]::ReadAllText($path)).Trim()
        if ($text.Length -le 40 -and $text -match '^[0-9A-Za-z]+(\.[0-9A-Za-z]+)*$') {
            $mark = $text
        }
    }
    if ($mark -ceq "release") {
        return $Version
    }
    return $Version + "+" + $mark
}

# 写出带版本属性的源文件，供 csc 一起编译；返回该文件。没有 VERSION 时不写，返回空。
function New-VersionSource([string]$Path) {
    $version = Get-ProductVersion
    if ($version -eq "") {
        Write-Warning "找不到 VERSION，程序不带版本号"
        return
    }
    $lines = @(
        'using System.Reflection;'
        ('[assembly: AssemblyVersion("' + $version + '.0")]')
        ('[assembly: AssemblyFileVersion("' + $version + '.0")]')
        ('[assembly: AssemblyInformationalVersion("' + (Get-DisplayVersion $version) + '")]')
    )
    [System.IO.File]::WriteAllLines($Path, [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
    return Get-Item -LiteralPath $Path
}
