#Requires -Version 5.1
# 把一份写入策略应用到桥和 API 服务：两边写内容相同的文件（API 的在它的 config 目录）。只装了一个时只改装了的那个。
# 校验、差异、冻结改写和写文件都由 u8co-bridge.exe --write-policy、u8co-api policy 完成，这里不重复规则。
# 首次启用要写配置并重启一次服务，之后不重启。任何一步失败都把本次写的放回原样；
# 查看之后被别处改过的策略不覆盖，写入之后又被别处改过的不放回。
[CmdletBinding()]
param(
    # 新的策略文件（UTF-8）；从标准输入读时写 -Policy:-。
    [string]$Policy = "",
    # 冻结写入：all，或逗号分隔的账套号。
    [string[]]$Freeze = @(),
    # 冻结原因，附在拒绝消息后。
    [string]$Reason = "",
    # 解除全部冻结。
    [switch]$Unfreeze,
    # 换回上一版。
    [switch]$Undo,
    # 确认放宽项：比原来放得多的每一项的编号。
    [string[]]$Confirm = @(),
    # 查看时的策略版本（show --json 的 revision）：桥的，没有桥时是 API 服务的。现在的不是这一版就不写。
    [string[]]$Expect = @(),
    # 桥和 API 服务的运行目录，缺省 %ProgramData%\U8Co 下的 u8co、api。写 none 表示本机没有装这一侧。
    [string]$BridgeRoot = "",
    [string]$BridgeServiceName = "u8co",
    # API 服务的运行目录和服务名。
    [string]$Root = "",
    [string]$ServiceName = "u8co-api",
    [string]$U8Home = "C:\U8SOFT",
    # 标准输出的最后一行写一个 JSON 对象（纯 ASCII），供安装程序和管理工具读取。
    [switch]$Json
)
$ErrorActionPreference = "Stop"
$ConfirmPreference = "None"
$ProgressPreference = "SilentlyContinue"
$PSNativeCommandUseErrorActionPreference = $false
$here = $PSScriptRoot
# 与服务读策略文件的上限相同，按文件的原始字节算。
$MaxPolicyBytes = 1048576
# 相对路径按调用者的目录解析，要在换目录之前。
if ($Policy -ne "" -and $Policy -ne "-") { $Policy = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Policy) }
Set-Location -LiteralPath $here
$common = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) "co"
. (Join-Path $common "SafePath.ps1")
. (Join-Path $common "InstallCommon.ps1")
. (Join-Path $here "ApiCommon.ps1")

# 运行一条策略命令。两侧的子命令和参数相同，结果都是一行 JSON。
function Invoke-Policy($Side, [string[]]$Arguments, [string]$InputText = "") {
    if ($Side.Name -eq "bridge") {
        $exe = Assert-UnderRoot $script:BridgeRoot (Join-Path $script:BridgeRoot "bin\u8co-bridge.exe")
        $run = Invoke-Captured $exe (@("--write-policy") + $Arguments + @("--root", $script:BridgeRoot, "--json")) $InputText
    } else {
        $run = Invoke-ApiHost "app" (@("--run", "policy") + $Arguments + @("--json")) $InputText -Utf8
    }
    if ($run.Out.Length -eq 0) { throw ($Side.Label + "未返回结果（版本过旧时请先升级）：" + $run.Err) }
    $answer = ConvertFrom-LastLine $run.Out
    if (-not $answer.ok) {
        if ($answer.differences) { $script:Result["differences"] = @($answer.differences) }
        Stop-Script $answer.code ($Side.Label + "：" + $answer.message)
    }
    return $answer
}

# 装了的每一侧：现有状态、策略文件（没启用时是启用后要用的位置）和相关设置文件。
function Get-PolicySide([string]$Name) {
    $side = [pscustomobject]@{ Name = $Name; Label = "API 服务"; Activate = $false; File = ""; Settings = ""; Changed = $false; Revision = "" }
    if ($Name -eq "bridge") {
        $side.Label = "桥"
        $side.Settings = Join-Path $script:BridgeRoot "config.json"
    } else {
        $side.Settings = Get-RuntimePath "config\api.env"
    }
    $shown = Invoke-Policy $side @("show")
    $side.Activate = ($shown.state -eq "off")
    $side.File = [string]$shown.file
    if ($side.File -eq "" -and $Name -eq "bridge") { $side.File = Join-Path $script:BridgeRoot "write-policy.json" }
    if ($side.File -eq "") { $side.File = Get-RuntimePath "config\write-policy.json" }
    $side.Revision = Get-Revision $side.File
    return $side
}

