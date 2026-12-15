"""账套设置指纹（GET meta/settings_fingerprint）与单据画像（POST meta/parity_profile）测试。"""

from __future__ import annotations

import json
import typing
from pathlib import Path
from typing import Any

import pytest
from tests.support import base_claims, entry
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_access import ACCESS, READ
from u8co_api.co_client import CoBridge
from u8co_api.co_models_lookup import VoucherParityOut
from u8co_api.co_models_parity_profile import (
    PARITY_PROFILE_ROUTES,
    SETTINGS_FINGERPRINT_PARTS,
    ParityProfileIn,
    ParityProfileRoute,
    SettingsFingerprintOut,
    SettingsFingerprintPart,
)

_FP = "/v1/co/meta/settings_fingerprint"
_PROFILE = "/v1/co/meta/parity_profile"
_FIXTURE = Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/parity_sets.json"
_DETAIL_FIXTURE = Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/settings_fingerprint_detail.json"


def _detail_doc() -> dict[str, Any]:
    return json.loads(_DETAIL_FIXTURE.read_text(encoding="utf-8"))


class ProfileBridge(FakeBridge):
    def __init__(self) -> None:
        super().__init__()
        self.fp_calls: list[tuple[str, dict[str, Any] | None]] = []

    def settings_fingerprint(self, acc: str, query: dict[str, Any] | None = None) -> dict[str, Any]:
        self.fp_calls.append((acc, dict(query) if query else None))
        doc = _detail_doc()
        if query and query.get("detail"):
            return {**doc["scoped_page"], "acc": acc}
        return {**doc["summary"], "acc": acc}

    def call(self, path: str, payload: dict) -> dict:
        if path == "/v1/meta/parity_profile":
            self.calls.append((path, dict(payload)))
            return {
                "ok": True,
                "route": payload["route"],
                "window": {"date_from": payload["date_from"], "date_to": payload["date_to"]},
                "n_docs": 120,
                "columns": {
                    "head.bcredit": {
                        "class": "own",
                        "counts": {"SAME": 0, "DIFF": 0, "TARGET_NULL": 60, "SOURCE_NULL": 60, "BOTH_NULL": 0},
                    },
                    "head.caddcode": {
                        "class": "mixed",
                        "counts": {"SAME": 98, "DIFF": 2, "TARGET_NULL": 0, "SOURCE_NULL": 0, "BOTH_NULL": 0},
                    },
                },
                "skipped": ["head.csysbarcode"],
            }
        return super().call(path, payload)


def test_settings_fingerprint_summary_is_a_plain_read_and_keeps_failed_parts() -> None:
    fake = ProfileBridge()
    client = _client(
        fake,
        claims=base_claims(u8co_read=True, u8co_write=False),
        read_only_accounts=("803",),
    )
    assert ACCESS["co:meta/settings_fingerprint"] == READ

    summary = client.get(_FP, params={"acc": "803"})
    assert summary.status_code == 200, summary.text
    body = summary.json()
    assert body["ok"] is True and body["acc"] == "803"
    ok, failed = body["parts"]
    assert ok["hash"] == "0" * 63 + "1" and ok["items"] == 2
    # 读取失败的分块只有简短中文原因，没有 hash，其余分块照常返回。
    assert failed == {"part": "bank", "label": "本单位开户银行", "error": "没有读取权限"}
    assert fake.fp_calls[-1] == ("803", None)


def test_settings_fingerprint_detail_is_ops_only_and_passes_the_shared_shape() -> None:
    doc = _detail_doc()
    denied_fake = ProfileBridge()
    plain = _client(denied_fake, claims=base_claims(u8co_read=True, u8co_write=True))
    refused = plain.get(_FP, params={"acc": "803", "detail": "1", "part": "sa-field-exch"})
    assert refused.status_code == 403, refused.text
    assert denied_fake.fp_calls == []

    fake = ProfileBridge()
    ops = _client(
        fake,
        claims=base_claims(u8co_read=True, u8co_write=False),
        trust=(entry(stats=True),),
        read_only_accounts=("803",),
    )
    detail = ops.get(_FP, params={"acc": "803", "detail": "1", "part": "sa-field-exch", "offset": "0", "limit": "50"})
    assert detail.status_code == 200, detail.text
    body = detail.json()
    assert sorted(body) == sorted(doc["detail_keys"])
    assert body["columns"] == doc["scoped_page"]["columns"] and body["rows"] == doc["scoped_page"]["rows"]
    assert body["key"] == ["id"] and body["scope"] == [{"column": "ckey", "values": ["demo-key"]}]
    assert body["copyable"] is True and body["replace"] == "scope" and body["identity"] == "id"
    assert fake.fp_calls[-1] == ("803", {"detail": True, "part": "sa-field-exch", "offset": 0, "limit": 50})


def test_settings_fingerprint_models_accept_every_fixture_page() -> None:
    doc = _detail_doc()
    for name in ("scoped_page", "key_page", "schema_page"):
        out = SettingsFingerprintOut.model_validate(doc[name])
        assert out.rows is not None and isinstance(out.rows[0], list)
        assert out.copyable is (name != "schema_page")
    summary = SettingsFingerprintOut.model_validate(doc["summary"])
    assert summary.parts is not None and summary.parts[1].hash is None and summary.parts[1].error


