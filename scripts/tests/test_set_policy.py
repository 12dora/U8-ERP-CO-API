"""set-policy.ps1 的合并确认、应用顺序和放回：桥和 API 的命令、服务启停都用替身，不需要 Windows。"""

from __future__ import annotations

import hashlib
import tempfile
import unittest
from pathlib import Path

from ps_support import ROOT, find_pwsh, run_ps

SCRIPT = ROOT / "api/windows/set-policy.ps1"

# 只装入脚本里的函数，再换掉对外的调用。
SETUP = f"""
$t = $null; $e = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile('{SCRIPT}', [ref]$t, [ref]$e)
foreach ($f in $ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }}, $false)) {{
    . ([scriptblock]::Create($f.Extent.Text))
}}
$log = New-Object System.Collections.Generic.List[string]
$Expect = ''; $Confirm = @(); $Unfreeze = $false; $BridgeServiceName = 'u8co'; $ServiceName = 'u8co-api'
function Invoke-Policy($Side, [string[]]$Arguments, [string]$InputText = '') {{
    $log.Add($Side.Name + ':' + ($Arguments -join ' '))
    if ($Arguments[0] -eq 'set' -and $Side.Name -eq $script:FailOn) {{ throw 'boom' }}
    return [pscustomobject]@{{ ok = $true; changed = $true; differences = @($script:Found[$Side.Name]) }}
}}
function New-ServicePair($Bridge, $Api, $BridgeName, $ApiName) {{ return ('pair ' + $Bridge + ' ' + $Api) }}
function Stop-ServicePair($Pair) {{ $log.Add('stop ' + $Pair) }}
function Start-ServicePair($Pair) {{ $log.Add('start ' + $Pair) }}
function Undo-PairChange($Pair, [scriptblock]$Restore) {{ & $Restore; $log.Add('undo ' + $Pair) }}
function Save-SideState($Side, $Document) {{
    $log.Add('save ' + $Side.Name)
    return [pscustomobject]@{{ Label = $Side.Name; Files = @([pscustomobject]@{{ Bytes = $null }}); Settings = [pscustomobject]@{{ Written = '' }}; Published = $false }}
}}
function Restore-SideState($State) {{ $log.Add('restore ' + $State.Label) }}
function Write-ApiSettings($Changes) {{ $log.Add('env ' + @($Changes.Keys)[0]) }}
function Set-AdminOwner($Path) {{ }}
function New-Side($Name, $Activate) {{
    return [pscustomobject]@{{ Name = $Name; Label = $Name; Activate = $Activate; File = 'none-' + $Name; Settings = 'none'; Changed = $true; Revision = 'none' }}
}}
function New-Item0($Id, $Widens) {{ return [pscustomobject]@{{ id = $Id; widens = $Widens; text = $Id }} }}
$script:FailOn = ''
$script:Found = @{{ bridge = @(); api = @() }}
Initialize-ScriptResult 'set-policy' 'u8co-api'
"""


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class SetPolicyTest(unittest.TestCase):
    def test_widening_needs_every_id(self) -> None:
        body = SETUP + """
$script:Found = @{ bridge = @((New-Item0 'freeze.801' $true), (New-Item0 '801.add.gl.create' $false)); api = @((New-Item0 '801.add.gl.create' $true)) }
$sides = @((New-Side 'bridge' $false), (New-Side 'api' $false))
try { Test-NewDocument $sides '{}' 6>$null } catch { $script:FailureCode; @($script:Result['differences']).Count }
$Unfreeze = $true
try { Test-NewDocument $sides '{}' 6>$null } catch { $_.Exception.Message.Split('：')[-1] }
$Confirm = @('801.add.gl.create')
(Test-NewDocument $sides '{}') -join ' '
"""
        self.assertEqual(run_ps(body), ["confirm_widening", 2, "801.add.gl.create", "freeze.801 801.add.gl.create"])

    def test_first_activation_is_compared_with_a_leftover_file(self) -> None:
        body = SETUP + """
[void](Test-NewDocument @((New-Side 'bridge' $true), (New-Side 'api' $true)) '{}')
[void](Test-NewDocument @((New-Side 'api' $false)) '{}')
$log
"""
        self.assertEqual(run_ps(body), ["bridge:check", "api:check --file none-api", "api:check"])

    def test_only_first_activation_restarts(self) -> None:
        body = SETUP + """
Set-AllSides @((New-Side 'bridge' $false), (New-Side 'api' $true)) '{}' @('a', 'b')
$log -join '|'; $script:Result['activated'] -join ','
$log.Clear()
Set-AllSides @((New-Side 'bridge' $false), (New-Side 'api' $false)) '{}' @()
$log -join '|'
"""
        first, activated, second = run_ps(body)
        self.assertEqual(
            first,
            "stop pair False True|save bridge|bridge:set --expect none --confirm a,b|save api|"
            "api:set --expect none --file none-api --confirm a,b|env U8CO_WRITE_POLICY_FILE|start pair False True",
        )
        self.assertEqual(activated, "api")
        self.assertEqual(second, "save bridge|bridge:set --expect none|save api|api:set --expect none")

    def test_one_action_only(self) -> None:
        body = SETUP + """
$Policy = ''; $Undo = $false; $Reason = ''; $Freeze = @(); $Unfreeze = $false
foreach ($case in @(@(), @('801,802'), @('none'))) {
    $Freeze = $case
    try { Assert-PolicyParams; 'ok' } catch { 'no' }
}
$Freeze = @('all'); $Unfreeze = $true
try { Assert-PolicyParams; 'ok' } catch { 'no' }
$Freeze = @('801,802'); $Unfreeze = $false
Get-NewDocument (New-Side 'bridge' $false) | Out-Null
$log[-1]
"""
        self.assertEqual(run_ps(body), ["no", "ok", "no", "no", "bridge:draft --freeze 801,802"])

    def test_failure_puts_everything_back(self) -> None:
        body = SETUP + """
$script:FailOn = 'api'
try { Set-AllSides @((New-Side 'bridge' $false), (New-Side 'api' $false)) '{}' @() } catch { $_.Exception.Message }
($log | Select-Object -Last 2) -join '|'
$log.Clear()
try { Set-AllSides @((New-Side 'bridge' $true), (New-Side 'api' $true)) '{}' @() } catch { $_.Exception.Message }
($log | Select-Object -Last 3) -join '|'
"""
        # API 一侧的命令报错，没有写入，只放回桥。
        found = run_ps(body)
        self.assertEqual((found[0], found[2]), ("boom", "boom"))
        self.assertTrue(found[1].endswith("|restore bridge"))
        self.assertTrue(found[3].endswith("|restore bridge|undo pair True True"))


