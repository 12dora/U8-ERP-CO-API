#Requires -Version 5.1
# 桥与 API 服务的安装、卸载、改密钥、改访问范围脚本共用的函数。先 dot-source SafePath.ps1，再 dot-source 本文件。
# 在 64 位 Windows PowerShell 5.1（Server 2012 R2 起）和 PowerShell 7 上都要能运行。

# 安装脚本建的防火墙规则都带这个分组；只认名字和分组都对上的规则。
$script:FirewallGroup = "U8Co"

# ---- 结果与退出码 ----

function Initialize-ScriptResult([string]$Action, [string]$Service) {
    $script:Warnings = New-Object System.Collections.Generic.List[string]
    $script:Result = [ordered]@{ ok = $true; action = $Action; service = $Service }
    $script:FailureCode = ""
    $script:ExitCode = 0
    # 失败后放回原样时没成功的各步。
    $script:Unrecovered = @()
}

function Write-Warn([string]$Text) {
    Write-Host ("警告: " + $Text)
    $script:Warnings.Add($Text)
}

function Stop-Script([string]$Code, [string]$Message) {
    $script:FailureCode = $Code
    throw $Message
}

# 只含 ASCII 的一行 JSON：重定向后按什么代码页读都一样。
function ConvertTo-AsciiJson($Value) {
    $text = ConvertTo-Json -InputObject $Value -Depth 8 -Compress
    $out = New-Object System.Text.StringBuilder
    foreach ($c in $text.ToCharArray()) {
        if ([int]$c -lt 128) { [void]$out.Append($c) }
        else { [void]$out.Append("\u" + ([int]$c).ToString("x4")) }
    }
    return $out.ToString()
}

function Write-ScriptResult([bool]$Json) {
    if (-not $Json) { return }
    $script:Result["warnings"] = @($script:Warnings.ToArray())
    Write-Output (ConvertTo-AsciiJson $script:Result)
}

function Complete-Failure($ErrorRecord, [bool]$Json) {
    $code = $script:FailureCode
    if ([string]::IsNullOrEmpty($code)) { $code = "failed" }
    $failed = [ordered]@{ ok = $false; action = $script:Result["action"]; service = $script:Result["service"] }
    $message = [string]$ErrorRecord.Exception.Message
    if ($script:Unrecovered.Count -gt 0) { $message += "。恢复原设置时仍有失败项：" + ($script:Unrecovered -join "；") }
    $failed["error"] = [ordered]@{ code = $code; message = $message }
    if ($script:Result.Contains("log")) { $failed["log"] = $script:Result["log"] }
    # 写入策略脚本要把没确认的差异带给调用方。
    if ($script:Result.Contains("differences")) { $failed["differences"] = $script:Result["differences"] }
    $script:Result = $failed
    $script:ExitCode = 1
    Write-ScriptResult $Json
}

function Open-ScriptLog([string]$Prefix) {
    $dir = Assert-UnderStaging (Join-Path $script:StagingRoot "results")
    [void][System.IO.Directory]::CreateDirectory($dir)
    $log = Assert-UnderStaging (Join-Path $dir ($Prefix + (Get-Date -Format "yyyyMMdd-HHmmss") + ".log"))
    Start-Transcript -LiteralPath $log | Out-Null
    $script:Result["log"] = $log
}

# 检查运行条件，记日志，执行正文，结果放进 $script:ExitCode。
# $After 在日志关闭之后执行：只显示一次的内容（新密钥）不能进日志。
# $LogPrefix 为空时不记日志：-ValidateOnly 只核对，不在磁盘上留下任何东西。
function Invoke-LoggedScript([string]$ServiceName, [string]$LogPrefix, [scriptblock]$Body, [bool]$Json, [scriptblock]$After = {}) {
    $logging = $false
    try {
        if (-not (Test-Elevated)) { Stop-Script "not_admin" "请以管理员身份运行。" }
        Assert-PowerShell64
        Assert-ServiceName $ServiceName
        if ($LogPrefix -ne "") {
            Open-ScriptLog $LogPrefix
            $logging = $true
        }
        & $Body
        if ($logging) { Stop-Transcript | Out-Null }
        $logging = $false
        & $After
    } catch {
        Write-Host ("错误: " + $_.Exception.Message)
        if ($logging) { Stop-Transcript | Out-Null }
        Complete-Failure $_ $Json
        return
    }
    Write-ScriptResult $Json
}

