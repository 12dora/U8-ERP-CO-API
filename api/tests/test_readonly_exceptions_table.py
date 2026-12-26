"""只读例外与请求的对照表：每种原有写法 × 每个请求，判定与改用操作编号之前相同；另有 open 写法的解析与放行。

旧判定在 co/client/tests/fixtures/write_operation_decisions.json：请求按下标计，先是 write_operation_vectors.json 的前
vectors 条，再接 requests；legacy_rules 与向量文件的 legacy_rules 逐条对应，值是单独配这一条时放行的请求；all_rules 是全部写法
都配时放行的；configuration 是一份混合账套、操作员、调用系统的配置和几种请求人各自的结果。该文件是冻结的，向量只能往后加。
不访问网络。
"""

from __future__ import annotations

import json
import re

import pytest
from tests.support import audit_line, entry
from tests.test_co_gate import FakeBridge, _login
from tests.test_readonly_exceptions import _RO, _exits, _gated, _refused
from tests.test_write_operations import DECISIONS, ROWS, VECTORS
from u8co_api.readonly_exceptions import match_of, parse_exceptions
from u8co_api.write_operation_ids import operations_of
from u8co_api.write_operations import closed_reason

_LEGACY = VECTORS["legacy_rules"]
_REQUESTS = VECTORS["vectors"][: DECISIONS["vectors"]] + DECISIONS["requests"]
_APP = "app-a"
_ACCOUNTS = ("801", "802", "803")
# 以前一律 403，现在按它们执行的操作判定。
_SAME_AS = ("sale-orders/verify", "dispatches/verify", "intercompany/generate_buyer")


def _changed(one: dict) -> bool:
    """判定有意改变的请求：执行同一操作的另外三条路由；制单、取消制单带 ids 而省略顶层 type（API 总会补上）。"""
    body = one["body"]
    if one["route"] in _SAME_AS:
        return True
    return one["route"] in ("arap/voucher", "arap/voucher/delete") and bool(body.get("ids")) and "type" not in body


def _parse(*items: dict) -> tuple:
    return parse_exceptions(json.dumps(items), _ACCOUNTS)


def _kinds(rules: tuple, acc: str, operator: str, caller: str | None) -> list[str | None]:
    who = {"acc": acc, "operator": operator}
    return [match_of(rules, "co:" + one["route"], {**one["body"], **who}, caller) for one in _REQUESTS]


def _check(kinds: list[str | None], old: dict[int, str], ids: set[str]) -> None:
    wrong = []
    for index, (one, kind) in enumerate(zip(_REQUESTS, kinds, strict=True)):
        if _changed(one):
            assert index not in old
            same = (kind is not None) is (set(operations_of(one["route"], one["body"])) <= ids)
        else:
            same = kind == old.get(index)
        if not same:
            wrong.append((index, one, kind, old.get(index)))
    assert wrong == []


def _who(by_caller: bool) -> dict:
    return {"accounts": ["801"], **({"callers": [_APP]} if by_caller else {"operators": ["op001"]})}


@pytest.mark.parametrize("by_caller", (False, True))
@pytest.mark.parametrize("index", range(len(_LEGACY)))
def test_each_legacy_form_decides_as_before(index: int, by_caller: bool) -> None:
    row = _LEGACY[index]
    item = {**_who(by_caller), **row["rule"]}
    rules = _parse(item)
    assert rules[0].summary() == item
    assert rules[0].ids == tuple(row["ids"])
    kind = "caller" if by_caller else "operator"
    old = dict.fromkeys(DECISIONS["legacy_rules"][index], kind)
    _check(_kinds(rules, "801", "op001", _APP if by_caller else None), old, set(row["ids"]))


def test_all_legacy_forms_together_decide_as_before() -> None:
    assert len(DECISIONS["legacy_rules"]) == len(_LEGACY)
    rules = _parse(*({**_who(False), **row["rule"]} for row in _LEGACY))
    ids = {ident for row in _LEGACY for ident in row["ids"]}
    _check(_kinds(rules, "801", "op001", None), dict.fromkeys(DECISIONS["all_rules"], "operator"), ids)


def test_a_mixed_configuration_decides_as_before() -> None:
    config = DECISIONS["configuration"]
    rules = _parse(*config["rules"])
    assert [rule.summary() for rule in rules] == config["rules"]
    for ask in config["asks"]:
        who = (ask["acc"], ask["operator"], ask["caller"])
        old = {**dict.fromkeys(ask["by_operator"], "operator"), **dict.fromkeys(ask["by_caller"], "caller")}
        ids = {ident for rule in rules if rule.match_kind(*who) for ident in rule.ids}
        _check(_kinds(rules, *who), old, ids)


