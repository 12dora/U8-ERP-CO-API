"""现金流量明细表 cash_flow_detail、现金流量凭证查询 cash_flow_vouchers 只读用例。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_CASH_FLOW_OPS 并入 ops_run 的 _OPS）。
取 cash_flow 里最近一个有发生额的期间（含未记账），翻页读完该期间，核对游标不重不漏、行内金额口径，
以及按项目汇总的 amount 等于 cash_flow 的分期金额。账套本年没有数据时记 N/A；测试操作员应没有科目数据权限限制。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask

# 第一遍用小页核对翻页，页数只走这么多；第二遍用大页读完整个期间。
SMALL_PAGE = 7
SMALL_PAGES = 3
PAGE = 500
PAGE_CAP = 100
_CENT = Decimal("0.01")
_DETAIL_KEYS = (
    "period",
    "date",
    "sign",
    "no",
    "entry",
    "account",
    "digest",
    "item",
    "item_name",
    "class_code",
    "direction",
    "debit",
    "credit",
    "amount",
    "posted",
)
_VOUCHER_KEYS = ("period", "sign", "no", "date", "posted", "digest", "cash_items")
_ENTRY_KEYS = ("item", "item_name", "direction", "amount")


def _dec(value: object) -> Decimal:
    return Decimal(str(value if value is not None else 0))


def _latest(env: Env) -> tuple[int, dict[str, Decimal]]:
    """最近一个有发生额的期间和该期间各项目金额（含未记账）；没有数据时期间为 0。"""
    payload = _ask(env, "/v1/reports/cash_flow", {"include_unposted": True})
    rows = payload.get("items") or []
    for period in range(int(payload["period_to"]), int(payload["period_from"]) - 1, -1):
        amounts = {
            row["code"]: _dec(row["periods"][str(period)])
            for row in rows
            if _dec(row["periods"][str(period)])
        }
        if amounts:
            return period, amounts
    return 0, {}


def _walk(env: Env, route: str, period: int, limit: int, pages: int) -> tuple[list[dict], bool]:
    body = {"period_from": period, "period_to": period, "include_unposted": True, "limit": limit}
    rows: list[dict] = []
    for _ in range(pages):
        payload = _ask(env, route, body)
        page = payload.get("items")
        if payload.get("ok") is not True or not isinstance(page, list):
            raise ValueError("ok 或 items 不对")
        if len(page) > limit or (payload.get("next") and len(page) != limit):
            raise ValueError("页大小与 limit、next 不符")
        rows.extend(page)
        if not payload.get("next"):
            return rows, True
        body["after"] = payload["next"]
    return rows, False


def _same_totals(entries: list[dict], expected: dict[str, Decimal]) -> str:
    sums: dict[str, Decimal] = {}
    for entry in entries:
        sums[entry["item"]] = sums.get(entry["item"], Decimal(0)) + _dec(entry["amount"])
    for code in sorted(set(sums) | set(expected)):
        if abs(sums.get(code, Decimal(0)) - expected.get(code, Decimal(0))) > _CENT:
            return "按项目汇总的 amount 与 cash_flow 不一致"
    return ""


def _detail_problem(rows: list[dict], period: int) -> str:
    for row in rows:
        if any(key not in row for key in _DETAIL_KEYS) or row["period"] != period:
            return "行缺字段或期间不对"
        net = _dec(row["credit"]) - _dec(row["debit"])
        if abs(_dec(row["amount"]) - (-net if row["direction"] == "out" else net)) > _CENT:
            return "amount 的正负规则不对"
    dates = [row["date"] for row in rows]
    return "" if dates == sorted(dates) else "没有按日期排序"


def _voucher_problem(rows: list[dict], period: int) -> str:
    keys = [(row.get("sign"), row.get("no")) for row in rows]
    if len(set(keys)) != len(keys):
        return "凭证重复"
    for row in rows:
        if any(key not in row for key in _VOUCHER_KEYS) or row["period"] != period:
            return "凭证缺字段或期间不对"
        entries = row["cash_items"]
        if not entries or any(key not in entry for entry in entries for key in _ENTRY_KEYS):
            return "cash_items 为空或缺字段"
    return ""


def _check(env: Env, route: str, problem, flatten) -> tuple[str, str]:
    period, expected = _latest(env)
    if not period:
        return "N/A", "本账套本年没有指定现金流量项目的凭证"
    rows, done = _walk(env, route, period, PAGE, PAGE_CAP)
    if not done:
        return "FAIL", "翻页超过上限"
    head, _ = _walk(env, route, period, SMALL_PAGE, SMALL_PAGES)
    if head != rows[: len(head)]:
        return "FAIL", "小页翻页结果与大页不一致"
    text = problem(rows, period) or _same_totals(flatten(rows), expected)
    if text:
        return "FAIL", text
    return "PASS", f"期间 {period}，{len(rows)} 行"


def cash_flow_detail(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _check(env, "/v1/reports/cash_flow_detail", _detail_problem, lambda rows: rows)


def cash_flow_vouchers(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _check(
        env,
        "/v1/reports/cash_flow_vouchers",
        _voucher_problem,
        lambda rows: [entry for row in rows for entry in row["cash_items"]],
    )


RPT_CASH_FLOW_OPS = {
    "report_cash_flow_detail": cash_flow_detail,
    "report_cash_flow_vouchers": cash_flow_vouchers,
}

_TITLES = (
    ("report_cash_flow_detail", "报表：现金流量明细表（翻页、金额正负、与现金流量统计一致）"),
    ("report_cash_flow_vouchers", "报表：现金流量凭证查询（翻页、凭证不重复、与现金流量统计一致）"),
)


def rpt_cash_flow_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            op.replace("_", "-"),
            title,
            (),
            (Step("custom", sql_name=op, id_from="none"),),
            True,
            tags=frozenset(("wave:2", "rpt:gl")),
            routes=("/v1/reports/" + op[len("report_") :], "/v1/reports/cash_flow"),
        )
        for op, title in _TITLES
    ]
