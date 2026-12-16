"""单据表体 500 行上限与 512 KiB 请求体上限回归用例（stock_lines_cap）。

stock-lines-cap-500：500 行 other_in 新增 → 核对 rdrecords08 500 行 → 全部 500 行改数量 → 删除归零，记录耗时。
stock-lines-cap-over-400：501 行 other_in → 400 lines「lines 必须是 1 到 500 行」，无落库。
stock-lines-cap-dry：500 行 other_in dry_run → 200 rollback，lines_total=500，无落库。
stock-body-limit-400：请求体超过 512 KiB → 400「请求体超过 512 KiB」。
"""

from __future__ import annotations

import time

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_CAP = 500
_MEMO = "CO桥500行回归"


def plain_in_pick_sql() -> str:
    return """SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(w.cWhCode)) + N'|' + LTRIM(RTRIM(s.cRdCode)) + N'|' + LTRIM(RTRIM(i.cInvCode)) AS v
FROM dbo.Warehouse AS w
CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 1 AND bRdEnd = 1 ORDER BY cRdCode) AS s
CROSS JOIN (SELECT TOP (1) cInvCode FROM dbo.Inventory
            WHERE ISNULL(bInvBatch, 0) = 0 AND ISNULL(bInvQuality, 0) = 0 AND ISNULL(iGroupType, 0) = 0
            ORDER BY cInvCode) AS i
WHERE ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0
ORDER BY w.cWhCode;
"""


def rd08_count_sql(doc_id: int) -> str:
    return f"SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v FROM dbo.rdrecords08 WHERE ID = {int(doc_id)};"


def rd08_ids_sql(doc_id: int) -> str:
    return (
        f"SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), AutoID) AS v"
        f" FROM dbo.rdrecords08 WHERE ID = {int(doc_id)} ORDER BY AutoID;"
    )


def rd08_total_sql() -> str:
    return "SET NOCOUNT ON; SELECT N'ROW:' + CONVERT(varchar(20), COUNT(*)) AS v FROM dbo.RdRecord08;"


def stock_lines_cap_samples() -> list[tuple[str, str]]:
    return [
        ("lines_cap_plain_in_pick", plain_in_pick_sql()),
        ("lines_cap_rd08_count", rd08_count_sql(1)),
        ("lines_cap_rd08_ids", rd08_ids_sql(1)),
        ("lines_cap_rd08_total", rd08_total_sql()),
    ]


def _pick_in(run: _Run) -> tuple[str, str, str]:
    parts = run.pick(plain_in_pick_sql(), 3)
    if parts is None:
        raise _NotApplicable("挑不到非货位仓、入库收发类别或普通存货")
    return parts[0], parts[1], parts[2]


def _head(run: _Run, wh: str, rd: str) -> dict:
    return {"ddate": run.env.today, "cwhcode": wh, "crdcode": rd, "cmemo": _MEMO}


def _lines_500(inv: str, count: int) -> list[dict]:
    return [{"cinvcode": inv, "iquantity": 1, "iunitcost": 2.5} for _ in range(count)]


def _cap_500(run: _Run) -> tuple[str, str]:
    wh, rd, inv = _pick_in(run)
    t0 = time.monotonic()
    doc = run.made(_CREATE, {"type": "other_in", "head": _head(run, wh, rd), "lines": _lines_500(inv, _CAP)}, "500行新增")
    t_create = time.monotonic() - t0
    run.drop("other_in", doc)
    if run.cell(rd08_count_sql(doc)) != str(_CAP):
        raise _Fail(f"新增后 rdrecords08 应为 {_CAP} 行")
    raw_ids = [c.strip() for c in run.cells(rd08_ids_sql(doc)) if c.strip().isdigit()]
    if len(raw_ids) != _CAP:
        raise _Fail(f"读到 {len(raw_ids)} 个行主键，应为 {_CAP}")
    upd = [{"op": "update", "line_id": int(lid), "iquantity": 2} for lid in raw_ids]
    t1 = time.monotonic()
    res = run.ok(_UPDATE, {"type": "other_in", "id": doc, "lines": upd}, "500行修改")
    t_update = time.monotonic() - t1
    if res.get("lines") != _CAP:
        raise _Fail(f"修改后 lines 应为 {_CAP}，实际 {res.get('lines')}")
    t2 = time.monotonic()
    run.settle(1)
    t_del = time.monotonic() - t2
    if run.cell(rd08_count_sql(doc)) != "0":
        raise _Fail("删除后 rdrecords08 仍有残留行")
    return "PASS", f"500行 other_in({doc})：新增 {t_create:.2f}s，全量改数量 {t_update:.2f}s，删除 {t_del:.2f}s"


