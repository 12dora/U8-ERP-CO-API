"""待制单清单 arap_pending_vouchers、系统选项 options 只读用例。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_WORK_OPS 并入 ops_run 的 _OPS）。
待制单清单按应收、应付各查登录年度一次并翻页读完：游标不重不漏、各类别行数等于 counts、能否制单与 route / reason /
入参一致、核销一律不能制单；按类别再查一次个数不变；登录月份的单据个数为 0 当且仅当月末结账检查的未制单个数为 0
（结账检查按会计期间取数、清单按登记日期取数，这里非 0 时两个数不比较大小）。
系统选项核对返回键、口令类选项遮蔽、按名称筛选、分年度查询、其他子系统，以及分页参数 400。
测试操作员应没有客户、供应商数据权限限制。
"""

from __future__ import annotations

from collections import Counter

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask
from co.e2e.casespec.steps import auth_fields, invoke

_PENDING = "/v1/reports/arap_pending_vouchers"
_OPTIONS = "/v1/reports/options"
_CLOSE = "/v1/reports/close_check"
PAGE = 200
PAGE_CAP = 30
_ROUTES = {"bill": "arap/voucher", "process": "arap/process/voucher"}
_SECRET_PARTS = ("pwd", "password", "passwd", "psw", "secret", "key")
_OPTION_KEYS = {"name", "id", "caption", "type", "value", "default", "visible", "enabled"}


def _page(env: Env, body: dict) -> tuple[list[dict], dict]:
    payload = _ask(env, _PENDING, body)
    items = payload.get("items")
    if payload.get("ok") is not True or not isinstance(items, list):
        raise ValueError("ok 或 items 不对")
    return items, payload


def _walk(env: Env, body: dict) -> tuple[list[dict], dict, bool]:
    """翻页读取，返回（行，首页响应，是否读完）。"""
    query = dict(body, limit=PAGE)
    rows: list[dict] = []
    first: dict = {}
    for _ in range(PAGE_CAP):
        items, payload = _page(env, query)
        first = first or payload
        if payload.get("next") and len(items) != PAGE:
            raise ValueError("有下一页时本页应为满页")
        rows.extend(items)
        if not payload.get("next"):
            return rows, first, True
        query["after"] = payload["next"]
    return rows, first, False


def _item_problem(item: dict) -> str:
    cls, ok = item.get("class"), item.get("voucherable")
    if cls == "writeoff" and ok is not False:
        return "核销批次不应可制单"
    if ok:
        wanted = (item.get("kind"), item.get("id")) if cls == "bill" else (item.get("cancel_no"),)
        if item.get("route") != _ROUTES.get(cls) or item.get("reason") or not all(wanted):
            return "可制单行的 route、reason 或入参不对"
    elif item.get("route") is not None or not item.get("reason"):
        return "不能制单的行应没有 route 且给出原因"
    return ""


def _key(item: dict) -> tuple:
    return (item.get("class"), item.get("vouch_type"), item.get("proc_style"), item.get("code"))


def _list_problem(rows: list[dict], first: dict, complete: bool) -> str:
    keys = [_key(item) for item in rows]
    if len(set(keys)) != len(keys):
        return "翻页有重复行"
    dates = [str(item.get("reg_date")) for item in rows]
    if dates != sorted(dates):
        return "没有按登记日期升序"
    counts = first.get("counts") or {}
    if set(counts) != {"bill", "process", "writeoff"}:
        return "counts 应含三个类别"
    seen = Counter(item.get("class") for item in rows)
    if complete and any(seen.get(name, 0) != total for name, total in counts.items()):
        return "行数与 counts 不一致"
    return next((text for text in map(_item_problem, rows) if text), "")


def _side(env: Env, flag: str) -> tuple[str, int]:
    body = {"flag": flag, "date_from": env.today[:4] + "-01-01", "date_to": env.today}
    rows, first, complete = _walk(env, body)
    problem = _list_problem(rows, first, complete)
    if problem:
        return problem, 0
    _items, payload = _page(env, dict(body, kind="bill", limit=1))
    if payload.get("counts") != {"bill": first["counts"]["bill"]}:
        return "按类别查询的 counts 不一致", 0
    return _close_problem(env, flag), len(rows)


def _close_problem(env: Env, flag: str) -> str:
    year, month = int(env.today[:4]), int(env.today[5:7])
    close = _ask(env, _CLOSE, {"fiscal_year": year, "period": month})
    name = "unvouchered_" + flag.lower()
    found = [check for check in close.get("checks") or [] if check.get("item") == name]
    if not found:
        return ""
    _items, payload = _page(env, {"flag": flag, "kind": "bill", "limit": 1})
    if (payload["counts"]["bill"] == 0) != (found[0].get("count") == 0):
        return "本月单据个数与月末结账检查的未制单是否为 0 不一致"
    return ""


def pending(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    total = []
    for flag in ("AR", "AP"):
        problem, rows = _side(env, flag)
        if problem:
            return "FAIL", f"{flag}：{problem}"
        total.append(f"{flag} {rows} 行")
    return "PASS", "，".join(total)


def _option_items(env: Env, extra: dict) -> list[dict]:
    payload = _ask(env, _OPTIONS, extra)
    items = payload.get("items")
    if payload.get("ok") is not True or not isinstance(items, list):
        raise ValueError("ok 或 items 不对")
    return items


def _option_problem(item: dict) -> str:
    secret = any(part in str(item.get("name")).lower() for part in _SECRET_PARTS)
    if set(item) != _OPTION_KEYS | ({"redacted"} if secret else set()):
        return f"{item.get('name')} 返回键不对"
    if secret and (item["value"] is not None or item["default"] is not None or item["redacted"] is not True):
        return f"{item.get('name')} 没有遮蔽"
    return ""


def _options_problem(env: Env, items: list[dict]) -> str:
    problem = next((text for text in map(_option_problem, items) if text), "")
    if problem:
        return problem
    names = [item["name"] for item in items[:3]]
    picked = _option_items(env, {"sys_id": "GL", "names": names})
    if sorted(item["name"] for item in picked) != sorted(names):
        return "按名称筛选结果不对"
    for sys_id in ("AR", "SA"):
        other = _option_items(env, {"sys_id": sys_id})
        if not other or any(map(_option_problem, other)):
            return f"{sys_id} 选项为空或遮蔽不对"
    _option_items(env, {"fiscal_year": int(env.today[:4])})
    status, _payload = invoke(env.client, _OPTIONS, dict(auth_fields(env), limit=1))
    return "" if status == 400 else "带 limit 应返回 400"


def options(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    items = _option_items(env, {})
    if not items:
        return "FAIL", "总账选项为空"
    problem = _options_problem(env, items)
    return ("FAIL", problem) if problem else ("PASS", f"总账选项 {len(items)} 项")


RPT_WORK_OPS = {
    "report_arap_pending_vouchers": pending,
    "report_options": options,
}

_CASES = (
    (
        "report_arap_pending_vouchers",
        "报表：待制单清单（翻页、个数、能否制单与结账检查一致）",
        (_PENDING, _CLOSE),
        ("rpt:arap",),
    ),
    ("report_options", "报表：系统选项（口令类遮蔽、按名称与年度查询、不分页）", (_OPTIONS,), ("rpt:gl",)),
)


def rpt_work_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            op.replace("_", "-"),
            title,
            (),
            (Step("custom", sql_name=op, id_from="none"),),
            True,
            tags=frozenset(("wave:2", *tags)),
            routes=routes,
        )
        for op, title, routes, tags in _CASES
    ]
