"""只读例外 type=vouchers、op=arap_unverify：开放发票应收 / 应付弃审（voucher 为 sale_invoice 或 purchase_invoice）。

镜像 arap_verify：非固定类型，callers 与 operators 都可以写；路径是 vouchers/verify，只认 action=arap_unverify，
写入分类 (voucher, unverify)；不连带也不被 arap_verify / verify / unverify / delete 规则连带。
与桥 ReadOnlyTaxFixOpsSelfTest 同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from u8co_api.readonly_exceptions import ReadOnlyException, allows, caller_allowed, match_of, parse_exceptions
from u8co_api.readonly_voucher_ops import VOUCHER_OPS, voucher_route

_APP = "app-a"
_SALE = "sale_invoice"
_PUR = "purchase_invoice"
_VERIFY = "/v1/co/vouchers/verify"
_ACTION = "co:vouchers/verify"
_WHO = {"acc": "803", "operator": "op009"}


def _item(voucher: str | None = _SALE, who: dict | None = None, op: str = "arap_unverify", **over) -> dict:
    row = {"accounts": ["803"], **(who if who is not None else {"callers": [_APP]}), "type": "vouchers", "op": op, **over}
    if voucher is not None:
        row["voucher"] = voucher
    return row


def _rules(*items: dict) -> tuple:
    return parse_exceptions(json.dumps(list(items)), _RO)


def _ask(kind: str = _SALE, action: str | None = "arap_unverify", **over) -> dict:
    body = {**_WHO, "type": kind, **over}
    if action is not None:
        body["action"] = action
    return body


# ---- 解析 ----


def test_registry_row() -> None:
    row = VOUCHER_OPS["arap_unverify"]
    assert row.kinds == (_SALE, _PUR)
    assert row.ops == ("unverify",)
    assert row.actions == ("arap_unverify",)
    assert row.fixed is False
    assert voucher_route("arap_unverify") == _ACTION
    assert caller_allowed("vouchers", "arap_unverify")


@pytest.mark.parametrize("voucher", (_SALE, _PUR))
def test_parses_callers_and_operators(voucher: str) -> None:
    (by_caller,) = _rules(_item(voucher))
    assert (by_caller.op, by_caller.voucher, by_caller.callers, by_caller.operators) == (
        "arap_unverify",
        voucher,
        (_APP,),
        (),
    )
    (by_op,) = _rules(_item(voucher, who={"operators": ["op009"]}))
    assert (by_op.op, by_op.voucher, by_op.operators, by_op.callers) == ("arap_unverify", voucher, ("op009",), ())


@pytest.mark.parametrize(
    ("voucher", "text"),
    (
        (None, "voucher 在 op=arap_unverify 时必须给出"),
        ("dispatch", "voucher 在 op=arap_unverify 时只能是"),
        ("sale_order", "voucher 在 op=arap_unverify 时只能是"),
        ("SALE_INVOICE", "voucher 在 op=arap_unverify 时只能是"),
        ("", "voucher 在 op=arap_unverify 时只能是"),
        (1, "voucher 在 op=arap_unverify 时只能是"),
    ),
)
def test_voucher_is_required_and_limited(voucher, text: str) -> None:
    _exits(json.dumps([_item(voucher)]), _RO, text)


# ---- allows / match_of ----


@pytest.mark.parametrize(("voucher", "other"), ((_SALE, _PUR), (_PUR, _SALE)))
def test_allows_only_its_own_kind_and_action(voucher: str, other: str) -> None:
    rules = _rules(_item(voucher))
    assert match_of(rules, _ACTION, _ask(voucher), _APP) == "caller"
    assert allows(rules, _ACTION, _ask(voucher, dry_run=True), _APP) is True
    for action in ("arap_verify", "verify", "unverify", None, ""):
        assert allows(rules, _ACTION, _ask(voucher, action), _APP) is False, action
    assert allows(rules, _ACTION, _ask(other), _APP) is False
    assert allows(rules, "co:vouchers/arap_unverify", _ask(voucher), _APP) is False
    assert allows(rules, "co:vouchers/delete", {**_WHO, "type": voucher}, _APP) is False
    assert allows(rules, _ACTION, _ask(voucher), "tool") is False
    assert allows(rules, _ACTION, _ask(voucher), None) is False


def test_operator_row_matches_only_its_operators() -> None:
    rules = _rules(_item(_SALE, who={"operators": ["op009"]}))
    assert match_of(rules, _ACTION, _ask(_SALE, operator="OP009"), _APP) == "operator"
    assert allows(rules, _ACTION, _ask(_SALE, operator="op001"), _APP) is False


def test_does_not_imply_or_get_implied_by_other_voucher_ops() -> None:
    for other_op in ("arap_verify", "verify", "delete"):
        rules = _rules(_item(_SALE, op=other_op))
        assert allows(rules, _ACTION, _ask(_SALE, "arap_unverify"), _APP) is False, other_op
    assert allows(_rules(_item(_PUR, op="arap_verify")), _ACTION, _ask(_PUR, "arap_unverify"), _APP) is False


def test_forged_rows_do_not_widen() -> None:
    stray = ReadOnlyException(("803",), (), "vouchers", "arap_unverify", None, "dispatch", callers=(_APP,))
    assert allows((stray,), _ACTION, _ask("dispatch"), _APP) is False


# ---- 闸门（走真实路由） ----


@pytest.mark.parametrize(("voucher", "other"), ((_SALE, _PUR), (_PUR, _SALE)))
def test_arap_unverify_over_http(capsys, voucher: str, other: str) -> None:
    fake = DryBridge()
    client = _gated(fake, read_only_exceptions=_rules(_item(voucher)), trust=(entry(name=_APP),))
    ok = client.post(_VERIFY, json=_login(operator="op001", type=voucher, id=1000000001, action="arap_unverify"))
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, _VERIFY)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    assert (line["type"], line["op"]) == (voucher, "unverify")
    dry = client.post(
        _VERIFY, json=_login(operator="op001", type=voucher, id=1000000001, action="arap_unverify", dry_run=True)
    )
    assert dry.status_code == 200, dry.text
    idem = client.post(
        _VERIFY,
        json=_login(operator="op001", type=voucher, id=1000000001, action="arap_unverify"),
        headers={"Idempotency-Key": f"unv-{voucher}"},
    )
    assert idem.status_code == 200, idem.text
    # 其他 action、其他单据类型、删除都被拒。
    for action in ("arap_verify", "verify", "unverify"):
        _refused(client.post(_VERIFY, json=_login(operator="op001", type=voucher, id=1, action=action)))
    _refused(client.post(_VERIFY, json=_login(operator="op001", type=other, id=1, action="arap_unverify")))
    _refused(client.post("/v1/co/vouchers/delete", json=_login(operator="op001", type=voucher, id=1)))
    assert len(fake.calls) == 3
