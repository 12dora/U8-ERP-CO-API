"""销售发票按行摘要 `ar-voucher-line-digests`（arap/voucher 的 line_digests）与 `ar-voucher-line-digests-redo`（arap/voucher/redo）。

ar-voucher-line-digests：建单同 ar-voucher-income（两个仓库各一张发货单合开一张两行的销售发票，两行同一存货、各 1 个），复核、
应收审核 → 预演制单（digest 整张、line_digests 两行各不相同）：两行收入各一条分录（摘要不同不合并）、各带自己的摘要，
往来、销项税分录是整张摘要 → 正式制单（同样请求）：分录与预演逐行相同；回读 GL_accvouch 每行 cdigest 同预演 →
取消制单、清干净 → 应收弃审、弃复、删除发票（同 ar-voucher-income）。
ar-voucher-line-digests-redo：建单同上但两行数量为 1 和 2（金额不同，重做才认得出哪行是哪条分录；存货、金额相同而摘要不同的行
认不出，见 ref/arap/voucher.md）、应收审核、CO 制单（不带 line_digests：两行收入一条分录，同 U8）→ 预演重做（line_digests
只给 A 行）：after 里 A 行收入分录是给的摘要，其余分录（B 行收入、往来、销项税）是凭证现在的整张摘要，预演前后指纹不变 →
正式重做（带预演的 rows_hash）：凭证号、借贷合计、往来行不变，来源列一致；回读每行 cdigest 同上 → 再重做（line_digests 只给 B 行）：
A 行沿用上次给的摘要（按金额认出），B 行是新给的，其余整张；回读核对 → 只改整张摘要再重做（不给
line_digests）：A、B 两行仍是各自的摘要（重做不收拢已有的按行摘要），往来、销项税是新的整张摘要；回读核对 → 取消制单、清理。
每次重做 reset_digest_lines 都应为空。挑不到数据记 N/A。合并开关开（905）和关（912）都适用（销售发票总在本单内合并）。

步骤 kind 为 "custom"，sql_name 是操作名（VOUCHER_DIGEST_OPS 并入 ops_run）；SQL 在 arap_voucher_digest_sql。
"""

from __future__ import annotations

from co.e2e.casespec.arap_voucher_digest_sql import line_digest_sql
from co.e2e.casespec.arap_voucher_income import _finish, _invoice, _line_key
from co.e2e.casespec.arap_voucher_income_sql import left_sql, pick_sql
from co.e2e.casespec.arap_voucher_redo import _check_written, _made, _redo_body
from co.e2e.casespec.arap_voucher_redo_sql import key_sql, state_sql, totals_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.arap_voucher_income_sql import inv_lines_sql
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot

_VERIFY = "/v1/vouchers/verify"
_VOUCHER = "/v1/arap/voucher"
_DROP = "/v1/arap/voucher/delete"
_REDO = "/v1/arap/voucher/redo"
_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_DELETE = "/v1/vouchers/delete"
_WHOLE = "CO桥回归按行摘要整张"
_DA = "CO桥回归按行摘要甲"
_DB = "CO桥回归按行摘要乙"
_RA = "CO桥回归按行重做甲"
_RB = "CO桥回归按行重做乙"
_RW = "CO桥回归按行重做整张"


def _invoice_1_2(run: _Run, parts: list[str]) -> tuple[int, list[str]]:
    """同 arap_voucher_income._invoice，但仓库 A 发 1 个、仓库 B 发 2 个：两行金额不同。返回发票 id 和两行 AutoID（按 AutoID）。"""
    wh_a, wh_b = safe_lot(parts[5]), safe_lot(parts[6])
    so = _sale_order(run, parts[:5], 3)
    dl_a, line_a = _dispatch(run, so, wh_a, 1, "")
    dl_b, line_b = _dispatch(run, so, wh_b, 2, "")
    sources = [
        {"id": dl_a, "lines": [{"source_line_id": int(line_a), "quantity": 1}]},
        {"id": dl_b, "lines": [{"source_line_id": int(line_b), "quantity": 2}]},
    ]
    inv = run.made(_GEN, {"type": "sale_invoice", "sources": sources}, "两张发货单合开销售发票（1 个、2 个）")
    run.drop("sale_invoice", inv)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, "复核发票")
    run.unverify("sale_invoice", inv)
    rows = [row.split("|") for row in run.cells(inv_lines_sql(str(inv)))]
    if len(rows) != 2:
        raise _Fail(f"发票应有两行，实际 {rows}")
    return inv, [rows[0][0], rows[1][0]]


