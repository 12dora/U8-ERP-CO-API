"""mgmt/sales 的集中度 concentration：按收入的前 5、前 10 组占比，赫芬达尔指数 hhi（各组份额百分数的平方和，0 到 10000）
和组数 groups。

只在 group_by 恰为一个非期间维度时计算（多维或按期间时组不是同一类对象，占比没有意义），否则为 None。
口径是全部组，不是 top 截断后的行：桥按收入降序返回前 top 组，其余并成 others，totals 是全部组的合计（含组数）。
返回的组逐个计入；others 里各组的收入未知，按 others 的组数均分估算（均分时平方和最小，所以 hhi 是下限），
这时 exact 为 false。合计收入不大于 0 或被字段权限遮蔽（null）时三个指标都为 None。
份额带符号：收入为负的组（红字发票多于蓝字）按负份额计入，前 N 组占比可能超过 100，hhi 可能超过 10000。
合并数只在按客户分组时计算（各账套去掉内部客户后的行与合并合计同口径）；其他维度的合并行含内部销售，为 None。
"""

from __future__ import annotations

from collections.abc import Sequence
from decimal import Decimal
from typing import Any

from u8co_api.co_mgmt_core import ZERO, mdec, ratio

_TOPS = (5, 10)
_HUNDRED = Decimal(100)
_PCT = Decimal("0.01")


def single_dimension(group_by: Sequence[str]) -> bool:
    return len(group_by) == 1 and group_by[0] != "period"


def group_count(found: dict, rows: list[dict]) -> int:
    """全部组数：totals.groups；旧桥没有时为返回的行数加 others.groups。"""
    count = _count((found.get("totals") or {}).get("groups"))
    if count is not None:
        return count
    others = found.get("others")
    return len(rows) + ((_count(others.get("groups")) or 0) if isinstance(others, dict) else 0)


def account_concentration(group_by: Sequence[str], found: dict, rows: list[dict]) -> dict[str, Any] | None:
    """一个账套桥结果的集中度；不是单一非期间维度时为 None。"""
    if not single_dimension(group_by):
        return None
    totals = found.get("totals") if isinstance(found.get("totals"), dict) else {}
    return measure([mdec(row, "revenue") for row in rows], mdec(totals, "revenue"), group_count(found, rows))


def merged_concentration(
    group_by: Sequence[str], revenue: Decimal | None, rows: list[dict], groups: int
) -> dict[str, Any] | None:
    """合并数的集中度：只在按客户分组时给。rows 是去掉内部客户、top 截断前的合并行，groups 是去掉内部客户后的组数。"""
    if list(group_by) != ["customer"]:
        return None
    return measure([mdec(row, "revenue") for row in rows], revenue, groups)


def measure(known: list[Decimal | None], total: Decimal | None, groups: int) -> dict[str, Any]:
    """known 是已知各组的收入，total 是全部组的合计收入，groups 是全部组数；其余组均分 total − Σknown。"""
    hidden_count = max(groups - len(known), 0)
    out: dict[str, Any] = {"top5_pct": None, "top10_pct": None, "hhi": None, "groups": groups, "exact": hidden_count == 0}
    if total is None or total <= ZERO or any(value is None for value in known):
        return out
    values = sorted((value for value in known if value is not None), reverse=True)
    hidden = total - sum(values, ZERO)
    # 不截到 0：others 可能是负数（红字发票），保持 Σknown + 组数 × each = total。
    each = hidden / hidden_count if hidden_count else ZERO
    filled = sorted(values + [each] * min(hidden_count, max(_TOPS)), reverse=True)
    for top in _TOPS:
        out[f"top{top}_pct"] = ratio(sum(filled[:top], ZERO), total)
    squares = sum(((value * _HUNDRED / total) ** 2 for value in values), ZERO)
    squares += hidden_count * (each * _HUNDRED / total) ** 2
    out["hhi"] = float(squares.quantize(_PCT))
    return out


def _count(value: object) -> int | None:
    return value if isinstance(value, int) and not isinstance(value, bool) and value >= 0 else None
