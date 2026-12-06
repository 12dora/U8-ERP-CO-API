"""销售订单准时交付只读用例：sales_otif，发货单口径（ship）、出库单口径（out）各一个。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_SA_OTIF_OPS 并入 ops_run）。每个用例按客户、按物料、不分组各查一次：
合计与分组方式无关；合计和每组的计数自洽（lines = shipped_lines + open_overdue + not_due，on_time + late = shipped_lines，
in_full_on_time ≤ on_time）；没截断时各组之和等于合计；overdue_total 等于 totals.open_overdue，逾期明细不超过
overdue_limit、按预发货日期从早到晚。起始日期取很早的 2000-01-01；账套里没有销售订单行记 N/A。
"""

from __future__ import annotations

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask

LIMIT = 5
_ROUTE = "/v1/reports/sales_otif"
_FROM = "2000-01-01"
_COUNTS = ("lines", "shipped_lines", "on_time", "late", "in_full_on_time", "open_overdue", "not_due")
_OVERDUE_KEYS = {"so_code", "so_date", "customer_name", "inv_code", "qty", "shipped_qty", "due_date", "days_overdue"}


def _counts_problem(row: dict, where: str) -> str:
    if not all(isinstance(row.get(key), int) for key in _COUNTS):
        return f"{where} 缺计数"
    if row["lines"] != row["shipped_lines"] + row["open_overdue"] + row["not_due"]:
        return f"{where}：lines ≠ shipped_lines + open_overdue + not_due"
    if row["on_time"] + row["late"] != row["shipped_lines"]:
        return f"{where}：on_time + late ≠ shipped_lines"
    if row["in_full_on_time"] > row["on_time"]:
        return f"{where}：in_full_on_time 大于 on_time"
    return ""


def _groups_problem(payload: dict, grouped: bool) -> str:
    groups = payload.get("groups")
    if not isinstance(groups, list) or not isinstance(payload.get("truncated"), bool):
        return "groups 或 truncated 不对"
    for index, row in enumerate(groups):
        problem = _counts_problem(row, f"groups[{index}]")
        if problem:
            return problem
    lines = [row["lines"] for row in groups]
    if lines != sorted(lines, reverse=True):
        return "groups 不是按订单行数从多到少"
    totals = payload["totals"]
    if grouped and payload["truncated"] is False and any(sum(row[key] for row in groups) != totals[key] for key in _COUNTS):
        return "各组计数之和不等于 totals"
    return ""


def _overdue_problem(payload: dict) -> str:
    rows = payload.get("overdue")
    if not isinstance(rows, list) or len(rows) > LIMIT:
        return "overdue 不是列表或超过 overdue_limit"
    if payload.get("overdue_total") != payload["totals"]["open_overdue"]:
        return "overdue_total 不等于 totals.open_overdue"
    if len(rows) != min(LIMIT, payload["overdue_total"]):
        return "overdue 行数不等于 min(overdue_limit, overdue_total)"
    if any(not _OVERDUE_KEYS <= set(row) or row["days_overdue"] <= 0 for row in rows):
        return "逾期明细缺字段或 days_overdue 不为正"
    dues = [str(row["due_date"]) for row in rows]
    if dues != sorted(dues):
        return "逾期明细不是按预发货日期从早到晚"
    return ""


def _payload_problem(payload: dict, basis: str, group_by: str) -> str:
    if payload.get("basis") != basis or payload.get("group_by") != group_by or payload.get("date_from") != _FROM:
        return "回显的 basis、group_by 或 date_from 不对"
    totals = payload.get("totals")
    if not isinstance(totals, dict) or not isinstance(totals.get("no_due_date"), int):
        return "缺 totals 或 no_due_date"
    return _counts_problem(totals, "totals") or _groups_problem(payload, group_by != "none") or _overdue_problem(payload)


def _run(env: Env, basis: str) -> tuple[str, str]:
    seen = {}
    for group_by in ("customer", "material", "none"):
        body = {"date_from": _FROM, "basis": basis, "group_by": group_by, "overdue_limit": LIMIT}
        payload = _ask(env, _ROUTE, body)
        problem = _payload_problem(payload, basis, group_by)
        if group_by == "none" and payload.get("groups") != []:
            problem = problem or "group_by=none 时 groups 不为空"
        if problem:
            return "FAIL", f"{group_by}：{problem}"
        seen[group_by] = payload["totals"]
    if seen["customer"] != seen["material"] or seen["customer"] != seen["none"]:
        return "FAIL", "合计随分组方式变化"
    totals = seen["none"]
    if totals["lines"] == 0:
        return "N/A", "本账套没有带预发货日期的已审核销售订单行"
    return (
        "PASS",
        f"{totals['lines']} 行：准时 {totals['on_time']}、延迟 {totals['late']}、足量准时 {totals['in_full_on_time']}、"
        f"逾期未发 {totals['open_overdue']}、未到期 {totals['not_due']}",
    )


def sales_otif_ship(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _run(env, "ship")


def sales_otif_out(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _run(env, "out")


RPT_SA_OTIF_OPS = {
    "report_sales_otif": sales_otif_ship,
    "report_sales_otif_out": sales_otif_out,
}

_TITLES = (
    ("report_sales_otif", "报表：销售订单准时交付（发货单口径；计数自洽、各组之和等于合计、逾期明细排序）"),
    ("report_sales_otif_out", "报表：销售订单准时交付（出库单口径；计数自洽、各组之和等于合计、逾期明细排序）"),
)


def rpt_sa_otif_cases() -> list[CaseSpec]:
    rows = []
    for op, title in _TITLES:
        step = Step("custom", sql_name=op, id_from="none")
        rows.append(
            CaseSpec(
                op.replace("_", "-"),
                title,
                (),
                (step,),
                True,
                tags=frozenset(("wave:2", "rpt:trace")),
                routes=(_ROUTE,),
            )
        )
    return rows
