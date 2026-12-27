"""合并利润表抵销用的内部销售：卖方账套里各内部客户逐期间的收入、销售成本（桥 reports/mgmt/sales）。

逐期间按客户取收入前 SALES_TOP 组，列出的客户直接用（一个客户在一个期间只有一组）。其余客户并进了 others 时，
没列出的内部客户逐个单独读：ic_customers 只给这一个客户，取 ic_totals，账套有多少客户都算得出。
桥不认识 ic_customers 时无法单独读，结果标 hidden，合并数不出具。
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any

from u8co_api.co_ic_core import FanResult
from u8co_api.co_mgmt_core import ZERO, MgmtRun, dec, field_matches, rejected_field, rows_of, run_mgmt
from u8co_api.co_mgmt_sales import SALES_PATH, customer_of, has_others
from u8co_api.co_mgmt_sales_ic import ROW_MEASURES
from u8co_api.co_models_mgmt import MgmtPnlIn

SALES_TOP = 500


@dataclass
class _Found:
    # 账套 → 带期间的按客户行。
    rows: dict[str, list[dict]]
    failed: dict[str, FanResult] = field(default_factory=dict)
    # 有内部客户可能并在某期 others 里、又没能单独读到的账套。
    hidden: set[str] = field(default_factory=set)
    # 单独读取被桥拒绝的数组项字段路径（如 ic_customers.0）；旧桥不支持整个字段时不在其中。
    hidden_field: dict[str, str] = field(default_factory=dict)


def seller_sales(run: MgmtRun, body: MgmtPnlIn, wanted: dict[str, list[str]]) -> dict[str, FanResult]:
    """wanted：卖方账套 → 要抵销的内部客户编码。结果 body：items（按客户、期间的行）、hidden、hidden_field；任一期读取失败即失败。"""
    found = _Found({acc: [] for acc in wanted})
    for period in range(body.period_from, body.period_to + 1):
        if not set(wanted) - set(found.failed):
            break
        params = {
            "fiscal_year": body.fiscal_year,
            "period_from": period,
            "period_to": period,
            "group_by": ["customer"],
            "top": SALES_TOP,
        }
        missing = _read_period(run, body, params, wanted, found)
        _read_missing(run, body, params, missing, found)
    done = {
        acc: FanResult(
            True,
            200,
            {"items": rows, "hidden": acc in found.hidden, "hidden_field": found.hidden_field.get(acc)},
        )
        for acc, rows in found.rows.items()
        if acc not in found.failed
    }
    return {**done, **found.failed}


def _read_period(
    run: MgmtRun, body: MgmtPnlIn, params: dict[str, Any], wanted: dict[str, list[str]], found: _Found
) -> dict[str, list[str]]:
    """读一个期间按客户的行，返回各账套可能并在 others 里的内部客户。"""
    alive = set(wanted) - set(found.failed)
    results = run_mgmt(run.request, body, SALES_PATH, lambda _login: dict(params), alive)
    missing: dict[str, list[str]] = {}
    for acc, result in results.items():
        if not result.ok:
            found.failed[acc] = result
            continue
        reply = result.body or {}
        rows = [dict(row, period=params["period_from"]) for row in rows_of(reply)]
        found.rows[acc] += rows
        if has_others(reply.get("others")):
            listed = {customer_of(row) for row in rows}
            missing[acc] = [code for code in wanted[acc] if code not in listed]
    return missing


def _read_missing(
    run: MgmtRun, body: MgmtPnlIn, params: dict[str, Any], missing: dict[str, list[str]], found: _Found
) -> None:
    """逐个读没列出的内部客户，每轮各账套一个客户。"""
    for index in range(max(map(len, missing.values()), default=0)):
        codes = {
            acc: absent[index]
            for acc, absent in missing.items()
            if index < len(absent) and acc not in found.failed and acc not in found.hidden
        }
        results = run_mgmt(
            run.request,
            body,
            SALES_PATH,
            lambda login, codes=codes: {**params, "group_by": [], "ic_customers": [codes[login.acc]]},
            codes,
        )
        for acc, result in results.items():
            _take_totals(found, acc, {"customer_code": codes[acc], "period": params["period_from"]}, result)


def _take_totals(found: _Found, acc: str, key: dict[str, Any], result: FanResult) -> None:
    """单独读一个客户的结果：ic_totals 有发生额时记一行；桥不认识 ic_customers、拒绝子项或没给 ic_totals 时记 hidden。"""
    totals = (result.body or {}).get("ic_totals") if result.ok else None
    if isinstance(totals, dict):
        if any(dec(totals.get(name)) != ZERO for name in ROW_MEASURES):
            found.rows[acc].append({**totals, **key})
    elif result.ok or rejected_field(result, "ic_customers"):
        found.hidden.add(acc)
        if result.field is not None and result.field != "ic_customers" and field_matches(result.field, "ic_customers"):
            found.hidden_field[acc] = result.field
    else:
        found.failed[acc] = result
