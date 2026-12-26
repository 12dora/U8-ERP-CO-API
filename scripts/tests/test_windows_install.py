"""API 服务 Windows 安装脚本：公共函数、脚本的写法约束、离线包的系统函数检查。都不需要 Windows。"""

from __future__ import annotations

import importlib.util
import json
import struct
import tempfile
import unittest
from pathlib import Path

from ps_support import ROOT, find_pwsh, run_ps

INSTALL_SCRIPTS = sorted([*(ROOT / "co").glob("*.ps1"), *(ROOT / "co/bridge").glob("*.ps1"), *(ROOT / "api/windows").glob("*.ps1")])


def _check_imports():
    spec = importlib.util.spec_from_file_location("check_imports", ROOT / "api/windows/check_imports.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def make_pe(dll: str, functions: list[str], exports: tuple[str, ...] | list[str] = ()) -> bytes:
    """只有一个引入表（和可选导出表）的最小 64 位 PE。文件偏移与 RVA 相同。"""
    data = bytearray(0x1000)
    data[:2] = b"MZ"
    struct.pack_into("<I", data, 0x3C, 0x80)
    data[0x80:0x84] = b"PE\0\0"
    struct.pack_into("<HH", data, 0x84, 0x8664, 1)
    struct.pack_into("<H", data, 0x94, 0xF0)
    struct.pack_into("<H", data, 0x98, 0x20B)
    struct.pack_into("<I", data, 0x98 + 112 + 8, 0x400)
    struct.pack_into("<4I", data, 0x98 + 0xF0 + 8, 0x1000, 0x200, 0xE00, 0x200)
    struct.pack_into("<5I", data, 0x400, 0x500, 0, 0, 0x480, 0x500)
    data[0x480 : 0x480 + len(dll)] = dll.encode()
    for index, name in enumerate(functions):
        if name.startswith("#"):
            struct.pack_into("<Q", data, 0x500 + 8 * index, (1 << 63) | int(name[1:]))
            continue
        at = 0x600 + 0x40 * index
        struct.pack_into("<Q", data, 0x500 + 8 * index, at)
        data[at + 2 : at + 2 + len(name)] = name.encode()
    if exports:
        _put_exports(data, exports)
    return bytes(data)


def _put_exports(data: bytearray, exports: list[str]) -> None:
    """序号从 1 起。"""
    struct.pack_into("<I", data, 0x98 + 112, 0x900)
    struct.pack_into("<5I", data, 0x900 + 16, 1, len(exports), len(exports), 0x940, 0x980)
    for index, name in enumerate(exports):
        at = 0xA00 + 0x20 * index
        struct.pack_into("<I", data, 0x940 + 4 * index, 0x300)
        struct.pack_into("<I", data, 0x980 + 4 * index, at)
        data[at : at + len(name)] = name.encode()


class ImportsTest(unittest.TestCase):
    def setUp(self) -> None:
        self.tool = _check_imports()
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)

    def test_known_functions_pass(self) -> None:
        (self.root / "a.pyd").write_bytes(make_pe("KERNEL32.dll", ["CloseHandle", "ReadFile"]))
        self.assertEqual(self.tool.main([str(self.root)]), 0)

    def test_new_function_fails(self) -> None:
        (self.root / "a.pyd").write_bytes(make_pe("KERNEL32.dll", ["CloseHandle", "GetTempPath2W"]))
        self.assertEqual(self.tool.main([str(self.root)]), 1)

    def test_ordinals_and_bundled(self) -> None:
        (self.root / "a.dll").write_bytes(make_pe("ws2_32.dll", ["#1", "#9999"]))
        (self.root / "b.exe").write_bytes(make_pe("A.dll", ["own"]))
        self.assertEqual(set(self.tool.system_imports(self.root)), {("ws2_32.dll", "#1"), ("ws2_32.dll", "#9999")})
        self.assertEqual(self.tool.main([str(self.root)]), 1)

    def test_ucrt(self) -> None:
        dll = "api-ms-win-crt-heap-l1-1-0.dll"
        (self.root / "a.pyd").write_bytes(make_pe(dll, ["malloc", "free"]))
        self.assertEqual(self.tool.main([str(self.root)]), 1)
        self.assertEqual(self.tool.main([str(self.root), "--no-ucrt"]), 0)
        # 包里的 CRT 文件要导出用到的函数；它自己引入什么不检查。
        (self.root / dll).write_bytes(make_pe("kernel32.dll", ["NotOn2012"], exports=["malloc"]))
        self.assertEqual(self.tool.main([str(self.root)]), 1)
        (self.root / dll).write_bytes(make_pe("kernel32.dll", ["NotOn2012"], exports=["malloc", "free"]))
        self.assertEqual(self.tool.main([str(self.root)]), 0)

    def test_reference(self) -> None:
        payload, system = self.root / "payload", self.root / "system32"
        payload.mkdir()
        system.mkdir()
        self.tool.ALLOWED = self.root / "system-imports.txt"
        (payload / "a.pyd").write_bytes(make_pe("WS2_32.dll", ["send", "#2"]))
        (system / "Ws2_32.DLL").write_bytes(make_pe("ntdll.dll", [], exports=["send"]))
        arguments = [str(payload), "--reference", str(system)]
        self.assertEqual(self.tool.main(arguments), 1)
        self.assertFalse(self.tool.ALLOWED.exists())
        (system / "Ws2_32.DLL").write_bytes(make_pe("ntdll.dll", [], exports=["send", "recv"]))
        self.assertEqual(self.tool.main(arguments), 0)
        self.assertEqual(self.tool.read_allowed(self.tool.ALLOWED.read_text(encoding="utf-8")), {("ws2_32.dll", "send"), ("ws2_32.dll", "#2")})
        self.assertEqual(self.tool.main([str(payload)]), 0)

    def test_bad_file_and_empty_dir(self) -> None:
        with self.assertRaises(ValueError):
            self.tool.system_imports(self.root)
        (self.root / "a.dll").write_bytes(b"MZ" + bytes(100))
        with self.assertRaises(ValueError):
            self.tool.system_imports(self.root)


