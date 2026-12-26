#Requires -Version 5.1
# 事件推送服务的推送地址、签名密钥、账套和操作员：读取 -SettingsFile，改 config.json 的内容。
# install-events.ps1、set-events.ps1 在 EventsCommon.ps1 之后加载。只在内存里改，写文件由调用方做。

$script:AccountChoices = @("sources", "types", "archives")
# 按会计年度存放的档案，与 events/u8co_events/config.py 的 PER_YEAR_ARCHIVES 相同。
$script:YearArchives = @("account", "exchange_rate")

function Assert-KnownNames($Object, [string[]]$Allowed, [string]$Where) {
    if ($Object -isnot [System.Management.Automation.PSCustomObject]) { Stop-Script "invalid" ($Where + "应为 JSON 对象") }
    foreach ($item in $Object.PSObject.Properties) {
        if ($Allowed -cnotcontains $item.Name) { Stop-Script "invalid" ($Where + "包含无法识别的键 " + $item.Name + "；可用键：" + ($Allowed -join "、")) }
    }
}

# http(s) 地址，只含 ASCII，不带账号口令和片段。规则与 events/u8co_events/publish_config.py 相同。
function Test-PushUrl([string]$Url) {
    if ($Url -notmatch '^[\x21\x22\x24-\x7e]+\z') { return $false }
    $match = [regex]::Match($Url, '^(?i:https?)://(?:\[[0-9A-Fa-f:.]+\]|[^/?\[\]:@]+)(?::([0-9]{0,5}))?(?:[/?].*)?\z')
    if (-not $match.Success) { return $false }
    $port = $match.Groups[1].Value
    return ($port -eq "" -or ([int]$port -ge 1 -and [int]$port -le 65535))
}

# whsec_ 加 24 到 64 个字节的 base64，与 events/u8co_events/http_push.py 相同。
function Test-PushSecret([string]$Text) {
    if ($Text -cnotmatch '^whsec_([A-Za-z0-9+/]+={0,2})\z') { return $false }
    try { $count = [Convert]::FromBase64String($Matches[1]).Length } catch [System.FormatException] { return $false }
    return ($count -ge 24 -and $count -le 64)
}

function New-PushSecret {
    $bytes = New-Object byte[] 32
    $random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    return ("whsec_" + [Convert]::ToBase64String($bytes))
}

function Assert-AccountRow($Row) {
    Assert-KnownNames $Row (@("acc", "operator", "password", "year") + $script:AccountChoices) "设置文件的 accounts "
    if ([string]$Row.acc -eq "") { Stop-Script "invalid" "设置文件的 accounts 每项都要有 acc" }
    Assert-AccountCodes @([string]$Row.acc) "设置文件的 acc"
    $where = "账套 " + $Row.acc + " 的"
    if ((Test-JsonName $Row "operator") -and [string]$Row.operator -notmatch '^[^\s\x00-\x1f\x7f''";\\]{1,20}\z') { Stop-Script "invalid" ($where + "操作员编码须为 1 到 20 个字符，不含空白、引号、分号、反斜杠") }
    if ((Test-JsonName $Row "password") -and ($Row.password -isnot [string] -or $Row.password -eq "")) { Stop-Script "invalid" ($where + "口令不能为空") }
    if ($null -ne $Row.year -and [string]$Row.year -notmatch '^[0-9]{4}\z') { Stop-Script "invalid" ($where + "年度必须是 4 位数字") }
}

function Assert-AccountRows($Rows) {
    foreach ($row in $Rows) { Assert-AccountRow $row }
    $codes = @($Rows | ForEach-Object { [string]$_.acc })
    if (@($codes | Sort-Object -Unique).Count -ne $codes.Count) { Stop-Script "invalid" "设置文件里账套号重复" }
}

