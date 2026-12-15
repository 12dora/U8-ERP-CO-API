"""只读例外 type=arap、op=voucher_redo：只开放应收凭证重做 arap/voucher/redo（voucher 只能是 sale_invoice）。

按请求体 flag（必须是 AR）与顶层 type（必须等于 voucher）比较；路径须恰为 arap/voucher/redo、写入分类是 (arap, voucher_redo)；
制单 voucher 规则不连带放行重做，重做规则不连带放行制单、取消制单 arap/voucher/delete 等其它 arap 路由。
与桥 ArapVoucherRedoSelfTest（只读例外部分）同一组用例。假桥，不访问网络。
"""

from __future__ import annotations

import json

import pytest
from tests.support import audit_line, entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from u8co_api.readonly_arap_ops import REDO_VOUCHERS, arap_kinds, arap_route
from u8co_api.readonly_exceptions import ReadOnlyException, allows, match_of, parse_exceptions

_APP = "app-a"
_BASE = {"accounts": ["803"], "type": "arap", "op": "voucher_redo"}
_WHO = {"acc": "803", "operator": "op001"}
_SALE = "sale_invoice"
_ACTION = "co:arap/voucher/redo"
_PATH = "/v1/co/arap/voucher/redo"
_PZ = "AR0000000000012"


def _rule(voucher: str | None = _SALE, who: dict | None = None, **over) -> tuple:
    item = {**_BASE, **(who if who is not None else {"callers": [_APP]}), **over}
    if voucher is not None:
        item["voucher"] = voucher
    return parse_exceptions(json.dumps([item]), _RO)


def _ask(flag: str = "AR", kind: str | None = _SALE, **extra) -> dict:
    body = {**_WHO, "flag": flag, "pz_id": flag + "0000000000012", **extra}
    if kind is not None:
        body["type"] = kind
    return body


# ---- 解析 ----


def test_registry_and_route() -> None:
    assert REDO_VOUCHERS == (_SALE,)
    assert arap_kinds("voucher_redo") == (_SALE,)
    assert arap_route("voucher_redo") == _ACTION


def test_caller_row_parses_and_summarises() -> None:
    (item,) = _rule()
    assert (item.type, item.op, item.voucher) == ("arap", "voucher_redo", _SALE)
    assert item.summary() == {**_BASE, "callers": [_APP], "voucher": _SALE}


def test_operator_row_parses() -> None:
    (item,) = _rule(who={"operators": ["op009"]})
    assert item.summary() == {**_BASE, "operators": ["op009"], "voucher": _SALE}


@pytest.mark.parametrize("voucher", ("purchase_invoice", "ar_receipt", "SALE_INVOICE", "", 1))
def test_other_vouchers_stop_the_process(voucher) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "voucher": voucher}])
    _exits(raw, _RO, "voucher 在 type=arap 的 op=voucher_redo 时只能是 sale_invoice")


@pytest.mark.parametrize("op", ("voucher/redo", "redo", "Voucher_redo"))
def test_path_like_ops_stop_the_process(op: str) -> None:
    raw = json.dumps([{**_BASE, "callers": [_APP], "voucher": _SALE, "op": op}])
    _exits(raw, _RO, "op 在 type=arap 时只能是")


# ---- allows / match_of ----


def test_redo_is_allowed_for_the_listed_caller() -> None:
    assert match_of(_rule(), _ACTION, _ask(), _APP) == "caller"
    assert allows(_rule(), _ACTION, _ask(operator="OP009", dry_run=True), _APP) is True
    assert allows(_rule(), _ACTION, _ask(rebuild=True, expect={"rows_hash": "a" * 64}), _APP) is True


def test_operator_row_matches_only_its_operators() -> None:
    rules = _rule(who={"operators": ["op009"]})
    assert match_of(rules, _ACTION, _ask(operator="OP009"), _APP) == "operator"
    assert allows(rules, _ACTION, _ask(operator="op001"), _APP) is False


@pytest.mark.parametrize("flag", (None, "AP", "ar", "", 1, ["AR"]))
def test_flag_must_be_exactly_ar(flag) -> None:
    body = {**_WHO, "type": _SALE, "pz_id": _PZ}
    if flag is not None:
        body["flag"] = flag
    assert allows(_rule(), _ACTION, body, _APP) is False


@pytest.mark.parametrize("kind", (None, "purchase_invoice", "Sale_invoice", "", 1))
def test_type_must_be_the_rule_voucher(kind) -> None:
    assert allows(_rule(), _ACTION, _ask(kind=kind), _APP) is False


def test_voucher_and_redo_rules_do_not_widen_each_other() -> None:
    voucher = parse_exceptions(
        json.dumps([{"accounts": ["803"], "type": "arap", "op": "voucher", "voucher": _SALE, "callers": [_APP]}]), _RO
    )
    assert allows(voucher, _ACTION, _ask(), _APP) is False
    made = {**_WHO, "flag": "AR", "type": _SALE, "id": 9}
    assert allows(_rule(), "co:arap/voucher", made, _APP) is False
    for path in ("voucher/delete", "process/voucher", "writeoff", "writeoff/cancel"):
        assert allows(_rule(), f"co:arap/{path}", _ask(), _APP) is False, path
    assert allows(_rule(), "co:arap/voucher_redo", _ask(), _APP) is False


def test_forged_rows_do_not_widen() -> None:
    for voucher in ("purchase_invoice", "ar_receipt", None):
        rule = ReadOnlyException(("803",), (), "arap", "voucher_redo", None, voucher, callers=(_APP,))
        assert allows((rule,), _ACTION, _ask(), _APP) is False, voucher
    archives = ReadOnlyException(("803",), (), "arap", "voucher_redo", ("customer",), _SALE, callers=(_APP,))
    assert allows((archives,), _ACTION, _ask(), _APP) is False


# ---- 闸门（走真实路由） ----


def _app(fake, rules):
    return _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))


def test_redo_over_http(capsys) -> None:
    fake = FakeBridge()
    client = _app(fake, _rule())
    ok = client.post(_PATH, json=_login(flag="AR", type=_SALE, pz_id=_PZ))
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, _PATH)
    assert line["read_only_exception"] is True
    assert line["read_only_match"] == "caller"
    assert fake.calls[-1][1]["caller_trust"] == _APP
    # 同调用系统的制单、取消制单都挡在闸门。
    _refused(client.post("/v1/co/arap/voucher/delete", json=_login(flag="AR", pz_id=_PZ)))
    _refused(client.post("/v1/co/arap/voucher", json=_login(flag="AR", type=_SALE, id=9)))
    assert len(fake.calls) == 1


def test_dry_run_and_other_caller_use_the_same_gate() -> None:
    fake = FakeBridge()
    _refused(_gated(fake, read_only_exceptions=_rule()).post(_PATH, json=_login(flag="AR", type=_SALE, pz_id=_PZ)))
    assert fake.calls == []
    dry = _app(fake, _rule()).post(_PATH, json=_login(flag="AR", type=_SALE, pz_id=_PZ, dry_run=True))
    assert dry.status_code == 200, dry.text
    assert fake.calls[0][1]["dry_run"] is True
