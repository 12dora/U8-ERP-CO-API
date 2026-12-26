"""桥测试实例脚本（co/bridge/test-instance.ps1）：判定函数，和把系统操作换成记录之后的 up、down 流程。都不需要 Windows。"""

from __future__ import annotations

import json
import unittest

from ps_support import ROOT, find_pwsh, run_ps

SCRIPT = ROOT / "co/bridge/test-instance.ps1"
OWN_ROOT = r"C:\ProgramData\U8Co\u8co-dev"
USE_ROOT = r"C:\ProgramData\U8Co\u8co"

# 在用实例：801、802 可用，802 只读。
IN_USE = {"allowedAccounts": ["801", "802"], "readOnlyAccounts": ["802"], "u8Server": "198.51.100.10"}


def install(service="u8co", root=USE_ROOT, port=18089):
    return {"service": service, "root": root, "port": port, "status": "running"}


def load(body: str) -> list:
    return run_ps(f". '{SCRIPT}'\n{body}")


def flow(body: str, installs: list, params: str = "", config: dict | None = IN_USE) -> list:
    """系统操作换成记录到 $script:Calls 的桩；返回 [错误码, 调用记录, body 的输出...]。"""
    probe = json.dumps({"installations": installs, "u8_server": "APPHOST", "u8_home": None})
    other = "throw '拒绝访问'" if config is None else f"'{json.dumps(config)}' | ConvertFrom-Json"
    stubs = f"""
. '{SCRIPT}' {params}
Initialize-ScriptResult 'test-up' 'u8co-dev'
$script:RuntimeRoot = '{OWN_ROOT}'
$script:U8HomeRoot = 'C:\\U8SOFT'
$script:Calls = New-Object System.Collections.Generic.List[string]
function Assert-BridgeService($n) {{ $true }}
function Invoke-Build {{ $script:Calls.Add('build') }}
function Assert-UnderStaging($p) {{ $p }}
function Invoke-SelfTest($e) {{ $script:Calls.Add('selftest') }}
function Invoke-HostProbe($e) {{ '{probe}' | ConvertFrom-Json }}
function Read-BridgeConfig($r) {{ {other} }}
function Read-OwnConfig {{ }}
function Set-U8Home($d) {{ }}
function Assert-DriveSafe($p) {{ }}
function Get-ProbeExe {{ 'x' }}
function Write-TestConfig($r, $p, $o, $s) {{ $script:Calls.Add('config ' + $s.Server + ' ro=' + ($p.ReadOnly -join ',')) }}
function Write-Connection($r, $p) {{ $script:Calls.Add('connection'); 'f' }}
function Invoke-JsonScript($n, $a) {{ $script:Calls.Add($n + ' ' + ($a -join ' ')); [pscustomobject]@{{ signature = 'ok' }} }}
function Remove-TestRoot {{ $script:Calls.Add('purge') }}
"""
    run = f"try {{ {body} *>$null; '' }} catch {{ if ($script:FailureCode) {{ $script:FailureCode }} else {{ $_.Exception.Message }} }}"
    return run_ps(f"{stubs}\n{run}\n$script:Calls -join ';'")


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class JudgeTest(unittest.TestCase):
    def plan(self, accounts: str, confirmed: str, others: str) -> list:
        body = f"$p = Get-AccountPlan @({accounts}) @({confirmed}) @({others}); $p.Refused -join ','; $p.ReadOnly -join ','"
        return load(body)

    def test_accounts(self) -> None:
        one = "[pscustomobject]@{ Readable = $true; Allowed = @('801','802'); ReadOnly = @('802') }"
        self.assertEqual(self.plan("'801','802','998'", "", one), ["801", "802"])
        self.assertEqual(self.plan("'801','802','998'", "'801'", one), ["", "802"])
        self.assertEqual(self.plan("'801','802'", "'801','802'", one), ["", ""])
        self.assertEqual(self.plan("'801'", "", ""), ["", ""])
        # 任一安装可写即按可写处理。
        two = one + ", [pscustomobject]@{ Readable = $true; Allowed = @('802'); ReadOnly = @() }"
        self.assertEqual(self.plan("'802'", "", two), ["802", ""])
        broken = one + ", [pscustomobject]@{ Readable = $false; Allowed = @(); ReadOnly = @() }"
        self.assertEqual(self.plan("'998','802'", "'802'", broken), ["998", ""])

    def test_conflicts(self) -> None:
        cases = [
            (install(), False),
            (install("u8co-dev", OWN_ROOT, 18199), False),
            (install("U8CO-DEV", OWN_ROOT.upper() + "\\", 0), False),
            (install("u8co-dev", USE_ROOT, 18089), True),
            (install("x", OWN_ROOT, 18089), True),
            (install("x", OWN_ROOT + r"\sub", 18089), True),
            (install("x", r"C:\ProgramData\U8Co", 18089), True),
            (install("x", USE_ROOT, 18199), True),
        ]
        for item, conflict in cases:
            with self.subTest(item=item):
                got = load(f"$i = '{json.dumps(item)}' | ConvertFrom-Json; (Find-InstallConflict @($i) 'u8co-dev' '{OWN_ROOT}' 18199).Length -gt 0")
                self.assertEqual(got, [conflict])

    def test_config(self) -> None:
        body = """
$r = [pscustomobject]@{ Accounts = @('998','801'); Clients = @('127.0.0.1'); SecondLevel = $false; Ledger = '' }
$p = [pscustomobject]@{ ReadOnly = @('801') }
$old = '{"testAccounts":["801"],"enableReplicatedWrites":true,"mobilePush":true,"staWorkers":2,"uapReports":{"scarcePacks":["HK"]}}'
$v = New-TestConfigValues $r $p '198.51.100.10' 'C:\\U8SOFT'
ConvertTo-Json -InputObject (Set-TestConfig ($old | ConvertFrom-Json) $v) -Depth 20 -Compress
$r.SecondLevel = $true
(New-TestConfigValues $r $p 's' 'h').testAccounts -join ','
(Set-TestConfig (New-Object psobject) $v).mobilePush
"""
        text, tests, push = load(body)
        config = json.loads(text)
        self.assertEqual(config["listenPrefix"], "http://+:18199/u8co/")
        self.assertEqual((config["allowedAccounts"], config["readOnlyAccounts"]), (["998", "801"], ["801"]))
        self.assertEqual((config["testAccounts"], config["enableReplicatedWrites"]), ([], False))
        self.assertEqual(config["allowedClients"], ["127.0.0.1"])
        self.assertEqual((config["staWorkers"], config["mobilePush"], config["uapReports"]["scarcePacks"]), (2, True, ["HK"]))
        self.assertEqual((tests, push), ("998", False))
        # 台账库在同一台 SQL Server 上：没有指定库名时关闭，不与在用实例共用。
        self.assertEqual(config["idemLedger"], "")

    def test_connection(self) -> None:
        (text,) = load("Get-TestConnection ('a' * 64) @('998') @()")
        self.assertEqual(
            json.loads(text),
            {
                "format": "u8co-connect",
                "version": 1,
                "bridge_url": "http://127.0.0.1:18199/u8co",
                "secret": "a" * 64,
                "accounts": ["998"],
                "read_only_accounts": [],
                "bridge_version": "",
                "created_at": "",
            },
        )

    def test_request(self) -> None:
        body = "$r = Get-UpRequest; $r.Accounts -join ','; $r.Confirmed.Count; $r.Clients -join ','"
        got = run_ps(f". '{SCRIPT}' up -Accounts '998,801 998' -Clients '192.0.2.20,127.0.0.1'\n{body}")
        self.assertEqual(got, ["998,801", 0, "127.0.0.1,192.0.2.20"])
        for params in ("up", "up -Accounts 98", "up -Accounts 998 -Clients host-a"):
            with self.subTest(params):
                got = run_ps(f". '{SCRIPT}' {params}\ntry {{ Get-UpRequest }} catch {{ $script:FailureCode }}")
                self.assertEqual(got, ["invalid"])


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class FlowTest(unittest.TestCase):
    def test_up(self) -> None:
        code, calls = flow("Start-TestInstance", [install()], "up -Accounts '802,998'")
        self.assertEqual(code, "")
        self.assertEqual(
            calls,
            f"build;selftest;config 198.51.100.10 ro=802;install.ps1 -Root {OWN_ROOT} -ServiceName u8co-dev;connection",
        )

    def test_up_refused_before_any_change(self) -> None:
        for installs, params, config, code in (
            ([install()], "up -Accounts 801", IN_USE, "shared_account"),
            ([install()], "up -Accounts 998", None, "shared_account"),
            ([install("x", r"D:\x", 18199)], "up -Accounts 998", IN_USE, "conflict"),
        ):
            with self.subTest(code=code, config=config):
                self.assertEqual(flow("Start-TestInstance", installs, params, config), [code, "build;selftest"])

    def test_down(self) -> None:
        code, calls = flow("Stop-TestInstance", [install()], "down -Purge")
        self.assertEqual(code, "")
        # 卸载脚本缺省端口是在用实例的端口，这里必须给测试实例的。
        self.assertEqual(calls, f"uninstall.ps1 -Root {OWN_ROOT} -ServiceName u8co-dev -Port 18199 -U8Home C:\\U8SOFT;purge")

    def test_down_refused(self) -> None:
        self.assertEqual(flow("Stop-TestInstance", [install("x", USE_ROOT, 18199)], "down -Purge"), ["conflict", ""])
        changed = "function Read-OwnConfig { [pscustomobject]@{ listenPrefix = 'http://+:18089/u8co/' } }; Stop-TestInstance"
        self.assertEqual(flow(changed, [install()], "down"), ["conflict", ""])


if __name__ == "__main__":
    unittest.main()
