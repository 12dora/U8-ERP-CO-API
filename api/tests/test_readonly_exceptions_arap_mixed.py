"""只读例外下的发票 + 应收单合并制单：ids 里每种单据类型都要有例外命中，制单与取消制单同一口径；
预演组合「应收审核 → 新增应收单 → 审核 → 合并制单」逐步放行。假桥，不访问网络。
"""

from __future__ import annotations

import json
import re
from pathlib import Path

import pytest
from pydantic import ValidationError
from tests.compose_support import _URL, _req
from tests.support import entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _gated, _refused
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap_voucher import CoArapVoucherDeleteIn, CoArapVoucherIn
from u8co_api.readonly_exceptions import match_of, parse_exceptions

_APP = "app-a"
_INV = "sale_invoice"
_BILL = "ar_bill"
_IDS = [{"type": _INV, "id": 7}, {"type": _BILL, "id": 7}]
_PZ = "AR0000000000001"
# (op, 审计动作, 请求体)：制单与取消制单同一口径。
_MAKE = ("voucher", "co:arap/voucher", {"flag": "AR", "type": _INV, "ids": _IDS})
_DROP = ("voucher_delete", "co:arap/voucher/delete", {"flag": "AR", "pz_id": _PZ, "type": _INV, "ids": _IDS})
_BRIDGE = Path(__file__).resolve().parents[2] / "co" / "bridge" / "src"


def _row(type_: str, op: str, voucher: str, who: dict | None = None) -> dict:
    return {"accounts": ["803"], "type": type_, "op": op, "voucher": voucher, **(who or {"callers": [_APP]})}


def _rules(*rows: dict) -> tuple:
    return parse_exceptions(json.dumps(list(rows)), _RO)


def _match(rules: tuple, action: str, body: dict, trust: str | None = _APP) -> str | None:
    return match_of(rules, action, {"acc": "803", "operator": "op001", **body}, trust)


@pytest.mark.parametrize(("op", "action", "body"), (_MAKE, _DROP))
def test_every_kind_needs_its_own_exception(op: str, action: str, body: dict) -> None:
    inv, bill = _row("arap", op, _INV), _row("arap", op, _BILL)
    assert _match(_rules(inv, bill), action, body) == "caller"
    assert _match(_rules(inv), action, body) is None
    assert _match(_rules(bill), action, body) is None
    assert _match(_rules(inv, bill), action, body, "tool") is None
    receipt = {**body, "ids": [_IDS[0], {"type": "ar_receipt", "id": 7}]}
    assert _match(_rules(inv, bill), action, receipt) is None
    # 制单例外不连带取消制单，反过来也一样。
    other = "voucher_delete" if op == "voucher" else "voucher"
    assert _match(_rules(inv, _row("arap", other, _BILL)), action, body) is None


@pytest.mark.parametrize(("op", "action", "body"), (_MAKE, _DROP))
def test_rows_may_name_the_caller_or_the_operator(op: str, action: str, body: dict) -> None:
    inv = _row("arap", op, _INV)
    assert _match(_rules(inv, _row("arap", op, _BILL, {"operators": ["op001"]})), action, body) == "caller"
    assert _match(_rules(inv, _row("arap", op, _BILL, {"operators": ["op002"]})), action, body) is None


@pytest.mark.parametrize(("op", "action", "body"), (_MAKE, _DROP))
@pytest.mark.parametrize("ids", ("7,8", [7, 8], [_IDS[0], {"type": 1, "id": 7}], [_IDS[0], {"id": 7}]))
def test_malformed_ids_are_refused(op: str, action: str, body: dict, ids) -> None:
    rules = _rules(_row("arap", op, _INV), _row("arap", op, _BILL))
    assert _match(rules, action, {**body, "ids": ids}) is None


def test_pre_audit_stays_with_one_invoice_kind() -> None:
    rules = _rules(_row("arap", "voucher", _INV), _row("arap", "voucher", _BILL), _row("vouchers", "arap_verify", _INV))
    asked = {**_MAKE[2], "dry_run": True, "with_arap_verify": True}
    assert _match(rules, _MAKE[1], asked) is None


