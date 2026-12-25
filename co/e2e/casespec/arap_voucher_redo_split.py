"""应收凭证重做、往来分录分在两个科目上 `ar-voucher-redo-split`。

用例自己建单据：抽样一张往来明细分在两个科目上的现有销售发票，取它的客户、销售类型、部门、业务员和两个科目上各一个有现存量的存货
（账套里没有记 N/A）→ 三张销售订单（存货 A / B / A，单价各不相同）各开一张发货单，合开一张三行的销售发票，复核、应收审核 →
带 line_digests 制单（两行 A 同一摘要：两条往来分录分属两个科目，A 的含第一、三行，B 的含第二行，各显示自己行的摘要；
税金分录是整张摘要）。
(1) 不改任何内容预演重做：前后没有差异，bills 里的 digest 是现在的整张摘要；
(2) 只改整张摘要正式重做：凭证号、制单日期、科目、金额、按行摘要不变，整张摘要所在的分录（税金）改成新摘要；
(3) 来源列、往来明细的 ino_id / cCode / isignseq、来源单据号与分录一致；逐行核对往来明细指向的分录：科目相同，第一、三行同一条、
第二行另一条，每条分录的金额等于指向它的明细合计；
(4) repair 什么也不做，再预演没有差异、digest 是新摘要。
之后取消制单、弃审、删除清理。

步骤 kind 为 "custom"，sql_name 是操作名（VOUCHER_REDO_SPLIT_OPS 并入 ops_run）；SQL 在 arap_voucher_redo_sql。
"""

from __future__ import annotations

from co.e2e.account_values import tax_rate
from co.e2e.casespec.arap_voucher_income import _finish
from co.e2e.casespec.arap_voucher_income_sql import left_sql
from co.e2e.casespec.arap_voucher_redo import (
    _DIGEST,
    _REDO,
    _ROUTES,
    _SAME,
    _TAGS,
    _check_written,
    _made,
    _redo_body,
    _repair_noop,
)
from co.e2e.casespec.arap_voucher_redo_sql import (
    detail_entries_sql,
    key_sql,
    line_items_sql,
    receivables_sql,
    split_pick_sql,
    split_state_sql,
    totals_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_LINE_DIGESTS = ("CO桥回归分录甲", "CO桥回归分录乙")
# 三行的存货（0 是 A、1 是 B）和单价：单价各不相同，重做时按金额认得出各行现在的摘要。
_LINES = ((0, 100), (1, 200), (0, 30))
_KEPT = ("inid", "bill_code", *_SAME)


def _split_invoice(run: _Run, parts: list[str]) -> int:
    """parts：客户、销售类型、部门、业务员、存货 A、仓库 A、存货 B、仓库 B。返回复核过的发票 id。"""
    sources = []
    for item, price in _LINES:
        stock, warehouse = parts[4 + 2 * item : 6 + 2 * item]
        so = _sale_order(run, [*parts[:4], stock], 1, price=price)
        dl, line = _dispatch(run, so, safe_lot(warehouse), 1, "")
        sources.append({"id": dl, "lines": [{"source_line_id": int(line), "quantity": 1}]})
    inv = run.made(_GEN, {"type": "sale_invoice", "sources": sources}, "三张发货单合开销售发票")
    run.drop("sale_invoice", inv)
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, "复核发票")
    run.unverify("sale_invoice", inv)
    return inv


def _whole_of_made(made: dict) -> str:
    """制单的分录：两条往来分录（借方）分属两个科目、各显示自己发票行的摘要；其余没有按行摘要的分录是同一个整张摘要，返回它。"""
    lines = made.get("lines") or []
    owed = [row for row in lines if float(row.get("debit") or 0) != 0]
    accounts = {row.get("account") for row in owed}
    if len(owed) != 2 or len(accounts) != 2 or {row.get("digest") for row in owed} != set(_LINE_DIGESTS):
        raise _Fail(f"往来分录应是两个科目各一条、显示各自发票行的摘要，实际 {owed}"[:240])
    rest = {str(row.get("digest") or "") for row in lines} - set(_LINE_DIGESTS)
    if len(rest) != 1:
        raise _Fail(f"税金分录应是同一个整张摘要，实际 {sorted(rest)}"[:240])
    return rest.pop()


def _bill_digest(payload: dict, want: str, what: str) -> None:
    bills = payload.get("bills") or []
    got = bills[0].get("digest") if bills else None
    if got != want:
        raise _Fail(f"{what}：bills[0].digest 应是现在的整张摘要 {want}，实际 {got}"[:240])


def _pairs(payload: dict, what: str) -> list[tuple[dict, dict]]:
    before, after = payload.get("before") or [], payload.get("after") or []
    if not before or len(before) != len(after):
        raise _Fail(f"{what}：前后分录行数应相同，实际 {len(before)} / {len(after)}")
    pairs = list(zip(before, after, strict=True))
    for old, new in pairs:
        if any(old.get(name) != new.get(name) for name in _KEPT):
            raise _Fail(f"{what}：第 {old.get('inid')} 行分录的科目、金额、辅助项不应变化：{old} → {new}"[:240])
    return pairs


def _unchanged(run: _Run, ask: dict, whole: str, what: str) -> dict:
    """不改任何内容的预演（ask：_redo_body）：分录和摘要都没有差异。"""
    payload = run.ok(_REDO, {**ask, "dry_run": True}, what)
    for old, new in _pairs(payload, what):
        if old.get("digest") != new.get("digest"):
            raise _Fail(f"{what}：第 {old.get('inid')} 行摘要应不变，实际 {old.get('digest')} → {new.get('digest')}"[:240])
    _bill_digest(payload, whole, what)
    return payload


