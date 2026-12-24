"""只读例外 type=vouchers 的各操作经 HTTP 的放行与拒绝（配置解析与规则匹配见 test_readonly_exceptions_voucher_ops）。"""

from __future__ import annotations

import json

from tests.test_co_dryrun import DryBridge
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from tests.test_readonly_exceptions_voucher_ops import _BASE, _ask, _rule
from u8co_api.readonly_exceptions import allows

# ---- 闸门（走真实路由） ----

_SO_CREATE = _login(operator="op009", type="sale_order", head={"a": "b"}, lines=[{"a": 1}])


def test_create_rule_admits_sale_order_create_and_its_dry_run() -> None:
    fake = DryBridge()
    client = _gated(fake, read_only_exceptions=_rule("create", "sale_order"))
    ok = client.post("/v1/co/vouchers/create", json=_SO_CREATE)
    assert ok.status_code == 200, ok.text
    dry = client.post("/v1/co/vouchers/create", json={**_SO_CREATE, "dry_run": True})
    assert dry.status_code == 200, dry.text
    assert [call[0] for call in fake.calls] == ["/v1/vouchers/create", "/v1/vouchers/create"]


def test_create_rule_refuses_other_types_routes_and_operators() -> None:
    fake = DryBridge()
    client = _gated(fake, read_only_exceptions=_rule("create", "sale_order"))
    _refused(client.post("/v1/co/vouchers/create", json={**_SO_CREATE, "operator": "op001"}))
    # 发货单新增在请求模型里另有必填字段（无来源单据校验），HTTP 层用采购订单代表「其它单据类型」；dispatch 见 allows 用例。
    other = {**_SO_CREATE, "type": "purchase_order"}
    _refused(client.post("/v1/co/vouchers/create", json=other))
    _refused(client.post("/v1/co/vouchers/create", json={**other, "dry_run": True}))
    _refused(client.post("/v1/co/vouchers/delete", json=_login(operator="op009", type="sale_order", id=1)))
    lock = _login(operator="op009", type="sale_order", id=1, action="lock")
    _refused(client.post("/v1/co/vouchers/lock", json=lock))
    verify = _login(operator="op009", type="sale_order", id=1, action="verify")
    _refused(client.post("/v1/co/vouchers/verify", json=verify))
    _refused(client.post("/v1/co/sale-orders/verify", json=_login(operator="op009", id=1, action="verify")))
    _refused(client.post("/v1/co/dispatches/verify", json=_login(operator="op009", id=1, action="verify")))
    assert fake.calls == []


def test_verify_rule_admits_verify_and_unverify_of_the_listed_voucher() -> None:
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rule("verify", "sale_order"))
    for action in ("verify", "unverify"):
        body = _login(operator="op009", type="sale_order", id=1, action=action)
        ok = client.post("/v1/co/vouchers/verify", json=body)
        assert ok.status_code == 200, ok.text
    dispatch = _login(operator="op009", type="dispatch", id=1, action="verify")
    _refused(client.post("/v1/co/vouchers/verify", json=dispatch))
    assert len(fake.calls) == 2


def test_close_and_update_rules_admit_their_own_route_only() -> None:
    fake = FakeBridge()
    rules = _rule("close", "sale_order") + _rule("update", "sale_order")
    client = _gated(fake, read_only_exceptions=rules)
    close = _login(operator="op009", type="sale_order", id=1, action="close")
    assert client.post("/v1/co/vouchers/close", json=close).status_code == 200
    _refused(client.post("/v1/co/vouchers/close", json={**close, "action": "open"}))
    update = _login(operator="op009", type="sale_order", id=1, head={"cMemo": "a"})
    assert client.post("/v1/co/vouchers/update", json=update).status_code == 200
    _refused(client.post("/v1/co/vouchers/create", json=_SO_CREATE))
    assert len(fake.calls) == 2


def test_idempotent_replay_follows_the_same_rule() -> None:
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rule("create", "sale_order"))
    other = {**_SO_CREATE, "type": "purchase_order"}
    _refused(client.post("/v1/co/vouchers/create", json=other, headers={"Idempotency-Key": "replay-ro-other"}))
    assert fake.calls == []


