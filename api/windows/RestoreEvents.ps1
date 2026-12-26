#Requires -Version 5.1
# 还原事件推送服务的部分：改写 config.json 里随位置和机器而变的值，核对推送地址有没有改变。
# restore-config.ps1 在 EventsCommon.ps1、BackupCommon.ps1、RestoreWidening.ps1 之后加载。

# 引用的文件改指还原后的位置；状态库总是用本机现在的，本机没有设置时用缺省位置；保留本机值时桥地址和状态地址用本机的。
function Edit-EventsConfig([byte[]]$Bytes, $Item, $Local) {
    $config = [System.Text.Encoding]::UTF8.GetString($Bytes).TrimStart([char]0xFEFF) | ConvertFrom-Json
    $paths = @{}
    foreach ($file in @($Item.files | Where-Object { $_.setting })) { $paths[[string]$file.setting] = Get-EventsPath $file.path }
    foreach ($entry in (Get-EventsReferences $config)) {
        if ($paths.Contains($entry.Id)) { Set-JsonValue $entry.Holder $entry.Name $paths[$entry.Id] }
    }
    $present = $null
    if (Test-EventsInstalled) { $present = Read-EventsConfig }
    Set-JsonValue $config "state_path" (Get-EventsStatePath $present)
    if ($KeepMachineSettings -and $null -ne $Local) {
        Set-JsonValue (Get-JsonSection $config "bridge") "base_url" ([string]$Local.settings["bridge.base_url"])
        Set-JsonValue (Get-JsonSection $config "health") "listen" ([string]$Local.settings["health.listen"])
    }
    return , (New-Object System.Text.UTF8Encoding $false).GetBytes((ConvertTo-EventsText $config))
}

function Get-EventsWrites($Item, $Local) {
    if (@($Item.files | Where-Object { $_.path -eq "config/config.json" }).Count -eq 0) { Stop-Script "invalid" "备份里没有事件推送服务的 config.json" }
    foreach ($file in @($Item.files)) {
        if ([string]$file.path -notmatch '^config/') { Stop-Script "invalid" ("备份里有事件推送服务配置之外的文件：" + $file.path) }
        $bytes = [Convert]::FromBase64String([string]$file.content)
        if ($file.path -eq "config/config.json") { $bytes = Edit-EventsConfig $bytes $Item $Local }
        New-Write $script:EventsRoot $file.path $bytes
    }
}

function Get-PlannedEventsText($Plan) {
    return (Get-PlannedText $Plan.Writes (Get-EventsPath "config\config.json"))
}

function Get-PlannedEventsConfig($Plan) {
    return (Get-PlannedEventsText $Plan | ConvertFrom-Json)
}

# 不经宿主程序：它只运行 u8co-events 的命令，而本机可能没有装 API 服务。
function Get-EventsWidening($Plan) {
    $pair = [ordered]@{
        current = [ordered]@{ env = @{}; events = (Get-CurrentText (Get-EventsPath "config\config.json")) }
        new     = [ordered]@{ env = @{}; events = (Get-PlannedEventsText $Plan) }
    }
    $run = Invoke-Captured (Get-EventsPath "app\runtime\python.exe") @("-X", "utf8", "-B", "-m", "u8co_api", "restore-review") (ConvertTo-AsciiJson $pair) -Utf8
    Assert-HostOk $run "核对推送地址"
    (ConvertFrom-LastLine $run.Out).widening
}
