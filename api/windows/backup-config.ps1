#Requires -Version 5.1
# 把这台计算机上桥、API 服务和事件推送服务的配置备份成一个口令保护的文件，换服务器或重装后用 restore-config.ps1 还原。
# 内容：桥的 config.json、secret.hex、sql.json、账套维护密钥、写入策略；API 的 config 和 keys 目录；事件推送服务的 config 目录。
# 不含日志、调用统计、事件推送服务的状态库、兼容基线和程序文件。
[CmdletBinding()]
param(
    # 备份文件（*.u8co-backup）。
    [string]$Out = "",
    # 口令所在文件（第一行），从标准输入读时写 -PasswordFile:-。口令至少 10 个字符，丢失后无法还原。
    [string]$PasswordFile = "",
    # 覆盖已有的文件。
    [switch]$Force,
    # API 服务和桥的运行目录，缺省 %ProgramData%\U8Co 下的 api、u8co。写 none 表示本机没有装这一侧。
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    # 事件推送服务的运行目录和服务名。省略目录时，桥和 API 都在缺省目录才用缺省的 %ProgramData%\U8Co\events；none 表示没有装。
    [string]$EventsRoot = "",
    [string]$EventsServiceName = "u8co-events",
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
. (Join-Path $here "EventsCommon.ps1")
. (Join-Path $here "ConnectionFile.ps1")
. (Join-Path $here "BackupCommon.ps1")

function Backup-Config([string]$Target) {
    if ($Target -eq "") { Stop-Script "invalid" "须使用 -Out 指定备份文件" }
    if ((Test-Path -LiteralPath $Target) -and -not $Force) { Stop-Script "invalid" ("文件已存在，如需覆盖请加 -Force：" + $Target) }
    Assert-ServiceName $EventsServiceName
    $password = Get-BackupPassword $PasswordFile
    $parts = Get-PresentParts $ServiceName $EventsServiceName
    if ($parts.Count -eq 0) { Stop-Script "invalid" "本机未找到桥、API 服务或事件推送服务的配置" }
    Write-PrivateText $Target (ConvertTo-BackupContent $parts $password)
    $script:Result["file"] = $Target
    $script:Result["parts"] = @($parts | ForEach-Object { $_.name })
    Write-Host ("已写入 " + $Target + "。文件包含全部密钥，请妥善保存；口令丢失后无法还原。")
}

Initialize-ScriptResult "backup-config" $ServiceName
try {
    $target = ""
    if ($Out -ne "") { $target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out) }
    if ($PasswordFile -ne "" -and $PasswordFile -ne "-") { $PasswordFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PasswordFile) }
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
    Initialize-EventsRoot $EventsRoot
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-backup-" { Backup-Config $target } $Json
exit $script:ExitCode
