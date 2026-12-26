#Requires -Version 5.1
# 停并删除桥服务、程序、urlacl 和防火墙规则。config.json、secret.hex、sql.json 和日志保留。
# -Root、-ServiceName 要与安装时相同。
[CmdletBinding()]
param(
    # 运行目录。缺省 %ProgramData%\U8Co\u8co。
    [string]$Root = "",
    # 服务名；防火墙规则同名（分组 U8Co）。已有同名服务必须是本运行目录的桥，否则拒绝删除。
    [string]$ServiceName = "u8co",
    # 只在运行目录里没有 config.json 时使用，用来拼出要删的 urlacl：http://+:<Port>/u8co/。
    # 不给时不删 urlacl：缺省端口上登记的可能是另一套安装。
    [ValidateRange(1, 65535)][int]$Port = 18089,
    # U8 安装目录，与安装时相同；已有 config.json 时以其中的 u8Home 为准。脚本拒绝在这里（以及它所在的非系统盘）写文件。
    [string]$U8Home = "C:\U8SOFT",
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII），供安装程序和管理工具读取。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
Set-Location -LiteralPath $here
$common = Split-Path -Parent $here
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
Initialize-ScriptResult "uninstall" $ServiceName
try {
    Initialize-BridgeStaging $here $Root $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
$RuntimeDir = $script:RuntimeRoot
$PortGiven = $PSBoundParameters.ContainsKey("Port")

# 返回空串表示不知道这套安装登记的是哪个地址。
function Read-Prefix {
    $fallback = ""
    if ($PortGiven) { $fallback = "http://+:" + $Port + "/u8co/" }
    $path = Get-RuntimePath "config.json"
    if (-not [System.IO.File]::Exists($path)) { return $fallback }
    $cfg = Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json
    $prefix = [string]$cfg.listenPrefix
    if ([string]::IsNullOrWhiteSpace($prefix)) { return $fallback }
    return $prefix
}

function Remove-UrlAcl([string]$Prefix) {
    if (-not (Test-UrlAcl $Prefix)) {
        Write-Host "urlacl 不存在"
        return
    }
    & netsh.exe http delete urlacl $("url=" + $Prefix)
    if ($LASTEXITCODE -ne 0) { throw "urlacl 删除失败" }
    Write-Host "已删除 urlacl"
}

# 同名服务必须是这个运行目录的桥（Assert-BridgeService），否则抛错，不停也不删。
function Remove-BridgeService {
    if (-not (Assert-BridgeService $ServiceName)) {
        Write-Host "服务不存在"
        return
    }
    Remove-ServiceEntry $ServiceName 30
}

function Remove-BridgeFile([string]$Name) {
    $path = Get-RuntimePath ("bin\" + $Name)
    if ([System.IO.File]::Exists($path)) {
        Remove-Item -LiteralPath $path -Force
        Write-Host ("已删除 " + $Name)
        return
    }
    Write-Host ($Name + " 不存在")
}

function Write-Kept {
    Write-Host ("保留 " + $RuntimeDir + "（config.json、secret.hex、sql.json 和 logs）")
    Write-Host "如需删除该目录，请确认不再使用并已备份审计记录，再手工执行："
    Write-Host ('  $root = [System.IO.Path]::GetFullPath("' + $RuntimeDir + '")')
    Write-Host ('  if ($root -ne "' + $RuntimeDir + '") { throw "拒绝删除" }')
    Write-Host "  Remove-Item -LiteralPath `$root -Recurse -Force"
}

function Uninstall-Bridge {
    $prefix = Read-Prefix
    $ownService = Assert-BridgeService $ServiceName
    Remove-BridgeService
    Remove-BridgeFile "u8co-bridge.exe"
    Remove-BridgeFile "u8co-bridge.exe.config"
    if ($prefix -ne "") { Remove-UrlAcl $prefix }
    else { Write-Warn "未找到 config.json，未删除 urlacl；需要时请加 -Port 指定监听端口" }
    Remove-RuleOnUninstall $ServiceName $ownService
    Write-Kept
    $script:Result["kept"] = $RuntimeDir
    Write-Host "完成,请通知管理员"
}

Invoke-LoggedScript $ServiceName "u8co-uninstall-" { Uninstall-Bridge } $Json
exit $script:ExitCode
