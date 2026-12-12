"""写入策略 sameMonth（跨月检查）的 API 侧：解析、最具体一行生效、新增 / 生单提前拒绝且不带出幂等键、健康检查摘要。

摘要与桥 WritePolicyMonthSelfTest 用同一个夹具、同一个结果。假桥，不访问网络。
"""

from __future__ import annotations

import json
import re
from datetime import datetime, timezone
from pathlib import Path

import pytest
from tests.test_co_gate import FakeBridge, _client, _login
from tests.test_write_policy import PolicyBridge
from u8co_api.write_class import WriteInfo
from u8co_api.write_policy import WritePolicy, decide
from u8co_api.write_policy_month import TYPES, refuse
from u8co_api.write_policy_parse import PolicyError, parse

_AT = datetime(2026, 12, 8, tzinfo=timezone.utc)
_CREATE = "/v1/co/vouchers/create"
_GENERATE = "/v1/co/vouchers/generate"
# 与桥 WritePolicyMonthSelfTest.Fixture / FixtureHash 相同。
FIXTURE = (
    '{"version":1,"unlisted":"allow","sameMonth":{"comment":"c","rules":['
    '{"acc":"*","type":"dispatch","op":"*","mode":"block","comment":"c"},'
    '{"acc":"801","type":"sale_invoice","op":"verify","mode":"warn"}]}}'
)
FIXTURE_HASH = "d9c9a5f3f1a6ec483564484ada70b9281cf16a6ee5c6f61fa191cce92699275e"
_BRIDGE_SRC = Path(__file__).resolve().parents[2] / "co" / "bridge" / "src"


def _row(acc: str, type_: str, op: str, mode: str) -> dict:
    return {"acc": acc, "type": type_, "op": op, "mode": mode}


def _policy(*rows: dict) -> dict:
    return {"version": 1, "unlisted": "allow", "sameMonth": {"rules": list(rows)}}


def _parse(data: object):
    return parse(data if isinstance(data, str) else json.dumps(data), _AT)


# ---- 解析 ----


def test_fixture_parses_and_hash_matches_the_bridge() -> None:
    same = _parse(FIXTURE).same_month
    assert same is not None and len(same.rules) == 2
    assert same.digest() == FIXTURE_HASH
    assert same.health() == {
        "hash": FIXTURE_HASH,
        "rules": [_row("*", "dispatch", "*", "block"), _row("801", "sale_invoice", "verify", "warn")],
    }


def test_no_section_and_empty_rules() -> None:
    assert _parse({"version": 1}).same_month is None
    assert _parse({"version": 1, "sameMonth": {"rules": []}}).same_month.rules == ()


@pytest.mark.parametrize(
    ("data", "fragment"),
    [
        ({"version": 1, "sameMonth": []}, "sameMonth 必须是对象"),
        ({"version": 1, "sameMonth": {}}, "缺少 sameMonth.rules"),
        ({"version": 1, "sameMonth": {"rules": {}}}, "sameMonth.rules 必须是数组"),
        ({"version": 1, "sameMonth": {"rules": [], "x": 1}}, "含未知字段 sameMonth.x"),
        (_policy({**_row("*", "dispatch", "*", "block"), "x": 1}), "含未知字段 sameMonth.rules[0].x"),
        (_policy({"acc": "*", "type": "dispatch", "op": "*"}), "缺少 sameMonth.rules[0].mode"),
        (_policy(_row("*", "dispatch", "*", "deny")), "mode 只能是 off、warn、block"),
        (_policy(_row("80", "dispatch", "*", "block")), "acc 必须是"),
        (_policy(_row("*", "dispatch", "sell", "block")), "含未知操作 'sell'"),
        (_policy(_row("*", "*", "*", "block")), "必须是有单据日期的类型"),
        (_policy(_row("*", "gl", "*", "block")), "必须是有单据日期的类型"),
        (_policy(_row("*", "dispatch", "*", "block"), _row("*", "dispatch", "*", "warn")), "rules[1] 与前面的行重复"),
    ],
)
def test_invalid_sections_make_the_whole_file_invalid(data: object, fragment: str) -> None:
    with pytest.raises(PolicyError) as caught:
        _parse(data)
    assert fragment in str(caught.value)


