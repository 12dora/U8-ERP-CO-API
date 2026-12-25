# SQL 门禁的解析部分：用 ScriptDom 编译并运行同目录的 *.cs。由 check_sql.py 调用。
param(
    [Parameter(Mandatory = $true)][string]$Library,
    [Parameter(Mandatory = $true)][string]$Cache,
    [Parameter(Mandatory = $true)][string]$InputPath,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [string]$Snapshot = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -Path $Library
if (-not (Test-Path -LiteralPath $Cache)) {
    $sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
    $refs = @($Library, 'netstandard', 'System.Collections', 'System.Collections.Concurrent', 'System.Linq', 'System.Runtime',
        'System.Runtime.Extensions', 'System.Text.Json', 'System.Text.RegularExpressions', 'System.Threading', 'System.Threading.Tasks.Parallel', 'System.Memory')
    $temp = "$Cache.$PID"
    Add-Type -Path $sources -ReferencedAssemblies $refs -OutputAssembly $temp -OutputType Library -IgnoreWarnings
    Move-Item -LiteralPath $temp -Destination $Cache -Force
}
Add-Type -Path $Cache
[U8CoSqlGate.Gate]::Run($InputPath, $Snapshot, $OutputPath)
