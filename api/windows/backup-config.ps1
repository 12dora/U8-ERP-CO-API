#Requires -Version 5.1
# 把这台计算机上桥和 API 服务的配置备份成一个口令保护的文件，换服务器或重装后用 restore-config.ps1 还原。
# 内容：桥的 config.json、secret.hex、sql.json、账套维护密钥、写入策略；API 的 config 和 keys 目录。
# 不含日志、调用统计、兼容基线和程序文件。
[CmdletBinding()]
param(
    # 备份文件（*.u8co-backup）。
    [string]$Out = "",
    # 口令所在文件（第一行），- 为标准输入。口令至少 10 个字符，丢失后无法还原。
    [string]$PasswordFile = "",
    # 覆盖已有的文件。
    [switch]$Force,
    # API 服务和桥的运行目录，缺省 %ProgramData%\U8Co 下的 api、u8co。写 none 表示本机没有装这一侧。
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    [string]$U8Home = "C:\U8SOFT",
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII），供安装程序和管理工具读取。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$ProgressPreference = "SilentlyContinue"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "ApiCommon.ps1")
. (Join-Path $here "ConnectionFile.ps1")
. (Join-Path $here "BackupCommon.ps1")

function Backup-Config([string]$Target) {
    if ($Target -eq "") { Stop-Script "invalid" "要用 -Out 给出备份文件" }
    if ((Test-Path -LiteralPath $Target) -and -not $Force) { Stop-Script "invalid" ("文件已存在，要覆盖请加 -Force：" + $Target) }
    $password = Get-BackupPassword $PasswordFile
    $parts = Get-PresentParts $ServiceName
    if ($parts.Count -eq 0) { Stop-Script "invalid" "这台计算机上没有桥和 API 服务的配置" }
    Write-PrivateText $Target (ConvertTo-BackupContent $parts $password)
    $script:Result["file"] = $Target
    $script:Result["parts"] = @($parts | ForEach-Object { $_.name })
    Write-Host ("已写入 " + $Target + "。里面有全部密钥，妥善保存；口令丢失后无法还原。")
}

Initialize-ScriptResult "backup-config" $ServiceName
try {
    $target = ""
    if ($Out -ne "") { $target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out) }
    if ($PasswordFile -ne "" -and $PasswordFile -ne "-") { $PasswordFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PasswordFile) }
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-backup-" { Backup-Config $target } $Json
exit $script:ExitCode
