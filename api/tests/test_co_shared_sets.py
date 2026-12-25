"""API 与 co/client、MCP 分包发布各存一份的名单和解析规则，按共享夹具核对。"""

from __future__ import annotations

import json
from pathlib import Path
from types import SimpleNamespace
from typing import get_args

import pytest

from u8co_api import auth
from u8co_api.co_gen_qm import INSPECT_KINDS, REJECT_KINDS
from u8co_api.co_models_arc_cusfields_keys import KEYS, check_expect_value, check_value
from u8co_api.co_models_change import CHANGE_KINDS, CoChangeIn
from u8co_api.co_models_head_fix import _LIMIT, HEAD_FIX_KEYS
from u8co_api.co_models_lookup import _DEFINE_OPS
from u8co_api.co_models_mgmt_ops import OPS_SECTIONS, OpsSection
from u8co_api.co_models_notes_proc import _AP_OPS, _AP_TYPES
from u8co_api.co_models_openings import _CREATE_ONLY
from u8co_api.co_srcless import SRCLESS_CREATE
from u8co_api.co_stats_store import GROUPS

_FIXTURES = Path(__file__).resolve().parents[2] / "co/client/tests/fixtures"
_SETS = json.loads((_FIXTURES / "kind_sets.json").read_text(encoding="utf-8"))
_FIELDS = json.loads((_FIXTURES / "customer_fields.json").read_text(encoding="utf-8"))
_TOKENS = json.loads((_FIXTURES / "claim_vectors.json").read_text(encoding="utf-8"))


def test_kind_sets() -> None:
    copies = {
        "qm_inspect": INSPECT_KINDS,
        "qm_reject": REJECT_KINDS,
        "change": CHANGE_KINDS,
        "define_ops": _DEFINE_OPS,
        "mgmt_ops_sections": OPS_SECTIONS,
        "ap_note_types": _AP_TYPES,
        "ap_note_ops": _AP_OPS,
        "opening_arap_create": _CREATE_ONLY,
        "srcless_create": SRCLESS_CREATE,
        "stats_groups": GROUPS,
    }
    for name, found in copies.items():
        assert found == tuple(_SETS[name]), name
    assert get_args(OpsSection) == OPS_SECTIONS
    assert get_args(CoChangeIn.model_fields["type"].annotation) == CHANGE_KINDS
    assert HEAD_FIX_KEYS == tuple(_SETS["head_fix_limit"])
    assert _LIMIT == _SETS["head_fix_limit"]


def test_customer_field_table() -> None:
    assert [[key.key, key.column, key.spec] for key in KEYS.values()] == _FIELDS["fields"]


@pytest.mark.parametrize(("name", "check"), [("values", check_value), ("expect", check_expect_value)])
def test_customer_field_values(name, check) -> None:
    for key, value, ok in _FIELDS[name]:
        if ok:
            check(KEYS[key], value, key)
            continue
        with pytest.raises(ValueError):
            check(KEYS[key], value, key)


def test_token_claims() -> None:
    spec = SimpleNamespace(mgmt_claim=_TOKENS["mgmt_claim"], mgmt_scope=_TOKENS["mgmt_scope"])
    for claims, scopes in _TOKENS["scopes"]:
        assert auth._scopes(claims) == frozenset(scopes), claims
    for claims, allowed in _TOKENS["mgmt"]:
        assert auth._mgmt(claims, spec, auth._scopes(claims)) is allowed, claims
    for raw, accounts in _TOKENS["accounts"]:
        assert auth._accounts(raw) == frozenset(accounts), raw


def test_token_account_payloads() -> None:
    # 配了 accounts_claim、信任项没写 accounts：声明缺失或类型不对时 API 得空集（MCP 得 None，见客户端侧用例）。
    spec = SimpleNamespace(accounts_claim=_TOKENS["accounts_claim"], accounts=None)
    for case in _TOKENS["account_payloads"]:
        assert auth._allowed_accounts(case["payload"], spec) == frozenset(case["api"]), case["payload"]
