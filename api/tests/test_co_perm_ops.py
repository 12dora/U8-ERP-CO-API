"""写入操作的权限自检 perm/check_operations：只读例外展开成操作编号、检查范围、转发、收窄和权限。假桥在本机。"""

from __future__ import annotations

import json
import re
from pathlib import Path

import pytest
from tests.support import base_claims, entry
from tests.test_co_gate import _HEX, FakeBridge, _client
from u8co_api.co_access import ACCESS, PERM_EVALUATE
from u8co_api.co_client import CoBridge
from u8co_api.co_perm_ops import _MAX_CHECKS, _MAX_OPERATORS, Ask, batches, opened_ids, plan_of
from u8co_api.errors import ApiError
from u8co_api.readonly_exceptions import parse_exceptions
from u8co_api.trust import OperatorRule

_PATH = "/v1/co/perm/check_operations"
_CATALOG = Path(__file__).resolve().parents[2] / "co/bridge/res/write-perm-catalog.json"
_BRIDGE = _CATALOG.parents[1] / "src/PermCheckOps.cs"
_UNDECLARED = "workflow/approve:qm_incoming_check"


def _rules(*items: dict):
    base = {"accounts": ["801"]}
    return parse_exceptions(json.dumps([{**base, **item} for item in items]), ("801", "803"))


def _ids(**item) -> tuple[str, ...]:
    return opened_ids(_rules({"operators": ["op001"], **item})[0])


class PermBridge(FakeBridge):
    """每个操作都报缺权限，便于核对收窄；_UNDECLARED 没有登记依据；op009 报停用。"""

    def check_operations(self, payload: dict) -> dict:
        self.calls.append(("check", payload))
        if self.error is not None:
            raise self.error
        need = {"any_of": [{"code": "XX01", "title": "示例权限"}], "source": "u8"}
        rows = [
            {
                "operator": code,
                "user": "disabled" if code == "op009" else "active",
                "supervisor": False,
                "operations": []
                if code == "op009"
                else [{"id": one, "missing": [need]} for one in payload["operations"] if one != _UNDECLARED],
            }
            for code in payload["operators"]
        ]
        account = {"acc": payload["accounts"][0], "operators": rows}
        if _UNDECLARED in payload["operations"]:
            account["undeclared"] = [_UNDECLARED]
        return {"ok": True, "year": payload["year"], "accounts": [account]}


def _call(fake: FakeBridge, body: dict, rules=(), trust=None, **extra):
    trust = trust or (entry(perm_evaluate=True),)
    client = _client(
        fake,
        claims=base_claims(u8co_read=True),
        trust=trust,
        co_accounts=("801", "803"),
        read_only_accounts=("801", "803"),
        read_only_exceptions=rules,
        **extra,
    )
    return client.post(_PATH, json=body)


def _found(reply) -> dict:
    return {
        (account["acc"], row["operator"]): [one["id"] for one in row["operations"]]
        for account in reply.json()["accounts"]
        for row in account["operators"]
    }


@pytest.mark.parametrize(
    ("item", "expected"),
    [
        ({"type": "vouchers", "op": "create", "voucher": "sale_order"}, ("vouchers/create:sale_order",)),
        (
            {"type": "vouchers", "op": "verify", "voucher": "dispatch"},
            ("vouchers/verify#verify:dispatch", "vouchers/verify#unverify:dispatch"),
        ),
        (
            {"type": "vouchers", "op": "arap_verify", "voucher": "sale_invoice"},
            ("vouchers/verify#arap_verify:sale_invoice",),
        ),
        ({"type": "vouchers", "op": "close", "voucher": "sale_order"}, ("vouchers/close#close:sale_order",)),
        ({"type": "vouchers", "op": "generate", "voucher": "dispatch"}, ("vouchers/generate:dispatch<-sale_order",)),
        (
            {"type": "vouchers", "op": "generate_return", "voucher": "sale_out"},
            ("vouchers/generate:sale_out<-sale_return",),
        ),
        ({"type": "vouchers", "op": "head_fix"}, ("vouchers/head_fix:dispatch",)),
        ({"type": "arap", "op": "voucher", "voucher": "ar_bill"}, ("arap/voucher:ar_bill+mixed",)),
        ({"type": "arap", "op": "writeoff", "voucher": "ap_payment"}, ("arap/writeoff:ap_payment",)),
        ({"type": "arap", "op": "writeoff_cancel", "voucher": "ar_receipt"}, ("arap/writeoff/cancel:AR",)),
        ({"type": "workflow", "op": "approve", "voucher": "qm_incoming_check"}, ("workflow/approve:qm_incoming_check",)),
        ({"type": "archives", "op": "customer_person"}, ("archives/customer_person",)),
        (
            {"type": "archives", "op": "create", "archives": ["customer", "inventory"]},
            ("archives/create:customer", "archives/create:inventory"),
        ),
    ],
)
def test_opened_ids_are_in_the_bridge_catalog(item: dict, expected: tuple[str, ...]) -> None:
    listed = {row["id"] for row in json.loads(_CATALOG.read_text(encoding="utf-8"))["operations"]}
    assert _ids(**item) == expected
    assert set(expected) <= listed


