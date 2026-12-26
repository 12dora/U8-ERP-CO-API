#Requires -Version 5.1
# 还原前核对哪些限制会变宽，restore-config.ps1 用（在 BackupCommon.ps1 之后加载）。
# API 服务的规则在 u8co-api restore-review，这里只取两份配置传给它；桥的 config.json 在本文件比较，写入策略由 u8co-bridge.exe 比较。

function Get-CurrentText([string]$Path) {
    if ($Path -eq "" -or -not [System.IO.File]::Exists($Path)) { return $null }
    return [System.IO.File]::ReadAllText($Path)
}

# 还原后这个路径的内容：要写的用备份里的，要删的没有，其余用现有文件；都没有为 $null。
function Get-PlannedText($Writes, [string]$Path) {
    if ($Path -eq "") { return $null }
    # 设置里的写法可能带 / 或 ..，要写的路径都是规范的。
    $Path = [System.IO.Path]::GetFullPath($Path)
    $write = @($Writes | Where-Object { $_.Path -eq $Path }) | Select-Object -First 1
    if ($null -eq $write) { return (Get-CurrentText $Path) }
    if ($null -eq $write.Bytes) { return $null }
    return [System.Text.Encoding]::UTF8.GetString($write.Bytes).TrimStart([char]0xFEFF)
}

function ConvertFrom-EnvText([string]$Text) {
    $map = [ordered]@{}
    foreach ($line in ($Text -split "\r?\n")) {
        $match = [regex]::Match($line, '^\s*([A-Za-z0-9_]+)\s*=\s*(.*?)\s*$')
        if ($match.Success) { $map[$match.Groups[1].Value] = ($match.Groups[2].Value -replace '^"(.*)"$', '$1') }
    }
    return $map
}

# 还原后 api.env 的全部设置。
function Get-PlannedSettings($Plan) {
    $settings = ConvertFrom-EnvText (Get-PlannedText $Plan.Writes (Get-RuntimePath "config\api.env"))
    foreach ($name in @($Plan.Settings.Keys)) { $settings[$name] = [string]$Plan.Settings[$name] }
    return $settings
}

# restore-review 要的一份配置：现在没有而备份里有的、现在有而备份里没有的设置都由它比较。没设 U8CO_TRUST_FILE 时用缺省位置。
function Get-ReviewState($Settings, $Writes) {
    $trust = [string]$Settings["U8CO_TRUST_FILE"]
    if ($trust -eq "") { $trust = Get-RuntimePath "config\u8co-trust.json" }
    return [ordered]@{
        env     = $Settings
        keys    = (Get-PlannedText $Writes ([string]$Settings["U8CO_KEYS_FILE"]))
        trust   = (Get-PlannedText $Writes $trust)
        policy  = (Get-PlannedText $Writes ([string]$Settings["U8CO_WRITE_POLICY_FILE"]))
        compose = $null
    }
}

function Get-Added($Old, $New) {
    return @($New | Where-Object { $_ -and @($Old) -notcontains $_ })
}

function Get-ApiWidening($Plan) {
    $current = ConvertTo-SettingMap (Get-ApiSettings)
    $new = Get-PlannedSettings $Plan
    $pair = [ordered]@{ current = (Get-ReviewState $current @()); new = (Get-ReviewState $new $Plan.Writes) }
    $run = Invoke-ApiHost "app" @("--run", "restore-review") (ConvertTo-AsciiJson $pair) -Utf8
    Assert-HostOk $run "核对还原内容"
    (ConvertFrom-LastLine $run.Out).widening
    $added = Get-Added @(Get-RuleSources $ServiceName | ForEach-Object { $_ }) $Plan.Clients
    if (@($added).Count -gt 0) { "API 服务的防火墙放行地址增加：" + (@($added) -join "、") }
}

function Get-BridgeAccountWidening($Old, $New) {
    foreach ($acc in (Get-Added $Old.allowedAccounts $New.allowedAccounts)) { "桥允许的账套增加 " + $acc }
    $kept = @($Old.readOnlyAccounts | Where-Object { @($New.allowedAccounts) -contains $_ })
    foreach ($acc in (Get-Added $New.readOnlyAccounts $kept)) { "桥上账套 " + $acc + " 由只读变为可写" }
}

function Get-BridgeAccessWidening($Old, $New) {
    $before = Get-ClientList $Old
    $after = Get-ClientList $New
    $clients = @(Get-Added $before $after)
    if ($clients.Count -gt 0) { "桥的防火墙放行地址增加：" + ($clients -join "、") }
    $exceptions = ConvertTo-Json -InputObject @($New.readOnlyExceptions) -Depth 8 -Compress
    if ($New.readOnlyExceptions -and $exceptions -cne (ConvertTo-Json -InputObject @($Old.readOnlyExceptions) -Depth 8 -Compress)) { "桥的只读账套例外放行与现在不同" }
    if ($New.accountOps.enabled) { Get-AccountOpsWidening $Old $New }
    Get-BridgeSwitchWidening $Old $New
}

