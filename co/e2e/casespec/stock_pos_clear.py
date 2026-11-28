"""取消货位（vouchers/position_clear）用例。

stock-position-clear：货位仓库里新建带货位的其他出库 1 个 → 预演取消（200 dry_run，货位台账不变）→ 取消：删 1 行，
  货位存量回到原值、现存量不变（与保存后相同）、表体货位清空、单据仍在 → 再取消 409「单据没有指定货位」→ 删除单据，全部回退。
stock-position-clear-line：带货位的其他入库两行并审核 → 不属于本单的行 400 → 预演第 2 行不变 → 取消第 1 行：
  台账剩 1 行、货位存量减 1、只有第 1 行货位清空 → 第 1 行再取消 409 → 整单取消剩下的一行 → 弃审删除。
stock-position-clear-negative-409：带货位的其他入库 1 个并审核 → 其他出库把该货位出到 0 → 取消入库单货位会让结存
  为负：409 u8_rejected，台账行、货位存量、表体货位都不变。
stock-position-clear-closed-409：库存已结账月份里有货位台账的单据：409 period_closed，台账行数不变（只调用一次拒绝，
  没有这样的单据记 N/A）。

挑不到数据记 N/A；清理按建的倒序（_guard），清理失败记 FAIL。步骤 kind 为 "custom"，sql_name 是操作名。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.binned_sale_out_sql import pos_sum_sql, stock_sum_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_binned_sql import oout_pick_sql
from co.e2e.casespec.stock_misc_sql import binned_in_src_sql
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot
from co.e2e.casespec.stock_pos_clear_sql import (
    closed_pick_sql,
    filled_sql,
    head_sql,
    ledger_sql,
    line_ids_sql,
)

_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_CLEAR = "/v1/vouchers/position_clear"
_MEMO = "CO桥回归"
_NO_BINS = "单据没有指定货位"
_KIND_VT = {"purchase_in": "01", "other_out": "09"}


class _Bin:
    """一个货位上的存货：仓库、货位、存货编码，读货位存量与现存量。"""

    def __init__(self, run: _Run, wh: str, pos: str, inv: str) -> None:
        self.run = run
        self.wh, self.pos, self.inv = (safe_lot(code) for code in (wh, pos, inv))

    def pos_sum(self) -> Decimal:
        return _dec(self.run.cell(pos_sum_sql(self.wh, self.pos, self.inv)))

    def stock(self) -> Decimal:
        return _dec(self.run.cell(stock_sum_sql(self.wh, self.inv)))


def _state(run: _Run, vt: str, doc: int) -> tuple[str, str]:
    """（货位台账行数, 表体货位非空行数）。"""
    return run.cell(ledger_sql(vt, str(doc))), run.cell(filled_sql(vt, str(doc)))


def _expect(label: str, got: object, want: object) -> None:
    if got != want:
        raise _Fail(f"{label} 应为 {want}，实际 {got}")


def _clear(run: _Run, kind: str, doc: int, line: int = 0, cleared: int = 1) -> None:
    body: dict = {"type": kind, "id": doc}
    if line:
        body["line_id"] = line
    payload = run.ok(_CLEAR, body, "取消货位")
    _expect("响应 cleared", payload.get("cleared"), cleared)
    _expect("响应 line_id", payload.get("line_id"), line or None)


def _dry(run: _Run, kind: str, doc: int, line: int = 0) -> None:
    body: dict = {"type": kind, "id": doc, "dry_run": True}
    if line:
        body["line_id"] = line
    payload = run.ok(_CLEAR, body, "预演取消货位")
    _expect("预演 dry_run、mode", (payload.get("dry_run"), payload.get("mode")), (True, "rollback"))


def _refused(run: _Run, body: dict, want: tuple[int, str], text: str = "") -> None:
    status, payload = run.send(_CLEAR, body)
    if (status, payload.get("code")) != want or text not in str(payload.get("message") or ""):
        raise _Fail(f"应拒绝 {want[0]} {want[1]} {text}，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])


# ---- 整单（其他出库） ----


def _whole_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(oout_pick_sql(), 5)
    if parts is None:
        return "N/A", "测试账套挑不到货位仓库里有结存的普通存货或其他出库的收发类别"
    bin_ = _Bin(run, *parts[:3])
    psum, stock = bin_.pos_sum(), bin_.stock()
    doc = _other_out(run, bin_, parts[3], parts[4], 1)
    _expect("保存后台账行数、货位行数", _state(run, "09", doc), ("1", "1"))
    saved = bin_.stock()
    _dry(run, "other_out", doc)
    _expect("预演后台账行数、货位行数", _state(run, "09", doc), ("1", "1"))
    _expect("预演后货位存量", bin_.pos_sum(), psum - 1)
    _clear(run, "other_out", doc)
    _expect("取消后台账行数、货位行数", _state(run, "09", doc), ("0", "0"))
    _expect("取消后单据仍在", run.cell(head_sql("09", str(doc))), "1")
    _expect("取消后货位存量、现存量", (bin_.pos_sum(), bin_.stock()), (psum, saved))
    _refused(run, {"type": "other_out", "id": doc}, (409, "state_mismatch"), _NO_BINS)
    run.settle(1)
    _expect("删除后货位存量、现存量", (bin_.pos_sum(), bin_.stock()), (psum, stock))
    return "PASS", f"其他出库 {doc}（{bin_.wh} / {bin_.pos}）取消货位后单据仍在、货位存量复原；再取消 409；删除后回退"


def _other_out(run: _Run, bin_: _Bin, rd: str, dep: str, qty: Decimal | int) -> int:
    head = {"cwhcode": bin_.wh, "crdcode": safe_lot(rd), "cdepcode": safe_lot(dep), "ddate": run.env.today,
            "cmemo": _MEMO}
    number = int(qty) if qty == int(qty) else float(qty)
    line = {"cinvcode": bin_.inv, "iquantity": number, "cposition": bin_.pos}
    doc = run.made(_CREATE, {"type": "other_out", "head": head, "lines": [line]}, "新建其他出库")
    run.drop("other_out", doc)
    return doc


# ---- 其他入库：按行、结存为负 ----


def _inbound(run: _Run, count: int) -> tuple[_Bin, int]:
    """带货位的其他入库（count 行，每行 1 个）并审核。返回货位和单据 id。"""
    parts = run.pick(binned_in_src_sql(), 6)
    if parts is None:
        raise _NotApplicable("测试账套挑不到货位仓库的末级货位或其他入库的收发类别")
    _anchor, wh, rd, dep, inv, pos = parts
    bin_ = _Bin(run, wh, pos, inv)
    head = {"cwhcode": bin_.wh, "crdcode": safe_lot(rd), "cdepcode": safe_lot(dep), "ddate": run.env.today,
            "cmemo": _MEMO}
    line = {"cinvcode": bin_.inv, "iquantity": 1, "iunitcost": 1, "cposition": bin_.pos}
    body = {"type": "other_in", "head": head, "lines": [dict(line) for _ in range(count)]}
    doc = run.made(_CREATE, body, "新建其他入库")
    run.drop("other_in", doc)
    run.ok(_VERIFY, {"type": "other_in", "id": doc, "action": "verify"}, "审核其他入库")
    run.unverify("other_in", doc)
    _expect("审核后台账行数、货位行数", _state(run, "08", doc), (str(count), str(count)))
    return bin_, doc


def _line_body(run: _Run) -> tuple[str, str]:
    bin_, doc = _inbound(run, 2)
    ids = run.pick(line_ids_sql("08", str(doc)), 2)
    if ids is None:
        return "FAIL", "读不到其他入库的两个表体行"
    first, second = int(ids[0]), int(ids[1])
    psum = bin_.pos_sum()
    _refused(run, {"type": "other_in", "id": doc, "line_id": second + 1000000}, (400, "bad_request"), "明细行不存在")
    _dry(run, "other_in", doc, second)
    _expect("预演后台账行数、货位存量", (_state(run, "08", doc), bin_.pos_sum()), (("2", "2"), psum))
    _clear(run, "other_in", doc, first)
    _expect("取消一行后台账行数、货位行数", _state(run, "08", doc), ("1", "1"))
    _expect("取消一行后货位存量", bin_.pos_sum(), psum - 1)
    _refused(run, {"type": "other_in", "id": doc, "line_id": first}, (409, "state_mismatch"), _NO_BINS)
    _clear(run, "other_in", doc)
    _expect("整单取消后台账行数、货位存量", (_state(run, "08", doc), bin_.pos_sum()), (("0", "0"), psum - 2))
    return "PASS", f"其他入库 {doc}：按行取消只动该行，整单取消清掉剩余行，未知行 400、重复取消 409"


def _negative_body(run: _Run) -> tuple[str, str]:
    # 出库的收发类别、部门与入库的不同，另挑。
    codes = run.pick(oout_pick_sql(), 5)
    if codes is None:
        return "N/A", "测试账套挑不到其他出库的收发类别"
    bin_, doc = _inbound(run, 1)
    have = bin_.pos_sum()
    if have <= 0:
        return "N/A", "挑到的货位结存不为正，造不出结存为负的情形"
    # 把该货位出到 0：入库单的货位一取消结存就是 -1。出库被 U8 拒绝（可用量不足）记 N/A。
    try:
        _other_out(run, bin_, codes[3], codes[4], have)
    except _Fail as exc:
        return "N/A", ("该货位出不到 0：" + str(exc))[:240]
    _expect("出库后货位存量", bin_.pos_sum(), Decimal(0))
    _refused(run, {"type": "other_in", "id": doc}, (409, "u8_rejected"))
    _expect("拒绝后台账行数、货位行数", _state(run, "08", doc), ("1", "1"))
    _expect("拒绝后货位存量", bin_.pos_sum(), Decimal(0))
    return "PASS", f"其他入库 {doc}：取消货位会让结存为负，409 u8_rejected，台账和结存不变"


# ---- 已结账月份 ----


def _closed_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(closed_pick_sql(), 2)
    if parts is None or parts[0] not in _KIND_VT:
        return "N/A", "没有库存已结账月份里带货位的单据"
    kind, doc = parts[0], int(parts[1])
    before = _state(run, _KIND_VT[kind], doc)
    _refused(run, {"type": kind, "id": doc}, (409, "period_closed"), "库存已结账的月份不能取消货位")
    _expect("拒绝后台账行数、货位行数", _state(run, _KIND_VT[kind], doc), before)
    return "PASS", f"{kind} {doc}：库存已结账月份 409 period_closed，台账不变"


def pos_clear_whole(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _whole_body)


def pos_clear_line(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _line_body)


def pos_clear_negative(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _negative_body)


def pos_clear_closed(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _closed_body)


STOCK_POS_CLEAR_OPS = {
    "pos_clear_whole": pos_clear_whole,
    "pos_clear_line": pos_clear_line,
    "pos_clear_negative": pos_clear_negative,
    "pos_clear_closed": pos_clear_closed,
}


def _case(name: str, title: str, op: str, tags: tuple[str, ...], routes: tuple[str, ...]) -> CaseSpec:
    step = Step("custom", sql_name=op, id_from="none")
    return CaseSpec(name, title, (), (step,), True, tags=frozenset(tags), routes=routes)


def stock_pos_clear_cases() -> list[CaseSpec]:
    # 都动现存量和货位存量（stock），与其他货位用例互斥。
    inbound = ("new:other_in", "w:other_in", "stock")
    return [
        _case("stock-position-clear", "取消其他出库的货位：预演不落库，取消后货位存量复原、单据仍在，再取消 409",
              "pos_clear_whole", ("new:other_out", "w:other_out", "stock"), (_CREATE, _CLEAR, _DELETE)),
        _case("stock-position-clear-line", "按行取消其他入库的货位：只动该行，未知行 400，重复取消 409",
              "pos_clear_line", inbound, (_CREATE, _VERIFY, _CLEAR, _DELETE)),
        _case("stock-position-clear-negative-409", "取消货位会让货位结存为负：409 u8_rejected，数据不变",
              "pos_clear_negative", inbound + ("new:other_out", "w:other_out"),
              (_CREATE, _VERIFY, _CLEAR, _DELETE)),
        _case("stock-position-clear-closed-409", "库存已结账月份的单据取消货位 409 period_closed",
              "pos_clear_closed", ("stock",), (_CLEAR,)),
    ]
