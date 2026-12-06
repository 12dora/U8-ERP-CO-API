"""经营管理运营指标 /v1/co/mgmt/ops：每个账套按段依次调桥的现有报表（库龄、产成品入库日报、生产订单进度、检验合格率、
到货准时率、销售订单准时交付、在手订单），账套之间并行；不读总账数据水位（MgmtOpsIn.meta_mode），结果按请求缓存 60 秒（没有水位，键同其他经营管理报表）。

一段失败只让该账套的这一段为 null（warnings 记 `<账套> <段>: 原因`）；生产、质量各由两次读取组成，其中一次失败只缺那一部分
（warnings 记 `<账套> <段>.<部分>: 原因`）。账套至少有一段成功就算成功；一段都没有成功时整个账套按失败处理（任务抛出其中一个错误，审计记该错误码），
全部账套都这样时同其他经营管理报表（全是功能权限不足 403 no_permission，否则 503）。

合并：各段的计数、数量、金额按账套相加，百分比按相加后的分子分母重算，不做公司间抵销。有账套缺某一段时，合并数不含该段。
"""

from __future__ import annotations

from typing import Any

from u8co_api.co_ic_aggregate import plain
from u8co_api.co_ic_core import FanResult, call_acc, run_jobs
from u8co_api.co_mgmt_core import (
    MASKED,
    MGMT_BRIDGE,
    MgmtRun,
    account_error,
    begin_mgmt,
    cache_of,
    cache_parts,
    cached,
    envelope,
    finish,
    masked_union,
    report_failures,
)
from u8co_api.co_mgmt_ops_sections import MAIN, PARTS, incomplete, merge_section, shape_section
from u8co_api.co_models_ic import IcLogin
from u8co_api.co_models_mgmt_ops import MgmtOpsIn
from u8co_api.errors import ApiError

OPS_PATH = MGMT_BRIDGE + "ops"
_REPORT = "/v1/reports/"
NOTE_NO_ELIMINATION = "合并按账套相加，不抵销公司间的内部销售、采购和调拨"
NOTE_INVENTORY = "库存取当前现存量，库龄、呆滞按登录日期（date）计算，不随期间窗口变化"
NOTE_QTY = "产量的数量跨存货直接相加（单位不同也相加），只作参考；入库单张数按存货分别计，同一张单据含多个存货时重复计"
NOTE_BACKLOG = "在手订单截至登录日期，不限期间窗口"
_NOTES = {"inventory": NOTE_INVENTORY, "production": NOTE_QTY, "backlog": NOTE_BACKLOG}

Call = tuple[str, str, str, dict[str, Any]]  # 段、部分、桥路径、请求参数


def run_ops(request, caller, action: str, _bridge_path: str, body: MgmtOpsIn) -> dict[str, Any]:
    """不读 meta，没有数据水位：每个账套用空水位进缓存键，时效是 co_mgmt_cache 对无水位的短时缓存（60 秒），
    不完整的结果不缓存。"""
    run = begin_mgmt(request, caller, action, body)
    key_parts = cache_parts(request, caller, action, body)
    value, info = cached(
        key_parts, {acc: {} for acc in run.accs}, lambda: finish(run, compute_ops(run, body)), cache_of(request.app)
    )
    request.state.mgmt_audit["cache_hit"] = info["hit"]
    return envelope(run, value, [], info)


def inner_calls(body: MgmtOpsIn) -> list[Call]:
    """请求的各段要调的桥报表（含参数）。每次都带 year（会计年度，登录日期缺省取的是当前年）。"""
    low, high = body.window()
    dated = {"date_from": low, "date_to": high}
    plans: dict[str, list[tuple[str, str, dict[str, Any]]]] = {
        "inventory": [
            (MAIN, "stock_age", {"idle_days": body.idle_days, "by_wh": False, "sort": "amount", "limit": 2000})
        ],
        "production": [
            ("output", "production_daily", {**dated, "group_by": "month", "by": "product", "limit": 5000}),
            ("mo", "mo_progress", {**dated, "open_only": True, "limit": 2000}),
        ],
        "quality": [
            (kind, "qm_pass_rate", {**dated, "kind": kind, "group_by": "month", "limit": 1})
            for kind in ("incoming", "product")
        ],
        "purchase_delivery": [(MAIN, "arrival_otif", {**dated, "group_by": "none", "overdue_limit": 1})],
        "sales_delivery": [
            (MAIN, "sales_otif", {**dated, "group_by": "none", "basis": "ship", "overdue_limit": 1})
        ],
        "backlog": [(MAIN, "open_orders", {"basis": "ship", "group_by": "customer", "limit": 10})],
    }
    year = str(body.fiscal_year)
    return [
        (section, part, _REPORT + report, {"year": year, **params})
        for section in body.wanted()
        for part, report, params in plans[section]
    ]


