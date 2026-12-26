#Requires -Version 5.1
# API 服务和事件推送服务的安装脚本共用的函数：服务账户、目录权限、离线包、程序目录的更换和放回、服务登记、健康检查。
# 由 ApiCommon.ps1、EventsCommon.ps1 加载；先 dot-source SafePath.ps1 和 InstallCommon.ps1。
# 正在安装或卸载的服务的运行目录是 $script:RuntimeRoot；本机桥的是 $script:BridgeRoot，没有桥时为空串。

$script:SumsName = "SHA256SUMS"
# 运行目录的参数写 none：本机没有装这一侧，不按缺省目录去找（那里可能是另一套安装）。
$script:NotInstalled = "none"
# 本次换程序时：原来的程序已移到 app.old；新程序已放到 app。
$script:AppMoved = $false
$script:AppPlaced = $false

# 有本机桥时先按它的 config.json 决定保护哪个 U8 目录和盘（与桥的脚本同一套检查），再定服务的运行目录。
# $Options：Label（报错时的服务名称）、Home（U8 安装目录）、Explicit（调用方明确给了 U8 安装目录）。
function Initialize-ServiceRoot([string]$ScriptDir, [string]$Root, [string]$BridgeRoot, $Options) {
    $noBridge = ($BridgeRoot -eq $script:NotInstalled)
    if ([string]::IsNullOrWhiteSpace($BridgeRoot) -or $noBridge) { $BridgeRoot = Get-DefaultRuntimeRoot }
    $bridge = Resolve-DriveDir $BridgeRoot "桥的运行目录"
    $own = Resolve-DriveDir $Root "运行目录"
    if ((Test-PathWithin $own $bridge) -or (Test-PathWithin $bridge $own)) { Stop-Script "invalid" ($Options.Label + " 与桥的运行目录不能相同或互相包含") }
    $script:BridgeRoot = ""
    if (-not $noBridge -and [System.IO.File]::Exists((Join-Path $bridge "config.json"))) {
        Initialize-BridgeStaging $ScriptDir $bridge $Options.Home $Options.Explicit
        $script:BridgeRoot = $bridge
        Set-RuntimeRoot $own
    } else {
        Initialize-Staging $ScriptDir $own $Options.Home
    }
}

function Assert-WindowsVersion([string]$Label) {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    $version = [version]$os.Version
    if ([Environment]::Is64BitOperatingSystem -and $version -ge [version]"6.3") { return }
    Stop-Script "unsupported_windows" ($Label + "需要 64 位 Windows Server 2012 R2、Windows 8.1 或更新的系统，本机版本 " + $os.Version)
}

# 服务 SID 由服务名算出：S-1-5-80 加「大写服务名的 UTF-16LE 的 SHA-1」按小端分成的五个数。不依赖服务已登记，也不依赖系统语言。
function Get-ServiceSid([string]$Name) {
    $sha = [System.Security.Cryptography.SHA1]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::Unicode.GetBytes($Name.ToUpperInvariant())) } finally { $sha.Dispose() }
    $parts = @(0, 4, 8, 12, 16 | ForEach-Object { [System.BitConverter]::ToUInt32($hash, $_) })
    return ("S-1-5-80-" + ($parts -join "-"))
}

# ---- 目录与权限 ----

# 只给 SYSTEM、Administrators 完全控制，服务账户 $Right（RX、R 或 M）；子项继承。
function Set-DirAccess([string]$Dir, [string]$ServiceSid, [string]$Right) {
    [void][System.IO.Directory]::CreateDirectory($Dir)
    # 不用 icacls：服务登记之前，Windows Server 2012 R2 的 icacls 认不出它的 SID（No mapping between account names and security IDs）。
    $names = @{ R = "Read"; RX = "ReadAndExecute"; M = "Modify" }
    $grants = @{ "S-1-5-18" = "FullControl"; "S-1-5-32-544" = "FullControl"; $ServiceSid = $names[$Right] }
    Set-Acl -LiteralPath $Dir -AclObject (New-ClosedAcl $grants $true)
}

# 目录里的文件一律改为继承目录的权限（移动进来的文件会带着原来的权限），所有者改为 Administrators。
function Reset-FileAccess([string]$Dir) {
    foreach ($file in [System.IO.Directory]::GetFiles($Dir)) {
        & icacls.exe $file /reset | Out-Null
        if ($LASTEXITCODE -ne 0) { throw ("icacls 授权失败 " + $file) }
    }
    Set-AdminOwner $Dir
}