# ---- 运行条件与参数 ----

function Assert-PowerShell64 {
    if ([Environment]::Is64BitProcess) { return }
    Stop-Script "needs_64bit" "请使用 64 位 Windows PowerShell 或 PowerShell 7"
}

function Test-Elevated {
    $current = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($current)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-ServiceName([string]$Name) {
    if ($Name -cmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z') { return }
    Stop-Script "invalid" "-ServiceName 仅可包含字母、数字、点、下划线、连字符，须以字母或数字开头，最长 64"
}

# 逗号或空白分隔都认：用 -File 调用时数组参数会整个变成一个字符串。
function Split-List([string[]]$Items) {
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($item in @($Items)) {
        foreach ($part in ([string]$item -split '[,\s]+')) {
            if ($part.Length -gt 0) { $list.Add($part) }
        }
    }
    return , $list.ToArray()
}

# 账套号、桥地址、共享密钥的格式各只有这里一份，接受的值与 API 服务（config.py）相同。
function Assert-AccountCodes([string[]]$Codes, [string]$Name) {
    foreach ($item in $Codes) {
        if ($item -notmatch '^[0-9]{3}\z') { Stop-Script "invalid" ($Name + " 必须是 3 位数字账套号：" + $item) }
    }
}

# http(s)://主机[:端口]/u8co，端口 1 到 65535，方括号里只能是 IPv6 地址；末尾多出的 / 不影响。
function Test-BridgeUrl([string]$Url) {
    if ($Url -match '[\s\x00-\x1f\x7f]') { return $false }
    $match = [regex]::Match($Url, '^(?i:https?)://(?:[^/?#]*@)?(?:\[([^\[\]]+)\]|[^/?#\[\]:@]+)(?::([0-9]*))?/u8co/*\z')
    if (-not $match.Success) { return $false }
    $port = $match.Groups[2].Value.TrimStart("0")
    if ($match.Groups[2].Value -ne "" -and ($port -eq "" -or $port.Length -gt 5 -or [int]$port -gt 65535)) { return $false }
    if (-not $match.Groups[1].Success) { return $true }
    $ip = $null
    return ([System.Net.IPAddress]::TryParse($match.Groups[1].Value, [ref]$ip) -and $ip.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetworkV6)
}

function Test-SecretText([string]$Text) {
    return ($Text -cmatch '^[0-9a-f]{64}\z')
}

function Test-ClientIp([string]$Text) {
    $ip = $null
    if (-not [System.Net.IPAddress]::TryParse($Text, [ref]$ip)) { return $false }
    return $ip.ToString() -ceq $Text
}

function Get-RuntimePath([string]$Name) {
    return (Assert-UnderRuntime (Join-Path $script:RuntimeRoot $Name))
}

# ---- 标准输入与口令 ----

$script:StandardInput = $null

# 标准输入按 UTF-8 读：[Console]::In 按控制台代码页读，Windows PowerShell 5.1 下中文口令会读错。
# 一次运行只用这一个读取器，读第二行时缓冲里的内容不会丢。
function Get-StandardInput {
    if ($null -eq $script:StandardInput) {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        $script:StandardInput = New-Object System.IO.StreamReader([Console]::OpenStandardInput(), $utf8, $true)
    }
    return $script:StandardInput
}

# 口令取文件或标准输入（-）的第一行。文件要给完整路径。
function Read-PasswordLine([string]$Source) {
    if ($Source -eq "-") { return [string](Get-StandardInput).ReadLine() }
    if (-not [System.IO.File]::Exists($Source)) { Stop-Script "invalid" ("口令文件不存在：" + $Source) }
    return ([System.IO.File]::ReadAllText($Source) -split "\r?\n")[0]
}

# ---- 运行本机程序 ----

function ConvertTo-QuotedArg([string]$Text) {
    if ($Text -ne "" -and $Text -notmatch '[\s"]') { return $Text }
    return ('"' + (($Text -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"')
}

# 运行一个程序并收回退出码、标准输出和标准错误；标准输入按 UTF-8（不带 BOM）给。
# 直接用 .NET 的 Process：PowerShell 5.1 重定向本机程序的标准错误会变成异常，管道输入按代码页转换。
# $Utf8：程序按 UTF-8 输出（Python）；不给时按控制台代码页读。
function Invoke-Captured([string]$Exe, [string[]]$Arguments, [string]$InputText = "", [switch]$Utf8) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $Exe
    $info.Arguments = (@($Arguments | ForEach-Object { ConvertTo-QuotedArg $_ }) -join " ")
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    if ($Utf8) {
        $info.StandardOutputEncoding = New-Object System.Text.UTF8Encoding $false
        $info.StandardErrorEncoding = New-Object System.Text.UTF8Encoding $false
    }
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $errors = $process.StandardError.ReadToEndAsync()
        $bytes = (New-Object System.Text.UTF8Encoding $false).GetBytes($InputText)
        try {
            $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
            $process.StandardInput.BaseStream.Flush()
            $process.StandardInput.Close()
        } catch [System.IO.IOException] {
            # 程序没读完输入就结束了，原因看退出码和标准错误。
            Write-Verbose "stdin closed"
        }
        $output = $process.StandardOutput.ReadToEnd()
        $process.WaitForExit()
        return [pscustomobject]@{ Code = $process.ExitCode; Out = $output.Trim(); Err = $errors.Result.Trim() }
    } finally {
        $process.Dispose()
    }
}

# 最后一行非空输出按 JSON 读。
function ConvertFrom-LastLine([string]$Text) {
    $lines = @($Text -split "\r?\n" | Where-Object { $_.Trim().Length -gt 0 })
    if ($lines.Count -eq 0) { throw "程序未输出结果" }
    return ($lines[$lines.Count - 1] | ConvertFrom-Json)
}

# ---- 服务 ----

# 5.1 和旧参数方式不转义本机程序参数里的引号，要自己加反斜杠；新方式由 PowerShell 处理。
function ConvertTo-NativeText([string]$Text) {
    $passing = Get-Variable -Name PSNativeCommandArgumentPassing -ValueOnly -ErrorAction SilentlyContinue
    if ($null -ne $passing -and [string]$passing -ne "Legacy") { return $Text }
    return $Text.Replace('"', '\"')
}

# $Text：Display、Description。新建用 New-Service（登录账户 LocalSystem），其他账户和已有的服务用 sc config 对齐。
function Set-ServiceEntry([string]$Name, [string]$BinPath, [string]$Account, $Text, [bool]$Exists) {
    if (-not $Exists) {
        New-Service -Name $Name -BinaryPathName $BinPath -StartupType Automatic -DisplayName $Text.Display -Description $Text.Description | Out-Null
        if ($Account -eq "LocalSystem") { return }
    }
    & sc.exe config $Name binPath= (ConvertTo-NativeText $BinPath) start= auto obj= $Account DisplayName= $Text.Display
    if ($LASTEXITCODE -ne 0) { throw "sc config 失败" }
    & sc.exe description $Name $Text.Description
    if ($LASTEXITCODE -ne 0) { throw "sc description 失败" }
}

# 缺省：前两次失败 60 秒后重启，一天内第三次起不再拉起（防止反复崩溃）。
function Set-ServiceFailure([string]$Name, [string]$Actions = "restart/60000/restart/60000//") {
    & sc.exe failure $Name reset= 86400 actions= $Actions
    if ($LASTEXITCODE -ne 0) { throw "sc failure 失败" }
}

# 返回停止前是否在运行。
function Get-ServiceProcess([string]$Name) {
    $entry = Get-CimInstance -ClassName Win32_Service -Filter ("Name='" + $Name + "'")
    if ($null -eq $entry -or $entry.ProcessId -eq 0) { return $null }
    try { return [System.Diagnostics.Process]::GetProcessById([int]$entry.ProcessId) } catch [System.ArgumentException] { return $null }
}

function Stop-ServiceIfRunning([string]$Name, [int]$Seconds) {
    $svc = Get-Service -Name $Name -ErrorAction SilentlyContinue
    if ($null -eq $svc) { return $false }
    if ($svc.Status -eq "Stopped") { return $false }
    $process = Get-ServiceProcess $Name
    Stop-Service -Name $Name -Force
    (Get-Service -Name $Name).WaitForStatus("Stopped", (New-TimeSpan -Seconds $Seconds))
    # 服务报告停止后进程还要收尾（桥要退出 U8），这时程序文件仍被占用。
    if ($null -ne $process -and -not $process.WaitForExit($Seconds * 1000)) { throw ("服务 " + $Name + " 已停止，但进程 " + $process.Id + " 未退出") }
    return $true
}

function Start-ServiceAndWait([string]$Name, [int]$Seconds) {
    $svc = Get-Service -Name $Name
    if ($svc.Status -ne "Running") { Start-Service -Name $Name }
    (Get-Service -Name $Name).WaitForStatus("Running", (New-TimeSpan -Seconds $Seconds))
    Write-Host "服务已运行"
}

function Remove-ServiceEntry([string]$Name, [int]$Seconds) {
    [void](Stop-ServiceIfRunning $Name $Seconds)
    & sc.exe delete $Name
    if ($LASTEXITCODE -ne 0) { throw "sc delete 失败" }
    Write-Host "已删除服务"
}

# ---- 桥的配置与健康检查 ----

function Read-BridgeConfig([string]$Root) {
    $path = Assert-UnderRoot $Root (Join-Path $Root "config.json")
    return (Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json)
}

function Get-ListenPrefix($Cfg) {
    $prefix = [string]$Cfg.listenPrefix
    if ([string]::IsNullOrWhiteSpace($prefix)) { throw "config.json 缺少 listenPrefix" }
    return $prefix
}

function Get-PortFromPrefix([string]$Prefix) {
    $match = [regex]::Match($Prefix, ":([0-9]+)/")
    if (-not $match.Success) { throw "listenPrefix 中未包含端口" }
    return $match.Groups[1].Value
}

function Get-ClientList($Cfg) {
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($item in @($Cfg.allowedClients)) {
        $text = [string]$item
        if ([string]::IsNullOrWhiteSpace($text)) { continue }
        $list.Add($text)
    }
    return , $list.ToArray()
}

function Test-UrlAcl([string]$Prefix) {
    $text = (& netsh.exe http show urlacl | Out-String)
    return ($text.IndexOf($Prefix, [System.StringComparison]::Ordinal) -ge 0)
}

function Add-UrlAcl([string]$Prefix) {
    if (Test-UrlAcl $Prefix) {
        Write-Host "urlacl 已存在"
        return
    }
    & netsh.exe http add urlacl $("url=" + $Prefix) "sddl=D:(A;;GX;;;SY)"
    if ($LASTEXITCODE -ne 0) { throw "urlacl 添加失败" }
    Write-Host "已添加 urlacl"
}

# 本机访问桥用的地址：通配主机换成 127.0.0.1，末尾带 /。
function Get-LocalBridgeUrl([string]$Prefix) {
    $url = $Prefix.Replace("://+", "://127.0.0.1").Replace("://*", "://127.0.0.1")
    if (-not $url.EndsWith("/")) { $url = $url + "/" }
    return $url
}

# 直连，不走代理。两个 PowerShell 版本都有这个类。
function Get-HttpText([string]$Url, [int]$Seconds) {
    $request = [System.Net.WebRequest]::Create($Url)
    $request.Proxy = $null
    $request.Timeout = $Seconds * 1000
    $request.ReadWriteTimeout = $Seconds * 1000
    $response = $request.GetResponse()
    try {
        if ([int]$response.StatusCode -ne 200) { return "" }
        $reader = New-Object System.IO.StreamReader($response.GetResponseStream(), [System.Text.Encoding]::UTF8)
        return $reader.ReadToEnd()
    } finally {
        $response.Close()
    }
}

function Wait-BridgeHealth([string]$Prefix) {
    $url = (Get-LocalBridgeUrl $Prefix) + "v1/health"
    $i = 0
    while ($i -lt 10) {
        try {
            if ((Get-HttpText $url 5).IndexOf('"ok":true', [System.StringComparison]::Ordinal) -ge 0) {
                Write-Host "健康检查通过"
                return
            }
        } catch {
            Start-Sleep -Seconds 1
        }
        $i = $i + 1
    }
    throw "健康检查失败"
}

# ---- 共享密钥 ----

function New-SecretHex {
    $bytes = New-Object byte[] 32
    $random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    return [System.BitConverter]::ToString($bytes).Replace("-", "").ToLowerInvariant()
}

# 已有文件保留原来的访问权限。
function Write-SecretFile([string]$Root, [string]$Path, [string]$Hex) {
    $bytes = (New-Object System.Text.UTF8Encoding $false).GetBytes($Hex + "`r`n")
    Write-SafeFile (Assert-UnderRoot $Root $Path) $bytes
}

function Assert-SecretText([string]$Text, [string]$From) {
    $value = $Text.Trim()
    if (Test-SecretText $value) { return $value }
    Stop-Script "invalid" ($From + " 的内容必须是 64 位小写十六进制")
}

# 密钥从文件读，"-" 为标准输入的第一行。密钥不进命令行。
function Read-SecretInput([string]$Source) {
    if ($Source -eq "-") { return (Assert-SecretText ([string](Get-StandardInput).ReadLine()) "标准输入") }
    if (-not [System.IO.File]::Exists($Source)) { Stop-Script "invalid" ("密钥文件不存在：" + $Source) }
    return (Assert-SecretText ([System.IO.File]::ReadAllText($Source)) $Source)
}

# 替换文件时所有者会变成当前账号，改回 Administrators（桥启动和各脚本都核对所有者）。
function Set-AdminOwner([string]$Path) {
    & icacls.exe $Path /setowner "*S-1-5-32-544" /T | Out-Null
    if ($LASTEXITCODE -ne 0) { throw ("icacls 设置所有者失败 " + $Path) }
}

# ---- 防火墙 ----

# 按规则名（-Name，不是显示名）找，只读。同名规则分组不是 U8Co 时拒绝；
# 旧版本建的规则没有分组，只在同名服务确认是自己的（$OwnService）时才当作自己的。
# 停服务之前先调用一次，避免停了才发现规则不能动。
function Find-OwnRule([string]$Name, [bool]$OwnService) {
    $rule = @(Get-NetFirewallRule -Name $Name -ErrorAction SilentlyContinue)
    if ($rule.Count -eq 0) { return $null }
    if ($rule[0].Group -eq $script:FirewallGroup) { return $rule[0] }
    if ([string]::IsNullOrEmpty($rule[0].Group) -and $OwnService) { return $rule[0] }
    if ([string]::IsNullOrEmpty($rule[0].Group)) {
        # 例如服务被手工删过：没法确认这条旧规则是自己的。此时文件和配置已写好，只差服务注册。
        throw ("防火墙规则 " + $Name + " 无分组，且同名服务不存在，无法确认是否为旧版本桥创建。确认后请手工删除：Remove-NetFirewallRule -Name '" + $Name + "'，然后重新运行本脚本")
    }
    throw ("防火墙规则 " + $Name + " 已存在但分组不是 " + $script:FirewallGroup + "，不是本脚本建的，拒绝修改")
}

# 准备改规则时用：旧版本没有分组的规则删掉，由调用方按新分组重建。来源名单要在这之前读好。
function Get-OwnRule([string]$Name, [bool]$OwnService) {
    $rule = Find-OwnRule $Name $OwnService
    if ($null -eq $rule -or $rule.Group -eq $script:FirewallGroup) { return $rule }
    $rule | Remove-NetFirewallRule
    Write-Host ("已删除旧版本创建的防火墙规则 " + $Name + "（无分组）")
    return $null
}

function Remove-NamedFirewall([string]$Name, [bool]$OwnService) {
    $rule = Get-OwnRule $Name $OwnService
    if ($null -eq $rule) { return }
    $rule | Remove-NetFirewallRule
    Write-Host ("已删除防火墙规则 " + $Name)
}

# 卸载时用：规则不是安装脚本建的只提示，不拒绝。
function Remove-RuleOnUninstall([string]$Name, [bool]$OwnService) {
    $rule = @(Get-NetFirewallRule -Name $Name -ErrorAction SilentlyContinue)
    if ($rule.Count -eq 0) {
        Write-Host ("防火墙规则不存在 " + $Name)
        return
    }
    $legacy = [string]::IsNullOrEmpty($rule[0].Group) -and $OwnService
    if ($rule[0].Group -ne $script:FirewallGroup -and -not $legacy) {
        Write-Warn ("防火墙规则 " + $Name + " 的分组不是 " + $script:FirewallGroup + "，不是安装脚本建的，未删除")
        return
    }
    $rule[0] | Remove-NetFirewallRule
    Write-Host ("已删除防火墙规则 " + $Name)
}

function Update-Firewall($Rule, [string]$Port, [string[]]$Clients) {
    $Rule | Set-NetFirewallRule -Direction Inbound -Action Allow -Profile Any -Enabled True
    $Rule | Get-NetFirewallPortFilter | Set-NetFirewallPortFilter -Protocol TCP -LocalPort $Port
    $Rule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $Clients
    Write-Host ("防火墙规则已对齐，端口 " + $Port)
}

function Write-FirewallProfileWarning {
    foreach ($item in @(Get-NetFirewallProfile)) {
        if ($item.Enabled) { continue }
        Write-Warn ("防火墙配置文件已关闭 " + $item.Name + "，规则可能不生效")
    }
}

# 本机回环不经过防火墙，规则里也不能写回环地址。
function Select-RemoteClient([string[]]$Clients) {
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($item in @($Clients)) {
        $ip = $null
        if ([System.Net.IPAddress]::TryParse($item, [ref]$ip) -and [System.Net.IPAddress]::IsLoopback($ip)) { continue }
        $list.Add($item)
    }
    return , $list.ToArray()
}

# 规则名就是服务名，分组固定 U8Co。来源为空时不开端口（远程地址为空等于放行所有地址），并删掉旧规则。
function Sync-Firewall([string]$Name, [string]$Port, [string[]]$Clients, [bool]$OwnService) {
    $remote = Select-RemoteClient $Clients
    if ($remote.Count -eq 0) {
        Remove-NamedFirewall $Name $OwnService
        if (@($Clients).Count -gt 0) { Write-Host "仅允许本机调用，未开放防火墙端口" }
        else { Write-Warn "allowedClients 为空，未开放防火墙端口；桥会拒绝所有来源" }
        return
    }
    $rule = Get-OwnRule $Name $OwnService
    if ($null -eq $rule) {
        New-NetFirewallRule -Name $Name -DisplayName $Name -Group $script:FirewallGroup -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port -RemoteAddress $remote -Profile Any | Out-Null
        Write-Host ("已新建防火墙规则 " + $Name + "，端口 " + $Port)
    } else {
        Update-Firewall $rule $Port $remote
    }
    Write-FirewallProfileWarning
}
