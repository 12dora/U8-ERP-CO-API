"""销售订单表头自定义项写入 related_versions：转发、省略、严格校验、409 cascade_changed 透传与 OpenAPI。"""

from __future__ import annotations

import json

import pytest
from tests.test_co_core_routes import _sealed, _Up, _wired
from tests.test_co_gate import FakeBridge, _client
from tests.test_co_so_defines import _ID, _PATH, _SNAP_A, _SoBridge, _body, _two
from tests.test_co_update_close_gen import _spec
from u8co_api.co_bridge import to_api_error

_REL = {"1000000002": "662316"}
_FIFTY = {str(_ID + i): str(1000 + i) for i in range(1, 51)}
_FIFTY_ONE = {str(_ID + i): str(1000 + i) for i in range(1, 52)}


def _aon(**over) -> dict:
    return _body(cascade=True, cascade_mode="all_or_nothing", **over)


# ---- 转发与省略 ----


def test_related_versions_omitted_keeps_existing_payload() -> None:
    fake = _SoBridge()
    assert _client(fake).post(_PATH, json=_two(cascade=True, cascade_mode="all_or_nothing")).status_code == 200
    assert "related_versions" not in fake.calls[-1][1]
    assert _client(fake).post(_PATH, json=_two(dry_run=True, cascade=True, cascade_mode="all_or_nothing")).status_code == 200
    assert "related_versions" not in fake.calls[-1][1]


def test_related_versions_forwarded_for_real_and_dry_run() -> None:
    fake = _SoBridge()
    bounds = {"1": "0", "2147483647": "18446744073709551615"}
    real = _client(fake).post(_PATH, json=_aon(related_versions=bounds))
    assert real.status_code == 200, real.text
    assert fake.calls[-1][1]["related_versions"] == bounds

    dry = _client(fake).post(_PATH, json=_aon(dry_run=True, cascade_snapshot=_SNAP_A, related_versions=_REL))
    assert dry.status_code == 200, dry.text
    sent = fake.calls[-1][1]
    assert sent["related_versions"] == _REL
    assert sent["cascade_snapshot"] == _SNAP_A
    assert sent["dry_run"] is True


def test_related_versions_accepts_fifty_entries() -> None:
    fake = _SoBridge()
    ok = _client(fake).post(_PATH, json=_aon(related_versions=_FIFTY))
    assert ok.status_code == 200, ok.text
    assert fake.calls[-1][1]["related_versions"] == _FIFTY


def test_sealed_keys_with_related_versions() -> None:
    with _Up() as server:
        _wired(server.base_url).post(_PATH, json=_aon(related_versions=_REL))
        _method, _seen, raw = server.httpd.hits[-1]
    keys = ("type", "id", "fields", "expect", "cascade", "cascade_mode", "related_versions", "caller", "caller_trust")
    wire = json.loads(raw)
    assert set(wire) == _sealed(*keys)
    assert wire["related_versions"] == _REL


# ---- 校验拒绝 ----

_REJECTS = (
    # 仅允许在 cascade_mode=all_or_nothing 时传入
    ("related_versions", _body(related_versions=_REL)),
    ("related_versions", _body(cascade=False, related_versions=_REL)),
    ("related_versions", _body(cascade=True, related_versions=_REL)),
    ("related_versions", _body(cascade=True, cascade_mode="best_effort", related_versions=_REL)),
    # 非对象、空对象、超上限
    ("related_versions", _aon(related_versions=None)),
    ("related_versions", _aon(related_versions={})),
    ("related_versions", _aon(related_versions=[])),
    ("related_versions", _aon(related_versions="1000000002")),
    ("related_versions", _aon(related_versions=123)),
    ("related_versions", _aon(related_versions=True)),
    ("related_versions", _aon(related_versions=_FIFTY_ONE)),
    # 键不合法（空、0、前导 0、符号、空白、换行、非数字、Unicode 数字、超 32 位正整数、等于目标订单 ID）
    ("related_versions", _aon(related_versions={"": "123"})),
    ("related_versions.0", _aon(related_versions={"0": "123"})),
    ("related_versions.01", _aon(related_versions={"01": "123"})),
    ("related_versions.-1", _aon(related_versions={"-1": "123"})),
    ("related_versions.+1", _aon(related_versions={"+1": "123"})),
    ("related_versions. 1", _aon(related_versions={" 1": "123"})),
    ("related_versions.1 ", _aon(related_versions={"1 ": "123"})),
    ("related_versions.1\n", _aon(related_versions={"1\n": "123"})),
    ("related_versions.abc", _aon(related_versions={"abc": "123"})),
    ("related_versions.\u0661", _aon(related_versions={"\u0661": "123"})),
    ("related_versions.2147483648", _aon(related_versions={"2147483648": "123"})),
    ("related_versions.99999999999", _aon(related_versions={"99999999999": "123"})),
    (f"related_versions.{_ID}", _aon(related_versions={str(_ID): "123"})),
    # 值不合法（空、超 20 位、符号、空白、十六进制、换行、非数字、Unicode 数字、非字符串）
    ("related_versions.1000000002", _aon(related_versions={"1000000002": ""})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "1" * 21})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "-1"})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "+1"})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": " 123"})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "123 "})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "0x123"})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "123\n"})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "abc"})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": "\u0661\u0662\u0663"})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": 123})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": None})),
    ("related_versions.1000000002", _aon(related_versions={"1000000002": True})),
)


@pytest.mark.parametrize(("field", "body"), _REJECTS)
def test_invalid_related_versions_rejected_without_calling_bridge(field: str, body: dict) -> None:
    fake = FakeBridge()
    denied = _client(fake).post(_PATH, json=body)
    assert denied.status_code == 400, denied.text
    error = denied.json()["error"]
    assert error["code"] == "bad_request"
    assert error["field"] == field, error
    assert fake.calls == []


# ---- 409 cascade_changed 透传（预演与正式写入一致） ----


@pytest.mark.parametrize("dry_run", (False, True))
def test_related_versions_cascade_changed_passes_through(dry_run: bool) -> None:
    detail = {"related": [{"id": 1000000002, "expected": "662316", "current": "662399"}]}
    fake = _SoBridge()
    fake.error = to_api_error(409, {"ok": False, "code": "cascade_changed", "message": "关联销售订单已变化", "detail": detail})
    denied = _client(fake).post(_PATH, json=_aon(dry_run=dry_run, related_versions=_REL))
    assert denied.status_code == 409
    wire = denied.json()["error"]
    assert (wire["code"], wire["retryable"]) == ("cascade_changed", False)
    assert wire["detail"] == detail
    assert "dry_run" in wire["hint"]


# ---- OpenAPI ----


def test_openapi_describes_related_versions() -> None:
    req = _spec()["components"]["schemas"]["VoucherSoDefinesIn"]
    assert "related_versions" not in req.get("required", [])
    rel = req["properties"]["related_versions"]
    assert rel["type"] == "object"
    assert rel["minProperties"] == 1
    assert rel["maxProperties"] == 50
    assert rel["propertyNames"] == {"pattern": "^[1-9][0-9]{0,9}$"}
    val = rel["additionalProperties"]
    assert val["type"] == "string"
    assert val["pattern"] == "^[0-9]{1,20}$"
    assert "default" not in rel and "anyOf" not in rel
