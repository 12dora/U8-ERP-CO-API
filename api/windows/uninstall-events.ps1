#Requires -Version 5.1
# 停并删除事件推送服务和程序。设置、密钥、状态库和日志保留，重装后接着推送。-Root、-ServiceName 要与安装时相同。
[CmdletBinding()]
param(
    # 运行目录。缺省 %ProgramData%\U8Co\events。
    [string]$Root = "",
    [string]$ServiceName = "u8co-events",
    # 本机桥的运行目录，只用来取得 U8 安装目录。
    [string]$BridgeRoot = "",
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
. (Join-Path $here "EventsCommon.ps1")

function Uninstall-Events {
    $own = Assert-EventsService $ServiceName
    Assert-EventsTree $ServiceName
    if ($own) {
        [void](Stop-EventsService $ServiceName)
        Remove-HostService $ServiceName
    } else {
        # 没有服务可以核对，要有事件推送服务的设置才删程序目录。
        $found = @("app", "app.new", "app.old" | Where-Object { [System.IO.Directory]::Exists((Get-EventsPath $_)) })
        if ($found.Count -gt 0 -and -not (Test-EventsInstalled)) { Stop-Script "invalid" ("服务 " + $ServiceName + " 不存在，" + $script:EventsRoot + " 里也没有事件推送服务的设置，没有删除任何东西。核对 -ServiceName 和 -Root") }
        Write-Host "服务不存在"
        Move-AppAside
    }
    Clear-OldApp
    $script:Result["kept"] = $script:EventsRoot
    Write-Host ("保留 " + $script:EventsRoot + "（config、data、logs）。确认不再使用后可手工删除")
    Write-Host "完成"
}

Initialize-ScriptResult "uninstall-events" $ServiceName
try {
    Initialize-EventsHome $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-events-uninstall-" { Uninstall-Events } $Json
exit $script:ExitCode