@pytest.mark.parametrize("top", ([_INV], {"type": _INV}, "", 1))
def test_a_top_type_that_is_no_text_is_refused(top) -> None:
    for op, action, body in (_MAKE, _DROP):
        rules = _rules(_row("arap", op, _INV), _row("arap", op, _BILL))
        assert _match(rules, action, {**body, "type": top}) is None


# ---- 与桥的字段表核对 ----


def _route_fields(path_const: str) -> set[str]:
    """桥真实路由字段表 Requests.RouteSpecs 里的一行；常量字段名到定义它的类里取值。"""
    text = (_BRIDGE / "Requests.cs").read_text(encoding="utf-8-sig")
    found = re.search(rf"new string\[\] \{{ {path_const}, ([^}}]*)\}}", text)
    assert found is not None, path_const
    fields = set()
    for item in (one.strip() for one in found.group(1).split(",")):
        if item.startswith('"'):
            fields.add(item.strip('"'))
            continue
        owner, name = item.split(".")
        source = (_BRIDGE / f"{owner}.cs").read_text(encoding="utf-8-sig")
        value = re.search(rf'const string {name} = "([^"]+)"', source)
        assert value is not None, item
        fields.add(value.group(1))
    return fields


@pytest.mark.parametrize(
    ("path_const", "model"), (("ArapVoucherPath", CoArapVoucherIn), ("ArapVoucherDropPath", CoArapVoucherDeleteIn))
)
def test_bridge_route_accepts_every_model_field(path_const: str, model) -> None:
    """API 模型收的字段，桥的真实路由都要收，否则请求在桥上 400「含未知字段」。"""
    own = set(model.model_fields) - set(CoAuth.model_fields) - {"dry_run"}
    assert own == _route_fields(path_const)


@pytest.mark.parametrize("model", (CoArapVoucherIn, CoArapVoucherDeleteIn))
@pytest.mark.parametrize("bad", (True, "7", 7.0, 0))
def test_document_ids_are_strict_integers(model, bad) -> None:
    body = _login(flag="AR", ids=[_IDS[0], {"type": _BILL, "id": bad}])
    if model is CoArapVoucherDeleteIn:
        body["pz_id"] = _PZ
    with pytest.raises(ValidationError):
        model.model_validate(body)


@pytest.mark.parametrize("bad", (True, "7", 7.0, 0))
def test_single_id_is_a_strict_integer(bad) -> None:
    body = _login(flag="AR", type=_INV, id=7)
    assert CoArapVoucherIn.model_validate(body).id == 7
    with pytest.raises(ValidationError):
        CoArapVoucherIn.model_validate({**body, "id": bad})


@pytest.mark.parametrize("bad", (1, True, [_INV], {"a": 1}))
def test_drop_type_must_be_text(bad) -> None:
    for more in ({}, {"ids": _IDS}):
        with pytest.raises(ValidationError):
            CoArapVoucherDeleteIn.model_validate(_login(flag="AR", pz_id=_PZ, type=bad, **more))


# ---- 走真实路由 ----

_NOTE_REF = {"$ref": "note.id"}
_PREVIEW = [
    {"path": "vouchers/verify", "body": {"type": _INV, "id": 7, "action": "arap_verify"}},
    {
        "path": "vouchers/create",
        "as": "note",
        "body": {
            "type": _BILL,
            "head": {"cDwCode": "C900001", "cCode": "1122", "cexch_name": "美元", "iExchRate": 7.1},
            "lines": [{"cCode": "6601", "iAmount_f": 1000}, {"cCode": "6602", "iAmount_f": 50}],
        },
    },
    {"path": "vouchers/verify", "body": {"type": _BILL, "id": _NOTE_REF, "action": "verify"}},
    {
        "path": "arap/voucher",
        "body": {"flag": "AR", "type": _INV, "digest": "文本A", "ids": [_IDS[0], {"type": _BILL, "id": _NOTE_REF}]},
    },
]
_PREVIEW_ROWS = (
    _row("vouchers", "arap_verify", _INV),
    _row("vouchers", "create", _BILL),
    _row("vouchers", "verify", _BILL),
    _row("arap", "voucher", _INV),
    _row("arap", "voucher", _BILL),
)