# 真实文件：桥一侧的策略、上一版和设置都在临时目录里；命令的替身写文件。
FILES = """
function Assert-UnderRoot($Root, $Path) {{ return $Path }}
function Invoke-Policy($Side, [string[]]$Arguments, [string]$InputText = '') {{
    if ($Arguments[0] -ne 'set') {{ return }}
    if ($Side.Name -eq $script:FailOn) {{ if ($script:Other) {{ & $script:Other }}; throw 'boom' }}
    if ([System.IO.File]::Exists($Side.File)) {{ [System.IO.File]::Copy($Side.File, $Side.File + '.prev', $true) }}
    [System.IO.File]::WriteAllText($Side.File, $InputText)
}}
function New-RealSide($Name) {{
    $side = New-Side $Name $false
    $side.File = '{folder}/' + $Name + '.json'
    $side.Settings = '{folder}/' + $Name + '.env'
    $side.Revision = Get-Revision $side.File
    return $side
}}
$script:Other = $null
$sides = @((New-RealSide 'bridge'), (New-RealSide 'api'))
"""


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class RollbackTest(unittest.TestCase):
    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.dir = Path(folder.name)
        for name in ("bridge", "api"):
            (self.dir / f"{name}.json").write_text("old", encoding="utf-8")
            (self.dir / f"{name}.json.prev").write_text("older", encoding="utf-8")
            (self.dir / f"{name}.env").write_text("set", encoding="utf-8")

    def _run(self, body: str) -> list:
        stubs = SETUP.split("function Save-SideState")[0] + "function Set-AdminOwner($Path) { }\nfunction New-Side" + (
            SETUP.split("function New-Side", 1)[1]
        )
        return run_ps(stubs + FILES.format(folder=self.dir) + body)

    def _texts(self, name: str) -> list[str]:
        return [(self.dir / f"{name}.json{end}").read_text(encoding="utf-8") for end in ("", ".prev")]

    def test_a_failed_change_puts_back_what_it_wrote(self) -> None:
        found = self._run("$script:FailOn = 'api'\ntry { Set-AllSides $sides 'new' @() } catch { $_.Exception.Message }\n$script:Unrecovered.Count")
        self.assertEqual(found, ["boom", 0])
        self.assertEqual((self._texts("bridge"), self._texts("api")), (["old", "older"], ["old", "older"]))

    def test_changes_made_by_others_are_kept(self) -> None:
        body = f"""
$script:FailOn = 'api'
$script:Other = {{
    foreach ($n in 'bridge', 'api') {{ [System.IO.File]::WriteAllText('{self.dir}/' + $n + '.json', 'frozen') }}
}}
try {{ Set-AllSides $sides 'new' @() }} catch {{ $_.Exception.Message }}
$script:Unrecovered.Count
"""
        self.assertEqual(self._run(body), ["boom", 1])
        self.assertEqual((self._texts("bridge"), self._texts("api")), (["frozen", "old"], ["frozen", "older"]))

    def test_the_same_content_written_by_others_is_kept(self) -> None:
        body = f"""
$script:FailOn = 'bridge'
$script:Other = {{ [System.IO.File]::WriteAllText('{self.dir}/bridge.json', 'new') }}
try {{ Set-AllSides $sides 'new' @() }} catch {{ $_.Exception.Message }}
$script:Unrecovered.Count
"""
        self.assertEqual(self._run(body), ["boom", 0])
        self.assertEqual((self._texts("bridge"), self._texts("api")), (["new", "older"], ["old", "older"]))

    def test_a_policy_changed_after_reading_is_not_overwritten(self) -> None:
        body = f"""
[System.IO.File]::WriteAllText('{self.dir}/bridge.json', 'frozen')
try {{ Set-AllSides $sides 'new' @() }} catch {{ $script:FailureCode; $script:Unrecovered.Count }}
"""
        self.assertEqual(self._run(body), ["conflict", 0])
        self.assertEqual((self._texts("bridge"), self._texts("api")), (["frozen", "older"], ["old", "older"]))

    def test_an_unchanged_side_is_checked_too(self) -> None:
        body = f"""
$sides[1].Changed = $false
[System.IO.File]::WriteAllText('{self.dir}/api.json', 'frozen')
try {{ Set-AllSides $sides 'new' @() }} catch {{ $script:FailureCode }}
"""
        self.assertEqual(self._run(body), ["conflict"])
        self.assertEqual(self._texts("bridge"), ["old", "older"])

    def test_the_reviewed_revision_is_compared_first(self) -> None:
        old = hashlib.sha256(b"old").hexdigest()
        body = """
$Policy = '-'; $Undo = $false; $Reason = ''; $Freeze = @(); $script:BridgeRoot = 'x'
function Assert-ServiceName { }
function Test-ApiInstalled { $false }
function New-ServicePair { [pscustomobject]@{ Bridge = $true; Api = $false } }
function Get-PolicySide { $sides[0] }
function Get-NewDocument { throw 'passed' }
foreach ($Expect in 'OLD', ('0' * 64), 'none') { try { Update-Policy } catch { $_.Exception.Message } }
function New-ServicePair { [pscustomobject]@{ Bridge = $true; Api = $true } }
function Get-PolicySide($Name) { $sides[[int]($Name -eq 'api')] }
foreach ($Expect in 'OLD,OLD', ('OLD,' + ('0' * 64)), 'OLD,OLD,OLD') { try { Update-Policy } catch { $_.Exception.Message } }
"""
        found = self._run(body.replace("OLD", old))
        self.assertEqual(found[0], "passed")
        self.assertEqual([("已被其他会话修改" in line) for line in found[1:3]], [True, True])
        self.assertEqual(found[3], "passed")
        self.assertIn("已被其他会话修改", found[4])
        self.assertIn("数量多于", found[5])

    def test_first_activation_is_put_back_when_the_owner_cannot_be_set(self) -> None:
        (self.dir / "api.json").unlink()
        (self.dir / "api.json.prev").unlink()
        body = f"""
$side = New-RealSide 'api'
$side.Activate = $true
function New-ServicePair {{ 'pair' }}
function Write-ApiSettings {{ [System.IO.File]::WriteAllText('{self.dir}/api.env', 'new settings') }}
function Set-AdminOwner($Path) {{ if (-not $script:Refused) {{ $script:Refused = $true; throw 'owner' }} }}
try {{ Set-AllSides @($side) 'new' @() }} catch {{ $_.Exception.Message }}
$script:Unrecovered.Count
"""
        self.assertEqual(self._run(body), ["owner", 0])
        self.assertEqual((self.dir / "api.env").read_text(encoding="utf-8"), "set")
        self.assertFalse((self.dir / "api.json").exists())


if __name__ == "__main__":
    unittest.main()