def test_settings_fingerprint_account_allowlist_and_query_validation() -> None:
    fake = ProfileBridge()
    client = _client(fake)
    denied = client.get(_FP, params={"acc": "899"})
    assert denied.status_code == 403
    assert denied.json()["error"]["code"] == "account_not_allowed"

    bad_cases = [
        {"acc": "80"},
        {"acc": "803", "detail": "1"},
        {"acc": "803", "detail": "1", "part": "unknown"},
        {"acc": "803", "part": "bank"},
        {"acc": "803", "offset": "0"},
        {"acc": "803", "limit": "10"},
        {"acc": "803", "detail": "1", "part": "bank", "limit": "1001"},
        {"acc": "803", "extra": "1"},
    ]
    for params in bad_cases:
        reply = client.get(_FP, params=params)
        assert reply.status_code in (400, 422), (params, reply.status_code, reply.text)
    assert fake.fp_calls == []


def test_co_bridge_settings_fingerprint_signs_query() -> None:
    bridge = CoBridge("http://127.0.0.1:18089/u8co", "00" * 32)
    seen: list[tuple[str, str, bytes | None, bool]] = []

    def fake_roundtrip(method: str, suffix: str, body: bytes | None, signed: bool, timeout: float | None = None) -> dict:
        seen.append((method, suffix, body, signed))
        return {"ok": True, "acc": "801", "parts": []}

    bridge._roundtrip = fake_roundtrip  # type: ignore[method-assign]
    bridge.settings_fingerprint("801")
    bridge.settings_fingerprint("801", {"detail": True, "part": "bank", "offset": 5, "limit": 20})
    assert seen[0] == ("GET", "/v1/meta/settings_fingerprint?acc=801", None, True)
    assert seen[1] == ("GET", "/v1/meta/settings_fingerprint?acc=801&detail=1&part=bank&offset=5&limit=20", None, True)


def test_parity_profile_forwards_and_allows_readonly() -> None:
    assert ACCESS["co:meta/parity_profile"] == READ
    fake = ProfileBridge()
    client = _client(
        fake,
        claims=base_claims(u8co_read=True, u8co_write=False),
        read_only_accounts=("803",),
    )
    payload = _auth(route="invoice_from_dispatch", date_from="2026-01-01", date_to="2026-06-30", exclude_ids=[10, 20])
    reply = client.post(_PROFILE, json=payload)
    assert reply.status_code == 200, reply.text
    body = reply.json()
    assert body["ok"] is True and body["n_docs"] == 120
    assert body["columns"]["head.bcredit"]["class"] == "own"
    assert body["columns"]["head.caddcode"]["class"] == "mixed"
    assert body["skipped"] == ["head.csysbarcode"]
    assert fake.calls[0][0] == "/v1/meta/parity_profile"
    assert fake.calls[0][1]["exclude_ids"] == [10, 20]


@pytest.mark.parametrize(
    "bad",
    [
        {"route": "other", "date_from": "2026-01-01", "date_to": "2026-06-30"},
        {"route": "dispatch_from_order", "date_from": "2026-06-30", "date_to": "2026-01-01"},
        {"route": "dispatch_from_order", "date_from": "2026-02-30", "date_to": "2026-03-01"},
        {"route": "dispatch_from_order", "date_from": "2026-01-01", "date_to": "2026-06-30", "exclude_ids": [0]},
        {
            "route": "dispatch_from_order",
            "date_from": "2026-01-01",
            "date_to": "2026-06-30",
            "exclude_ids": list(range(1, 5002)),
        },
        {"route": "dispatch_from_order", "date_from": "2026-01-01", "date_to": "2026-06-30", "extra": 1},
    ],
)
def test_parity_profile_rejects_bad_input(bad: dict[str, Any]) -> None:
    fake = ProfileBridge()
    reply = _client(fake).post(_PROFILE, json=_auth(**bad))
    assert reply.status_code == 400
    assert fake.calls == []


def test_parity_profile_audit_ref_fixture_and_parity_warnings_out() -> None:
    body = ParityProfileIn(**_auth(route="dispatch_from_order", date_from="2026-01-01", date_to="2026-06-30"))
    assert body.audit_ref() == "dispatch_from_order:2026-01-01..2026-06-30"

    fixture = json.loads(_FIXTURE.read_text(encoding="utf-8"))
    assert list(PARITY_PROFILE_ROUTES) == fixture["parity_profile_routes"]
    assert list(typing.get_args(ParityProfileRoute)) == fixture["parity_profile_routes"]
    assert list(SETTINGS_FINGERPRINT_PARTS) == fixture["settings_fingerprint_parts"]
    assert list(typing.get_args(SettingsFingerprintPart)) == fixture["settings_fingerprint_parts"]

    out = VoucherParityOut.model_validate(
        {
            "ok": True,
            "type": "sale_invoice",
            "items": [
                {
                    "id": 1001,
                    "code": "IV001",
                    "violations": [],
                    "warnings": [
                        {
                            "rule": "profile_own",
                            "column": "bcredit",
                            "row": "head",
                            "expected": "不照搬来源",
                            "actual": "1",
                        }
                    ],
                }
            ],
            "missing": [],
        }
    )
    assert out.items and out.items[0]["warnings"][0]["rule"] == "profile_own"