def test_catalog_rows_name_their_source() -> None:
    rows = json.loads(_CATALOG.read_text(encoding="utf-8"))["operations"]
    assert [row["id"] for row in rows] == sorted({row["id"] for row in rows})
    for row in rows:
        assert set(row) <= {"id", "bridge", "u8", "undeclared"}
        assert ("undeclared" in row) != ("bridge" in row or "u8" in row), row["id"]
        assert all(group["any"] and group["from"] for group in row.get("u8", [])), row["id"]


def test_invoice_types_with_their_own_rights_are_separate_groups() -> None:
    rows = json.loads(_CATALOG.read_text(encoding="utf-8"))["operations"]
    prefixes = {"SA0303020": "专用发票", "SA0303030": "普通发票", "PU043001": "专用发票", "PU043002": "普通发票",
                "PU043004": "红字采购专用发票", "PU043005": "红字采购普通发票",
                "PU043003": "运费发票", "PU043006": "红字运费发票"}
    seen = 0
    for row in rows:
        for group in row.get("u8", []):
            expected = {prefixes.get(code[:9]) or prefixes.get(code[:8]) for code in group["any"]}
            assert expected == {group.get("subtype")}, row["id"]
            seen += group.get("subtype") is not None
        named = [group.get("subtype") for group in row.get("u8", []) if group.get("subtype")]
        assert named.count("专用发票") == named.count("普通发票"), row["id"]
        assert named.count("红字采购专用发票") == named.count("红字采购普通发票"), row["id"]
    assert seen > 0


def test_component_rights_are_separate_groups_by_audit_state() -> None:
    rows = {row["id"]: row for row in json.loads(_CATALOG.read_text(encoding="utf-8"))["operations"]}
    change = ("已审核订单", ["write:production_order:change_audited"])
    parts = [
        ("未审核订单", ["write:production_order:components"]),
        ("已审核订单", ["write:production_order:components_audited"]),
        change,
    ]
    for suffix, expected in (("", [change]), ("+allocations", parts), ("+components", parts)):
        groups = rows["vouchers/update:production_order" + suffix]["bridge"][1:]
        assert [(group["subtype"], group["any"]) for group in groups] == expected


def test_defaults_follow_the_exceptions_and_each_operator_keeps_its_own_operations() -> None:
    rules = _rules(
        {"operators": ["op001"], "type": "vouchers", "op": "create", "voucher": "sale_order"},
        {"operators": ["OP001", "op002"], "type": "vouchers", "op": "change", "voucher": "dispatch"},
    )
    fake = PermBridge()
    reply = _call(fake, {"year": 2026}, rules)
    assert reply.status_code == 200, reply.text
    # 桥一次收到合并后的范围；op001 与 OP001 是同一个操作员。
    assert fake.calls == [
        (
            "check",
            {
                "year": 2026,
                "accounts": ["801"],
                "operators": ["op001", "op002"],
                "operations": ["vouchers/change:dispatch", "vouchers/create:sale_order"],
            },
        )
    ]
    assert _found(reply) == {
        ("801", "op001"): ["vouchers/change:dispatch", "vouchers/create:sale_order"],
        ("801", "op002"): ["vouchers/change:dispatch"],
    }
    assert "unscoped" not in reply.json()


