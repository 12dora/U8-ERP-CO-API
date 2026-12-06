"""合并资产负债表的内部往来抵销：沿用 mgmt/arap 的做法（rule: ic_arap）。

各账套调桥 reports/mgmt/arap_terms（应收、应付各一次），往来单位是本次所选其他公司（公司间对照的 as_customer / as_vendor）
的余额从合并的应收账款、应付账款中减去。期初、期末各读一次：期初按 period_from 前一日，期末按 period_to 的自然月末
（晚于今天时取今天，同 mgmt/arap）。任一账套、任一方向读不到时不出合并数。
"""

from __future__ import annotations

import datetime as dt
from decimal import Decimal
from typing import Any

from u8co_api.co_mgmt_arap import consolidate_arap, fetch_sides, net_side
from u8co_api.co_mgmt_core import ZERO, MgmtRun, dec
from u8co_api.co_models_mgmt_fin import MgmtBsIn
from u8co_api.co_models_mgmt_reports import MgmtArapIn, default_as_of

# 抵销的方向 → 资产负债表行。
ELIM_LINE = {"ar": "accounts_receivable", "ap": "accounts_payable"}
COLUMN_NAME = {"opening": "期初", "closing": "期末"}
_TOP = 500
_CENT = Decimal("0.01")
_SIDE_NAME = {"ar": "应收", "ap": "应付"}


def elim_dates(body: MgmtBsIn) -> dict[str, str]:
    """期初、期末抵销取余额的日期（yyyy-MM-dd）。"""
    closing = default_as_of(body.fiscal_year, body.period_to)
    before = (dt.date(body.fiscal_year, body.period_from, 1) - dt.timedelta(days=1)).isoformat()
    return {"opening": min(before, closing), "closing": closing}


def ic_eliminations(run: MgmtRun, body: MgmtBsIn) -> tuple[list[dict[str, Any]] | None, list[str]]:
    """（抵销列表, 提醒）；有账套读不到往来时列表为 None。每项同 mgmt/arap 的 eliminations，另有 column、as_of、line。"""
    found: list[dict[str, Any]] = []
    warnings: list[str] = []
    for column, as_of in elim_dates(body).items():
        arap = MgmtArapIn(
            logins=list(body.logins),
            fiscal_year=body.fiscal_year,
            period_from=body.period_from,
            period_to=body.period_to,
            consolidate=body.consolidate,
            side="both",
            as_of=as_of,
            top=_TOP,
        )
        sides = fetch_sides(run, arap)
        lost = [(side, acc, result) for side, results in sides.items() for acc, result in results.items() if not result.ok]
        if lost:
            failed = "、".join(f"{acc} {_SIDE_NAME[side]}（{(r.error or {}).get('code')}）" for side, acc, r in lost)
            warnings.append(f"往来读取失败：{failed}，内部往来无法抵销，合并资产负债表没有出具")
            return None, warnings
        # 同 mgmt/arap：先按单位算净额账龄（overdue_net），抵销明细才与 mgmt/arap 一致。
        bodies = {acc: {side: net_side(sides[side][acc].body or {}) for side in sides} for acc in sides["ar"]}
        warnings += _disabled(bodies, COLUMN_NAME[column])
        merged = consolidate_arap(run.group, arap, bodies)  # type: ignore[arg-type]
        warnings += [f"{COLUMN_NAME[column]}：{line}" for line in merged["warnings"]]
        found += [
            dict(item, column=column, as_of=as_of, line=ELIM_LINE[item["side"]]) for item in merged["eliminations"]
        ]
        warnings += _mismatch(found, column)
    return found, list(dict.fromkeys(warnings))


def _disabled(bodies: dict[str, dict[str, dict]], when: str) -> list[str]:
    return [
        f"账套 {acc} 没有启用{_SIDE_NAME[side]}款管理，{when}内部{_SIDE_NAME[side]}未抵销"
        for acc, view in bodies.items()
        for side, found in view.items()
        if found.get("enabled") is False
    ]


def side_sum(elims: list[dict[str, Any]], column: str, side: str) -> Decimal:
    return sum((dec(item.get("balance")) for item in elims if item["column"] == column and item["side"] == side), ZERO)


def _mismatch(elims: list[dict[str, Any]], column: str) -> list[str]:
    ar, ap = side_sum(elims, column, "ar"), side_sum(elims, column, "ap")
    if abs(ar - ap) < _CENT:
        return []
    return [
        f"{COLUMN_NAME[column]}内部应收 {ar:,.2f} 与内部应付 {ap:,.2f} 不相等，合并资产负债表的差额见 difference"
    ]
