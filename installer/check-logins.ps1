#Requires -Version 5.1
# 安装程序用：用本机已安装的桥（--login-check）逐个测试推送设置里的操作员能否登录 U8，不改动任何设置。
# 与 InstallCommon.ps1 放在同一目录运行（安装程序的临时目录）。登录失败不算脚本失败，列在结果的 failed 里。
[CmdletBinding()]
param(
    # 与 install-events.ps1 的 -SettingsFile 相同。
    [Parameter(Mandatory = $true)][string]$SettingsFile,
    [Parameter(Mandatory = $true)][string]$BridgeRoot,
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
. (Join-Path $PSScriptRoot "InstallCommon.ps1")

# 解析错误的原文可能带出口令，不转述。
function Read-Accounts {
    try { $document = [System.IO.File]::ReadAllText($SettingsFile) | ConvertFrom-Json } catch { Stop-Script "invalid" "无法读取推送设置文件，或文件不是有效的 JSON" }
    return @($document.accounts | Where-Object { $null -ne $_ })
}

# 事件推送服务登录时用的年度和日期：没写年度为当年，其他年度用该年最后一天。
function Get-LoginPeriod([string]$Year, [datetime]$Today) {
    $current = $Today.ToString("yyyy", [cultureinfo]::InvariantCulture)
    if ($Year -eq "" -or $Year -eq $current) { return @($current, $Today.ToString("yyyy-MM-dd", [cultureinfo]::InvariantCulture)) }
    return @($Year, ($Year + "-12-31"))
}

# 返回失败原因，成功为空串。
function Test-Login($Account) {
    $period = Get-LoginPeriod ([string]$Account.year) (Get-Date)
    $arguments = @("--login-check", "--root", $BridgeRoot, "--acc", [string]$Account.acc, "--year", $period[0],
        "--operator", [string]$Account.operator, "--date", $period[1], "--json")
    $run = Invoke-Captured (Join-Path $BridgeRoot "bin\u8co-bridge.exe") $arguments ([string]$Account.password + "`n")
    try { $answer = ConvertFrom-LastLine $run.Out } catch { return ("未返回结果，退出码 " + $run.Code) }
    if ($answer.ok) { return "" }
    return [string]$answer.message
}

function Test-Logins {
    $failed = New-Object System.Collections.Generic.List[object]
    foreach ($account in @(Read-Accounts)) {
        $reason = Test-Login $account
        if ($reason -ne "") { $failed.Add([ordered]@{ acc = [string]$account.acc; message = $reason }) }
    }
    $script:Result["failed"] = @($failed.ToArray())
}

Initialize-ScriptResult "check-logins" ""
try {
    Test-Logins
    Write-ScriptResult $Json
} catch {
    Write-Host ("错误: " + $_.Exception.Message)
    Complete-Failure $_ $Json
}
exit $script:ExitCode