# 已有的密钥文件只留 SYSTEM、Administrators，$ReaderSid 可读（空串为没有）。替换文件会沿用原文件的权限，写新密钥之前调用。
function Set-SecretAccess([string]$Path, [string]$ReaderSid) {
    if (-not [System.IO.File]::Exists($Path)) { return }
    $grants = @{ "S-1-5-18" = "FullControl"; "S-1-5-32-544" = "FullControl" }
    if ($ReaderSid -ne "") { $grants[$ReaderSid] = "Read" }
    Set-Acl -LiteralPath $Path -AclObject (New-ClosedAcl $grants $false)
}

# 执行运行目录里的程序、按其中的内容改服务之前，先核对它的上级和其中对象的所有者。
function Assert-ServiceTree([string]$Root, [string]$ServiceName) {
    Assert-SafeAncestors $Root
    Assert-ExistingOwners $Root @(Get-ServiceSid $ServiceName)
}

function Write-NewFile([string]$Name, [string]$Text) {
    $path = Get-RuntimePath $Name
    if ([System.IO.File]::Exists($path)) { return $false }
    [System.IO.File]::WriteAllText($path, $Text, (New-Object System.Text.UTF8Encoding $false))
    Write-Host ("已写入 " + $Name)
    return $true
}

# 目录下的相对路径（/ 分隔）；不在目录下为空串。
function Get-RelativeName([string]$Root, [string]$Full) {
    $prefix = $Root.TrimEnd("\", "/") + [System.IO.Path]::DirectorySeparatorChar
    if (-not $Full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) { return "" }
    return $Full.Substring($prefix.Length).Replace("\", "/")
}

# ---- 离线包 ----

function Get-PayloadDir([string]$Payload) {
    $source = $Payload
    if ($source -eq "") { $source = Join-Path $PSScriptRoot "out\payload" }
    return [System.IO.Path]::GetFullPath($source)
}

function Get-FileSha256([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [System.IO.File]::OpenRead($Path)
    try { return [System.BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "").ToLowerInvariant() }
    finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}

# 每行「SHA-256、两个空格、用 / 分隔的相对路径」，按路径排序；不含清单自己。
function Get-PayloadSums([string]$Dir) {
    $base = [System.IO.Path]::GetFullPath($Dir).TrimEnd("\", "/")
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($file in [System.IO.Directory]::GetFiles($base, "*", [System.IO.SearchOption]::AllDirectories)) {
        $name = $file.Substring($base.Length + 1).Replace("\", "/")
        if ($name -cne $script:SumsName) { $names.Add($name) }
    }
    $names.Sort([System.StringComparer]::Ordinal)
    return @($names | ForEach-Object { (Get-FileSha256 (Join-Path $base $_)) + "  " + $_ })
}

function Read-PayloadSums([string]$Dir) {
    $path = Join-Path $Dir $script:SumsName
    if (-not [System.IO.File]::Exists($path)) { Stop-Script "invalid" ("离线包不完整，缺少 " + $path) }
    foreach ($line in [System.IO.File]::ReadAllLines($path)) {
        if ($line.Length -eq 0) { continue }
        $match = [regex]::Match($line, '^([0-9a-f]{64})  ([^\\:]+)$')
        $name = $match.Groups[2].Value
        if (-not $match.Success -or $name.StartsWith("/") -or @($name.Split("/")) -contains "..") { Stop-Script "invalid" "离线包的 SHA256SUMS 格式不对" }
        [pscustomobject]@{ Name = $name; Sum = $match.Groups[1].Value }
    }
}

# 离线包的版本号。换程序之前读：内容不对的包不能装到一半才发现。
function Read-PayloadVersion([string]$Dir) {
    $version = ""
    if (@(Read-PayloadSums $Dir | ForEach-Object { $_.Name }) -ccontains "version.json") {
        try { $version = [string]([System.IO.File]::ReadAllText((Join-Path $Dir "version.json")) | ConvertFrom-Json).version } catch { $version = "" }
    }
    if ($version -eq "") { Stop-Script "invalid" "离线包不完整：version.json 缺少或内容不对" }
    return $version
}

# 安装程序在复制程序文件之前核对设置，那时还没有离线包。
function Test-PayloadPresent([string]$Payload) {
    $source = Get-PayloadDir $Payload
    if ($Payload -eq "" -and -not [System.IO.Directory]::Exists($source)) {
        Write-Warn "没有离线包，安装前先运行 build-payload.ps1"
        return
    }
    [void](Read-PayloadVersion $source)
}

# 只复制清单里的文件，逐个核对复制后的内容。
function Copy-Payload([string]$From, [string]$To) {
    $items = @(Read-PayloadSums $From)
    if ($items.Count -eq 0) { Stop-Script "invalid" "离线包是空的" }
    foreach ($item in $items) {
        $source = Join-Path $From $item.Name
        $target = Assert-UnderRoot $To (Join-Path $To $item.Name)
        if (-not [System.IO.File]::Exists($source)) { Stop-Script "invalid" ("离线包缺少 " + $item.Name) }
        [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($target))
        [System.IO.File]::Copy($source, $target, $true)
        [System.IO.File]::SetAttributes($target, [System.IO.FileAttributes]::Normal)
        if ((Get-FileSha256 $target) -cne $item.Sum) { Stop-Script "invalid" ("离线包的文件校验不符：" + $item.Name) }
    }
    [System.IO.File]::Copy((Join-Path $From $script:SumsName), (Join-Path $To $script:SumsName), $true)
    Write-Host ("已复制程序文件 " + $items.Count + " 个")
}

# ---- 程序目录 ----

# 只删运行目录下的程序目录这几个名字；里面有重解析点时拒绝。
function Remove-AppDir([string]$Name) {
    if (@("app", "app.new", "app.old") -cnotcontains $Name) { throw ("拒绝删除 " + $Name) }
    $dir = Get-RuntimePath $Name
    if (-not [System.IO.Directory]::Exists($dir)) { return }
    Assert-NoReparse $dir
    foreach ($entry in [System.IO.Directory]::GetFileSystemEntries($dir, "*", [System.IO.SearchOption]::AllDirectories)) { Assert-NoReparse $entry }
    [System.IO.Directory]::Delete($dir, $true)
}

# 服务停止后程序文件可能还被占用片刻（进程收尾、杀毒软件），重试 20 秒。
function Move-AppDir([string]$From, [string]$To) {
    $source = Get-RuntimePath $From
    $target = Get-RuntimePath $To
    for ($i = 0; ; $i++) {
        try {
            [System.IO.Directory]::Move($source, $target)
            return
        } catch [System.IO.IOException] {
            if ($i -ge 20) { throw ($source + " 里有文件正被其他程序使用，没有完成。关闭使用它的窗口或程序后重新执行") }
            Start-Sleep -Seconds 1
        }
    }
}

# 复制并核对离线包，放在 app.new；服务账户可读可执行。
function Expand-App([string]$Source, [string]$Sid) {
    Remove-AppDir "app.new"
    $dir = Get-RuntimePath "app.new"
    Set-DirAccess $dir $Sid "RX"
    Copy-Payload $Source $dir
    Set-AdminOwner $dir
}

# 换上新程序。旧程序留到新版本健康检查通过，失败时换回来。$Own：服务原来就在；不在时留下的 app.old 是卸载后没删掉的。
function Switch-App([bool]$Own) {
    if (-not $Own) { Remove-AppDir "app.old" }
    Move-AppAside
    $script:AppMoved = [System.IO.Directory]::Exists((Get-RuntimePath "app.old"))
    Move-AppDir "app.new" "app"
    $script:AppPlaced = $true
}

# 装到一半失败时放回程序目录：停服务，删掉新程序，有旧程序时换回来。没换过程序时什么都不做。
function Restore-AppDir([string]$Name, [int]$StopSeconds) {
    if (-not $script:AppMoved -and -not $script:AppPlaced) { return }
    [void](Stop-ServiceIfRunning $Name $StopSeconds)
    if ($script:AppPlaced) { Remove-AppDir "app" }
    if ($script:AppMoved) {
        Move-AppDir "app.old" "app"
        Write-Host "已换回原来的程序"
    }
}

# 把程序移到 app.old。没有 app 时，app.old 是上次没有卸载完留下的唯一一份程序，不动它。
function Move-AppAside {
    if (-not [System.IO.Directory]::Exists((Get-RuntimePath "app"))) { return }
    Remove-AppDir "app.old"
    Move-AppDir "app" "app.old"
}

# 卸载：先移开程序再删服务。文件仍被占用时停在这里；服务没删掉时把程序移回去。两种情况都可以重跑。
function Remove-HostService([string]$Name) {
    Move-AppAside
    try { Remove-ServiceEntry $Name 30 } catch {
        $problem = $_
        if ([System.IO.Directory]::Exists((Get-RuntimePath "app.old"))) { Invoke-RecoveryStep "放回程序" { Move-AppDir "app.old" "app" } }
        throw $problem
    }
}

# 安装或卸载已经完成，只剩不用的程序目录：删不掉时只警告，下次安装会再删。
function Clear-OldApp {
    foreach ($name in @("app.new", "app.old")) {
        try { Remove-AppDir $name } catch { Write-Warn ("没能删掉 " + (Get-RuntimePath $name) + "，可以稍后手工删除：" + $_.Exception.Message) }
    }
}

# 放回原样的一步：出错时记下来，其余各步照做。
function Invoke-RecoveryStep([string]$What, [scriptblock]$Step) {
    try { & $Step } catch {
        $script:Unrecovered += ($What + "：" + $_.Exception.Message)
        Write-Host ("警告: " + $What + "没有成功：" + $_.Exception.Message)
    }
}

# ---- 桥的共享密钥 ----

# 首次安装必须取得密钥；重跑时有本机桥就顺带比对。
function Read-BridgeSecret([bool]$First, [string]$File, [string]$Url) {
    if ($File -ne "") { return (Read-SecretInput $File) }
    if ($Url -eq "" -and $script:BridgeRoot -ne "") { return (Read-SecretInput (Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot "secret.hex"))) }
    if ($First) { Stop-Script "invalid" "桥在另一台计算机时要给 -BridgeSecretFile" }
    return ""
}

# 停服务之前核对：密钥文件已经有，或者能写进运行目录。
function Assert-SecretSource([string]$Path, [string]$Secret) {
    if ([System.IO.File]::Exists($Path)) { return }
    if ($Secret -eq "") { Stop-Script "invalid" ("没有保存过桥的共享密钥（" + $Path + "），要给 -BridgeSecretFile") }
    [void](Assert-UnderRuntime $Path)
}

# 没有密钥文件时写入；已经有的只比对，不覆盖。
function Copy-BridgeSecret([string]$Path, [string]$Secret, [string]$Label) {
    if (-not [System.IO.File]::Exists($Path)) {
        Write-SecretFile $script:RuntimeRoot $Path $Secret
        Write-Host "已保存桥的共享密钥"
        return
    }
    if ($Secret -ne "" -and [System.IO.File]::ReadAllText($Path).Trim() -cne $Secret) { Write-Warn ("桥的共享密钥与" + $Label + "保存的不同，未覆盖。用 rotate-secret.ps1 统一更换") }
}

# ---- 服务 ----

# 以虚拟账户 NT SERVICE\<服务名> 登记。$Text：Display、Description，Recovery（失败后的动作，省略用缺省的）。
function Register-HostService([string]$Name, [string]$ExeName, $Text, [bool]$Exists) {
    $binPath = '"' + (Get-RuntimePath ("app\" + $ExeName)) + '" --root "' + $script:RuntimeRoot + '" --service-name ' + $Name
    Set-ServiceEntry $Name $binPath ("NT SERVICE\" + $Name) $Text $Exists
    & sc.exe sidtype $Name unrestricted
    if ($LASTEXITCODE -ne 0) { throw "sc sidtype 失败" }
    if ($Text.Recovery) { Set-ServiceFailure $Name $Text.Recovery } else { Set-ServiceFailure $Name }
    Write-Host ("服务 " + $Name + " 已登记")
}

# $Probe 返回真为健康，最多等 30 次；服务停了或一直不健康时带出日志末尾。
function Wait-HostHealth([string]$Name, [string]$Label, [scriptblock]$Probe, [string]$LogDir) {
    for ($i = 0; $i -lt 30; $i++) {
        if ((Get-Service -Name $Name).Status -ne "Running") { break }
        if (& $Probe) {
            Write-Host ($Label + " 健康检查通过")
            return
        }
        Start-Sleep -Seconds 1
    }
    Write-ServiceLogTail $LogDir
    throw ($Label + " 健康检查失败，原因见服务日志")
}

function Assert-HostOk($Run, [string]$What) {
    if ($Run.Code -eq 0) { return }
    $detail = $Run.Err
    if ($detail.Length -eq 0) { $detail = "退出码 " + $Run.Code }
    throw ($What + "失败：" + $detail)
}

function Assert-PortFree([string]$Port, [string]$Advice) {
    $used = @(Get-NetTCPConnection -State Listen -LocalPort ([int]$Port) -ErrorAction SilentlyContinue)
    if ($used.Count -eq 0) { return }
    # Windows Server 2012 R2 上可能取不到进程号。
    $owner = [string]$used[0].OwningProcess
    if ($owner -eq "") { $by = "其他程序" } else { $by = "进程 " + $owner + " " }
    throw ("端口 " + $Port + " 已被" + $by + "占用。" + $Advice)
}

function Write-ServiceLogTail([string]$Dir) {
    $path = Join-Path $Dir ("service-" + (Get-Date -Format "yyyyMMdd") + ".log")
    if (-not [System.IO.File]::Exists($path)) { return }
    Write-Host ("服务日志最后 20 行（" + $path + "）：")
    Get-Content -LiteralPath $path -Encoding UTF8 -Tail 20 | ForEach-Object { Write-Host ("  " + $_) }
}