function Get-BridgeSwitchWidening($Old, $New) {
    if ($New.enableReplicatedWrites -and -not $Old.enableReplicatedWrites) { "桥的第二级写入将启用" }
    foreach ($acc in (Get-Added $Old.testAccounts $New.testAccounts)) { "桥的测试账套增加 " + $acc }
    if ($New.permCheckOperations -and -not $Old.permCheckOperations) { "桥的写入操作权限自检将启用" }
    if ($Old.writePermission -eq "enforce" -and $New.writePermission -ne "enforce") { "桥写入前将不再按 U8 功能权限拒绝操作员" }
    $operators = @(Get-Added $Old.permEvaluateOperators $New.permEvaluateOperators)
    if ($operators.Count -gt 0) { "桥上可查询其他操作员权限的操作员增加：" + ($operators -join "、") }
}

# accountOps.targets 的账套号：字符串或数组，每项是 801、801-803 或逗号分隔的几个。
function Get-TargetAccounts($Targets) {
    foreach ($item in @(@($Targets) -join "," -split "," | ForEach-Object { $_.Trim() })) {
        $match = [regex]::Match($item, '^([0-9]{3})(?:\s*-\s*([0-9]{3}))?\z')
        if (-not $match.Success) { continue }
        $first = [int]$match.Groups[1].Value
        $last = $first
        if ($match.Groups[2].Success) { $last = [int]$match.Groups[2].Value }
        for ($i = $first; $i -le $last; $i++) { $i.ToString("000") }
    }
}

# 账套维护没有单独的来源名单时用桥的名单。
function Get-AccountOpsClients($Config) {
    $own = @($Config.accountOps.allowedClients | Where-Object { $_ })
    if ($own.Count -gt 0) { return $own }
    return (Get-ClientList $Config)
}

function Get-AccountOpsWidening($Old, $New) {
    if (-not $Old.accountOps.enabled) {
        "桥的账套维护接口将启用"
        return
    }
    $targets = @(Get-Added @(Get-TargetAccounts $Old.accountOps.targets) @(Get-TargetAccounts $New.accountOps.targets))
    if ($targets.Count -gt 0) { "桥的账套维护可以覆盖和删除的账套增加：" + ($targets -join "、") }
    $open = @(Get-Added $New.accountOps.protect $Old.accountOps.protect)
    if ($open.Count -gt 0) { "桥的账套维护不再保护的账套：" + ($open -join "、") }
    $clients = @(Get-Added @(Get-AccountOpsClients $Old) @(Get-AccountOpsClients $New))
    if ($clients.Count -gt 0) { "桥的账套维护允许调用的地址增加：" + ($clients -join "、") }
}

function Get-BridgePolicyWidening($Old, $New, $Writes) {
    $path = [string]$New.writePolicyFile
    if ($path -eq "") {
        if ($Old.writePolicyFile) { "桥不再启用写入策略，全部写入放行" }
        return
    }
    if (-not [System.IO.Path]::IsPathRooted($path)) { $path = Join-Path $script:BridgeRoot $path }
    $text = Get-PlannedText $Writes $path
    if ($null -eq $text) { return }
    $exe = Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot "bin\u8co-bridge.exe")
    $run = Invoke-Captured $exe @("--write-policy", "check", "--root", $script:BridgeRoot, "--json") $text
    $answer = ConvertFrom-LastLine $run.Out
    # 备份里的策略无效时写入全部拒绝，不算放宽。
    if (-not $answer.ok -and $answer.code -ne "policy_invalid") { throw ("核对桥的写入策略失败：" + $answer.message) }
    foreach ($item in @($answer.differences | Where-Object { $_.widens })) { "桥的写入策略：" + $item.text }
}

# 要还原的内容比现在放宽的各项，每项一句话。
function Get-Widening($Plan) {
    if ($Plan.Bridge) {
        $new = Get-PlannedText $Plan.Writes (Join-Path $script:BridgeRoot "config.json") | ConvertFrom-Json
        $old = Read-BridgeConfig $script:BridgeRoot
        Get-BridgeAccountWidening $old $new
        Get-BridgeAccessWidening $old $new
        Get-BridgePolicyWidening $old $new $Plan.Writes
    }
    if ($Plan.Api) { Get-ApiWidening $Plan }
}