function Assert-PolicyParams {
    $accounts = Split-List $Freeze
    $given = @(($Policy -ne ""), ($accounts.Count -gt 0), [bool]$Unfreeze, [bool]$Undo | Where-Object { $_ })
    if ($given.Count -ne 1) { Stop-Script "invalid" "-Policy、-Freeze、-Unfreeze、-Undo 须且仅可指定一项" }
    foreach ($item in (Split-List $Expect)) {
        if ($item -notmatch '^([0-9a-f]{64}|none)\z') { Stop-Script "invalid" "-Expect 须填写策略文件的 SHA-256，无文件时填 none；桥与 API 服务均已安装时依次填写两项，以逗号分隔" }
    }
    if ($Reason -ne "" -and $accounts.Count -eq 0) { Stop-Script "invalid" "-Reason 仅可与 -Freeze 同时使用" }
    if ($accounts -contains "none") { Stop-Script "invalid" "解除冻结请使用 -Unfreeze" }
}

function Read-PolicyFile([string]$Path) {
    if ($Path -eq "-") { return (Get-StandardInput).ReadToEnd() }
    if (-not [System.IO.File]::Exists($Path)) { Stop-Script "invalid" ("策略文件不存在：" + $Path) }
    if ((New-Object System.IO.FileInfo $Path).Length -gt $MaxPolicyBytes) { Stop-Script "policy_invalid" ("策略文件超过 1 MiB：" + $Path) }
    return [System.IO.File]::ReadAllText($Path)
}

# 要应用的新文档；解除冻结而没有启用策略时为 $null。
function Get-NewDocument($Primary) {
    if ($Policy -ne "") { return (Read-PolicyFile $Policy) }
    if ($Undo) {
        $previous = $Primary.File + ".prev"
        if (-not [System.IO.File]::Exists($previous)) { Stop-Script "no_previous" "无上一版策略" }
        return (Read-PolicyFile $previous)
    }
    $target = "none"
    if (-not $Unfreeze) { $target = (Split-List $Freeze) -join "," }
    $arguments = @("draft", "--freeze", $target)
    if ($Reason -ne "") { $arguments += @("--reason", $Reason) }
    return (Invoke-Policy $Primary $arguments).document
}

# 两侧分别校验和比较，差异按编号合并：有一侧算放宽就按放宽。
function Get-MergedDifferences($Sides, [string]$Document) {
    $merged = [ordered]@{}
    foreach ($side in $Sides) {
        $arguments = @("check")
        # 首次启用而目录里留有旧策略文件时，写入命令会和它比较，这里也要和它比。
        if ($side.Activate -and $side.Name -eq "api") { $arguments += @("--file", $side.File) }
        $answer = Invoke-Policy $side $arguments $Document
        $side.Changed = [bool]$answer.changed
        foreach ($item in @($answer.differences | Where-Object { $_ })) {
            if (-not $merged.Contains($item.id) -or $item.widens) { $merged[$item.id] = $item }
        }
    }
    return $merged.Values
}

# 核对放宽项都已确认；返回要传给写入命令的确认清单。
function Test-NewDocument($Sides, [string]$Document) {
    $differences = @(Get-MergedDifferences $Sides $Document)
    $script:Result["differences"] = $differences
    $named = Split-List $Confirm
    $widening = @($differences | Where-Object { $_.widens } | ForEach-Object { [string]$_.id })
    # 解除冻结本身就是确认。
    if ($Unfreeze) { $named += @($widening | Where-Object { $_.StartsWith("freeze.") }) }
    $missing = @($widening | Where-Object { $named -cnotcontains $_ })
    if ($missing.Count -gt 0) {
        foreach ($item in $differences) { if ($item.widens) { Write-Host ("[放宽] " + $item.id + "  " + $item.text) } }
        Stop-Script "confirm_widening" ("存在未确认的放宽项，核对后请使用 -Confirm 逐项写明：" + ($missing -join ","))
    }
    return $widening
}

