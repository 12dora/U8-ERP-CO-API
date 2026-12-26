#Requires -Version 5.1
# 配置备份（*.u8co-backup）的格式和收集，backup-config.ps1、restore-config.ps1 共用。
# 依次 dot-source SafePath.ps1、InstallCommon.ps1、ApiCommon.ps1、EventsCommon.ps1、ConnectionFile.ps1 之后再加载。
# 读方和 Linux 侧写方是 api/u8co_api/backup_file.py；引用文件的设置和机器相关的值两边一致（api/tests/connection_vectors.json 的 backup_layout）。

$script:BackupFormat = "u8co-backup"
$script:BackupMinPassword = 10
# 全部文件内容的上限；ConvertFrom-Json（5.1）最多约 2 MiB，外层要装得下。
$script:BackupMaxContent = 1048576
$script:BackupMaxBytes = 4194304
# 引用配置文件的设置，备份时连同文件一起带走。备份只能在同一种系统上还原。
$script:FileSettings = @(
    "U8CO_KEYS_FILE", "U8CO_BRIDGE_SECRET_FILE", "U8CO_TRUST_FILE", "U8CO_WRITE_POLICY_FILE",
    "U8CO_TLS_CERT_FILE", "U8CO_TLS_KEY_FILE", "U8CO_TLS_KEY_PASSWORD_FILE", "U8CO_ACCOUNT_OPS_SECRET_FILE",
    "U8CO_IC_MAP_FILE", "U8CO_MGMT_LINES_FILE", "U8CO_MGMT_BS_LINES_FILE", "U8CO_BRIDGE_ROUTES_FILE"
)
$script:MachineValues = @{
    bridge = @("u8Server", "u8Home", "listenPrefix")
    api    = @("U8CO_BRIDGE_URL", "U8CO_PUBLISH", "U8CO_API_HOST", "U8CO_API_PORT")
    events = @("bridge.base_url", "health.listen")
}

# ---- 口令、路径、版本 ----

# 备份和还原都要口令。
function Get-BackupPassword([string]$Source) {
    if ($Source -eq "") { Stop-Script "invalid" "须使用 -PasswordFile 指定口令文件（从标准输入读取时指定 -PasswordFile:-）" }
    return (Read-PasswordLine $Source)
}

function Test-BackupSegment([string]$Part) {
    if ($Part -eq "" -or $Part -eq "." -or $Part -eq "..") { return $false }
    if ($Part.EndsWith(".") -or $Part.EndsWith(" ")) { return $false }
    return ($Part -notmatch '[\x00-\x1f\\:*?"<>|]')
}

# 备份里的相对路径：只能落在运行目录里，不能是程序文件、日志和数据目录。与 backup_file.safe_path 相同。
function Test-BackupPath([string]$Path) {
    $parts = @($Path.Split("/"))
    foreach ($part in $parts) { if (-not (Test-BackupSegment $part)) { return $false } }
    if ($parts.Count -gt 1 -and @("bin", "app", "app.new", "app.old", "logs", "data", "backup", "results") -contains $parts[0]) { return $false }
    return ($parts[$parts.Count - 1] -notmatch '\.(exe|dll|ps1|psm1|bat|cmd|vbs|js|config|com|msi|py)$')
}

function Get-NumberedVersion([string]$Text) {
    $match = [regex]::Match([string]$Text, '^\d+(\.\d+){0,3}')
    if (-not $match.Success) { return $null }
    $numbers = @($match.Value.Split(".")) + @("0", "0", "0")
    return [version]($numbers[0..3] -join ".")
}

# 备份的版本是否高于已装的；任一方认不出版本号时按不高于处理。
function Test-NewerVersion([string]$Backup, [string]$Installed) {
    $first = Get-NumberedVersion $Backup
    $second = Get-NumberedVersion $Installed
    if ($null -eq $first -or $null -eq $second) { return $false }
    return ($first -gt $second)
}

