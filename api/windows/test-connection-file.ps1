#Requires -Version 5.1
# 核对 ConnectionFile.ps1、BackupCommon.ps1 与 Linux 侧的写法一致（api/tests/connection_vectors.json）。不需要管理员，不改任何东西。
[CmdletBinding()]
param([string]$Vectors = "")
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "ConnectionFile.ps1")
. (Join-Path $PSScriptRoot "BackupCommon.ps1")
if ([string]::IsNullOrWhiteSpace($Vectors)) { $Vectors = Join-Path (Join-Path (Split-Path -Parent $PSScriptRoot) "tests") "connection_vectors.json" }
$failed = 0

function Assert-Equal([string]$Name, [string]$Want, [string]$Got) {
    if ($Want -ceq $Got) { return }
    Write-Host ("失败: " + $Name)
    $script:failed += 1
}

function Test-Fields([string]$Name, $Want, [string]$Text) {
    $got = ConvertFrom-Json $Text
    foreach ($key in "bridge_url", "secret", "bridge_version") { Assert-Equal ($Name + " " + $key) $Want.$key $got.$key }
    Assert-Equal ($Name + " accounts") (@($Want.accounts) -join ",") (@($got.accounts) -join ",")
    Assert-Equal ($Name + " read_only_accounts") (@($Want.read_only_accounts) -join ",") (@($got.read_only_accounts) -join ",")
}

# 备份：容器按备份的 format 加解密；引用文件的设置和机器相关的值两边一致。
function Test-BackupVectors($Data) {
    foreach ($vector in @($Data.backup_vectors)) {
        $made = Protect-ConnectionText $vector.plaintext $vector.password ([Convert]::FromBase64String($vector.salt)) ([Convert]::FromBase64String($vector.iv)) $vector.iterations $script:BackupFormat
        Assert-Equal ($vector.name + " data") $vector.envelope.data $made.data
        Assert-Equal ($vector.name + " tag") $vector.envelope.tag $made.tag
        Assert-Equal ($vector.name + " 解密") $vector.plaintext (Unprotect-ConnectionText $vector.envelope $vector.password $script:BackupFormat)
    }
    $layout = $Data.backup_layout
    Assert-Equal "file_settings" (@($layout.file_settings) -join ",") ($script:FileSettings -join ",")
    foreach ($name in "bridge", "api", "events") { Assert-Equal ("machine " + $name) (@($layout.machine.$name) -join ",") (@($script:MachineValues[$name]) -join ",") }
}

$data = Get-Content -LiteralPath $Vectors -Raw -Encoding UTF8 | ConvertFrom-Json
Test-BackupVectors $data
$all = @($data.vectors)
foreach ($vector in $all) {
    Test-Fields ($vector.name + " 明文") $vector.connection (New-ConnectionText $vector.connection)
    if ([string]::IsNullOrEmpty($vector.password)) { continue }
    $made = Protect-ConnectionText $vector.plaintext $vector.password ([Convert]::FromBase64String($vector.salt)) ([Convert]::FromBase64String($vector.iv)) $vector.iterations
    Assert-Equal ($vector.name + " data") $vector.envelope.data $made.data
    Assert-Equal ($vector.name + " tag") $vector.envelope.tag $made.tag
    Assert-Equal ($vector.name + " 解密") $vector.plaintext (Unprotect-ConnectionText $vector.envelope $vector.password)
}
Write-Host ("核对 " + $all.Count + " 组向量，失败 " + $failed + " 项")
if ($failed -gt 0) { exit 1 }
exit 0
