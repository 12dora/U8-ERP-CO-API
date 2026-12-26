"""配置备份脚本的纯函数：与 Linux 侧的文件格式互通、路径和版本规则、还原时改写的值。都不需要 Windows。"""

from __future__ import annotations

import base64
import json
import sys
import tempfile
import unittest
from pathlib import Path

from ps_support import ROOT, find_pwsh, run_ps

PASSWORD = "示例备份口令-0001"
_LOAD = f". '{ROOT / 'api/windows/ConnectionFile.ps1'}'\n. '{ROOT / 'api/windows/BackupCommon.ps1'}'\n"
# restore-config.ps1 本身不能 dot-source（会直接执行），只取它的函数定义。
_RESTORE = (
    "$t = $null; $e = $null\n"
    f"$ast = [System.Management.Automation.Language.Parser]::ParseFile('{ROOT / 'api/windows/restore-config.ps1'}', [ref]$t, [ref]$e)\n"
    "foreach ($f in $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) "
    "{ . ([scriptblock]::Create($f.Extent.Text)) }\n"
)
_SAFE = f". '{ROOT / 'co/SafePath.ps1'}'\n"
_PLAN_STUBS = (
    _SAFE
    + "function Assert-UnderRoot($Root, $Path) { return $Path }\n"
    "function Stop-Script([string]$Code, [string]$Message) { throw $Message }\n"
    "function Write-Warn([string]$Message) { }\n"
    "function Assert-ServiceName([string]$Name) { }\n"
    "function Get-BackupPassword([string]$Source) { 'x' }\n"
    "function Read-BackupFile([string]$Path, [string]$Password) { $script:doc }\n"
    "function Get-PresentParts([string]$Name) { return , $script:present }\n"
    "function Write-BackupSummary($Document, $Differences) { }\n"
    "function Get-MovedSettings($Item, $Local) { [ordered]@{} }\n"
    "function Get-Widening($Plan) {\n"
    "  foreach ($w in $Plan.Writes) {\n"
    "    $name = (Get-RelativeName $w.Root $w.Path)\n"
    "    if ($null -eq $w.Bytes) { $name = '-' + $name }\n"
    "    $name\n  }\n}\n"
    "function New-Part([string]$Name, [string[]]$Paths) {\n"
    "  $files = @($Paths | ForEach-Object { [pscustomobject]@{ path = $_; setting = ''; content = 'e30=' } })\n"
    "  [pscustomobject]@{ name = $Name; version = '0.0.1'; root = 'C:\\x'; files = $files; settings = @{}; clients = @() }\n}\n"
    "function New-Doc([string]$Platform, $Parts) { [pscustomobject]@{ platform = $Platform; parts = $Parts } }\n"
    "function Write-Host { }\n"
    "$script:Result = @{}\n$Part = 'All'\n$PasswordFile = 'x'\n"
)