def test_most_specific_row_wins() -> None:
    same = _parse(
        _policy(
            _row("*", "dispatch", "*", "block"),
            _row("801", "dispatch", "*", "warn"),
            _row("*", "dispatch", "verify", "off"),
            _row("801", "dispatch", "verify", "block"),
        )
    ).same_month
    assert same.mode("801", "dispatch", "verify") == "block"
    assert same.mode("801", "dispatch", "update") == "warn"
    assert same.mode("802", "dispatch", "verify") == "off"
    assert same.mode("802", "dispatch", "update") == "block"
    assert same.mode("802", "sale_invoice", "verify") == "off"


def test_minimal_file_adds_no_other_limit() -> None:
    snap = _parse(FIXTURE)
    info = WriteInfo(acc="801", type="dispatch", op="verify", operator="", lines=100000)
    # 星期日凌晨、任意账套、任意行数：第 1 到 6 步都放行。
    assert decide(snap, info, datetime(2026, 12, 6, 3, 0)) is None
    assert snap.windows is None and not snap.deny_dates and not snap.is_frozen("801")
    assert snap.limits("801").max_lines == 0 and snap.limits("801").per_minute == 0


def test_type_columns_match_the_bridge_list_metadata() -> None:
    # TYPES 的日期列与桥 ListKinds 各行的日期列相同（桥源码不在时跳过）。
    sources = sorted(_BRIDGE_SRC.glob("ListKinds*.cs")) if _BRIDGE_SRC.is_dir() else []
    if not sources:
        pytest.skip("没有桥源码")
    text = "\n".join(path.read_text(encoding="utf-8") for path in sources)
    for name, column in TYPES.items():
        found = re.search(r'new string\[\] \{ "' + name + r'", "[^"]+", "[^"]+", "[^"]+", "h\.(\w+)"', text)
        assert found is not None and found.group(1) == column, name
    names = re.search(r"Names = new string\[\]\s*\{(.*?)\};", (_BRIDGE_SRC / "DocMonthDates.cs").read_text("utf-8"), re.S)
    assert names is not None and re.findall(r'"(\w+)"', names.group(1)) == list(TYPES)


# ---- 提前拒绝（请求体 head 的单据日期） ----


def _info(type_: str = "dispatch", op: str = "create", acc: str = "803") -> WriteInfo:
    return WriteInfo(acc=acc, type=type_, op=op, operator="op001")


def _ask(head: dict) -> dict:
    return {"date": "2026-12-08", "head": head}


def test_refuse_by_head_date_in_another_month() -> None:
    same = _parse(_policy(_row("*", "dispatch", "*", "block"), _row("*", "transfer", "*", "warn"))).same_month
    payload = _ask({"ddate": " 2026-11-30 00:00:00"})
    error = refuse(same, _info(), payload)
    assert error is not None and (error.status, error.code) == (409, "cross_month")
    assert error.message == "登录日期与单据日期不在同一个月"
    assert error.detail == {"type": "dispatch", "op": "create", "doc_date": "2026-11-30", "login_date": "2026-12-08"}
    assert refuse(same, _info(op="generate"), payload) is not None
    # 修改、变更把日期改到别的月也拦（存的日期由桥读库判断）。
    assert refuse(same, _info(op="update"), payload).detail["op"] == "update"
    assert refuse(same, _info(op="verify"), {"date": "2026-12-08"}) is None
    assert refuse(same, _info(), _ask({"dDate": "2026-12-31"})) is None
    assert refuse(same, _info(), _ask({"cMemo": "x"})) is None  # 没给日期：U8 用登录日期
    assert refuse(same, _info(), _ask({"dDate": "  "})) is None
    assert refuse(same, _info("transfer"), _ask({"dTVDate": "2026-11-30"})) is None  # warn
    assert refuse(None, _info(), payload) is None


@pytest.mark.parametrize("value", ["2026/11/30", "2026-11-3", 20261130, "下月"])
def test_unparsable_head_date_is_400_when_checked(value: object) -> None:
    same = _parse(_policy(_row("*", "dispatch", "*", "block"), _row("*", "transfer", "*", "warn"))).same_month
    error = refuse(same, _info(), _ask({"DDATE": value}))
    assert error is not None and (error.status, error.code, error.field) == (400, "bad_request", "head.DDATE")
    assert refuse(same, _info("transfer"), _ask({"dTVDate": value})).status == 400  # warn 也拒
    assert refuse(same, _info("sale_order"), _ask({"dDate": value})) is None  # 没有规则（off）：不管


