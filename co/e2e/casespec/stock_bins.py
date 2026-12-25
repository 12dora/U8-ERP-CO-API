"""调拨、形态转换、组装拆卸、盘点行上的货位，以及调拨生成的其他出入库单（stock_bins）。

transfer-positions：调拨单带调出、调入货位（别仓的货位 400）→ 改调入货位 → 审核 → 生成的其他出库、其他入库各有一条货位台账，
  货位存量一减一加 → 生成单审核、弃审 → 生成单只能改货位（改备注、删除 409），改货位、取消货位后重新指定 → 弃审并删除调拨单。
transfer-positions-later：调拨单不带货位 → 审核后在生成的两张单据上指定货位、审核、弃审 → 弃审并删除调拨单。
transfer-positions-request：调拨申请单带货位 → 参照生成的调拨单带过来，请求给了调入货位就用请求的。
transfer-expiry-made：自建保质期存货，调拨行带生产、失效日期 → 生成的其他出入库单行日期一致。
assem-positions：形态转换单、组装单、拆卸单的行带货位 → 审核后两张生成单的货位台账。
stock-check-positions：盘点单按货位记账面数量，同一存货不同货位可以各一行，不带货位的行与带货位的行不能并存（U8 拒绝），
  改货位后调整数量清零、没给账面时重取。

都核对货位存量在结束后回到原值；挑不到数据记 N/A。步骤 kind 为 "custom"（STOCK_BINS_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal

from co.e2e.casespec.binned_sale_out_sql import pos_sum_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import ARC_CREATE, ARC_DELETE, Made, made_guard, made_inventory
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_bins_sql import (
    adjust_seed_sql,
    assem_bins_pick_sql,
    ledger_sql,
    line_cols_sql,
    line_ids_sql,
    open_check_sql,
    transfer_bins_pick_sql,
)
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_GEN = "/v1/vouchers/generate"
_CLEAR = "/v1/vouchers/position_clear"
_LOAD = "/v1/vouchers/load"
_MEMO = "CO桥货位回归"


def _want(what: str, got: object, want: object) -> None:
    if got != want:
        raise _Fail(f"{what}应为 {want}，实际 {got}")


def _refused(run: _Run, route: str, extra: dict, status: int, what: str) -> None:
    got, payload = run.send(route, extra)
    if got != status:
        raise _Fail(f"{what}应 {status}，实际 {got} {payload.get('message')}")


def _line(run: _Run, kind: str, doc: int) -> int:
    return int(run.cell(line_ids_sql(kind, doc)))


class _Sums:
    """几个（仓库、货位、存货）的货位存量，相对开始时的增量。"""

    def __init__(self, run: _Run, inv: str, *places: tuple[str, str]) -> None:
        self.run, self.inv, self.places = run, inv, places
        self.base = self._read()

    def _read(self) -> list[Decimal]:
        return [_dec(self.run.cell(pos_sum_sql(wh, pos, self.inv))) for wh, pos in self.places]

    def check(self, what: str, *delta: int) -> None:
        got = [now - base for now, base in zip(self._read(), self.base)]
        _want(what + "货位存量增量", got, [Decimal(n) for n in delta])


class _Tr:
    """挑到的调拨数据：调出仓、货位、存货、调入仓、两个调入货位、收发类别。"""

    def __init__(self, run: _Run) -> None:
        parts = run.pick(transfer_bins_pick_sql(), 9)
        if parts is None:
            raise _NotApplicable("账套没有两个货位仓库，或货位上没有可用的普通存货")
        self.run = run
        self.out, self.pout, self.inv, self.into, self.pin, self.pin2, self.ro, self.ri, self.dep = parts

    def head(self, memo_key: str) -> dict:
        head = {"dtvdate": self.run.env.today, "cowhcode": self.out, "ciwhcode": self.into, "cordcode": self.ro,
                "cirdcode": self.ri, memo_key: _MEMO}
        if self.dep:
            head.update({"codepcode": self.dep, "cidepcode": self.dep})
        return head

    def body(self, inv: str = "", **line: object) -> dict:
        row = {"cinvcode": inv or self.inv, "itvquantity": 1, **line}
        return {"type": "transfer", "head": self.head("cmemo"), "lines": [row]}

    def sums(self) -> _Sums:
        return _Sums(self.run, self.inv, (self.out, self.pout), (self.into, self.pin), (self.into, self.pin2))

    def row(self, out: bool, pos: str) -> str:
        return f"{self.out if out else self.into}|{pos}|{self.inv}|1.00|{0 if out else 1}"


def _verified(run: _Run, kind: str, doc: int) -> tuple[int, int]:
    """审核并返回生成的（其他出库，其他入库）。"""
    payload = run.ok(_VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + kind)
    run.unverify(kind, doc)
    made = {item.get("type"): item.get("id") for item in payload.get("generated") or []}
    if sorted(made) != ["other_in", "other_out"]:
        raise _Fail(f"审核 {kind} 应生成其他出库、其他入库各一张，实际 {made}")
    return made["other_out"], made["other_in"]


def _assign(run: _Run, kind: str, doc: int, pos: str) -> None:
    line = {"op": "update", "line_id": _line(run, kind, doc), "cposition": pos}
    run.ok(_UPDATE, {"type": kind, "id": doc, "lines": [line]}, f"给生成的 {kind} 指定货位 {pos or '（清空）'}")


def _both_verified(run: _Run, out: int, into: int) -> None:
    # 先审出库、后审入库（在途调拨的顺序），再按相反顺序弃审。
    for kind, doc in (("other_out", out), ("other_in", into)):
        run.ok(_VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核生成的" + kind)
        run.unverify(kind, doc)
    run.settle(2)


def _ledger(run: _Run, kind: str, doc: int, *want: str) -> None:
    _want(f"{kind} 货位台账", run.cells(ledger_sql(kind, doc)), list(want))


def _transfer(run: _Run) -> tuple[str, str]:
    tr = _Tr(run)
    sums = tr.sums()
    _refused(run, _CREATE, tr.body(coutposcode=tr.pin), 400, "调出货位填别仓的货位")
    doc = run.made(_CREATE, tr.body(coutposcode=tr.pout, cinposcode=tr.pin), "新建带货位的调拨单")
    run.drop("transfer", doc)
    line = _line(run, "transfer", doc)
    edit = {"op": "update", "line_id": line, "cinposcode": tr.pin2}
    run.ok(_UPDATE, {"type": "transfer", "id": doc, "lines": [edit]}, "改调入货位")
    _want("调拨行货位", run.cell(line_cols_sql("transfer", line, "coutposcode", "cinposcode")), f"{tr.pout}|{tr.pin2}")
    # 保存时 U8 已按调出货位写台账并扣货位存量，审核时转到生成的其他出库单。
    sums.check("调拨单审核前", -1, 0, 0)
    row = run.ok(_LOAD, {"type": "transfer", "id": doc}, "读取调拨单")["lines"][0]
    _want("读取的货位记录", [(one["cposcode"], _dec(one["iquantity"])) for one in row.get("positions") or []], [(tr.pout, Decimal(1))])
    _transfer_edits(run, tr, sums, doc, line)
    out, into = _verified(run, "transfer", doc)
    _ledger(run, "other_out", out, tr.row(True, tr.pout))
    _ledger(run, "other_in", into, tr.row(False, tr.pin2))
    sums.check("调拨单审核后", -1, 0, 1)
    _both_verified(run, out, into)
    _made_edits(run, tr, out, into)
    sums.check("改生成单货位后", -1, 1, 0)
    run.settle(2)
    sums.check("弃审并删除调拨单后", 0, 0, 0)
    return "PASS", f"调拨单 {doc}：生成单 {out}、{into} 带货位台账，可审核弃审、改货位，弃审删除后货位存量复原"


def _transfer_edits(run: _Run, tr: _Tr, sums: _Sums, doc: int, line: int) -> None:
    """改调出货位、数量，加行删行：U8 随之改写调拨单台账和货位存量。"""
    def edit(what: str, lines: list[dict], *out_rows: int) -> None:
        run.ok(_UPDATE, {"type": "transfer", "id": doc, "lines": lines}, what)
        rows = [tr.row(True, tr.pout).replace("|1.00|", f"|{qty}.00|") for qty in out_rows]
        _want(what + "后的台账", sorted(run.cells(ledger_sql("transfer", doc))), sorted(rows))
        sums.check(what + "后", -sum(out_rows), 0, 0)

    row = {"op": "update", "line_id": line}
    edit("清空调出货位", [{**row, "coutposcode": ""}])
    edit("重填调出货位并改数量", [{**row, "coutposcode": tr.pout, "itvquantity": 2}], 2)
    edit("增加一行", [{"op": "add", "cinvcode": tr.inv, "itvquantity": 1, "coutposcode": tr.pout}], 2, 1)
    last = max(int(cell) for cell in run.cells(line_ids_sql("transfer", doc)))
    edit("删除一行并改回数量", [{"op": "delete", "line_id": last}, {**row, "itvquantity": 1}], 1)


def _made_edits(run: _Run, tr: _Tr, out: int, into: int) -> None:
    line = _line(run, "other_in", into)
    memo = {"op": "update", "line_id": line, "cbmemo": _MEMO}
    _refused(run, _UPDATE, {"type": "other_in", "id": into, "lines": [memo]}, 409, "改生成单的备注")
    _refused(run, _DELETE, {"type": "other_in", "id": into}, 409, "单独删除生成单")
    _assign(run, "other_in", into, tr.pin)
    _ledger(run, "other_in", into, tr.row(False, tr.pin))
    run.ok(_CLEAR, {"type": "other_out", "id": out}, "取消生成的其他出库单货位")
    _ledger(run, "other_out", out)
    _assign(run, "other_out", out, tr.pout)
    _ledger(run, "other_out", out, tr.row(True, tr.pout))


def _later(run: _Run) -> tuple[str, str]:
    tr = _Tr(run)
    sums = tr.sums()
    doc = run.made(_CREATE, tr.body(), "新建不带货位的调拨单")
    run.drop("transfer", doc)
    out, into = _verified(run, "transfer", doc)
    _ledger(run, "other_out", out)
    _ledger(run, "other_in", into)
    _assign(run, "other_out", out, tr.pout)
    _assign(run, "other_in", into, tr.pin)
    sums.check("生成单指定货位后", -1, 1, 0)
    _both_verified(run, out, into)
    run.settle(2)
    sums.check("弃审并删除调拨单后", 0, 0, 0)
    return "PASS", f"调拨单 {doc}：审核后在生成单 {out}、{into} 上指定货位，弃审删除后货位存量复原"


def _request(run: _Run) -> tuple[str, str]:
    tr = _Tr(run)
    row = {"cinvcode": tr.inv, "itvquantity": 2, "coposcode": tr.pout, "ciposcode": tr.pin}
    req = run.made(_CREATE, {"type": "transfer_request", "head": tr.head("ctvmemo"), "lines": [row]}, "新建带货位的调拨申请单")
    run.drop("transfer_request", req)
    line = _line(run, "transfer_request", req)
    _want("申请行货位", run.cell(line_cols_sql("transfer_request", line, "cOPosCode", "cIPosCode")), f"{tr.pout}|{tr.pin}")
    run.ok(_VERIFY, {"type": "transfer_request", "id": req, "action": "verify"}, "审核调拨申请单")
    run.unverify("transfer_request", req)
    for more, pin in (({}, tr.pin), ({"cinposcode": tr.pin2}, tr.pin2)):
        lines = [{"source_line_id": line, "quantity": 1, **more}]
        body = {"type": "transfer", "id": req, "source_type": "transfer_request", "lines": lines}
        doc = run.made(_GEN, body, "参照调拨申请单生成调拨单")
        run.drop("transfer", doc)
        got = run.cell(line_cols_sql("transfer", _line(run, "transfer", doc), "coutposcode", "cinposcode"))
        _want("生成的调拨行货位", got, f"{tr.pout}|{pin}")
        run.settle(1)
    run.settle(2)
    return "PASS", f"调拨申请单 {req} 的货位带到调拨单，请求给的调入货位优先"


def _expiry(run: _Run, made: Made) -> tuple[str, str]:
    tr = _Tr(run)
    flags = {"bInvBatch": 1, "bInvQuality": 1, "iMassDate": 30, "cMassUnit": 3, "bSerial": 0, "bPropertyCheck": 0}
    inv = made_inventory(run, made, tr.inv, "9198", flags)
    made_on, ends = f"{run.env.today[:4]}-01-01", f"{run.env.today[:4]}-12-31"
    head = {"ddate": run.env.today, "cwhcode": tr.out, "crdcode": tr.ri, "cmemo": _MEMO}
    lot = {"cbatch": "E2ELOT", "dmadedate": made_on, "imassdate": 364, "cmassunit": "日"}
    row = {"cinvcode": inv, "iquantity": 1, "iunitcost": 1, "cposition": tr.pout, "dvdate": ends, **lot}
    stock = run.made(_CREATE, {"type": "other_in", "head": head, "lines": [row]}, "新建保质期存货的其他入库")
    run.drop("other_in", stock)
    run.ok(_VERIFY, {"type": "other_in", "id": stock, "action": "verify"}, "审核其他入库")
    run.unverify("other_in", stock)
    body = tr.body(inv, coutposcode=tr.pout, cinposcode=tr.pin, ddisdate=ends, **lot)
    doc = run.made(_CREATE, body, "新建保质期存货的调拨单")
    run.drop("transfer", doc)
    got = run.cell(line_cols_sql("transfer", _line(run, "transfer", doc), "dMadeDate", "dDisDate", "cMassUnit"))
    _want("调拨行生产、失效日期、保质期单位", got, f"{made_on}|{ends}|3")
    out, into = _verified(run, "transfer", doc)
    for kind, one in (("other_out", out), ("other_in", into)):
        got = run.cell(line_cols_sql(kind, _line(run, kind, one), "dMadeDate", "dVDate"))
        _want(f"生成的 {kind} 生产、失效日期", got, f"{made_on}|{ends}")
    run.settle(4)
    return "PASS", f"自建保质期存货 {inv}：调拨单 {doc} 的生产、失效日期带到生成单 {out}、{into}"


def _assem(run: _Run) -> tuple[str, str]:
    parts = run.pick(assem_bins_pick_sql(), 8)
    if parts is None:
        raise _NotApplicable("账套没有带两个末级货位的货位仓库，或货位上没有可用的普通存货")
    wh, pos, inv, other, pos2, ro, ri, dep = parts
    done = []
    # 出库的一方是 inv（有结存），入库的一方是 other。
    for kind, names in (("shape_change", ("转换前", "转换后")), ("assembly", ("散件", "套件")), ("disassembly", ("套件", "散件"))):
        head = {"davdate": run.env.today, "cdepcode": dep, "cordcode": ro, "cirdcode": ri, "cavmemo": _MEMO}
        lines = [{"cinvcode": inv, "cwhcode": wh, "bavtype": names[0], "iavquantity": 1, "cposition": pos},
                 {"cinvcode": other, "cwhcode": wh, "bavtype": names[1], "iavquantity": 1, "cposition": pos}]
        sums, sums2 = _Sums(run, inv, (wh, pos)), _Sums(run, other, (wh, pos2))
        doc = run.made(_CREATE, {"type": kind, "head": head, "lines": lines}, "新建带货位的" + kind)
        run.drop(kind, doc)
        last = int(run.cells(line_ids_sql(kind, doc))[-1])
        run.ok(_UPDATE, {"type": kind, "id": doc, "lines": [{"op": "update", "line_id": last, "cposition": pos2}]}, "改货位")
        out, into = _verified(run, kind, doc)
        _ledger(run, "other_out", out, f"{wh}|{pos}|{inv}|1.00|0")
        _ledger(run, "other_in", into, f"{wh}|{pos2}|{other}|1.00|1")
        sums.check(kind + " 审核后出库方", -1)
        sums2.check(kind + " 审核后入库方", 1)
        run.settle(2)
        sums.check(kind + " 删除后出库方", 0)
        sums2.check(kind + " 删除后入库方", 0)
        done.append(f"{kind} {doc}")
    return "PASS", "、".join(done) + "：行上货位带到生成单的货位台账，弃审删除后复原"


def _stock_check(run: _Run) -> tuple[str, str]:
    tr = _Tr(run)
    if run.cell(open_check_sql(tr.out)) != "0":
        raise _NotApplicable(f"仓库 {tr.out} 已有未审核的盘点单")
    book = _dec(run.cell(pos_sum_sql(tr.out, tr.pout, tr.inv)))
    parts = run.pick(assem_bins_pick_sql(), 8)
    if parts is None or parts[0] != tr.out:
        raise _NotApplicable("盘点仓库没有第二个末级货位")
    pos2 = parts[4] if parts[4] != tr.pout else parts[1]
    book2 = _dec(run.cell(pos_sum_sql(tr.out, pos2, tr.inv)))
    head = {"dcvdate": run.env.today, "cwhcode": tr.out, "cirdcode": tr.ri, "cordcode": tr.ro, "ccvmemo": _MEMO}
    same = {"cinvcode": tr.inv, "icvcquantity": 0, "cposition": tr.pout}
    _refused(run, _CREATE, {"type": "stock_check", "head": head, "lines": [same, same]}, 400, "同存货同货位的两行")
    whole = {"cinvcode": tr.inv, "icvcquantity": 0}
    _refused(run, _CREATE, {"type": "stock_check", "head": head, "lines": [whole, same]}, 409, "同存货不带货位、带货位各一行")
    doc = run.made(_CREATE, {"type": "stock_check", "head": head, "lines": [same]}, "新建按货位的盘点单")
    run.drop("stock_check", doc)
    line = _line(run, "stock_check", doc)
    _book(run, line, tr.pout, book)
    _moved_check(run, doc, line, (tr.pout, book), (pos2, book2))
    edit = [{"op": "update", "line_id": line, "cposition": pos2}, {"op": "add", **same}]
    run.ok(_UPDATE, {"type": "stock_check", "id": doc, "lines": edit}, "改货位并增加一行")
    lines = [int(cell) for cell in run.cells(line_ids_sql("stock_check", doc))]
    _want("盘点单行数", len(lines), 2)
    _book(run, line, pos2, book2)
    _book(run, lines[-1], tr.pout, book)
    # 两行实盘都是 0。U8 给生成的单据写了货位列、没写货位记录：先在生成的单据上指定货位，才能审核。
    payload = run.ok(_VERIFY, {"type": "stock_check", "id": doc, "action": "verify"}, "审核盘点单")
    run.unverify("stock_check", doc)
    made = [(item["type"], item["id"]) for item in payload.get("generated") or []]
    for kind, one in made:
        ids = [int(cell) for cell in run.cells(line_ids_sql(kind, one))]
        rows = [{"op": "update", "line_id": row, "cposition": run.cell(line_cols_sql(kind, row, "cPosition"))} for row in ids]
        run.ok(_UPDATE, {"type": kind, "id": one, "lines": rows}, f"给盘点生成的 {kind} 指定货位")
        run.ok(_VERIFY, {"type": kind, "id": one, "action": "verify"}, "审核盘点生成的" + kind)
        run.unverify(kind, one)
    _bins(run, tr, "审核后", {tr.pout: Decimal(0), pos2: Decimal(0)})
    run.settle(len(made) + 1)
    _bins(run, tr, "弃审后", {tr.pout: book, pos2: book2})
    run.settle(1)
    return "PASS", f"盘点单 {doc}：账面数量按货位取（{tr.pout} {book}、{pos2} {book2}），改货位后重取；审核、弃审后货位结存正确"


def _moved_check(run: _Run, doc: int, line: int, old: tuple[str, Decimal], new: tuple[str, Decimal]) -> None:
    """原货位的调整数量不带到新货位：改货位时另给账面数量也清零；改回原货位、不给账面时重取。"""
    row = {"op": "update", "line_id": line}
    _want("写入调整数量的行数", run.cell(adjust_seed_sql(line)), "1")
    given = new[1] + 1
    run.ok(_UPDATE, {"type": "stock_check", "id": doc, "lines": [{**row, "cposition": new[0], "icvquantity": float(given)}]}, "改货位并给账面数量")
    _book(run, line, new[0], given)
    run.ok(_UPDATE, {"type": "stock_check", "id": doc, "lines": [{**row, "cposition": old[0]}]}, "改回原货位")
    _book(run, line, old[0], old[1])


def _bins(run: _Run, tr: _Tr, when: str, want: dict[str, Decimal]) -> None:
    for pos, qty in want.items():
        _want(f"{when}货位 {pos} 结存", _dec(run.cell(pos_sum_sql(tr.out, pos, tr.inv))), qty)


def _book(run: _Run, line: int, pos: str, book: Decimal) -> None:
    parts = run.cell(line_cols_sql("stock_check", line, "cPosition", "iCVQuantity", "iAdInQuantity", "iAdOutQuantity")).split("|")
    got = (parts[0], *(_dec(text or "0") for text in parts[1:]))
    _want(f"盘点行 {line} 的货位、账面、调整入库、调整出库", got, (pos, book, Decimal(0), Decimal(0)))


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


def _expiry_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _expiry)


STOCK_BINS_OPS = {
    "transfer_positions": _op(_transfer),
    "transfer_positions_later": _op(_later),
    "transfer_positions_request": _op(_request),
    "transfer_expiry_made": _expiry_op,
    "assem_positions": _op(_assem),
    "stock_check_positions": _op(_stock_check),
}


def _case(name: str, title: str, tags: tuple[str, ...], routes: tuple[str, ...]) -> CaseSpec:
    step = Step("custom", sql_name=name.replace("-", "_"), id_from="none")
    return CaseSpec(name, title, (), (step,), True, tags=frozenset(tags + ("stock",)), routes=routes)


_TR = ("new:transfer", "w:transfer")
_MADE = ("new:other_in", "w:other_in", "new:other_out", "w:other_out")
_BASE = (_CREATE, _VERIFY, _DELETE)


def stock_bins_cases() -> list[CaseSpec]:
    assem = tuple(f"{verb}:{kind}" for kind in ("shape_change", "assembly", "disassembly") for verb in ("new", "w"))
    return [
        _case("transfer-positions", "调拨单行带调出、调入货位：生成单带货位台账，可审核弃审、只能改货位，弃审删除后复原",
              _TR + _MADE, _BASE + (_UPDATE, _CLEAR)),
        _case("transfer-positions-later", "调拨单审核后在生成的其他出入库单上指定货位、审核、弃审，弃审调拨单后复原",
              _TR + _MADE, _BASE + (_UPDATE,)),
        _case("transfer-positions-request", "调拨申请单的货位带到参照生成的调拨单，请求给的货位优先",
              _TR + ("new:transfer_request", "w:transfer_request"), _BASE + (_GEN,)),
        _case("transfer-expiry-made", "自建保质期存货的调拨：行上生产、失效日期带到生成的其他出入库单",
              _TR + _MADE + ("arc:inventory",), (ARC_CREATE,) + _BASE + (ARC_DELETE,)),
        _case("assem-positions", "形态转换单、组装单、拆卸单的行带货位：审核后生成单带货位台账，弃审删除后复原",
              assem + ("new:other_in", "new:other_out"), _BASE + (_UPDATE,)),
        _case("stock-check-positions", "盘点单按货位取账面数量：同存货不同货位各一行，改货位后重取、调整数量清零",
              ("new:stock_check", "w:stock_check"), (_CREATE, _UPDATE, _DELETE)),
    ]
