"""只读路由 vouchers/parity：请求模型、权限与只读账套放行、转发和夹具一致性。"""

from __future__ import annotations

import json
import typing
from pathlib import Path

import pytest
from pydantic import ValidationError
from tests.support import base_claims
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_dryrun import dry_response
from u8co_api.co_models import CoCreateOut
from u8co_api.co_models_dry import DryRunOut, ParityWarning
from u8co_api.co_models_edit import CoEditOut, CoGenerateOut
from u8co_api.co_models_lookup import ParityType, VoucherParityIn
from u8co_api.co_models_update_out import CoUpdateOut

_PARITY = "/v1/co/vouchers/parity"
_FIXTURE = Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/parity_sets.json"


class ParityBridge(FakeBridge):
    def call(self, path: str, payload: dict) -> dict:
        if path == "/v1/vouchers/parity":
            self.calls.append((path, dict(payload)))
            return {
                "ok": True,
                "type": payload["type"],
                "items": [
                    {
                        "id": payload["ids"][0],
                        "code": "0000000101",
                        "version": "0000000000001a2b.0000000000001a3c",
                        "violations": [
                            {
                                "rule": "P03",
                                "column": "cbcode",
                                "row": "head",
                                "expected": "非空（缺省 01）",
                                "actual": "",
                            }
                        ],
                        "warnings": [],
                    }
                ],
                "missing": payload["ids"][1:],
            }
        return super().call(path, payload)


def test_parity_forwards_and_returns_items_and_missing() -> None:
    fake = ParityBridge()
    reply = _client(fake).post(_PARITY, json=_auth(type="sale_order", ids=[701, 702]))
    assert reply.status_code == 200, reply.text
    data = reply.json()
    assert data["ok"] is True
    assert data["type"] == "sale_order"
    assert len(data["items"]) == 1 and data["items"][0]["violations"][0]["rule"] == "P03"
    assert data["items"][0]["version"] == "0000000000001a2b.0000000000001a3c"
    assert data["items"][0]["warnings"] == []
    assert data["missing"] == [702]
    assert fake.calls[0][0] == "/v1/vouchers/parity"
    assert fake.calls[0][1]["ids"] == [701, 702]


def test_parity_allows_read_only_token_and_read_only_account() -> None:
    assert ACCESS["co:vouchers/parity"] == READ
    fake = ParityBridge()
    client = _client(
        fake,
        claims=base_claims(u8co_read=True, u8co_write=False),
        read_only_accounts=("803",),
    )
    reply = client.post(_PARITY, json=_auth(type="sale_invoice", ids=[701]))
    assert reply.status_code == 200, reply.text
    assert len(fake.calls) == 1


def test_parity_accepts_200_ids() -> None:
    fake = ParityBridge()
    reply = _client(fake).post(_PARITY, json=_auth(type="dispatch", ids=list(range(1, 201))))
    assert reply.status_code == 200, reply.text
    assert len(fake.calls[0][1]["ids"]) == 200


@pytest.mark.parametrize(
    ("ids", "field"),
    [([], "ids"), (list(range(1, 202)), "ids"), ([1, 1], "ids"), ([0], "ids.0"), ([2147483648], "ids.0")],
)
def test_parity_rejects_bad_ids(ids: list, field: str) -> None:
    fake = ParityBridge()
    denied = _client(fake).post(_PARITY, json=_auth(type="sale_order", ids=ids))
    assert denied.status_code == 400
    assert denied.json()["error"]["field"] == field
    assert fake.calls == []


def test_parity_rejects_unknown_type_and_extra_field() -> None:
    fake = ParityBridge()
    bad_type = _client(fake).post(_PARITY, json=_auth(type="purchase_order", ids=[1]))
    assert bad_type.status_code == 400
    assert bad_type.json()["error"]["field"] == "type"
    extra = _client(fake).post(_PARITY, json=_auth(type="sale_order", ids=[1], extra=1))
    assert extra.status_code == 400
    assert extra.json()["error"]["field"] == "extra"
    assert fake.calls == []


