"""盘点单审核、弃审（stock_check verify）回归用例。

stock-check-verify：同一仓库依次做一盈一亏、只盈、只亏、无差异四张盘点单，每张：新建 → 审核（生成盘盈其他入库、盘亏其他出库，
核对来源、业务类型、来源单号和数量）→ 已审核删除 409 → 弃审（生成单随之删除）→ 删除。
stock-check-verify-batch：自建一种批次存货，用其他入库单做出两个批号的结存，再一盈一亏，生成单带原批号。
stock-check-verify-dry：审核预演 rollback，单据仍未审核、没有生成单。
"""

from __future__ import annotations

from dataclasses import dataclass
from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import Made, made_guard, made_inventory
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run

_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_KIND = "stock_check"
_MEMO = "CO桥盘点审核回归"
_IN = ("other_in", "盘盈入库")
_OUT = ("other_out", "盘亏出库")
_BATCH_FLAGS = {"bInvBatch": 1, "bInvQuality": 0, "bSerial": 0, "bPropertyCheck": 0}
_BATCHES = ("E2ECHK1", "E2ECHK2")
# w 是 Warehouse，i 是 Inventory。
_WH_OK = (
    "ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0 AND NOT EXISTS (SELECT 1 FROM dbo.CheckVouch AS v"
    " WHERE v.cWhCode = w.cWhCode AND ISNULL(LTRIM(RTRIM(v.cAccounter)), N'') = N'')"
)
_INV_OK = "ISNULL(i.bInvQuality, 0) = 0 AND ISNULL(i.bSerial, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0 AND i.dEDate IS NULL"


def pick_sql() -> str:
    """一个没有未审核盘点单的非货位仓库，和其中现存量（扣去待出）不少于 2 的两种普通存货。"""
    free = " ".join(f"AND ISNULL(c.cFree{n}, N'') = N''" for n in range(1, 11))
    return f"""SET NOCOUNT ON;
WITH S AS (
  SELECT c.cWhCode, c.cInvCode
  FROM dbo.CurrentStock AS c
  JOIN dbo.Inventory AS i ON i.cInvCode = c.cInvCode
  JOIN dbo.Warehouse AS w ON w.cWhCode = c.cWhCode
  WHERE {_WH_OK} AND ISNULL(i.bInvBatch, 0) = 0 AND {_INV_OK} AND ISNULL(c.cBatch, N'') = N'' {free}
  GROUP BY c.cWhCode, c.cInvCode
  HAVING SUM(ISNULL(c.iQuantity, 0) - ISNULL(c.fOutQuantity, 0)) >= 2
)
SELECT TOP (1) N'ROW:' + LTRIM(RTRIM(a.cWhCode)) + N'|' + LTRIM(RTRIM(a.cInvCode)) + N'|' + LTRIM(RTRIM(z.cInvCode)) AS v
FROM S AS a JOIN S AS z ON z.cWhCode = a.cWhCode AND z.cInvCode > a.cInvCode
ORDER BY a.cWhCode, a.cInvCode, z.cInvCode;
"""


def rd_style_sql() -> str:
    """末级入库、出库收发类别各一个（账套可能没有「盘盈入库」「盘亏出库」）。"""
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + LTRIM(RTRIM(i.cRdCode)) + N'|' + LTRIM(RTRIM(o.cRdCode)) AS v"
        " FROM (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 1 AND bRdEnd = 1 ORDER BY cRdCode) AS i"
        " CROSS JOIN (SELECT TOP (1) cRdCode FROM dbo.Rd_Style WHERE bRdFlag = 0 AND bRdEnd = 1 ORDER BY cRdCode) AS o;"
    )


def book_sql(doc: int) -> str:
    return (
        "SET NOCOUNT ON; SELECT N'ROW:' + LTRIM(RTRIM(cInvCode)) + N'|' + CONVERT(varchar(40), ISNULL(iCVQuantity, 0)) AS v"
        f" FROM dbo.CheckVouchs WHERE ID = {int(doc)} ORDER BY AutoID;"
    )