def _entries(payload: dict, lines: list[str]) -> dict[str, int]:
    """income_lines 里两行发票各在第几条分录。"""
    got = {str(row.get("line_id")): row.get("entry") for row in payload.get("income_lines") or [] if isinstance(row, dict)}
    if set(got) != set(lines) or not all(isinstance(got[line], int) for line in lines):
        raise _Fail(f"income_lines 应是发票行 {lines} 且带分录号，实际 {got}")
    return {line: int(got[line]) for line in lines}


def _wanted(entries: dict[str, int], given: dict[str, str]) -> dict[int, str]:
    """分录号 → 应有的摘要：给了摘要的发票行所在的分录（两行摘要不同时各在一条）。其余分录是整张摘要。"""
    want: dict[int, str] = {}
    for line, digest in given.items():
        entry = entries[line]
        if want.get(entry, digest) != digest:
            raise _Fail(f"摘要不同的两行收入在同一条分录 {entry}（应分开）")
        want[entry] = digest
    return want


def _compare(rows: list[tuple[int, str]], want: dict[int, str], whole: str, what: str) -> None:
    if not rows:
        raise _Fail(f"{what}：没有分录行")
    for entry, digest in rows:
        expected = want.get(entry, whole)
        if digest != expected:
            raise _Fail(f"{what}：第 {entry} 行摘要应为「{expected}」，实际「{digest}」"[:240])
    missing = set(want) - {entry for entry, _digest in rows}
    if missing:
        raise _Fail(f"{what}：没有第 {sorted(missing)} 行分录")


def _rows_of(lines: list, key: str) -> list[tuple[int, str]]:
    return [(int(row.get(key) or 0), str(row.get("digest") or "")) for row in lines if isinstance(row, dict)]


def _read(run: _Run, pz: str) -> list[tuple[int, str]]:
    rows = []
    for cell in run.cells(line_digest_sql(pz)):
        inid, _sep, digest = cell.partition("|")
        rows.append((int(inid or 0), digest))
    return rows


def _voucher_body(inv: int, lines: list[str], dry: bool) -> dict:
    body: dict = {"flag": "AR", "type": "sale_invoice", "id": inv, "digest": _WHOLE, "line_digests": {lines[0]: _DA, lines[1]: _DB}}
    if dry:
        body["dry_run"] = True
    return body


def _voucher(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个仓库里可用量都 >= 2 的可销售简单存货"
    inv, lines = _invoice(run, parts)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_verify"}, "应收审核")
    run.undo.append((_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"}, "应收弃审"))
    given = {lines[0]: _DA, lines[1]: _DB}
    dry = run.ok(_VOUCHER, _voucher_body(inv, lines, True), "预演制单（按行摘要）")
    plan = (dry.get("detail") or {}).get("voucher")
    if dry.get("dry_run") is not True or not isinstance(plan, dict):
        raise _Fail("预演响应应带 detail.voucher")
    want = _wanted(_entries(plan, lines), given)
    _compare(_rows_of(plan.get("lines") or [], "entry"), want, _WHOLE, "预演")
    payload = run.ok(_VOUCHER, _voucher_body(inv, lines, False), "制单（按行摘要）")
    pz = str(payload.get("pz_id") or "")
    if not pz.startswith("AR"):
        raise _Fail("制单响应没有外部业务号")
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz}, "取消制单"))
    written = [_line_key(row) for row in payload.get("lines") or []]
    if written != [_line_key(row) for row in plan.get("lines") or []]:
        raise _Fail("凭证分录（含摘要）与预演不同")
    _compare(_read(run, pz), _wanted(_entries(payload, lines), given), _WHOLE, "制单后回读")
    run.settle(1)
    if run.cell(left_sql(pz)) != "0":
        raise _Fail(f"取消制单后仍有行引用外部业务号 {pz}")
    note = f"发票 {inv} 制单 {pz}：两行收入各一条、各是自己的摘要，往来、销项税整张摘要；预演与正式、回读一致，取消后清干净"
    return _finish(run, inv, note)


def _one_receivable(made: dict) -> bool:
    return len([row for row in made.get("lines") or [] if isinstance(row, dict) and row.get("customer")]) == 1


