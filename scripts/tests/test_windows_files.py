"""SafePath.ps1 的写文件函数和 RestoreWidening.ps1：icacls、服务和本机程序用替身，不需要 Windows。"""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

from ps_support import ROOT, find_pwsh, run_ps

_ACL = """
$log = New-Object System.Collections.Generic.List[string]
function New-PrivateDir($Path) { $log.Add('dir'); [void][System.IO.Directory]::CreateDirectory($Path) }
function Set-PrivateFile($Path) { $log.Add([System.IO.Path]::GetFileName($Path)) }
function Set-AdminOwner($Path) { }
"""
_VECTORS = json.loads((ROOT / "api/tests/connection_vectors.json").read_text(encoding="utf-8"))
_WIDENING = f". '{ROOT / 'api/windows/RestoreWidening.ps1'}'\n"


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class SafeFileTest(unittest.TestCase):
    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.dir = Path(folder.name)

    def _names(self) -> list[str]:
        return sorted(item.name for item in self.dir.iterdir())

    def test_private_text_is_restricted_before_it_is_written(self) -> None:
        target = self.dir / "a.u8co-connect"
        target.write_text("old", encoding="utf-8")
        found = run_ps(_ACL + f"Write-PrivateText '{target}' 'new'\n$log")
        self.assertEqual(found, ["dir", "new"])
        self.assertEqual(target.read_text(encoding="utf-8"), "new")
        self.assertEqual(self._names(), ["a.u8co-connect"])

    def test_grants_when_run_as_system(self) -> None:
        # 当前账户就是 SYSTEM 时不能因重复的键报错。
        source = (ROOT / "co/SafePath.ps1").read_text(encoding="utf-8-sig")
        body = source.split("function Get-PrivateGrants {", 1)[1].split("\n}", 1)[0]
        body = body.replace("[System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value", "'S-1-5-18'")
        self.assertEqual(run_ps(f"$g = & {{\n{body}\n}}\n$g.Count; $g['S-1-5-18']"), [2, "FullControl"])

    def test_a_failed_write_leaves_the_old_file(self) -> None:
        target = self.dir / "secret"
        target.write_text("old", encoding="utf-8")
        body = _ACL + f"""
function Set-PrivateFile($Path) {{ throw 'no acl' }}
try {{ Write-PrivateText '{target}' 'new' }} catch {{ 'failed' }}
function Set-PrivateFile($Path) {{ }}
function Move-IntoPlace {{ throw 'busy' }}
try {{ Write-PrivateText '{target}' 'new' }} catch {{ 'failed' }}
"""
        self.assertEqual(run_ps(body), ["failed", "failed"])
        self.assertEqual(target.read_text(encoding="utf-8"), "old")
        self.assertEqual(self._names(), ["secret"])

    def test_a_file_placed_in_the_stage_is_not_reused(self) -> None:
        target = self.dir / "secret"
        body = _ACL + f"""
function New-PrivateDir($Path) {{ [void][System.IO.Directory]::CreateDirectory($Path); 'theirs' | Set-Content -LiteralPath (Join-Path $Path 'new') }}
try {{ Write-PrivateText '{target}' 'mine' }} catch {{ 'refused' }}
"""
        self.assertEqual(run_ps(body), ["refused"])
        self.assertEqual(self._names(), [])

    def test_each_file_is_put_back_on_its_own(self) -> None:
        for name in ("a", "b"):
            (self.dir / name).write_text(name, encoding="utf-8")
        body = _ACL + f"""
function Assert-UnderRoot($Root, $Path) {{ return $Path }}
$states = @(Save-FileState '{self.dir}' @('a', 'b', 'c'))
'x' | Set-Content -LiteralPath '{self.dir / "a"}'
[System.IO.File]::Delete('{self.dir / "b"}')
[void][System.IO.Directory]::CreateDirectory('{self.dir / "b"}')
'y' | Set-Content -LiteralPath '{self.dir / "c"}'
try {{ Restore-FileState $states }} catch {{ $_.Exception.Message.Split('：')[0] }}
"""
        self.assertEqual(run_ps(body), ["这些文件没能写回"])
        self.assertEqual((self.dir / "a").read_text(encoding="utf-8"), "a")
        self.assertEqual(self._names(), ["a", "b"])


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class WideningTest(unittest.TestCase):
    def test_bridge_config(self) -> None:
        body = _WIDENING + """
$old = '{"allowedAccounts":["801","802"],"readOnlyAccounts":["802"],"allowedClients":["192.0.2.1"],"writePermission":"enforce"}' | ConvertFrom-Json
$new = '{"writePermission":"log","allowedAccounts":["801","802","803"],"allowedClients":["192.0.2.1","192.0.2.2"],"accountOps":{"enabled":true},"enableReplicatedWrites":true,"testAccounts":["803"],"permCheckOperations":true,"permEvaluateOperators":["op001"]}' | ConvertFrom-Json
Get-BridgeAccountWidening $old $new
Get-BridgeAccessWidening $old $new
'--'
Get-BridgeAccountWidening $new $old
Get-BridgeAccessWidening $new $old
"""
        self.assertEqual(
            run_ps(body),
            [
                "桥允许的账套增加 803",
                "桥上账套 802 由只读变为可写",
                "桥的防火墙放行地址增加：192.0.2.2",
                "桥的账套维护接口将启用",
                "桥的第二级写入将启用",
                "桥的测试账套增加 803",
                "桥的写入操作权限自检将启用",
                "桥写入前将不再按 U8 功能权限拒绝操作员",
                "桥上可查询其他操作员权限的操作员增加：op001",
                "--",
            ],
        )

    def test_account_maintenance(self) -> None:
        body = _WIDENING + """
function Show($Old, $New) {
    $from = ('{"allowedClients":["192.0.2.1","192.0.2.2"],"accountOps":' + $Old + '}') | ConvertFrom-Json
    $to = ('{"allowedClients":["192.0.2.1","192.0.2.2"],"accountOps":' + $New + '}') | ConvertFrom-Json
    @(Get-BridgeAccessWidening $from $to) -join '|'
}
Show '{"enabled":false,"secretFile":"a"}' '{"enabled":true,"secretFile":"a"}'
Show '{"enabled":true,"secretFile":"a"}' '{"secretFile":"a","targets":"801"}'
Show '{"enabled":true,"targets":"802","protect":["801","803"]}' '{"enabled":true,"targets":["801-802, 998"],"protect":["803"]}'
Show '{"enabled":true,"targets":["801-803"]}' '{"enabled":true,"targets":"801,802"}'
Show '{"enabled":true,"allowedClients":["192.0.2.1"]}' '{"enabled":true}'
Show '{"enabled":true}' '{"enabled":true,"allowedClients":["192.0.2.1"]}'
"""
        self.assertEqual(
            run_ps(body),
            ["桥的账套维护接口将启用", "", "桥的账套维护可以覆盖和删除的账套增加：801、998|桥的账套维护不再保护的账套：801", "",
             "桥的账套维护允许调用的地址增加：192.0.2.2", ""],
        )

    def test_api_settings_go_to_the_review_command(self) -> None:
        body = _WIDENING + """
$ServiceName = 'u8co-api'
$script:RuntimeRoot = '/r'
function Get-RuntimePath($Name) { return ('/r/' + $Name) }
function ConvertTo-SettingMap($Settings) { return $Settings }
function Get-ApiSettings { return [ordered]@{ U8CO_ACCOUNTS = '801' } }
function Get-RuleSources { return , @('192.0.2.1') }
function Invoke-ApiHost($App, $Arguments, $InputText) {
    $script:Sent = $InputText | ConvertFrom-Json
    return [pscustomobject]@{ Code = 0; Out = '{"ok":true,"widening":["x"]}'; Err = '' }
}
$bytes = [System.Text.Encoding]::UTF8.GetBytes("# c`r`nU8CO_ACCOUNTS=`"801,802`"`r`n")
$plan = [pscustomobject]@{ Api = $true; Bridge = $false; Settings = [ordered]@{ U8CO_API_PORT = '1' }; Clients = @('192.0.2.1', '192.0.2.2')
    Writes = @([pscustomobject]@{ Path = '/r/config\\api.env'; Bytes = $bytes }) }
function Get-RuntimePath($Name) { return ('/r/' + $Name) }
Get-Widening $plan
$script:Sent.current.env.U8CO_ACCOUNTS
$script:Sent.new.env.U8CO_ACCOUNTS
$script:Sent.new.env.U8CO_API_PORT
"""
        self.assertEqual(
            run_ps(body), ["x", "API 服务的防火墙放行地址增加：192.0.2.2", "801", "801,802", "1"]
        )

    @unittest.skipUnless(_VECTORS.get("widening"), "向量文件里没有放宽清单")
    def test_review_gets_both_environments_unchanged(self) -> None:
        # 放宽的判断全在 restore-review；脚本要把两份设置原样给它，只在一边有的也要在。
        for case in _VECTORS["widening"]:
            current, new = case["current"], case["new"]
            text = "\n".join(f"{name}={value}" for name, value in new.items())
            body = _WIDENING + f"""
function Get-RuntimePath($Name) {{ return ('/r/' + $Name.Replace('\\', '/')) }}
function ConvertTo-SettingMap($Settings) {{ return $Settings }}
function Get-ApiSettings {{ return ('{json.dumps(current)}' | ConvertFrom-Json -AsHashtable) }}
function Get-RuleSources {{ return , @() }}
function Invoke-ApiHost($App, $Arguments, $InputText) {{
    $script:Sent = $InputText
    return [pscustomobject]@{{ Code = 0; Out = '{{"ok":true,"widening":[]}}'; Err = '' }}
}}
$plan = [pscustomobject]@{{ Settings = [ordered]@{{}}; Clients = @()
    Writes = @([pscustomobject]@{{ Path = '/r/config/api.env'; Bytes = [System.Text.Encoding]::UTF8.GetBytes('{text}') }}) }}
Get-ApiWidening $plan
$script:Sent
"""
            sent = json.loads(run_ps(body)[-1])
            self.assertEqual((sent["current"]["env"], sent["new"]["env"]), (current, new))

    def test_planned_text_accepts_other_spellings_of_a_path(self) -> None:
        body = _WIDENING + """
$writes = @([pscustomobject]@{ Path = '/r/config/p.json'; Bytes = [System.Text.Encoding]::UTF8.GetBytes('new') }, [pscustomobject]@{ Path = '/r/gone'; Bytes = $null })
Get-PlannedText $writes '/r/keys/../config//p.json'
$null -eq (Get-PlannedText $writes '/r/x/../gone')
"""
        self.assertEqual(run_ps(body), ["new", True])


if __name__ == "__main__":
    unittest.main()