function Read-SettingsDocument([string]$Source) {
    if ($Source -eq "") { return [pscustomobject]@{} }
    if ($Source -eq "-") { $text = (Get-StandardInput).ReadToEnd() }
    elseif ([System.IO.File]::Exists($Source)) { $text = [System.IO.File]::ReadAllText($Source) }
    else { Stop-Script "invalid" ("设置文件不存在：" + $Source) }
    $document = $null
    # 解析错误的原文可能带出口令，不转述。
    try { $document = ConvertFrom-Json $text } catch { Stop-Script "invalid" "设置文件不是 JSON" }
    Assert-KnownNames $document @("push_url", "push_secret", "accounts") "设置文件"
    return $document
}

function Read-AccountRows($Document) {
    if (-not (Test-JsonName $Document "accounts")) { return }
    if ($Document.accounts -isnot [array]) { Stop-Script "invalid" "设置文件的 accounts 应为数组" }
    Assert-AccountRows $Document.accounts
    $Document.accounts
}

# 参数和设置文件合成一份：PushUrl、PushSecret（没给为空串）、Accounts。
function Read-EventsSettings([string]$Source, [string]$Url) {
    $document = Read-SettingsDocument $Source
    if ($Url -ne "" -and (Test-JsonName $document "push_url")) { Stop-Script "invalid" "推送地址仅可在一处指定：-PushUrl 或设置文件的 push_url" }
    if (Test-JsonName $document "push_url") {
        $Url = [string]$document.push_url
        if ($Url -eq "") { Stop-Script "invalid" "推送地址不能为空" }
    }
    if ($Url -ne "" -and -not (Test-PushUrl $Url)) { Stop-Script "invalid" "推送地址应为 http(s)://主机[:端口]/路径：只用 ASCII 字符，不带账号口令和片段" }
    if ((Test-JsonName $document "push_secret") -and -not (Test-PushSecret ([string]$document.push_secret))) { Stop-Script "invalid" "push_secret 必须是 whsec_ 加 24 到 64 个字节的 base64" }
    $rows = @(Read-AccountRows $document)
    return [pscustomobject]@{ PushUrl = $Url; PushSecret = [string]$document.push_secret; Accounts = $rows }
}

# ---- 改 config.json 的内容 ----

function New-EventsConfig([string]$BridgeUrl, [int]$Port) {
    return [pscustomobject]@{
        state_path = (Get-EventsPath "data\state.sqlite3")
        bridge     = [pscustomobject]@{ base_url = $BridgeUrl; secret_file = (Get-EventsPath "config\bridge-secret.hex") }
        accounts   = [object[]]@()
        publisher  = [pscustomobject]@{ kind = "http" }
        push       = [pscustomobject]@{}
        health     = [pscustomobject]@{ listen = ("127.0.0.1:" + $Port) }
    }
}

function Set-EventsPushUrl($Config, [string]$Url) {
    Set-JsonValue (Get-JsonSection $Config "push") "url" $Url
}

function Set-EventsPushSecret($Config, [string]$Secret, $Files) {
    $Files["config\push.secret"] = $Secret + "`r`n"
    Set-JsonValue (Get-JsonSection $Config "push") "secret_file" (Get-EventsPath "config\push.secret")
}

function Set-EventsPort($Config, [int]$Port) {
    $listen = Get-EventsListen $Config
    $name = "127.0.0.1"
    if ($listen -ne "") { $name = $listen.Substring(0, $listen.LastIndexOf(":")) }
    Set-JsonValue (Get-JsonSection $Config "health") "listen" ($name + ":" + $Port)
}

# 账套现在的操作员文件；没有这个账套或文件时为空对象。
function Read-SavedOperator($Account) {
    $path = [string]$Account.operator_file
    if ($path -eq "" -or -not [System.IO.File]::Exists($path)) { return [pscustomobject]@{} }
    try { return ([System.IO.File]::ReadAllText($path) | ConvertFrom-Json) } catch { return [pscustomobject]@{} }
}