# ---- 应用和放回 ----

# 内容的 SHA-256，没有文件为 none，与两侧命令的 --expect 相同。
function Get-ContentRevision([byte[]]$Bytes) {
    if ($null -eq $Bytes) { return "none" }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return [System.BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace("-", "").ToLowerInvariant() } finally { $sha.Dispose() }
}

function Get-Revision([string]$Path) {
    if (-not [System.IO.File]::Exists($Path)) { return "none" }
    return (Get-ContentRevision ([System.IO.File]::ReadAllBytes($Path)))
}

# 写之前的原样，以及本次写完应有的内容（Written）：策略文件是新文档，.prev 是原来的策略，设置文件在写完后补上。
function Save-SideState($Side, [string]$Document) {
    $folder = Split-Path -Parent $Side.File
    $name = Split-Path -Leaf $Side.File
    $policy, $previous = @(Save-FileState $folder @($name, ($name + ".prev")))
    $settings = Save-FileState (Split-Path -Parent $Side.Settings) @(Split-Path -Leaf $Side.Settings)
    $written = Get-ContentRevision ((New-Object System.Text.UTF8Encoding $false).GetBytes($Document))
    $policy | Add-Member -NotePropertyName Written -NotePropertyValue $written
    $previous | Add-Member -NotePropertyName Written -NotePropertyValue (Get-ContentRevision $policy.Bytes)
    $settings | Add-Member -NotePropertyName Written -NotePropertyValue ""
    return [pscustomobject]@{ Label = $Side.Label; Files = @($policy, $previous, $settings); Settings = $settings; Published = $false }
}

# 只放回本次写出的内容。一侧有文件在本次写入之后又被别处改过时，那一侧整个不动。
function Restore-SideState($State) {
    $mine = @()
    foreach ($file in $State.Files) {
        $now = Get-Revision $file.Path
        if ($now -ceq (Get-ContentRevision $file.Bytes)) { continue }
        Assert-OwnContent $State $file $now
        $mine += $file
    }
    # 紧接着放回之前再核对一次；一个没放回，其余的照放。
    $failed = @(foreach ($file in $mine) {
            try {
                Assert-OwnContent $State $file (Get-Revision $file.Path)
                Restore-FileState $file
            } catch { $_.Exception.Message }
        })
    if ($failed.Count -gt 0) { throw ($failed -join "；") }
}

function Assert-OwnContent($State, $File, [string]$Now) {
    if ($Now -cne $File.Written) { throw ($State.Label + "的 " + $File.Path + " 已被其他会话修改，保留当前内容，未恢复") }
}

function Restore-AllSides($States) {
    foreach ($state in @($States | Where-Object { $_.Published })) { Invoke-RecoveryStep ("放回" + $state.Label + "的策略") { Restore-SideState $state } }
}

# 写入命令在锁内按 --expect 再核对一次；这里保证留着放回用的原样也是查看时的那一版，没有改动的一侧也核对。
function Assert-SameRevision($Side, [string]$Now) {
    if ($Now -ceq $Side.Revision) { return }
    Stop-Script "conflict" ($Side.Label + "的写入策略已被其他会话修改，本次未写入；请重新查看后再修改")
}

function Set-SidePolicy($Side, [string]$Document, [string[]]$Confirmed, $State) {
    $activate = ($Side.Activate -and $Side.Name -eq "api")
    $arguments = @("set", "--expect", $Side.Revision)
    # 改 API 设置时要求引用的文件都在：首次启用先写出策略文件，再让设置指向它。
    if ($activate) { $arguments += @("--file", $Side.File) }
    if ($Confirmed.Count -gt 0) { $arguments += @("--confirm", ($Confirmed -join ",")) }
    [void](Invoke-Policy $Side $arguments $Document)
    # 写入命令报错时什么也没有写：即使现在的内容恰好与本次要写的相同，也是别人写的，不放回。
    $State.Published = $true
    if ($activate) { Write-ApiSettings ([ordered]@{ U8CO_WRITE_POLICY_FILE = $Side.File }) }
    # 改所有者可能失败，先记下写出的内容，放回时才认得是自己写的。
    if ($Side.Activate) { $State.Settings.Written = Get-Revision $Side.Settings }
    foreach ($path in @($Side.File, ($Side.File + ".prev"), ($Side.File + ".lock"), $Side.Settings)) {
        if ([System.IO.File]::Exists($path)) { Set-AdminOwner $path }
    }
}

