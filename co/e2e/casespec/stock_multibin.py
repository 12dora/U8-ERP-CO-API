"""一行分到多个货位（明细行 positions）用例。

stock-multibin-in：其他入库一行分到两个货位 → 货位记录与 U8 按表体货位写的单据同形、货位存量各自增加、读取带回
  positions → 只改备注不动货位；只给 cposition 409 → 换货位分配并把数量改小、再改大（同时新增一个多货位行）→ 预演不落库
  → 按行取消货位后重新指定 → 审核、弃审 → 删除，货位存量复原。
stock-multibin-out：先入库两个货位，其他出库一行从两个货位出 → 超出其中一个货位的结存 409、整单回滚 → 审核、弃审、删除。
stock-multibin-bad-400：合计不符、重复货位、不存在的货位、与 cposition 同给：400，field 指到具体项，不生成单据。

挑不到数据记 N/A；清理按建的倒序（_guard），清理失败记 FAIL。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal

from co.e2e.casespec.binned_sale_out_sql import pos_sum_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_multibin_sql import bins_sql, drift_sql, odd_records_sql
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_positions_edit_sql import pos_line_ids_sql, row_pos_col_sql, two_bins_pick_sql

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_CLEAR = "/v1/vouchers/position_clear"
_MEMO = "CO桥多货位回归"
_KIND = {"01": "purchase_in", "08": "other_in", "09": "other_out", "10": "product_in", "11": "material_out", "32": "sale_out"}


def _expect(label: str, got: object, want: object) -> None:
    if got != want:
        raise _Fail(f"{label} 应为 {want}，实际 {got}")


class _Site:
    """一个货位仓库的两个货位和一个存货。"""

    def __init__(self, run: _Run) -> None:
        parts = run.pick(two_bins_pick_sql(), 7)
        if parts is None:
            raise _NotApplicable("账套没有带至少 2 个末级货位的货位管理仓库")
        self.run = run
        self.wh, self.a, self.b, self.rd_in, self.rd_out, self.inv, _ven = parts

    def split(self, first: int, second: int) -> list[dict]:
        return [{"cposcode": self.a, "iquantity": first}, {"cposcode": self.b, "iquantity": second}]

    def stock_up(self, inv: str, qty: int) -> None:
        """两个货位各入 qty 并审核（审核后才计入现存量，出库单才能审核）。"""
        line = {"cinvcode": inv, "iquantity": 2 * qty, "iunitcost": 10, "positions": self.split(qty, qty)}
        doc = self.make("08", [line])
        self.run.ok(_VERIFY, {"type": "other_in", "id": doc, "action": "verify"}, "审核其他入库")
        self.run.unverify("other_in", doc)

    def row(self, first: int, second: int) -> dict:
        return {"cinvcode": self.inv, "iquantity": first + second, "iunitcost": 10, "positions": self.split(first, second)}

    def head(self, vt: str) -> dict:
        return {"ddate": self.run.env.today, "cwhcode": self.wh, "crdcode": self.rd_in if vt == "08" else self.rd_out, "cmemo": _MEMO}

    def make(self, vt: str, lines: list[dict]) -> int:
        kind = _KIND[vt]
        doc = self.run.made(_CREATE, {"type": kind, "head": self.head(vt), "lines": lines}, "新建" + kind)
        self.run.drop(kind, doc)
        return doc

    def line_ids(self, vt: str, doc: int) -> list[int]:
        return [int(cell) for cell in self.run.cells(pos_line_ids_sql(vt, doc))]

    def bins(self, vt: str, doc: int, line: int) -> dict[str, Decimal]:
        pairs = (cell.strip().split("=") for cell in self.run.cells(bins_sql(vt, doc, line)))
        return {code: _dec(qty) for code, qty in pairs}

    def sums(self) -> tuple[Decimal, Decimal]:
        first, second = (_dec(self.run.cell(pos_sum_sql(self.wh, pos, self.inv))) for pos in (self.a, self.b))
        return first, second


def _update(run: _Run, vt: str, doc: int, lines: list[dict], **extra: object) -> dict:
    return run.ok(_UPDATE, {"type": _KIND[vt], "id": doc, "lines": lines, **extra}, "修改" + _KIND[vt])


def _cycle_verify(run: _Run, vt: str, doc: int) -> None:
    for action in ("verify", "unverify"):
        run.ok(_VERIFY, {"type": _KIND[vt], "id": doc, "action": action}, action)


def _check_created(site: _Site, doc: int, line: int, before: tuple[Decimal, Decimal]) -> None:
    run = site.run
    _expect("保存后货位记录", site.bins("08", doc, line), {site.a: 2, site.b: 3})
    _expect("保存后表体货位", run.cell(row_pos_col_sql("rdrecords08", line)), "")
    _expect("保存后货位存量", site.sums(), (before[0] + 2, before[1] + 3))
    sample = site.make("08", [{"cinvcode": site.inv, "iquantity": 1, "iunitcost": 10, "cposition": site.a}])
    _expect("与 U8 写的记录不同的条数", run.cell(odd_records_sql("08", doc, sample)), "0")
    run.settle(1)
    loaded = run.ok(_LOAD, {"type": "other_in", "id": doc}, "读取其他入库")
    got = {p["cposcode"]: _dec(str(p["iquantity"])) for p in loaded["lines"][0].get("positions", [])}
    _expect("读取的 positions", got, {site.a: 2, site.b: 3})


def _check_edits(site: _Site, doc: int, line: int, before: tuple[Decimal, Decimal]) -> None:
    run = site.run
    _update(run, "08", doc, [{"op": "update", "line_id": line, "cbmemo": "备注"}])
    _expect("只改备注后货位记录", site.bins("08", doc, line), {site.a: 2, site.b: 3})
    status, payload = run.send(_UPDATE, {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": line, "cposition": site.a}]})
    _expect("多货位行只给 cposition", (status, payload.get("code")), (409, "state_mismatch"))
    less = {"op": "update", "line_id": line, "iquantity": 4, "positions": site.split(3, 1)}
    _update(run, "08", doc, [less], dry_run=True)
    _expect("预演后货位记录", site.bins("08", doc, line), {site.a: 2, site.b: 3})
    _update(run, "08", doc, [less])
    _expect("改小后货位记录", site.bins("08", doc, line), {site.a: 3, site.b: 1})
    _expect("改小后货位存量", site.sums(), (before[0] + 3, before[1] + 1))
    more = {"op": "update", "line_id": line, "iquantity": 9, "positions": site.split(4, 5)}
    _update(run, "08", doc, [more, {"op": "add", **site.row(1, 1)}])
    ids = site.line_ids("08", doc)
    _expect("改大后货位记录", (len(ids), site.bins("08", doc, line)), (2, {site.a: 4, site.b: 5}))
    _expect("新增行货位记录", site.bins("08", doc, max(ids)), {site.a: 1, site.b: 1})
    _expect("改大后货位存量", site.sums(), (before[0] + 5, before[1] + 6))


def _in_body(run: _Run) -> tuple[str, str]:
    site = _Site(run)
    before, drift = site.sums(), run.cell(drift_sql(site.wh, site.inv))
    doc = site.make("08", [site.row(2, 3)])
    line = site.line_ids("08", doc)[0]
    _check_created(site, doc, line, before)
    _check_edits(site, doc, line, before)
    cleared = run.ok(_CLEAR, {"type": "other_in", "id": doc, "line_id": line}, "按行取消货位")
    _expect("取消的记录数", (cleared.get("cleared"), site.bins("08", doc, line)), (2, {}))
    single = {"op": "update", "line_id": line, "positions": [{"cposcode": site.b, "iquantity": 9}]}
    _update(run, "08", doc, [single])
    _expect("改为一个货位", (site.bins("08", doc, line), run.cell(row_pos_col_sql("rdrecords08", line))), ({site.b: 9}, site.b))
    _cycle_verify(run, "08", doc)
    _expect("货位存量与货位记录不一致的货位数", run.cell(drift_sql(site.wh, site.inv)), drift)
    run.settle(1)
    _expect("删除后货位存量", site.sums(), before)
    return "PASS", f"其他入库 {doc}：一行两个货位的新增、修改、取消、审核、删除，货位记录与存量相符"


def _out_body(run: _Run) -> tuple[str, str]:
    site = _Site(run)
    before = site.sums()
    if min(before) < 0:
        raise _NotApplicable("挑到的货位结存为负")
    site.stock_up(site.inv, 5)
    doc = site.make("09", [site.row(2, 3)])
    line = site.line_ids("09", doc)[0]
    _expect("出库的货位记录", site.bins("09", doc, line), {site.a: 2, site.b: 3})
    _expect("出库后货位存量", site.sums(), (before[0] + 3, before[1] + 2))
    many = int(site.sums()[0]) + 1
    status, payload = run.send(_CREATE, {"type": "other_out", "head": site.head("09"), "lines": [site.row(many, 1)]})
    if status == 200:
        run.drop("other_out", int(payload["id"]))
        raise _Fail("超过一个货位的结存时应拒绝，实际保存成功")
    _expect("超过一个货位的结存", (status, site.sums()), (409, (before[0] + 3, before[1] + 2)))
    _cycle_verify(run, "09", doc)
    run.settle(3)
    _expect("删除后货位存量", site.sums(), before)
    return "PASS", f"其他出库 {doc}：一行从两个货位出；超过结存 409：{payload.get('message')}"


def _bad_body(run: _Run) -> tuple[str, str]:
    site = _Site(run)
    before = site.sums()
    good = site.row(2, 3)
    twice = [{"cposcode": site.a, "iquantity": 2}, {"cposcode": site.a, "iquantity": 3}]
    missing = [{"cposcode": site.a, "iquantity": 2}, {"cposcode": "NOSUCHPOS", "iquantity": 3}]
    rows = [
        ({**good, "iquantity": 6}, "lines.0.positions"),
        ({**good, "cposition": site.a}, "lines.0.positions"),
        ({**good, "positions": twice}, "lines.0.positions.1.cposcode"),
        ({**good, "positions": missing}, "lines.0.positions.1.cposcode"),
    ]
    for row, field in rows:
        status, payload = run.send(_CREATE, {"type": "other_in", "head": site.head("08"), "lines": [row]})
        if status == 200:
            run.drop("other_in", int(payload["id"]))
        _expect("拒绝的状态和 field", (status, payload.get("field")), (400, field))
    _expect("拒绝后货位存量", site.sums(), before)
    return "PASS", "合计不符、重复、不存在的货位、与 cposition 同给均 400，field 指到具体项"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


STOCK_MULTIBIN_OPS = {
    "stock_multibin_in": _op(_in_body),
    "stock_multibin_out": _op(_out_body),
    "stock_multibin_bad": _op(_bad_body),
}


def _case(name: str, title: str, op: str, tags: tuple[str, ...], routes: tuple[str, ...]) -> CaseSpec:
    return CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=frozenset(tags), routes=routes)


def stock_multibin_cases() -> list[CaseSpec]:
    inbound = ("new:other_in", "w:other_in", "stock")
    return [
        _case("stock-multibin-in", "其他入库一行分到两个货位：新增、修改、取消货位、审核、删除", "stock_multibin_in", inbound,
              (_CREATE, _LOAD, _UPDATE, _CLEAR, _VERIFY, _DELETE)),
        _case("stock-multibin-out", "其他出库一行从两个货位出：超过结存 409，审核、弃审、删除", "stock_multibin_out",
              (*inbound, "new:other_out", "w:other_out"), (_CREATE, _VERIFY, _DELETE)),
        _case("stock-multibin-bad-400", "positions 不合法 400，field 指到具体项", "stock_multibin_bad", inbound, (_CREATE,)),
    ]
