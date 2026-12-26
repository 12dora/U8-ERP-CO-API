#Requires -Version 5.1
# 从备份文件还原桥、API 服务和事件推送服务的配置。本机要先装好同版本或更高版本的服务。
# 只接受 Windows 上做的备份。还原后就是备份时的配置：备份里没有的配置文件删掉。
# -Inspect 只列出备份内容、与本机的差异和会放宽的限制。还原前现有配置用同一口令备份到运行目录的 backup\；任一步失败全部放回。
[CmdletBinding()]
param(
    # 备份文件（*.u8co-backup），由 backup-config.ps1 或 u8co-api backup 写出。
    [string]$In = "",
    # 口令所在文件（第一行），从标准输入读时写 -PasswordFile:-。
    [string]$PasswordFile = "",
    # 只查看，不改任何东西。
    [switch]$Inspect,
    # U8 服务器名、U8 安装目录、监听地址和桥地址保留本机的。
    [switch]$KeepMachineSettings,
    # 确认还原会放宽的限制（先用 -Inspect 查看）。
    [switch]$ConfirmWidening,
    # 只还原其中一部分。
    [ValidateSet("All", "Bridge", "Api", "Events")][string]$Part = "All",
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
. (Join-Path $here "RestoreWidening.ps1")
. (Join-Path $here "RestoreEvents.ps1")

function Get-PartByName($Parts, [string]$Name) {
    return (@($Parts) | Where-Object { $_.name -eq $Name } | Select-Object -First 1)
}

# 随机器而变、备份与本机不同的值。
function Get-Differences($Document, $Present) {
    foreach ($item in @($Document.parts)) {
        $local = Get-PartByName $Present $item.name
        if ($null -eq $local) { continue }
        foreach ($name in $script:MachineValues[[string]$item.name]) {
            $saved = [string]$item.settings.$name
            $current = [string]$local.settings.$name
            if ($current -ne "" -and $saved -cne $current) { [ordered]@{ part = $item.name; name = $name; backup = $saved; present = $current } }
        }
    }
}

function Write-BackupSummary($Document, $Differences) {
    Write-Host ("备份时间 " + $Document.created_at + "，计算机 " + $Document.computer + "（" + $Document.platform + "）")
    $parts = @(foreach ($item in @($Document.parts)) {
            $paths = @($item.files | ForEach-Object { $_.path })
            Write-Host ("部分 " + $item.name + " " + $item.version + "：" + ($paths -join "、"))
            [ordered]@{ name = $item.name; version = $item.version; files = $paths }
        })
    foreach ($row in $Differences) { Write-Host ("与本机不同 " + $row.name + "：备份 " + $row.backup + "，本机 " + $row.present) }
    $script:Result["backup"] = [ordered]@{ created_at = [string]$Document.created_at; computer = [string]$Document.computer; platform = [string]$Document.platform; parts = $parts }
    $script:Result["differences"] = @($Differences)
}

function Assert-RestoreTarget($Item) {
    if ($Item.name -eq "bridge") {
        if ($script:BridgeRoot -eq "" -or -not (Assert-LocalBridgeService $BridgeServiceName)) { Stop-Script "invalid" "备份包含桥配置，但本机未安装桥：请先安装，或使用 -Part Api" }
        $installed = Get-BridgeVersion
    } elseif ($Item.name -eq "events") {
        if (-not (Test-EventsService $EventsServiceName)) { Stop-Script "invalid" "备份包含事件推送服务配置，但本机未安装：请先安装，或使用 -Part 仅还原其他部分" }
        $installed = Get-AppVersion $script:EventsRoot
    } else {
        if (-not (Test-ApiInstalled)) { Stop-Script "invalid" "备份包含 API 服务配置，但本机未安装 API 服务：请先安装，或使用 -Part Bridge" }
        $installed = Get-AppVersion $script:RuntimeRoot
    }
    if (Test-NewerVersion $Item.version $installed) { Stop-Script "invalid" ("备份来自更高版本 " + $Item.version + "，本机当前版本为 " + $installed + "，请先升级") }
}

# 要还原的部分。Linux 的备份在这里只能查看。
function Get-WantedParts($Document) {
    if ($Document.platform -ne "windows") { return , @() }
    return , @(@($Document.parts) | Where-Object { $Part -eq "All" -or $_.name -eq $Part })
}

function Select-RestoreParts($Document) {
    if ($Document.platform -ne "windows") { Stop-Script "invalid" "备份来自 Linux，仅可在 Linux 上使用 u8co-api restore 还原" }
    $wanted = Get-WantedParts $Document
    if ($wanted.Count -eq 0) { Stop-Script "invalid" "备份中无可还原的部分" }
    foreach ($item in $wanted) { Assert-RestoreTarget $item }
    return , $wanted
}

function New-Write([string]$Base, [string]$Name, [byte[]]$Bytes) {
    return [pscustomobject]@{ Root = $Base; Path = (Assert-UnderRoot $Base (Join-Path $Base $Name)); Bytes = $Bytes }
}

# 运行目录换了时绝对路径改指新目录；保留本机值时换回本机的。
function Edit-BridgeConfig([byte[]]$Bytes, [string]$OldRoot, $Local) {
    $text = [System.Text.Encoding]::UTF8.GetString($Bytes).TrimStart([char]0xFEFF)
    if ($OldRoot -ne "" -and $OldRoot -ne $script:BridgeRoot) { $text = $text.Replace($OldRoot.Replace("\", "\\") + "\\", $script:BridgeRoot.Replace("\", "\\") + "\\") }
    if ($KeepMachineSettings -and $null -ne $Local) {
        $config = ConvertFrom-Json $text
        foreach ($name in $script:MachineValues.bridge) {
            $config.PSObject.Properties.Remove($name)
            if ($Local.settings.Contains($name)) { $config | Add-Member -NotePropertyName $name -NotePropertyValue $Local.settings[$name] }
        }
        $text = (ConvertTo-Json -InputObject $config -Depth 20) + "`r`n"
    }
    return , (New-Object System.Text.UTF8Encoding $false).GetBytes($text)
}

# 只写桥自己的配置文件：固定的三个和备份的 config.json 指向的。
function Get-BridgeWrites($Item, $Local) {
    $files = [ordered]@{}
    foreach ($file in @($Item.files)) {
        $bytes = [Convert]::FromBase64String([string]$file.content)
        if ($file.path -eq "config.json") { $bytes = Edit-BridgeConfig $bytes ([string]$Item.root) $Local }
        $files[[string]$file.path] = $bytes
    }
    if (-not $files.Contains("config.json")) { Stop-Script "invalid" "备份中缺少 config.json" }
    $names = Get-BridgeFileNames (ConvertFrom-Json ([System.Text.Encoding]::UTF8.GetString($files["config.json"])))
    foreach ($name in @($files.Keys)) {
        if ($names -notcontains $name) { Stop-Script "invalid" ("备份中包含桥配置之外的文件：" + $name) }
        New-Write $script:BridgeRoot $name $files[$name]
    }
}

# 带盘符的路径的规范写法（C:/a/../b 为 C:\b）；其他的原样返回。
function Get-PlainPath([string]$Path) {
    $text = $Path.Replace("/", "\")
    if ($text -notmatch '^[A-Za-z]:\\') { return $Path }
    $parts = New-Object System.Collections.Generic.List[string]
    foreach ($part in $text.Substring(3).Split("\")) {
        if ($part -eq "..") { if ($parts.Count -gt 0) { $parts.RemoveAt($parts.Count - 1) } }
        elseif ($part -ne "" -and $part -ne ".") { $parts.Add($part) }
    }
    return ($text.Substring(0, 3) + ($parts -join "\"))
}

# Windows 的备份：整套文件；设置里指向旧运行目录和目录外文件的值改指新位置。
function Get-MovedSettings($Item, $Local) {
    $changes = [ordered]@{}
    $old = [string]$Item.root
    foreach ($setting in $Item.settings.PSObject.Properties) {
        $value = [string]$setting.Value
        if ($setting.Name -match '_(FILE|DIR)$') { $value = Get-PlainPath $value }
        if ($old -ne $script:RuntimeRoot -and $value.StartsWith($old + "\", [System.StringComparison]::OrdinalIgnoreCase)) { $changes[$setting.Name] = $script:RuntimeRoot + $value.Substring($old.Length) }
    }
    foreach ($file in @($Item.files | Where-Object { $_.setting -and $_.path -like "config/external/*" })) { $changes[[string]$file.setting] = Get-RuntimePath $file.path }
    if ($KeepMachineSettings) {
        foreach ($name in $script:MachineValues.api) { $changes[$name] = $Local.settings[$name] }
    }
    return $changes
}

# 分流文件里引用的密钥改指还原后的位置：运行目录换了的、备份时在 config 和 keys 之外的。
function Edit-RoutesFile([byte[]]$Bytes, $Item) {
    $document = ConvertFrom-RoutesText ([System.Text.Encoding]::UTF8.GetString($Bytes).TrimStart([char]0xFEFF))
    if ($null -eq $document) { return , $Bytes }
    $old = [string]$Item.root
    $names = @($Item.files | ForEach-Object { [string]$_.path })
    $changed = $false
    foreach ($route in @($document.routes)) {
        $path = Resolve-RouteSecret $old ([string]$route.secret_file)
        if ($path -eq "") { continue }
        $name = Get-RouteSecretName $path
        $new = $path
        if ($names -contains $name) { $new = Get-RuntimePath $name }
        elseif ($path.StartsWith($old + "\", [System.StringComparison]::OrdinalIgnoreCase)) { $new = $script:RuntimeRoot + $path.Substring($old.Length) }
        if ($new -eq $path) { continue }
        $route.secret_file = $new
        $changed = $true
    }
    if (-not $changed) { return , $Bytes }
    return , (New-Object System.Text.UTF8Encoding $false).GetBytes((ConvertTo-Json -InputObject $document -Depth 8) + "`r`n")
}

function Get-ApiWrites($Item) {
    if (@($Item.files | Where-Object { $_.path -eq "config/api.env" }).Count -eq 0) { Stop-Script "invalid" "备份中缺少 api.env" }
    foreach ($file in @($Item.files)) {
        if ([string]$file.path -notmatch '^(config|keys)/') { Stop-Script "invalid" ("备份中包含 API 配置之外的文件：" + $file.path) }
        $bytes = [Convert]::FromBase64String([string]$file.content)
        if ($file.setting -eq "U8CO_BRIDGE_ROUTES_FILE") { $bytes = Edit-RoutesFile $bytes $Item }
        New-Write $script:RuntimeRoot $file.path $bytes
    }
}

# 现有而备份里没有的配置文件，删掉（Bytes 为 $null）。
function Get-Removals([string]$Base, $Local, $Writes) {
    if ($null -eq $Local) { return }
    $kept = @($Writes | ForEach-Object { $_.Path })
    foreach ($file in @($Local.files)) {
        $path = Assert-UnderRoot $Base (Join-Path $Base $file.path)
        if ($kept -contains $path) { continue }
        Write-Host ("备份中无此文件，还原时删除：" + $file.path)
        [pscustomobject]@{ Root = $Base; Path = $path; Bytes = $null }
    }
}

function New-RestorePlan($Selected, $Present) {
    $plan = [pscustomobject]@{ Bridge = $false; Api = $false; Events = $false; Writes = @(); Settings = [ordered]@{}; Clients = [string[]]@() }
    $bridge = Get-PartByName $Selected "bridge"
    if ($null -ne $bridge) {
        $local = Get-PartByName $Present "bridge"
        $writes = @(Get-BridgeWrites $bridge $local)
        $plan.Bridge = $true
        $plan.Writes += $writes + @(Get-Removals $script:BridgeRoot $local $writes)
    }
    $events = Get-PartByName $Selected "events"
    if ($null -ne $events) {
        $local = Get-PartByName $Present "events"
        $writes = @(Get-EventsWrites $events $local)
        $plan.Events = $true
        $plan.Writes += $writes + @(Get-Removals $script:EventsRoot $local $writes)
    }
    $api = Get-PartByName $Selected "api"
    if ($null -eq $api) { return $plan }
    $local = Get-PartByName $Present "api"
    $writes = @(Get-ApiWrites $api)
    $plan.Api = $true
    $plan.Writes += $writes + @(Get-Removals $script:RuntimeRoot $local $writes)
    $plan.Settings = Get-MovedSettings $api $local
    $plan.Clients = [string[]]@($api.clients | Where-Object { $_ })
    return $plan
}

# 给一侧换上桥的密钥的命令。写明这一套安装的目录和服务名，省略时会改到缺省目录的那一套。
function Get-RotateCommand([string]$Side, [string]$SecretPath) {
    $api = $script:NotInstalled
    $events = $script:NotInstalled
    if (Test-ApiInstalled) { $api = $script:RuntimeRoot }
    if (Test-EventsInstalled) { $events = $script:EventsRoot }
    return ("rotate-secret.ps1 -Target {0} -BridgeRoot `"{1}`" -BridgeServiceName {2} -Root `"{3}`" -ServiceName {4} -EventsRoot `"{5}`" -EventsServiceName {6} -SecretFile `"{7}`"" -f
        $Side, $script:BridgeRoot, $BridgeServiceName, $api, $ServiceName, $events, $EventsServiceName, $SecretPath)
}

# 还原后本机各服务的密钥与本机桥的是不是相同：备份之后可能换过密钥，备份里也可能没有某个服务的部分。
function Test-SecretMatch($Plan) {
    $files = [ordered]@{}
    if (Test-ApiInstalled) {
        $settings = Get-PlannedSettings $Plan
        # 要还原的 api.env 没写密钥文件时在这里拒绝；不还原 API 服务时，它原有的问题不妨碍还原其他部分。
        if ($Plan.Api -or $settings["U8CO_BRIDGE_SECRET_FILE"]) { $files["Api"] = Get-ApiSecretPath $settings }
    }
    if ($script:BridgeRoot -eq "") { return }
    $path = Join-Path $script:BridgeRoot "secret.hex"
    $bridge = Get-PlannedText $Plan.Writes $path
    if ($null -eq $bridge) { return }
    if (Test-EventsInstalled) { $files["Events"] = [string](Get-PlannedEventsConfig $Plan).bridge.secret_file }
    $labels = @{ Api = "API 服务"; Events = "事件推送服务" }
    foreach ($side in @($files.Keys)) {
        $secret = Get-PlannedText $Plan.Writes $files[$side]
        if ($null -eq $secret -or $secret.Trim() -ceq $bridge.Trim()) { continue }
        Write-Warn ("还原后" + $labels[$side] + "的共享密钥与本机桥不一致，无法调用桥。还原后请执行 " + (Get-RotateCommand $side $path))
    }
}

function Save-PresentBackup($Present, [string]$Password) {
    $base = @($Present | ForEach-Object { $_.root })[0]
    if (Test-ApiInstalled) { $base = $script:RuntimeRoot }
    $dir = Assert-UnderRoot $base (Join-Path $base "backup")
    [void][System.IO.Directory]::CreateDirectory($dir)
    $path = Join-Path $dir ("before-restore-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".u8co-backup")
    Write-PrivateText $path (ConvertTo-BackupContent $Present $Password)
    Set-AdminOwner $dir
    Write-Host ("现有配置已备份到 " + $path + "（口令相同）")
    $script:Result["saved"] = $path
}

function Get-OriginalStates($Writes) {
    foreach ($item in @($Writes)) { Save-FileState $item.Root @(Get-RelativeName $item.Root $item.Path) }
}

# 写文件（原子替换，所有者 Administrators），权限改为继承所在目录的：替换会沿用原文件的权限，所以先收紧再写。
function Write-Restored($Writes) {
    $dirs = @($Writes | ForEach-Object { [System.IO.Path]::GetDirectoryName($_.Path) } | Sort-Object -Unique)
    foreach ($dir in $dirs) {
        [void][System.IO.Directory]::CreateDirectory($dir)
        Reset-FileAccess $dir
    }
    Restore-FileState $Writes
}

function Assert-RestoredConfig($Pair) {
    if ($Pair.Bridge) {
        $exe = Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot "bin\u8co-bridge.exe")
        $run = Invoke-Captured $exe @("--check-config", "--root", $script:BridgeRoot, "--service-name", $BridgeServiceName)
        if ($run.Code -ne 0) { throw ("桥的配置检查不通过：" + $run.Out + " " + $run.Err) }
    }
    if ($Pair.Api) { Assert-ApiConfig "API 配置检查" }
    if ($Pair.Events) { Assert-StoppedEventsConfig $EventsServiceName "事件推送服务的配置检查" }
}

# urlacl 和两条防火墙规则对齐当前配置；来源名单为空时删掉 API 的规则。
function Sync-RestoredNetwork($Pair, [string[]]$Clients) {
    if ($Pair.Bridge) {
        $config = Read-BridgeConfig $script:BridgeRoot
        $prefix = Get-ListenPrefix $config
        Add-UrlAcl $prefix
        Sync-Firewall $BridgeServiceName (Get-PortFromPrefix $prefix) (Get-ClientList $config) $true
    }
    if (-not $Pair.Api) { return }
    $given = @($Clients).Count -gt 0
    if (-not $given) { Remove-NamedFirewall $ServiceName $true }
    $settings = Get-ApiSettings
    $open = (-not (Test-LoopbackListen $settings)) -and (Test-ApiTls $settings)
    Sync-ApiFirewall $ServiceName $settings ($given -and $open) $Clients $true
}

function Invoke-Restore($Plan) {
    $pair = New-ServicePair $Plan.Bridge $Plan.Api $BridgeServiceName $ServiceName $Plan.Events $EventsServiceName
    Assert-PairRules $pair
    $saved = @(Get-OriginalStates $Plan.Writes)
    $oldClients = [string[]]@()
    if ($Plan.Api) { $oldClients = [string[]]@(Get-RuleSources $ServiceName | ForEach-Object { $_ }) }
    try {
        Stop-ServicePair $pair
        Write-Restored $Plan.Writes
        if ($Plan.Settings.Count -gt 0) { Set-ApiSettings $Plan.Settings }
        Assert-RestoredConfig $pair
        Sync-RestoredNetwork $pair $Plan.Clients
        Start-ServicePair $pair
    } catch {
        $problem = $_
        Undo-PairChange $pair { Restore-FileState $saved } { Sync-RestoredNetwork $pair $oldClients }
        throw $problem
    }
}

function Restore-Config([string]$Source) {
    if ($Source -eq "") { Stop-Script "invalid" "须使用 -In 指定备份文件" }
    Assert-ServiceName $BridgeServiceName
    Assert-ServiceName $EventsServiceName
    $password = Get-BackupPassword $PasswordFile
    $document = Read-BackupFile $Source $password
    $present = Get-PresentParts $ServiceName $EventsServiceName
    Write-BackupSummary $document @(Get-Differences $document $present)
    # 只能和本机装了的部分比较。
    $local = @((Get-WantedParts $document) | Where-Object { $null -ne (Get-PartByName $present $_.name) })
    $plan = $null
    $widening = @()
    if ($local.Count -gt 0) {
        $plan = New-RestorePlan $local $present
        $widening = @(Get-Widening $plan)
        foreach ($item in $widening) { Write-Host ("[放宽] " + $item) }
    }
    $script:Result["widening"] = $widening
    if ($Inspect) { return }
    $selected = Select-RestoreParts $document
    if ($widening.Count -gt 0 -and -not $ConfirmWidening) { Stop-Script "confirm_widening" "还原将放宽上述限制，未作修改；核对后请加 -ConfirmWidening" }
    Test-SecretMatch $plan
    if ($present.Count -gt 0) { Save-PresentBackup $present $password }
    Invoke-Restore $plan
    $script:Result["restored"] = @($selected | ForEach-Object { $_.name })
    Write-Host "配置已还原"
}

Initialize-ScriptResult "restore-config" $ServiceName
try {
    $source = ""
    if ($In -ne "") { $source = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($In) }
    if ($PasswordFile -ne "" -and $PasswordFile -ne "-") { $PasswordFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PasswordFile) }
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
    Initialize-EventsRoot $EventsRoot
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-restore-" { Restore-Config $source } $Json
exit $script:ExitCode