# 只有首次启用的一侧要重启。
function Set-AllSides($Sides, [string]$Document, [string[]]$Confirmed) {
    $changing = @($Sides | Where-Object { $_.Changed -or $_.Activate })
    $starting = @($changing | Where-Object { $_.Activate } | ForEach-Object { $_.Name })
    $restart = $null
    if ($starting.Count -gt 0) {
        $restart = New-ServicePair ($starting -contains "bridge") ($starting -contains "api") $BridgeServiceName $ServiceName
    }
    $saved = @()
    try {
        if ($null -ne $restart) { Stop-ServicePair $restart }
        foreach ($side in $Sides) { if ($changing -notcontains $side) { Assert-SameRevision $side (Get-Revision $side.File) } }
        foreach ($side in $changing) {
            $state = Save-SideState $side $Document
            Assert-SameRevision $side (Get-ContentRevision $state.Files[0].Bytes)
            $saved += $state
            Set-SidePolicy $side $Document $Confirmed $state
        }
        if ($null -ne $restart) { Start-ServicePair $restart }
    } catch {
        $problem = $_
        if ($null -ne $restart) { Undo-PairChange $restart { Restore-AllSides $saved } }
        else { Restore-AllSides $saved }
        throw $problem
    }
    $script:Result["changed"] = ($changing.Count -gt 0)
    $script:Result["activated"] = $starting
}

# -Expect 依次对应装了的各侧；只给一个时核对第一侧。
function Assert-ExpectedRevisions($Sides) {
    $expected = Split-List $Expect
    if ($expected.Count -gt $Sides.Count) { Stop-Script "invalid" "-Expect 的数量多于已安装的服务数" }
    for ($i = 0; $i -lt $expected.Count; $i++) {
        if ($Sides[$i].Revision -cne $expected[$i]) { Stop-Script "conflict" "写入策略已被其他会话修改，请重新核对后再保存" }
    }
}

function Update-Policy {
    Assert-ServiceName $BridgeServiceName
    Assert-PolicyParams
    $pair = New-ServicePair ($script:BridgeRoot -ne "") (Test-ApiInstalled) $BridgeServiceName $ServiceName
    $names = @()
    if ($pair.Bridge) { $names += "bridge" }
    if ($pair.Api) { $names += "api" }
    $sides = @($names | ForEach-Object { Get-PolicySide $_ })
    $script:Result["sides"] = $names
    Assert-ExpectedRevisions $sides
    # 冻结、解除、回退的起点：已经启用策略的第一侧。
    $primary = @(@($sides | Where-Object { -not $_.Activate }) + $sides)[0]
    $document = Get-NewDocument $primary
    if ($null -eq $document) {
        $script:Result["changed"] = $false
        $script:Result["activated"] = @()
        $script:Result["differences"] = @()
        Write-Host "未启用写入策略，无需解除"
        return
    }
    $confirmed = @(Test-NewDocument $sides $document)
    Set-AllSides $sides $document $confirmed
    foreach ($item in @($script:Result["differences"])) { Write-Host ($item.id + "  " + $item.text) }
    if ($script:Result["changed"]) { Write-Host "写入策略已应用" }
    else { Write-Host "写入策略无变化" }
}

Initialize-ScriptResult "set-policy" $ServiceName
try {
    Initialize-ApiRoot $here $Root $BridgeRoot $U8Home $PSBoundParameters.ContainsKey("U8Home")
} catch {
    if (-not $Json) { throw }
    Complete-Failure $_ $Json
    exit $script:ExitCode
}
Invoke-LoggedScript $ServiceName "u8co-policy-" { Update-Policy } $Json
exit $script:ExitCode
