"""销售发票制单改写收入科目 `ar-voucher-income`（arap/voucher 的 income_accounts、with_arap_verify）。

用例自己建单据：挑一个在两个仓库里可用量都 >= 2 的可销售简单存货（仓库 A 不管货位） → 1 行销售订单 2 个并审核 → 从两个仓库各生成
一张发货单（各 1 个）并审核 → 一张销售发票参照两张发货单（两行，仓库不同）→ 复核 →
预览（未应收审核，dry_run + with_arap_verify）：arap_verify_simulated 是这张发票、income_lines 两行带默认科目，发票仍未审核、
没有往来明细；两行同一存货，凭证是本单内合并的样子（同 U8，不看 bYPzKMHB）：往来分录 1 条、两行收入同一条分录 → 挑一个改写用的收入科目 X（先找与默认科目同一个一级科目的，没有再找 60 开头的；末级，辅助核算只允许存货核算类项目，不同于两行的默认科目）→
预览改写 A 行到 X：A 行 overridden、科目 X、默认科目不变，A、B 两行的收入分录不同 →
预览两行都改到 X：两行同一条分录、贷方 = 两行之和，X 有计量单位时预演 qty = 两行数量之和 →
应收审核 → 正式制单（同样改写 A 行）：凭证分录与「改写 A 行」的预览逐行相同（科目、借贷、摘要、辅助项），income_lines 相同，
回读凭证行数量：有计量单位的收入科目行贷方数量 = 该行发票数量，其余行没有数量 →
取消制单，凭证和往来明细里不再有该外部业务号 → 应收弃审、弃复、删除发票（删除 409 时连同发货单、订单留给快照还原，同 tax_fix）
→ 弃审删除两张发货单和订单（清理失败记 FAIL）。每次预览另核对外部业务号计数（Ap_CancelNo）不变。
挑不到数据、挑不到改写科目记 N/A。

步骤 kind 为 "custom"，sql_name 是操作名（VOUCHER_INCOME_OPS 并入 ops_run）；SQL 在 arap_voucher_income_sql。
"""

from __future__ import annotations

from decimal import Decimal, InvalidOperation

from co.e2e.casespec.arap_voucher_income_sql import (
    account_sql,
    audited_sql,
    inv_lines_sql,
    left_sql,
    measure_sql,
    pick_sql,
    pz_no_sql,
    voucher_qty_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_VOUCHER = "/v1/arap/voucher"
_DROP = "/v1/arap/voucher/delete"
_AUX = ("digest", "customer", "supplier", "dept", "person", "item_class", "item", "settle")
_CENT = Decimal("0.01")
_MICRO = Decimal("0.000001")
# 每行发票的数量：两张发货单各发 1 个（_invoice）。
_LINE_QTY = Decimal(1)


def _invoice(run: _Run, parts: list[str]) -> tuple[int, list[str]]:
    """两个仓库各一张发货单合开一张发票并复核；返回发票 id 和两行的 AutoID（按 AutoID）。"""
    wh_a, wh_b = safe_lot(parts[5]), safe_lot(parts[6])
    so = _sale_order(run, parts[:5], 2)
    dl_a, line_a = _dispatch(run, so, wh_a, 1, "")
    dl_b, line_b = _dispatch(run, so, wh_b, 1, "")
    sources = [
        {"id": dl_a, "lines": [{"source_line_id": int(line_a), "quantity": 1}]},
        {"id": dl_b, "lines": [{"source_line_id": int(line_b), "quantity": 1}]},
    ]
    inv = run.made(_GEN, {"type": "sale_invoice", "sources": sources}, "两张发货单合开销售发票")
    run.drop("sale_invoice", inv)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, "复核发票")
    run.unverify("sale_invoice", inv)
    rows = [row.split("|") for row in run.cells(inv_lines_sql(str(inv)))]
    if len(rows) != 2 or rows[0][1] == rows[1][1]:
        raise _Fail(f"发票应有两行、仓库不同，实际 {rows}")
    return inv, [rows[0][0], rows[1][0]]


def _preview(run: _Run, inv: int, income: dict[str, str] | None, what: str) -> dict:
    body: dict = {"flag": "AR", "type": "sale_invoice", "id": inv, "dry_run": True, "with_arap_verify": True}
    if income:
        body["income_accounts"] = income
    pz_before = run.cell(pz_no_sql())
    payload = run.ok(_VOUCHER, body, what)
    voucher = (payload.get("detail") or {}).get("voucher")
    if payload.get("dry_run") is not True or not isinstance(voucher, dict):
        raise _Fail(f"{what}：响应应是预演并带 detail.voucher")
    if voucher.get("arap_verify_simulated") != [inv]:
        raise _Fail(f"{what}：arap_verify_simulated 应为 [{inv}]，实际 {voucher.get('arap_verify_simulated')}")
    if run.cell(audited_sql(str(inv))) != "0":
        raise _Fail(f"{what}之后发票 {inv} 有了应收审核或往来明细（预演应全部回滚）")
    pz_after = run.cell(pz_no_sql())
    if pz_after != pz_before:
        raise _Fail(f"{what}之后外部业务号计数从 {pz_before} 变成 {pz_after}，预演不应消耗外部业务号")
    return voucher


