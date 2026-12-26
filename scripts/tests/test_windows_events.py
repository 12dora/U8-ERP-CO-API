"""事件推送服务的 Windows 脚本：设置文件、config.json 的改写、安装和失败放回、换密钥、备份和还原。都不需要 Windows。"""

from __future__ import annotations

import base64
import json
import shutil
import tempfile
import unittest
from pathlib import Path

from ps_support import ROOT, find_pwsh, run_ps

WINDOWS = ROOT / "api/windows"
SECRET = "whsec_" + base64.b64encode(b"k" * 32).decode()
URL = "https://receiver.example.com/u8co-events"


def functions(name: str) -> str:
    """脚本不能 dot-source（会直接执行），只取它的函数定义。"""
    return (
        f"$ast = [System.Management.Automation.Language.Parser]::ParseFile('{WINDOWS / name}', [ref]$null, [ref]$null)\n"
        "foreach ($f in $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) "
        "{ . ([scriptblock]::Create($f.Extent.Text)) }\n"
    )


def load(*scripts: str) -> str:
    """公共文件加上只在 Windows 上有的函数的替身。$script:Calls 记下服务的动作。"""
    parts = [f". '{WINDOWS / name}'\n" for name in ("EventsCommon.ps1", "EventsSettings.ps1")]
    parts += [f". '{WINDOWS / name}'\n" if name[0].isupper() else functions(name) for name in scripts]
    return "".join(parts) + r"""
$script:Calls = New-Object System.Collections.Generic.List[string]
$script:FailAt = ''
$script:Service = 'Stopped'
$script:Exists = $true
function Add-Call([string]$Text) { $script:Calls.Add($Text); if ($Text -eq $script:FailAt) { $script:FailAt = ''; throw ('坏在 ' + $Text) } }
function Write-Host { }
function Assert-UnderRoot([string]$Root, [string]$Path) { return $Path.Replace('\', '/') }
function Get-RelativeName([string]$Root, [string]$Full) {
    if (-not $Full.StartsWith($Root + '/')) { return '' }
    return $Full.Substring($Root.Length + 1)
}
function Get-RuntimePath([string]$Name) { return (Join-Path $script:RuntimeRoot $Name).Replace('\', '/') }
function Set-AdminOwner { }
function Reset-FileAccess { }
function Set-SecretAccess([string]$Path, [string]$Reader) { $script:Closed += [System.IO.Path]::GetFileName($Path) + ' ' + $Reader + ' ' + [System.IO.File]::ReadAllText($Path).Substring(0, 1) + ';' }
function Set-DirAccess([string]$Dir) { [void][System.IO.Directory]::CreateDirectory($Dir) }
function Lock-RootDir { [void][System.IO.Directory]::CreateDirectory($script:RuntimeRoot) }
function Assert-ServiceTree { }
function Assert-WindowsVersion { }
function Get-CimInstance { }
function Assert-PortFree([string]$Port) { Add-Call ('port ' + $Port) }
function Assert-ServiceExe([string]$Name) { return $script:Exists }
function Get-Service { return [pscustomobject]@{ Status = $script:Service } }
function Stop-ServiceIfRunning([string]$Name) {
    $was = $script:Service -eq 'Running'
    if ($was) { Add-Call ('stop ' + $Name) }
    $script:Service = 'Stopped'
    return $was
}
function Start-ServiceAndWait([string]$Name) { Add-Call ('start ' + $Name); $script:Service = 'Running' }
function Wait-HostHealth([string]$Name) { Add-Call 'health' }
function Remove-ServiceEntry([string]$Name) { Add-Call 'delete'; $script:Exists = $false }
function Register-HostService { Add-Call 'register'; $script:Exists = $true }
function Invoke-EventsHost([string[]]$Arguments) { Add-Call $Arguments[0]; return [pscustomobject]@{ Code = 0; Out = ''; Err = '' } }
function Get-Tree([string]$Dir) {
    foreach ($f in ([System.IO.Directory]::GetFiles($Dir, '*', 'AllDirectories') | Sort-Object)) { $f.Substring($Dir.Length + 1) + '=' + [System.IO.File]::ReadAllText($f) }
}
Initialize-ScriptResult 'test' 'u8co-events'
$ServiceName = 'u8co-events'; $EventsServiceName = 'u8co-events'; $script:BridgeRoot = ''; $script:Bound = @()
"""


def at(root: Path) -> str:
    return f"$script:RuntimeRoot = '{root}'; $script:EventsRoot = '{root}'\n"


def settings(folder: str, **values: object) -> Path:
    path = Path(folder, "given.json")
    path.write_text(json.dumps(values, ensure_ascii=False), encoding="utf-8")
    return path


def account(acc: str = "801", **more: object) -> dict:
    return {"acc": acc, "operator": "op001", "password": "口令 1", **more}


