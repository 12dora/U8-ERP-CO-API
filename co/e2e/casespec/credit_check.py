"""立账字段用例共用：期望值、表头回读核对、按基准日期算日期（invoice_credit、dispatch_credit 共用）。"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import date, timedelta

from co.e2e.casespec.stock_plus import _Fail, _Run


@dataclass(frozen=True)
class Expect:
    label: str
    bcredit: str
    plan: str
    start: str
    days: str
    due: str


def brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:180]


def dated(label: str, bcredit: str, plan: str, base: str, terms: tuple[str, str]) -> Expect:
    """按基准日期（单据日期）+ iPLNum 为立账日、dblZQNum 为账期、立账日 + 账期为到期日；terms = (iPLNum, dblZQNum)。"""
    offset, days = terms
    start = date.fromisoformat(base) + timedelta(days=int(offset))
    due = start + timedelta(days=int(days))
    return Expect(label, bcredit, plan, start.isoformat(), str(int(days)), due.isoformat())


def blank(label: str, plan: str = "") -> Expect:
    return Expect(label, "0", plan, "", "", "")


def check_head(run: _Run, query: str, doc: int, want: Expect, what: str) -> None:
    """query 回读 bCredit|cGatheringPlan|dCreditStart|iCreditDays|dGatheringDate。"""
    got = run.cell(query).split("|")
    if len(got) != 5:
        raise _Fail(f"{want.label}：{what} {doc} 表头回读异常 {got}")
    expected = [want.bcredit, want.plan, want.start, want.days, want.due]
    if got != expected:
        raise _Fail(f"{want.label}：{what} {doc} 立账字段期望 {expected}，实际 {got}")


def record_branches(run: _Run, notes: list[str]) -> None:
    """把每个分支「跑了 / 跳过及原因」写进报告的步骤记录（PASS 的用例说明只显示标题，跳过必须看得见）。"""
    ctx = getattr(run.env, "ctx", None)
    if ctx is not None:
        ctx.add_step(run.spec.name + "-branches", True, "；".join(notes)[:900])


def ship_day(today: str) -> str:
    """补做的发货单的发货日期：本月内今天之前的某天（跨月会落到已结账期间，月初当天就用今天）。"""
    day = date.fromisoformat(today)
    back = day - timedelta(days=3)
    return (back if back.month == day.month else day).isoformat()