def _by_line(voucher: dict, lines: list[str]) -> dict[str, dict]:
    got = {str(row.get("line_id")): row for row in voucher.get("income_lines") or [] if isinstance(row, dict)}
    if set(got) != set(lines):
        raise _Fail(f"income_lines 应是发票行 {lines}，实际 {sorted(got)}")
    return got


def merged_shape(voucher: dict, lines: list[str], what: str) -> str:
    """两行同一存货的发票：U8 制销售发票凭证总在本单内合并（不看 bYPzKMHB）——往来分录 1 条，两行收入同一科目时同一条分录。"""
    receivable = [row for row in voucher.get("lines") or [] if isinstance(row, dict) and row.get("customer")]
    if len(receivable) != 1:
        raise _Fail(f"{what}：一张发票的往来分录应合成 1 条，实际 {len(receivable)} 条")
    got = _by_line(voucher, lines)
    a, b = got[lines[0]], got[lines[1]]
    if a.get("account") == b.get("account") and a.get("entry") != b.get("entry"):
        raise _Fail(f"{what}：同一存货、同一科目的两行收入应合成一条分录，实际分录 {a.get('entry')}、{b.get('entry')}")
    if a.get("account") != b.get("account"):
        return "往来 1 条（两行收入科目不同，各一条）"
    return "往来 1 条、两行收入 1 条"


def _money(value: object) -> Decimal:
    return Decimal(str(value if value is not None else 0)).quantize(_CENT)


def _line_key(row: dict) -> tuple:
    aux = tuple(str(row.get(name) or "") for name in _AUX)
    return (str(row.get("account") or ""), _money(row.get("debit")), _money(row.get("credit")), *aux)


def _credit_at(voucher: dict, entry: object) -> Decimal:
    for row in voucher.get("lines") or []:
        if row.get("entry") == entry:
            return _money(row.get("credit"))
    raise _Fail(f"预演分录里没有第 {entry} 行")


def _qty(value: object) -> Decimal:
    try:
        return Decimal(str(value if value is not None else 0)).quantize(_MICRO)
    except InvalidOperation as exc:
        raise _Fail(f"数量不是数字：{value!r}") from exc


def _qty_at(voucher: dict, entry: object) -> Decimal | None:
    for row in voucher.get("lines") or []:
        if row.get("entry") == entry:
            return None if row.get("qty") is None else _qty(row.get("qty"))
    return None


def _merged_qty(run: _Run, voucher: dict, entry: object, target: str) -> str:
    """合并后的收入分录：科目有计量单位时预演 qty = 两行数量之和，否则不带 qty。"""
    measured = run.cell(measure_sql(run.env.today[:4], target)) == "1"
    want = _LINE_QTY * 2 if measured else None
    got = _qty_at(voucher, entry)
    if got != (None if want is None else _qty(want)):
        raise _Fail(f"合并后的收入分录预演数量应为 {want}，实际 {got}")
    return f"，预演数量 {want}" if measured else f"，科目 {target} 没有计量单位、预演不带数量"


def _written_qty(run: _Run, pz: str, payload: dict) -> tuple[str | None, str]:
    """制单后回读：有计量单位的科目行贷方数量 = 该分录汇总的发票行数量（每行 _LINE_QTY），其余行没有数量。
    返回（问题或 None、说明）；取消制单之后再报问题。"""
    per_entry: dict[object, int] = {}
    for row in payload.get("income_lines") or []:
        if isinstance(row, dict):
            per_entry[row.get("entry")] = per_entry.get(row.get("entry"), 0) + 1
    cells = run.cells(voucher_qty_sql(pz))
    if not cells:
        return f"回读不到外部业务号 {pz} 的凭证行", ""
    measured = 0
    for cell in cells:
        inid, measure, nd, nc = (cell.strip().split("|") + ["", "", "", ""])[:4]
        want = _LINE_QTY * per_entry.get(int(inid or 0), 0) if measure == "1" else Decimal(0)
        if _qty(nd or 0) != 0 or _qty(nc or 0) != _qty(want):
            return f"第 {inid} 行分录数量回读为借 {nd}、贷 {nc}，应为贷 {want}", ""
        measured += 1 if want > 0 else 0
    return None, ("收入行数量回读等于发票数量" if measured else "收入科目没有计量单位，只核对了没有多出的数量")


def _override(run: _Run, inv: int, lines: list[str], target: str) -> dict:
    voucher = _preview(run, inv, {lines[0]: target}, "预览改写 A 行")
    got = _by_line(voucher, lines)
    a, b = got[lines[0]], got[lines[1]]
    if a.get("account") != target or a.get("overridden") is not True or b.get("overridden") is not False:
        raise _Fail(f"改写后 A 行应为 {target}、overridden，B 行不改，实际 {a}、{b}")
    if a.get("entry") == b.get("entry"):
        raise _Fail("改写到不同科目后 A、B 两行不应在同一条分录")
    return voucher