def write_install(root: Path, **changes: object) -> dict:
    """一套装好的事件推送服务；配置里带脚本不管的键。"""
    for name in ("config", "data", "logs", "app/runtime"):
        (root / name).mkdir(parents=True, exist_ok=True)
    config = {
        "state_path": f"{root}/data/state.sqlite3",
        "bridge": {"base_url": "http://192.0.2.10:18089/u8co", "secret_file": f"{root}/config/bridge-secret.hex", "timeout_seconds": 90},
        "accounts": [{"acc": "801", "operator_file": f"{root}/config/operator-801.json", "types": ["sale_order"]}],
        "publisher": {"kind": "http", "idle_seconds": 1.5},
        "push": {"url": URL, "secret_file": f"{root}/config/push.secret"},
        "page_limit": 200,
        **changes,
    }
    texts = {
        "config/config.json": json.dumps(config),
        "config/bridge-secret.hex": "a" * 64,
        "config/push.secret": SECRET,
        "config/operator-801.json": json.dumps({"acc": "801", "operator": "op001", "password": "p", "year": "2026"}),
        "data/state.sqlite3": "state",
        "app/version.json": '{"version": "0.4.0"}',
        "app/u8co-events-service.exe": "old",
        "app/runtime/python.exe": "",
    }
    for name, text in texts.items():
        (root / name).write_text(text, encoding="utf-8")
    return config


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class SettingsTest(unittest.TestCase):
    def test_push_url_and_secret_rules(self) -> None:
        good = [URL, "http://192.0.2.9:8080/x?token=a%20b", "https://[2001:db8::1]:443/x", "https://receiver.example.com"]
        bad = ["ftp://a.example.com", "https://u:p@a.example.com/", "https://a.example.com/#x", "https://a.example.com:0/",
               "https://a.example.com:65536/", "https://a.example.com/a b", "https://示例.example.com/", "https:///x", ""]  # fmt: skip
        body = "foreach ($u in @(" + ",".join(f"'{url}'" for url in good + bad) + ")) { Test-PushUrl $u }\n"
        self.assertEqual(run_ps(load() + body), [True] * len(good) + [False] * len(bad))
        keys = [SECRET, "whsec_" + base64.b64encode(b"k" * 23).decode(), "whsec_" + base64.b64encode(b"k" * 65).decode(), SECRET[6:], "whsec_a"]
        body = "foreach ($k in @(" + ",".join(f"'{key}'" for key in keys) + ")) { Test-PushSecret $k }\nTest-PushSecret (New-PushSecret)"
        self.assertEqual(run_ps(load() + body), [True, False, False, False, False, True])

    def test_settings_file_is_checked(self) -> None:
        cases = [
            ({"push_url": URL, "extra": 1}, "无法识别的键 extra"),
            ({"accounts": [account(acc="1")]}, "3 位数字"),
            ({"accounts": [account(), account()]}, "重复"),
            ({"accounts": [account(operator="op 1")]}, "操作员编码"),
            ({"accounts": [account(password="")]}, "口令不能为空"),
            ({"accounts": [account(year="26")]}, "年度"),
            ({"push_secret": "x"}, "whsec_"),
            ({"push_url": ""}, "不能为空"),
            ({"accounts": account()}, "应为数组"),
            ({"accounts": None}, "应为数组"),
            ({"accounts": [None]}, "JSON 对象"),
        ]
        with tempfile.TemporaryDirectory() as folder:
            for given, wanted in cases:
                with self.subTest(wanted):
                    path = settings(folder, **given)
                    got = run_ps(load() + f"try {{ Read-EventsSettings '{path}' '' }} catch {{ $_.Exception.Message }}")
                    self.assertIn(wanted, got[0])
            path = settings(folder, push_url=URL)
            got = run_ps(load() + f"try {{ Read-EventsSettings '{path}' 'https://a.example.com/' }} catch {{ $_.Exception.Message }}")
            self.assertIn("仅可在一处指定", got[0])
            path.write_text('{"push_secret": "secret-text', encoding="utf-8")
            got = run_ps(load() + f"try {{ Read-EventsSettings '{path}' '' }} catch {{ $_.Exception.Message }}")
            self.assertEqual(got, ["设置文件不是 JSON"])

    def test_settings_from_stdin(self) -> None:
        text = json.dumps({"accounts": [account()]}, ensure_ascii=False, indent=1)
        self.assertEqual(run_ps(load() + "(Read-EventsSettings '-' '').Accounts[0].password", stdin=text), ["口令 1"])


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class InstallTest(unittest.TestCase):
    def setUp(self) -> None:
        holder = tempfile.TemporaryDirectory()
        self.addCleanup(holder.cleanup)
        self.folder = holder.name
        self.root = Path(self.folder, "events")
        self.source = Path(self.folder, "payload")
        self.source.mkdir()
        (self.source / "u8co-events-service.exe").write_text("new", encoding="utf-8")
        (self.source / "version.json").write_text('{"version": "0.5.0"}', encoding="utf-8")
        run_ps(f"[System.IO.File]::WriteAllLines('{self.source}/SHA256SUMS', [string[]](Get-PayloadSums '{self.source}')); 1")
        (Path(self.folder) / "secret.hex").write_text("b" * 64, encoding="utf-8")

    def params(self, **values: str) -> str:
        chosen = {
            "Payload": str(self.source), "BridgeUrl": "http://192.0.2.10:18089/u8co/", "BridgeSecretFile": f"{self.folder}/secret.hex",
            "PushUrl": "", "SettingsFile": "", "BridgeServiceName": "u8co", **values,
        }  # fmt: skip
        flags = "$HealthPort = 8090; $AllowLocalClient = $false; $ValidateOnly = $false; $BridgeLater = $false; $PortAdvice = ''; $here = '/x'; $script:NewSecret = ''\n"
        flags += "$SettingParams = @('HealthPort', 'PushUrl')\n"
        return at(self.root) + flags + "".join(f"${name} = '{value}'\n" for name, value in chosen.items())

    def run_install(self, extra: str = "", **values: str) -> list:
        body = load("install-events.ps1") + self.params(**values) + extra
        body += "\ntry { Install-Events; 'ok' } catch { [string]$script:FailureCode + '|' + $_.Exception.Message }\n"
        return run_ps(body + "$script:Calls -join ','; $script:Result; $script:NewSecret")

    def test_first_install(self) -> None:
        path = settings(self.folder, push_url=URL, accounts=[account(sources=["vouchers"]), account("802", year="2026")])
        done, calls, result, key = self.run_install("$script:Exists = $false", SettingsFile=str(path))
        self.assertEqual(done, "ok")
        self.assertEqual(calls, "--check-config,register,port 8090,start u8co-events,health")
        config = json.loads((self.root / "config/config.json").read_text(encoding="utf-8"))
        folder = f"{self.root}/config"
        self.assertEqual(config, {
            "state_path": f"{self.root}/data/state.sqlite3",
            "bridge": {"base_url": "http://192.0.2.10:18089/u8co", "secret_file": f"{folder}/bridge-secret.hex"},
            "accounts": [
                {"acc": "801", "operator_file": f"{folder}/operator-801.json", "sources": ["vouchers"]},
                {"acc": "802", "operator_file": f"{folder}/operator-802.json"},
            ],
            "publisher": {"kind": "http"},
            "push": {"url": URL, "secret_file": f"{folder}/push.secret"},
            "health": {"listen": "127.0.0.1:8090"},
        })  # fmt: skip
        self.assertEqual((self.root / "config/push.secret").read_text().strip(), key)
        self.assertEqual((self.root / "config/bridge-secret.hex").read_text().strip(), "b" * 64)
        operator = json.loads((self.root / "config/operator-802.json").read_text(encoding="utf-8"))
        self.assertEqual(operator, {"acc": "802", "operator": "op001", "password": "口令 1", "year": "2026"})
        self.assertEqual((result["version"], result["local_client"], result["upgraded"]), ("0.5.0", "remote", False))
        self.assertEqual(result["health_url"], "http://127.0.0.1:8090/healthz")
        self.assertNotIn("push_secret", result)

    def test_failed_first_install_leaves_no_settings_and_no_service(self) -> None:
        path = settings(self.folder, push_url=URL, accounts=[account()])
        got = self.run_install("$script:Exists = $false; $script:FailAt = 'health'", SettingsFile=str(path))
        self.assertEqual(got[0], "|坏在 health")
        self.assertTrue(got[1].endswith("health,stop u8co-events,delete"))
        self.assertEqual(list((self.root / "config").iterdir()), [])
        self.assertFalse((self.root / "app").exists())

    def test_required_settings(self) -> None:
        for given, wanted in (({"push_url": URL}, "至少一个账套"), ({"accounts": [account()]}, "推送地址")):
            got = self.run_install("$script:Exists = $false", SettingsFile=str(settings(self.folder, **given)))
            self.assertTrue(got[0].startswith("invalid|") and wanted in got[0], got[0])
            self.assertFalse(self.root.exists())

    def test_update_keeps_settings(self) -> None:
        write_install(self.root, publisher={"kind": "redis"})
        before = (self.root / "config/config.json").read_text()
        got = self.run_install("$script:Service = 'Running'; $script:Bound = @('PushUrl')", PushUrl="https://a.example.com/")
        self.assertEqual(got[0], "ok")
        self.assertEqual(got[1], "--check-config,stop u8co-events,--check-config,register,port 8090,start u8co-events,health")
        self.assertEqual((self.root / "config/config.json").read_text(), before)
        self.assertEqual((self.root / "app/u8co-events-service.exe").read_text(), "new")
        self.assertEqual(sorted(p.name for p in self.root.iterdir()), ["app", "config", "data", "logs"])
        self.assertEqual([p.name for p in (self.root / "data").iterdir()], ["state.sqlite3"])
        self.assertTrue(got[2]["upgraded"])

    def test_failed_update_puts_the_program_back_and_never_touches_the_state(self) -> None:
        write_install(self.root)
        upgrade = f"function Wait-HostHealth {{ foreach ($t in '', '-wal') {{ [System.IO.File]::WriteAllText('{self.root}/data/state.sqlite3' + $t, 'newer') }}; throw '不健康' }}\n"
        got = self.run_install(upgrade + "$script:Service = 'Running'")
        self.assertEqual(got[0], "|不健康")
        self.assertTrue(got[1].endswith("stop u8co-events,start u8co-events"))
        self.assertEqual((self.root / "app/u8co-events-service.exe").read_text(), "old")
        self.assertEqual({p.name: p.read_text() for p in (self.root / "data").iterdir()}, {"state.sqlite3": "newer", "state.sqlite3-wal": "newer"})

    def test_failure_while_stopping_starts_the_old_service_again(self) -> None:
        write_install(self.root)
        got = self.run_install("$script:Service = 'Running'; $script:FailAt = 'stop u8co-events'")
        self.assertEqual(got[0], "|坏在 stop u8co-events")
        self.assertTrue(got[1].endswith("start u8co-events"))
        self.assertEqual((self.root / "app/u8co-events-service.exe").read_text(), "old")

    def test_failed_reinstall_over_kept_settings(self) -> None:
        write_install(self.root)
        shutil.rmtree(self.root / "app")
        before = (self.root / "config/config.json").read_text()
        got = self.run_install("$script:Exists = $false; $script:FailAt = 'health'")
        self.assertEqual(got[0], "|坏在 health")
        self.assertFalse((self.root / "app").exists())
        self.assertEqual((self.root / "config/config.json").read_text(), before)
        self.assertEqual((self.root / "data/state.sqlite3").read_text(), "state")

    def test_leftover_program_folder_is_only_a_warning(self) -> None:
        write_install(self.root)
        stuck = "function Assert-NoReparse([string]$Path) { if ($Path -like '*app.old*') { throw '占用' } }\n"
        got = self.run_install(stuck + "$script:Service = 'Running'")
        self.assertEqual((got[0], got[2]["version"]), ("ok", "0.5.0"))
        self.assertTrue((self.root / "app.old").exists())

    def test_program_that_was_not_put_back_is_not_started(self) -> None:
        write_install(self.root)
        stuck = (
            "function Wait-HostHealth { throw '不健康' }\n"
            "function Assert-NoReparse([string]$Path) { if ($Path -like '*/app/*') { throw '占用' } }\n"
        )
        got = self.run_install(stuck + "$script:Service = 'Running'")
        self.assertEqual(got[0], "|不健康")
        self.assertTrue(got[1].endswith("start u8co-events,stop u8co-events"), got[1])
        self.assertEqual((self.root / "app.old/u8co-events-service.exe").read_text(), "old")

    def test_version_is_read_before_anything_changes(self) -> None:
        write_install(self.root)
        for text in ("{", "{}", None):
            path = self.source / "version.json"
            path.unlink() if text is None else path.write_text(text, encoding="utf-8")
            run_ps(f"[System.IO.File]::WriteAllLines('{self.source}/SHA256SUMS', [string[]](Get-PayloadSums '{self.source}')); 1")
            got = self.run_install("$script:Service = 'Running'")
            self.assertTrue(got[0].startswith("invalid|") and "version.json" in got[0], got[0])
            self.assertEqual(got[1], "")
            self.assertEqual((self.root / "app/u8co-events-service.exe").read_text(), "old")

    def test_only_copy_of_the_program_survives_a_failed_update(self) -> None:
        write_install(self.root)
        (self.root / "app").rename(self.root / "app.old")
        self.assertEqual(self.run_install("$script:FailAt = 'health'")[0], "|坏在 health")
        self.assertEqual((self.root / "app/u8co-events-service.exe").read_text(), "old")

    def uninstall(self, extra: str = "") -> list:
        body = load("uninstall-events.ps1") + at(self.root) + extra
        return run_ps(body + "\ntry { Uninstall-Events; 'ok' } catch { [string]$script:FailureCode + '|' + $_.Exception.Message }\n$script:Calls -join ','; $script:Warnings.Count")

    def test_uninstall_moves_the_program_away_first(self) -> None:
        write_install(self.root)
        moved = "function Move-AppDir { Add-Call 'move'; throw '占用' }\n$script:Service = 'Running'"
        self.assertEqual(self.uninstall(moved), ["|占用", "stop u8co-events,move", 0])
        stuck = "function Assert-NoReparse([string]$Path) { if ($Path -like '*app.old*') { throw '占用' } }\n"
        self.assertEqual(self.uninstall(stuck), ["ok", "delete", 1])
        self.assertFalse((self.root / "app").exists())
        shutil.rmtree(self.root / "app.old")
        self.assertEqual(self.uninstall("$script:Exists = $false"), ["ok", "", 0])
        self.assertEqual(sorted(p.name for p in self.root.iterdir()), ["config", "data", "logs"])

    def test_program_stays_when_the_service_is_not_removed(self) -> None:
        write_install(self.root)
        exe = self.root / "app/u8co-events-service.exe"
        self.assertEqual(self.uninstall("$script:FailAt = 'delete'")[0], "|坏在 delete")
        self.assertEqual(exe.read_text(), "old")
        self.assertFalse((self.root / "app.old").exists())
        # 上次没能移回：app.old 是仅有的一份。
        (self.root / "app").rename(self.root / "app.old")
        self.assertEqual(self.uninstall("$script:FailAt = 'delete'")[0], "|坏在 delete")
        self.assertEqual(exe.read_text(), "old")
        (self.root / "app").rename(self.root / "app.old")
        self.assertEqual(self.uninstall()[0], "ok")
        self.assertFalse((self.root / "app.old").exists())

    def test_uninstall_leaves_unknown_folders_alone(self) -> None:
        for name in ("app.old", "app.new"):
            (self.root / name).mkdir(parents=True)
            self.assertTrue(self.uninstall("$script:Exists = $false")[0].startswith("invalid|"))
            self.assertTrue((self.root / name).exists())
            (self.root / name).rmdir()
        self.assertEqual(self.uninstall("$script:Exists = $false")[0], "ok")

    def test_uninstall_needs_evidence_without_a_service(self) -> None:
        write_install(self.root)
        (self.root / "config/config.json").unlink()
        self.assertTrue(self.uninstall("$script:Exists = $false")[0].startswith("invalid|"))
        self.assertTrue((self.root / "app").exists())

    def test_service_must_belong_to_this_folder(self) -> None:
        body = load() + f". '{ROOT / 'co/SafePath.ps1'}'\nfunction Get-EventsPath([string]$Name) {{ 'C:\\e\\' + $Name }}\n" + r"""
$script:EventsRoot = 'C:\e'
$script:List = @([pscustomobject]@{ Name = 'one'; PathName = '"C:\e\app\u8co-events-service.exe" --root "C:\e" --service-name one' }, [pscustomobject]@{ Name = 'two'; PathName = '"C:\e\app\u8co-events-service.exe" --root "C:\x" --service-name two' })
function Get-CimInstance($ClassName, $Filter) { $script:List | Where-Object { -not $Filter -or $Filter -eq ("Name='" + $_.Name + "'") } }
foreach ($name in 'one', 'two', 'three') { $script:FailureCode = ''; try { Assert-EventsService $name } catch { $script:FailureCode } }
$script:List = @(); Assert-EventsService 'one'
"""
        self.assertEqual(run_ps(body), [True, "foreign_service", "foreign_service", False])

    def test_kept_settings_are_checked_before_the_service_stops(self) -> None:
        write_install(self.root)
        got = self.run_install("$script:Service = 'Running'; $script:FailAt = '--check-config'")
        self.assertEqual(got[1], "--check-config")

    def test_kept_settings_must_name_the_state_database(self) -> None:
        write_install(self.root, state_path="")
        got = self.run_install("$script:Service = 'Running'")
        self.assertTrue(got[0].startswith("invalid|") and "state_path" in got[0], got[0])
        self.assertEqual(got[1], "")

    def test_service_is_restarted_without_a_limit(self) -> None:
        body = load("install-events.ps1") + (
            f". '{WINDOWS / 'ServiceCommon.ps1'}'\nfunction sc.exe {{ $global:LASTEXITCODE = 0; if ($args[0] -eq 'failure') {{ $script:Actions = $args[-1] }} }}\n"
            "function Set-ServiceEntry { }\nfunction Get-RuntimePath { 'x' }\n"
            "Register-HostService 'a' 'x' @{ Recovery = $script:EventsRecovery } $false; $script:Actions\n"
            "Register-HostService 'a' 'x' @{ } $false; $script:Actions"
        )
        self.assertEqual(run_ps(body), ["restart/60000/restart/60000/restart/300000", "restart/60000/restart/60000//"])

    def local_bridge(self, clients: list[str]) -> str:
        bridge = Path(self.folder, "u8co")
        bridge.mkdir(exist_ok=True)
        config = {"listenPrefix": "http://+:18089/u8co/", "allowedClients": clients, "allowedAccounts": ["802"]}
        (bridge / "config.json").write_text(json.dumps(config), encoding="utf-8")
        (bridge / "secret.hex").write_text("c" * 64, encoding="utf-8")
        return f"$script:BridgeRoot = '{bridge}'; $script:Exists = $false\n"

    def test_local_bridge_client(self) -> None:
        given = {"SettingsFile": str(settings(self.folder, push_url=URL, accounts=[account()])), "BridgeUrl": "", "BridgeSecretFile": ""}
        local = self.local_bridge(["192.0.2.20"])
        got = self.run_install(local, **given)
        self.assertTrue(got[0].startswith("confirm_local_client|"), got[0])
        self.assertFalse(self.root.exists())
        checked = run_ps(load("install-events.ps1") + self.params(**given) + local + "$ValidateOnly = $true; Test-InstallParams\n$script:Result; $script:Warnings")
        self.assertEqual((checked[0]["local_client"], checked[0]["configured"]), ("missing", False))
        self.assertTrue(any("801" in text for text in checked[1:]))
        self.assertFalse(self.root.exists())
        add = (
            "$AllowLocalClient = $true\nfunction Assert-ServiceExe([string]$Name) { return ($Name -eq 'u8co' -or $script:Exists) }\n"
            "function Invoke-Captured($Exe, $Arguments) { Add-Call ($Arguments -join ' '); [pscustomobject]@{ Out = '{\"ok\":true}'; Err = '' } }\n"
        )
        got = self.run_install(local + add, **given)
        self.assertEqual((got[0], got[2]["local_client"]), ("ok", "added"))
        self.assertIn("-Root none -BridgeClients 192.0.2.20,127.0.0.1 -Json", got[1])
        self.assertEqual((self.root / "config/bridge-secret.hex").read_text().strip(), "c" * 64)
        config = json.loads((self.root / "config/config.json").read_text(encoding="utf-8"))
        self.assertEqual(config["bridge"]["base_url"], "http://127.0.0.1:18089/u8co")

    def test_allowed_client_needs_no_confirmation(self) -> None:
        given = {"SettingsFile": str(settings(self.folder, push_url=URL, accounts=[account()])), "BridgeUrl": "", "BridgeSecretFile": ""}
        got = self.run_install(self.local_bridge(["127.0.0.1"]), **given)
        self.assertEqual((got[0], got[2]["local_client"]), ("ok", "allowed"))


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class ChangeTest(unittest.TestCase):
    def setUp(self) -> None:
        holder = tempfile.TemporaryDirectory()
        self.addCleanup(holder.cleanup)
        self.folder = holder.name
        self.root = Path(self.folder, "events")
        self.config = write_install(self.root)

    def change(self, extra: str = "", given: dict | None = None) -> list:
        source = settings(self.folder, **given) if given else ""
        body = load("set-events.ps1") + at(self.root)
        body += f"$SettingsFile = '{source}'; $PushUrl = ''; $NewPushSecret = $false; $RemoveAccounts = @(); $HealthPort = 0; $script:NewSecret = ''\n"
        body += "$script:Service = 'Running'\n" + extra + "\ntry { Update-Events; 'ok' } catch { $_.Exception.Message }\n"
        return run_ps(body + "$script:Calls -join ','; $script:Result; $script:NewSecret")

    def read(self, name: str) -> dict:
        return json.loads((self.root / "config" / name).read_text(encoding="utf-8"))

    def test_only_the_given_values_change(self) -> None:
        got = self.change("$HealthPort = 8091", {"push_url": "https://b.example.com/", "accounts": [account("802")]})
        self.assertEqual(got[0], "ok")
        self.assertEqual(got[1], "stop u8co-events,--check-config,port 8091,start u8co-events,health")
        self.assertEqual(got[2]["changed"], ["push_url", "accounts", "health"])
        self.assertEqual(got[2]["accounts"], ["801", "802"])
        wanted = dict(self.config, health={"listen": "127.0.0.1:8091"})
        wanted["push"] = {**wanted["push"], "url": "https://b.example.com/"}
        wanted["accounts"] = [*wanted["accounts"], {"acc": "802", "operator_file": f"{self.root}/config/operator-802.json"}]
        self.assertEqual(self.read("config.json"), wanted)

    def test_account_update_keeps_what_is_not_given(self) -> None:
        got = self.change(given={"accounts": [{"acc": "801", "year": None, "types": None, "sources": ["gl"]}]})
        self.assertEqual(got[0], "ok")
        self.assertEqual(self.read("operator-801.json"), {"acc": "801", "operator": "op001", "password": "p"})
        entry = self.read("config.json")["accounts"]
        self.assertEqual(entry, [{"acc": "801", "operator_file": f"{self.root}/config/operator-801.json", "sources": ["gl"]}])
        got = self.change(given={"accounts": [{"acc": "801", "operator": "op002"}]})
        self.assertIn("须提供操作员和口令", got[0])

    def test_year_of_yearly_archives_is_not_changed_here(self) -> None:
        year = {"accounts": [{"acc": "801", "year": "2027"}]}
        for archives, refused in ((["customer"], False), (["customer", "account"], True), (None, True)):
            entry = {"acc": "801", "operator_file": f"{self.root}/config/operator-801.json", "sources": ["archives"]}
            write_install(self.root, accounts=[entry if archives is None else {**entry, "archives": archives}])
            got = self.change(given=year)
            self.assertEqual("换年度重置" in got[0], refused, got[0])
            self.assertEqual(self.read("operator-801.json")["year"], "2026" if refused else "2027")
        self.assertEqual(self.change(given={"accounts": [{"acc": "801", "password": "q"}]})[0], "ok")

    def test_existing_files_are_closed_before_new_text_is_written(self) -> None:
        old = (self.root / "config/push.secret").read_text()
        seen = f"function Reset-FileAccess {{ Add-Call ('close ' + ([System.IO.File]::ReadAllText('{self.root}/config/push.secret') -eq '{old}')) }}\n"
        self.assertIn("close True", self.change(seen + "$NewPushSecret = $true")[1])

    def test_listen_defaults(self) -> None:
        cases = ["{}", '{"health":null}', '{"health":{"listen":null}}', '{"health":{"listen":" 127.0.0.1:9 "}}', '{"health":{"listen":""}}']
        got = run_ps(load() + "".join(f"Get-EventsListen ('{case}' | ConvertFrom-Json)\n" for case in cases))
        self.assertEqual(got, ["127.0.0.1:8090"] * 3 + ["127.0.0.1:9", ""])

    def test_remove_account(self) -> None:
        self.assertIn("至少要留一个账套", self.change("$RemoveAccounts = @('801')")[0])
        self.assertEqual(self.change(given={"accounts": [account("802")]})[0], "ok")
        self.assertEqual(self.change("$RemoveAccounts = @('801')")[2]["accounts"], ["802"])
        self.assertFalse((self.root / "config/operator-801.json").exists())

    def test_new_secret(self) -> None:
        got = self.change("$NewPushSecret = $true")
        self.assertEqual(got[2]["changed"], ["push_secret"])
        self.assertEqual((self.root / "config/push.secret").read_text().strip(), got[3])
        self.assertNotEqual(got[3], SECRET)

    def test_other_publishers_have_no_push_settings(self) -> None:
        write_install(self.root, publisher={"kind": "redis"})
        self.assertIn("publisher.kind", self.change(given={"push_url": URL})[0])
        self.assertEqual(self.change(given={"accounts": [account("802")]})[0], "ok")

    def test_failure_puts_the_settings_back(self) -> None:
        before = {path.name: path.read_bytes() for path in (self.root / "config").iterdir()}
        got = self.change("$script:FailAt = 'health'", {"accounts": [account("802")]})
        self.assertEqual(got[0], "坏在 health")
        self.assertTrue(got[1].endswith("health,stop u8co-events,port 8090,start u8co-events,health"))
        self.assertEqual({path.name: path.read_bytes() for path in (self.root / "config").iterdir()}, before)

    def test_nothing_to_change(self) -> None:
        self.assertEqual(self.change()[:2], ["无待修改内容", ""])


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class SharedScriptsTest(unittest.TestCase):
    def setUp(self) -> None:
        holder = tempfile.TemporaryDirectory()
        self.addCleanup(holder.cleanup)
        self.folder = Path(holder.name)
        self.root = self.folder / "events"
        write_install(self.root)

    def rotate(self, target: str, extra: str = "") -> list:
        bridge = self.folder / "u8co"
        bridge.mkdir(exist_ok=True)
        (bridge / "secret.hex").write_text("a" * 64, encoding="utf-8")
        body = load("ApiCommon.ps1", "rotate-secret.ps1")
        body += f"$script:EventsRoot = '{self.root}'; $script:RuntimeRoot = '{self.folder}/api'; $script:BridgeRoot = '{bridge}'\n"
        body += f"$Target = '{target}'; $SecretFile = ''; $BridgeServiceName = 'u8co'; $ServiceName = 'u8co-api'; $script:ApiAbsent = $true; $script:Service = 'Running'\n"
        body += "function Start-PairBridge { Add-Call 'bridge' }\n" + extra
        body += "\ntry { Update-Secret; 'ok' } catch { $_.Exception.Message }\n$script:Result['changed'] -join ','; $script:Calls -join ','; $script:Warnings.Count\n"
        got = run_ps(body)
        return [*got, (bridge / "secret.hex").read_text().strip(), (self.root / "config/bridge-secret.hex").read_text().strip()]

    def test_events_follow_the_bridge_secret(self) -> None:
        for target in ("Both", "Bridge"):
            done, changed, calls, _, bridge, events = self.rotate(target)
            self.assertEqual((done, changed), ("ok", "bridge,events"))
            self.assertEqual(calls, "stop u8co-events,bridge,port 8090,start u8co-events,health")
            self.assertEqual(bridge, events)
            self.assertNotEqual(bridge, "a" * 64)
            (self.root / "config/bridge-secret.hex").write_text("a" * 64)

    def test_another_secret_is_left_alone(self) -> None:
        (self.root / "config/bridge-secret.hex").write_text("d" * 64)
        done, changed, _, warnings, _, events = self.rotate("Bridge")
        self.assertEqual((done, changed, warnings, events), ("ok", "bridge", 2, "d" * 64))

    def test_api_secret_file_is_the_configured_one(self) -> None:
        api = self.folder / "api/config"
        api.mkdir(parents=True)
        (api / "api.env").write_text("", encoding="utf-8")
        for name in ("bridge-secret.hex", "other.hex"):
            (api / name).write_text("a" * 64, encoding="utf-8")
        extra = f"$script:ApiAbsent = $false; function Get-ApiSettings {{ [pscustomobject]@{{ U8CO_BRIDGE_SECRET_FILE = '{api}/other.hex' }} }}\n"
        extra += "function Assert-UnderRuntime([string]$Path) { $Path }\nfunction Start-PairApi { }\nfunction Stop-PairApi { }\n"
        done, changed, *_, bridge, events = self.rotate("Both", extra)
        self.assertEqual((done, changed), ("ok", "bridge,api,events"))
        self.assertEqual((api / "other.hex").read_text().strip(), bridge)
        self.assertEqual((api / "bridge-secret.hex").read_text(), "a" * 64)

    def test_missing_api_secret_setting_is_refused_before_stopping(self) -> None:
        (self.folder / "api/config").mkdir(parents=True)
        (self.folder / "api/config/api.env").write_text("", encoding="utf-8")
        extra = "$script:ApiAbsent = $false; function Get-ApiSettings { [pscustomobject]@{ U8CO_BRIDGE_SECRET_FILE = '' } }\n"
        done, _, calls, _, bridge, events = self.rotate("Both", extra)
        self.assertIn("未指定 U8CO_BRIDGE_SECRET_FILE", done)
        self.assertEqual((calls, bridge, events), ("", "a" * 64, "a" * 64))

    def test_secret_files_are_closed_before_the_new_text(self) -> None:
        done, _, calls, *_ = self.rotate("Both", "function Get-ServiceSid([string]$Name) { 'sid-' + $Name }\nfunction Start-PairEvents { Add-Call $script:Closed }\n")
        self.assertEqual((done, calls.split(",")[-1]), ("ok", "secret.hex  a;bridge-secret.hex sid-u8co-events a;"))
        body = "function New-ClosedAcl($Grants) { $Grants }\nfunction Set-Acl($LiteralPath, $AclObject) { ($AclObject.Keys | Sort-Object | ForEach-Object { $_ + '=' + $AclObject[$_] }) -join ',' }\n"
        secret = self.root / "config/bridge-secret.hex"
        got = run_ps(body + f"Set-SecretAccess '{secret}' 'S-1-5-80-1'; Set-SecretAccess '{secret}' ''; Set-SecretAccess '{secret}.none' ''")
        closed = "S-1-5-18=FullControl,S-1-5-32-544=FullControl"
        self.assertEqual(got, [closed + ",S-1-5-80-1=Read", closed])

    def test_the_root_parameter_survives_loading(self) -> None:
        script = self.folder / "p.ps1"
        script.write_text(f"param([string]$EventsRoot = '')\n. '{ROOT / 'co/SafePath.ps1'}'\n. '{ROOT / 'co/InstallCommon.ps1'}'\n. '{WINDOWS / 'EventsCommon.ps1'}'\n$EventsRoot", encoding="utf-8-sig")
        self.assertEqual(run_ps(f"& '{script}' -EventsRoot none"), ["none"])

    def test_events_only_and_failure(self) -> None:
        (self.folder / "new.hex").write_text("e" * 64, encoding="utf-8")
        given = f"$SecretFile = '{self.folder}/new.hex'\n"
        self.assertEqual(self.rotate("Events", given + "$script:FailAt = 'health'")[-1], "a" * 64)
        got = self.rotate("Events", given)
        self.assertEqual((got[0], got[1], got[-1]), ("ok", "events", "e" * 64))
        self.assertIn("须指定 -SecretFile", self.rotate("Events")[0])

    def test_default_folder_is_only_for_the_default_installation(self) -> None:
        body = (
            load("ApiCommon.ps1")
            + "function Get-DefaultRuntimeRoot { '/d/u8co' }\nfunction Get-DefaultApiRoot { '/d/api' }\nfunction Get-DefaultEventsRoot { '/d/events' }\n"
            "function Resolve-DriveDir([string]$Path) { $Path }\nfunction Assert-RuntimeDepth { }\nfunction Assert-DriveSafe { }\n"
            "function Test-PathWithin([string]$A, [string]$B) { $A -eq $B }\n"
            "foreach ($row in @(@('/d/u8co', '/d/api', ''), @('', '/d/api', ''), @('/d/two', '/d/api', ''), @('/d/u8co', '/d/two', ''), @('/d/two', '/d/two-api', '/d/two-events'), @('/d/u8co', '/d/api', 'none'))) {\n"
            "  $script:BridgeRoot = $row[0]; $script:RuntimeRoot = $row[1]; $script:ApiAbsent = $false; Initialize-EventsRoot $row[2]; $script:EventsRoot\n}\n"
            "$script:RuntimeRoot = '/d/api'; try { Initialize-EventsRoot '/d/api' } catch { 'no' }"
        )
        self.assertEqual(run_ps(body), ["/d/events", "/d/events", "", "", "/d/two-events", "", "no"])

    def backup(self) -> str:
        return load("ApiCommon.ps1", "ConnectionFile.ps1", "BackupCommon.ps1", "RestoreWidening.ps1", "restore-config.ps1", "RestoreEvents.ps1") + (
            f"$script:EventsRoot = '{self.root}'; $script:RuntimeRoot = '{self.folder}/api'; $script:ApiAbsent = $true; $KeepMachineSettings = $false\n"
            "$parts = Get-PresentParts 'u8co-api' 'u8co-events'\n"
        )

    def test_backup_has_settings_and_referenced_files_but_no_state(self) -> None:
        outside = self.folder / "ca.pem"
        outside.write_text("pem", encoding="utf-8")
        write_install(self.root, push={"url": URL, "secret_file": f"{self.root}/config/push.secret", "ca_file": str(outside)})
        got = run_ps(self.backup() + "$parts.Count; $parts[0].name; $parts[0].version; $parts[0].settings; $parts[0].files | ForEach-Object { $_.path + ' ' + $_.setting }")
        self.assertEqual(got[:4], [1, "events", "0.4.0", {"bridge.base_url": "http://192.0.2.10:18089/u8co", "health.listen": "127.0.0.1:8090"}])
        self.assertEqual(sorted(got[4:]), [
            "config/bridge-secret.hex bridge.secret_file",
            "config/config.json ",
            "config/external/push.ca_file push.ca_file",
            "config/operator-801.json accounts.801.operator_file",
            "config/push.secret push.secret_file",
        ])  # fmt: skip

    def test_restore_to_another_folder(self) -> None:
        other = self.folder / "moved"
        outside = self.folder / "ca.pem"
        outside.write_text("pem", encoding="utf-8")
        write_install(self.root, push={"url": URL, "secret_file": f"{self.root}/config/push.secret", "ca_file": str(outside)}, state_path="C:\\Old\\events\\data\\s.db")
        body = self.backup() + (
            f"$item = ConvertTo-Json $parts[0] -Depth 6 | ConvertFrom-Json; $item.root = 'C:\\Old\\events'; $script:EventsRoot = '{other}'\n"
            "$KeepMachineSettings = $true; $local = [ordered]@{ settings = [ordered]@{ 'bridge.base_url' = 'http://192.0.2.77:1/u8co'; 'health.listen' = '127.0.0.1:9' } }\n"
            "$writes = @(Get-EventsWrites $item $local)\n"
            "[System.Text.Encoding]::UTF8.GetString(($writes | Where-Object { $_.Path -like '*/config.json' }).Bytes)\n$writes.Count\n"
            "$item.files[0].path = 'data/state.sqlite3'; try { Get-EventsWrites $item $local } catch { $_.Exception.Message }"
        )
        got = run_ps(body)
        config = json.loads(got[0])
        self.assertEqual(config["push"]["ca_file"], f"{other}/config/external/push.ca_file")
        self.assertEqual(config["accounts"][0]["operator_file"], f"{other}/config/operator-801.json")
        self.assertEqual(config["state_path"], f"{other}/data/state.sqlite3")
        self.assertEqual((config["bridge"]["base_url"], config["health"]), ("http://192.0.2.77:1/u8co", {"listen": "127.0.0.1:9"}))
        self.assertEqual((config["page_limit"], got[1]), (200, 5))
        self.assertIn("配置之外的文件", got[-1])

    def test_restore_keeps_the_local_state_database(self) -> None:
        body = self.backup() + (
            "$item = ConvertTo-Json $parts[0] -Depth 6 | ConvertFrom-Json\n"
            f"$local = [System.IO.File]::ReadAllText('{self.root}/config/config.json').Replace('state.sqlite3', 'current.sqlite3')\n"
            f"[System.IO.File]::WriteAllText('{self.root}/config/config.json', $local)\n"
            "$bytes = [byte[]](0xEF, 0xBB, 0xBF) + [Convert]::FromBase64String(@($item.files | Where-Object { $_.path -eq 'config/config.json' })[0].content)\n"
            "([System.Text.Encoding]::UTF8.GetString((Edit-EventsConfig $bytes $item $null)) | ConvertFrom-Json).state_path"
        )
        self.assertEqual(run_ps(body), [f"{self.root}/data/current.sqlite3"])

    def test_restore_names_services_with_another_secret(self) -> None:
        bridge = self.folder / "u8co"
        bridge.mkdir()
        (bridge / "secret.hex").write_text("a" * 64, encoding="utf-8")
        body = self.backup() + (
            f"$script:BridgeRoot = '{bridge}'; $BridgeServiceName = 'demo'; $ServiceName = 'demo-api'; $EventsServiceName = 'demo-events'\n$plan = [pscustomobject]@{{ Writes = @(); Settings = [ordered]@{{}} }}\n"
            "Test-SecretMatch $plan; $script:Warnings.Count\n"
            f"$plan.Writes = @([pscustomobject]@{{ Path = '{bridge}/secret.hex'; Bytes = [System.Text.Encoding]::UTF8.GetBytes('{'b' * 64}') }})\n"
            "Test-SecretMatch $plan; $script:Warnings"
        )
        got = run_ps(body)
        self.assertEqual((got[0], len(got)), (0, 2))
        self.assertIn(
            f'rotate-secret.ps1 -Target Events -BridgeRoot "{bridge}" -BridgeServiceName demo -Root "none" -ServiceName demo-api'
            f' -EventsRoot "{self.root}" -EventsServiceName demo-events -SecretFile "{bridge}/secret.hex"',
            got[1].replace("\\", "/"),
        )

    def test_restore_plan_and_push_address_review(self) -> None:
        body = self.backup() + (
            "function Get-PlannedText($Writes, [string]$Path) { [System.Text.Encoding]::UTF8.GetString(@($Writes | Where-Object { $_.Path -eq $Path })[0].Bytes) }\n"
            "function Invoke-Captured($Exe, $Arguments, $InputText) { $script:Sent = $InputText | ConvertFrom-Json; [pscustomobject]@{ Code = 0; Err = ''; Out = '{\"ok\":true,\"widening\":[\"x\"]}' } }\n"
            f"[System.IO.File]::WriteAllText('{self.root}/config/extra.json', '')\n$present = Get-PresentParts 'a' 'b'\n"
            "$plan = New-RestorePlan $parts $present\n$plan.Bridge; $plan.Api; $plan.Events\n"
            "@($plan.Writes | Where-Object { $null -eq $_.Bytes } | ForEach-Object { Get-RelativeName $_.Root $_.Path }) -join ','\n"
            "Get-Widening $plan\n($script:Sent.new.events | ConvertFrom-Json).push.url; ($script:Sent.current.events | ConvertFrom-Json).push.url"
        )
        self.assertEqual(run_ps(body), [False, False, True, "config/extra.json", "x", URL, URL])


if __name__ == "__main__":
    unittest.main()