def _account_job(request, login: IcLogin, calls: list[Call]):
    """一个账套的任务：依次调各报表，某一次的 ApiError 记在结果里，不影响其他次；每一次都失败时抛出其中一个错误
    （优先非权限错误），账套按失败记（run_jobs 同时把错误码写进审计）。"""

    def job() -> dict:
        out: dict[tuple[str, str], Any] = {}
        for section, part, path, params in calls:
            try:
                out[(section, part)] = call_acc(request, login, path, params)
            except ApiError as exc:
                out[(section, part)] = exc
        errors = [found for found in out.values() if isinstance(found, ApiError)]
        if len(errors) == len(out):
            raise next((exc for exc in errors if exc.code != "no_permission"), errors[0])
        return out

    return job


def read_ops(run: MgmtRun, body: MgmtOpsIn) -> dict[str, FanResult]:
    """各账套的读取结果：body 是 {(段, 部分): 桥响应体 或 ApiError}。"""
    calls = inner_calls(body)
    jobs = {login.acc: _account_job(run.request, login, calls) for login in body.logins}
    return run_jobs(run.request, jobs)


def _reason(error: ApiError) -> str:
    return f"{error.message}（{error.code}）"


def _account(acc: str, raw: dict, body: MgmtOpsIn) -> tuple[dict[str, Any], dict[str, list[str]], list[str]]:
    """一个账套的输出、各段的 masked_fields、该账套的段级提醒（至少有一次读取成功，见 _account_job）。"""
    sections: dict[str, Any] = {}
    masks: dict[str, list[str]] = {}
    warnings: list[str] = []
    for section in body.wanted():
        parts: dict[str, dict | None] = {}
        for part in PARTS[section]:
            found = raw[(section, part)]
            if isinstance(found, ApiError):
                label = section if part == MAIN else f"{section}.{part}"
                warnings.append(f"{acc} {label}: {_reason(found)}")
                parts[part] = None
            else:
                parts[part] = found
        sections[section] = shape_section(section, parts)
        masks[section] = masked_union(found for found in parts.values() if found is not None)
    out: dict[str, Any] = {"ok": True, "window": dict(zip(("date_from", "date_to"), body.window())), **sections}
    masked = sorted({name for names in masks.values() for name in names})
    if masked:
        out[MASKED] = masked
    return out, masks, warnings


def _shape_accounts(
    raw: dict[str, FanResult], body: MgmtOpsIn
) -> tuple[dict[str, dict], dict[str, dict[str, list[str]]], list[str]]:
    """读取成功账套的输出、各账套各段的 masked_fields、段级提醒。"""
    by_account: dict[str, dict] = {}
    masks: dict[str, dict[str, list[str]]] = {}
    warnings: list[str] = []
    for acc, read in raw.items():
        if read.ok:
            by_account[acc], masks[acc], lines = _account(acc, read.body or {}, body)
            warnings += lines
    return by_account, masks, warnings


def compute_ops(run: MgmtRun, body: MgmtOpsIn) -> dict[str, Any]:
    raw = read_ops(run, body)
    by_account, masks, warnings = _shape_accounts(raw, body)
    # 全部账套都失败时这里抛错（403 no_permission 或 503），部分失败的账套写进 warnings、by_account。
    failures = report_failures(raw)
    by_account.update({acc: account_error(result) for acc, result in raw.items() if not result.ok})
    out: dict[str, Any] = {
        "by_account": by_account,
        "warnings": failures + warnings,
        "complete": all(result.ok for result in raw.values()),
        "notes": [_NOTES[name] for name in body.wanted() if name in _NOTES],
    }
    if run.consolidating:
        out["notes"].append(NOTE_NO_ELIMINATION)
        if out["complete"]:
            out["consolidated"], lines = consolidate_ops(body, by_account, masks)
            out["warnings"] += lines
    return plain(out)


def consolidate_ops(
    body: MgmtOpsIn, by_account: dict[str, dict], masks: dict[str, dict[str, list[str]]]
) -> tuple[dict[str, Any], list[str]]:
    """合并数；masked_fields 只取合并结果里有内容的段的字段（某段缺账套而没合并时，它的被遮字段不列）。"""
    merged: dict[str, Any] = {"window": dict(zip(("date_from", "date_to"), body.window()))}
    warnings: list[str] = []
    names: set[str] = set()
    for section in body.wanted():
        merged[section] = merge_section(section, {acc: found.get(section) for acc, found in by_account.items()})
        if incomplete(section, merged[section]):
            warnings.append(f"合并：{section} 有账套读取失败，合并数不含缺的部分")
        if merged[section] is not None:
            names.update(name for per_section in masks.values() for name in per_section.get(section, []))
    if names:
        merged[MASKED] = sorted(names)
    return merged, warnings
