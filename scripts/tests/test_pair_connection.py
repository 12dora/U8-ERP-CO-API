"""授权码签发脚本（pair-connection.ps1）与共享连接库（ConnectionCommon.ps1）的测试。

使用 Linux 上的 pwsh 与真实的 HttpListener 测试授权码格式、领取协议、前置检查、事件输出与边界情况。
"""

from __future__ import annotations

import hashlib
import hmac
import http.client
import importlib.util
import ipaddress
import json
import socket
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import urllib.error
import urllib.request
from pathlib import Path

from ps_support import ROOT, find_pwsh, run_ps

PAIR_SCRIPT = ROOT / "api/windows/pair-connection.ps1"
EXPORT_SCRIPT = ROOT / "api/windows/export-connection.ps1"
CONN_FILE_SCRIPT = ROOT / "api/windows/ConnectionFile.ps1"
CONN_COMMON_SCRIPT = ROOT / "api/windows/ConnectionCommon.ps1"

# 两种语言共用的测试向量（api/tests/connection_vectors.json，键 pair）。
VECTORS = json.loads((ROOT / "api/tests/connection_vectors.json").read_text(encoding="utf-8"))["pair"]
VECTOR_CODE = VECTORS["code"]
VECTOR_SHOWN = "-".join(VECTOR_CODE[i : i + 4] for i in range(0, len(VECTOR_CODE), 4))
ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
SECRET_HEX = "0123456789abcdef" * 4

_LOAD_FUNCS = """
. '{conn_file}'
. '{conn_common}'
$t = $null; $e = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile('{pair_script}', [ref]$t, [ref]$e)
foreach ($f in $ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }}, $false)) {{
    . ([scriptblock]::Create($f.Extent.Text))
}}
$script:PairMaxBodyBytes = 1024
$script:PairBodyTimeoutMs = 5000
""".format(conn_file=CONN_FILE_SCRIPT, conn_common=CONN_COMMON_SCRIPT, pair_script=PAIR_SCRIPT)


def b32(data: bytes) -> str:
    """Crockford Base32，高位在前，末位补零。"""
    bits = len(data) * 8
    count = (bits + 4) // 5
    value = int.from_bytes(data, "big") << (count * 5 - bits)
    return "".join(ALPHABET[(value >> (5 * (count - 1 - i))) & 31] for i in range(count))


def make_auth_code(host: str, port: int, secret: bytes) -> str:
    """授权码参考实现（DESIGN.md 第 1 节）。"""
    try:
        ip = ipaddress.ip_address(host)
        kind, raw = (1 if ip.version == 4 else 2), ip.packed
    except ValueError:
        kind, raw = 3, host.encode("ascii")
    body = bytes([kind]) + port.to_bytes(2, "big") + raw + secret
    full = b32(body + hashlib.sha256(b"u8co-auth/v1" + body).digest()[:3])
    return "-".join(full[i : i + 4] for i in range(0, len(full), 4))


def decode_auth_code(text: str) -> tuple[str, int, bytes]:
    """解出 (主机, 端口, 口令字节)，同时核对校验值。"""
    clean = normalize_pair_code(text)
    value = 0
    for ch in clean:
        value = value * 32 + ALPHABET.index(ch)
    size = len(clean) * 5 // 8
    data = (value >> (len(clean) * 5 - size * 8)).to_bytes(size, "big")
    body, check = data[:-3], data[-3:]
    assert check == hashlib.sha256(b"u8co-auth/v1" + body).digest()[:3]
    raw = body[3:-10]
    host = str(ipaddress.ip_address(raw)) if body[0] in (1, 2) else raw.decode("ascii")
    return host, int.from_bytes(body[1:3], "big"), body[-10:]


def secret_of(code: str) -> bytes:
    value = 0
    for ch in code:
        value = value * 32 + ALPHABET.index(ch)
    return value.to_bytes(len(code) * 5 // 8, "big")


def normalize_pair_code(raw: str) -> str:
    """规范化授权码或口令：大写，去掉 - 与空白，O 按 0、I 与 L 按 1。"""
    text = "".join(ch for ch in raw.upper() if not ch.isspace() and ch != "-")
    return text.replace("O", "0").replace("I", "1").replace("L", "1")


def compute_pair_proof(code_shown: str, iterations: int = 600_000) -> str:
    """计算领取校验值。"""
    code = normalize_pair_code(code_shown).encode("ascii")
    key = hashlib.pbkdf2_hmac("sha256", code, b"u8co-pair/v1", iterations, 32)
    return hmac.new(key, b"u8co-pair/claim", hashlib.sha256).hexdigest()


def free_port(host: str = "127.0.0.1") -> int:
    family = socket.AF_INET6 if ":" in host else socket.AF_INET
    with socket.socket(family, socket.SOCK_STREAM) as sock:
        sock.bind((host, 0))
        return sock.getsockname()[1]


def claim_http(
    url: str,
    body: bytes,
    content_type: str = "application/json",
    method: str = "POST",
) -> tuple[int, bytes]:
    """按协议规范直连（无代理、不跟随重定向、上限 64 KiB、超时 30 秒）。"""
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), _NoRedirect())
    headers = {"Content-Type": content_type} if content_type else {}
    req = urllib.request.Request(url, data=body if method == "POST" else None, headers=headers, method=method)
    try:
        with opener.open(req, timeout=30) as resp:
            return resp.status, resp.read(65537)
    except urllib.error.HTTPError as err:
        with err:
            return err.code, err.read(65537)


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def start_ps_server(setup_body: str, timeout: float = 15.0) -> tuple[subprocess.Popen[str], dict]:
    """在子进程中启动 pwsh 授权服务，等到 stdout 出现 READY 行后返回进程和 JSON 载荷。"""
    script = (
        "$ErrorActionPreference = 'Stop'\n"
        "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n"
        f". '{ROOT / 'co/SafePath.ps1'}'\n"
        f". '{ROOT / 'co/InstallCommon.ps1'}'\n"
        + _LOAD_FUNCS
        + "\n"
        + setup_body
    )
    proc = subprocess.Popen(
        [find_pwsh(), "-NoProfile", "-NonInteractive", "-Command", script],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        encoding="utf-8",
    )
    ready_line = _readline_with_timeout(proc, timeout)
    if not ready_line.startswith("READY:"):
        err = proc.stderr.read() if proc.stderr else ""
        _kill_proc(proc)
        raise AssertionError(f"服务未就绪: stdout={ready_line!r} stderr={err!r}")
    return proc, json.loads(ready_line.removeprefix("READY:"))


