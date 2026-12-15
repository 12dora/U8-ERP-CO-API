"""审核、弃审挑来的已有单据：写入策略 sameMonth 为 block 的通道上，单据日期与登录日期不同月时桥答 409 cross_month。
用例不是专测这条拒绝时，回读单据存的日期，确实与登录日期不同月才按存的日期登录重发一次（U8 的审核日期随之是单据日期），
并在步骤说明里记「按单据日期 X 重发」。只认下面登记了表头表的类型；别的不重发。
"""

from __future__ import annotations

import re

from co.e2e.casespec.assertutil import sql_cells
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import Step
from co.e2e.casespec.sqlexec import run_guarded

_DAY = re.compile(r"^[0-9]{4}-[0-9]{2}-[0-9]{2}\Z")
# 单据类型 → (表头表, 主键列)，日期列都是 dDate。
_HEADS = {
    "sale_order": ("SO_SOMain", "ID"),
    "dispatch": ("DispatchList", "DLID"),
    "sale_return": ("DispatchList", "DLID"),
    "sale_invoice": ("SaleBillVouch", "SBVID"),
    "sale_out": ("rdrecord32", "ID"),
    "purchase_in": ("RdRecord01", "ID"),
    "other_in": ("RdRecord08", "ID"),
    "other_out": ("RdRecord09", "ID"),
    "product_in": ("RdRecord10", "ID"),
    "material_out": ("RdRecord11", "ID"),
}


def month_retry(route: str, expected: str, fields: dict, status: int, payload: dict) -> str | None:
    """要不要按单据日期重发：是则返回桥 detail 里的单据类型，否则 None。纯判断。"""
    if status != 409 or expected == "cross_month" or not route.endswith("/verify") or payload.get("code") != "cross_month":
        return None
    detail = payload.get("detail")
    if not isinstance(detail, dict) or "id" in detail or detail.get("type") not in _HEADS:
        return None
    doc_id = fields.get("id")
    return detail["type"] if type(doc_id) is int and doc_id > 0 else None


def stored_day_sql(kind: str, doc_id: int) -> str:
    table, key = _HEADS[kind]
    if type(doc_id) is not int or doc_id <= 0:
        raise ValueError("单据主键必须是正整数")
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(10), h.dDate, 23) AS v\nFROM dbo.{table} AS h WHERE h.{key} = {doc_id};\n"


def retry_fields(env: Env, label: str, step: Step, fields: dict, reply: tuple[int, dict]) -> tuple[dict, str] | None:
    """(重发的请求体, 步骤说明的附注)；不重发为 None。reply 是 (状态, 响应)。存的日期与登录日期同月（拒绝另有原因）时不重发。"""
    kind = month_retry(step.route, step.code, fields, reply[0], reply[1])
    if kind is None:
        return None
    cells = sql_cells(run_guarded(env, stored_day_sql(kind, fields["id"]), label))
    day = cells[0].strip() if cells else ""
    login = str(fields.get("date") or env.today)
    if _DAY.fullmatch(day) is None or day[:7] == login[:7]:
        return None
    return {**fields, "date": day}, f"按单据日期 {day} 重发"


def month_retry_samples() -> list[tuple[str, str]]:
    return [("month-retry-" + kind.replace("_", "-"), stored_day_sql(kind, 101)) for kind in sorted(_HEADS)]
