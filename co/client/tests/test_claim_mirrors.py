"""令牌声明解析的 MCP 副本（分包发布）按共享测试向量核对。API 的属主在 api/tests/test_co_shared_sets.py 核对。"""

from __future__ import annotations

import base64
import json
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace

_ROOT = Path(__file__).resolve().parents[3]
_TOKENS = json.loads((_ROOT / "co/client/tests/fixtures/claim_vectors.json").read_text(encoding="utf-8"))
sys.path.append(str(_ROOT / "mcp"))

from u8co_mcp import mgmt  # noqa: E402


def _token(claims: dict) -> str:
    body = base64.urlsafe_b64encode(json.dumps(claims).encode("utf-8")).decode("ascii").rstrip("=")
    return f"h.{body}.s"


class ClaimMirrorTests(unittest.TestCase):
    def test_scopes_and_grant(self):
        spec = SimpleNamespace(claim=_TOKENS["mgmt_claim"], scope=_TOKENS["mgmt_scope"])
        for claims, scopes in _TOKENS["scopes"]:
            self.assertEqual(mgmt.token_scopes(claims), frozenset(scopes), claims)
        for claims, allowed in _TOKENS["mgmt"]:
            self.assertIs(mgmt.allowed(_token(claims), spec), allowed, claims)

    def test_accounts(self):
        name = _TOKENS["accounts_claim"]
        spec = SimpleNamespace(accounts_claim=name)
        for raw, accounts in _TOKENS["accounts"]:
            self.assertEqual(mgmt.token_accounts(_token({name: raw}), spec), frozenset(accounts), raw)

    def test_account_payloads(self):
        # 声明缺失或类型不对时 MCP 得 None（不收窄默认账套），API 得空集；两侧现状如此，只记录不改。
        spec = SimpleNamespace(accounts_claim=_TOKENS["accounts_claim"])
        for case in _TOKENS["account_payloads"]:
            expected = None if case["mcp"] is None else frozenset(case["mcp"])
            self.assertEqual(mgmt.token_accounts(_token(case["payload"]), spec), expected, case["payload"])
