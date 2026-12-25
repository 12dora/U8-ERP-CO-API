"""通用报表 reports/uap/*（U8 自己的报表组件）只读用例。不改账套库（只读核对由桥在 GetSql 前后比对）。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_UAP_OPS 并入 ops_run）。报表用已验证的「发货单开票收款勾对表」，区间取登录日期之前的整月。
目录 → 说明（过滤项含 dDate）→ 运行（verify_readonly，测试账套以外桥 403 时不带它重跑）：readonly_check.ok、列不为空；
同条件再跑一次应命中缓存；有 next 时翻一页，列不变；翻页改条件 400 cursor_mismatch。桥没开通用报表（403）记 N/A。
"""

from __future__ import annotations

import datetime as dt

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.steps import auth_fields, invoke

LIMIT = 2
_TRIES = 3
REPORT = "SA[__]发货单开票收款勾对表"
_ROOT = "/v1/reports/uap/"


def _months(env: Env, count: int) -> list[list[str]]:
    """登录日期之前的几个整月，近的在前。"""
    out, first = [], dt.date.fromisoformat(env.today[:10]).replace(day=1)
    for _ in range(count):
        last = first - dt.timedelta(days=1)
        first = last.replace(day=1)
        out.append([first.isoformat(), last.isoformat()])
    return out


def _call(env: Env, name: str, extra: dict) -> tuple[int, dict]:
    fields = auth_fields(env)
    fields.update(extra)
    return invoke(env.client, _ROOT + name, fields)


def _check_meta(env: Env) -> str:
    status, cat = _call(env, "catalog", {"sub": "SA", "q": "发货单开票收款勾对", "limit": 20})
    if status != 200:
        return f"catalog {status} {cat.get('code')}"
    if not any(item.get("id") == REPORT and item.get("runnable") for item in cat.get("items") or []):
        return "目录里没有可运行的勾对表"
    status, desc = _call(env, "describe", {"report": REPORT})
    if status != 200:
        return f"describe {status} {desc.get('code')}"
    names = {f.get("name") for f in desc.get("filters") or []}
    if "dDate" not in names or not desc.get("views"):
        return "说明里缺 dDate 过滤项或视图"
    return ""


def _first(env: Env, body: dict) -> tuple[int, dict, str]:
    status, payload = _call(env, "run", dict(body, verify_readonly=True))
    if status == 403 and payload.get("code") == "no_permission" and "verify_readonly" in str(payload.get("message")):
        status, payload = _call(env, "run", body)
        return status, payload, "（非测试账套，未做只读核对）"
    if status == 200 and not (payload.get("readonly_check") or {}).get("ok"):
        changed = "、".join((payload.get("readonly_check") or {}).get("changed_tables") or []) or "未列出"
        return 0, payload, f"readonly_check 不是 ok，变化的表：{changed}"
    return status, payload, ""


def _clean_run(env: Env) -> tuple[dict, int, dict, str]:
    """只读核对比对整个账套库，U8 后台任务恰好写库也会不符：换一个月（避开缓存）再试，报表组件自己写库时每次都不符。"""
    notes = []
    for month in _months(env, _TRIES):
        body = {"report": REPORT, "filters": {"dDate": month}, "limit": LIMIT}
        status, payload, note = _first(env, body)
        if status != 0:
            return body, status, payload, note + "".join(f"（另有一次 {text}）" for text in notes)
        notes.append(note)
    return {}, 0, {}, "；".join(notes)


def _paging(env: Env, body: dict, first: dict) -> str:
    repeat_status, repeat = _call(env, "run", body)
    if repeat_status != 200 or repeat.get("cache_hit") is not True:
        return f"同条件重跑没有命中缓存（{repeat_status} {repeat.get('cache_hit')}）"
    bad_status, bad = _call(env, "run", dict(body, after=first["next"], filters={"dDate": ["2000-01-01", "2000-01-31"]}))
    if bad_status != 400 or bad.get("code") != "cursor_mismatch":
        return f"改条件翻页应为 400 cursor_mismatch，实际 {bad_status} {bad.get('code')}"
    status, second = _call(env, "run", dict(body, after=first["next"]))
    if status != 200 or not second.get("rows"):
        return f"翻页 {status} {second.get('code')}，或有 next 但下一页没有行"
    if second.get("columns") != first.get("columns"):
        return "翻页后列变了"
    return ""


def report_uap(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    status, probe = _call(env, "catalog", {"limit": 1})
    if status == 403 and probe.get("code") == "feature_disabled":
        return "N/A", "桥没有开通用报表（uapReports.enabled）"
    problem = _check_meta(env)
    if problem:
        return "FAIL", problem
    body, status, first, note = _clean_run(env)
    if status != 200:
        return "FAIL", note or f"run {status} {first.get('code')} {first.get('message')}"[:200]
    rows, cols = first.get("rows") or [], first.get("columns") or []
    if not cols or len(rows) > LIMIT or any(len(row) != len(cols) for row in rows):
        return "FAIL", "列为空、行数超过 limit 或行与列不对齐"
    if not first.get("next"):
        return "PASS", f"{first.get('total')} 行，只有一页，未核对缓存与翻页{note}"
    problem = _paging(env, body, first)
    if problem:
        return "FAIL", problem
    return "PASS", f"{first.get('total')} 行，{len(cols)} 列，缓存与翻页正常{note}"


RPT_UAP_OPS = {"report_uap": report_uap}


def rpt_uap_cases() -> list[CaseSpec]:
    steps = (Step("custom", sql_name="report_uap", id_from="none"),)
    return [
        CaseSpec(
            "report-uap",
            "通用报表：目录、说明、运行（只读核对、缓存、翻页、改条件翻页 400）",
            (),
            steps,
            True,
            tags=frozenset(("wave:2", "rpt:trace")),
            routes=(_ROOT + "catalog", _ROOT + "describe", _ROOT + "run"),
        )
    ]