def test_callers_take_operators_from_trust_or_request() -> None:
    rules = _rules({"callers": ["app-a", "app-b"], "type": "vouchers", "op": "create", "voucher": "sale_order"})
    trust = (
        entry(perm_evaluate=True),
        entry(name="app-a", audience="a", operators=OperatorRule(frozenset({"op001", "op002"}), frozenset({"op002"}))),
        entry(name="app-b", audience="b"),
    )
    reply = _call(PermBridge(), {}, rules, trust)
    assert _found(reply) == {("801", "op001"): ["vouchers/create:sale_order"]}
    assert reply.json()["unscoped"] == [
        {"accounts": ["801"], "caller": "app-b", "operations": ["vouchers/create:sale_order"]}
    ]
    # 请求给了操作员：app-a 不许用的不查，app-b 不限。
    given = plan_of(Ask(("801",), ("op002", "op003")), rules, trust)
    assert given.unscoped == [] and set(given.checks["801"]) == {"op002", "op003"}
    only_a = _rules({"callers": ["app-a"], "type": "vouchers", "op": "create", "voucher": "sale_order"})
    assert plan_of(Ask(("801",), ("op002",)), only_a, trust).checks == {}


def test_a_trust_entry_is_only_checked_on_its_own_accounts() -> None:
    item = {"accounts": ["801", "803"], "type": "vouchers", "op": "create", "voucher": "sale_order"}
    ids = ["vouchers/create:sale_order"]
    allow = OperatorRule(frozenset({"op002"}), frozenset())
    trust = (
        entry(name="app-a", audience="a", accounts=("803",), operators=allow),
        entry(name="app-b", audience="b", accounts=("803",)),
    )
    rules = _rules({**item, "callers": ["app-a", "app-b"]})
    plan = plan_of(Ask(("801", "803")), rules, trust)
    assert plan.checks == {"803": {"op002": set(ids)}}
    assert plan.unscoped == [{"accounts": ["803"], "caller": "app-b", "operations": ids}]
    # 两个信任项都不能用 801：不给出它们的操作员，也不列它们的名称。
    for ask in (Ask(("801",)), Ask(("801",), ("op002",))):
        other = plan_of(ask, rules, trust)
        assert (other.checks, other.unscoped) == ({}, [])
    asked = plan_of(Ask(("801",), (), tuple(ids)), rules, trust)
    assert asked.checks == {} and asked.unscoped == [{"accounts": ["801"], "operations": ids}]


def test_a_trust_entry_that_denies_all_it_allows_is_unscoped() -> None:
    rules = _rules({"callers": ["app-a"], "type": "vouchers", "op": "create", "voucher": "sale_order"})
    both = OperatorRule(frozenset({"op001"}), frozenset({"op001"}))
    plan = plan_of(Ask(("801",)), rules, (entry(name="app-a", audience="a", operators=both),))
    assert plan.checks == {} and plan.unscoped[0]["caller"] == "app-a"


def test_many_operators_are_split_and_merged() -> None:
    codes = [f"u{index:03d}" for index in range(201)]
    fake = PermBridge()
    body = {"accounts": ["801"], "operators": codes[:200], "operations": ["vouchers/delete:dispatch", _UNDECLARED]}
    assert _call(fake, body).status_code == 200 and len(fake.calls) == 1
    rules = _rules(
        {"operators": codes, "type": "vouchers", "op": "create", "voucher": "sale_order"},
        {"operators": ["u000"], "type": "workflow", "op": "approve", "voucher": "qm_incoming_check"},
    )
    fake = PermBridge()
    reply = _call(fake, {}, rules)
    assert [len(payload["operators"]) for _kind, payload in fake.calls] == [200, 1]
    assert [row["operator"] for row in reply.json()["accounts"][0]["operators"]] == codes
    # 没有登记依据的操作每个账套只列一次。
    assert reply.json()["accounts"][0]["undeclared"] == [_UNDECLARED]
    assert reply.text.count(_UNDECLARED) == 1