def _kill_proc(proc: subprocess.Popen[str]) -> None:
    if proc.poll() is None:
        proc.kill()
    try:
        proc.wait(timeout=5)
    finally:
        for stream in (proc.stdout, proc.stderr):
            if stream is not None and not stream.closed:
                stream.close()


def _readline_with_timeout(proc: subprocess.Popen[str], timeout: float) -> str:
    box: list[str] = []

    def reader() -> None:
        assert proc.stdout is not None
        box.append(proc.stdout.readline().strip())

    thread = threading.Thread(target=reader, daemon=True)
    thread.start()
    thread.join(timeout)
    if thread.is_alive():
        proc.kill()
        raise AssertionError("等待 pwsh 服务器就绪超时")
    return box[0] if box else ""


def finish_proc(proc: subprocess.Popen[str], timeout: float = 15.0) -> tuple[int, list[str], str]:
    out, err = proc.communicate(timeout=timeout)
    lines = [line for line in out.splitlines() if line.strip()]
    return proc.returncode, lines, err


def make_bridge_dir(folder: Path, prefix: str = "http://+:18089/u8co/", clients: list[str] | None = None) -> Path:
    """构造测试用桥运行目录（config.json 与 secret.hex）。"""
    cfg = {
        "listenPrefix": prefix,
        "u8Server": "192.0.2.5",
        "allowedAccounts": ["801", "802"],
        "readOnlyAccounts": ["802"],
        "allowedClients": clients if clients is not None else ["127.0.0.1"],
    }
    (folder / "config.json").write_text(json.dumps(cfg), encoding="utf-8")
    (folder / "secret.hex").write_text(SECRET_HEX + "\n", encoding="utf-8")
    return folder


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class PairProtocolUnitTest(unittest.TestCase):
    def test_shared_vector_proof_and_constant_time_check(self) -> None:
        expected = compute_pair_proof(VECTOR_SHOWN)
        wrong = ("0" if expected[0] != "0" else "1") + expected[1:]
        body = _LOAD_FUNCS + f"""
$p = Get-PairProof '{VECTOR_SHOWN}'
$p
Test-PairProof $p '{expected}'
Test-PairProof '{wrong}' '{expected}'
Test-PairProof $p.ToUpperInvariant() '{expected}'
Test-PairProof 'short' '{expected}'
"""
        got = run_ps(body)
        self.assertEqual(got, [expected, True, False, False, False])
        self.assertEqual(expected, VECTORS["proof"])

    def test_pair_prefix_derivation_all_forms(self) -> None:
        cases = [
            ("http://+:18089/u8co/", "http://+:18089/u8co-pair/"),
            ("http://*:18089/u8co/", "http://*:18089/u8co-pair/"),
            ("http://192.0.2.10:18089/u8co/", "http://192.0.2.10:18089/u8co-pair/"),
            ("http://0.0.0.0:18089/u8co/", "http://0.0.0.0:18089/u8co-pair/"),
            ("http://[2001:db8::10]:18089/u8co/", "http://[2001:db8::10]:18089/u8co-pair/"),
            ("http://[::]:18089/u8co/", "http://[::]:18089/u8co-pair/"),
            ("http://bridge.example.com:8080/u8co/", "http://bridge.example.com:8080/u8co-pair/"),
        ]
        bad = [
            "https://+:18089/u8co/",
            "http://+:0/u8co/",
            "http://+:70000/u8co/",
            "http://+:18089/other/",
            "http://[192.0.2.10]:18089/u8co/",
            "",
        ]
        lines = [f"ConvertTo-PairPrefix '{src}'" for src, _ in cases]
        lines += [f"try {{ ConvertTo-PairPrefix '{src}' }} catch {{ 'bad' }}" for src in bad]
        got = run_ps(_LOAD_FUNCS + "\n".join(lines))
        self.assertEqual(got, [want for _, want in cases] + ["bad"] * len(bad))

    def test_ipv4_mapped_and_loopback(self) -> None:
        body = _LOAD_FUNCS + """
ConvertTo-NormalizedIp ([System.Net.IPAddress]::Parse('::ffff:192.0.2.20'))
ConvertTo-NormalizedIp ([System.Net.IPAddress]::Parse('::ffff:c000:214'))
ConvertTo-NormalizedIp ([System.Net.IPAddress]::Parse('2001:db8::20'))
Test-LoopbackListenHost '127.0.0.1'
Test-LoopbackListenHost '127.0.1.1'
Test-LoopbackListenHost 'LOCALHOST'
Test-LoopbackListenHost '[::1]'
Test-LoopbackListenHost '+'
Test-LoopbackListenHost '192.0.2.10'
"""
        self.assertEqual(
            run_ps(body),
            ["192.0.2.20", "192.0.2.20", "2001:db8::20", True, True, True, True, False, False],
        )

    def test_script_never_uses_transcript_logging(self) -> None:
        # 检查 AST 实际调用的命令名，确认不会把授权码写入任何转录日志。
        body = f"""
$t = $null; $e = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile('{PAIR_SCRIPT}', [ref]$t, [ref]$e)
$cmds = @($ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.CommandAst] }}, $true) | ForEach-Object {{ $_.GetCommandName() }})
foreach ($forbidden in 'Start-Transcript', 'Invoke-LoggedScript', 'Open-ScriptLog') {{
    $cmds -contains $forbidden
}}
"""
        self.assertEqual(run_ps(body), [False, False, False])

    def test_peer_check_all_states_and_ipv4_mapped_request(self) -> None:
        body = _LOAD_FUNCS + """
$peers = @(
    [pscustomobject]@{ address = '192.0.2.21'; last_contact = '2026-01-15T08:00:00Z'; last_accepted = $null; problem = [pscustomobject]@{ kind = 'signature'; time = '2026-01-15T08:00:00Z'; skew = $null } },
    [pscustomobject]@{ address = '192.0.2.22'; last_contact = '2026-01-15T08:00:00Z'; last_accepted = '2026-01-15T07:50:00Z'; problem = [pscustomobject]@{ kind = 'clock'; time = '2026-01-15T08:00:00Z'; skew = -240 } },
    [pscustomobject]@{ address = '192.0.2.23'; last_contact = '2026-01-15T08:05:00Z'; last_accepted = '2026-01-15T08:05:00Z'; client = 'u8co-api/0.2.0'; problem = [pscustomobject]@{ kind = 'address'; time = '2026-01-15T08:00:00Z'; skew = $null } },
    [pscustomobject]@{ address = '192.0.2.24'; last_contact = '2026-01-15T08:00:00Z'; last_accepted = $null; problem = $null },
    [pscustomobject]@{ address = '192.0.2.25'; last_contact = $null; last_accepted = $null; problem = $null },
    [pscustomobject]@{ address = '192.0.2.26'; last_contact = '2026-01-15T08:10:00Z'; last_accepted = '2026-01-15T08:05:00Z'; client = $null; problem = [pscustomobject]@{ kind = 'replay'; time = '2026-01-15T08:10:00Z'; skew = $null } },
    [pscustomobject]@{ address = '192.0.2.27'; last_contact = '2026-01-15T08:10:00Z'; last_accepted = $null; problem = [pscustomobject]@{ kind = 'replay'; time = '2026-01-15T08:10:00Z'; skew = $null } }
)
$t00 = [DateTimeOffset]::Parse('2026-01-15T08:00:00Z').ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
$t05 = [DateTimeOffset]::Parse('2026-01-15T08:05:00Z').ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
$t00
$t05
foreach ($ip in '192.0.2.21', '192.0.2.22', '192.0.2.23', '192.0.2.24', '192.0.2.25', '192.0.2.26', '192.0.2.27') {
    $r = Get-PeerCheckResult $peers $ip
    if ($null -eq $r) { 'null' } else { $r.Level + ':' + $r.Text }
}
$null -eq (Get-PeerCheckResult $peers '192.0.2.99')
$fakeReq = [pscustomobject]@{ RemoteEndPoint = [System.Net.IPEndPoint]::new([System.Net.IPAddress]::Parse('::ffff:192.0.2.20'), 51234) }
Get-RequestClientIp $fakeReq
"""
        got = run_ps(body)
        t00, t05 = got[0], got[1]
        self.assertEqual(got[2], f"warn:最近一次请求被拒绝（{t00}）：连接密钥不一致")
        self.assertEqual(got[3], f"warn:最近一次请求被拒绝（{t00}）：时间偏差 240 秒")
        self.assertEqual(got[4], f"ok:最近一次通过请求：{t05}（u8co-api/0.2.0）")
        self.assertEqual(got[5], "null")
        self.assertEqual(got[6], "null")
        self.assertEqual(got[7], f"ok:最近一次通过请求：{t05}")
        self.assertEqual(got[8], "null")
        self.assertEqual(got[9:], [True, "192.0.2.20"])


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class PairServerLiveTest(unittest.TestCase):
    def _server_body(self, port: int, client_ip: str = "127.0.0.1", seconds: int = 15, extra: str = "") -> str:
        prefix = f"http://127.0.0.1:{port}/u8co-pair/"
        return f"""
$code = '{VECTOR_CODE}'
$conn = @{{
    bridge_url = 'http://192.0.2.10:18089/u8co'; secret = '{SECRET_HEX}'
    accounts = @('801', '802'); read_only_accounts = @('802')
    bridge_version = '0.2.0'; created_at = '2026-01-01T00:00:00Z'
}}
$doc = [System.Text.Encoding]::UTF8.GetBytes((ConvertTo-ConnectionContent $conn $code))
$state = [pscustomobject]@{{
    ClientIp = '{client_ip}'; ExpectedProof = (Get-PairProof $code)
    DocumentBytes = $doc; MaxBodyBytes = 1024; BodyTimeoutMs = 5000
}}
{extra}
$ok = Start-PairServer '{prefix}' $state {seconds} {{
    Write-PairStdout ('READY:' + (ConvertTo-AsciiJson @{{ port = {port} }}))
}}
Write-PairStdout ('DONE:' + $ok)
"""

    def test_claim_protocol_right_wrong_code_invalid_and_single_use(self) -> None:
        port = free_port()
        proc, _ = start_ps_server(self._server_body(port))
        self.addCleanup(_kill_proc, proc)
        url = f"http://127.0.0.1:{port}/u8co-pair/v1/claim"

        # 错误路径、方法、Content-Type、畸形 JSON、版本号错误、超长请求体 -> 400 invalid。
        st, raw = claim_http(f"http://127.0.0.1:{port}/u8co-pair/v1/other", b"{}")
        self.assertEqual((st, json.loads(raw)["error"]["code"]), (400, "invalid"))
        st, raw = claim_http(url, b"", method="GET")
        self.assertEqual((st, json.loads(raw)["error"]["code"]), (400, "invalid"))
        st, raw = claim_http(url, b'{"version":1,"proof":"' + b"0" * 64 + b'"}', content_type="text/plain")
        self.assertEqual((st, json.loads(raw)["error"]["code"]), (400, "invalid"))
        st, raw = claim_http(url, b'{"version":2,"proof":"' + b"0" * 64 + b'"}')
        self.assertEqual((st, json.loads(raw)["error"]["code"]), (400, "invalid"))
        st, raw = claim_http(url, b'{"version":1,"proof":"' + b"a" * 1100 + b'"}')
        self.assertEqual((st, json.loads(raw)["error"]["code"]), (400, "invalid"))

        # 错误口令 -> 403 wrong_code，且服务保持等待。
        bad_proof = compute_pair_proof("0000-0000-0000-0000")
        st, raw = claim_http(url, json.dumps({"version": 1, "proof": bad_proof}).encode())
        self.assertEqual((st, json.loads(raw)["error"]["code"]), (403, "wrong_code"))

        # 正确口令 -> 200 加密连接文档，随后服务关闭（单次有效）。
        good_proof = compute_pair_proof(VECTOR_SHOWN)
        st, raw = claim_http(url, json.dumps({"version": 1, "proof": good_proof}).encode())
        self.assertEqual(st, 200)
        rc, lines, err = finish_proc(proc)
        self.assertEqual(rc, 0, err)
        self.assertEqual(lines, ["DONE:True"])

        # 第二次请求已被拒绝（单次使用）。
        with self.assertRaises(urllib.error.URLError):
            claim_http(url, json.dumps({"version": 1, "proof": good_proof}).encode())

        # 用 PowerShell 与 Python 分别核对解密内容。
        self._assert_decrypts(raw, VECTOR_CODE)

    def _assert_decrypts(self, raw: bytes, code: str) -> None:
        envelope = json.loads(raw.decode("utf-8"))
        self.assertEqual(envelope["format"], "u8co-connect")
        self.assertEqual(envelope["version"], 1)
        self.assertIn("encryption", envelope)
        # 始终验证 PowerShell 侧可解开；装有 api 依赖时直接用 u8co_api.connect_file.loads 验证。
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder, "doc.json")
            path.write_bytes(raw)
            body = (
                f". '{CONN_FILE_SCRIPT}'\n"
                f"$env = Get-Content -LiteralPath '{path}' -Raw -Encoding UTF8 | ConvertFrom-Json\n"
                f"Unprotect-ConnectionText $env '{code}'"
            )
            plain = json.loads(run_ps(body)[0])
            self.assertEqual(plain["secret"], SECRET_HEX)
            self.assertEqual(plain["accounts"], ["801", "802"])
            self.assertEqual(plain["read_only_accounts"], ["802"])
        if importlib.util.find_spec("cryptography"):
            sys.path.insert(0, str(ROOT / "api"))
            from u8co_api import sealed_file

            kind = sealed_file.Kind("u8co-connect", "连接文件", ValueError)
            opened = json.loads(sealed_file.open_sealed(kind, envelope, code).decode("utf-8"))
            self.assertEqual(opened["secret"], SECRET_HEX)
        if importlib.util.find_spec("pydantic") and importlib.util.find_spec("cryptography"):
            sys.path.insert(0, str(ROOT / "api"))
            from u8co_api import connect_file

            loaded = connect_file.loads(raw, code)
            self.assertEqual(loaded.secret, SECRET_HEX)
            self.assertEqual(loaded.accounts, ("801", "802"))
            self.assertEqual(loaded.read_only_accounts, ("802",))
            self.assertEqual(loaded.bridge_version, "0.2.0")

    @unittest.skipUnless(
        importlib.util.find_spec("pydantic") and importlib.util.find_spec("cryptography"),
        "需要 api 依赖（u8co_api.connect_file.loads）",
    )
    def test_python_client_decrypts_with_connect_file_loads(self) -> None:
        sys.path.insert(0, str(ROOT / "api"))
        from u8co_api import connect_file

        port = free_port()
        proc, _ = start_ps_server(self._server_body(port))
        self.addCleanup(_kill_proc, proc)
        url = f"http://127.0.0.1:{port}/u8co-pair/v1/claim"
        st, raw = claim_http(url, json.dumps({"version": 1, "proof": compute_pair_proof(VECTOR_SHOWN)}).encode())
        self.assertEqual(st, 200)
        loaded = connect_file.loads(raw, normalize_pair_code(VECTOR_SHOWN))
        self.assertEqual(loaded.bridge_url, "http://192.0.2.10:18089/u8co")
        self.assertEqual(loaded.secret, SECRET_HEX)
        self.assertEqual(loaded.accounts, ("801", "802"))
        self.assertEqual(loaded.read_only_accounts, ("802",))
        self.assertEqual(loaded.bridge_version, "0.2.0")
        rc, lines, err = finish_proc(proc)
        self.assertEqual((rc, lines), (0, ["DONE:True"]), err)

    def test_wrong_address_rejected_and_server_stays_alive(self) -> None:
        port = free_port()
        proc, _ = start_ps_server(self._server_body(port, client_ip="192.0.2.20", seconds=2))
        self.addCleanup(_kill_proc, proc)
        url = f"http://127.0.0.1:{port}/u8co-pair/v1/claim"
        proof = compute_pair_proof(VECTOR_SHOWN)
        st, raw = claim_http(url, json.dumps({"version": 1, "proof": proof}).encode())
        error = json.loads(raw)["error"]
        self.assertEqual((st, error["code"]), (403, "wrong_address"))
        self.assertEqual(error["address"], "127.0.0.1")
        # 未匹配目标 IP，最终自然过期退出。
        rc, lines, err = finish_proc(proc)
        self.assertEqual(rc, 0, err)
        self.assertEqual(lines, ["DONE:False"])

    def test_expiry_while_waiting_for_request(self) -> None:
        port = free_port()
        t0 = time.monotonic()
        proc, _ = start_ps_server(self._server_body(port, seconds=1))
        rc, lines, err = finish_proc(proc, timeout=10.0)
        elapsed = time.monotonic() - t0
        self.assertEqual(rc, 0, err)
        self.assertEqual(lines, ["DONE:False"])
        self.assertGreaterEqual(elapsed, 0.8)
        self.assertLess(elapsed, 8.0)

    def test_second_code_in_one_process_new_listener_old_code_refused(self) -> None:
        port = free_port()
        setup = f"""
function Read-BridgeConfig($RootPath) {{ return $null }}
function Add-BridgeClients($Dir, $Cfg, $Added, $Opt) {{ return @() }}
function Write-PairStdout([string]$Line) {{ [Console]::Out.WriteLine('READY:' + $Line); [Console]::Out.Flush() }}
$plan = [pscustomobject]@{{
    ClientIp = '127.0.0.1'; ScriptDir = '/'; Seconds = 2; AsJson = $true
    Endpoint = [pscustomobject]@{{ Host = '192.0.2.10'; Port = '18089'; Address = '192.0.2.10:18089'; Url = 'http://192.0.2.10:18089/u8co' }}
    Facts = [pscustomobject]@{{ Root = '/'; Secret = '{SECRET_HEX}'; Version = '0.2.0' }}
    Accounts = [pscustomobject]@{{ All = @('801', '802'); ReadOnly = @('802') }}
    PairPrefix = 'http://127.0.0.1:{port}/u8co-pair/'
}}
$first = Invoke-CodeIssue $plan
$second = Invoke-CodeIssue $plan
[Console]::Out.WriteLine('DONE:' + $first + ',' + $second)
"""
        proc, first = start_ps_server(setup)
        self.addCleanup(_kill_proc, proc)
        second = json.loads(_readline_with_timeout(proc, 20.0).removeprefix("READY:"))
        self.assertNotEqual(first["code"], second["code"])
        url = f"http://127.0.0.1:{port}/u8co-pair/v1/claim"
        old = b32(decode_auth_code(first["code"])[2])
        new = b32(decode_auth_code(second["code"])[2])
        st, raw = claim_http(url, json.dumps({"version": 1, "proof": compute_pair_proof(old)}).encode())
        self.assertEqual((st, json.loads(raw)["error"]["code"]), (403, "wrong_code"))
        st, raw = claim_http(url, json.dumps({"version": 1, "proof": compute_pair_proof(new)}).encode())
        self.assertEqual(st, 200)
        self._assert_decrypts(raw, new)
        rc, lines, err = finish_proc(proc)
        self.assertEqual((rc, lines), (0, ["DONE:False,True"]), err)

    def test_retry_after_broken_send(self) -> None:
        port = free_port()
        # 第一次 200 写响应流中途失败（写入部分字节后抛出 IOException），第二次重试成功。
        extra = """
$script:SendAttempt = 0
function Write-PairResponseStream($Response, [byte[]]$Bytes) {
    $script:SendAttempt += 1
    if ($script:SendAttempt -eq 1) {
        $Response.OutputStream.Write($Bytes, 0, 16)
        $Response.OutputStream.Flush()
        throw [System.IO.IOException]::new('broken pipe')
    }
    $Response.OutputStream.Write($Bytes, 0, $Bytes.Length)
    $Response.OutputStream.Flush()
    $Response.OutputStream.Close()
    $Response.Close()
}
"""
        proc, _ = start_ps_server(self._server_body(port, extra=extra))
        self.addCleanup(_kill_proc, proc)
        url = f"http://127.0.0.1:{port}/u8co-pair/v1/claim"
        payload = json.dumps({"version": 1, "proof": compute_pair_proof(VECTOR_SHOWN)}).encode()

        # 第一次发送中途中断（可能抛异常，也可能读到不完整正文），但服务仍保持等待。
        try:
            st1, raw1 = claim_http(url, payload)
            self.assertLess(len(raw1), 100)
            self.assertEqual(st1, 200)
        except (urllib.error.URLError, http.client.HTTPException, ConnectionError, OSError):
            pass

        # 服务仍在等待，同一客户端重试成功。
        st, raw = claim_http(url, payload)
        self.assertEqual(st, 200)
        self._assert_decrypts(raw, VECTOR_CODE)
        rc, lines, err = finish_proc(proc)
        self.assertEqual(rc, 0, err)
        self.assertEqual(lines, ["DONE:True"])

    def test_stuck_client_times_out_and_does_not_block(self) -> None:
        port = free_port()
        extra = "$state.BodyTimeoutMs = 400"
        proc, _ = start_ps_server(self._server_body(port, seconds=15, extra=extra))
        self.addCleanup(_kill_proc, proc)

        # 客户端 A 发送头后卡住不发正文。
        stuck = socket.create_connection(("127.0.0.1", port), timeout=5)
        self.addCleanup(stuck.close)
        stuck.sendall(
            b"POST /u8co-pair/v1/claim HTTP/1.1\r\n"
            b"Host: 127.0.0.1\r\n"
            b"Content-Type: application/json\r\n"
            b"Content-Length: 100\r\n\r\n"
        )
        time.sleep(0.1)

        # 客户端 B 随后发送合法请求，应在短超时后成功完成。
        url = f"http://127.0.0.1:{port}/u8co-pair/v1/claim"
        payload = json.dumps({"version": 1, "proof": compute_pair_proof(VECTOR_SHOWN)}).encode()
        t0 = time.monotonic()
        st, raw = claim_http(url, payload)
        self.assertEqual(st, 200)
        self.assertLess(time.monotonic() - t0, 5.0)
        self._assert_decrypts(raw, VECTOR_CODE)
        rc, lines, err = finish_proc(proc)
        self.assertEqual(rc, 0, err)
        self.assertEqual(lines, ["DONE:True"])

    def test_no_success_after_deadline(self) -> None:
        port = free_port()
        proc, _ = start_ps_server(self._server_body(port, seconds=1))
        self.addCleanup(_kill_proc, proc)
        payload = json.dumps({"version": 1, "proof": compute_pair_proof(VECTOR_SHOWN)}).encode()
        sock = socket.create_connection(("127.0.0.1", port), timeout=5)
        self.addCleanup(sock.close)
        # 在截止前发出请求头，但拖到截止后才发送正文，不得返回 200。
        header = (
            f"POST /u8co-pair/v1/claim HTTP/1.1\r\n"
            f"Host: 127.0.0.1:{port}\r\n"
            f"Content-Type: application/json\r\n"
            f"Content-Length: {len(payload)}\r\n\r\n"
        ).encode("ascii")
        sock.sendall(header)
        time.sleep(1.3)
        try:
            sock.sendall(payload)
            reply = sock.recv(1024)
        except OSError:
            reply = b""
        self.assertFalse(reply.startswith(b"HTTP/1.1 200"), f"过期后不应返回 200: {reply!r}")
        rc, lines, err = finish_proc(proc, timeout=10.0)
        self.assertEqual(rc, 0, err)
        self.assertEqual(lines, ["DONE:False"])

    def test_killed_process_releases_port_cleanly(self) -> None:
        port = free_port()
        proc, _ = start_ps_server(self._server_body(port, seconds=60))
        _kill_proc(proc)
        # 端口立即可重新绑定，无残留状态。
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            sock.bind(("127.0.0.1", port))


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class PairWorkflowAndExportTest(unittest.TestCase):
    def _mock_env(self, folder: Path, extra: str = "") -> str:
        return (
            _LOAD_FUNCS
            + f"""
$here = '{ROOT / 'api/windows'}'
$BridgeRoot = '{folder}'; $BridgeServiceName = 'u8co'; $Root = ''; $ServiceName = 'u8co-api'; $U8Home = ''
$ClientAddress = '192.0.2.20'; $BridgeHost = ''; $Accounts = @(); $Minutes = 10
$TestOnly = $false; $Json = $true
function Test-Elevated {{ return $true }}
function Assert-PowerShell64 {{ }}
function Assert-UnderRoot($RootPath, $Path) {{ return $Path }}
function Get-BridgeServiceStatus([string]$Name) {{ return 'Running' }}
function Get-LocalAddressTo([string]$Target) {{ return '192.0.2.10' }}
function Test-ClientPing([string]$Target) {{ return [pscustomobject]@{{ Ok = $false; Ms = 0 }} }}
function Get-BridgePeerReport([string]$RootPath) {{ return $null }}
$script:AddedCalls = 0
function Add-BridgeClients($Dir, $Cfg, $Added, $Opt) {{ $script:AddedCalls += 1; return @('127.0.0.1', '192.0.2.20') }}
$script:Emitted = New-Object System.Collections.Generic.List[string]
function Write-PairStdout([string]$Line) {{ $script:Emitted.Add($Line) }}
Initialize-ScriptResult 'pair-connection' $BridgeServiceName
"""
            + extra
        )

    def test_test_only_changes_nothing_and_emits_checks_and_peer_state(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_bridge_dir(Path(tmp), clients=["127.0.0.1", "192.0.2.20"])
            before = (folder / "config.json").read_bytes()
            extra = """
$TestOnly = $true
function Get-BridgePeerReport([string]$RootPath) {
    return , @([pscustomobject]@{
        address = '::ffff:192.0.2.20'; allowed = $true; client = 'u8co-api/0.2.0'
        last_contact = '2026-01-15T08:00:00Z'; last_accepted = '2026-01-15T08:00:00Z'; problem = $null
    })
}
Invoke-PairConnection
$script:Emitted.ToArray()
Write-ScriptResult $true
$script:AddedCalls
"""
            out = run_ps(self._mock_env(folder, extra))
            self.assertEqual((folder / "config.json").read_bytes(), before)
            self.assertEqual(out[-1], 0)
            events = [json.loads(line) for line in out[:-1]]
            checks = [ev for ev in events if ev.get("event") == "check"]
            self.assertEqual([c["level"] for c in checks], ["ok", "ok", "ok", "warn", "ok", "ok"])
            self.assertIn("u8co-api/0.2.0", checks[-1]["text"])
            final = events[-1]
            self.assertTrue(final["ok"])
            self.assertEqual(final["action"], "pair-connection")
            self.assertTrue(final["test_only"])
            self.assertEqual(final["address"], "192.0.2.10:18089")

    def test_normal_run_events_and_expiry_error_code(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_bridge_dir(Path(tmp), clients=["127.0.0.1"])
            extra = """
function Start-PairServer([string]$PairPrefix, $State, [int]$Seconds, [scriptblock]$OnReady) {
    & $OnReady
    return $script:SimPaired
}
$script:SimPaired = $true
Invoke-PairConnection
$script:Emitted.ToArray()
Write-ScriptResult $true
$script:AddedCalls
"""
            out = run_ps(self._mock_env(folder, extra))
            self.assertEqual(out[-1], 1)
            events = [json.loads(line) for line in out[:-1]]
            self.assertEqual([ev.get("event") for ev in events[:-1]], ["check", "check", "check", "check", "check", "waiting"])
            waiting = events[-2]
            self.assertEqual(waiting["address"], "192.0.2.10:18089")
            self.assertEqual(waiting["client"], "192.0.2.20")
            self.assertEqual(waiting["expires_in"], 600)
            self.assertEqual(set(waiting), {"event", "code", "address", "client", "expires_in"})
            self.assertEqual(decode_auth_code(waiting["code"])[:2], ("192.0.2.10", 18089))
            self.assertEqual(events[-1]["ok"], True)
            self.assertEqual(events[-1]["client"], "192.0.2.20")
            self.assertEqual(events[-1]["address"], "192.0.2.10:18089")

            # 超时返回 error.code = expired。
            extra_exp = extra.replace("$script:SimPaired = $true", "$script:SimPaired = $false").replace(
                "Invoke-PairConnection\n$script:Emitted.ToArray()\nWrite-ScriptResult $true",
                "try { Invoke-PairConnection; $script:Emitted.ToArray(); Write-ScriptResult $true } catch { $script:Emitted.ToArray(); Complete-Failure $_ $true }",
            )
            out_exp = run_ps(self._mock_env(folder, extra_exp))
            final_exp = json.loads(out_exp[-2])
            self.assertFalse(final_exp["ok"])
            self.assertEqual(final_exp["error"]["code"], "expired")

    def test_issued_code_matches_proof_and_second_code_differs(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_bridge_dir(Path(tmp), clients=["127.0.0.1"])
            extra = """
$script:Starts = 0; $script:Proofs = New-Object System.Collections.Generic.List[string]
$script:Secrets = New-Object System.Collections.Generic.List[string]
function Start-PairServer([string]$PairPrefix, $State, [int]$Seconds, [scriptblock]$OnReady) {
    $script:Starts += 1
    $script:Proofs.Add($State.ExpectedProof)
    $script:Secrets.Add($Plan.Facts.Secret)
    & $OnReady
    return $false
}
$script:Asks = 0
function Wait-Reissue([bool]$AsJson) {
    # 等待期间更换连接密钥：新授权码须使用新密钥。
    Set-Content -LiteralPath 'SECRET_FILE' -Value ('ab' * 32) -Encoding ascii
    $script:Asks += 1; return ($script:Asks -le 1)
}
try { Invoke-PairConnection } catch { $script:Emitted.ToArray(); Complete-Failure $_ $true }
$script:Starts
($script:Secrets -join ',')
($script:Proofs -join ',')
""".replace("SECRET_FILE", str(folder / "secret.hex"))
            out = run_ps(self._mock_env(folder, extra))
            starts, secrets, proofs = out[-3], out[-2].split(","), out[-1].split(",")
            self.assertEqual(secrets, [SECRET_HEX, "ab" * 32])
            events = [json.loads(line) for line in out if str(line).startswith("{")]
            waiting = [ev for ev in events if ev.get("event") == "waiting"]
            self.assertEqual(starts, 2)
            self.assertEqual(len(waiting), 2)
            self.assertNotEqual(waiting[0]["code"], waiting[1]["code"])
            self.assertEqual(events[-1]["error"]["code"], "expired")
            for ev, proof in zip(waiting, proofs, strict=True):
                _, _, secret = decode_auth_code(ev["code"])
                self.assertEqual(proof, compute_pair_proof(b32(secret)))
            self.assertNotEqual(proofs[0], proofs[1])

    def test_expiry_with_redirected_input_ends_without_asking(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_bridge_dir(Path(tmp), clients=["127.0.0.1"])
            extra = """
$Json = $false
$script:Starts = 0
function Start-PairServer([string]$PairPrefix, $State, [int]$Seconds, [scriptblock]$OnReady) { $script:Starts += 1; return $false }
try { Invoke-PairConnection } catch { Complete-Failure $_ $false }
$script:FailureCode
$script:Starts
[Console]::IsInputRedirected
"""
            out = run_ps(self._mock_env(folder, extra), stdin="")
            self.assertEqual(out, ["expired", 1, True])

    def test_failed_check_stops_before_modifying_access(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_bridge_dir(Path(tmp), prefix="http://127.0.0.1:18089/u8co/")
            extra = """
try { Invoke-PairConnection; $script:Emitted.ToArray(); Write-ScriptResult $true } catch { $script:Emitted.ToArray(); Complete-Failure $_ $true }
$script:AddedCalls
"""
            out = run_ps(self._mock_env(folder, extra))
            self.assertEqual(out[-1], 0)
            events = [json.loads(line) for line in out[:-1]]
            levels = [ev["level"] for ev in events if ev.get("event") == "check"]
            self.assertIn("fail", levels)
            self.assertFalse(events[-1]["ok"])
            self.assertEqual(events[-1]["error"]["code"], "check_failed")

    def test_listener_starts_before_access_change_and_stops_on_failure(self) -> None:
        port = free_port()
        with tempfile.TemporaryDirectory() as tmp:
            folder = make_bridge_dir(Path(tmp), prefix=f"http://127.0.0.1:{port}/u8co/", clients=["127.0.0.1"])
            # 1) 端口已被占用时，不得修改访问名单，也不输出 waiting 事件。
            blocker = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            self.addCleanup(blocker.close)
            blocker.bind(("127.0.0.1", port))
            blocker.listen(1)
            extra_busy = """
function Test-PairPrefixCheck([string]$Prefix, [bool]$AsJson) { return (Write-CheckEvent 'ok' 'ok' $AsJson) }
function Test-PairRouteCheck([string]$Prefix, [string]$HostOverride, [string]$ClientIp, [bool]$AsJson) {
    $ev = Write-CheckEvent 'ok' 'ok' $AsJson
    return [pscustomobject]@{ Event = $ev; Endpoint = [pscustomobject]@{ Host = '192.0.2.10'; Port = '18089'; Address = '192.0.2.10:18089'; Url = 'http://192.0.2.10:18089/u8co' } }
}
try { Invoke-PairConnection; $script:Emitted.ToArray(); Write-ScriptResult $true } catch { $script:Emitted.ToArray(); Complete-Failure $_ $true }
$script:AddedCalls
"""
            out_busy = run_ps(self._mock_env(folder, extra_busy))
            self.assertEqual(out_busy[-1], 0)
            events_busy = [json.loads(line) for line in out_busy[:-1]]
            self.assertNotIn("waiting", [ev.get("event") for ev in events_busy])
            self.assertFalse(events_busy[-1]["ok"])
            blocker.close()

            # 2) 修改访问名单失败时，停止监听（端口立即可重新绑定）且不输出 waiting 事件。
            extra_fail = extra_busy.replace(
                "try { Invoke-PairConnection",
                "function Add-BridgeClients($Dir, $Cfg, $Added, $Opt) { $script:AddedCalls += 1; Stop-Script 'failed' '模拟名单失败' }\ntry { Invoke-PairConnection",
            )
            out_fail = run_ps(self._mock_env(folder, extra_fail))
            self.assertEqual(out_fail[-1], 1)
            events_fail = [json.loads(line) for line in out_fail[:-1]]
            self.assertNotIn("waiting", [ev.get("event") for ev in events_fail])
            self.assertFalse(events_fail[-1]["ok"])
            self.assertIn("模拟名单失败", events_fail[-1]["error"]["message"])
            with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
                probe.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
                probe.bind(("127.0.0.1", port))

    def test_u8home_default_empty_and_forwarded_only_when_given(self) -> None:
        body = _LOAD_FUNCS + f"""
foreach ($file in '{PAIR_SCRIPT}', '{EXPORT_SCRIPT}') {{
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($file, [ref]$null, [ref]$null)
    $p = $ast.ParamBlock.Parameters | Where-Object {{ $_.Name.VariablePath.UserPath -eq 'U8Home' }}
    $p.DefaultValue.Value
}}
$script:LastArgs = ''
function Invoke-Captured($Exe, [string[]]$Arguments) {{
    $script:LastArgs = $Arguments -join ' '
    return [pscustomobject]@{{ Code = 0; Out = '{{"ok":true}}'; Err = '' }}
}}
$cfg = '{{"allowedClients":["127.0.0.1"]}}' | ConvertFrom-Json
$optEmpty = [pscustomobject]@{{ BridgeRoot = 'C:\\ProgramData\\U8Co\\u8co'; BridgeServiceName = 'u8co'; Root = ''; ServiceName = 'u8co-api'; U8Home = '' }}
[void](Add-BridgeClients '/dir' $cfg @('192.0.2.21') $optEmpty)
$script:LastArgs -like '*-U8Home*'
$optGiven = [pscustomobject]@{{ BridgeRoot = 'C:\\ProgramData\\U8Co\\u8co'; BridgeServiceName = 'u8co'; Root = ''; ServiceName = 'u8co-api'; U8Home = 'D:\\U8SOFT' }}
[void](Add-BridgeClients '/dir' $cfg @('192.0.2.21') $optGiven)
$script:LastArgs -like '*-U8Home D:\\U8SOFT*'
"""
        self.assertEqual(run_ps(body), ["", "", False, True])

    def test_add_bridge_clients_skips_set_access_when_already_allowed(self) -> None:
        body = _LOAD_FUNCS + """
$script:Invoked = 0
function Invoke-Captured($Exe, [string[]]$Arguments) {
    $script:Invoked += 1
    $script:LastArgs = $Arguments -join ' '
    return [pscustomobject]@{ Code = 0; Out = '{"ok":true}'; Err = '' }
}
$cfg = '{"allowedClients":["127.0.0.1","192.0.2.20"]}' | ConvertFrom-Json
$opt = [pscustomobject]@{ BridgeRoot = 'C:\\ProgramData\\U8Co\\u8co'; BridgeServiceName = 'u8co'; Root = ''; ServiceName = 'u8co-api'; U8Home = '' }
$r1 = @(Add-BridgeClients '/dir' $cfg @('192.0.2.20') $opt)
$script:Invoked
$r2 = @(Add-BridgeClients '/dir' $cfg @('192.0.2.21') $opt)
$script:Invoked
$r2 -join ','
$script:LastArgs -like '*-BridgeClients 127.0.0.1,192.0.2.20,192.0.2.21*'
"""
        self.assertEqual(run_ps(body), [0, 1, "127.0.0.1,192.0.2.20,192.0.2.21", True])

    def test_export_connection_uses_shared_helpers(self) -> None:
        for clients_in, client_arg in (
            (["127.0.0.1", "192.0.2.20"], "@('192.0.2.20')"),
            (["127.0.0.1"], "@()"),
        ):
            with tempfile.TemporaryDirectory() as tmp:
                folder = make_bridge_dir(Path(tmp), clients=clients_in)
                out_file = Path(tmp, "out.u8co-connect")
                body = f"""
. '{CONN_FILE_SCRIPT}'
. '{CONN_COMMON_SCRIPT}'
$ast = [System.Management.Automation.Language.Parser]::ParseFile('{EXPORT_SCRIPT}', [ref]$null, [ref]$null)
foreach ($f in $ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }}, $false)) {{
    . ([scriptblock]::Create($f.Extent.Text))
}}
$here = '{ROOT / 'api/windows'}'
$OutFile = '{out_file}'; $ClientAddress = {client_arg}; $BridgeHost = '192.0.2.10'
$Accounts = @('801'); $AskPassword = $false; $PasswordFile = ''; $Force = $true
$BridgeRoot = '{folder}'; $BridgeServiceName = 'u8co'; $Root = ''; $ServiceName = 'u8co-api'; $U8Home = ''
function Test-Elevated {{ return $true }}
function Assert-PowerShell64 {{ }}
function Assert-UnderRoot($RootPath, $Path) {{ return $Path }}
function Write-PrivateText([string]$Path, [string]$Content) {{ [System.IO.File]::WriteAllText($Path, $Content) }}
function Write-Host {{ }}
function Write-Warn {{ }}
Initialize-ScriptResult 'export-connection' $BridgeServiceName
Export-Connection
Write-ScriptResult $true
"""
                got = run_ps(body)
                result = json.loads(got[-1])
                self.assertEqual(result["bridge_url"], "http://192.0.2.10:18089/u8co")
                self.assertEqual(result["accounts"], ["801"])
                self.assertFalse(result["protected"])
                self.assertEqual(result["clients"], clients_in)
                written = json.loads(out_file.read_text(encoding="utf-8"))
                self.assertEqual(written["secret"], SECRET_HEX)
                self.assertEqual(written["accounts"], ["801"])


if __name__ == "__main__":
    unittest.main()
