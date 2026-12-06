"""mgmt/pnl、mgmt/sales 的对比期间 compare（prior_period 上一段等长期间、prior_year 上年同期）。

对比期间（MgmtCompareIn.compare_window）用同一组登录再算一遍同一张报表：年度改为对比年度，登录日期改为对比期间
截止期间的自然月末，参数其余不变。只读本期成功的账套；本期出了合并数时对比期间同样合并、抵销（合并数的对比就是
两次合并数之差），否则对比期间不合并；本期没有一个账套成功时不对比。
对比期间不读 mgmt/meta，也不看结账状态。对比期间整体或某个账套读不到（如没有该年度的账套库）时，该账套
（或合并数）的 compare 为 None 并写进 warnings，本期结果不变；这样的结果带 no_cache，不进缓存。
对比期间在上一年度时结果带 max_ttl（短时缓存）：本期的水位、权限指纹反映不了上一年度库里的改动。
对比期间的桥调用不改审计里各账套的结果（ic_outcomes、audit_action 读完后还原）。
对比期间自己的提醒不转给调用方，只在合并数没有出具时作为原因附上。

每项 {current, previous, delta, delta_pct}：delta = current − previous；delta_pct = delta ÷ |previous| × 100，两位小数，
previous 为 0 或任一侧为 null（被字段权限遮蔽）时为 null。
"""

from __future__ import annotations

import calendar
import dataclasses
from collections.abc import Callable, Sequence
from decimal import Decimal
from typing import Any

from u8co_api.co_ic_aggregate import plain
from u8co_api.co_mgmt_cache import MAX_TTL, NO_CACHE, TTL_OPEN
from u8co_api.co_mgmt_core import ZERO, MgmtRun, dec, mdec, ratio
from u8co_api.co_models_mgmt import MgmtCompareIn
from u8co_api.errors import ApiError

SALES_MEASURES = ("revenue", "cogs", "gross")
# 对比行的标识字段：合并行的 acc、按对照相加的存货 id，以及各维度的期间、编码、名称。
_ID_KEYS = ("acc", "period", "inventory")
# 对比期间的桥调用会改写的审计状态（co_ic_core.note_outcome）。
_AUDIT_STATE = ("ic_outcomes", "audit_action")

Compute = Callable[[MgmtRun, Any], dict]
Diff = Callable[[Any, dict, dict], dict]


def shifted_body(
    body: MgmtCompareIn, window: tuple[int, int, int], accs: Sequence[str] | None = None, consolidate: bool = True
) -> MgmtCompareIn:
    """对比期间的请求：年度、期间换成对比期间，登录的 year、date 换成对比年度和截止期间的自然月末，不再对比。
    accs 给了时只留这些账套的登录；consolidate 为 False 时不合并。"""
    year, low, high = window
    last = f"{year:04d}-{high:02d}-{calendar.monthrange(year, high)[1]:02d}"
    chosen = [login for login in body.logins if accs is None or login.acc in accs]
    logins = [login.model_copy(update={"year": f"{year:04d}", "date": last}) for login in chosen]
    update: dict[str, Any] = {"fiscal_year": year, "period_from": low, "period_to": high, "logins": logins, "compare": None}
    if not consolidate:
        update["consolidate"] = False
    return body.model_copy(update=update)


def with_compare(
    run: MgmtRun, body: MgmtCompareIn, compute: Compute, diff: Diff, prior_compute: Compute | None = None
) -> dict[str, Any]:
    """compute(run, body) 的结果；body.compare 不为空时各账套和合并数另加 compare（diff 给出 head 以外的内容）。
    prior_compute 是对比期间用的计算函数（可省掉对比用不上的取数），缺省同 compute。"""
    out = compute(run, body)
    window = body.compare_window()
    accs = [acc for acc, item in (out.get("by_account") or {}).items() if item.get("ok")]
    if window is None or not accs:
        return out
    merged = out.get("consolidated")
    prior = shifted_body(body, window, accs, isinstance(merged, dict))
    previous, reason = _read_prior(run, prior, prior_compute or compute)
    head = {"basis": body.compare, "fiscal_year": window[0], "period_from": window[1], "period_to": window[2]}
    label = f"{window[0]} 年 {window[1]}–{window[2]} 期"
    warnings = list(out.get("warnings") or [])
    warnings += _attach_accounts(out, previous, lambda item, other: {**head, **diff(body, item, other)}, label, reason)
    if isinstance(merged, dict):
        found = previous.get("consolidated")
        merged["compare"] = {**head, **diff(body, merged, found)} if isinstance(found, dict) else None
        if merged["compare"] is None:
            why = reason or "；".join(previous.get("warnings") or []) or "没有结果"
            warnings.append(f"对比期间（{label}）的合并数没有出具（{why}），consolidated.compare 为 null")
    out["warnings"] = warnings
    if _missing(out):
        out[NO_CACHE] = True
    if window[0] != body.fiscal_year:
        out[MAX_TTL] = TTL_OPEN
    return out


