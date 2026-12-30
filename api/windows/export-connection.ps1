#Requires -Version 5.1
# 在装桥的计算机上导出连接文件（*.u8co-connect），给另一台计算机上的 u8co-api setup 用。
# 文件里有共享密钥：只给当前账户、SYSTEM 和 Administrators 读；经安全渠道传给目标计算机，导入后两边都删除。
# -ClientAddress 把目标计算机的 IP 加进桥的 allowedClients（经 set-access.ps1，会重启服务）。
[CmdletBinding()]
param(
    [string]$OutFile = "",
    # 目标计算机的 IP（桥看到的来源地址），逗号分隔。不给则不改访问名单。
    [string[]]$ClientAddress = @(),
    # 目标计算机访问本机用的地址（IP 或主机名）。不给时按到目标计算机的路由取本机地址。
    [string]$BridgeHost = "",
    # 写进文件的账套，缺省为桥允许的全部账套。
    [string[]]$Accounts = @(),
    # 口令保护：-AskPassword 现场输入两次，-PasswordFile 读文件第一行（从标准输入读时写 -PasswordFile:-）。
    [switch]$AskPassword,
    [string]$PasswordFile = "",
    # 覆盖已有的文件。
    [switch]$Force,
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    [string]$U8Home = "",
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII）。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$here = $PSScriptRoot
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "ConnectionFile.ps1")
. (Join-Path $here "ConnectionCommon.ps1")

function ConvertFrom-Secure([securestring]$Value) {
    $pointer = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try { return [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
}

function Get-ExportPassword {
    if ($AskPassword -and $PasswordFile -ne "") { Stop-Script "invalid" "-AskPassword 和 -PasswordFile 仅可使用一项" }
    if ($PasswordFile -ne "") {
        $line = Read-PasswordLine $PasswordFile
        if ($line -eq "") { Stop-Script "invalid" "口令文件或标准输入的第一行为空" }
        return $line
    }
    if (-not $AskPassword) { return "" }
    $first = ConvertFrom-Secure (Read-Host "连接文件口令" -AsSecureString)
    if ($first -eq "" -or $first -cne (ConvertFrom-Secure (Read-Host "再输入一次" -AsSecureString))) { Stop-Script "invalid" "口令为空或两次输入不一致" }
    return $first
}

function Get-OutputPath {
    $path = $OutFile
    if ($path -eq "") { $path = "u8co.u8co-connect" }
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path)
    if ((Test-Path -LiteralPath $path) -and -not $Force) { Stop-Script "invalid" ("文件已存在，如需覆盖请加 -Force：" + $path) }
    return $path
}

function Export-Connection {
    if (-not (Test-Elevated)) { Stop-Script "not_admin" "请以管理员身份运行。" }
    Assert-PowerShell64
    $clients = @(Split-List $ClientAddress | ForEach-Object { $_ })
    foreach ($item in $clients) { if (-not (Test-ClientIp $item)) { Stop-Script "invalid" ("-ClientAddress 须填写 IP 地址：" + $item) } }
    $path = Get-OutputPath
    $facts = Read-BridgeFacts $BridgeRoot
    $accountList = Get-ExportAccounts $facts.Config $Accounts
    $url = Get-BridgeUrl $facts.Prefix $BridgeHost $clients
    $password = Get-ExportPassword
    $options = [pscustomobject]@{
        BridgeRoot        = $facts.Root
        BridgeServiceName = $BridgeServiceName
        Root              = $Root
        ServiceName       = $ServiceName
        U8Home            = $U8Home
    }
    $allowed = @(Add-BridgeClients $here $facts.Config $clients $options)
    if (@($allowed | Where-Object { $_ -and $_ -ne "127.0.0.1" -and $_ -ne "::1" }).Count -eq 0) {
        Write-Warn "桥的 allowedClients 中无其他计算机，目标计算机将被拒绝：请使用 -ClientAddress 添加其 IP"
    }
    $connection = New-BridgeConnection $url $facts $accountList
    Write-PrivateText $path (ConvertTo-ConnectionContent $connection $password)
    if ($password -eq "") { Write-Warn "连接文件未受口令保护，获取该文件即可获得桥的共享密钥" }
    Write-Host ("已写入 " + $path)
    Write-Host "请经安全渠道传至目标计算机，导入（u8co-api setup --connect）后删除双方文件。"
    $script:Result["file"] = $path
    $script:Result["bridge_url"] = $url
    $script:Result["accounts"] = @($accountList.All)
    $script:Result["protected"] = ($password -ne "")
    $script:Result["clients"] = @($allowed)
}

Initialize-ScriptResult "export-connection" $BridgeServiceName
try {
    if ($PasswordFile -ne "" -and $PasswordFile -ne "-") { $PasswordFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PasswordFile) }
    Export-Connection
    Write-ScriptResult $Json
} catch {
    Write-Host ("错误: " + $_.Exception.Message)
    Complete-Failure $_ $Json
}
exit $script:ExitCode
