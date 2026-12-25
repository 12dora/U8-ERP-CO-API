"""只读：单据列表的来源单据、存货筛选和批次档案。不改库。

list-source-filter：挑最新一张直接挂采购订单行的采购入库单，按来源订单 id、订单号和行上的存货在 vouchers/list、
vouchers/search 里都能找到它；与 changed_since 一起给（水位之后）不再返回；不适用的来源类型 400。
archive-read-batch-property：批次档案列出前几条、按编码读取、批量读取、查字段名称，用水位增量读。
账套里没有对应数据记 N/A。步骤 kind 为 "custom"。
"""

from __future__ import annotations

import re

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke

_LIST = "/v1/vouchers/list"
_SEARCH = "/v1/vouchers/search"
_ARC = "/v1/archives/"
_ID = re.compile(r"^[1-9][0-9]{0,9}\Z")
_ARCHIVE = "batch_property"


def source_pick_sql() -> str:
    # 入库单 ID|采购订单 ID|订单号|存货编码。存货编码里有分隔符的不挑。
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + CONVERT(varchar(20), r.ID) + N'|' + CONVERT(varchar(20), o.POID) + N'|' + o.cPOID
  + N'|' + r.cInvCode AS v
FROM dbo.rdrecords01 AS r
JOIN dbo.PO_Podetails AS l ON l.ID = r.iPOsID
JOIN dbo.PO_Pomain AS o ON o.POID = l.POID
WHERE CHARINDEX(N'|', r.cInvCode + o.cPOID) = 0
ORDER BY r.ID DESC;
"""


def _ask(env: Env, route: str, extra: dict) -> tuple[int, dict]:
    fields = auth_fields(env)
    fields.update(extra)
    return invoke(env.client, route, fields)


def _ok(env: Env, route: str, extra: dict) -> dict:
    status, payload = _ask(env, route, extra)
    if status != 200 or payload.get("ok") is not True:
        raise ValueError(f"{route} {status} {payload.get('code')} {payload.get('message')}"[:200])
    return payload


def _ids(payload: dict) -> list[int]:
    return [item.get("id") for item in payload.get("items") or []]


def _source_problem(env: Env, receipt: int, order: int, code: str, inventory: str) -> str:
    # 从挑出的入库单之前续读，它是第一条，来源订单的入库单再多也在第一页。
    after = receipt - 1
    by_id = {"source_type": "purchase_order", "source_id": order}
    by_code = {"source_type": "purchase_order", "source_code": code, "inventory": inventory}
    for filters in (by_id, by_code):
        listed = _ok(env, _LIST, {"type": "purchase_in", "filter": filters, "after": after, "limit": 500})
        if receipt not in _ids(listed):
            return "列表按来源筛选找不到挑出的入库单"
        if receipt not in _ids(_ok(env, _SEARCH, {"type": "purchase_in", **filters, "after": after, "limit": 200})):
            return "查询按来源筛选找不到挑出的入库单"
    changed = {"type": "purchase_in", "filter": by_id, "changed_since": listed["watermark"], "after": after}
    if receipt in _ids(_ok(env, _LIST, changed)):
        return "水位之后不应再返回未改的入库单"
    status, payload = _ask(env, _LIST, {"type": "purchase_in", "filter": {"source_type": "sale_order", "source_id": 1}})
    if status != 400 or payload.get("code") != "bad_request":
        return f"不适用的来源类型应 400，实际 {status} {payload.get('code')}"
    return ""


def list_source(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    cell = first_cell(run_guarded(env, source_pick_sql(), spec.name)).strip()
    parts = cell.split("|")
    if len(parts) != 4 or not (_ID.fullmatch(parts[0]) and _ID.fullmatch(parts[1])):
        return "N/A", "本账套没有直接挂采购订单行的采购入库单"
    problem = _source_problem(env, int(parts[0]), int(parts[1]), parts[2], parts[3])
    if problem:
        return "FAIL", problem
    return "PASS", f"入库单 {parts[0]} ← 采购订单 {parts[1]}"


def _batch_problem(env: Env, first: dict, watermark: str) -> str:
    code = first["code"]
    got = _ok(env, _ARC + "get", {"archive": _ARCHIVE, "code": code})
    if got.get("fields", {}).get("cBatch") != first["name"]:
        return "按编码读到的批号与列表不一致"
    many = _ok(env, _ARC + "get_many", {"archive": _ARCHIVE, "codes": [code]})
    if [item.get("code") for item in many.get("items") or []] != [code]:
        return "批量读取没有返回这条"
    meta = _ok(env, "/v1/meta/fields", {"archive": _ARCHIVE})
    if any(not field.get("name") or not field.get("label") for field in meta.get("fields") or [{}]):
        return "批次属性缺名称"
    since = _ok(env, _ARC + "list", {"archive": _ARCHIVE, "changed_since": watermark, "limit": 5})
    if any(item.get("code") == code for item in since.get("items") or []):
        return "水位之后不应再返回未改的批次"
    return ""


def batch_read(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    page = _ok(env, _ARC + "list", {"archive": _ARCHIVE, "limit": 2})
    items = page.get("items") or []
    if not items:
        return "N/A", "本账套没有批次档案"
    problem = _batch_problem(env, items[0], page["watermark"])
    if not problem and page.get("next"):
        more = _ok(env, _ARC + "list", {"archive": _ARCHIVE, "after": page["next"], "limit": 2})
        if {item["code"] for item in more.get("items") or []} & {item["code"] for item in items}:
            problem = "续读返回了上一页的批次"
    if problem:
        return "FAIL", problem
    return "PASS", f"读到 {len(items)} 条批次档案"


LIST_FILTER_OPS = {"list_source": list_source, "batch_read": batch_read}


def _custom(op: str) -> Step:
    return Step("custom", sql_name=op, id_from="none")


def list_filter_cases() -> list[CaseSpec]:
    return [
        CaseSpec("list-source-filter", "列表与查询：按来源单据、存货筛选，配合 changed_since", (), (_custom("list_source"),),
                 True, optional=True, routes=(_LIST, _SEARCH)),
        CaseSpec("archive-read-batch-property", "批次档案列表、读取、批量读取、字段名称、增量", (), (_custom("batch_read"),),
                 True, optional=True, routes=(_ARC + "list", _ARC + "get", _ARC + "get_many", "/v1/meta/fields")),
    ]
