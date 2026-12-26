# 开发命令入口（Windows PowerShell 5.1 和 PowerShell 7），用法见 .\dev.ps1 --help 和 docs/development.md。
# bridge、build-bridge 只用 Windows 自带的组件（U8 服务器上不需要装 uv）；其他子命令转到 scripts/dev/dev.py，需要 uv。
$ErrorActionPreference = "Stop"

# 用当前这个版本的 PowerShell 另起进程运行脚本。不捕获输出，调用方随后读 $LASTEXITCODE。
function Invoke-RepoScript([string]$Script, [string[]]$Arguments) {
    $name = "powershell.exe"
    if ($PSVersionTable.PSVersion.Major -ge 6) { $name = "pwsh.exe" }
    & (Join-Path $PSHOME $name) -NoProfile -ExecutionPolicy Bypass -File $Script @Arguments
}

# 编译桥（co/bridge/build.ps1）并自检；自检的临时目录放在编译输出下，不进在用实例的运行目录。
function Build-DevBridge([string]$Bridge, [string[]]$Arguments) {
    Invoke-RepoScript (Join-Path $Bridge "build.ps1") $Arguments
    if ($LASTEXITCODE -ne 0) { return }
    $out = Join-Path $Bridge "out"
    & (Join-Path $out "u8co-bridge.exe") --selftest --root (Join-Path $out "selftest")
}

# 逗号分隔的参数在 PowerShell 里是数组，合回一个字符串再传给子进程。
$words = @(foreach ($item in $args) { if ($item -is [array]) { $item -join "," } else { [string]$item } })
$command = ""
if ($words.Count -gt 0) { $command = $words[0] }

if ($command -eq "bridge" -or $command -eq "build-bridge") {
    if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
        [Console]::Error.WriteLine("桥只能在 Windows 上编译和运行；其他系统可以推送后由 CI 编译（docs/development.md）")
        exit 1
    }
    $bridge = Join-Path (Join-Path $PSScriptRoot "co") "bridge"
    $rest = @($words | Select-Object -Skip 1)
    if ($command -eq "build-bridge") { Build-DevBridge $bridge $rest }
    else { Invoke-RepoScript (Join-Path $bridge "test-instance.ps1") $rest }
    exit $LASTEXITCODE
}

if (-not (Get-Command uv -ErrorAction SilentlyContinue)) {
    [Console]::Error.WriteLine("未找到 uv。安装方法：https://docs.astral.sh/uv/getting-started/installation/")
    exit 1
}
$api = Join-Path $PSScriptRoot "api"
$program = Join-Path (Join-Path (Join-Path $PSScriptRoot "scripts") "dev") "dev.py"
& uv run --quiet --frozen --project $api python $program @args
exit $LASTEXITCODE
