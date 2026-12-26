#Requires -Version 5.1
# 停并删除 API 服务、程序和防火墙规则。设置、密钥、数据和日志保留。-Root、-ServiceName 要与安装时相同。
[CmdletBinding()]
param(
    # 运行目录。缺省 %ProgramData%\U8Co\api。
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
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
Set-Location -LiteralPath $here
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "ApiCommon.ps1")

function Uninstall-Api {
    $own = Assert-ApiService $ServiceName
    Assert-ApiTree $ServiceName
    if ($own) {
        [void](Stop-ApiService $ServiceName)
        Remove-ServiceEntry $ServiceName 30
    } else {
        Write-Host "服务不存在"
    }
    Remove-RuleOnUninstall $ServiceName $own
    foreach ($name in @("app.new", "app.old")) { Remove-AppDir $name }
    if ([System.IO.Directory]::Exists((Get-RuntimePath "app"))) {
        # 先改名再删：文件仍被占用时停在这里，不会只删掉一半。
        Move-AppDir "app" "app.old"
        Remove-AppDir "app.old"
        Write-Host "已删除程序"
    }
    $script:Result["kept"] = $script:RuntimeRoot
    Write-Host ("保留 " + $script:RuntimeRoot + "（config、keys、data、logs）。确认不再使用后可手工删除")
    Write-Host "完成"
}

Initialize-ScriptResult "uninstall-api" $ServiceName
try {
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
    if ($script:ApiAbsent) { Stop-Script "invalid" "-Root 要给 API 服务的运行目录" }
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-api-uninstall-" { Uninstall-Api } $Json
exit $script:ExitCode