def test_batches_stay_within_the_bridge_limits() -> None:
    source = _BRIDGE.read_text(encoding="utf-8")
    limits = {name: int(value) for name, value in re.findall(r"const int (Max\w+) = (\d+);", source)}
    assert (_MAX_OPERATORS, _MAX_CHECKS) == (limits["MaxOperators"], limits["MaxChecks"])
    ids = {f"vouchers/x:{index}" for index in range(limits["MaxOperations"])}
    parts = list(batches({f"u{index}": ids for index in range(200)}))
    assert sum(len(part["operators"]) for part in parts) == 200
    assert all(len(part["operators"]) * len(part["operations"]) <= _MAX_CHECKS for part in parts)
    assert len(json.loads(_CATALOG.read_text(encoding="utf-8"))["operations"]) <= limits["MaxOperations"]


def test_a_bridge_with_the_switch_off_is_reported() -> None:
    fake = PermBridge()
    fake.error = ApiError(403, "feature_disabled", "操作员权限自检未启用")
    body = {"accounts": ["801"], "operators": ["op001"], "operations": ["vouchers/delete:dispatch"]}
    reply = _call(fake, body)
    assert reply.status_code == 403 and reply.json()["error"]["code"] == "feature_disabled"


def test_explicit_operators_and_operations_need_no_exception() -> None:
    fake = PermBridge()
    body = {"accounts": ["803"], "operators": ["op001", "op009"], "operations": ["vouchers/delete:dispatch"]}
    reply = _call(fake, body)
    assert _found(reply) == {("803", "op001"): ["vouchers/delete:dispatch"], ("803", "op009"): []}
    states = [row["user"] for row in reply.json()["accounts"][0]["operators"]]
    assert states == ["active", "disabled"]


def test_an_operation_nobody_opened_is_reported_not_dropped() -> None:
    fake = PermBridge()
    reply = _call(fake, {"accounts": ["801"], "operations": ["vouchers/delete:dispatch"]})
    assert reply.json()["accounts"] == [] and fake.calls == []
    assert reply.json()["unscoped"] == [{"accounts": ["801"], "operations": ["vouchers/delete:dispatch"]}]


def test_access_and_account_scope() -> None:
    assert ACCESS["co:perm/check_operations"] == PERM_EVALUATE
    fake = PermBridge()
    denied = _call(fake, {}, trust=(entry(),))
    assert denied.status_code == 403 and denied.json()["error"]["code"] == "forbidden"
    foreign = _call(fake, {"accounts": ["999"]})
    assert foreign.status_code == 403 and foreign.json()["error"]["code"] == "account_not_allowed"
    # 令牌只授权 803：801 的例外不查。
    rules = _rules({"operators": ["op001"], "type": "vouchers", "op": "create", "voucher": "sale_order"})
    narrowed = _call(fake, {}, rules, (entry(perm_evaluate=True, accounts=("803",)),))
    assert narrowed.status_code == 200 and narrowed.json()["accounts"] == []
    assert fake.calls == []


def test_unknown_fields_are_refused() -> None:
    fake = PermBridge()
    for body in ({"password": "x"}, {"operators": []}, {"accounts": ["80"]}):
        assert _call(fake, body).status_code in (400, 422)
    for code in ("", "a;b", "op 001", "op\u3000001", "x" * 21):
        body = {"operators": [code]}
        assert _call(fake, body).status_code in (400, 422)
    assert fake.calls == []


def test_bridge_request_is_signed_and_has_no_password(monkeypatch) -> None:
    bridge = CoBridge("http://127.0.0.1:18089/u8co", _HEX)
    seen: list = []

    def send(method, path, body, headers, timeout):
        seen.append((method, path, body, headers))
        return 200, b'{"ok":true,"accounts":[]}', None

    monkeypatch.setattr(bridge, "_send", send)
    payload = {"year": 2026, "accounts": ["801"], "operators": ["op001"], "operations": ["gl/options"]}
    assert bridge.check_operations(payload)["ok"] is True
    assert seen[0][:2] == ("POST", "/u8co/v1/perm/check_operations")
    assert json.loads(seen[0][2]) == payload and "X-U8co-Sig" in seen[0][3]