# 操作员文件的内容：没给的沿用原来的；换了操作员必须给口令。
function Get-OperatorText($Row, $Saved) {
    $code = [string]$Saved.operator
    if (Test-JsonName $Row "operator") { $code = [string]$Row.operator }
    $password = [string]$Row.password
    if ($password -eq "" -and $code -ceq [string]$Saved.operator) { $password = [string]$Saved.password }
    if ($code -eq "" -or $password -eq "") { Stop-Script "invalid" ("账套 " + $Row.acc + " 须提供操作员和口令") }
    $year = $Saved.year
    if (Test-JsonName $Row "year") { $year = $Row.year }
    $made = [ordered]@{ acc = [string]$Row.acc; operator = $code; password = $password }
    if ($null -ne $year) { $made["year"] = [string]$year }
    return ((ConvertTo-Json -InputObject $made) + "`r`n")
}

# 订阅了按年度存放的档案时不能直接改年度：状态库里是原年度的水位和快照，换了年度会漏掉变化、误报删除。
function Assert-SameYear($Account, [string]$Text, $Saved) {
    if (@($Account.sources) -cnotcontains "archives") { return }
    # 没写 archives 时订阅缺省的档案，其中有这两种。
    if ($null -ne $Account.archives -and @($Account.archives | Where-Object { $script:YearArchives -ccontains $_ }).Count -eq 0) { return }
    if ([string]($Text | ConvertFrom-Json).year -ceq [string]$Saved.year) { return }
    Stop-Script "invalid" ("账套 " + $Account.acc + " 订阅了会计科目或汇率档案（account、exchange_rate），不能直接改年度。先按 docs/events.md 的「换年度重置」停止服务、清掉这两种档案的记录，再改 " + $Account.operator_file + " 的 year")
}

# 已有的账套更新，没有的加在后面，其余不动。
function Set-EventsAccounts($Config, $Rows, $Files) {
    foreach ($row in @($Rows)) {
        $code = [string]$row.acc
        $account = @($Config.accounts | Where-Object { $_.acc -ceq $code }) | Select-Object -First 1
        $name = "config\operator-" + $code + ".json"
        $saved = Read-SavedOperator $account
        $Files[$name] = Get-OperatorText $row $saved
        if ($null -ne $account) { Assert-SameYear $account $Files[$name] $saved }
        else {
            $account = [pscustomobject]@{ acc = $code }
            Set-JsonValue $Config "accounts" ([object[]](@($Config.accounts | Where-Object { $_ }) + $account))
        }
        Set-JsonValue $account "operator_file" (Get-EventsPath $name)
        foreach ($choice in $script:AccountChoices) {
            if (-not (Test-JsonName $row $choice)) { continue }
            $value = $null
            if ($null -ne $row.$choice) { $value = [object[]]@($row.$choice) }
            Set-JsonValue $account $choice $value
        }
    }
}

# 去掉账套和它在 config 目录里的操作员文件。
function Remove-EventsAccounts($Config, [string[]]$Codes, $Files) {
    foreach ($code in $Codes) {
        if (@($Config.accounts | Where-Object { $_.acc -ceq $code }).Count -eq 0) { Stop-Script "invalid" ("未配置推送账套 " + $code) }
        if ([System.IO.File]::Exists((Get-EventsPath ("config\operator-" + $code + ".json")))) { $Files["config\operator-" + $code + ".json"] = $null }
    }
    $left = @($Config.accounts | Where-Object { $Codes -cnotcontains $_.acc })
    if ($left.Count -eq 0) { Stop-Script "invalid" "至少要留一个账套；不再推送时停止或卸载事件推送服务" }
    Set-JsonValue $Config "accounts" ([object[]]$left)
}

function Get-EventsAccountCodes($Config) {
    return [string[]]@($Config.accounts | Where-Object { $_ } | ForEach-Object { [string]$_.acc })
}