def test_legacy_ids_are_openable() -> None:
    assert [ident for row in _LEGACY for ident in row["ids"] if closed_reason(ident) is not None] == []


# ---- open ----


def _open(ids: object, **over) -> dict:
    return {"accounts": ["803"], "callers": [_APP], "open": ids, **over}


def test_open_form_lists_ids_and_summarises_them() -> None:
    ids = ["vouchers/lock#lock:sale_order", "gl/vouchers/create"]
    for who in ({"callers": [_APP]}, {"operators": ["op009"]}):
        item = {"accounts": ["803"], **who, "open": ids}
        (rule,) = _parse(item)
        assert rule.ids == tuple(ids)
        assert rule.summary() == item


@pytest.mark.parametrize(
    ("item", "text"),
    (
        (_open([]), "open 必须是非空数组"),
        (_open(None), "open 必须是非空数组"),
        (_open("gl/vouchers/create"), "open 必须是非空数组"),
        (_open([1]), "非空字符串"),
        (_open(["gl/vouchers/create", "gl/vouchers/create"]), "重复"),
        (_open(["vouchers/create"]), "'vouchers/create' 不能开放：写操作目录里没有这个编号"),
        (_open(["vouchers/*"]), "没有这个编号"),
        (_open(["vouchers/create:?"]), "没有这个编号"),
        (_open(["gl/vouchers/create"], type="vouchers", op="create"), "已指定 open，不可同时指定 type、op"),
        (_open(["gl/vouchers/create"], voucher=None), "已指定 open，不可同时指定 voucher"),
        (_open(["gl/vouchers/create"], operators=["op001"]), "仅可指定 operators 或 callers 之一"),
        (_open(["gl/vouchers/create"], accounts=["804"]), "不在 U8CO_READONLY_ACCOUNTS"),
        ({"callers": [_APP], "open": ["gl/vouchers/create"]}, "缺少: accounts"),
    ),
)
def test_invalid_open_rows_stop_the_process(item: dict, text: str) -> None:
    _exits(json.dumps([item]), _RO, text)


@pytest.mark.parametrize(("by", "text"), (("sql", "由 SQL 写入"), ("u8", "没有真实执行过的回归用例")))
def test_closed_operations_stop_the_process_with_the_reason(by: str, text: str) -> None:
    ident = next(row["id"] for row in ROWS if row["by"] == by and closed_reason(row["id"]) is not None)
    _exits(json.dumps([_open(["gl/vouchers/create", ident])]), _RO, re.escape(f"{ident!r} 不能开放：{text}"))


def test_every_id_of_a_request_must_be_open() -> None:
    body = {"acc": "803", "operator": "op001", "type": "sale_out", "id": 1, "reverify": True}
    ids = operations_of("co:vouchers/update", body)
    assert len(ids) == 3
    assert match_of(_parse(_open(list(ids))), "co:vouchers/update", body, _APP) == "caller"
    for gone in ids:
        left = _parse(_open([ident for ident in ids if ident != gone]))
        assert match_of(left, "co:vouchers/update", body, _APP) is None, gone
    # 各操作可以由不同的规则命中；记主操作那条的种类。
    split = _parse(_open(list(ids[1:])), {"accounts": ["803"], "operators": ["op001"], "open": [ids[0]]})
    assert match_of(split, "co:vouchers/update", body, _APP) == "operator"


def test_open_rule_over_http(capsys) -> None:
    fake = FakeBridge()
    rules = _parse(_open(["vouchers/lock#lock:sale_order", "vouchers/verify#verify:dispatch"]))
    client = _gated(fake, read_only_exceptions=rules, trust=(entry(name=_APP),))
    lock = _login(type="sale_order", id=1, action="lock")
    ok = client.post("/v1/co/vouchers/lock", json=lock)
    assert ok.status_code == 200, ok.text
    line = audit_line(capsys.readouterr().out, "/v1/co/vouchers/lock")
    assert (line["read_only_exception"], line["read_only_match"]) == (True, "caller")
    _refused(client.post("/v1/co/vouchers/lock", json={**lock, "action": "unlock"}))
    # 旧版审核路由执行的是同一操作。
    assert client.post("/v1/co/dispatches/verify", json=_login(id=1, action="verify")).status_code == 200
    _refused(client.post("/v1/co/dispatches/verify", json=_login(id=1, action="unverify")))
    assert len(fake.calls) == 2
    health = client.get("/v1/co/health").json()
    assert health["api_read_only_exceptions"] == [rule.summary() for rule in rules]