def test_delete_rules_admit_sale_order_and_dispatch_delete_and_their_dry_run() -> None:
    fake = DryBridge()
    client = _gated(fake, read_only_exceptions=_rule("delete", "sale_order") + _rule("delete", "dispatch"))
    for kind in ("sale_order", "dispatch"):
        body = _login(operator="op009", type=kind, id=1)
        ok = client.post("/v1/co/vouchers/delete", json=body)
        assert ok.status_code == 200, ok.text
        dry = client.post("/v1/co/vouchers/delete", json={**body, "dry_run": True})
        assert dry.status_code == 200, dry.text
    assert [call[0] for call in fake.calls] == ["/v1/vouchers/delete"] * 4
    assert [call[1].get("dry_run") is True for call in fake.calls] == [False, True, False, True]


def test_delete_rule_refuses_other_types_operators_and_routes() -> None:
    fake = DryBridge()
    client = _gated(fake, read_only_exceptions=_rule("delete", "sale_order"))
    # 销售发票、发货单可以开放但没配置；其它操作员不放行；预演同样拒绝。
    for kind in ("sale_invoice", "dispatch"):
        body = _login(operator="op009", type=kind, id=1)
        _refused(client.post("/v1/co/vouchers/delete", json=body))
        _refused(client.post("/v1/co/vouchers/delete", json={**body, "dry_run": True}))
    _refused(client.post("/v1/co/vouchers/delete", json=_login(operator="op001", type="sale_order", id=1)))
    _refused(client.post("/v1/co/vouchers/create", json=_SO_CREATE))
    close = _login(operator="op009", type="sale_order", id=1, action="close")
    _refused(client.post("/v1/co/vouchers/close", json=close))
    lock = _login(operator="op009", type="sale_order", id=1, action="lock")
    _refused(client.post("/v1/co/vouchers/lock", json=lock))
    assert fake.calls == []


_GEN = _login(operator="op009", type="dispatch", id=1, lines=[{"source_line_id": 1, "quantity": 1}])


def test_generate_rule_over_http_tells_omitted_from_null_source() -> None:
    # 省略 source_type 即缺省来源 sale_order，放行；显式 null 在请求模型里 400，不会被 exclude_none 抹成「省略」
    # 而穿过只读例外（与桥一致：桥对出现的 null 不放行、生单校验 400）。
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rule("generate", "dispatch"))
    ok = client.post("/v1/co/vouchers/generate", json=_GEN)
    assert ok.status_code == 200, ok.text
    assert client.post("/v1/co/vouchers/generate", json={**_GEN, "source_type": "sale_order"}).status_code == 200
    denied = client.post("/v1/co/vouchers/generate", json={**_GEN, "source_type": None})
    assert denied.status_code == 400, denied.text
    assert denied.json()["error"]["code"] == "bad_request"
    assert denied.json()["error"]["field"] == "source_type"
    dry = client.post("/v1/co/vouchers/generate", json={**_GEN, "source_type": None, "dry_run": True})
    assert dry.status_code == 400, dry.text
    assert len(fake.calls) == 2
    assert "source_type" not in fake.calls[0][1]


_INV = _login(operator="op009", type="sale_invoice", id=1, lines=[{"source_line_id": 1, "quantity": 1, "cbdefine1": "1.2"}])
_INV_MANY = _login(
    operator="op009",
    type="sale_invoice",
    sources=[
        {"id": 1, "lines": [{"source_line_id": 11, "quantity": 2}]},
        {"id": 2, "lines": [{"source_line_id": 21, "quantity": 1, "cbdefine1": "1.05"}]},
    ],
)