def _setup(tmp_path, data: object):
    path = tmp_path / "write-policy.json"
    path.write_text(data if isinstance(data, str) else json.dumps(data), encoding="utf-8")
    fake = FakeBridge()
    client = _client(fake, write_policy_file=str(path))
    client.app.state.write_policy = WritePolicy(str(path), now=lambda: datetime(2026, 12, 8, 10, 0))
    return client, fake


def _order(head_date: str, **extra) -> dict:
    # 销售订单：新增带 lines；生单（参照报价单）只带 id 和 head。
    lines = {} if "id" in extra else {"lines": [{"a": 1}]}
    return _login(type="sale_order", date="2026-12-08", head={"dDate": head_date}, **lines, **extra)


def test_early_refusal_never_reaches_the_bridge(tmp_path, capsys) -> None:
    client, fake = _setup(tmp_path, _policy(_row("*", "sale_order", "*", "block")))
    capsys.readouterr()
    for path, body in ((_CREATE, _order("2026-11-30")), (_GENERATE, _order("2026-11-30", id=5))):
        response = client.post(path, json=body)
        assert response.status_code == 409, response.text
        error = response.json()["error"]
        assert error["code"] == "cross_month" and error["retryable"] is False
        assert error["detail"]["doc_date"] == "2026-11-30" and error["detail"]["login_date"] == "2026-12-08"
    assert fake.calls == []
    audit = [json.loads(line) for line in capsys.readouterr().out.splitlines() if line.startswith("{")]
    assert any(line.get("outcome") == "cross_month" and line.get("status") == 409 for line in audit)
    dry = client.post(_CREATE, json=_order("2026-11-30", dry_run=True))
    assert dry.status_code == 409 and fake.calls == []
    bad = client.post(_CREATE, json=_order("2026/11/30"))
    assert bad.status_code == 400 and bad.json()["error"]["field"] == "head.dDate" and fake.calls == []


def test_with_idempotency_key_the_bridge_decides_after_replay(tmp_path) -> None:
    # 带幂等键时 API 不提前判跨月：丢了响应的重试（第二天、不带 date）要先到桥查重放，不能被 409 拦下后另写一张。
    client, fake = _setup(tmp_path, _policy(_row("*", "sale_order", "*", "block")))
    response = client.post(_CREATE, json=_order("2026-11-30"), headers={"Idempotency-Key": "sm-2026-0001"})
    assert response.status_code == 200, response.text
    assert fake.calls[-1][1]["idempotency_key"] == "sm-2026-0001"


def test_other_steps_still_come_first(tmp_path) -> None:
    client, fake = _setup(tmp_path, {**_policy(_row("*", "sale_order", "*", "block")), "freeze": {"global": True}})
    assert client.post(_CREATE, json=_order("2026-11-30")).json()["error"]["code"] == "write_frozen"
    assert fake.calls == []


# ---- 健康检查 ----


def test_health_carries_hash_and_rules(tmp_path) -> None:
    client, _ = _setup(tmp_path, FIXTURE)
    own = client.get("/v1/co/health").json()["api_write_policy"]
    assert own["same_month"]["hash"] == FIXTURE_HASH
    assert own["same_month"]["rules"][1] == _row("801", "sale_invoice", "verify", "warn")
    plain, _ = _setup(tmp_path, {"version": 1, "unlisted": "allow"})
    assert "same_month" not in plain.get("/v1/co/health").json()["api_write_policy"]


def test_health_keeps_the_bridge_same_month() -> None:
    same = {"hash": FIXTURE_HASH, "rules": [_row("*", "dispatch", "*", "block")]}
    policy = {"state": "ok", "version": 1, "loaded_at": "2026-12-08T01:02:03Z", "window_open": True, "same_month": same}
    body = _client(PolicyBridge(policy)).get("/v1/co/health").json()
    assert body["write_policy"]["same_month"] == same


def test_malformed_same_month_drops_only_that_field() -> None:
    policy = {"state": "ok", "version": 1, "loaded_at": "2026-12-08T01:02:03Z", "window_open": True, "same_month": "junk"}
    body = _client(PolicyBridge(policy)).get("/v1/co/health").json()
    assert body["write_policy"]["state"] == "ok" and "same_month" not in body["write_policy"]
