"""销售发票行税额拆分修正（vouchers/tax_fix）：改末行的无税金额与税额，价税合计、数量、单价不变。

voucher-tax-fix：挑一个不管货位的仓库里可用量 >= 4 的可销售简单存货，自建 1 行销售订单 2 个并审核 → 参照生成两张发货单
  各 1 个并审核 → 一张蓝字发票参照两张发货单（sources，2 行）→ 复核 →
  拒绝：无税金额超过价税合计 400 bad_request（只核对状态码与 code），库里不变 →
  预演：末行无税金额移 0.01（税额够时加，否则减）dry_run → 200、dry_run=true、mode=validate、detail.lines 的 after 是目标值，
  库里不变 →
  正式 → 200、changed=true；末行 iMoney 为目标值、iTax = iSum − iMoney、本币同原币（人民币），数量、价税合计、本币价税合计、
  四个单价不变，另一行整行不变 →
  同一请求重发 → 200、changed=false，库里不变 →
  expect 用旧值把金额改回 → 409 expect_mismatch，库里不变 →
  应收审核（vouchers/verify arap_verify）→ 改回 → 409 state_mismatch，库里不变 → 应收弃审 →
  按正确的 expect 改回 → 200，发票各行与开始时完全相同 →
  弃复、删除发票，再弃审删除两张发货单和订单。
蓝字发票复核又弃复后 U8 不回退发货行的已复核开票数量，删除可能 409（同 invoice-generate、sale-red-from-blue）：这时发票、
  发货单、订单留给快照还原，结果仍记 PASS 并在说明里写明。挑不到数据记 N/A。
步骤 kind 为 "custom"，sql_name 是操作名（TAX_FIX_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import Decimal, InvalidOperation

from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot
from co.e2e.casespec.tax_fix_sql import LINE_COLS, tf_lines_sql, tf_state_sql

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_FIX = "/v1/vouchers/tax_fix"
_ORDER = 2
_CENT = Decimal("0.01")
# 正式写入后末行变的列；其余列（数量、价税合计、单价）必须不变。
_MOVED = ("imoney", "itax", "inatmoney", "inattax")
Rows = list[dict[str, str]]


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _dec(text: object) -> Decimal:
    try:
        return Decimal(str(text)).quantize(_CENT)
    except (InvalidOperation, ValueError) as exc:
        raise _Fail(f"不是金额：{text}") from exc


def _rows(run: _Run, inv: int) -> Rows:
    rows = []
    for cell in run.cells(tf_lines_sql(str(inv))):
        parts = cell.split("|")
        if len(parts) != len(LINE_COLS):
            raise _Fail(f"发票行读不出：{cell}")
        rows.append(dict(zip(LINE_COLS, parts)))
    if not rows:
        raise _Fail(f"发票 {inv} 没有明细行")
    return rows


def _same(run: _Run, inv: int, want: Rows, what: str) -> None:
    got = _rows(run, inv)
    if got != want:
        raise _Fail(f"{what}后发票行应不变：{want[-1]} → {got[-1]}")


def _invoice(run: _Run, docs: tuple[int, int], lines: tuple[str, str]) -> int:
    sources = [{"id": doc, "lines": [{"source_line_id": int(line), "quantity": 1}]} for doc, line in zip(docs, lines)]
    inv = run.made(_GEN, {"type": "sale_invoice", "sources": sources}, "一张蓝字发票参照两张发货单")
    run.drop("sale_invoice", inv)
    return inv


def _target(last: dict[str, str]) -> tuple[Decimal, Decimal]:
    """末行的（当前无税金额，目标无税金额）：税额够 0.01 时加 0.01，否则减 0.01。"""
    money, tax = _dec(last["imoney"]), _dec(last["itax"])
    if tax >= _CENT:
        return money, money + _CENT
    if money >= _CENT:
        return money, money - _CENT
    raise _Fail(f"末行无税金额 {money}、税额 {tax} 都不到 0.01，无法移动")


def _body(inv: int, line: int, money: Decimal, expect: Decimal, **extra: object) -> dict:
    row = {"id": line, "imoney": float(money), "expect": {"imoney": float(expect)}}
    return {"type": "sale_invoice", "id": inv, "lines": [row], **extra}


def _refuse(run: _Run, body: dict, want: tuple[int, str], what: str) -> None:
    status, payload = run.send(_FIX, body)
    if (status, payload.get("code")) != want:
        raise _Fail(f"{what}应 {want[0]} {want[1]}，实际 {_brief(status, payload)}")


def _after_of(payload: dict, key: str = "lines") -> Decimal:
    lines = payload.get(key) if key == "lines" else (payload.get("detail") or {}).get("lines")
    if not isinstance(lines, list) or len(lines) != 1 or not isinstance(lines[0], dict):
        raise _Fail(f"响应的逐行结果不对：{str(lines)[:120]}")
    return _dec((lines[0].get("after") or {}).get("imoney"))


def _written(before: Rows, after: Rows, new: Decimal) -> str:
    """正式写入后：末行四列为目标值，其余列和其它行不变；返回问题说明，没有问题为空串。"""
    if len(after) != len(before) or after[:-1] != before[:-1]:
        return "其它行变了"
    old, got = before[-1], after[-1]
    kept = [col for col in LINE_COLS if col not in _MOVED and got[col] != old[col]]
    if kept:
        return f"末行 {'、'.join(kept)} 变了"
    want = {
        "imoney": new, "itax": _dec(old["isum"]) - new,
        "inatmoney": new, "inattax": _dec(old["inatsum"]) - new,
    }
    bad = [f"{col} 应为 {value}，实际 {got[col]}" for col, value in want.items() if _dec(got[col]) != value]
    return "；".join(bad)


def _write(run: _Run, inv: int, start: Rows, moved: tuple[Decimal, Decimal]) -> Rows:
    """预演、正式、重发。返回正式写入后的发票行。"""
    old, new = moved
    line = int(start[-1]["id"])
    body = _body(inv, line, new, old)
    dry = run.ok(_FIX, {**body, "dry_run": True}, "预演税额拆分修正")
    if dry.get("dry_run") is not True or dry.get("mode") != "validate" or _after_of(dry, "detail") != new:
        raise _Fail(f"预演响应应为 dry_run=true、mode=validate、detail 的 after.imoney={new}：{str(dry)[:160]}")
    _same(run, inv, start, "预演")
    done = run.ok(_FIX, body, "税额拆分修正")
    if done.get("changed") is not True or _after_of(done) != new:
        raise _Fail(f"正式响应应为 changed=true、after.imoney={new}：{str(done)[:160]}")
    after = _rows(run, inv)
    problem = _written(start, after, new)
    if problem:
        raise _Fail("正式写入后" + problem)
    again = run.ok(_FIX, body, "同一请求重发")
    if again.get("changed") is not False:
        raise _Fail(f"重发应为 changed=false：{str(again)[:160]}")
    _same(run, inv, after, "重发")
    return after


def _audited(run: _Run, inv: int, after: Rows, moved: tuple[Decimal, Decimal]) -> None:
    """应收审核后改回 409 state_mismatch，再应收弃审。"""
    old, new = moved
    line = int(after[-1]["id"])
    ask = {"type": "sale_invoice", "id": inv}
    run.ok(_VERIFY, {**ask, "action": "arap_verify"}, "应收审核")
    run.undo.append((_VERIFY, {**ask, "action": "arap_unverify"}, "应收弃审"))
    state = run.cell(tf_state_sql(str(inv))).split("|")
    if len(state) != 3 or not state[1] or state[2] in ("", "0"):
        raise _Fail(f"应收审核后应有审核人和应收明细：{'|'.join(state)}")
    _refuse(run, _body(inv, line, old, new), (409, "state_mismatch"), "应收审核后修正")
    _same(run, inv, after, "应收审核后被拒")
    run.settle(1)
    state = run.cell(tf_state_sql(str(inv))).split("|")
    if len(state) != 3 or state[1] or state[2] != "0":
        raise _Fail(f"应收弃审后应没有审核人和应收明细：{'|'.join(state)}")


def _finish(run: _Run, inv: int, note: str) -> tuple[str, str]:
    """弃复并删除发票；删除 409 时连同发货单、订单留给快照还原。"""
    run.settle(1)
    route, extra, what = run.undo.pop()
    status, payload = run.send(route, extra)
    if status == 200:
        return "PASS", note + "；发票、发货单、订单已清理"
    if status == 409:
        run.undo.clear()
        return "PASS", note + f"；发票 {inv} 弃复后删除 {_brief(status, payload)}，连同发货单、订单留给快照还原"
    raise _Fail(f"{what} {inv}：{_brief(status, payload)}")


def _run_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"
    wh = safe_lot(parts[5])
    so = _sale_order(run, parts, _ORDER)
    dl_a, line_a = _dispatch(run, so, wh, 1, "")
    dl_b, line_b = _dispatch(run, so, wh, 1, "")
    inv = _invoice(run, (dl_a, dl_b), (line_a, line_b))
    run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, "复核发票")
    run.unverify("sale_invoice", inv)
    start = _rows(run, inv)
    moved = _target(start[-1])
    line = int(start[-1]["id"])
    over = _dec(start[-1]["isum"]) + _CENT
    _refuse(run, _body(inv, line, over, moved[0]), (400, "bad_request"), "无税金额超过价税合计")
    _same(run, inv, start, "超额被拒")
    after = _write(run, inv, start, moved)
    _refuse(run, _body(inv, line, moved[0], moved[0]), (409, "expect_mismatch"), "expect 是旧值的改回")
    _same(run, inv, after, "expect 不符被拒")
    _audited(run, inv, after, moved)
    run.ok(_FIX, _body(inv, line, moved[0], moved[1]), "改回原值")
    _same(run, inv, start, "改回")
    note = (
        f"发票 {inv}（{len(start)} 行）末行 {line} 无税金额 {moved[0]} → {moved[1]}：超额 400、预演不变、正式只改四列、"
        f"重发 changed=false、expect 不符 409、应收审核后 409、改回与原值一致"
    )
    return _finish(run, inv, note)


def voucher_tax_fix(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _run_body)


TAX_FIX_OPS = {"voucher_tax_fix": voucher_tax_fix}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _FIX, _DELETE)


def tax_fix_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="voucher_tax_fix", id_from="none")
    title = (
        "销售发票行税额拆分修正：自建订单、两张发货单、两行发票并复核；超额 400、预演不变、末行只改无税金额与税额"
        "（数量、价税合计、单价不变）、重发 changed=false、expect 不符 409、应收审核后 409，改回后清理"
    )
    return [CaseSpec("voucher-tax-fix", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