def _joined(run: _Run, inv: int, lines: list[str], target: str) -> str:
    voucher = _preview(run, inv, {lines[0]: target, lines[1]: target}, "预览两行都改写")
    got = _by_line(voucher, lines)
    a, b = got[lines[0]], got[lines[1]]
    if a.get("entry") != b.get("entry"):
        raise _Fail("两行改到同一科目时应在同一条分录（销售发票本单内总合并）")
    total = _money(a.get("amount")) + _money(b.get("amount"))
    if _credit_at(voucher, a.get("entry")) != total:
        raise _Fail(f"合并后的收入分录贷方应为两行之和 {total}")
    return "两行改到同一科目合成一条分录" + _merged_qty(run, voucher, a.get("entry"), target)


def _write(run: _Run, inv: int, lines: list[str], target: str, plan: dict) -> tuple[str, str]:
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_verify"}, "应收审核")
    run.undo.append((_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"}, "应收弃审"))
    body = {"flag": "AR", "type": "sale_invoice", "id": inv, "income_accounts": {lines[0]: target}}
    payload = run.ok(_VOUCHER, body, "制单（改写 A 行）")
    pz = str(payload.get("pz_id") or "")
    if not pz.startswith("AR"):
        raise _Fail("制单响应没有外部业务号")
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz}, "取消制单"))
    written = [_line_key(row) for row in payload.get("lines") or []]
    planned = [_line_key(row) for row in plan.get("lines") or []]
    same_income = _by_line(payload, lines) == _by_line(plan, lines)
    qty_problem, qty_note = _written_qty(run, pz, payload)
    run.settle(1)
    if written != planned:
        raise _Fail(f"凭证分录与预览不同：预览 {planned}，实际 {written}"[:240])
    if not same_income:
        raise _Fail("响应的 income_lines 与预览不同")
    if qty_problem:
        raise _Fail(qty_problem)
    if run.cell(left_sql(pz)) != "0":
        raise _Fail(f"取消制单后仍有行引用外部业务号 {pz}")
    return pz, qty_note


def _body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个仓库里可用量都 >= 2 的可销售简单存货"
    inv, lines = _invoice(run, parts)
    preview = _preview(run, inv, None, "预览（未应收审核）")
    shape = merged_shape(preview, lines, "默认预览")
    base = _by_line(preview, lines)
    defaults = tuple(str(base[line].get("default_account") or "") for line in lines)
    if not all(defaults) or any(base[line].get("overridden") is not False for line in lines):
        raise _Fail(f"默认预览的 income_lines 应带默认科目、未改写，实际 {base}")
    year = run.env.today[:4]
    target = run.cell(account_sql(year, defaults[0][:4], defaults)) or run.cell(account_sql(year, "60", defaults))
    if not target:
        return "N/A", f"科目表里找不到与 {defaults[0]} 同一级、末级、单据补得出辅助项的其他收入科目"
    plan = _override(run, inv, lines, target)
    merged = _joined(run, inv, lines, target)
    pz, qty_note = _write(run, inv, lines, target, plan)
    note = (
        f"发票 {inv}（两行仓库不同）：未审核预览不留痕、{shape}；A 行 {defaults[0]} → {target}，B 行不改；{merged}；"
        f"审核后制单 {pz} 与预览逐行相同，{qty_note}，取消后清干净"
    )
    return _finish(run, inv, note)


def _finish(run: _Run, inv: int, note: str) -> tuple[str, str]:
    """应收弃审、弃复，再删除发票；删除 409（U8 复核又弃复的发票常见）时连同发货单、订单留给快照还原（同 tax_fix）。"""
    run.settle(2)
    route, extra, what = run.undo.pop()
    status, payload = run.send(route, extra)
    if status == 200:
        return "PASS", note + "；发票、发货单、订单已清理"
    if status == 409:
        run.undo.clear()
        return "PASS", note + f"；发票 {inv} 弃复后删除 409 {payload.get('message')}，连同发货单、订单留给快照还原"[:240]
    raise _Fail(f"{what} {inv}：{status} {payload.get('code')} {payload.get('message')}"[:240])


def voucher_income(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


VOUCHER_INCOME_OPS = {"ar_voucher_income": voucher_income}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice", "gl", "new:gl:转"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _VOUCHER, _DROP, _DELETE)


def voucher_income_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="ar_voucher_income", id_from="none")
    title = (
        "销售发票制单改写收入科目：未审核发票预览（with_arap_verify）不留痕，两行仓库不同、改写一行的收入科目、"
        "两行改到同一科目合并；审核后制单与预览逐行相同；取消制单并清理"
    )
    return [CaseSpec("ar-voucher-income", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
