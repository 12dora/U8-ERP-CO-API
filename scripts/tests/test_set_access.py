"""set-access.ps1 的参数：交给桥 --set-access 的改动和本机没有桥时的拒绝。服务、文件和桥的程序都用替身。"""

from __future__ import annotations

import subprocess
import unittest

from ps_support import ROOT, find_pwsh, run_ps

SCRIPT = ROOT / "api/windows/set-access.ps1"

# 只装入脚本里的函数，参数用脚本作用域的变量给出。
SETUP = f"""
$t = $null; $e = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile('{SCRIPT}', [ref]$t, [ref]$e)
foreach ($f in $ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }}, $false)) {{
    . ([scriptblock]::Create($f.Extent.Text))
}}
$script:Bound = @()
$Accounts = @(); $ReadOnlyAccounts = @(); $BridgeClients = @(); $MakeWritable = @(); $ApiClients = @()
$WritePermission = ''; $ListenScope = ''
$script:BridgeRoot = 'R'
function Assert-UnderRoot($Root, $Path) {{ return $Path }}
function Set-AdminOwner($Path) {{ }}
function Invoke-Captured($Exe, [string[]]$Arguments, [string]$InputText) {{
    $script:Sent = ($Arguments -join ' ') + ' ' + $InputText
    return [pscustomobject]@{{ Out = $script:Answer; Err = '' }}
}}
Initialize-ScriptResult 'set-access' 'u8co-api'
"""


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class SetAccessTest(unittest.TestCase):
    def test_write_permission_reaches_the_bridge(self) -> None:
        body = SETUP + """
$script:Answer = '{"ok":true,"warnings":[]}'
$WritePermission = 'Enforce'
Set-BridgeAccess (Get-BridgeChanges)
$script:Sent
$WritePermission = ''
(Get-BridgeChanges).Count
"""
        sent, untouched = run_ps(body)
        self.assertEqual(sent, '--set-access --root R --json {"write_permission":"enforce"}')
        self.assertEqual(untouched, 0)

    def test_refusal_of_the_bridge_is_passed_on(self) -> None:
        body = SETUP + """
$script:Answer = '{"ok":false,"message":"write_permission"}'
$WritePermission = 'log'
try { Set-BridgeAccess (Get-BridgeChanges) } catch { $script:FailureCode; $_.Exception.Message }
"""
        self.assertEqual(run_ps(body), ["invalid", "桥的配置：write_permission"])

    def test_write_permission_needs_a_bridge(self) -> None:
        body = SETUP + """
$WritePermission = 'log'
try { Assert-AccessParams ([pscustomobject]@{ Bridge = $false; Api = $true }) @() } catch { $_.Exception.Message }
Assert-AccessParams ([pscustomobject]@{ Bridge = $true; Api = $false }) @()
'ok'
"""
        self.assertEqual(run_ps(body), ["本机没有安装桥", "ok"])

    def test_unknown_value_is_refused_by_the_parameter(self) -> None:
        done = subprocess.run(
            [find_pwsh(), "-NoProfile", "-NonInteractive", "-File", str(SCRIPT), "-WritePermission", "on"],
            capture_output=True, text=True, encoding="utf-8", timeout=120, check=False,
        )
        self.assertNotEqual(done.returncode, 0)
        self.assertIn("WritePermission", done.stderr + done.stdout)


if __name__ == "__main__":
    unittest.main()
