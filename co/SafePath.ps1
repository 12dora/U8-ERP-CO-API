#Requires -Version 5.1
# 路径断言。调用方先保存自己的目录，再 dot-source，然后 Initialize-Staging。
# 运行目录（-RuntimeRoot）是桥读写 config.json、secret.hex、日志的地方；U8 安装目录（-U8Home）只读不写。

function Get-DefaultRuntimeRoot {
    $data = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)
    if ([string]::IsNullOrWhiteSpace($data)) { $data = "C:\ProgramData" }
    return (Join-Path $data "U8Co\u8co")
}

function Test-PathWithin([string]$Full, [string]$Dir) {
    $root = $Dir.TrimEnd("\")
    if ($Full.TrimEnd("\").Equals($root, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
    return $Full.StartsWith($root + "\", [System.StringComparison]::OrdinalIgnoreCase)
}

# 带盘符的绝对路径，不是盘符根目录。返回去掉末尾反斜杠的完整路径。
function Resolve-DriveDir([string]$Path, [string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Path)) { throw ($Name + " 不能为空") }
    if ($Path -notmatch '^[A-Za-z]:[\\/]') { throw ($Name + " 必须是带盘符的绝对路径：" + $Path) }
    # 引号会拆开服务 binPath 里的 --root "..."；.NET 8 的 GetInvalidPathChars 不含引号，单独查。
    if ($Path.Contains('"') -or $Path.IndexOfAny([System.IO.Path]::GetInvalidPathChars()) -ge 0) {
        throw ($Name + " 含引号或非法字符：" + $Path)
    }
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd("\")
    if ($full.Length -le 2) { throw ($Name + " 不能是盘符根目录：" + $Path) }
    return $full
}

# 不碰 U8 安装目录。U8 装在系统盘以外的盘时，整个盘都不碰（那里通常还有账套数据）。
function Assert-DriveSafe([string]$Full) {
    if (Test-PathWithin $Full $script:U8HomeRoot) {
        throw ("拒绝使用 U8 安装目录下的路径：" + $script:U8HomeRoot)
    }
    $drive = $script:U8Drive
    if ($drive.Length -gt 0 -and $Full.StartsWith($drive, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw ("拒绝使用 U8 安装盘 " + $drive + " 上的路径")
    }
}

function Set-U8Home([string]$U8Home) {
    $full = Resolve-DriveDir $U8Home "U8 安装目录"
    $script:U8HomeRoot = $full
    $drive = [System.IO.Path]::GetPathRoot($full)
    $system = [System.IO.Path]::GetPathRoot([Environment]::SystemDirectory)
    $script:U8Drive = ""
    if (-not $drive.Equals($system, [System.StringComparison]::OrdinalIgnoreCase)) { $script:U8Drive = $drive }
}

function Assert-RuntimeDepth([string]$Full) {
    if ($Full.Substring(3).Split("\").Count -lt 2) { throw ("运行目录至少要在盘符下两级：" + $Full) }
}

function Set-RuntimeRoot([string]$RuntimeRoot) {
    $full = Resolve-DriveDir $RuntimeRoot "运行目录"
    Assert-RuntimeDepth $full
    Assert-DriveSafe $full
    $script:RuntimeRoot = $full
}

function Initialize-Staging([string]$ScriptDir, [string]$RuntimeRoot = "", [string]$U8Home = "C:\U8SOFT") {
    Set-U8Home $U8Home
    if ([string]::IsNullOrWhiteSpace($RuntimeRoot)) { $RuntimeRoot = Get-DefaultRuntimeRoot }
    Set-RuntimeRoot $RuntimeRoot
    $full = [System.IO.Path]::GetFullPath($ScriptDir)
    Assert-DriveSafe $full
    if (-not [System.IO.Directory]::Exists($full)) { throw "脚本目录不存在" }
    $script:StagingRoot = $full
}

function Assert-UnderStaging([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($script:StagingRoot)) { throw "尚未初始化脚本目录" }
    $full = [System.IO.Path]::GetFullPath($Path)
    Assert-DriveSafe $full
    $prefix = $script:StagingRoot.TrimEnd("\") + "\"
    if ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) { return $full }
    throw "输出路径不在脚本目录内"
}

function Assert-UnderRuntime([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($script:RuntimeRoot)) { throw "尚未初始化运行目录" }
    return (Assert-UnderRoot $script:RuntimeRoot $Path)
}

function Assert-UnderRoot([string]$Root, [string]$Path) {
    $full = [System.IO.Path]::GetFullPath($Path)
    if ($full.Equals($root, [System.StringComparison]::OrdinalIgnoreCase)) { return $full }
    $prefix = $root.TrimEnd("\") + "\"
    if ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) { return $full }
    throw ("路径不在 " + $prefix + " 之下")
}

function Assert-NoReparse([string]$Path) {
    $attr = [System.IO.File]::GetAttributes($Path)
    $bit = [System.IO.FileAttributes]::ReparsePoint
    if (($attr -band $bit) -eq $bit) { throw ("拒绝继续：重解析点 " + $Path) }
}

function Get-OwnerSid([string]$Path) {
    # PowerShell 7(.NET 8)的 FileInfo/DirectoryInfo 没有实例方法 GetAccessControl;Get-Acl -LiteralPath 两边都能用。
    $owner = (Get-Acl -LiteralPath $Path).GetOwner([System.Security.Principal.SecurityIdentifier])
    return [string]$owner.Value
}

# $ExtraSids：除 SYSTEM、Administrators 外还接受的所有者（API 服务的数据和日志归它的服务账户）。
function Assert-OneOwner([string]$Path, [string[]]$ExtraSids = @()) {
    $sid = Get-OwnerSid $Path
    if ($sid -eq "S-1-5-18") { return }
    if ($sid -eq "S-1-5-32-544") { return }
    if ($ExtraSids -contains $sid) { return }
    # 常见于别的管理员账号手工放进来的文件。核对内容无误后把整棵树的所有者改回 Administrators 再重跑。
    throw ("拒绝继续：所有者不是 SYSTEM 或 Administrators " + $Path + " " + $sid + "。核对文件来源无误后，以管理员身份执行 icacls.exe `"" + $script:RuntimeRoot + "`" /setowner *S-1-5-32-544 /T /C 后重新运行")
}

function Assert-TreeItem([string]$Path, [string[]]$ExtraSids = @()) {
    Assert-NoReparse $Path
    Assert-OneOwner $Path $ExtraSids
}

function Push-Child($Pending, [string]$Child, [string[]]$ExtraSids = @()) {
    Assert-TreeItem $Child $ExtraSids
    if (-not [System.IO.Directory]::Exists($Child)) { return }
    $Pending.Enqueue($Child)
}

function Assert-ExistingOwners([string]$Root, [string[]]$ExtraSids = @()) {
    if (-not [System.IO.Directory]::Exists($Root)) { return }
    $pending = New-Object System.Collections.Generic.Queue[string]
    $pending.Enqueue($Root)
    while ($pending.Count -gt 0) {
        $dir = $pending.Dequeue()
        Assert-TreeItem $dir $ExtraSids
        foreach ($child in [System.IO.Directory]::GetFileSystemEntries($dir)) {
            Push-Child $pending $child $ExtraSids
        }
    }
}

# 运行目录的每一级上级（盘符根到直接上级）都要可信：谁能把其中一级改名、删掉或改权限，
# 谁就能把整个运行目录换成自己的，程序、config.json、secret.hex、u8Home 都由 LocalSystem 使用。
# 别人在上级里新建东西不要紧（盘符根、ProgramData 本来就允许）：新建的归他自己，换不掉已有的这一支。
# 与桥启动时 Paths.cs 的检查相同，改一处要同步另一处。
$script:TrustedSids = @("S-1-5-18", "S-1-5-32-544", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")
# DELETE、FILE_DELETE_CHILD、WRITE_DAC、WRITE_OWNER、GENERIC_ALL（完全控制、修改都含其中之一）。
$script:AncestorDanger = 0x10000 -bor 0x40 -bor 0x40000 -bor 0x80000 -bor 0x10000000

function Get-AncestorDirs([string]$Full) {
    $list = New-Object System.Collections.Generic.List[string]
    $dir = [System.IO.Path]::GetDirectoryName($Full)
    while (-not [string]::IsNullOrEmpty($dir)) {
        $list.Insert(0, $dir)
        $dir = [System.IO.Path]::GetDirectoryName($dir)
    }
    return , $list.ToArray()
}

function Test-AncestorRule($Rule, [int]$Mask) {
    if ($Rule.AccessControlType -ne [System.Security.AccessControl.AccessControlType]::Allow) { return $false }
    # 只继承给子项的 ACE 不作用于这一级本身。
    $inheritOnly = [int][System.Security.AccessControl.PropagationFlags]::InheritOnly
    if (([int]$Rule.PropagationFlags -band $inheritOnly) -ne 0) { return $false }
    if (([int]$Rule.FileSystemRights -band $Mask) -eq 0) { return $false }
    $sid = [string]$Rule.IdentityReference.Value
    if ($sid -eq "S-1-3-0") { return $false }
    return ($script:TrustedSids -notcontains $sid)
}

function Assert-SafeAncestor([string]$Dir) {
    Assert-NoReparse $Dir
    $acl = Get-Acl -LiteralPath $Dir
    $owner = [string]$acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value
    if ($script:TrustedSids -notcontains $owner) { throw ("拒绝继续：上级目录的所有者不可信 " + $Dir + " " + $owner) }
    $mask = $script:AncestorDanger
    # 盘符根不能改名或删除，只看删子项、改权限、改所有者。
    if ($Dir.Length -le 3) { $mask = $mask -band (-bnot 0x10000) }
    foreach ($rule in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
        if (Test-AncestorRule $rule $mask) {
            throw ("拒绝继续：上级目录 " + $Dir + " 允许 " + $rule.IdentityReference.Value + " 删除、改名或改权限")
        }
    }
}

# 从盘符根往下走到 $Full 的直接上级；不存在的那一级及以下还没建，不用查。
function Assert-SafeAncestors([string]$Full) {
    foreach ($dir in (Get-AncestorDirs $Full)) {
        if (-not [System.IO.Directory]::Exists($dir)) { return }
        Assert-SafeAncestor $dir
    }
}

# 本次要新建的各级目录（上级里还不存在的几级，加运行目录本身），从上往下排。
function Get-MissingLevels([string]$Full) {
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($dir in (Get-AncestorDirs $Full)) {
        if (-not [System.IO.Directory]::Exists($dir)) { $list.Add($dir) }
    }
    if (-not [System.IO.Directory]::Exists($Full)) { $list.Add($Full) }
    return , $list.ToArray()
}

# 刚建出的一级：所有者只能是 SYSTEM、Administrators、TrustedInstaller 或当前账号
# （管理员令牌的默认所有者可能是账号本身，如 UAC 关闭或 OpenSSH 登录），否则是别人抢先建的，拒绝。
# 再去掉继承（CREATOR OWNER 会给当前账号一条完全控制）、只留 SYSTEM 和 Administrators，所有者改成 Administrators。
function Lock-NewLevel([string]$Dir) {
    Assert-NoReparse $Dir
    $owner = Get-OwnerSid $Dir
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    if ($script:TrustedSids -notcontains $owner -and $owner -ne $me) {
        throw ("拒绝继续：新建目录的所有者为 " + $owner + "，可能已被其他进程抢先创建 " + $Dir)
    }
    & icacls.exe $Dir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F"
    if ($LASTEXITCODE -ne 0) { throw ("icacls 授权失败 " + $Dir) }
    & icacls.exe $Dir /setowner "*S-1-5-32-544"
    if ($LASTEXITCODE -ne 0) { throw ("icacls 设置所有者失败 " + $Dir) }
}

# 先查上级和已有的整棵树，再建目录、锁 ACL；锁完再查一遍，
# 抓住检查与新建之间别人抢先建出的上级目录或放进来的东西（所有者会是他自己）。
# 本次新建的各级先改好所有者再复查，最后才递归改整棵树的所有者，免得复查前把别人放进来的东西也改成 Administrators。
function Lock-U8CoRoot {
    Lock-RootDir
    Set-RootOwner
}

function Lock-RootDir([string[]]$ExtraSids = @()) {
    Assert-SafeAncestors $script:RuntimeRoot
    Assert-ExistingOwners $script:RuntimeRoot $ExtraSids
    $created = Get-MissingLevels $script:RuntimeRoot
    [void][System.IO.Directory]::CreateDirectory($script:RuntimeRoot)
    foreach ($dir in $created) { Lock-NewLevel $dir }
    & icacls.exe $script:RuntimeRoot /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F"
    if ($LASTEXITCODE -ne 0) { throw "icacls 授权失败" }
    Assert-SafeAncestors $script:RuntimeRoot
    Assert-ExistingOwners $script:RuntimeRoot $ExtraSids
}

function Set-RootOwner {
    & icacls.exe $script:RuntimeRoot /setowner "*S-1-5-32-544" /T
    if ($LASTEXITCODE -ne 0) { throw "icacls 设置所有者失败" }
}

# 读 config.json 之前先核对运行目录的上级和整棵树：卸载要按它删 urlacl、删 bin 里的程序，
# 也按它的 u8Home 决定保护哪个盘，不能读一个被人换掉的目录里的文件。
function Read-ConfigU8Home {
    $path = Assert-UnderRuntime (Join-Path $script:RuntimeRoot "config.json")
    Assert-SafeAncestors $script:RuntimeRoot
    Assert-ExistingOwners $script:RuntimeRoot
    if (-not [System.IO.File]::Exists($path)) { return "" }
    $cfg = Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json
    return [string]$cfg.u8Home
}

# 安装、卸载用：config.json 里已有 u8Home 时以它为准，重跑不必再给 -U8Home；显式给了不一致的值就拒绝。
# 先只定运行目录、读 config.json，再做盘符保护：否则缺省的 U8 安装目录会在读到真正的 u8Home 之前
# 就拒绝放在 D: 上的脚本目录或运行目录。
function Initialize-BridgeStaging([string]$ScriptDir, [string]$RuntimeRoot, [string]$U8Home, [bool]$Explicit) {
    if ([string]::IsNullOrWhiteSpace($RuntimeRoot)) { $RuntimeRoot = Get-DefaultRuntimeRoot }
    $full = Resolve-DriveDir $RuntimeRoot "运行目录"
    # 读 config.json 要遍历整棵树：先挡住层数不够和落在给定 U8 安装目录里的路径（如把 -Root 误写成 U8 目录）。
    # 整块盘的保护要等读到 config.json 的 u8Home 才知道是哪块盘，只有显式给了 -U8Home 才提前做。
    Assert-RuntimeDepth $full
    Set-U8Home $U8Home
    if ($Explicit) { Assert-DriveSafe $full }
    elseif (Test-PathWithin $full $script:U8HomeRoot) { throw ("拒绝使用 U8 安装目录下的路径：" + $script:U8HomeRoot) }
    $script:RuntimeRoot = $full
    $saved = Read-ConfigU8Home
    if (-not [string]::IsNullOrWhiteSpace($saved)) {
        $full = Resolve-DriveDir $saved "config.json 的 u8Home"
        $given = Resolve-DriveDir $U8Home "U8 安装目录"
        if ($Explicit -and -not $full.Equals($given, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw ("-U8Home 与 config.json 的 u8Home 不一致：" + $U8Home + " / " + $saved)
        }
        if (-not $full.Equals($given, [System.StringComparison]::OrdinalIgnoreCase)) { Write-Host ("按 config.json 的 u8Home 保护 " + $full) }
        $U8Home = $full
    }
    Initialize-Staging $ScriptDir $RuntimeRoot $U8Home
}

# 服务名撞上别的服务（拼错或同名）时，不能停它、改它的 binPath 或删掉它。
# 已有服务的可执行文件必须正是 <root>\bin\u8co-bridge.exe（忽略大小写，允许引号和参数）。
function Get-ServiceExe([string]$PathName) {
    $text = $PathName.Trim()
    if ($text.StartsWith('"')) {
        $end = $text.IndexOf('"', 1)
        if ($end -lt 0) { return "" }
        return $text.Substring(1, $end - 1)
    }
    $space = $text.IndexOf(" ")
    if ($space -lt 0) { return $text }
    return $text.Substring(0, $space)
}

# 服务命令行里 --root 的值；没有时为空串。
function Get-ServiceRootArg([string]$PathName) {
    $match = [regex]::Match($PathName, '\s--root\s+(?:"([^"]*)"|(\S+))')
    return ($match.Groups[1].Value + $match.Groups[2].Value)
}

# 返回服务是否已存在。调用方先校验过服务名的字符集，拼进 WQL 是安全的。$Root 不为空时还核对命令行的 --root。
function Assert-ServiceExe([string]$Name, [string]$Want, [string]$Label, [string]$Root = "") {
    $svc = Get-CimInstance -ClassName Win32_Service -Filter ("Name='" + $Name + "'")
    if ($null -eq $svc) { return $false }
    $exe = Get-ServiceExe ([string]$svc.PathName)
    $same = $Root -eq "" -or (Get-ServiceRootArg ([string]$svc.PathName)).TrimEnd("\") -eq $Root
    if ($same -and $exe.Equals($Want, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
    $script:FailureCode = "foreign_service"
    throw ("服务 " + $Name + " 已存在但不是这个运行目录的" + $Label + "（" + $svc.PathName + "），拒绝停止、改配置或删除。核对 -ServiceName 和 -Root")
}

function Assert-BridgeService([string]$Name) {
    return (Assert-ServiceExe $Name (Join-Path $script:RuntimeRoot "bin\u8co-bridge.exe") "桥")
}

# ---- 写文件 ----
# 以管理员身份写配置、密钥、备份和连接文件都经下面这组函数：新内容先写进同目录的暂存目录，再整个换上；
# 换不上时原文件不变。不写链接。Stop-Script、Set-AdminOwner 在 InstallCommon.ps1。

# 不继承、只给 $Grants 里各 SID 的访问权限。$Grants：SID = 权限名；目录的子项继承同样的权限。
function New-ClosedAcl($Grants, [bool]$Directory) {
    $acl = New-Object System.Security.AccessControl.FileSecurity
    $spread = "None"
    if ($Directory) {
        $acl = New-Object System.Security.AccessControl.DirectorySecurity
        $spread = "ContainerInherit, ObjectInherit"
    }
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($sid in $Grants.Keys) {
        $who = New-Object System.Security.Principal.SecurityIdentifier($sid)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($who, $Grants[$sid], $spread, "None", "Allow")))
    }
    return $acl
}

# SYSTEM、Administrators 和当前账户完全控制。
function Get-PrivateGrants {
    $user = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $grants = @{ "S-1-5-18" = "FullControl"; "S-1-5-32-544" = "FullControl" }
    # 以 SYSTEM 运行时当前账户已在表里，写进字面量会因键重复报错。
    $grants[$user] = "FullControl"
    return $grants
}

# 建出来就只有这三个账户能进：先建再收紧时，别人可以抢在中间放进文件。
function New-PrivateDir([string]$Path) {
    $acl = New-ClosedAcl (Get-PrivateGrants) $true
    $info = New-Object System.IO.DirectoryInfo $Path
    # 带权限建目录的方法在 .NET Framework 上属于 DirectoryInfo，在 PowerShell 7 上是扩展方法。
    if ($PSVersionTable.PSVersion.Major -ge 6) { ([type]"System.IO.FileSystemAclExtensions")::Create($info, $acl) }
    else { $info.Create($acl) }
    Assert-NoReparse $Path
    $owner = Get-OwnerSid $Path
    if ($script:TrustedSids -notcontains $owner -and $owner -ne [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value) {
        throw ("拒绝继续：暂存目录的所有者为 " + $owner + "，可能已被其他进程抢先创建 " + $Path)
    }
}

function Set-PrivateFile([string]$Path) {
    Set-Acl -LiteralPath $Path -AclObject (New-ClosedAcl (Get-PrivateGrants) $false)
}

# 只写新文件，已经有同名文件时报错，不沿用。
function Write-NewBytes([string]$Path, [byte[]]$Bytes) {
    $stream = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
    try { $stream.Write($Bytes, 0, $Bytes.Length) } finally { $stream.Dispose() }
}

function Move-IntoPlace([string]$New, [string]$Path, [string]$Old, [bool]$Private) {
    if (-not [System.IO.File]::Exists($Path)) { [System.IO.File]::Move($New, $Path); return }
    # File.Replace 保留原文件的访问权限。
    if (-not $Private) { [System.IO.File]::Replace($New, $Path, [NullString]::Value); return }
    # 私密文件不能沿用原文件上别的授权：移开原文件再换上，换不上时移回。
    [System.IO.File]::Move($Path, $Old)
    try { [System.IO.File]::Move($New, $Path) } catch { [System.IO.File]::Move($Old, $Path); throw }
}

# 原文件没能移回时留在暂存目录里。
function Remove-Stage([string]$Stage, [string]$Path) {
    $names = @("new")
    if ([System.IO.File]::Exists($Path)) { $names += "old" }
    try {
        foreach ($name in $names) { [System.IO.File]::Delete((Join-Path $Stage $name)) }
        [System.IO.Directory]::Delete($Stage)
    } catch { Write-Warning ("未能删除临时目录，请手工核对后删除：" + $Stage) }
}

# $Private：只给 SYSTEM、Administrators、当前账户；否则已有文件沿用它的访问权限，新文件继承目录的。
function Write-SafeFile([string]$Path, [byte[]]$Bytes, [switch]$Private) {
    if ([System.IO.File]::Exists($Path)) { Assert-NoReparse $Path }
    $stage = Join-Path ([System.IO.Path]::GetDirectoryName($Path)) (".u8co-stage-" + [guid]::NewGuid().ToString("n"))
    if ($Private) { New-PrivateDir $stage } else { [void][System.IO.Directory]::CreateDirectory($stage) }
    $new = Join-Path $stage "new"
    try {
        Write-NewBytes $new $Bytes
        # 换到目标位置后不再受暂存目录的保护，文件自己也要收紧。
        if ($Private) { Set-PrivateFile $new }
        Move-IntoPlace $new $Path (Join-Path $stage "old") ([bool]$Private)
    } finally {
        Remove-Stage $stage $Path
    }
}

function Write-PrivateText([string]$Path, [string]$Content) {
    Write-SafeFile $Path ((New-Object System.Text.UTF8Encoding $false).GetBytes($Content)) -Private
}

# Windows 上的访问权限（SDDL），放回文件时一起复原；其他系统为空串。
function Get-AccessSddl([string]$Path) {
    if ($env:OS -ne "Windows_NT") { return "" }
    return (Get-Acl -LiteralPath $Path).GetSecurityDescriptorSddlForm([System.Security.AccessControl.AccessControlSections]::Access)
}

function Set-AccessSddl([string]$Path, [string]$Sddl) {
    if ($Sddl -eq "") { return }
    $acl = Get-Acl -LiteralPath $Path
    $acl.SetSecurityDescriptorSddlForm($Sddl, [System.Security.AccessControl.AccessControlSections]::Access)
    Set-Acl -LiteralPath $Path -AclObject $acl
}

# 一组文件的原样（内容和访问权限）；原来没有的记 $null。
function Save-FileState([string]$Root, [string[]]$Names) {
    foreach ($name in $Names) {
        $path = Assert-UnderRoot $Root (Join-Path $Root $name)
        $bytes = $null
        $sddl = ""
        if ([System.IO.File]::Exists($path)) {
            $bytes = [System.IO.File]::ReadAllBytes($path)
            $sddl = Get-AccessSddl $path
        }
        [pscustomobject]@{ Root = $Root; Path = $path; Bytes = $bytes; Sddl = $sddl }
    }
}

function Restore-OneFile($State) {
    $path = Assert-UnderRoot $State.Root $State.Path
    if ($null -eq $State.Bytes) {
        if ([System.IO.File]::Exists($path)) { [System.IO.File]::Delete($path) }
        return
    }
    Write-SafeFile $path $State.Bytes
    Set-AdminOwner $path
    Set-AccessSddl $path ([string]$State.Sddl)
}

# 逐个换回（原来没有的删掉）；换不回的最后一起报告。
function Restore-FileState($States) {
    $failed = @(foreach ($state in @($States)) {
            try { Restore-OneFile $state } catch { $state.Path + "（" + $_.Exception.Message + "）" }
        })
    if ($failed.Count -gt 0) { throw ("以下文件未能写回：" + ($failed -join "、")) }
}