class StyleTest(unittest.TestCase):
    def test_bom_and_version(self) -> None:
        # Windows PowerShell 5.1 把没有 BOM 的文件按系统代码页读，中文会乱。
        for path in INSTALL_SCRIPTS:
            with self.subTest(path.name):
                data = path.read_bytes()
                self.assertTrue(data.startswith(b"\xef\xbb\xbf"))
                self.assertFalse(data[3:].startswith(b"\xef\xbb\xbf"))
                text = data.decode("utf-8-sig")
                self.assertTrue(text.startswith("#Requires -Version 5.1\n"))
                self.assertNotIn("PSEdition", text)


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class FunctionsTest(unittest.TestCase):
    def test_service_sid(self) -> None:
        # TrustedInstaller 的服务 SID 是公开的固定值。
        want = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"
        self.assertEqual(run_ps("Get-ServiceSid 'TrustedInstaller'"), [want])

    def test_lists(self) -> None:
        self.assertEqual(run_ps("(Split-List @('801,802', ' 803 ')).Count; (Split-List @()).Count; (Split-List @('')).Count"), [3, 0, 0])
        self.assertEqual(
            run_ps("(Select-RemoteClient @('127.0.0.1','192.0.2.10','::1')) -join '|'; (Select-RemoteClient @('127.0.0.1')).Count"), ["192.0.2.10", 0]
        )

    def test_ascii_json(self) -> None:
        got = run_ps("ConvertTo-AsciiJson ([ordered]@{ a = '数'; b = @(); c = @('x'); d = $null })")
        self.assertEqual(got, ['{"a":"\\u6570","b":[],"c":["x"],"d":null}'])

    def test_failure_result(self) -> None:
        body = (
            "Initialize-ScriptResult 'install-api' 'x'\nWrite-Warn '甲' 6>$null\n"
            "try { Stop-Script 'invalid' '乙' } catch { Complete-Failure $_ $true }\n$script:ExitCode"
        )
        text, code = run_ps(body)
        self.assertEqual(code, 1)
        self.assertEqual(
            json.loads(text),
            {"ok": False, "action": "install-api", "service": "x", "error": {"code": "invalid", "message": "乙"}, "warnings": ["甲"]},
        )

    def test_failure_names_what_was_not_put_back(self) -> None:
        body = (
            "Initialize-ScriptResult 'x' 'x'\n"
            "function Stop-PairEvents { throw '停不了' }\nfunction Stop-PairBridge { $script:Stopped = 1 }\nfunction Start-PairBridge { throw '桥' }\nfunction Start-PairApi { $script:Api = 1 }\n"
            "Undo-PairChange 'p' { throw '文件' } { $script:Net = 1 } 6>$null\n"
            "$script:Net; $script:Api; $script:Stopped; $script:Unrecovered.Count\n"
            "try { Stop-Script 'failed' '原因' } catch { Complete-Failure $_ $true }"
        )
        *steps, text = run_ps(body)
        self.assertEqual(steps, [1, 1, 1, 3])
        message = json.loads(text)["error"]["message"]
        self.assertTrue(message.startswith("原因"))
        for part in ("放回文件：文件", "停止事件推送服务：停不了", "启动桥：桥"):
            self.assertIn(part, message)

    def test_accounts_and_bridge_addresses(self) -> None:
        body = "foreach ($a in '801', '８０１', '80', \"801`n\") { try { Assert-AccountCodes @($a) 'x'; 'ok' } catch { 'no' } }"
        self.assertEqual(run_ps(body), ["ok", "no", "no", "no"])
        good = ["http://192.0.2.10:18089/u8co", "https://bridge.example.com/u8co", "HTTP://h:65535/u8co/", "http://[2001:db8::1]:1/u8co", "http://h:/u8co"]
        bad = [
            "http://bridge.example.com:99999/u8co", "http://h:0/u8co", "http://h:１/u8co", "http://[::1/u8co", "http://[192.0.2.1]/u8co", "http://::1/u8co",
            "http://:80/u8co", "ftp://h/u8co", "http://h/u8co?x=1", "http://h/U8CO", "http://h/a/u8co", "http://h /u8co", "http://h`n/u8co", "",
        ]
        quoted = ",".join(f'"{item}"' for item in good + bad)
        self.assertEqual(run_ps(f"foreach ($u in @({quoted})) {{ Test-BridgeUrl $u }}"), [True] * len(good) + [False] * len(bad))

    def test_firewall_rule_is_checked_before_it_is_touched(self) -> None:
        body = (
            "$script:Removed = 0\nfunction Remove-NetFirewallRule { process { $script:Removed++ } }\n"
            "function Get-NetFirewallRule { [pscustomobject]@{ Group = $script:group } }\n"
            "function Get-NetFirewallAddressFilter { process { [pscustomobject]@{ RemoteAddress = @('192.0.2.10') } } }\n"
            "function New-NetFirewallRule($RemoteAddress) { $script:Made = $RemoteAddress -join ',' }\nfunction Write-FirewallProfileWarning { }\n"
            "$pair = [pscustomobject]@{ Bridge = $false; BridgeName = 'b'; Api = $true; ApiName = 'a' }\n"
            "$script:group = 'other'; try { Assert-PairRules $pair } catch { 'no' }\n"
            "$script:group = ''; Assert-PairRules $pair; $script:Removed\n"
            "$open = [pscustomobject]@{ U8CO_API_HOST = '0.0.0.0'; U8CO_API_PORT = '1'; U8CO_TLS_CERT_FILE = 'c' }\n"
            "Sync-ApiFirewall 'a' $open $false @() $true 6>$null; $script:Removed; $script:Made"
        )
        self.assertEqual(run_ps(body), ["no", 0, 1, "192.0.2.10"])

    def test_secret(self) -> None:
        got = run_ps("$a = New-SecretHex; $b = New-SecretHex; $a.Length; $a -ceq $b; Assert-SecretText ($a + \"`r`n\") 'x' | ForEach-Object { $_ -ceq $a }")
        self.assertEqual(got, [64, False, True])
        self.assertEqual(run_ps("foreach ($t in @('', 'AB', ('A' * 64))) { try { Assert-SecretText $t 'x' } catch { 'no' } }"), ["no"] * 3)

    def test_quoting(self) -> None:
        got = run_ps("ConvertTo-QuotedArg 'a'; ConvertTo-QuotedArg ''; ConvertTo-QuotedArg 'C:\\a b\\'; ConvertTo-QuotedArg 'a\\\"b'")
        self.assertEqual(got, ["a", '""', '"C:\\a b\\\\"', '"a\\\\\\"b"'])

    def test_captured(self) -> None:
        got = run_ps("$r = Invoke-Captured '/bin/sh' @('-c', 'cat; echo e >&2; exit 3') '数' -Utf8; $r.Code; $r.Out; $r.Err")
        self.assertEqual(got, [3, "数", "e"])

    def test_payload_copy(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            source, target = Path(folder, "from"), Path(folder, "to")
            (source / "runtime/a b").mkdir(parents=True)
            target.mkdir()
            (source / "runtime/a b/数.txt").write_text("1", encoding="utf-8")
            (source / "x.txt").write_text("2", encoding="utf-8")
            sums = run_ps(f"Get-PayloadSums '{source}'")
            self.assertEqual([line[66:] for line in sums], ["runtime/a b/数.txt", "x.txt"])
            (source / "SHA256SUMS").write_text("\n".join(sums) + "\n", encoding="utf-8")
            run_ps(f"@(Read-PayloadSums '{source}').Count")
            (source / "x.txt").write_text("3", encoding="utf-8")
            (source / "SHA256SUMS").write_text(sums[0][:64] + "  ../x.txt\n", encoding="utf-8")
            self.assertEqual(run_ps(f"try {{ Read-PayloadSums '{source}' }} catch {{ 'no' }}"), ["no"])

    def test_python_extras_removed(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            keep = ["python.exe", "Lib/os.py", "Lib/unittest/case.py", "DLLs/_ssl.pyd", "Lib/site-packages/README.txt"]
            drop = [
                "pythonw.exe", "tcl/tk.tcl", "include/a.h", "libs/a.lib", "Scripts/pip.exe", "Lib/test/a.py", "Lib/idlelib/a.py",
                "Lib/turtle.py", "Lib/site-packages/pip/a.py", "Lib/site-packages/pip-1.0.dist-info/METADATA",
                "DLLs/_tkinter.pyd", "DLLs/_testcapi.pyd", "DLLs/zlib1.dll", "Lib/__pycache__/os.pyc", "Lib/unittest/__pycache__/a.pyc",
            ]
            for name in keep + drop:
                path = Path(folder, name)
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("x", encoding="utf-8")
            run_ps(f"Remove-PythonExtras '{folder}'")
            left = sorted(path.relative_to(folder).as_posix() for path in Path(folder).rglob("*") if path.is_file())
            self.assertEqual(left, sorted(keep))

    def test_ucrt_found_and_copied(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            kits, target = Path(folder, "kits"), Path(folder, "to")
            target.mkdir()
            for version in ("9.0.9.0", "9.0.100.0"):
                source = kits / "Redist" / version / "ucrt/DLLs/x64"
                source.mkdir(parents=True)
                for name in ("ucrtbase.dll", "api-ms-win-crt-heap-l1-1-0.dll", "api-ms-win-core-file-l1-2-0.dll"):
                    (source / name).write_text(version, encoding="utf-8")
            newest = kits / "Redist/9.0.100.0/ucrt/DLLs/x64"
            self.assertEqual([Path(found) for found in run_ps(f"Find-UcrtDir '{kits}'; ")], [newest])
            copied = run_ps(f"Copy-Ucrt '{newest}' '{target}' | ForEach-Object {{ $_.name }}")
            self.assertEqual(copied, ["api-ms-win-crt-heap-l1-1-0.dll", "ucrtbase.dll"])
            self.assertEqual(sorted(path.name for path in target.iterdir()), copied)
            self.assertEqual(run_ps(f"Find-UcrtDir '{target}'; try {{ Copy-Ucrt '{kits}' '{target}' }} catch {{ 'no' }}"), ["", "no"])

    def test_requirements_merged(self) -> None:
        first = "# uv export\ncffi==2.1 ; python_version >= '3.12' \\\n    --hash=sha256:aa \\\n    --hash=sha256:bb\n    # via x\nTzdata==1\n    --hash=sha256:cc\n"
        same = "tzdata==1\n    --hash=sha256:cc\nredis==8.1.0\n    --hash=sha256:dd\n"
        with tempfile.TemporaryDirectory() as folder:
            texts = {"a": first, "b": same, "c": "cffi==2.2\nredis==9\nTZDATA==1\n", "d": "-e ./x\n"}
            for name, text in texts.items():
                Path(folder, name).write_text(text, encoding="utf-8")
            read = "function Read-Case($n) { [System.IO.File]::ReadAllText((Join-Path '%s' $n)) }\n" % folder
            [merged] = run_ps(read + "Merge-Requirements @((Read-Case 'a'), (Read-Case 'b'))")
            self.assertEqual([line.split("==")[0] for line in merged.splitlines() if "==" in line], ["cffi", "Tzdata", "redis"])
            self.assertEqual(merged.count("--hash="), 4)
            body = "foreach ($n in 'c', 'd') { try { Merge-Requirements @((Read-Case 'a'), (Read-Case 'b'), (Read-Case $n)) } catch { $_.Exception.Message } }"
            conflict, unknown = run_ps(read + body)
        self.assertIn("cffi 2.1 / 2.2，redis 8.1.0 / 9", conflict)
        self.assertNotIn("tzdata", conflict)
        self.assertIn("-e ./x", unknown)

    def test_client_modules_copied(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            run_ps(f"Copy-ClientModules '{ROOT}' '{folder}'")
            names = {path.relative_to(folder).as_posix() for path in Path(folder).rglob("*") if path.is_file()}
        want = {f"co/client/{path.name}" for path in (ROOT / "co/client").glob("*.py")} | {"co/__init__.py"}
        self.assertEqual(names, want)

    def test_metadata(self) -> None:
        body = (
            "$m = Read-WheelMetadata \"Name: a`nVersion: 1`nLicense: long text`nLicense-Expression: MIT`n`nName: b\"; $m.Name; $m.License\n"
            "(Read-WheelMetadata \"Name: a`nVersion: 1`nClassifier: License :: OSI Approved :: BSD License`n\").License\n"
            "Test-LicenseFile 'LICENSE.APACHE'; Test-LicenseFile 'licensing.py'; Get-PthName '3.12.10'"
        )
        self.assertEqual(run_ps(body), ["a", "MIT", "BSD License", True, False, "python312._pth"])

    def test_api_settings_helpers(self) -> None:
        body = (
            "$a = [pscustomobject]@{ U8CO_API_HOST = '0.0.0.0'; U8CO_TLS_CERT_FILE = 'c'; U8CO_SHUTDOWN_GRACE = '7' }\n"
            "Test-LoopbackListen $a; Test-ApiTls $a; Get-ApiPort $a; Get-ApiStopSeconds $a\n"
            "$b = [pscustomobject]@{ U8CO_API_HOST = '127.0.0.1'; U8CO_API_PORT = '18090' }\n"
            "Get-ApiUrl $b; Get-ApiStopSeconds $b"
        )
        self.assertEqual(run_ps(body), [False, True, "8080", 37, "http://127.0.0.1:18090", 130])

    def test_scripts_parse(self) -> None:
        names = ",".join(f"'{path}'" for path in INSTALL_SCRIPTS)
        body = (
            f"foreach ($n in @({names})) {{ $t = $null; $e = $null; "
            "[void][System.Management.Automation.Language.Parser]::ParseFile($n, [ref]$t, [ref]$e); $e.Count }"
        )
        self.assertEqual(set(run_ps(body)), {0})


# 只取脚本里指定名字的函数定义执行，其余（服务、netsh）由用例给替身。
LOAD_FUNCTIONS = (
    "$ast = [System.Management.Automation.Language.Parser]::ParseFile('{path}', [ref]$null, [ref]$null)\n"
    "$all = $ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }}, $true)\n"
    "foreach ($f in $all) {{ if (@({names}) -contains $f.Name) {{ . ([scriptblock]::Create($f.Extent.Text)) }} }}\n"
)


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class JointsTest(unittest.TestCase):
    def test_password_lines_from_stdin_are_utf8(self) -> None:
        body = "Read-PasswordLine '-'; Read-PasswordLine '-'"
        self.assertEqual(run_ps(body, stdin="口令一 é\n第二行\n"), ["口令一 é", "第二行"])

    def test_login_check_before_install(self) -> None:
        load = LOAD_FUNCTIONS.format(
            path=ROOT / "installer/check-logins.ps1", names="'Read-Accounts', 'Get-LoginPeriod', 'Test-Login', 'Test-Logins'"
        )
        accounts = [
            {"acc": "801", "operator": "op001", "password": "口令 1"},
            {"acc": "802", "operator": "op002", "password": "x", "year": 2020},
            {"acc": "803", "operator": "op002", "password": "x"},
        ]
        with tempfile.TemporaryDirectory() as folder:
            settings = Path(folder, "push.json")
            settings.write_text(json.dumps({"accounts": accounts}), encoding="utf-8")
            body = load + (
                "Initialize-ScriptResult 'check-logins' ''\n"
                f"$SettingsFile = '{settings}'; $BridgeRoot = '/b'; $script:Calls = @()\n"
                "function Invoke-Captured($Exe, $Arguments, $InputText) {\n"
                "  $script:Calls += (($Arguments -join ' ') + '|' + $InputText)\n"
                "  $out = switch ($Arguments[4]) { '801' { '{\"ok\":true}' } '802' { '{\"ok\":false,\"message\":\"口令不正确\"}' } default { '' } }\n"
                "  [pscustomobject]@{ Code = 3; Out = $out; Err = '' } }\n"
                "Test-Logins\n"
                "$script:Result['failed'] | ForEach-Object { $_.acc + $_.message }\n"
                "$script:Calls[0].EndsWith('|口令 1' + \"`n\"); $script:Calls[0].Contains('口令 1') -and -not $script:Calls[0].Split('|')[0].Contains('口令')\n"
                "$script:Calls[1].Split('|')[0]"
            )
            got = run_ps(body)
        self.assertEqual(got[:4], ["802口令不正确", "803没有返回结果，退出码 3", True, True])
        self.assertEqual(got[4], "--login-check --root /b --acc 802 --year 2020 --operator op002 --date 2020-12-31 --json")

    def test_connection_file(self) -> None:
        load = LOAD_FUNCTIONS.format(
            path=ROOT / "installer/read-connection.ps1", names="'Assert-CodeList', 'Read-Document', 'Read-Password', 'Assert-Connection', 'Read-Connection'"
        )
        document = {
            "format": "u8co-connect", "version": 1, "bridge_url": "http://192.0.2.10:18089/u8co/", "secret": "0" * 64,
            "accounts": ["801"], "read_only_accounts": ["801"],
        }
        changes = [{}, {"bridge_url": "http://192.0.2.10:99999/u8co"}, {"secret": "x"}, {"accounts": ["８０１"]}, {"read_only_accounts": ["802"]},
                   {"accounts": [801], "read_only_accounts": []}, {"accounts": "801"}, {"read_only_accounts": [None]}]
        with tempfile.TemporaryDirectory() as folder:
            for index, change in enumerate(changes):
                Path(folder, f"{index}.json").write_text(json.dumps(document | change), encoding="utf-8")
            Path(folder, "pass").write_text("口令\n", encoding="utf-8")
            Path(folder, "empty").write_text("\n", encoding="utf-8")
            body = (
                f". '{ROOT / 'api/windows/ConnectionFile.ps1'}'\n" + load
                + f"Initialize-ScriptResult 'x' ''\n$MaxBytes = 65536; $SecretFile = '{folder}/out'\n"
                + f"function Get-Outcome($Name, $Pass) {{ $Path = '{folder}/' + $Name; $PasswordFile = $Pass; "
                + "try { Read-Connection; 'ok' } catch { 'no' } }\n"
                + "foreach ($i in 0..7) { Get-Outcome \"$i.json\" '' }\n"
                + f"Get-Outcome '0.json' '{folder}/pass'; Get-Outcome '0.json' '{folder}/empty'; $script:Result['bridge_url']"
            )
            self.assertEqual(run_ps(body), ["ok", *["no"] * 8, "ok", "http://192.0.2.10:18089/u8co"])

    def test_kept_settings_are_checked_on_an_upgrade(self) -> None:
        load = LOAD_FUNCTIONS.format(path=ROOT / "api/windows/install-api.ps1", names="'Assert-KeptSettings', 'Get-InstallSecretPath', 'Test-InstallParams', 'Read-BridgeSecret', 'Test-TlsGiven'")
        with tempfile.TemporaryDirectory() as folder:
            body = load + (
                f"function Get-RuntimePath($Name) {{ Join-Path '{folder}' $Name }}\n"
                "function Assert-ApiService { $true }\nfunction Test-ApiInstalled { $true }\nfunction Assert-InstallParams { }\n"
                "function Test-PayloadPresent { }\nfunction Assert-ApiTree { }\nfunction Find-OwnRule { }\n"
                "function Invoke-ApiHost($App, $Arguments) { $script:Asked = $Arguments -join ' '; [pscustomobject]@{ Code = $script:Code; Err = 'port' } }\n"
                "function Get-Outcome { try { Test-InstallParams; 'ok' } catch { $_.Exception.Message } }\n"
                "[void][System.IO.Directory]::CreateDirectory((Get-RuntimePath 'config')); [System.IO.File]::WriteAllText((Get-RuntimePath 'other.hex'), 's')\n"
                f"[System.IO.File]::WriteAllText((Get-RuntimePath 'config\\api.env'), 'U8CO_BRIDGE_SECRET_FILE={folder}/other.hex')\n"
                "$ServiceName = 'x'; $TlsCertFile = ''; $TlsPfx = ''; $BridgeSecretFile = ''; $BridgeUrl = 'u'; $BridgeLater = $false; $script:Code = 1\n"
                "Get-Outcome\nforeach ($n in 'app/runtime', 'logs', 'config', 'keys') { [void][System.IO.Directory]::CreateDirectory((Get-RuntimePath $n)) }\n"
                "foreach ($n in 'app\\u8co-api-service.exe', 'app\\runtime\\python.exe') { [System.IO.File]::WriteAllText((Get-RuntimePath $n), '') }\n"
                "Get-Outcome\nforeach ($n in 'config\\u8co-trust.json', 'keys\\caller-keys.json') { [System.IO.File]::WriteAllText((Get-RuntimePath $n), '') }\n"
                "Get-Outcome; $script:Asked\n$TlsPfx = 'new'; Get-Outcome; $script:Asked\n$script:Code = 0; $TlsPfx = ''; Get-Outcome\n"
                "$BridgeSecretFile = '/none'; Get-Outcome\n"
                f"$BridgeSecretFile = ''; $BridgeUrl = ''; $script:BridgeRoot = '{folder}'\n"
                "function Assert-UnderRoot($Root, $Path) { $Path }\n(Get-Outcome) -like '密钥文件不存在*secret.hex'\n$BridgeLater = $true; Get-Outcome"
            )
            asked = "--check-config --service-name x"
            broken, missing = "现有配置检查失败：port", "密钥文件不存在：/none"
            self.assertEqual(run_ps(body), ["ok", "ok", broken, asked, broken, asked + " --skip-tls", "ok", missing, True, "ok"])

    def test_update_uses_the_configured_secret_file(self) -> None:
        load = LOAD_FUNCTIONS.format(path=ROOT / "api/windows/install-api.ps1", names="'Install-Api', 'Get-InstallSecretPath'")
        with tempfile.TemporaryDirectory() as folder:
            (Path(folder) / "config").mkdir()
            (Path(folder) / "config/api.env").write_text(f"U8CO_BRIDGE_SECRET_FILE={folder}/config/other.hex\n", encoding="utf-8")
            body = load + (
                f"$script:RuntimeRoot = '{folder}'\nfunction Get-RuntimePath($Name) {{ (Join-Path '{folder}' $Name).Replace('\\', '/') }}\n"
                "function Assert-UnderRoot($Root, $Path) { if (-not $Path.StartsWith($Root)) { throw 'outside' }; $Path.Replace('\\', '/') }\n"
                "function Assert-ApiService { $true }\nfunction Assert-InstallParams { }\nfunction Write-Rollback { }\nfunction Assert-ApiTree { }\nfunction Find-OwnRule { }\n"
                "function Get-PayloadDir { 'p' }\nfunction Read-PayloadVersion { '1' }\nfunction Assert-KeptSettings { }\nfunction Clear-OldApp { }\nfunction Write-Host { }\n"
                "function Read-BridgeSecret { $script:Secret }\nfunction Stop-ApiService { $script:Steps += 'stop,'; $true }\nfunction Write-InstallResult { }\n"
                "function Update-Api($Source, $New, $Secret) { Copy-BridgeSecret $script:SecretPath $Secret ' API ' }\n"
                "function Get-Outcome { $script:Steps = ''; try { Install-Api; $script:Steps + 'ok' } catch { $script:Steps + $_.Exception.Message } }\n"
                "$ServiceName = 'x'; $TlsPfxPasswordFile = ''; $script:Secret = ''\n(Get-Outcome) -like '没有保存过桥的共享密钥*other.hex*'\n"
                "$script:Secret = 'b' * 64; Get-Outcome; @($script:SavedFiles | ForEach-Object { $_.Path })[-1]\n$script:Secret = ''; Get-Outcome\n"
                "[System.IO.File]::WriteAllText((Get-RuntimePath 'config\\api.env'), 'U8CO_BRIDGE_SECRET_FILE=/elsewhere/none.hex'); $script:Secret = 'b' * 64; Get-Outcome\n"
                "[System.IO.File]::WriteAllText((Get-RuntimePath 'config\\api.env'), 'U8CO_BRIDGE_SECRET_FILE='); (Get-Outcome) -like 'api.env 没有写*'"
            )
            self.assertEqual(run_ps(body), [True, "stop,ok", f"{folder}/config/other.hex", "stop,ok", "outside", True])
            self.assertEqual([path.name for path in sorted((Path(folder) / "config").iterdir())], ["api.env", "other.hex"])

    def test_side_not_installed(self) -> None:
        body = (
            "function Get-DefaultRuntimeRoot { 'C:\\data\\u8co' }\n"
            "function Get-DefaultApiRoot { 'C:\\data\\api' }\n"
            "function Resolve-DriveDir([string]$Path, [string]$Name) { $Path }\n"
            "function Initialize-Staging($Dir, $Root, $U8) { $script:RuntimeRoot = $Root }\n"
            "function Initialize-BridgeStaging { throw 'bridge' }\n"
            "Initialize-ApiRoot 'x' 'none' 'none' 'y' $false\n"
            "$script:RuntimeRoot; $script:BridgeRoot; Test-ApiInstalled"
        )
        self.assertEqual(run_ps(body), ["C:\\data\\api", "", False])

    def test_bridge_uninstall_keeps_urlacl_without_config(self) -> None:
        load = LOAD_FUNCTIONS.format(path=ROOT / "co/bridge/uninstall.ps1", names="'Read-Prefix', 'Uninstall-Bridge'")
        with tempfile.TemporaryDirectory() as folder:
            body = load + (
                f"function Get-RuntimePath($Name) {{ Join-Path '{folder}' $Name }}\n"
                "function Assert-BridgeService { $false }\n"
                "function Remove-BridgeService { }\nfunction Remove-BridgeFile { }\n"
                "function Remove-RuleOnUninstall { }\nfunction Write-Kept { }\n"
                "function Write-Warn { }\nfunction Write-Host { }\n"
                "function Remove-UrlAcl($Prefix) { $script:Removed += $Prefix }\n"
                "$script:Result = @{}; $script:Removed = ''; $Port = 18089\n"
                "$PortGiven = $false; Uninstall-Bridge; $script:Removed\n"
                "$PortGiven = $true; Uninstall-Bridge; $script:Removed"
            )
            self.assertEqual(run_ps(body), ["", "http://+:18089/u8co/"])


if __name__ == "__main__":
    unittest.main()
