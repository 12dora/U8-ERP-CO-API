"""没有 U8 报表组件的内部核对：现金流量明细与统计的恒等式，待制单清单的预演和张数。

待制单清单的每个可制单项按清单给的入参调用写路由的预演（dry_run: true，只在测试账套上，桥在事务里回滚）：
单据 {kind, id} → arap/voucher（type=kind），处理批次 cancel_no → arap/process/voucher（cancel_nos=[cancel_no]）。
预演次数有上限（--dry-cap），超过的不调用、在结果里写明。
"""

from __future__ import annotations

import math
from typing import Any, Callable

from co.client.u8co_client import U8Call
from co.client.u8co_errors import U8CoError
from co.e2e.reconcile_compare import DIFF_LIMIT, ERROR, FAIL, PASS, to_number, verdict
from co.e2e.reconcile_fetch import Link, common, route_path, walk_route
from co.e2e.reconcile_model import Period

DRY_CAP = 50
FLAGS = ("AR", "AP")
BILL_ROUTE = "arap/voucher"
BATCH_ROUTE = "arap/process/voucher"


def detail_sums(items: list[dict]) -> dict[tuple[str, int], float]:
    sums: dict[tuple[str, int], list[float]] = {}
    for item in items:
        amount = to_number(item.get("amount"))
        period = item.get("period")
        if amount is None or not isinstance(period, int):
            continue
        sums.setdefault((str(item.get("item") or ""), period), []).append(amount)
    return {key: round(math.fsum(values), 2) for key, values in sums.items()}


def summary_cells(items: list[dict]) -> dict[tuple[str, int], float]:
    cells: dict[tuple[str, int], float] = {}
    for item in items:
        periods = item.get("periods") if isinstance(item, dict) else None
        if not isinstance(periods, dict):
            continue
        for key, value in periods.items():
            number = to_number(value)
            if number is not None and str(key).isdigit():
                cells[(str(item.get("code") or ""), int(key))] = round(number, 2)
    return cells


def identity_diff(detail: dict[tuple[str, int], float], summary: dict[tuple[str, int], float]) -> list[dict]:
    """两边的（项目，期间）金额；只在一边出现的按 0 计。差额超过 0.01 的列出。"""
    diffs = []
    for key in sorted(set(detail) | set(summary)):
        ours, theirs = detail.get(key, 0.0), summary.get(key, 0.0)
        if abs(round(ours - theirs, 2)) > 0.01 + 1e-9:
            diffs.append({"item": key[0], "period": key[1], "detail": ours, "summary": theirs})
    return diffs


def run_cash_flow(link: Link, period: Period, _cap: int = 0) -> dict:
    params = {"fiscal_year": period.year, "period_from": period.month, "period_to": period.month,
              "include_unposted": False}
    detail = walk_route(link, "reports/cash_flow_detail", dict(params, limit=1000))
    fields = common(link.call)
    fields.update(params)
    start = link.clock()
    summary = link.client.call(route_path("reports/cash_flow"), fields)
    summary_ms = round((link.clock() - start) * 1000.0, 1)
    diffs = identity_diff(detail_sums(detail.items), summary_cells(summary.get("items") or []))
    return {
        "status": PASS if not diffs else FAIL,
        "detail_rows": len(detail.items),
        "cells": len(set(detail_sums(detail.items)) | set(summary_cells(summary.get("items") or []))),
        "diff_count": len(diffs), "diffs": diffs[:DIFF_LIMIT],
        "timing": {"detail_ms": detail.ms, "summary_ms": summary_ms},
    }


def dry_body(call: U8Call, flag: str, item: dict) -> tuple[str, dict] | None:
    """清单项 → (写路由, 预演请求字段)；不可制单或缺入参时返回 None。"""
    if item.get("voucherable") is not True:
        return None
    fields = common(call)
    if item.get("route") == BILL_ROUTE and item.get("kind") and isinstance(item.get("id"), int):
        fields.update({"type": item["kind"], "id": item["id"], "flag": flag, "dry_run": True})
        return BILL_ROUTE, fields
    if item.get("route") == BATCH_ROUTE and item.get("cancel_no"):
        fields.update({"flag": flag, "cancel_nos": [item["cancel_no"]], "dry_run": True})
        return BATCH_ROUTE, fields
    return None


def needs_pl_code(item: dict) -> bool:
    # 汇兑损益批次（9M）制单要调用方给损益科目 pl_code，没有可用的缺省值，不预演。
    return item.get("route") == BATCH_ROUTE and item.get("proc_style") == "9M"


def _dry_runs(link: Link, flag: str, items: list[dict], cap: int) -> dict:
    tried = accepted = skipped = no_pl = 0
    rejected: list[dict] = []
    for item in items:
        if item.get("voucherable") is True and needs_pl_code(item):
            no_pl += 1
            continue
        plan = dry_body(link.call, flag, item)
        if plan is None:
            continue
        if tried >= cap:
            skipped += 1
            continue
        tried += 1
        try:
            link.client.call(route_path(plan[0]), plan[1])
            accepted += 1
        except U8CoError as exc:
            if len(rejected) < DIFF_LIMIT:
                rejected.append({"route": plan[0], "kind": item.get("kind"), "id": item.get("id"),
                                 "cancel_no": item.get("cancel_no"), "status": exc.status, "code": exc.code})
    return {"tried": tried, "accepted": accepted, "rejected_count": tried - accepted, "not_tried": skipped,
            "needs_pl_code": no_pl, "rejected": rejected}


def unvouchered(doc: dict, flag: str) -> int | None:
    for check in doc.get("checks") or []:
        if isinstance(check, dict) and check.get("item") == "unvouchered_" + flag.lower():
            count = check.get("count")
            return count if isinstance(count, int) else None
    return None


def _one_flag(link: Link, period: Period, flag: str, cap: int) -> dict:
    params = {"flag": flag, "date_from": period.first, "date_to": period.last, "limit": 200}
    pend = walk_route(link, "reports/arap_pending_vouchers", params)
    counts = pend.first.get("counts") if isinstance(pend.first.get("counts"), dict) else {}
    fields = common(link.call)
    fields.update({"fiscal_year": period.year, "period": period.month})
    close = link.client.call(route_path("reports/close_check"), fields)
    expected = unvouchered(close, flag)
    dry = _dry_runs(link, flag, pend.items, cap)
    bill = counts.get("bill")
    if expected is None:
        count_status = "info"
    else:
        count_status = PASS if bill == expected else FAIL
    status = verdict([count_status, PASS if dry["rejected_count"] == 0 else FAIL])
    return {"status": status, "items": len(pend.items), "counts": counts,
            "close_check_unvouchered": expected, "count_status": count_status, "dry_run": dry,
            "note": None if expected is not None else "该期间总账已结账或应收应付已结账，close_check 不列这一项"}


def run_arap_pending(link: Link, period: Period, cap: int = DRY_CAP) -> dict:
    out: dict[str, Any] = {"flags": {}}
    parts = []
    start = link.clock()
    for flag in FLAGS:
        try:
            one = _one_flag(link, period, flag, cap)
        except U8CoError as exc:
            one = {"status": ERROR, "error": {"status": exc.status, "code": exc.code}}
        out["flags"][flag] = one
        parts.append(one["status"])
    out["status"] = ERROR if ERROR in parts else verdict(parts)
    out["timing"] = {"total_ms": round((link.clock() - start) * 1000.0, 1)}
    return out


RUNNERS: dict[str, Callable[..., dict]] = {"cash_flow": run_cash_flow, "arap_pending": run_arap_pending}