class _PlanBridge(FakeBridge):
    """预演组合：制单步骤回预演结果，其余步骤照单路由。"""

    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        plan = {"ok": True, "dry_run": True, "mode": "validate", "route": "arap/voucher", "detail": {"voucher": {"lines_total": 6}}}
        steps = [
            {"path": step["path"], "result": plan if step["path"] == "arap/voucher" else {"ok": True, "id": 9}}
            for step in payload["steps"]
        ]
        return {"ok": True, "dry_run": "rollback", "steps": steps, "warnings": ["locks_held"]}


def test_preview_composition_is_admitted_step_by_step() -> None:
    fake = _PlanBridge()
    client = _gated(fake, read_only_exceptions=_rules(*_PREVIEW_ROWS), trust=(entry(name=_APP),))
    ok = client.post(_URL, json=_req(_PREVIEW, dry_run=True))
    assert ok.status_code == 200, ok.text
    assert ok.json()["warnings"] == ["locks_held"]
    assert ok.json()["steps"][3]["result"]["detail"]["voucher"] == {"lines_total": 6}
    assert [step["path"] for step in fake.calls[0][1]["steps"]] == [step["path"] for step in _PREVIEW]


@pytest.mark.parametrize("gone", range(len(_PREVIEW_ROWS)))
def test_preview_composition_needs_every_exception(gone: int) -> None:
    fake = _PlanBridge()
    rows = _PREVIEW_ROWS[:gone] + _PREVIEW_ROWS[gone + 1 :]
    client = _gated(fake, read_only_exceptions=_rules(*rows), trust=(entry(name=_APP),))
    _refused(client.post(_URL, json=_req(_PREVIEW, dry_run=True)))
    assert fake.calls == []


def test_way_back_is_one_composition() -> None:
    """取消合并制单、弃审并删除应收单、弃审发票：四步都是可组合的正式写入。"""
    steps = [
        {"path": "arap/voucher/delete", "body": _DROP[2]},
        {"path": "vouchers/verify", "body": {"type": _BILL, "id": 7, "action": "unverify"}},
        {"path": "vouchers/delete", "body": {"type": _BILL, "id": 7}},
        {"path": "vouchers/verify", "body": {"type": _INV, "id": 7, "action": "arap_unverify"}},
    ]
    rows = (
        _row("arap", "voucher_delete", _INV),
        _row("arap", "voucher_delete", _BILL),
        _row("vouchers", "verify", _BILL),
        _row("vouchers", "delete", _BILL),
        _row("vouchers", "arap_unverify", _INV),
    )
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rules(*rows), trust=(entry(name=_APP),))
    ok = client.post(_URL, json=_req(steps))
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["steps"][0]["body"]["ids"] == _IDS


def test_mixed_drop_over_http_fills_the_top_type() -> None:
    fake = FakeBridge()
    rules = _rules(_row("arap", "voucher_delete", _INV), _row("arap", "voucher_delete", _BILL))
    client = _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))
    body = _login(flag="AR", pz_id=_PZ, ids=_IDS)
    ok = client.post("/v1/co/arap/voucher/delete", json=body)
    assert ok.status_code == 200, ok.text
    assert fake.calls[0][1]["type"] == _INV
    for bad in ({"with_arap_unverify": True}, {"type": "ar_receipt"}, {"ids": _IDS[:1]}, {"ids": [_IDS[0], {"type": "ap_bill", "id": 1}]}):
        assert client.post("/v1/co/arap/voucher/delete", json={**body, **bad}).status_code in (400, 422), bad
    assert len(fake.calls) == 1