def _new_whole(run: _Run, ask: dict, made: dict, whole: str, rows_hash: str) -> None:
    """只改整张摘要正式重做：按行摘要留着，原整张摘要的分录改成新摘要；凭证号、制单日期不变。"""
    body = {**ask, "digest": _DIGEST, "expect": {"rows_hash": rows_hash}}
    payload = run.ok(_REDO, body, "重做（只改整张摘要）")
    _bill_digest(payload, whole, "重做响应（改之前）")
    voucher, first = payload.get("voucher") or {}, made.get("voucher") or {}
    if (voucher.get("no"), voucher.get("date")) != (first.get("no"), first.get("date")):
        raise _Fail(f"重做后凭证号或制单日期变了：{first} → {voucher}"[:240])
    pairs = _pairs(payload, "只改整张摘要")
    for old, new in pairs:
        want = _DIGEST if old.get("digest") == whole else old.get("digest")
        if new.get("digest") != want:
            raise _Fail(f"第 {old.get('inid')} 行摘要应为 {want}，实际 {new.get('digest')}"[:240])
    if not any(old.get("digest") == whole for old, _new in pairs):
        raise _Fail("凭证里没有整张摘要的分录")


def _check_details(run: _Run, pz: str, made: dict, lines: list[str]) -> None:
    """重做后逐行核对往来明细指向的分录。制单时每行摘要（甲 / 乙）所在的往来分录就是该行应指向的分录，凭证行号重做前后不变。"""
    owed = {row.get("digest"): row for row in made.get("lines") or [] if float(row.get("debit") or 0) != 0}
    rows = [cell.split("|") for cell in run.cells(detail_entries_sql(pz))]
    if sorted(row[0] for row in rows) != sorted(lines):
        raise _Fail(f"往来明细应是发票行 {lines} 各一行，实际 {rows}"[:240])
    sums = dict.fromkeys(_LINE_DIGESTS, _dec("0"))
    for line, entry, account, target, amount, _total in rows:
        digest = _LINE_DIGESTS[_LINES[lines.index(line)][0]]
        want = owed[digest]
        if (entry, account, target) != (str(want.get("entry")), want.get("account"), want.get("account")):
            raise _Fail(f"发票行 {line} 的往来明细应指向第 {want.get('entry')} 行分录 {want.get('account')}，实际 {entry} {account} {target}")
        sums[digest] += _dec(amount)
    for line, entry, _account, _target, _amount, total in rows:
        digest = _LINE_DIGESTS[_LINES[lines.index(line)][0]]
        if _dec(total) != sums[digest]:
            raise _Fail(f"第 {entry} 行往来分录金额 {total}，指向它的往来明细合计 {sums[digest]}")


def _redo_split(run: _Run, pz: str, made: dict, lines: list[str]) -> str:
    whole = _whole_of_made(made)
    ask = _redo_body(pz)
    held = (run.cell(key_sql(pz)), run.cell(totals_sql(pz)))
    dry = _unchanged(run, ask, whole, "预演重做（不改）")
    _new_whole(run, ask, made, whole, str(dry.get("rows_hash") or ""))
    _check_written(run, pz, held, "往来分两个科目的重做")
    state = run.cell(split_state_sql(pz))
    if state != "0|2|2":
        raise _Fail(f"往来明细与分录应为 0 行不符、2 条分录、2 个科目，实际 {state}")
    _check_details(run, pz, made, lines)
    note = _repair_noop(run, pz)
    _unchanged(run, ask, _DIGEST, "改摘要后预演")
    return f"{held[0]}：不改预演无差异；只改整张摘要原号重做、按行摘要和科目金额不变；往来明细指向一致；{note}"


def _body(run: _Run) -> tuple[str, str]:
    if tax_rate(run.env.bag) == 0:
        return "N/A", "账套缺省税率为 0，凭证没有税金分录"
    parts = run.pick(split_pick_sql(), 8)
    if parts is None:
        return "N/A", "账套挑不到往来明细分在两个科目上、两个科目的存货都有现存量的销售发票"
    inv = _split_invoice(run, parts)
    rows = [row.split("|") for row in run.cells(line_items_sql(str(inv)))]
    if [row[1] for row in rows] != [parts[4 + 2 * item] for item, _price in _LINES]:
        raise _Fail(f"发票应有三行、存货依次为 A / B / A，实际 {rows}")
    lines = [row[0] for row in rows]
    pz, made = _made(run, inv, line_digests={line: _LINE_DIGESTS[item] for line, (item, _price) in zip(lines, _LINES, strict=True)})
    split = run.cell(receivables_sql(str(inv))) == "2"
    note = f"发票 {inv} 制单 {pz}，" + (_redo_split(run, pz, made, lines) if split else "抽样的存货应收审核后往来科目没有分开")
    run.settle(1)
    if run.cell(left_sql(pz)) != "0":
        raise _Fail(f"取消制单后仍有行引用外部业务号 {pz}")
    status, done = _finish(run, inv, note)
    return (status if split else "N/A"), done


def voucher_redo_split(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


VOUCHER_REDO_SPLIT_OPS = {"ar_voucher_redo_split": voucher_redo_split}


def voucher_redo_split_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="ar_voucher_redo_split", id_from="none")
    title = (
        "应收凭证重做、三行发票的往来分录交错分在两个科目上：带按行摘要制单；不改预演无差异；只改整张摘要原号重做，"
        "科目金额和按行摘要不变、税金分录改摘要；往来明细指向一致、repair 不动；之后取消制单并清理"
    )
    return [CaseSpec("ar-voucher-redo-split", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
