#Requires -Version 5.1
# 由 smoke.ps1 用 Windows PowerShell 5.1 启动：加载已安装的管理工具，用它自己的类完成界面上的操作，脚本的调用方式与管理工具完全相同。
# 单独一个进程：加载后程序文件被占用，要在更新和卸载之前退出。任何一项不通过时退出码不为 0。
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$ApiService,
    # 放备份文件的目录。
    [Parameter(Mandatory = $true)][string]$WorkDir,
    [Parameter(Mandatory = $true)][string]$PushUrl
)
$ErrorActionPreference = "Stop"
[void][System.Reflection.Assembly]::LoadFrom($Exe)
# 管理工具从自己所在的目录逐级向上找脚本。
[AppDomain]::CurrentDomain.SetData("APPBASE", (Split-Path -Parent $Exe))

function Assert-True([bool]$Value, [string]$What) {
    if (-not $Value) { throw ("未通过：" + $What) }
    Write-Host ("通过 " + $What)
}

function Test-Backup($Maintenance) {
    $request = New-Object U8CoManager.RestoreRequest
    $request.File = Join-Path $WorkDir "管理工具 1.u8co-backup"
    $request.Password = "口令 Test-12345"
    [void]$Maintenance.Backup($request.File, $request.Password)
    Assert-True ((Get-Item -LiteralPath $request.File).Length -gt 0) "管理工具：备份"
    Assert-True ($Maintenance.Inspect($request).Lines.Count -gt 0) "管理工具：查看备份"
    $request.Password = "wrong"
    $refused = ""
    try { [void]$Maintenance.Inspect($request) } catch { $refused = $_.Exception.GetBaseException().Message }
    Write-Host ("口令错误时的说明：" + $refused)
    # 脚本没有运行时也会报错，所以要核对说明本身。
    Assert-True ($refused.Contains("口令不正确")) "管理工具：拒绝错误的备份密码"
}

function Test-Policy($Policy) {
    $document = '{"version": 1, "unlisted": "allow", "freeze": {"global": false, "accounts": [], "reason": "示例 1"}}'
    $confirmed = [string[]]@($Policy.Check($document) | Where-Object { $_.Widens } | ForEach-Object { $_.Id })
    [void]$Policy.Save($document, $Policy.Show().Revision, $confirmed)
    $view = $Policy.Show()
    Assert-True ([string]$view.State -eq "On" -and $view.Document.Contains("示例 1")) "管理工具：保存写入规则"
}

function Test-Events($Events) {
    [void]$Events.SaveUrl($PushUrl)
    $login = New-Object U8CoManager.EventLogin
    $login.Account = "802"
    $login.Operator = "op002"
    $login.Password = "口令 Test-12345"
    [void]$Events.SaveAccount($login)
    $settings = $Events.Settings()
    Assert-True ($settings.Url -ceq $PushUrl) "管理工具：保存推送地址"
    Assert-True (@($settings.Accounts | Where-Object { $_.Account -eq "802" -and $_.Operator -eq "op002" }).Count -eq 1) "管理工具：保存推送账套"
}

$source = New-Object U8CoManager.MachineSource
$place = @($source.Find() | Where-Object { $_.ApiService -eq $ApiService })[0]
Assert-True ($null -ne $place -and $place.HasEvents) "管理工具：找到 API 服务和事件推送服务"
$backend = $source.Open($place)
Test-Backup $backend.Maintenance
Test-Policy $backend.Policy
Test-Events $backend.Events