def _redo_step(run: _Run, pz: str, given: dict[str, str] | None, expect: str, what: str) -> dict:
    extra: dict = {"line_digests": given} if given else {"digest": _RW}
    payload = run.ok(_REDO, _redo_body(pz, expect={"rows_hash": expect}, **extra), what)
    if not str(payload.get("after_hash") or ""):
        raise _Fail(f"{what}：响应没有 after_hash")
    if payload.get("reset_digest_lines") != []:
        raise _Fail(f"{what}：reset_digest_lines 应为空（每行现在的摘要都认得出），实际 {payload.get('reset_digest_lines')}")
    return payload


def _redo(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个仓库里可用量都 >= 2 的可销售简单存货"
    inv, lines = _invoice_1_2(run, parts)
    pz, made = _made(run, inv)
    shape = "往来 1 条、两行收入 1 条" if _one_receivable(made) else ""
    if not shape:
        raise _Fail("制单：一张发票的往来分录应合成 1 条")
    whole = str(((made.get("lines") or [{}])[0]).get("digest") or "")
    held = (run.cell(key_sql(pz)), run.cell(totals_sql(pz)))
    before = run.cell(state_sql(pz))
    dry = run.ok(_REDO, _redo_body(pz, line_digests={lines[0]: _RA}, dry_run=True), "预演重做（按行摘要，A 行）")
    if run.cell(state_sql(pz)) != before:
        raise _Fail("预演重做前后凭证 / 往来明细的指纹不同（预演不应写入）")
    first = {lines[0]: _RA}
    _compare(_rows_of(dry.get("after") or [], "inid"), _wanted(_entries(dry, lines), first), whole, "预演重做")
    payload = _redo_step(run, pz, first, str(dry.get("rows_hash") or ""), "重做（按行摘要，A 行）")
    _check_written(run, pz, held, "按行摘要重做")
    _compare(_read(run, pz), _wanted(_entries(payload, lines), first), whole, "重做后回读")
    both = {lines[0]: _RA, lines[1]: _RB}
    again = _redo_step(run, pz, {lines[1]: _RB}, str(payload.get("after_hash")), "再重做（按行摘要，B 行）")
    _check_written(run, pz, held, "再按行摘要重做")
    _compare(_read(run, pz), _wanted(_entries(again, lines), both), whole, "再重做后回读（A 行应沿用）")
    third = _redo_step(run, pz, None, str(again.get("after_hash")), "只改整张摘要重做（不给 line_digests）")
    _check_written(run, pz, held, "只改整张摘要重做")
    _compare(_read(run, pz), _wanted(_entries(third, lines), both), _RW, "只改整张摘要重做后回读（按行摘要应保留）")
    run.settle(1)
    if run.cell(left_sql(pz)) != "0":
        raise _Fail(f"重做后取消制单仍有行引用外部业务号 {pz}")
    note = (
        f"发票 {inv} 制单 {pz}（{shape}）：预演重做不留痕；只给 A 行摘要重做后 A 行收入单列、其余整张；"
        "再只给 B 行时 A 行沿用；只改整张摘要时两行按行摘要保留；来源列一致，取消制单清干净"
    )
    return _finish(run, inv, note)


def voucher_digest(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _voucher)


def voucher_digest_redo(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _redo)


VOUCHER_DIGEST_OPS = {"ar_voucher_line_digests": voucher_digest, "ar_voucher_line_digests_redo": voucher_digest_redo}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice", "gl", "new:gl:转"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _VOUCHER, _DROP, _DELETE)


def voucher_digest_cases() -> list[CaseSpec]:
    title = "销售发票按行摘要：两行收入各一条、各带自己的摘要，往来、销项税整张摘要；预演与正式、回读一致；取消制单并清理"
    redo = (
        "应收凭证重做按行摘要：只给一行时该行收入单列、其余整张；再给另一行时前一行沿用；只改整张摘要时按行摘要保留；"
        "回读一致；取消制单并清理"
    )
    return [
        CaseSpec("ar-voucher-line-digests", title, (), (Step("custom", sql_name="ar_voucher_line_digests", id_from="none"),), True,
                 tags=_TAGS, routes=_ROUTES),
        CaseSpec("ar-voucher-line-digests-redo", redo, (), (Step("custom", sql_name="ar_voucher_line_digests_redo", id_from="none"),),
                 True, tags=_TAGS, routes=(*_ROUTES, _REDO)),
    ]
