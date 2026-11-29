"""存货核算暂估成本录入（ia/estimate_cost，第二级写入）的真实写入。只对桥 config.json 的 testAccounts 里的账套开放，
其余账套 403 test_account_only（总开关未打开时 feature_disabled），记 N/A。SQL 在 ia_estimate_sql。

ia-estimate-cost-cycle：挑一行未记账、未结算、已有单价和金额的普通采购入库单行（月份未结账）→ 预演（rollback，数据不变）→
  expect 写错 409 state_mismatch（数据不变）→ 单价加 0.01 写入：响应 previous 等于改前、金额按单价 × 数量取整，回读单价 = 暂估单价、
  金额 = 暂估金额、价税合计 = 金额 + 税额 → 用响应的 previous 再调一次恢复，回读与用例之前逐列相同。
  没有这样的行记 N/A；恢复失败记 FAIL（账套快照还原兜底）。
ia-estimate-cost-refused：不合法的请求 400（任何通道）；已记账的行、已结算的行 409 state_mismatch、不存在的行 404，全部带 dry_run，
  不写账套（本通道没有第二级写入时这部分记 N/A 写进说明）。
步骤 kind 为 "custom"，sql_name 是操作名（IA_ESTIMATE_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.ia_estimate_sql import (
    estimate_missing_sql,
    estimate_posted_sql,
    estimate_ref_sql,
    estimate_settled_sql,
    estimate_state_sql,
)
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.tier2 import tier2_refused

_EST = "/v1/ia/estimate_cost"
_NOT_TEST_NA = "桥没开第二级写入或账套不在 testAccounts 里（403 feature_disabled / test_account_only）"
_STEP = Decimal("0.01")
_COLS = 11
_EPS = Decimal("0.0001")


def _plain(value: Decimal) -> str:
    return format(value.normalize(), "f")


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _state(run: _Run, line: int) -> list[str]:
    parts = run.pick(estimate_state_sql(line), _COLS)
    if parts is None:
        raise _Fail(f"回读入库单行 {line} 失败")
    return parts


def _send(run: _Run, body: dict, what: str) -> tuple[int, dict]:
    status, payload = run.send(_EST, body)
    if tier2_refused(status, payload):
        raise _NotApplicable(_NOT_TEST_NA)
    return status, payload


def _must(status: int, payload: dict, want: tuple[int, str], what: str) -> None:
    if (status, payload.get("code") if status != 200 else "") != (want[0], want[1]):
        raise _Fail(f"{what}应 {want[0]} {want[1]}，实际 {_brief(status, payload)}")


def _same(run: _Run, line: int, before: list[str], what: str) -> None:
    if _state(run, line) != before:
        raise _Fail(what + "之后入库单行的单价、金额或税额变了")


def _dry(run: _Run, body: dict, line: int, before: list[str]) -> None:
    status, payload = _send(run, dict(body, dry_run=True), "预演")
    if status != 200 or (payload.get("dry_run"), payload.get("mode")) != (True, "rollback"):
        raise _Fail("预演应 200 且 mode 为 rollback，实际 " + _brief(status, payload) + f" {payload.get('mode')}")
    _same(run, line, before, "预演")


def _mismatch(run: _Run, body: dict, line: int, before: list[str], cost: Decimal) -> None:
    bad = dict(body, expect=[{"inbound_line": line, "unit_cost": _plain(cost + 1), "amount": "0"}], dry_run=True)
    status, payload = _send(run, bad, "expect 不符")
    _must(status, payload, (409, "state_mismatch"), "expect 与当前值不符时")
    _same(run, line, before, "expect 不符")


def _written(made: dict, line: int, want: tuple[Decimal, Decimal, Decimal, Decimal]) -> None:
    """want 是（新单价, 新金额, 改前单价, 改前金额）。"""
    cost, amount, old_cost, old_amount = want
    rows = made.get("lines") if isinstance(made.get("lines"), list) else []
    one = rows[0] if len(rows) == 1 and isinstance(rows[0], dict) else {}
    previous = one.get("previous") if isinstance(one.get("previous"), dict) else {}
    got = (one.get("inbound_line"), _num(one.get("unit_cost")), _num(one.get("amount")))
    if got != (line, cost, amount):
        raise _Fail(f"响应的行、单价、金额不对：{got}，应为 {(line, cost, amount)}")
    if (_num(previous.get("unit_cost")), _num(previous.get("amount"))) != (old_cost, old_amount):
        raise _Fail(f"响应的 previous 应为 {(old_cost, old_amount)}，实际 {previous}")


def _num(value: object) -> Decimal | None:
    return None if value is None else _dec(str(value))


def _landed(parts: list[str], cost: Decimal, amount: Decimal) -> None:
    uc, fa, pr, ap, tax, total, om, os_, ot = (_dec(part) for part in parts[:9])
    ok = (uc, fa, pr, ap) == (cost, cost, amount, amount) and abs(total - pr - tax) < _EPS and abs(os_ - om - ot) < _EPS
    if not ok:
        raise _Fail("回读的单价、暂估单价、金额、暂估金额或税额不对：" + "|".join(parts))


def _cycle(run: _Run) -> tuple[str, str]:
    ref = run.pick(estimate_ref_sql(), 4)
    if ref is None:
        raise _NotApplicable("挑不到未记账、未结算、已有单价和金额的普通采购入库单行")
    line, old_cost, old_amount, qty = int(ref[0]), _dec(ref[1]), _dec(ref[2]), _dec(ref[3])
    before = _state(run, line)
    cost = old_cost + _STEP
    amount = (cost * qty).quantize(_STEP, rounding=ROUND_HALF_UP)
    expect = [{"inbound_line": line, "unit_cost": _plain(old_cost), "amount": _plain(old_amount)}]
    body = {"lines": [{"inbound_line": line, "unit_cost": _plain(cost)}], "expect": expect}
    _dry(run, body, line, before)
    _mismatch(run, body, line, before, old_cost)
    undo = {
        "lines": [{"inbound_line": line, "unit_cost": _plain(old_cost), "amount": _plain(old_amount)}],
        "expect": [{"inbound_line": line, "unit_cost": _plain(cost), "amount": _plain(amount)}],
    }
    status, made = _send(run, body, "录入暂估成本")
    if status == 409 and "按原值恢复" in str(made.get("message")):
        raise _NotApplicable("入库单行当前的税额等列不是按 U8 同一规则算出的，接口不改：" + str(made.get("message"))[:80])
    if status != 200:
        raise _Fail("录入暂估成本应 200，实际 " + _brief(status, made))
    run.undo.append((_EST, undo, "恢复暂估成本"))
    _written(made, line, (cost, amount, old_cost, old_amount))
    _landed(_state(run, line), cost, amount)
    run.settle(1)
    if _state(run, line) != before:
        raise _Fail("按 previous 恢复之后，入库单行与用例之前不同")
    return "PASS", f"行 {line}：预演、expect 不符 409、单价 {_plain(old_cost)}→{_plain(cost)}、金额 {_plain(old_amount)}→{_plain(amount)}，恢复后逐列相同"


_BAD = (
    {"lines": []},
    {"lines": [{"inbound_line": 1, "unit_cost": -1}]},
    {"lines": [{"inbound_line": 1, "unit_cost": 1, "amount": "1.00001"}]},
    {"lines": [{"inbound_line": 1, "unit_cost": 1}, {"inbound_line": 1, "unit_cost": 2}]},
    {"lines": [{"inbound_line": 1, "unit_cost": 1, "x": 1}]},
    {"lines": [{"inbound_line": 1, "unit_cost": 1}], "expect": [{"inbound_line": 2}]},
)


def _refused(run: _Run) -> tuple[str, str]:
    for body in _BAD:
        status, payload = run.send(_EST, dict(body, dry_run=True))
        if status != 400:
            raise _Fail(f"不合法的请求 {body} 应 400，实际 {_brief(status, payload)}")
    notes = []
    for name, sql, want in (
        ("已记账的行", estimate_posted_sql(), (409, "state_mismatch")),
        ("已结算的行", estimate_settled_sql(), (409, "state_mismatch")),
        ("不存在的行", estimate_missing_sql(), (404, "not_found")),
    ):
        picked = run.pick(sql, 1)
        if picked is None:
            notes.append(name + " N/A（挑不到）")
            continue
        status, payload = run.send(_EST, {"lines": [{"inbound_line": int(picked[0]), "unit_cost": 1}], "dry_run": True})
        if tier2_refused(status, payload):
            return "PASS", f"{len(_BAD)} 个不合法的请求都 400；闸门部分 N/A：{_NOT_TEST_NA}"
        _must(status, payload, want, name)
    extra = "；" + "；".join(notes) if notes else ""
    return "PASS", f"{len(_BAD)} 个不合法的请求都 400；已记账 / 已结算 409 state_mismatch、不存在 404" + extra


def _op(body):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


IA_ESTIMATE_OPS = {"ia_estimate_cycle": _op(_cycle), "ia_estimate_refused": _op(_refused)}


def ia_estimate_cases() -> list[CaseSpec]:
    # 改入库单行的成本：与存货核算记账、期末处理、制单（ia:post）和读存货账的报表（stock）错开。
    write = frozenset(("ia:post", "stock"))

    def case(name: str, title: str, op: str, tags: frozenset[str]) -> CaseSpec:
        step = Step("custom", sql_name=op, id_from="none")
        return CaseSpec(name, title, (), (step,), True, optional=True, tags=tags, routes=(_EST,))

    return [
        case("ia-estimate-cost-cycle", "存货核算暂估成本录入：预演、expect 不符 409、录入、读回、按 previous 恢复（非测试账套 N/A）",
             "ia_estimate_cycle", write),
        case("ia-estimate-cost-refused", "存货核算暂估成本录入：不合法的请求 400，已记账 / 已结算 409，不存在 404",
             "ia_estimate_refused", frozenset(("probe",))),
    ]