def test_sale_invoice_rules_over_http() -> None:
    fake = DryBridge()
    rules = _rule("generate", "sale_invoice") + _rule("verify", "sale_invoice")
    client = _gated(fake, read_only_exceptions=rules)
    for body in (_INV, {**_INV, "source_type": "dispatch"}, _INV_MANY, {**_INV_MANY, "dry_run": True}):
        ok = client.post("/v1/co/vouchers/generate", json=body)
        assert ok.status_code == 200, ok.text
    for action in ("verify", "unverify"):
        body = _login(operator="op009", type="sale_invoice", id=1, action=action)
        assert client.post("/v1/co/vouchers/verify", json=body).status_code == 200
    _refused(client.post("/v1/co/vouchers/verify", json=_login(operator="op009", type="sale_invoice", id=1, action="arap_verify")))
    red = {**_INV, "source_type": "sale_return", "lines": [{"source_line_id": 1, "quantity": 1}]}
    _refused(client.post("/v1/co/vouchers/generate", json=red))
    _refused(client.post("/v1/co/vouchers/generate", json=_GEN))
    _refused(client.post("/v1/co/vouchers/delete", json=_login(operator="op009", type="sale_invoice", id=1)))
    assert len(fake.calls) == 6
    assert fake.calls[2][1]["sources"][1]["lines"][0]["cbdefine1"] == "1.05"
    assert "id" not in fake.calls[2][1] and "lines" not in fake.calls[2][1]


def test_dispatch_update_and_sale_out_generate_rules_over_http() -> None:
    fake = DryBridge()
    rules = _rule("update", "dispatch") + _rule("generate", "sale_out")
    client = _gated(fake, read_only_exceptions=rules)
    update = _login(operator="op009", type="dispatch", id=1, head={"chdefine1": "DEMO-001", "chdefine4": 1.5})
    out = _login(operator="op009", type="sale_out", id=1)
    for path, body in (("update", update), ("generate", out), ("generate", {**out, "source_type": "dispatch"})):
        for dry in (False, True):
            ok = client.post("/v1/co/vouchers/" + path, json={**body, "dry_run": dry})
            assert ok.status_code == 200, ok.text
    red = {**out, "source_type": "sale_return", "lines": [{"source_line_id": 1, "quantity": 1}]}
    _refused(client.post("/v1/co/vouchers/generate", json=red))
    _refused(client.post("/v1/co/vouchers/update", json={**update, "type": "sale_order"}))
    _refused(client.post("/v1/co/vouchers/generate", json=_GEN))
    verify = _login(operator="op009", type="dispatch", id=1, action="verify")
    _refused(client.post("/v1/co/vouchers/verify", json=verify))
    assert [call[0] for call in fake.calls] == ["/v1/vouchers/update"] * 2 + ["/v1/vouchers/generate"] * 4
    assert fake.calls[0][1]["head"] == {"chdefine1": "DEMO-001", "chdefine4": 1.5}


def test_null_source_is_refused_on_writable_accounts_too() -> None:
    fake = FakeBridge()
    client = _gated(fake, read_only_accounts=(), read_only_exceptions=())
    denied = client.post("/v1/co/vouchers/generate", json={**_GEN, "source_type": None})
    assert denied.status_code == 400, denied.text
    assert fake.calls == []


# ---- 操作员比较：只忽略 ASCII 大小写（与桥 AsciiIgnoreCase 一致） ----


def test_ascii_fold_is_the_only_operator_rule() -> None:
    from u8co_api.readonly_exceptions import ascii_fold

    assert ascii_fold("OP009") == "op009"
    assert ascii_fold("opß") != ascii_fold("opss")
    assert ascii_fold("opß") != ascii_fold("OPSS")
    assert ascii_fold("opK") != ascii_fold("opk")  # Kelvin 符号不是 K
    assert ascii_fold("opÉ") != ascii_fold("opé")


def test_sharp_s_operator_matches_only_itself() -> None:
    rules = _rule("create", "sale_order", operators=["opß"])
    assert allows(rules, "co:vouchers/create", _ask("sale_order", operator="opß")) is True
    for other in ("opss", "OPSS", "opSS", "opẞ"):
        assert allows(rules, "co:vouchers/create", _ask("sale_order", operator=other)) is False, other


def test_operator_duplicates_use_the_same_rule() -> None:
    (item,) = _rule("create", "sale_order", operators=["opß", "opss"])
    assert item.operators == ("opß", "opss")
    _exits(json.dumps([{**_BASE, "op": "create", "voucher": "sale_order", "operators": ["opA", "opa"]}]), _RO, "重复")


def test_sharp_s_over_http_is_refused_for_ss() -> None:
    fake = FakeBridge()
    client = _gated(fake, read_only_exceptions=_rule("create", "sale_order", operators=["opß"]))
    _refused(client.post("/v1/co/vouchers/create", json={**_SO_CREATE, "operator": "opss"}))
    assert fake.calls == []
