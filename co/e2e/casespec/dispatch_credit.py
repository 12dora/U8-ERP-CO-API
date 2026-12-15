"""发货单参照销售订单生单的立账字段（sale-dispatch-credit）。

发货单的立账字段按订单的收付款协议（AA_Agreement.iLZYJ）定，与 U8 界面一致：
(a) 协议 iLZYJ=0（款到发货 / 发货后N天）→ 发货单 bCredit=1，立账日 = 发货日期 + iPLNum、账期 = dblZQNum、到期日 = 立账日 + 账期；
(b) 协议 iLZYJ=1（开票后N天）→ bCredit=0，立账日、账期、到期日为空；
(c) 无协议 → bCredit=0，三列为空。
每类用账套里现成的已审核订单（只发 1 个），生成后回读表头，发货单随即删除（不审核）。
发货后N天（a2）、开票后（b）挑不到就 FAIL，不静默通过；款到发货（a1，账套可能没有该协议）和无协议（c）挑不到在结果里写明「跳过」。
步骤 kind 为 "custom"，sql_name 为 sale_dispatch_credit（DISPATCH_CREDIT_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec.credit_check import Expect, blank, check_head, dated, record_branches, ship_day
from co.e2e.casespec.dispatch_credit_sql import disp_credit_sql, pick_so_credit_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _Run, _guard

_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_TAGS = frozenset(("new:dispatch", "w:dispatch", "chain:sale"))
_ROUTES = (_GEN, _UPDATE, _DELETE)


def _exercise(run: _Run, parts: list[str], want_on: Callable[[str], Expect]) -> str:
    """发货单日期先落在今天之前（本月内），生单后核对立账字段；再把日期改到今天，立账字段必须按新日期重算
    （款到发货 / 发货后N天的到期日跟着发货日期走，不能留着旧日期；开票后 / 无协议仍为空）。月初没有「今天之前」就只测生单。"""
    so, line, wh = parts[0], parts[1], parts[2]
    first = ship_day(run.env.today)
    body = {"type": "dispatch", "id": int(so), "head": {"cWhCode": wh, "dDate": first},
            "lines": [{"source_line_id": int(line), "quantity": 1, "cWhCode": wh}]}
    want = want_on(first)
    dl = run.made(_GEN, body, f"{want.label}参照订单生成发货单")
    run.drop("dispatch", dl)
    check_head(run, disp_credit_sql(str(dl)), dl, want, "发货单")
    edited = "；发货日期是今天，未测改日期"
    if first != run.env.today:
        run.ok(_UPDATE, {"type": "dispatch", "id": dl, "head": {"ddate": run.env.today}}, f"{want.label}改发货日期")
        later = want_on(run.env.today)
        check_head(run, disp_credit_sql(str(dl)), dl, later, "改发货日期后的发货单")
        edited = f"；发货日期 {first} 改到 {run.env.today} 后到期日 {later.due or '空'}"
    return f"{want.label}(订单 {so} → 发货单 {dl} bcredit={want.bcredit} 到期日={want.due or '空'}{edited})"


def _exercise_kind(run: _Run, kind: str, label: str) -> str | None:
    parts = run.pick(pick_so_credit_sql(kind), 6)
    if parts is None:
        return None
    plan, offset, days = parts[3], parts[4], parts[5]
    if kind in ("prepaid", "after_ship"):
        return _exercise(run, parts, lambda day: dated(label, "1", plan, day, (offset, days)))
    if kind == "after_bill":
        return _exercise(run, parts, lambda _day: blank(label, plan))
    return _exercise(run, parts, lambda _day: blank(label))


# (种类, 名称, 挑不到是否 FAIL)
_BRANCHES = (
    ("prepaid", "a1 款到发货", False),
    ("after_ship", "a2 发货后N天", True),
    ("after_bill", "b 开票后", True),
    ("none", "c 无协议", False),
)


def _run_body(run: _Run) -> tuple[str, str]:
    notes: list[str] = []
    missing: list[str] = []
    for kind, name, required in _BRANCHES:
        done = _exercise_kind(run, kind, name)
        if done is not None:
            notes.append(name + "：" + done)
        elif required:
            missing.append(name)
        else:
            notes.append(name + "：跳过（账套挑不到满足条件的订单行）")
    record_branches(run, notes)
    if missing:
        raise _Fail("账套挑不到可用的订单行，未覆盖：" + "、".join(missing) + "；已跑：" + "；".join(notes))
    return "PASS", "；".join(notes)


def sale_dispatch_credit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _run_body)


DISPATCH_CREDIT_OPS = {"sale_dispatch_credit": sale_dispatch_credit}


def dispatch_credit_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_dispatch_credit", id_from="none")
    title = (
        "发货单参照销售订单生单立账字段：协议 iLZYJ=0（款到发货 / 发货后N天）bcredit=1 并按协议算立账日、账期、到期日，"
        "开票后与无协议 bcredit=0 且三列为空"
    )
    return [CaseSpec("sale-dispatch-credit", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