def _cap_over_400(run: _Run) -> tuple[str, str]:
    wh, rd, inv = _pick_in(run)
    before = run.cell(rd08_total_sql())
    status, payload = run.send(_CREATE, {"type": "other_in", "head": _head(run, wh, rd), "lines": _lines_500(inv, _CAP + 1)})
    if status != 400 or f"1 到 {_CAP} 行" not in str(payload.get("message") or ""):
        raise _Fail(f"501行应 400「lines 必须是 1 到 {_CAP} 行」，实际 {status} {payload.get('message')}")
    if run.cell(rd08_total_sql()) != before:
        raise _Fail("501行被拒后单据张数发生了变化")
    return "PASS", f"501行拒绝 400：{payload.get('message')}"


def _cap_dry(run: _Run) -> tuple[str, str]:
    wh, rd, inv = _pick_in(run)
    before = run.cell(rd08_total_sql())
    payload = run.ok(_CREATE, {"type": "other_in", "head": _head(run, wh, rd), "lines": _lines_500(inv, _CAP), "dry_run": True}, "500行预演")
    docs = payload.get("docs") if isinstance(payload.get("docs"), list) else []
    total = docs[0].get("lines_total") if docs and isinstance(docs[0], dict) else None
    if payload.get("mode") != "rollback" or total != _CAP:
        raise _Fail(f"500行预演应 rollback 且 lines_total={_CAP}，实际 mode={payload.get('mode')} lines_total={total}")
    if run.cell(rd08_total_sql()) != before:
        raise _Fail("500行预演后单据张数变化")
    return "PASS", f"500行 other_in 预演 rollback，lines_total={_CAP}，无落库"


def _body_limit_400(run: _Run) -> tuple[str, str]:
    big_head = {"ddate": run.env.today, "cwhcode": "W901", "crdcode": "R901", "cmemo": "A" * (520 * 1024)}
    status, payload = run.send(_CREATE, {"type": "other_in", "head": big_head, "lines": [{"cinvcode": "I0001", "iquantity": 1}]})
    if status != 400 or "512 KiB" not in str(payload.get("message") or ""):
        raise _Fail(f"超过 512 KiB 应 400「请求体超过 512 KiB」，实际 {status} {payload.get('message')}")
    return "PASS", f"超 512 KiB 拒绝 400：{payload.get('message')}"


def _op(fn):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, fn)

    return run_op


STOCK_LINES_CAP_OPS = {
    "stock_lines_cap_500": _op(_cap_500),
    "stock_lines_cap_over_400": _op(_cap_over_400),
    "stock_lines_cap_dry": _op(_cap_dry),
    "stock_body_limit_400": _op(_body_limit_400),
}


def stock_lines_cap_cases() -> list[CaseSpec]:
    tags = frozenset(("new:other_in", "w:other_in", "stock"))
    return [
        CaseSpec("stock-lines-cap-500", "500行 other_in 新增、全量修改、删除并核对行数与耗时", (),
                 (Step("custom", sql_name="stock_lines_cap_500", id_from="none"),), True, tags=tags, routes=(_CREATE, _UPDATE, _DELETE)),
        CaseSpec("stock-lines-cap-over-400", "501行 other_in 被桥拒绝 400 且无落库", (),
                 (Step("custom", sql_name="stock_lines_cap_over_400", id_from="none"),), True, tags=frozenset(("probe",)), routes=(_CREATE,)),
        CaseSpec("stock-lines-cap-dry", "500行 other_in 预演回滚且 lines_total=500", (),
                 (Step("custom", sql_name="stock_lines_cap_dry", id_from="none"),), True, tags=tags, routes=(_CREATE,)),
        CaseSpec("stock-body-limit-400", "请求体超过 512 KiB 拒绝 400", (),
                 (Step("custom", sql_name="stock_body_limit_400", id_from="none"),), True, tags=frozenset(("probe",)), routes=(_CREATE,)),
    ]