def made_sql(doc: int) -> str:
    """按来源单号读生成的其他入库、其他出库行：类型、主键、来源、业务类型、审核人、存货、批号、数量。"""
    part = (
        "SELECT N'ROW:{kind}|' + CONVERT(varchar(20), r.ID) + N'|' + ISNULL(r.cSource, N'') + N'|' + ISNULL(r.cBusType, N'')"
        " + N'|' + ISNULL(r.cHandler, N'') + N'|' + LTRIM(RTRIM(s.cInvCode)) + N'|' + ISNULL(s.cBatch, N'')"
        " + N'|' + CONVERT(varchar(40), ISNULL(s.iQuantity, 0)) AS v"
        " FROM dbo.CheckVouch AS h JOIN dbo.{head} AS r ON r.cBusCode = h.cCVCode AND r.cSource = N'盘点'"
        " JOIN dbo.{body} AS s ON s.ID = r.ID WHERE h.ID = {doc}"
    )
    first = part.format(kind="other_in", head="RdRecord08", body="RdRecords08", doc=int(doc))
    second = part.format(kind="other_out", head="RdRecord09", body="RdRecords09", doc=int(doc))
    return f"SET NOCOUNT ON; {first} UNION ALL {second};"


def stock_check_verify_samples() -> list[tuple[str, str]]:
    return [
        ("check_ver_pick", pick_sql()),
        ("check_ver_rd", rd_style_sql()),
        ("check_ver_book", book_sql(1)),
        ("check_ver_made", made_sql(1)),
    ]


@dataclass(frozen=True)
class _Pick:
    wh: str
    items: tuple[tuple[str, str], ...]  # （存货，批号）
    style: tuple[str, str]  # 入库、出库收发类别


def _picked(run: _Run, query: str, count: int) -> tuple[list[str], tuple[str, str]]:
    parts = run.pick(query, count)
    style = run.pick(rd_style_sql(), 2)
    if parts is None or style is None:
        raise _NotApplicable("挑不到有合适存货的仓库或末级收发类别")
    return parts, (style[0], style[1])


def _plain_pick(run: _Run) -> _Pick:
    parts, style = _picked(run, pick_sql(), 3)
    return _Pick(parts[0], ((parts[1], ""), (parts[2], "")), style)


def _batch_pick(run: _Run, made: Made) -> _Pick:
    """自建一种批次存货，用一张已审核的其他入库单做出两个批号的结存（用例末尾弃审、删除）。"""
    parts, style = _picked(run, pick_sql(), 3)
    wh = parts[0]
    inv = made_inventory(run, made, parts[1], "9198", _BATCH_FLAGS)
    lines = [{"cinvcode": inv, "iquantity": 5, "cbatch": batch} for batch in _BATCHES]
    head = {"ddate": run.env.today, "cwhcode": wh, "crdcode": style[0], "cmemo": _MEMO}
    doc = run.made(_CREATE, {"type": "other_in", "head": head, "lines": lines}, "新建其他入库单")
    run.drop("other_in", doc)
    run.ok(_VERIFY, {"type": "other_in", "id": doc, "action": "verify"}, "审核其他入库单")
    run.unverify("other_in", doc)
    return _Pick(wh, tuple((inv, batch) for batch in _BATCHES), style)


def _new(run: _Run, pick: _Pick, diffs: tuple[int, ...]) -> int:
    """先按账面建单（不给账面，由桥填），读回账面再按差异改实盘。"""
    head = {"cwhcode": pick.wh, "dcvdate": run.env.today, "cirdcode": pick.style[0], "cordcode": pick.style[1], "ccvmemo": _MEMO}
    probe = [_line(item, 1) for item in pick.items[: len(diffs)]]
    doc = run.made(_CREATE, {"type": _KIND, "head": head, "lines": probe}, "新建盘点单")
    run.drop(_KIND, doc)
    books = [_dec(cell.split("|")[1]) for cell in run.cells(book_sql(doc))]
    if len(books) != len(diffs):
        raise _Fail(f"盘点单行数应为 {len(diffs)}，实际 {len(books)}")
    run.settle(1)
    lines = [_line(item, float(book + diff)) for item, book, diff in zip(pick.items, books, diffs, strict=False)]
    doc = run.made(_CREATE, {"type": _KIND, "head": head, "lines": lines}, "按账面加差异新建盘点单")
    run.drop(_KIND, doc)
    return doc


def _line(item: tuple[str, str], actual: float) -> dict:
    line = {"cinvcode": item[0], "icvcquantity": actual}
    if item[1]:
        line["ccvbatch"] = item[1]
    return line


