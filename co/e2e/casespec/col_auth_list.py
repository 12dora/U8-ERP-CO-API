"""字段权限遮蔽：列表类响应的通用键名（wh_code、verifier……）按物理列遮，与 vouchers/load 一致。

准备、临时字段权限行和收尾同 col_auth（独占；缺前提记 N/A）。col-auth-mask-list-keys：0303 cWhCode、cHandler、cCode
不可见时，销售出库单的 load（表头、code、state）、list、search 和 doc_trace 的起点节点都置空并列进 masked_fields，id 和单据日期照给。
col-auth-mask-list-filters：0303 cWhCode、dDate 不可见时，按仓库筛选（list、search）和 search 的 order=desc 403，field 指出请求字段；
按单号筛选照常。
"""

from __future__ import annotations

from co.e2e.casespec import col_auth as ca
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import Fail
from co.e2e.casespec.model import CaseSpec, Step

TRACE = "/v1/reports/doc_trace"
OP = "col_auth_list_keys"
PLAN = ca.Plan("0303", ("cWhCode", "cHandler", "cCode"), "sale_out")
LIST_KEYS = frozenset(("WH_CODE", "VERIFIER", "CODE"))
_PAGE = 20

FILTER_OP = "col_auth_list_filters"
FILTER_PLAN = ca.Plan("0303", ("cWhCode", "dDate"), "sale_out")
# 仓库编码取不存在的值：放行时返回空页，不依赖账套数据。
_NONE = "NO-SUCH"
REFUSED = (
    (ca.LIST, {"filter": {"wh_code": _NONE}}, "filter.wh_code"),
    (ca.SEARCH, {"warehouse": _NONE}, "warehouse"),
    (ca.SEARCH, {"order": "desc"}, "order"),
)


def _rows(env: Env, route: str, what: str) -> dict:
    return ca.ok(env, route, {"type": PLAN.kind, "limit": _PAGE}, what)


def _trace(env: Env, doc_id: int) -> dict:
    return ca.ok(env, TRACE, {"type": PLAN.kind, "id": doc_id, "depth": 1}, "单据追溯 ")


def _origin(payload: dict, doc_id: int) -> dict:
    """追溯结果里的起点节点；没有时报错。"""
    for node in payload.get("nodes") or []:
        if node.get("type") == PLAN.kind and node.get("id") == doc_id:
            return node
    raise Fail("单据追溯没有返回起点单据")


def _pick(env: Env) -> int:
    """列表里第一张仓库、审核人、单号都有值的单据；没有时为 0。"""
    for item in _rows(env, ca.LIST, "列表 ").get("items") or []:
        if ca.shown(item, LIST_KEYS) == LIST_KEYS:
            return item["id"]
    return 0


def _check(case: ca._Case, doc_id: int) -> str:
    env = case.env
    # 表头的物理列名和顶层 code、state.verifier 不分大小写一起看。
    loaded = ca._load(case, doc_id)
    problem = ca.mask_problem(loaded, case.names | LIST_KEYS, frozenset(("CODE", "VERIFIER")), "读取 ")
    if loaded.get("id") != doc_id or (loaded.get("state") or {}).get("verified") is not True:
        problem = problem or "读取的 id、state.verified 应照给"
    for route, what in ((ca.LIST, "列表 "), (ca.SEARCH, "查询 ")):
        payload = _rows(env, route, what)
        problem = problem or ca.mask_problem(payload, LIST_KEYS, LIST_KEYS, what)
        if not ca.shown(payload, frozenset(("ID",))) or not ca.shown(payload, frozenset(("DOC_DATE",))):
            problem = problem or f"{what}的 id 或 doc_date 没有值（只应遮蔽不可见的列）"
    node = _origin(_trace(env, doc_id), doc_id)
    if node.get("code") is not None or node.get("date") is None:
        problem = problem or "追溯起点的 code 应为 null、date 应有值"
    if problem:
        raise Fail(problem)
    return f"{PLAN.kind} {doc_id}：0303 的仓库、审核人、单号不可见时读取、列表、查询、追溯一致置空，其他键照给"


def _restored(env: Env, doc_id: int) -> str:
    payload = _rows(env, ca.LIST, "列表 ")
    if ca.shown(payload, LIST_KEYS) != LIST_KEYS or ca.masked_of(payload) & LIST_KEYS:
        return "删除字段权限行后列表的仓库、审核人、单号仍被遮蔽"
    return "" if _origin(_trace(env, doc_id), doc_id).get("code") else "删除字段权限行后追溯的 code 仍没有值"


def list_keys(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    case = ca._Case(env, spec, PLAN)
    reason = case.not_ready()
    if reason:
        return "N/A", reason
    doc_id = _pick(env)
    if not doc_id:
        return "N/A", f"{PLAN.kind} 列表前 {_PAGE} 张没有仓库、审核人、单号都有值的单据"
    return ca._run(case, lambda: _check(case, doc_id), lambda: _restored(env, doc_id))


def _ask(env: Env, route: str, extra: dict) -> tuple[int, dict]:
    return ca.send(env, route, {"type": FILTER_PLAN.kind, "limit": _PAGE, **extra})


def _check_filters(env: Env) -> str:
    for route, extra, field in REFUSED:
        status, payload = _ask(env, route, extra)
        got = (status, payload.get("code"), payload.get("field"))
        if got != (403, "no_permission", field):
            raise Fail(f"按不可见列查询应得 403 no_permission field={field}，实际 {got}"[:240])
    status, payload = _ask(env, ca.LIST, {"filter": {"code": _NONE}})
    if status != 200:
        raise Fail(f"按可见列筛选应照常，实际 {status} {payload.get('code')}"[:240])
    return f"{FILTER_PLAN.kind}：0303 的仓库、日期不可见时按仓库筛选和按日期降序 403，按单号筛选照常"


def _filters_restored(env: Env) -> str:
    for route, extra, field in REFUSED:
        status, payload = _ask(env, route, extra)
        if status != 200:
            return f"删除字段权限行后 {field} 仍得 {status} {payload.get('code')}"[:240]
    return ""


def list_filters(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    case = ca._Case(env, spec, FILTER_PLAN)
    reason = case.not_ready()
    if reason:
        return "N/A", reason
    return ca._run(case, lambda: _check_filters(env), lambda: _filters_restored(env))


LIST_KEY_OPS = {OP: ca._guarded(list_keys), FILTER_OP: ca._guarded(list_filters)}


def list_key_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            "col-auth-mask-list-keys",
            "字段权限：0303 仓库、审核人、单号不可见时读取、列表、查询、追溯一致置空，结束删行",
            (),
            (Step("custom", sql_name=OP, id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("perm", "col-auth")),
            routes=(ca.LOAD, ca.LIST, ca.SEARCH, TRACE, ca.SNAP),
            exclusive=True,
        ),
        CaseSpec(
            "col-auth-mask-list-filters",
            "字段权限：0303 仓库、日期不可见时按它们筛选、排序 403，结束删行",
            (),
            (Step("custom", sql_name=FILTER_OP, id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("perm", "col-auth")),
            routes=(ca.LIST, ca.SEARCH, ca.SNAP),
            exclusive=True,
        ),
    ]
