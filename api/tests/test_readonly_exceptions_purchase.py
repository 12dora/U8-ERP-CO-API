"""只读例外的采购部分：采购订单新增 / 审核 / 弃审 / 删除，采购入库单参照采购订单生单 / 审核 / 弃审 / 删除、
采购发票参照采购入库单生单 / 复核 / 弃复 / 删除
，以及存货新增（archives/create，可按 callers）。各项互不连带；采购入库单参照到货单、质量单据、
采购退货单仍拒绝；修改、关闭等没登记的操作写进配置启动失败；读路由（reports/close_status）不受只读名单影响。
假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _CREATE, _DELETE, _RO, _UPDATE, _exits, _gated, _refused
from u8co_api.co_gen_source import SOURCES
from u8co_api.readonly_exceptions import allows, match_of, parse_exceptions

_APP = "app-a"
_PO = "purchase_order"
_PIN = "purchase_in"
_PINV = "purchase_invoice"
_INV = "inventory"
_GEN = "co:vouchers/generate"
_ARC_CREATE = "co:archives/create"
_WHO = {"acc": "803", "operator": "op001"}
_BY_CALLER = {"accounts": ["803"], "callers": [_APP]}
_BY_OPERATOR = {"accounts": ["803"], "operators": ["op009"]}
# (op, 单据类型, 能放行的请求体（type 之外的部分）)
_PAIRS = (
    ("create", _PO, {}),
    ("verify", _PO, {"action": "verify"}),
    ("verify", _PO, {"action": "unverify"}),
    ("delete", _PO, {}),
    ("generate", _PIN, {}),
    ("generate", _PIN, {"source_type": _PO}),
    ("verify", _PIN, {"action": "verify"}),
    ("verify", _PIN, {"action": "unverify"}),
    ("delete", _PIN, {}),
    ("update", _PIN, {}),
    ("generate", _PINV, {}),
    ("generate", _PINV, {"source_type": _PIN}),
    ("verify", _PINV, {"action": "verify"}),
    ("verify", _PINV, {"action": "unverify"}),
    ("delete", _PINV, {}),
)
_RULES = tuple(dict.fromkeys((op, kind) for op, kind, _ in _PAIRS))


def _parse(*items: dict) -> tuple:
    return parse_exceptions(json.dumps(items), _RO)


def _voucher(op: str, kind: str, who: dict = _BY_CALLER) -> dict:
    return {**who, "type": "vouchers", "op": op, "voucher": kind}


def _archive(kinds: list[str], who: dict = _BY_CALLER, op: str = "create") -> dict:
    return {**who, "type": "archives", "op": op, "archives": kinds}


def _ask(kind: str, **extra) -> dict:
    return {**_WHO, "type": kind, **extra}


def _full_set() -> tuple:
    return _parse(*(_voucher(op, kind) for op, kind in _RULES), _archive([_INV]))


# ---- 登记与解析 ----


@pytest.mark.parametrize("who", (_BY_CALLER, _BY_OPERATOR))
@pytest.mark.parametrize(("op", "kind"), _RULES)
def test_each_pair_parses_for_callers_and_operators(op: str, kind: str, who: dict) -> None:
    item = _voucher(op, kind, who)
    (rule,) = _parse(item)
    assert rule.summary() == item


@pytest.mark.parametrize(
    ("op", "kind"),
    (("create", _PIN), ("generate", _PO), ("update", _PO), ("close", _PO), ("change", _PIN),
     ("create", _PINV), ("update", _PINV), ("close", _PINV), ("change", _PINV)),
)
def test_unregistered_purchase_pairs_stop_the_process(op: str, kind: str) -> None:
    _exits(json.dumps([_voucher(op, kind)]), _RO, f"voucher 在 op={op} 时只能是")


# ---- allows ----


@pytest.mark.parametrize(("op", "kind", "extra"), _PAIRS)
def test_each_pair_opens_only_itself(op: str, kind: str, extra: dict) -> None:
    rules = _parse(_voucher(op, kind))
    path = "co:vouchers/" + op
    assert match_of(rules, path, _ask(kind, **extra), _APP) == "caller"
    assert allows(rules, path, _ask(kind, **extra, dry_run=True), _APP) is True
    for trust in ("tool", "APP-A", None):
        assert allows(rules, path, _ask(kind, **extra), trust) is False, trust
    assert allows(rules, path, {**_ask(kind, **extra), "acc": "801"}, _APP) is False
    for other in (_PO, _PIN, _PINV, "arrival", "sale_order", "Purchase_Order"):
        if other != kind:
            assert allows(rules, path, _ask(other, **extra), _APP) is False, other
    for route in ("create", "update", "close", "verify", "generate", "delete", "change", "lock"):
        if route != op:
            assert allows(rules, "co:vouchers/" + route, _ask(kind, **extra), _APP) is False, route


def test_generate_purchase_in_only_from_purchase_order() -> None:
    rules = _parse(_voucher("generate", _PIN))
    others = [source for source in SOURCES[_PIN] if source != _PO]
    assert others
    for source in (*others, "Purchase_Order", "", None, 1):
        assert allows(rules, _GEN, _ask(_PIN, source_type=source), _APP) is False, source


def test_generate_purchase_invoice_only_from_purchase_in() -> None:
    rules = _parse(_voucher("generate", _PINV))
    for source in (_PO, "arrival", "purchase_return", "Purchase_In", "", None, 1):
        assert allows(rules, _GEN, _ask(_PINV, source_type=source), _APP) is False, source


def test_verify_takes_only_verify_and_unverify() -> None:
    for kind in (_PO, _PIN, _PINV):
        rules = _parse(_voucher("verify", kind))
        for action in ("arap_verify", "arap_unverify", "close", "Verify", None):
            assert allows(rules, "co:vouchers/verify", _ask(kind, action=action), _APP) is False, action


# ---- 存货新增 ----


def test_inventory_create_accepts_callers_and_operators() -> None:
    for who, kind in ((_BY_CALLER, "caller"), (_BY_OPERATOR, "operator")):
        item = _archive([_INV], who)
        rules = _parse(item)
        assert rules[0].summary() == item
        body = {"acc": "803", "operator": "op009", "archive": _INV}
        assert match_of(rules, _ARC_CREATE, body, _APP) == kind


def test_inventory_create_opens_nothing_else() -> None:
    rules = _parse(_archive([_INV]))
    body = {**_WHO, "archive": _INV}
    assert allows(rules, _ARC_CREATE, body, "tool") is False
    assert allows(rules, _ARC_CREATE, body) is False
    assert allows(rules, _ARC_CREATE, {**body, "acc": "801"}, _APP) is False
    for archive in ("customer", "district_class", "vendor", "inventory_class", "Inventory", None, [_INV]):
        assert allows(rules, _ARC_CREATE, {**body, "archive": archive}, _APP) is False, archive
    for op in ("update", "delete", "customer_fields"):
        assert allows(rules, "co:archives/" + op, body, _APP) is False, op


@pytest.mark.parametrize("who", (_BY_CALLER, _BY_OPERATOR))
def test_inventory_delete_and_update_cannot_be_opened(who: dict) -> None:
    _exits(json.dumps([_archive([_INV], who, "delete")]), _RO, "不能开放 op=delete")
    _exits(json.dumps([_archive([_INV], who, "update")]), _RO, "op 在 type=archives 时只能是")


# ---- 闸门（走真实路由） ----

_LINE = {"source_line_id": 1, "quantity": 1}
_PO_CREATE = _login(type=_PO, head={"cvencode": "S900001", "cdepcode": "D901"}, lines=[{"cinvcode": "I0002", "iquantity": 1, "itaxprice": 1}])
_PIN_GEN = _login(type=_PIN, id=1, source_type=_PO, head={"cwhcode": "01"}, lines=[_LINE])
_PINV_GEN = _login(type=_PINV, id=1, source_type=_PIN, head={"cpbvcode": "DEMO-001"}, lines=[_LINE])
_INV_CREATE = _login(archive=_INV, code="I0002", template="I0001", fields={"name": "示例存货乙", "start_date": "2026-01-01"})
_OPEN = (
    ("/v1/co/vouchers/create", _PO_CREATE),
    ("/v1/co/vouchers/verify", _login(type=_PO, id=1, action="verify")),
    ("/v1/co/vouchers/verify", _login(type=_PO, id=1, action="unverify")),
    ("/v1/co/vouchers/delete", _login(type=_PO, id=1)),
    ("/v1/co/vouchers/generate", _PIN_GEN),
    ("/v1/co/vouchers/verify", _login(type=_PIN, id=1, action="verify")),
    ("/v1/co/vouchers/verify", _login(type=_PIN, id=1, action="unverify")),
    ("/v1/co/vouchers/delete", _login(type=_PIN, id=1)),
    ("/v1/co/vouchers/generate", _PINV_GEN),
    ("/v1/co/vouchers/verify", _login(type=_PINV, id=1, action="verify")),
    ("/v1/co/vouchers/verify", _login(type=_PINV, id=1, action="unverify")),
    ("/v1/co/vouchers/delete", _login(type=_PINV, id=1)),
    (_CREATE, _INV_CREATE),
)
_ARAP = {**_BY_CALLER, "type": "arap", "voucher": _PINV}
_AP_VOUCHER = "/v1/co/arap/voucher"
# 应付侧：(路径, 请求体, 放行它的那一条例外)。sign 是凭证类别，任一类别都按同一条例外放行。
_AP_OPEN = (
    ("/v1/co/vouchers/verify", _login(type=_PINV, id=1, action="arap_verify"), _voucher("arap_verify", _PINV)),
    ("/v1/co/vouchers/verify", _login(type=_PINV, id=1, action="arap_unverify"), _voucher("arap_unverify", _PINV)),
    *(
        (_AP_VOUCHER, _login(flag="AP", type=_PINV, id=1, **sign), {**_ARAP, "op": "voucher"})
        for sign in ({}, {"sign": "收"}, {"sign": "付"}, {"sign": "转"}, {"sign": "记"})
    ),
    ("/v1/co/arap/voucher/delete", _login(flag="AP", type=_PINV, pz_id="AP0000000000001"), {**_ARAP, "op": "voucher_delete"}),
)


def _app(fake, rules: tuple):
    return _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))


@pytest.mark.parametrize(("path", "body"), _OPEN)
def test_full_set_over_http(path: str, body: dict, capsys) -> None:
    fake = DryBridge()
    client = _app(fake, _full_set())
    for dry in ({}, {"dry_run": True}):
        ok = client.post(path, json={**body, **dry})
        assert ok.status_code == 200, ok.text
    assert audit_line(capsys.readouterr().out, path)["read_only_match"] == "caller"
    assert [call[1]["caller_trust"] for call in fake.calls] == [_APP, _APP]
    # 别的信任项（缺省 tool）、没有例外的只读账套：同一请求 403，不到桥。
    _refused(_gated(fake, read_only_exceptions=_full_set()).post(path, json=body))
    _refused(_app(fake, ()).post(path, json=body))
    assert len(fake.calls) == 2


@pytest.mark.parametrize(("path", "body", "row"), _AP_OPEN)
def test_payable_side_of_purchase_invoice_over_http(path: str, body: dict, row: dict) -> None:
    fake = DryBridge()
    ok = _app(fake, _parse(row)).post(path, json=body)
    assert ok.status_code == 200, ok.text
    sent = fake.calls[-1][1]
    assert sent.get("sign") == body.get("sign") and sent.get("flag") == body.get("flag")
    # 只有生单、复核、删除的例外：应付审核、制单、取消制单仍 403。
    _refused(_app(fake, _full_set()).post(path, json=body))
    assert len(fake.calls) == 1


def test_full_set_leaves_the_rest_closed_over_http() -> None:
    fake = FakeBridge()
    client = _app(fake, _full_set())
    for path, body in (
        ("/v1/co/vouchers/update", _login(type=_PO, id=1, head={"cmemo": "a"})),
        ("/v1/co/vouchers/close", _login(type=_PO, id=1, action="close")),
        ("/v1/co/vouchers/generate", {**_PIN_GEN, "source_type": "arrival"}),
        ("/v1/co/vouchers/update", _login(type=_PINV, id=1, head={"cpbvmemo": "a"})),
        ("/v1/co/vouchers/create", {**_PO_CREATE, "type": "sale_order"}),
        ("/v1/co/vouchers/delete", _login(type="sale_order", id=1)),
        (_CREATE, {**_INV_CREATE, "archive": "customer", "template": None}),
        (_UPDATE, _login(archive=_INV, code="I0002", fields={"name": "示例"})),
        (_DELETE, _login(archive=_INV, code="I0002")),
    ):
        _refused(client.post(path, json={key: value for key, value in body.items() if value is not None}))
    assert fake.calls == []


def test_close_status_is_readable_on_a_read_only_account() -> None:
    fake = FakeBridge()
    for rules in ((), _full_set()):
        ok = _gated(fake, read_only_exceptions=rules).post("/v1/co/reports/close_status", json=_login())
        assert ok.status_code == 200, ok.text
    assert [call[0] for call in fake.calls] == ["/v1/reports/close_status"] * 2
