"""授权码的编码、输入规范化与脚本参数、控制台文字的测试（pair-connection.ps1、ConnectionFile.ps1）。"""

from __future__ import annotations

import unittest

from ps_support import find_pwsh, run_ps
from test_pair_connection import (
    _LOAD_FUNCS,
    CONN_FILE_SCRIPT,
    PAIR_SCRIPT,
    VECTOR_CODE,
    VECTOR_SHOWN,
    VECTORS,
    decode_auth_code,
    make_auth_code,
    secret_of,
)


@unittest.skipUnless(find_pwsh(), "没有 pwsh")
class AuthCodeTest(unittest.TestCase):
    def test_secret_code_and_normalisation(self) -> None:
        body = _LOAD_FUNCS + f"""
$s = New-RandomBytes 10
$s.Length
$c = ConvertTo-Base32 $s
$c.Length
$c -cmatch '^[0-9ABCDEFGHJKMNPQRSTVWXYZ]{{16}}\\z'
ConvertTo-PairCode ' 7k3m - q9tx  2b4f vwhj '
ConvertTo-PairCode 'oOiI-lL01-2345-6789'
ConvertTo-PairCode '{VECTOR_SHOWN}'
foreach ($bad in '', 'SHORT', '7K3M-Q9TX-2B4F-VWHU', '7K3M-Q9TX-2B4F-VWH!') {{
    try {{ [void](ConvertTo-PairCode $bad); 'ok' }} catch {{ 'bad' }}
}}
"""
        got = run_ps(body)
        self.assertEqual(got[:6], [10, 16, True, VECTOR_CODE, "0011110123456789", VECTOR_CODE])
        self.assertEqual(got[6:], ["bad", "bad", "bad", "bad"])

    def test_auth_code_matches_shared_vectors_and_reference(self) -> None:
        secret = secret_of(VECTOR_CODE)
        cases = [(v["host"], v["port"], secret, v["auth_code"]) for v in VECTORS["auth"]]
        extra = [
            ("203.0.113.7", 1, bytes(range(10))),
            ("::1", 65535, b"\xff" * 10),
            ("1.2.3", 80, b"\x00" * 10),
            ("h" * 253, 8080, bytes(range(10, 20))),
            ("2001:db8::10", 18089, secret),
        ]
        cases += [(h, p, sec, make_auth_code(h, p, sec)) for h, p, sec in extra]
        cases.append(("[2001:db8::10]", 18089, secret, make_auth_code("2001:db8::10", 18089, secret)))
        lines = [f"New-AuthCode '{h}' {p} (Get-Bytes '{sec.hex()}')" for h, p, sec, _ in cases]
        refused = ["('h' * 254)", "'é.example'", "''", "'a b'", "'[2001:db8:::1]'", "'fe80::1%12'", "'[fe80::1]'", "'[192.0.2.10]'"]
        lines += [f"try {{ [void](New-AuthCode {h} 80 (Get-Bytes '{secret.hex()}')); 'ok' }} catch {{ 'bad' }}" for h in refused]
        lines += [f"try {{ [void](New-AuthCode '192.0.2.10' {p} (Get-Bytes '{secret.hex()}')); 'ok' }} catch {{ 'bad' }}" for p in (0, 65536)]
        body = _LOAD_FUNCS + """
function Get-Bytes([string]$Hex) {
    $b = New-Object byte[] ($Hex.Length / 2)
    for ($i = 0; $i -lt $b.Length; $i++) { $b[$i] = [Convert]::ToByte($Hex.Substring(2 * $i, 2), 16) }
    return , $b
}
""" + "\n".join(lines)
        got = run_ps(body)
        self.assertEqual(got, [want for *_, want in cases] + ["bad"] * (len(refused) + 2))
        for h, p, sec, want in cases[:3]:
            self.assertEqual(decode_auth_code(want), (h, p, sec))

    def test_no_pairing_wording_or_release_url_left(self) -> None:
        for path in (PAIR_SCRIPT, CONN_FILE_SCRIPT):
            self.assertNotIn("配对", path.read_text(encoding="utf-8-sig"), path.name)
        text = PAIR_SCRIPT.read_text(encoding="utf-8-sig")
        for word in ("ReleaseUrl", "Get-PairInstallCommand", "install.sh --pair"):
            self.assertNotIn(word, text)

    def test_bridge_host_parameter_limits(self) -> None:
        body = _LOAD_FUNCS + """
foreach ($v in '', 'erp.example.com', '[2001:db8::10]', ('a' * 253), ('a' * 254), 'k\u212a.example', 'a b') {
    try { Assert-BridgeHostParam $v; 'ok' } catch { 'bad' }
}
"""
        self.assertEqual(run_ps(body), ["ok", "ok", "ok", "ok", "bad", "bad", "bad"])

    def test_waiting_notice_console_text(self) -> None:
        body = _LOAD_FUNCS + """
$script:Lines = New-Object System.Collections.Generic.List[string]
function Write-Host($Object) { $script:Lines.Add([string]$Object) }
Write-WaitingNotice 'AAAA-BBBB' '192.0.2.10:18089' '192.0.2.20' 600 $false
$script:Lines.ToArray()
"""
        self.assertEqual(
            run_ps(body),
            [
                "授权码：AAAA-BBBB（有效期 10 分钟，仅可使用一次）",
                "请在 Linux 主机 192.0.2.20 上运行 install.sh，按提示输入授权码。",
                "正在等待目标主机连接",
            ],
        )


if __name__ == "__main__":
    unittest.main()