def _read_prior(run: MgmtRun, prior: MgmtCompareIn, compute: Compute) -> tuple[dict, str]:
    """算对比期间。没有对比期间的 meta：账套一律按「不读 meta」往下算。返回（结果, 整体失败的原因）。"""
    state = run.request.state
    saved = {name: getattr(state, name) for name in _AUDIT_STATE if hasattr(state, name)}
    saved = {name: dict(value) if isinstance(value, dict) else value for name, value in saved.items()}
    prior_run = dataclasses.replace(run, body=prior, meta={}, skipped={login.acc for login in prior.logins})
    try:
        return compute(prior_run, prior), ""
    except ApiError as exc:
        return {}, exc.message
    finally:
        for name in _AUDIT_STATE:
            if name in saved:
                setattr(state, name, saved[name])
            elif hasattr(state, name):
                delattr(state, name)


def _attach_accounts(
    out: dict, previous: dict, block: Callable[[dict, dict], dict], label: str, reason: str
) -> list[str]:
    """本期成功的每个账套加 compare；对比期间该账套读不到时为 None，返回提醒。"""
    warnings: list[str] = []
    others = previous.get("by_account") or {}
    for acc, item in (out.get("by_account") or {}).items():
        if not item.get("ok"):
            continue
        other = others.get(acc) or {}
        item["compare"] = block(item, other) if other.get("ok") else None
        if item["compare"] is None:
            message = reason or (other.get("error") or {}).get("message") or "没有结果"
            warnings.append(f"账套 {acc} 的对比期间（{label}）读取失败（{message}），compare 为 null")
    return warnings


def _missing(out: dict) -> bool:
    items = [item for item in (out.get("by_account") or {}).values() if item.get("ok")]
    merged = out.get("consolidated")
    return any(item.get("compare") is None for item in items) or (isinstance(merged, dict) and merged["compare"] is None)


def change(current: object, previous: object) -> dict[str, Any]:
    """一项的对比。参数是数字、Decimal 或 None（None 表示被遮蔽）。"""
    now, before = _num(current), _num(previous)
    delta = None if now is None or before is None else now - before
    pct = None if delta is None or before is None or before == ZERO else ratio(delta, abs(before))
    return {"current": plain(now), "previous": plain(before), "delta": plain(delta), "delta_pct": pct}


def _num(value: object) -> Decimal | None:
    if value is None or isinstance(value, bool):
        return None
    return dec(value)


def pnl_diff(_body: object, current: dict, previous: dict) -> dict[str, Any]:
    """利润表：每行的期间合计（total）和比率，按行 id、比率名对齐。"""
    before = {line.get("id"): line.get("total") for line in previous.get("lines") or [] if isinstance(line, dict)}
    lines = {
        line["id"]: change(line.get("total"), before.get(line["id"]))
        for line in current.get("lines") or []
        if isinstance(line, dict) and "id" in line
    }
    ratios_before = previous.get("ratios") or {}
    ratios = {key: change(value, ratios_before.get(key)) for key, value in (current.get("ratios") or {}).items()}
    return {"lines": lines, "ratios": ratios}


def sales_diff(body: Any, current: dict, previous: dict) -> dict[str, Any]:
    """销售：合计（qty 两侧都有时才比）和按分组键对齐的行；只在一侧列出的行另一侧记 0。"""
    now, before = current.get("totals") or {}, previous.get("totals") or {}
    keys = (*(("qty",) if "qty" in now and "qty" in before else ()), *SALES_MEASURES)
    totals = {key: change(_cell(now, key), _cell(before, key)) for key in keys}
    group_by = list(body.group_by)
    return {"totals": totals, "rows": _row_diff(group_by, _rows(current), _rows(previous)) if group_by else []}


def _rows(found: dict) -> list[dict]:
    raw = found.get("rows")
    if raw is None:
        raw = found.get("items")
    return [row for row in raw or [] if isinstance(row, dict)]


def row_key(row: dict, group_by: Sequence[str]) -> tuple:
    parts: list[object] = [row.get("acc")]
    for dim in group_by:
        if dim == "period":
            parts.append(row.get("period"))
        elif dim == "inventory" and "inventory" in row:
            parts.append(row["inventory"])
        else:
            parts.append(row.get(f"{dim}_code"))
    return tuple(parts)


def _row_diff(group_by: list[str], current: list[dict], previous: list[dict]) -> list[dict]:
    index = {row_key(row, group_by): row for row in previous}
    seen: set[tuple] = set()
    out: list[dict] = []
    for row in current:
        key = row_key(row, group_by)
        seen.add(key)
        out.append(_row_change(group_by, row, row, index.get(key)))
    out += [_row_change(group_by, row, None, row) for key, row in index.items() if key not in seen]
    return out


def _row_change(group_by: list[str], ident: dict, now: dict | None, before: dict | None) -> dict[str, Any]:
    names = [*_ID_KEYS, *(f"{dim}_{part}" for dim in group_by for part in ("code", "name"))]
    out: dict[str, Any] = {name: ident[name] for name in names if name in ident}
    keys = (*(("qty",) if "inventory" in group_by else ()), *SALES_MEASURES)
    for key in keys:
        out[key] = change(_cell(now, key), _cell(before, key))
    return out


def _cell(row: dict | None, key: str) -> Decimal | None:
    """一项的值：没有这一行时为 0；行上没有 gross 时按 revenue − cogs 算（任一被遮蔽时为 None）。"""
    if row is None:
        return ZERO
    if key != "gross" or "gross" in row:
        return mdec(row, key)
    revenue, cogs = mdec(row, "revenue"), mdec(row, "cogs")
    return None if revenue is None or cogs is None else revenue - cogs
