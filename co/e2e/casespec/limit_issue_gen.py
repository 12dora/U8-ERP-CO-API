"""材料出库单参照限额领料单（vouchers/generate，source_type=limit_issue）。每个用例自建限额领料单，结束时连同生成的材料出库单一起删除。

limit-issue-round：第一轮领料 → 未审核时再领 409 → 审核后第二轮自动结束上一轮 → 有前一轮时删除材料出库单 409，累计已出库数量逐轮相加。
limit-issue-split：两个仓库的行分成两张材料出库单；同一仓库按存货分单；一轮有两张时不能单独撤回。
limit-issue-over：累计超过计划数量：不允许超限额时 409，允许且存货有出库超额上限时按上限判断（改选项和存货档案，结束时改回）。
limit-issue-withdraw：删除刚生成的材料出库单 → 累计回到 0、可以再领；材料出库单不能改数量、删行；审核后删除 409。
limit-issue-red：没有领过时退料 409 → 领料审核后退料（负数）累计减少 → 退料超过已领 409。
limit-issue-batch-aux：批次存货在领料时给批号，换批号后来源行主键改变、累计保留；有辅计量的存货按本次数量算件数。
limit-issue-project-mo：表头项目、行上的生产订单子件带到材料出库单，子件已领数量随生成、撤回变化。
limit-issue-bin：货位仓库的材料出库单先指定货位再审核；有货位时撤回、连同限额领料单删除，货位存量都退回。
limit-issue-serial：给生成的材料出库单录序列号后撤回、连同限额领料单删除，序列号退回在库；审核后退料。

挑不到数据记 N/A。步骤 kind 为 "custom"，sql_name 是操作名（LIMIT_ISSUE_GEN_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable, Sequence
from decimal import Decimal

from co.e2e.casespec import limit_issue_gen_sql as sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import rowcount
from co.e2e.casespec.made_inv import Made, made_guard
from co.e2e.casespec.mfg_sources_sql import issued_sql, two_orders_sql
from co.e2e.casespec.mo_alloc import _aux_child
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_check_verify import rd_style_sql
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_project import _projects
from co.e2e.casespec.stock_serials_site import _OUT as _SN_OUT
from co.e2e.casespec.stock_serials_site import _STOCK as _SN_STOCK
from co.e2e.casespec.stock_serials_site import _Site, serials_site
from co.e2e.testdata import MATERIAL_OUT_RD
from co.e2e.testdata import value as td

_KIND, _OUT = "limit_issue", "material_out"
_CREATE, _GEN = "/v1/vouchers/create", "/v1/vouchers/generate"
_UPDATE, _VERIFY, _DELETE = "/v1/vouchers/update", "/v1/vouchers/verify", "/v1/vouchers/delete"
_PLAN = 5
Item = tuple[str, str, str]  # 仓库、存货、批号


def _expect(ok: bool, text: str) -> None:
    if not ok:
        raise _Fail(text[:240])


def _stock(run: _Run, kind: str = "plain") -> list[Item]:
    rows = [cell.split("|") for cell in run.cells(sql.stock_sql(kind))]
    if not rows:
        raise _NotApplicable("账套挑不到有库存的存货：" + kind)
    return [(wh, inv, lot) for wh, inv, lot in rows]


def _pair(items: Sequence[Item], same_wh: bool) -> tuple[Item, Item]:
    for one in items:
        for two in items:
            if one[1] != two[1] and (one[0] == two[0]) is same_wh:
                return one, two
    raise _NotApplicable("账套挑不到两种存货" + ("在同一仓库" if same_wh else "分在两个仓库"))


def _stock_in(run: _Run, wh: str, inv: str, qty: float, **line: object) -> None:
    """其他入库备货并审核，用例结束时弃审、删除。"""
    style = run.pick(rd_style_sql(), 2)
    if style is None:
        raise _NotApplicable("账套没有末级的入库、出库类别")
    head = {"ddate": run.env.today, "cwhcode": wh, "crdcode": style[0]}
    doc = run.made(_CREATE, {"type": "other_in", "head": head, "lines": [{"cinvcode": inv, "iquantity": qty, **line}]}, "其他入库备货")
    run.drop("other_in", doc)
    run.ok(_VERIFY, {"type": "other_in", "id": doc, "action": "verify"}, "审核其他入库")
    run.unverify("other_in", doc)


def _other_wh(run: _Run, one: Item, inv: str) -> Item:
    """在 one 以外的一个仓库给存货 inv 备货。"""
    wh = run.cell(sql.other_wh_sql(one[0]))
    if not wh or not inv:
        raise _NotApplicable("账套挑不到第二个仓库或第二种存货")
    _stock_in(run, wh, inv, 10)
    return wh, inv, ""


class _Limit:
    """一张自建的限额领料单。"""

    def __init__(self, run: _Run, lines: Sequence[dict], head: dict | None = None) -> None:
        parts = run.pick(sql.product_sql(), 2)
        if parts is None:
            raise _NotApplicable("账套挑不到产品")
        self.run = run
        self.dept = parts[1]
        base = {"plandate": run.env.today, "cpspcode": parts[0], "quantity": 1, "crdcode": td(MATERIAL_OUT_RD), **(head or {})}
        rows = [{"iplanquantity": _PLAN, **line} for line in lines]
        self.id = run.made(_CREATE, {"type": _KIND, "head": base, "lines": rows}, "新增限额领料单")
        run.drop(_KIND, self.id)
        self.lines = [int(row[0]) for row in self.rows()]

    def rows(self) -> list[list[str]]:
        return [cell.split("|") for cell in self.run.cells(sql.lines_sql(str(self.id)))]

    def body(self, quantities: Sequence[float], lot: str = "", split: Sequence[str] = ()) -> dict:
        extra = {"cbatch": lot} if lot else {}
        rows = [{"source_line_id": line, "quantity": qty, **extra} for line, qty in zip(self.lines, quantities) if qty]
        body = {"type": _OUT, "source_type": _KIND, "id": self.id, "lines": rows}
        return {**body, "split_by": list(split)} if split else body

    def issue(self, *quantities: float, lot: str = "", split: Sequence[str] = ()) -> list[int]:
        got = self.run.ok(_GEN, self.body(quantities, lot, split), "领料")
        return got.get("ids") or [got["id"]]

    def refused(self, what: str, *quantities: float) -> str:
        return _conflict(self.run, _GEN, self.body(quantities), what)

    def level(self, *want: float) -> None:
        got = [_dec(row[1]) for row in self.rows()]
        _expect(got == [Decimal(str(one)) for one in want], f"累计已出库数量应为 {want}，实际 {[str(x) for x in got]}")


def _conflict(run: _Run, route: str, body: dict, what: str) -> str:
    status, payload = run.send(route, body)
    _expect(status == 409, f"{what} 应 409，实际 {status} {payload.get('code')} {payload.get('message')}")
    return str(payload.get("message") or "")


def _audit(run: _Run, out: int) -> None:
    run.ok(_VERIFY, {"type": _OUT, "id": out, "action": "verify"}, "审核材料出库单")
    run.unverify(_OUT, out)


def _outs(run: _Run, out: int) -> list[list[str]]:
    return [cell.split("|") for cell in run.cells(sql.out_sql(str(out)))]


def _locked(run: _Run, out: int) -> None:
    """生成的材料出库单不能改数量、删行，有没有货位都是同一个 400。"""
    for change in ({"op": "update", "iquantity": 3}, {"op": "delete"}):
        body = {"type": _OUT, "id": out, "lines": [{**change, "line_id": int(_outs(run, out)[0][10])}]}
        status, payload = run.send(_UPDATE, body)
        _expect(status == 400 and "不能改数量" in str(payload.get("message")), f"改数量、删行应 400：{status} {payload.get('message')}")


def _delete(out: int) -> dict:
    return {"type": _OUT, "id": out}


def _line(item: Item, **more: object) -> dict:
    return {"cwhcode": item[0], "cinvcode": item[1], **more}


def _round(run: _Run) -> tuple[str, str]:
    one, two = _pair(_stock(run), True)
    doc = _Limit(run, [_line(one), _line(two)])
    first = doc.issue(2, 3)[0]
    doc.level(2, 3)
    _expect([row[1:3] for row in _outs(run, first)] == [[one[1], "2.0000"], [two[1], "3.0000"]], "材料出库单的行与领料不符")
    doc.refused("上一轮未审核时再领料", 1, 1)
    _audit(run, first)
    second = doc.issue(1)[0]
    doc.level(3, 3)
    _expect(len(_outs(run, second)) == 1, "第二轮应只有一行")
    text = _conflict(run, _DELETE, _delete(second), "有前一轮时撤回")
    _conflict(run, _DELETE, _delete(first), "删除已审核的材料出库单")
    doc.level(3, 3)
    return "PASS", "两轮领料，累计 2、3 → 3、3；" + text


def _split(run: _Run) -> tuple[str, str]:
    items = _stock(run)
    one = items[0]
    two = _other_wh(run, one, next((item[1] for item in items if item[1] != one[1]), ""))
    doc = _Limit(run, [_line(one), _line(two)])
    made = doc.issue(1, 2)
    whs = sorted((row[0], row[2]) for out in made for row in _outs(run, out))
    _expect(len(made) == 2 and whs == sorted([(one[0], "1.0000"), (two[0], "2.0000")]), f"两个仓库应分两张：{made} {whs}")
    _conflict(run, _DELETE, _delete(made[0]), "一轮两张时撤回一张")
    three, four = _pair(items, True)
    same = _Limit(run, [_line(three), _line(four)])
    _expect(len(same.issue(1, 1, split=("cinvcode",))) == 2, "按存货分单应生成两张")
    same.level(1, 1)
    return "PASS", "两个仓库分两张，同一仓库按存货分两张"


def _over(run: _Run) -> tuple[str, str]:
    item = _stock(run)[0]
    option, excess = run.cell(sql.option_sql()), run.cell(sql.excess_sql(item[1]))
    notes = []
    try:
        rowcount(run.env, run.spec, sql.option_set_sql("False"))
        doc = _Limit(run, [_line(item)])
        notes.append(doc.refused("不允许超限额时领 7", 7))
        doc.level(0)
        rowcount(run.env, run.spec, sql.option_set_sql("True"))
        rowcount(run.env, run.spec, sql.excess_set_sql(item[1], ""))
        notes.append(doc.refused("没有超额上限时领 7", 7))
        rowcount(run.env, run.spec, sql.excess_set_sql(item[1], "0.5"))
        doc.issue(7)
        doc.level(7)
        run.settle(1)
    finally:
        rowcount(run.env, run.spec, sql.option_set_sql(option))
        rowcount(run.env, run.spec, sql.excess_set_sql(item[1], excess))
    return "PASS", "；".join(notes)


def _withdraw(run: _Run) -> tuple[str, str]:
    one, two = _pair(_stock(run), True)
    doc = _Limit(run, [_line(one), _line(two)])
    run.ok(_DELETE, _delete(doc.issue(2, 3)[0]), "撤回")
    doc.level(0, 0)
    _expect(all(row[2] == "1" for row in doc.rows()), "撤回后行上不应有出库单号")
    out = doc.issue(4)[0]
    doc.level(4, 0)
    run.ok(_UPDATE, {"type": _OUT, "id": out, "head": {"cmemo": "CO桥回归改"}}, "修改备注")
    _locked(run, out)
    _audit(run, out)
    _conflict(run, _DELETE, _delete(out), "审核后撤回")
    run.settle(1)
    run.ok(_DELETE, _delete(out), "弃审后撤回")
    doc.level(0, 0)
    return "PASS", "撤回后累计回到 0，可以再领"


def _red(run: _Run) -> tuple[str, str]:
    doc = _Limit(run, [_line(_stock(run)[0])])
    doc.refused("没有领过时退料", -1)
    _audit(run, doc.issue(3)[0])
    back = doc.issue(-1)[0]
    doc.level(2)
    _expect(_outs(run, back)[0][2] == "-1.0000", "退料的材料出库单数量应为 -1")
    _audit(run, back)
    text = doc.refused("退料超过已领", -3)
    one, two = _pair(_stock(run), True)
    mixed = _Limit(run, [_line(one), _line(two)])
    _audit(run, mixed.issue(3, 0)[0])
    both = mixed.issue(-1, 2)
    _expect(len(both) == 1 and [row[2] for row in _outs(run, both[0])] == ["-1.0000", "2.0000"], "同一轮的退料和领料应在一张材料出库单上")
    _audit(run, both[0])
    mixed.level(2, 2)
    return "PASS", "领 3 退 1，累计 2；同一轮一行退料一行领料；" + text


def _batch(run: _Run) -> str:
    lots = [one for one in _stock(run, "batch") if one[2]]
    if not lots:
        raise _NotApplicable("账套挑不到有批号的库存")
    lot = lots[0]
    more = next((one[2] for one in lots if one[:2] == lot[:2] and one[2] != lot[2]), "")
    doc = _Limit(run, [_line(lot)])
    text = doc.refused("批次存货不给批号", 1)
    doc.level(0)
    _expect(_outs(run, first := doc.issue(1, lot=lot[2])[0])[0][4] == lot[2], "材料出库单应带批号")
    _expect(int(doc.rows()[0][0]) != doc.lines[0], "写入批号后来源行主键应改变")
    if more:
        _audit(run, first)
        doc.lines = [int(row[0]) for row in doc.rows()]
        _expect(_outs(run, doc.issue(1, lot=more)[0])[0][4] == more, "第二轮应带另一个批号")
        doc.level(2)
    return text


def _batch_aux(run: _Run, made: Made) -> tuple[str, str]:
    text = _batch(run)
    wh, template, _lot = _stock(run)[0]
    inv, unit = _aux_child(run, made, template)
    _stock_in(run, wh, inv, 23.45678, cassunit=unit)
    aux = _Limit(run, [_line((wh, inv, ""), iplanquantity=23.45678, cassunit=unit)])
    row = _outs(run, aux.issue(4.691356)[0])[0]
    _expect((_dec(row[2]), row[3], _dec(row[9])) == (Decimal("4.6914"), "1", Decimal(2)), f"件数应按换算率：{row}")
    return "PASS", text


def _project_mo(run: _Run) -> tuple[str, str]:
    item = _stock(run)[0]
    want = _projects(run).first
    doc = _Limit(run, [_line(item)], {"citem_class": want["citem_class"], "ccodeobject": want["citemcode"]})
    row = _outs(run, doc.issue(1)[0])[0]
    _expect(row[5:7] == [want["citem_class"], want["citemcode"]], f"项目应带到材料出库单：{row}")
    parts = run.pick(two_orders_sql(), 5)
    if parts is None:
        raise _NotApplicable("账套挑不到可领料的生产订单")
    order, alloc, wh = parts[0], parts[1], parts[4]
    inv, code, product = run.cell(sql.alloc_sql(alloc)).split("|")
    base = _dec(run.cell(issued_sql((alloc,))))
    head = {"cpspcode": product, "cmpid": code, "iproorderid": int(order)}
    made = _Limit(run, [_line((wh, inv, ""), impoids=int(alloc))], head)
    out = made.issue(1)[0]
    _expect(_outs(run, out)[0][7] == alloc, "材料出库行应带子件")
    _expect(_dec(run.cell(issued_sql((alloc,)))) == base + 1, "子件已领数量应加 1")
    run.ok(_DELETE, _delete(out), "撤回")
    _expect(_dec(run.cell(issued_sql((alloc,)))) == base, "撤回后子件已领数量应复原")
    return "PASS", "项目、生产订单子件带到材料出库单，已领数量随生成、撤回变化"


def _pinned(run: _Run, item: Item, pos: str) -> tuple[_Limit, int]:
    """领 2 个并给材料出库单指定货位。"""
    doc = _Limit(run, [_line(item)])
    out = doc.issue(2)[0]
    line = int(_outs(run, out)[0][10])
    run.ok(_UPDATE, {"type": _OUT, "id": out, "lines": [{"op": "update", "line_id": line, "positions": [{"cposcode": pos, "iquantity": 2}]}]}, "指定货位")
    return doc, out


def _bin(run: _Run) -> tuple[str, str]:
    wh, pos = run.pick(sql.position_sql(), 2) or ("", "")
    if not wh:
        raise _NotApplicable("账套没有货位仓库")
    inv = _stock(run)[0][1]
    _stock_in(run, wh, inv, 10, cposition=pos)
    item = (wh, inv, "")
    level = run.cell(sql.position_qty_sql(wh, inv, pos))
    doc, out = _pinned(run, item, pos)
    _locked(run, out)
    run.ok(_DELETE, _delete(out), "有货位时撤回")
    doc.level(0)
    _expect(run.cell(sql.position_qty_sql(wh, inv, pos)) == level, "撤回后货位存量应退回")
    run.settle(1)
    _pinned(run, item, pos)
    run.settle(1)
    _expect(run.cell(sql.position_qty_sql(wh, inv, pos)) == level, "删除限额领料单后货位存量应退回")
    bare = _Limit(run, [_line(item)]).issue(1)[0]
    text = _conflict(run, _VERIFY, {"type": _OUT, "id": bare, "action": "verify"}, "没有货位时审核")
    run.settle(1)
    doc, out = _pinned(run, item, pos)
    _audit(run, out)
    doc.level(2)
    return "PASS", "指定货位后可以审核；有货位时撤回、删除都退回货位存量；" + text


def _serial_out(site: _Site) -> tuple[_Limit, int, list[str]]:
    """领 2 件并给材料出库单录序列号。"""
    run, sns = site.run, site.stock[:2]
    doc = _Limit(run, [_line((site.wh, site.inv, ""))])
    out = doc.issue(2)[0]
    line = int(_outs(run, out)[0][10])
    run.ok(_UPDATE, {"type": _OUT, "id": out, "lines": [{"op": "update", "line_id": line, "serials": sns}]}, "录序列号")
    site.states(sns, _SN_OUT, "录序列号后")
    return doc, out, sns


def _serial_withdraw(site: _Site) -> None:
    doc, out, sns = _serial_out(site)
    site.run.ok(_DELETE, _delete(out), "有序列号时撤回")
    doc.level(0)
    site.states(sns, _SN_STOCK, "撤回后")


def _serial_delete(site: _Site) -> None:
    sns = _serial_out(site)[2]
    site.run.settle(1)
    site.states(sns, _SN_STOCK, "删除限额领料单后")


def _serial_verify(site: _Site) -> None:
    doc, out, _sns = _serial_out(site)
    _audit(site.run, out)
    doc.level(2)


_SERIAL_STEPS = (("撤回", _serial_withdraw), ("连同限额领料单删除", _serial_delete), ("审核", _serial_verify))


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    return lambda env, spec, _step: _guard(env, spec, body)


def _made_op(body: Callable[[_Run, Made], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    return lambda env, spec, _step: made_guard(env, spec, body)


_CASES = (
    ("limit-issue-round", "限额领料两轮：未审核不能再领，审核后下一轮自动结束上一轮", _round, False),
    ("limit-issue-split", "限额领料按仓库和指定字段分成多张材料出库单", _split, False),
    ("limit-issue-over", "限额领料超过计划：按 ST.bOverMatchOut 与存货的出库超额上限判断", _over, True),
    ("limit-issue-withdraw", "撤回刚生成的限额领料：累计数量退回后可以再领", _withdraw, False),
    ("limit-issue-red", "限额领料退料（负数）：累计减少，不能超过已领", _red, False),
    ("limit-issue-project-mo", "限额领料带项目和生产订单子件", _project_mo, False),
    ("limit-issue-bin", "货位仓库的限额领料：指定货位后审核，有货位时撤回、删除", _bin, False),
)
_MADE_CASES = (
    ("limit-issue-batch-aux", "限额领料的批号和辅计量件数", _batch_aux, False),
    ("limit-issue-serial", "限额领料的序列号：撤回、删除、审核", lambda run, made: serials_site(run, made, _SERIAL_STEPS), False),
)
_TAGS = frozenset(("new:limit_issue", "w:limit_issue", "new:material_out", "w:material_out", "stock"))
LIMIT_ISSUE_GEN_OPS = {name.replace("-", "_"): _op(body) for name, _title, body, _alone in _CASES}
LIMIT_ISSUE_GEN_OPS |= {name.replace("-", "_"): _made_op(body) for name, _title, body, _alone in _MADE_CASES}


def limit_issue_gen_cases() -> list[CaseSpec]:
    routes = (_CREATE, _GEN, _UPDATE, _VERIFY, _DELETE)
    rows = []
    for name, title, _body, alone in _CASES + _MADE_CASES:
        tags = _TAGS | {"opt:bOverMatchOut"} if alone else _TAGS | ({"w:production_order"} if name.endswith("-mo") else set())
        if name in ("limit-issue-batch-aux", "limit-issue-serial"):
            tags = tags | {"arc:inventory"}
        step = Step("custom", _GEN, sql_name=name.replace("-", "_"), id_from="none")
        rows.append(CaseSpec(name, title, (), (step,), True, optional=True, data=(MATERIAL_OUT_RD,), tags=tags,
                             routes=routes, exclusive=alone))
    return rows