def test_parity_audit_ref_and_fixture_match() -> None:
    body = VoucherParityIn(**_auth(type="sale_return", ids=[10, 20]))
    assert body.audit_ref() == "sale_return:2"
    fixture = json.loads(_FIXTURE.read_text(encoding="utf-8"))
    assert list(typing.get_args(ParityType)) == fixture["parity_kinds"]


_WARN_ITEM = {
    "rule": "P03",
    "column": "cbcode",
    "row": "head",
    "expected": "01",
    "actual": "",
}
_STATE = {"verified": False, "verifier": "", "verified_at": ""}


def test_parity_warnings_on_create_generate_update_change_models() -> None:
    created = CoCreateOut.model_validate(
        {
            "ok": True,
            "type": "sale_order",
            "id": 101,
            "code": "SO001",
            "state": _STATE,
            "lines": 1,
            "warnings": ["hint"],
            "parity_warnings": [_WARN_ITEM],
        }
    )
    assert created.warnings == ["hint"]
    assert created.parity_warnings == [ParityWarning(**_WARN_ITEM)]

    generated = CoGenerateOut.model_validate(
        {
            "ok": True,
            "type": "sale_invoice",
            "id": 201,
            "code": "IV001",
            "state": _STATE,
            "lines": 1,
            "source_type": "dispatch",
            "source_id": 150,
            "warnings": ["mo_hint"],
            "parity_warnings": [_WARN_ITEM],
        }
    )
    assert generated.warnings == ["mo_hint"]
    assert generated.parity_warnings == [ParityWarning(**_WARN_ITEM)]

    edited = CoEditOut.model_validate(
        {"ok": True, "type": "dispatch", "id": 150, "code": "DL001", "state": _STATE, "lines": 1, "parity_warnings": [_WARN_ITEM]}
    )
    assert edited.parity_warnings == [ParityWarning(**_WARN_ITEM)]

    updated = CoUpdateOut.model_validate(
        {"ok": True, "type": "dispatch", "id": 150, "code": "DL001", "state": _STATE, "lines": 1, "parity_warnings": [_WARN_ITEM]}
    )
    assert updated.parity_warnings == [ParityWarning(**_WARN_ITEM)]
    dumped = updated.model_dump(mode="json", exclude_none=True)
    assert dumped["parity_warnings"] == [_WARN_ITEM]
    assert "warnings" not in dumped


def test_parity_warnings_on_dry_run_model_and_response() -> None:
    raw = {
        "ok": True,
        "dry_run": True,
        "mode": "rollback",
        "route": "vouchers/generate",
        "type": "sale_invoice",
        "action": "generate",
        "docs": [],
        "warnings": ["number_may_skip", "locks_held"],
        "parity_warnings": [_WARN_ITEM],
        "message": "预演完成，已回滚，没有写入",
    }
    parsed = DryRunOut.model_validate(raw)
    assert parsed.warnings == ["number_may_skip", "locks_held"]
    assert parsed.parity_warnings == [ParityWarning(**_WARN_ITEM)]
    dumped = dry_response(raw, None, False)
    assert dumped["warnings"] == ["number_may_skip", "locks_held"]
    assert dumped["parity_warnings"] == [_WARN_ITEM]


def test_parity_warnings_omitted_when_absent_and_rejects_bad_shape() -> None:
    clean = CoUpdateOut.model_validate(
        {"ok": True, "type": "sale_order", "id": 101, "code": "SO001", "state": _STATE, "lines": 1}
    )
    assert "parity_warnings" not in clean.model_dump(mode="json", exclude_none=True)
    with pytest.raises(ValidationError):
        CoCreateOut.model_validate(
            {
                "ok": True,
                "type": "sale_order",
                "id": 101,
                "code": "SO001",
                "parity_warnings": [{"rule": "P03"}],
            }
        )
    with pytest.raises(ValidationError):
        CoGenerateOut.model_validate(
            {
                "ok": True,
                "type": "sale_invoice",
                "id": 201,
                "code": "IV001",
                "state": _STATE,
                "lines": 1,
                "source_type": "dispatch",
                "source_id": 150,
                "warnings": [_WARN_ITEM],
            }
        )
