"""只读例外 type=workflow：只开放四张质量单据的 workflow/approve 与 workflow/disagree。

op 只能是 approve、disagree，voucher 必须写且是四张质量单据之一，一项一对；operators 或 callers 恰好一个
（callers 行任何操作员都放行，只有当前审批人能操作由 U8 自己保证）。路径须恰为 workflow/<op>、请求体 type 须等于
voucher；submit、withdraw、return、abandon、resubmit 不能开放。与桥 ReadOnlyWorkflowSelfTest 同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from u8co_api.readonly_exceptions import ReadOnlyException, allows, caller_allowed, match_of, parse_exceptions
from u8co_api.readonly_workflow_ops import WORKFLOW_OPS, WORKFLOW_VOUCHERS

_APP = "approval-app"
_BASE = {"accounts": ["803"], "type": "workflow"}
_WHO = {"acc": "803", "operator": "op001"}
_QM = "qm_incoming_check"
_CLOSED = ("submit", "withdraw", "return", "abandon", "resubmit")


def _rule(op: str, voucher: str | None = _QM, who: dict | None = None, **over) -> tuple:
    item = {**_BASE, **(who if who is not None else {"callers": [_APP]}), "op": op, **over}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _ask(voucher: str = _QM, **extra) -> dict:
    return {**_WHO, "type": voucher, "id": 7, **extra}


# ---- 解析 ----


def test_workflow_registry_is_closed() -> None:
    assert WORKFLOW_OPS == ("approve", "disagree")
    assert WORKFLOW_VOUCHERS == ("qm_incoming_check", "qm_product_check", "qm_incoming_reject", "qm_product_reject")
    assert all(caller_allowed("workflow", op) for op in WORKFLOW_OPS)
    assert not any(caller_allowed("workflow", op) for op in _CLOSED)


@pytest.mark.parametrize("op", WORKFLOW_OPS)
@pytest.mark.parametrize("voucher", WORKFLOW_VOUCHERS)
def test_caller_row_parses_and_summarises(op: str, voucher: str) -> None:
    (item,) = _rule(op, voucher)
    assert (item.type, item.op, item.voucher, item.callers, item.operators) == ("workflow", op, voucher, (_APP,), ())
    assert item.summary() == {**_BASE, "callers": [_APP], "op": op, "voucher": voucher}


def test_operator_row_parses_and_summarises() -> None:
    (item,) = _rule("approve", who={"operators": ["op009"]})
    assert item.summary() == {**_BASE, "operators": ["op009"], "op": "approve", "voucher": _QM}


@pytest.mark.parametrize("op", (*_CLOSED, "tasks", "state", "Approve", "verify"))
def test_other_workflow_ops_stop_the_process(op: str) -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP], "op": op, "voucher": _QM}]), _RO, "op 在 type=workflow 时只能是")


@pytest.mark.parametrize("voucher", ("sale_order", "qm_other_check", "QM_INCOMING_CHECK", "", None, 1))
def test_other_vouchers_stop_the_process(voucher) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "op": "approve", "voucher": voucher}])
    _exits(raw, _RO, "voucher 在 type=workflow 的 op=approve 时只能是")


def test_voucher_is_required() -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP], "op": "disagree"}]), _RO, "voucher 在 type=workflow 时必须给出")


@pytest.mark.parametrize(
    ("over", "text"),
    (
        ({"archives": ["customer"]}, "archives 只能用于 type=archives"),
        ({"opinion": "x"}, "不认识的键"),
        ({"accounts": ["801"]}, "不在 U8CO_READONLY_ACCOUNTS"),
        ({"operators": ["op009"]}, "恰好写 operators 或 callers 之一"),
        ({"callers": ["sha256"]}, "信任项的 name"),
        ({"callers": []}, "callers"),
    ),
)
def test_invalid_rows_stop_the_process(over: dict, text: str) -> None:
    _exits(json.dumps([{**_BASE, "callers": [_APP], "op": "approve", "voucher": _QM, **over}]), _RO, text)


# ---- allows / match_of ----


@pytest.mark.parametrize("op", WORKFLOW_OPS)
def test_caller_row_admits_any_operator(op: str) -> None:
    rules = _rule(op)
    for operator in ("op001", "op002", "OP003"):
        assert match_of(rules, f"co:workflow/{op}", _ask(operator=operator, opinion="同意"), _APP) == "caller"


def test_operator_row_matches_only_its_operators() -> None:
    rules = _rule("approve", who={"operators": ["op009"]})
    assert match_of(rules, "co:workflow/approve", _ask(operator="OP009"), _APP) == "operator"
    assert allows(rules, "co:workflow/approve", _ask(operator="op001"), _APP) is False


def test_other_workflow_routes_are_refused() -> None:
    rules = _rule("approve") + _rule("disagree")
    for op in _CLOSED:
        assert allows(rules, f"co:workflow/{op}", _ask(), _APP) is False, op
    assert allows(_rule("approve"), "co:workflow/disagree", _ask(opinion="不同意"), _APP) is False
    assert allows(rules, "co:vouchers/verify", _ask(action="verify"), _APP) is False
    assert allows(rules, "co:workflow/approve/", _ask(), _APP) is False


def test_wrong_voucher_account_or_caller_is_refused() -> None:
    rules = _rule("approve")
    assert allows(rules, "co:workflow/approve", _ask("qm_product_check"), _APP) is False
    assert allows(rules, "co:workflow/approve", _ask("Qm_incoming_check"), _APP) is False
    assert allows(rules, "co:workflow/approve", {**_WHO, "id": 7}, _APP) is False
    assert allows(rules, "co:workflow/approve", {**_ask(), "acc": "801"}, _APP) is False
    for trust in ("tool", "Approval-App", "", None):
        assert allows(rules, "co:workflow/approve", _ask(), trust) is False, trust


def test_forged_rows_do_not_widen() -> None:
    for op, voucher in (("submit", _QM), ("return", _QM), ("approve", "sale_order"), ("approve", None)):
        rule = ReadOnlyException(("803",), (), "workflow", op, None, voucher, callers=(_APP,))
        assert allows((rule,), f"co:workflow/{op}", _ask(voucher or _QM), _APP) is False, (op, voucher)
    both = ReadOnlyException(("803",), ("op001",), "workflow", "approve", None, _QM, callers=(_APP,))
    assert allows((both,), "co:workflow/approve", _ask(), _APP) is False
    archives = ReadOnlyException(("803",), (), "workflow", "approve", ("customer",), _QM, callers=(_APP,))
    assert allows((archives,), "co:workflow/approve", _ask(), _APP) is False


# ---- 闸门（走真实路由） ----


def _app(fake, rules):
    return _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))


def _qm(voucher: str = _QM, **extra) -> dict:
    return _login(type=voucher, id=7, **extra)


def test_workflow_rows_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _app(fake, _rule("approve") + _rule("disagree"))
    ok = client.post("/v1/co/workflow/approve", json=_qm(opinion="同意"))
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, "/v1/co/workflow/approve")
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    no = client.post("/v1/co/workflow/disagree", json=_qm(operator="op002", opinion="不同意"))
    assert no.status_code == 200, no.text
    assert fake.calls[-1][1]["caller_trust"] == _APP
    assert len(fake.calls) == 2


def test_other_workflow_routes_are_refused_over_http() -> None:
    fake = FakeBridge()
    client = _app(fake, _rule("approve") + _rule("disagree"))
    _refused(client.post("/v1/co/workflow/submit", json=_qm()))
    _refused(client.post("/v1/co/workflow/withdraw", json=_qm()))
    _refused(client.post("/v1/co/workflow/return", json=_qm(opinion="退回")))
    _refused(client.post("/v1/co/workflow/abandon", json=_qm()))
    _refused(client.post("/v1/co/workflow/resubmit", json=_qm()))
    _refused(client.post("/v1/co/workflow/approve", json=_qm("qm_product_reject")))
    assert fake.calls == []


def test_other_trust_entry_is_refused_over_http() -> None:
    fake = FakeBridge()
    # support 的缺省信任项 name 是 tool。
    client = _gated(fake, read_only_exceptions=_rule("approve"))
    _refused(client.post("/v1/co/workflow/approve", json=_qm()))
    assert fake.calls == []


@pytest.mark.parametrize("op", WORKFLOW_OPS)
def test_dry_run_passes_the_gate_like_a_real_call(op: str) -> None:
    fake = FakeBridge()
    client = _app(fake, _rule(op))
    dry = client.post(f"/v1/co/workflow/{op}", json=_qm(opinion="意见", dry_run=True))
    # 假桥不回预演出参（API 按 504 处理），这里只看是否穿过只读闸门、按预演转给了桥。
    assert dry.status_code != 403, dry.text
    assert fake.calls[0][1]["dry_run"] is True
    # 预演同样必须命中同一路由、同一单据类型。
    other = "disagree" if op == "approve" else "approve"
    _refused(client.post(f"/v1/co/workflow/{other}", json=_qm(opinion="意见", dry_run=True)))
    _refused(client.post(f"/v1/co/workflow/{op}", json=_qm("qm_product_check", opinion="意见", dry_run=True)))
    assert len(fake.calls) == 1


def test_request_body_cannot_supply_the_trust_field() -> None:
    fake = FakeBridge()
    client = _app(fake, _rule("approve"))
    forged = client.post("/v1/co/workflow/approve", json=_qm(caller_trust=_APP))
    # 多余的键是校验错误：本服务把校验错误统一成 400 bad_request（http._validation），不是 FastAPI 缺省的 422。
    assert forged.status_code == 400, forged.text
    assert forged.json()["error"]["code"] == "bad_request"
    assert fake.calls == []


def test_health_lists_workflow_rows() -> None:
    client = _app(FakeBridge(), _rule("approve", "qm_product_check"))
    data = client.get("/v1/co/health").json()
    want = [{**_BASE, "callers": [_APP], "op": "approve", "voucher": "qm_product_check"}]
    assert data["api_read_only_exceptions"] == want