def _backup_file():
    """api 包的备份格式模块；本机没有它的依赖（cryptography）时返回 None。"""
    sys.path.insert(0, str(ROOT / "api"))
    try:
        from u8co_api import backup_file
    except ImportError:
        return None
    finally:
        sys.path.pop(0)
    return backup_file


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class BackupTest(unittest.TestCase):
    def test_paths_and_versions(self) -> None:
        paths = ["config/api.env", ".env", "../x", "/etc/x", "C:/x", "bin/x.json", "config/a.ps1", "data/x", "config/x ", "sql.json"]
        quoted = ",".join(f"'{item}'" for item in paths)
        got = run_ps(_LOAD + f"foreach ($p in @({quoted})) {{ Test-BackupPath $p }}")
        self.assertEqual(got, [True, True, False, False, False, False, False, False, False, True])
        body = "Test-NewerVersion '0.10.0' '0.2.0+x'; Test-NewerVersion '0.2.0' '0.2.0.0'; Test-NewerVersion 'latest' '1.0'"
        self.assertEqual(run_ps(_LOAD + body), [True, False, False])

    @unittest.skipUnless(_backup_file(), "没有 api 包的依赖")
    def test_both_sides_read_each_other(self) -> None:
        bf = _backup_file()
        with tempfile.TemporaryDirectory() as folder:
            made = Path(folder, "made.u8co-backup")
            body = (
                "$file = [ordered]@{ path = 'config/u8co-trust.json'; setting = 'U8CO_TRUST_FILE'; content = 'ZGVtbwo=' }\n"
                "$part = [ordered]@{ name = 'api'; version = '0.2.0'; root = 'C:\\x'; settings = [ordered]@{ U8CO_ACCOUNTS = '801' }; "
                "clients = [string[]]@(); files = [object[]]@($file) }\n"
                f"[System.IO.File]::WriteAllText('{made}', (ConvertTo-BackupContent @($part) '{PASSWORD}'))\n"
            )
            run_ps(_LOAD + body + "1")
            loaded = bf.unpack(made.read_bytes(), PASSWORD)
            self.assertEqual((loaded.platform, loaded.parts[0].settings), ("windows", {"U8CO_ACCOUNTS": "801"}))
            self.assertEqual(loaded.parts[0].files[0].content, b"demo\n")
            back = Path(folder, "back.u8co-backup")
            entry = bf.Entry("keys/u8co-keys.json", b"{}", "U8CO_KEYS_FILE")
            part = bf.Part("api", "0.2.0", "/srv/u8co", (entry,), {"U8CO_ACCOUNTS": "802"})
            back.write_bytes(bf.pack(bf.Backup("2026-01-01T00:00:00Z", "HOST", "linux", (part,)), PASSWORD))
            body = (
                f"$d = Read-BackupFile '{back}' '{PASSWORD}'\n$d.platform; $d.parts[0].files[0].content; $d.parts[0].settings.U8CO_ACCOUNTS\n"
                f"try {{ Read-BackupFile '{back}' 'wrong-password' }} catch {{ 'no' }}"
            )
            self.assertEqual(run_ps(_LOAD + body), ["linux", base64.b64encode(b"{}").decode(), "802", "no"])

    def test_password_rules(self) -> None:
        body = "try { ConvertTo-BackupContent @() 'short' } catch { 'no' }"
        self.assertEqual(run_ps(_LOAD + body), ["no"])

    def test_restored_bridge_config(self) -> None:
        body = (
            "$script:BridgeRoot = 'E:\\New\\u8co'\n$KeepMachineSettings = $true\n"
            '$text = \'{"u8Server":"old","u8Home":"C:\\\\U8SOFT","writePolicyFile":"C:\\\\Old\\\\u8co\\\\p.json","allowedAccounts":["801"]}\'\n'
            "$local = [ordered]@{ settings = [ordered]@{ u8Server = 'new' } }\n"
            "$bytes = Edit-BridgeConfig ([System.Text.Encoding]::UTF8.GetBytes($text)) 'C:\\Old\\u8co' $local\n"
            "[System.Text.Encoding]::UTF8.GetString($bytes)"
        )
        found = json.loads(run_ps(_LOAD + _RESTORE + body)[0])
        self.assertEqual(found, {"writePolicyFile": "E:\\New\\u8co\\p.json", "allowedAccounts": ["801"], "u8Server": "new"})

    def test_differences_and_moved_settings(self) -> None:
        body = (
            "$script:RuntimeRoot = 'E:\\New\\api'\n$KeepMachineSettings = $true\n"
            '$doc = \'{"parts":[{"name":"api","root":"C:\\\\Old\\\\api","files":[],"settings":'
            '{"U8CO_API_PORT":"1","U8CO_AUDIT_DIR":"C:\\\\Old\\\\api\\\\logs\\\\audit",'
            '"U8CO_BRIDGE_ROUTES_FILE":"c:/old/x/../api//config/routes.json","U8CO_KEYS_FILE":"D:/keys/k.json"}}]}\' | ConvertFrom-Json\n'
            "$local = [ordered]@{ name = 'api'; settings = [ordered]@{ U8CO_API_PORT = '2' } }\n"
            "@(Get-Differences $doc @($local)) | ForEach-Object { $_.name + ' ' + $_.backup + ' ' + $_.present }\n"
            "$m = Get-MovedSettings $doc.parts[0] $local; $m.U8CO_AUDIT_DIR; $m.U8CO_API_PORT; $null -eq $m.U8CO_API_HOST; $m.U8CO_BRIDGE_ROUTES_FILE; $m.Contains('U8CO_KEYS_FILE')"
        )
        self.assertEqual(run_ps(_LOAD + _RESTORE + body), ["U8CO_API_PORT 1 2", "E:\\New\\api\\logs\\audit", "2", True, "E:\\New\\api\\config\\routes.json", False])

    def test_route_secrets_follow_the_routes_file(self) -> None:
        body = (
            "$script:RuntimeRoot = 'E:\\New\\api'\nfunction Get-RuntimePath($Name) { $script:RuntimeRoot + '\\' + $Name.Replace('/', '\\') }\n"
            "$name = Get-RouteSecretName 'D:\\keys\\far.hex'\n"
            "$name -ceq (Get-RouteSecretName 'd:\\KEYS\\far.hex')\n"
            '$text = \'{"routes":[{"accounts":["801"],"url":"u","secret_file":"C:\\\\Old\\\\api\\\\config\\\\a.hex"},\'\n'
            '$text += \'{"accounts":["802"],"url":"u","secret_file":"config/b.hex","timeout":90},{"accounts":["803"],"url":"u","secret_file":"D:/keys/far.hex"}]}\'\n'
            "$item = [pscustomobject]@{ root = 'C:\\Old\\api'; files = @([pscustomobject]@{ path = $name }) }\n"
            "$new = [System.Text.Encoding]::UTF8.GetString((Edit-RoutesFile ([System.Text.Encoding]::UTF8.GetBytes($text)) $item)) | ConvertFrom-Json\n"
            "$new.routes[2].secret_file -ceq (Get-RuntimePath $name)\n"
            "$new.routes[0].secret_file; $new.routes[1].secret_file; $new.routes[1].timeout; $new.routes[0].accounts.Count\n"
            "$script:RuntimeRoot = 'C:\\Old\\api'; $item.files = @()\n"
            "$kept = [System.Text.Encoding]::UTF8.GetString((Edit-RoutesFile ([System.Text.Encoding]::UTF8.GetBytes($text)) $item)); $kept -ceq $text"
        )
        moved = ["E:\\New\\api\\config\\a.hex", "E:\\New\\api\\config\\b.hex"]
        self.assertEqual(run_ps(_LOAD + _RESTORE + body), [True, True, *moved, 90, 1, True])

    def test_route_secrets_outside_are_collected(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            far, routes = Path(folder, "far.hex"), Path(folder, "routes.json")
            far.write_text("x", encoding="utf-8")
            routes.write_text(json.dumps({"routes": [{"secret_file": "config/own.hex"}, {"secret_file": "gone"}]}), encoding="utf-8")
            body = (
                "Initialize-ScriptResult 'x' 'x'\n$script:RuntimeRoot = 'C:\\r'\nfunction Get-RelativeName($Root, $Full) { if ($Full -like '*own*') { 'config/own.hex' } else { '' } }\n"
                f"function Resolve-RouteSecret($Root, $Value) {{ if ($Value -eq 'gone') {{ '{far}' }} else {{ $Value }} }}\n"
                f"$own = [ordered]@{{ 'config/own.hex' = 'x' }}\nAdd-RouteSecrets $own '{routes}'\n$own.Count; $own[(Get-RouteSecretName '{far}')]"
            )
            self.assertEqual(run_ps(_LOAD + body), [2, str(far)])

    def test_shared_secret_is_read_where_the_settings_point(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            Path(folder, "secret.hex").write_text("a" * 64, encoding="utf-8")
            body = (
                f". '{ROOT / 'api/windows/RestoreWidening.ps1'}'\n$script:BridgeRoot = '{folder}'\n$script:RuntimeRoot = '{folder}'\n"
                "function Get-RuntimePath($Name) { '/r/config/api.env' }\nfunction Write-Warn { $script:Warned++ }\n"
                "function Test-ApiInstalled { $true }\nfunction Test-EventsInstalled { $false }\n"
                "$script:Warned = 0\n$bytes = { param($t) , [System.Text.Encoding]::UTF8.GetBytes($t) }\n"
                "$plan = [pscustomobject]@{ Bridge = $false; Api = $true; Settings = [ordered]@{}; Writes = @(\n"
                "  [pscustomobject]@{ Path = '/r/config/bridge-secret.hex'; Bytes = $null },\n"
                "  [pscustomobject]@{ Path = '/r/config/api.env'; Bytes = (& $bytes 'U8CO_BRIDGE_SECRET_FILE=/r/keys/s.hex') },\n"
                "  [pscustomobject]@{ Path = '/r/keys/s.hex'; Bytes = (& $bytes ('a' * 64)) }) }\n"
                "Test-SecretMatch $plan; $script:Warned\n"
                "$plan.Writes[2].Bytes = & $bytes ('b' * 64); Test-SecretMatch $plan; $script:Warned\n"
                "$plan.Writes = @($plan.Writes[0], $plan.Writes[1]); Test-SecretMatch $plan; $script:Warned\n"
                "$plan.Writes[1].Bytes = & $bytes 'U8CO_BRIDGE_SECRET_FILE='\n"
                "$script:BridgeRoot = ''; try { Test-SecretMatch $plan } catch { $_.Exception.Message -like '*U8CO_BRIDGE_SECRET_FILE*' }\n"
                "$plan.Api = $false; Test-SecretMatch $plan; 'ok'"
            )
            self.assertEqual(run_ps(_LOAD + _RESTORE + body), [0, 1, 1, True, "ok"])

    def test_restore_plan_covers_both_parts_and_removes_extras(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            bridge, api = Path(folder, "u8co"), Path(folder, "api")
            body = (
                _PLAN_STUBS
                + f"$script:BridgeRoot = '{bridge}'\n$script:RuntimeRoot = '{api}'\n"
                + "$script:doc = New-Doc 'windows' @((New-Part 'bridge' @('config.json')), (New-Part 'api' @('config/api.env')))\n"
                + "$script:present = @((New-Part 'bridge' @('config.json', 'sql.json')), "
                + "(New-Part 'api' @('config/api.env', 'config/u8co-trust.json')))\n"
                + "$Inspect = $true\nRestore-Config 'x'\n$script:Result['widening']"
            )
            got = run_ps(_LOAD + _RESTORE + body)
            self.assertEqual(got, ["config.json", "-sql.json", "config/api.env", "-config/u8co-trust.json"])

    def test_restore_accepts_only_its_own_files_and_platform(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            body = (
                _PLAN_STUBS
                + f"$script:BridgeRoot = '{folder}'\n$script:RuntimeRoot = '{folder}'\n"
                + "foreach ($part in @((New-Part 'api' @('config/api.env', 'x.pth')), (New-Part 'bridge' @('config.json', 'other.txt')))) {\n"
                + "  try { [void](New-RestorePlan @($part) @()) } catch { $_.Exception.Message }\n}\n"
                + "try { Select-RestoreParts (New-Doc 'linux' @()) } catch { $_.Exception.Message }"
            )
            got = run_ps(_LOAD + _RESTORE + body)
            self.assertEqual(len(got), 3)
            for line, wanted in zip(got, ("x.pth", "other.txt", "u8co-api restore")):
                self.assertIn(wanted, line)

    def test_reading_the_firewall_changes_nothing(self) -> None:
        body = (
            "$script:FirewallGroup = 'U8Co'\n"
            "function Get-NetFirewallRule { [pscustomobject]@{ Group = $script:group } }\n"
            "function Get-NetFirewallAddressFilter { process { [pscustomobject]@{ RemoteAddress = @('192.0.2.10') } } }\n"
            "function Remove-NetFirewallRule { 'removed' }\n"
            "foreach ($g in '', 'U8Co', 'other') { $script:group = $g; @(Get-RuleSources 'u8co-api' | ForEach-Object { $_ }).Count }"
        )
        self.assertEqual(run_ps(f". '{ROOT / 'api/windows/ApiCommon.ps1'}'\n" + body), [1, 1, 0])


if __name__ == "__main__":
    unittest.main()
