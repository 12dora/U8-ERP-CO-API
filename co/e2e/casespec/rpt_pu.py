"""采购类报表只读用例：采购综合统计 purchase_analysis、到货及时率 arrival_otif、价格历史 purchase_price_history、
待检队列 inspection_pending、未开票入库 unbilled_receipts、入库日报 purchase_receipts_daily。不改库。

价格历史是 "custom" 步骤（RPT_PU_OPS 并入 ops_run）：从入库日报挑一个存货，查入库单价格历史（日期从新到旧、last 每个
存货与供应商一行），再用同一存货按 inv_code 查采购订单执行；账套里没有入库记 N/A。
其余每张报表一个用例，一步 call：成功（ok）并带着应有的键（回显的日期和分组、items 或 groups 是列表、合计）。
账套中没有采购数据时列表为空，仍然通过。起始日期取很早的 2000-01-01，免得因为账套日期不同而查不到数据。
"""

from __future__ import annotations

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step, call
from co.e2e.casespec.readonly import _ask

_FROM = "2000-01-01"
_PURCHASE = "/v1/reports/purchase_analysis"
_ARRIVAL = "/v1/reports/arrival_otif"
_HISTORY = "/v1/reports/purchase_price_history"
_PENDING = "/v1/reports/inspection_pending"
_UNBILLED = "/v1/reports/unbilled_receipts"
_DAILY = "/v1/reports/purchase_receipts_daily"
_EXEC = "/v1/reports/order_execution"


def _case(route: str, name: str, title: str, fields: tuple, checks: tuple) -> CaseSpec:
    return CaseSpec(
        name,
        title,
        (),
        (call(route, fields, checks),),
        True,
        tags=frozenset(("wave:2", "rpt:trace")),
        routes=(route,),
    )


def _history_problem(payload: dict, code: str) -> str:
    items, last = payload.get("items"), payload.get("last")
    if not isinstance(items, list) or not isinstance(last, list):
        return "items、last 不是列表"
    if any(row.get("inv_code") != code for row in items + last):
        return "按存货过滤后仍有其他存货"
    dates = [row["date"] for row in items]
    if dates != sorted(dates, reverse=True):
        return "items 没有按日期从新到旧"
    keys = [(row.get("inv_code"), row.get("vendor_code")) for row in last]
    return "last 里同一存货、供应商出现多行" if len(keys) != len(set(keys)) else ""


def purchase_price_history(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    daily = _ask(env, _DAILY, {"date_from": _FROM, "limit": 1})["items"]
    if not daily:
        return "N/A", "本账套没有采购入库"
    code = daily[0]["inv_code"]
    payload = _ask(env, _HISTORY, {"source": "receipt", "inv": [code], "date_from": _FROM, "limit": 5})
    problem = _history_problem(payload, code)
    if problem:
        return "FAIL", problem
    orders = _ask(env, _EXEC, {"type": "purchase_order", "inv_code": code, "limit": 5})["items"]
    if any(row.get("inv_code") != code for row in orders):
        return "FAIL", "订单执行按 inv_code 过滤后仍有其他存货"
    return "PASS", f"价格历史 {len(payload['items'])} 行，订单执行 {len(orders)} 行"


RPT_PU_OPS = {"report_purchase_price_history": purchase_price_history}


def _lists() -> list[CaseSpec]:
    pending = _case(
        _PENDING,
        "report-inspection-pending",
        "报表：待检队列（来料，待检验）",
        (("stage", "check"), ("limit", "5")),
        (("ok", "true"), ("kind", "incoming"), ("stage", "check"), ("items#len", "$nonempty"), ("total", "$nonempty")),
    )
    unbilled = _case(
        _UNBILLED,
        "report-unbilled-receipts",
        "报表：未开票采购入库（不含期初）",
        (("include_opening", "$false"), ("limit", "5")),
        (
            ("ok", "true"),
            ("basis", "invoice"),
            ("items#len", "$nonempty"),
            ("items.0.opening", "false"),
            ("totals.lines", "$nonempty"),
        ),
    )
    daily = _case(
        _DAILY,
        "report-purchase-receipts-daily",
        "报表：采购入库日报（按供应商、按月）",
        (("date_from", _FROM), ("group_by", "month"), ("by", "vendor"), ("limit", "5")),
        (("ok", "true"), ("by", "vendor"), ("items#len", "$nonempty"), ("days", "$nonempty")),
    )
    history = CaseSpec(
        "report-purchase-price-history",
        "报表：采购价格历史（入库单口径）与订单执行按存货过滤",
        (),
        (Step("custom", sql_name="report_purchase_price_history", id_from="none"),),
        True,
        tags=frozenset(("wave:2", "rpt:trace")),
        routes=(_HISTORY, _EXEC),
    )
    return [history, pending, unbilled, daily]


def rpt_pu_cases() -> list[CaseSpec]:
    purchase = _case(
        _PURCHASE,
        "report-purchase-analysis",
        "报表：采购综合统计（发票，按物料）",
        (("date_from", _FROM), ("limit", "5")),
        (
            ("ok", "true"),
            ("source", "invoice"),
            ("date_from", _FROM),
            ("date_to", "$nonempty"),
            ("group_by#len", "1"),
            ("items#len", "$nonempty"),
            ("count", "$nonempty"),
            ("truncated", "$nonempty"),
            ("totals.amount", "$nonempty"),
            ("totals.docs", "$nonempty"),
        ),
    )
    arrival = _case(
        _ARRIVAL,
        "report-arrival-otif",
        "报表：采购到货及时率（按供应商）",
        (("date_from", _FROM), ("overdue_limit", "5")),
        (
            ("ok", "true"),
            ("as_of", "$nonempty"),
            ("date_from", _FROM),
            ("group_by", "vendor"),
            ("arrival_basis", "arrival_or_receipt"),
            ("groups#len", "$nonempty"),
            ("truncated", "$nonempty"),
            ("totals.lines", "$nonempty"),
            ("totals.open_overdue", "$nonempty"),
            ("overdue#len", "$nonempty"),
            ("overdue_total", "$nonempty"),
        ),
    )
    return [purchase, arrival, *_lists()]
