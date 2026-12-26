#Requires -Version 5.1
# 安装程序用：读取连接文件（*.u8co-connect），地址和账套以 JSON 输出，共享密钥只写进 -SecretFile。
# 与 ConnectionFile.ps1、InstallCommon.ps1 放在同一目录运行（安装程序的临时目录）。
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Path,
    # 已由调用方建好并收紧权限的文件，这里只覆盖内容。
    [Parameter(Mandatory = $true)][string]$SecretFile,
    # 口令所在文件，取第一行。
    [string]$PasswordFile = "",
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$here = $PSScriptRoot
. (Join-Path $here "InstallCommon.ps1")
. (Join-Path $here "ConnectionFile.ps1")
$MaxBytes = 65536

function Read-Document([string]$Text) {
    try { $document = $Text | ConvertFrom-Json } catch { $document = $null }
    if ($null -eq $document -or [string]$document.format -cne $script:ConnectFormat) { Stop-Script "invalid" "所选文件不是连接文件" }
    if ([string]$document.version -ne "1") { Stop-Script "invalid" "连接文件的版本较新，请使用新版安装程序" }
    return $document
}

function Read-Password {
    if ($PasswordFile -eq "") { Stop-Script "invalid" "连接文件设有口令，请填写口令" }
    return (Read-PasswordLine $PasswordFile)
}

function Assert-Iterations($Header) {
    $count = 0
    if ([int]::TryParse([string]$Header.iterations, [ref]$count) -and $count -ge 100000 -and $count -le 10000000) { return }
    Stop-Script "invalid" "连接文件的加密参数不正确"
}

# 要是字符串的数组：数字会被 PowerShell 悄悄转成文本。
function Assert-CodeList($Document, [string]$Name) {
    $value = $Document.$Name
    if ($value -is [array] -and @($value | Where-Object { $_ -isnot [string] }).Count -eq 0) { return }
    Stop-Script "invalid" ("连接文件中的 " + $Name + " 必须是三位账套号的列表")
}

# 与 u8co-api setup --connect 读连接文件时的核对相同。
function Assert-Connection($Document) {
    if (-not (Test-BridgeUrl ([string]$Document.bridge_url))) { Stop-Script "invalid" "连接文件中的地址不正确，应形如 http://192.0.2.10:18089/u8co" }
    if (-not (Test-SecretText ([string]$Document.secret))) { Stop-Script "invalid" "连接文件中的密钥格式不正确" }
    Assert-CodeList $Document "accounts"
    if ($Document.PSObject.Properties["read_only_accounts"]) { Assert-CodeList $Document "read_only_accounts" }
    $accounts = @($Document.accounts)
    $readOnly = @($Document.read_only_accounts | Where-Object { $null -ne $_ })
    Assert-AccountCodes ($accounts + $readOnly) "连接文件中的账套"
    foreach ($item in $readOnly) { if ($accounts -notcontains $item) { Stop-Script "invalid" ("连接文件中的只读账套 " + $item + " 不在允许的账套中") } }
}

function Read-Connection {
    if ((New-Object System.IO.FileInfo $Path).Length -gt $MaxBytes) { Stop-Script "invalid" "所选文件不是连接文件" }
    $document = Read-Document ([System.IO.File]::ReadAllText($Path))
    if ($null -ne $document.encryption) {
        Assert-Iterations $document.encryption
        $document = Read-Document (Unprotect-ConnectionText $document (Read-Password))
    } elseif ($PasswordFile -ne "" -and (Read-Password) -ne "") {
        # 没有保护的文件谁都能改：可能在传递中被换成了别人的地址和密钥。
        Stop-Script "invalid" "已填写口令，但连接文件未受口令保护：文件可能已被替换，拒绝使用"
    }
    Assert-Connection $document
    [System.IO.File]::WriteAllText($SecretFile, [string]$document.secret + "`r`n", (New-Object System.Text.UTF8Encoding $false))
    $script:Result["bridge_url"] = ([string]$document.bridge_url).TrimEnd("/")
    $script:Result["accounts"] = [string[]]@($document.accounts | Where-Object { $_ })
    $script:Result["read_only_accounts"] = [string[]]@($document.read_only_accounts | Where-Object { $_ })
}

Initialize-ScriptResult "read-connection" ""
try {
    Read-Connection
    Write-ScriptResult $Json
} catch {
    Write-Host ("错误: " + $_.Exception.Message)
    Complete-Failure $_ $Json
}
exit $script:ExitCode