function Get-BridgeVersion {
    $exe = Join-Path $script:BridgeRoot "bin\u8co-bridge.exe"
    if (-not [System.IO.File]::Exists($exe)) { return "" }
    return [string][System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
}

# API 服务、事件推送服务的版本，$Root 是运行目录。
function Get-AppVersion([string]$Root) {
    $path = Assert-UnderRoot $Root (Join-Path $Root "app\version.json")
    if (-not [System.IO.File]::Exists($path)) { return "" }
    return [string](Get-Content -LiteralPath $path -Encoding UTF8 -Raw | ConvertFrom-Json).version
}

# ---- 分流文件里引用的密钥 ----

# 分流文件（U8CO_BRIDGE_ROUTES_FILE）的内容；不是有效的分流文件时为 $null。
function ConvertFrom-RoutesText([string]$Text) {
    $value = $null
    try { $value = ConvertFrom-Json $Text } catch { return $null }
    if ($null -eq $value -or $null -eq $value.routes) { return $null }
    return $value
}

# 分流文件里的相对路径以运行目录为准，与 API 服务读它时相同。
function Resolve-RouteSecret([string]$Root, [string]$Value) {
    $path = $Value.Trim().Replace("/", "\")
    if ($path -eq "" -or $path -match '^[A-Za-z]:\\' -or $path.StartsWith("\\")) { return $path }
    return ($Root.TrimEnd("\") + "\" + $path)
}

# config、keys 之外的分流密钥在备份里的名字，由它的完整路径得出：同一个文件总是同一个名字。
function Get-RouteSecretName([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Path.ToLowerInvariant())) } finally { $sha.Dispose() }
    return ("config/external/route-secret-" + [System.BitConverter]::ToString($hash, 0, 8).Replace("-", "").ToLowerInvariant() + ".hex")
}

# ---- 收集本机现有配置 ----

function New-BackupEntry([string]$Name, [string]$Full, [string]$Setting) {
    $content = [Convert]::ToBase64String([System.IO.File]::ReadAllBytes($Full))
    return [ordered]@{ path = $Name; setting = $Setting; content = $content }
}

# 桥的配置文件：固定的三个，加 config.json 指向的写入策略和账套维护密钥。
function Get-BridgeFileNames($Config) {
    $names = New-Object System.Collections.Generic.List[string]
    foreach ($name in "config.json", "secret.hex", "sql.json") { $names.Add($name) }
    foreach ($value in @([string]$Config.writePolicyFile, [string]$Config.accountOps.secretFile)) {
        if ($value -eq "") { continue }
        $full = $value
        if (-not [System.IO.Path]::IsPathRooted($value)) { $full = Join-Path $script:BridgeRoot $value }
        $name = Get-RelativeName $script:BridgeRoot ([System.IO.Path]::GetFullPath($full))
        if ($name -eq "") { Write-Warn ($value + " 不在桥运行目录中，未备份") }
        else { $names.Add($name) }
    }
    return , $names.ToArray()
}

function Get-BridgeBackupPart {
    $config = Read-BridgeConfig $script:BridgeRoot
    $files = New-Object System.Collections.Generic.List[object]
    foreach ($name in (Get-BridgeFileNames $config)) {
        $full = Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot $name)
        if ([System.IO.File]::Exists($full)) { $files.Add((New-BackupEntry $name $full "")) }
    }
    $settings = [ordered]@{}
    foreach ($name in $script:MachineValues.bridge) {
        if ($null -ne $config.$name) { $settings[$name] = [string]$config.$name }
    }
    return [ordered]@{ name = "bridge"; version = (Get-BridgeVersion); root = $script:BridgeRoot; settings = $settings; clients = @(); files = [object[]]$files.ToArray() }
}

function ConvertTo-SettingMap($Settings) {
    $map = [ordered]@{}
    foreach ($item in $Settings.PSObject.Properties) { $map[$item.Name] = [string]$item.Value }
    return $map
}

# $Tops 各目录下的全部文件：相对名 = 全路径。临时文件和锁文件除外。
function Get-OwnFiles([string]$Root, [string[]]$Tops) {
    $found = [ordered]@{}
    foreach ($top in $Tops) {
        $dir = Assert-UnderRoot $Root (Join-Path $Root $top)
        if (-not [System.IO.Directory]::Exists($dir)) { continue }
        foreach ($full in [System.IO.Directory]::GetFiles($dir, "*", [System.IO.SearchOption]::AllDirectories)) {
            $name = Get-RelativeName $Root $full
            if ($name -match '\.(tmp|lock)$' -or $name -match '/\.u8co-stage-') { continue }
            if (-not (Test-BackupPath $name)) {
                Write-Warn ($name + " 不是配置文件，未备份")
                continue
            }
            $found[$name] = $full
        }
    }
    return $found
}

# 设置引用的文件：在运行目录里的标上设置名，目录外的记为 config/external/<名>。
function Add-SettingFiles($Own, $Settings, $Names) {
    $outside = New-Object System.Collections.Generic.List[object]
    foreach ($setting in @($Settings.Keys)) {
        $value = [string]$Settings[$setting]
        if ($script:FileSettings -notcontains $setting -or -not [System.IO.File]::Exists($value)) { continue }
        $name = Get-RelativeName $script:RuntimeRoot ([System.IO.Path]::GetFullPath($value))
        if ($name -ne "" -and $Own.Contains($name)) { $Names[$name] = $setting }
        else { $outside.Add((New-BackupEntry ("config/external/" + $setting.ToLowerInvariant()) $value $setting)) }
    }
    return , $outside.ToArray()
}

# 分流文件引用的密钥：在 config、keys 里的已经在 $Own 里，其他位置的补进去。
function Add-RouteSecrets($Own, [string]$RoutesFile) {
    if ($RoutesFile -eq "" -or -not [System.IO.File]::Exists($RoutesFile)) { return }
    $document = ConvertFrom-RoutesText ([System.IO.File]::ReadAllText($RoutesFile))
    if ($null -eq $document) {
        Write-Warn "分流文件内容无效，其中引用的密钥未备份"
        return
    }
    foreach ($route in @($document.routes)) {
        $path = Resolve-RouteSecret $script:RuntimeRoot ([string]$route.secret_file)
        if ($path -eq "" -or $Own.Contains((Get-RelativeName $script:RuntimeRoot $path))) { continue }
        if ([System.IO.File]::Exists($path)) { $Own[(Get-RouteSecretName $path)] = $path }
        else { Write-Warn ("分流文件引用的密钥不存在，未备份：" + $path) }
    }
}

function Get-ApiBackupPart([string]$ServiceName) {
    $settings = ConvertTo-SettingMap (Get-ApiSettings)
    $own = Get-OwnFiles $script:RuntimeRoot @("config", "keys")
    Add-RouteSecrets $own ([string]$settings["U8CO_BRIDGE_ROUTES_FILE"])
    $names = @{}
    $outside = Add-SettingFiles $own $settings $names
    $files = New-Object System.Collections.Generic.List[object]
    foreach ($name in @($own.Keys)) { $files.Add((New-BackupEntry $name $own[$name] ([string]$names[$name]))) }
    foreach ($entry in $outside) { $files.Add($entry) }
    $clients = [string[]]@(Get-RuleSources $ServiceName | ForEach-Object { $_ })
    return [ordered]@{ name = "api"; version = (Get-AppVersion $script:RuntimeRoot); root = $script:RuntimeRoot; settings = $settings; clients = $clients; files = [object[]]$files.ToArray() }
}

# config 目录和 config.json 引用的文件。状态库不备份：还原旧的水位会重发或漏掉事件。
function Get-EventsBackupPart {
    $config = Read-EventsConfig
    $own = Get-OwnFiles $script:EventsRoot @("config")
    $names = @{}
    $files = New-Object System.Collections.Generic.List[object]
    foreach ($item in (Get-EventsReferences $config)) {
        if (-not [System.IO.File]::Exists($item.Path)) {
            Write-Warn ("事件推送服务的 " + $item.Id + " 引用的文件不存在，未备份：" + $item.Path)
            continue
        }
        $name = Get-RelativeName $script:EventsRoot ([System.IO.Path]::GetFullPath($item.Path))
        if ($name -ne "" -and $own.Contains($name)) { $names[$name] = $item.Id }
        else { $files.Add((New-BackupEntry ("config/external/" + $item.Id) $item.Path $item.Id)) }
    }
    foreach ($name in @($own.Keys)) { $files.Add((New-BackupEntry $name $own[$name] ([string]$names[$name]))) }
    $settings = [ordered]@{ "bridge.base_url" = [string]$config.bridge.base_url; "health.listen" = (Get-EventsListen $config) }
    return [ordered]@{ name = "events"; version = (Get-AppVersion $script:EventsRoot); root = $script:EventsRoot; settings = $settings; clients = @(); files = [object[]]$files.ToArray() }
}

# 本机装了的部分。
function Get-PresentParts([string]$ServiceName, [string]$EventsName) {
    $parts = New-Object System.Collections.Generic.List[object]
    if ($script:BridgeRoot -ne "") { $parts.Add((Get-BridgeBackupPart)) }
    if (Test-ApiInstalled) {
        Assert-ApiTree $ServiceName
        $parts.Add((Get-ApiBackupPart $ServiceName))
    }
    if (Test-EventsInstalled) {
        Assert-EventsTree $EventsName
        $parts.Add((Get-EventsBackupPart))
    }
    return , $parts.ToArray()
}

# ---- 文件内容 ----

function ConvertTo-BackupContent($Parts, [string]$Password) {
    if ($Password.Length -lt $script:BackupMinPassword) { Stop-Script "invalid" ("备份口令至少 " + $script:BackupMinPassword + " 个字符") }
    $total = 0
    foreach ($part in @($Parts)) { foreach ($file in $part.files) { $total += $file.content.Length } }
    if ($total -gt $script:BackupMaxContent * 4 / 3) { Stop-Script "invalid" "配置文件合计超过 1 MiB，不能备份" }
    $document = [ordered]@{
        format     = $script:BackupFormat
        version    = 1
        created_at = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", [Globalization.CultureInfo]::InvariantCulture)
        computer   = [Environment]::MachineName
        platform   = "windows"
        parts      = [object[]]@($Parts)
    }
    $plain = ConvertTo-Json -InputObject $document -Compress -Depth 6
    $envelope = Protect-ConnectionText $plain $Password (New-RandomBytes 16) (New-RandomBytes 16) $script:ConnectIterations $script:BackupFormat
    return (ConvertTo-Json -InputObject $envelope -Compress -Depth 4) + "`n"
}

function ConvertFrom-BackupJson([string]$Text) {
    $value = $null
    try { $value = ConvertFrom-Json $Text } catch { Stop-Script "invalid" "不是备份文件（应为 UTF-8 JSON）" }
    if ([string]$value.format -cne $script:BackupFormat) { Stop-Script "invalid" "不是备份文件（format 应为 u8co-backup）" }
    if ([string]$value.version -ne "1") { Stop-Script "invalid" ("无法识别的备份文件版本 " + $value.version + "，请升级本程序") }
    return $value
}

function Assert-BackupHeader($Header) {
    $names = [string]$Header.kdf + "|" + [string]$Header.cipher + "|" + [string]$Header.mac
    if ($names -cne "pbkdf2-sha256|aes-256-cbc|hmac-sha256") { Stop-Script "invalid" "无法识别的加密方式，请升级本程序" }
    $iterations = 0
    if (-not [int]::TryParse([string]$Header.iterations, [ref]$iterations) -or $iterations -lt 100000 -or $iterations -gt 10000000) {
        Stop-Script "invalid" "备份文件的 iterations 超出范围"
    }
}

function Assert-BackupDocument($Document) {
    if (@("windows", "linux") -cnotcontains [string]$Document.platform) { Stop-Script "invalid" "备份文件内容不正确" }
    $seen = @{}
    foreach ($part in @($Document.parts)) {
        if (@("bridge", "api", "events") -cnotcontains [string]$part.name -or $seen.Contains([string]$part.name)) { Stop-Script "invalid" "备份文件内容不正确" }
        $seen[[string]$part.name] = $true
        foreach ($file in @($part.files)) {
            if (-not (Test-BackupPath ([string]$file.path))) { Stop-Script "invalid" ("备份中的文件路径不允许：" + $file.path) }
        }
    }
}

function ConvertFrom-BackupContent([string]$Text, [string]$Password) {
    $envelope = ConvertFrom-BackupJson $Text
    if ($null -eq $envelope.encryption) { Stop-Script "invalid" "备份文件未受口令保护，不是本程序生成的备份" }
    Assert-BackupHeader $envelope.encryption
    $plain = Unprotect-ConnectionText $envelope $Password $script:BackupFormat
    $document = ConvertFrom-BackupJson $plain
    Assert-BackupDocument $document
    return $document
}

function Read-BackupFile([string]$Path, [string]$Password) {
    if (-not [System.IO.File]::Exists($Path)) { Stop-Script "invalid" ("备份文件不存在：" + $Path) }
    if ((New-Object System.IO.FileInfo $Path).Length -gt $script:BackupMaxBytes) { Stop-Script "invalid" "备份文件超过 4 MiB" }
    return (ConvertFrom-BackupContent ([System.IO.File]::ReadAllText($Path)) $Password)
}