def _expected(pick: _Pick, diffs: tuple[int, ...]) -> list[tuple[str, str, str, str, Decimal]]:
    out = []
    for item, diff in zip(pick.items, diffs, strict=False):
        if diff:
            kind, bus = _IN if diff > 0 else _OUT
            out.append((kind, bus, item[0], item[1], Decimal(abs(diff))))
    return sorted(out)


def _check_made(run: _Run, doc: int, payload: dict, want: list[tuple[str, str, str, str, Decimal]]) -> None:
    rows = [cell.split("|") for cell in run.cells(made_sql(doc))]
    got = sorted((r[0], r[3], r[5], r[6], _dec(r[7])) for r in rows)
    if got != want:
        raise _Fail(f"生成单不符：应为 {want}，实际 {got}")
    listed = sorted((g.get("type"), str(g.get("id"))) for g in payload.get("generated") or [])
    if listed != sorted({(r[0], r[1]) for r in rows}):
        raise _Fail(f"响应 generated 与库里不符：{listed}")


def _cycle(run: _Run, pick: _Pick, diffs: tuple[int, ...]) -> None:
    doc = _new(run, pick, diffs)
    done = run.ok(_VERIFY, {"type": _KIND, "id": doc, "action": "verify"}, f"审核盘点单（差异 {diffs}）")
    run.unverify(_KIND, doc)
    _check_made(run, doc, done, _expected(pick, diffs))
    status, payload = run.send(_DELETE, {"type": _KIND, "id": doc})
    if status != 409:
        raise _Fail(f"已审核盘点单删除应 409，实际 {status} {payload.get('message')}")
    run.settle(1)
    if run.cells(made_sql(doc)):
        raise _Fail("弃审后仍有生成的其他出入库单")
    run.settle(1)


def _verify(run: _Run) -> tuple[str, str]:
    pick = _plain_pick(run)
    for diffs in ((2, -1), (1,), (-1,), (0,)):
        _cycle(run, pick, diffs)
    return "PASS", "一盈一亏、只盈、只亏、无差异：审核生成单、弃审删除生成单均符合"


def _verify_batch(run: _Run, made: Made) -> tuple[str, str]:
    _cycle(run, _batch_pick(run, made), (2, -1))
    return "PASS", "批次存货一盈一亏：生成单批号、数量符合，弃审删除生成单"


def _batch_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _verify_batch)


def _verify_dry(run: _Run) -> tuple[str, str]:
    doc = _new(run, _plain_pick(run), (2, -1))
    res = run.ok(_VERIFY, {"type": _KIND, "id": doc, "action": "verify", "dry_run": True}, "预演审核盘点单")
    types = sorted(str(d.get("type")) for d in res.get("docs") or [])
    if res.get("mode") != "rollback" or types != ["other_in", "other_out", _KIND] or run.cells(made_sql(doc)):
        raise _Fail(f"盘点单审核预演应列出两张生成单且不留下：{types}")
    status, payload = run.send(_VERIFY, {"type": _KIND, "id": doc, "action": "unverify"})
    if status != 409:
        raise _Fail(f"预演后应仍未审核，弃审应 409，实际 {status} {payload.get('message')}")
    run.settle(1)
    return "PASS", f"盘点单({doc}) 审核预演 rollback，没有生成单"


def _op(fn):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, fn)

    return run_op


STOCK_CHECK_VERIFY_OPS = {
    "stock_check_verify": _op(_verify),
    "stock_check_verify_batch": _batch_op,
    "stock_check_verify_dry": _op(_verify_dry),
}


def stock_check_verify_cases() -> list[CaseSpec]:
    tags = frozenset(("new:stock_check", "w:stock_check", "new:other_in", "new:other_out", "stock", "arc:inventory"))
    routes = (_CREATE, _VERIFY, _DELETE)
    titles = {
        "stock-check-verify": "盘点单审核生成盘盈入库、盘亏出库，弃审删除生成单：一盈一亏、只盈、只亏、无差异",
        "stock-check-verify-batch": "批次存货盘点单审核、弃审，生成单带原批号",
        "stock-check-verify-dry": "盘点单审核预演 rollback，没有生成单",
    }
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=name.replace("-", "_"), id_from="none"),), True, tags=tags, routes=routes)
        for name, title in titles.items()
    ]
