"""到货单、采购退货单、到货拒收单的件数、自由项与多来源用例，全程自建自删。

purchase-aux-chain：自建浮动换算计量单位组、存货（自由项 1 有档案值时启用，U8 入库时核对档案值）→ 采购订单 10（件数 4）→ 参照生成到货单 6（件数按订单行折算）→ 审核
  → 参照到货单入库 4（U8 只许退已入库的数量和件数）→ 参照到货单生成退货单 2（折算件数）→ 修改减为 1 → 删除 → 参照到货单生成拒收单 1（给件数 0.5）→ 删除 → 参照订单生成退货单 3
  （给件数 1）→ 删除。每步核对单据行的件数、换算率、单位、自由项和来源的累计数量、件数，删除后归零。
purchase-aux-free：同样的存货，无来源采购退货单（给单位、件数、自由项）；账套不要求普通业务必有订单时另做无来源到货单。
purchase-aux-rounding：换算率 3 的固定、浮动换算存货各一种，到货、退货的新增、修改、删除和拒收，件数除不尽；核对 U8 舍入后的累计件数。
purchase-qty-rounding：到货、退货、拒收数量的小数位多于账套的数量小数位：新增、修改、删除都能保存；来源的累计数，到货、退货是舍入后的数，拒收是原数。
purchase-red-multi-source：三张采购订单各生成一张到货单并入库一部分 → 采购退货单参照两张到货单 → 修改新增第三张到货单的行 → 删除；
  参照两张订单 → 删除；到货拒收单参照两张到货单 → 删除。每步核对 source_ids 和各来源累计数，删除后归零。
步骤 kind 为 "custom"，sql_name 是操作名（PU_AUX_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable
from datetime import datetime
from decimal import ROUND_HALF_UP, Decimal

from co.e2e.casespec import pu_aux_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_arrival_in import _seed
from co.e2e.casespec.pu_multi_source import _expect, _made
from co.e2e.casespec.pu_settle_manual import _made_verified, _order, _Seed
from co.e2e.casespec.pu_settle_manual_sql import arrival_line_sql
from co.e2e.casespec.stock_plus import _dec, _guard, _Run

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_ARC_CREATE = "/v1/archives/create"
_ARC_DELETE = "/v1/archives/delete"
_FREE = "DEMO-A"
_ZERO = ("0",) * q.PO_SUM_COLS


def _archive(run: _Run, archive: str, code: str, fields: dict, template: str = "") -> None:
    extra = {"template": template} if template else {}
    run.ok(_ARC_CREATE, {"archive": archive, "code": code, "fields": fields, **extra}, f"新增档案 {archive}")
    run.undo.append((_ARC_DELETE, {"archive": archive, "code": code}, "删除档案 " + archive))


def _unit_item(run: _Run, seed: _Seed, kind: int, rate: int, free: bool = False) -> tuple[_Seed, str]:
    """换算组（kind：1 固定，2 浮动；主、辅计量单位）和按挑出的存货为模板的新存货，free 启用自由项 1；返回换了存货的 _Seed 和辅计量单位。"""
    stamp = datetime.now().strftime("%m%d%H%M%S")
    group, main, aux, inv = "ZG" + stamp, "ZM" + stamp, "ZA" + stamp, "ZI" + stamp
    _archive(run, "unit_group", group, {"name": "CO回归组" + stamp, "type": kind})
    _archive(run, "unit", main, {"name": "CO主" + stamp, "group_code": group})
    _archive(run, "unit", aux, {"name": "CO辅" + stamp, "group_code": group, "changerate": rate})
    fields = {"name": "CO回归存货" + stamp, "unitgroup_code": group, "unitgroup_type": kind, "main_measure": main, "cshopunit": main}
    fields |= dict.fromkeys(("puunit_code", "saunit_code", "stunit_code", "caunit_code"), aux)
    _archive(run, "inventory", inv, dict(fields, **({"free_item1": 1} if free else {})), seed.inv)
    return _Seed([seed.wh, seed.ven, seed.dep, inv, seed.ptype], seed.havepo), aux


def _text(value: str) -> str:
    return format(_dec(value).normalize(), "f")


def _sums(run: _Run, query: str, count: int) -> tuple[str, ...]:
    parts = run.pick(query, count)
    _expect(parts is not None, "回读不到来源行的累计数")
    return tuple(_text(part) for part in parts or [])


def _want_po(run: _Run, line: int, want: tuple[str, ...], when: str) -> None:
    """累计到货数量、件数，到货数量、件数，累计退货数量、件数。"""
    got = _sums(run, q.po_sums_sql(line), q.PO_SUM_COLS)
    _expect(got == want, f"{when}订单行累计数应为 {'|'.join(want)}，实际 {'|'.join(got)}")


def _want_arr(run: _Run, line: int, want: tuple[str, ...], when: str) -> None:
    """累计退货数量、件数，累计拒收数量、件数。"""
    got = _sums(run, q.arr_sums_sql(line), q.ARR_SUM_COLS)
    _expect(got == want, f"{when}到货行累计数应为 {'|'.join(want)}，实际 {'|'.join(got)}")


def _want_row(run: _Run, query: str, want: tuple[str, ...], when: str) -> int:
    """want：数量、件数、换算率、单位、自由项（没有写 -）；返回行主键。"""
    parts = run.pick(query, q.ROW_COLS)
    _expect(parts is not None, when + "：回读不到单据行")
    line, *numbers, unit, free = parts or ["0"] * q.ROW_COLS
    got = (*(_text(one) for one in numbers), unit, free)
    _expect(got == want, f"{when}：数量|件数|换算率|单位|自由项 = {'|'.join(got)}，应为 {'|'.join(want)}")
    return int(line)


def _gen(run: _Run, kind: str, source: tuple[str, int, int], qty: float, wh: str, **more: object) -> int:
    source_type, doc, line = source
    body = {"type": kind, "source_type": source_type, "id": doc, "head": {"cWhCode": wh},
            "lines": [{"source_line_id": line, "quantity": qty, **more}]}
    made = run.made(_GEN, body, f"参照{source_type}生成{kind}")
    run.drop(kind, made)
    return made


def _stock(run: _Run, arr: int, line: int, qty: float, wh: str) -> None:
    """参照到货单入库：U8 保存参照到货单的退货单时，累计退货不能大于已入库的数量和件数。"""
    _gen(run, "purchase_in", ("arrival", arr, line), qty, wh)


def _chain_body(run: _Run) -> tuple[str, str]:
    free = run.cell(q.free_value_sql())
    seed, aux = _unit_item(run, _seed(run), 2, 5, bool(free))
    tail = (aux, free or "-")
    po, line = _order(run, seed, 10, line_more={"cUnitID": aux, "iNum": 4, **({"cFree1": free} if free else {})})
    arr = _gen(run, "arrival", ("purchase_order", po, line), 6, seed.wh)
    arr_line = _want_row(run, q.row_sql(arr, "iPOsID", line), ("6", "2.4", "2.5", *tail), "到货单")
    arrived = ("6", "2.4", "6", "2.4", "0", "0")
    _want_po(run, line, arrived, "生成到货单后")
    run.ok("/v1/vouchers/verify", {"type": "arrival", "id": arr, "action": "verify"}, "审核到货单")
    run.unverify("arrival", arr)
    _stock(run, arr, arr_line, 4, seed.wh)

    ret = _gen(run, "purchase_return", ("arrival", arr, arr_line), 2, seed.wh)
    ret_line = _want_row(run, q.row_sql(ret, "iCorId", arr_line), ("-2", "-0.8", "2.5", *tail), "退货单")
    _want_arr(run, arr_line, ("2", "0.8", "0", "0"), "生成退货单后")
    _want_po(run, line, ("4", "1.6", "6", "2.4", "2", "0.8"), "生成退货单后")
    run.ok(_UPDATE, {"type": "purchase_return", "id": ret, "lines": [{"op": "update", "line_id": ret_line, "iquantity": 1}]}, "修改退货单")
    _want_arr(run, arr_line, ("1", "0.4", "0", "0"), "修改退货单后")
    _want_po(run, line, ("5", "2", "6", "2.4", "1", "0.4"), "修改退货单后")
    run.settle(1)
    _want_arr(run, arr_line, _ZERO[: q.ARR_SUM_COLS], "删除退货单后")
    _want_po(run, line, arrived, "删除退货单后")

    rej = _gen(run, "arrival_reject", ("arrival", arr, arr_line), 1, seed.wh, inum=0.5)
    _want_row(run, q.row_sql(rej, "iCorId", arr_line), ("-1", "-0.5", "2", *tail), "拒收单")
    _want_arr(run, arr_line, ("0", "0", "1", "0.5"), "生成拒收单后")
    run.settle(1)
    _want_arr(run, arr_line, _ZERO[: q.ARR_SUM_COLS], "删除拒收单后")

    back = _gen(run, "purchase_return", ("purchase_order", po, line), 3, seed.wh, inum=1)
    _want_row(run, q.row_sql(back, "iPOsID", line), ("-3", "-1", "3", *tail), "参照订单的退货单")
    _want_po(run, line, ("3", "1.4", "6", "2.4", "3", "1"), "参照订单退货后")
    run.settle(1)
    _want_po(run, line, arrived, "删除参照订单的退货单后")
    run.settle(3)
    _want_po(run, line, _ZERO, "删除到货单后")
    note = "" if free else "（自由项 1 没有档案值，只核对件数）"
    return "PASS", f"到货单 {arr}、退货单 {ret}/{back}、拒收单 {rej}：件数、换算率、自由项和来源累计件数相符，删除后归零{note}"


def _near(run: _Run, line: int, want: tuple[str, ...], when: str) -> None:
    """订单行累计数与 want 的差不超过 6 个件数末位：U8 逐行舍入，修改、删除后留下零头。"""
    step = _dec("1").scaleb(-int(run.cell(q.num_digits_sql()) or 6))
    got = _sums(run, q.po_sums_sql(line), q.PO_SUM_COLS)
    ok = all(abs(_dec(one) - _dec(two)) <= 6 * step for one, two in zip(got, want, strict=True))
    _expect(ok, f"{when}订单行累计数应约为 {'|'.join(want)}，实际 {'|'.join(got)}")


def _rounding_body(run: _Run) -> tuple[str, str]:
    base = _seed(run)
    for kind, more in ((1, {}), (2, {"iNum": 3})):
        seed, aux = _unit_item(run, base, kind, 3)
        num = _dec("7") / 3 if kind == 1 else _dec("3")
        per = num / 7
        po, line = _order(run, seed, 7, line_more={"cUnitID": aux, **more})
        arr = _gen(run, "arrival", ("purchase_order", po, line), 5, seed.wh)
        run.ok("/v1/vouchers/verify", {"type": "arrival", "id": arr, "action": "verify"}, "审核到货单")
        run.unverify("arrival", arr)
        arr_line = int(run.cell(arrival_line_sql(arr)) or 0)
        # 入库件数除得尽（浮动 1.5），否则现存量留下零头，U8 不许删除存货档案。
        _stock(run, arr, arr_line, 3.5, seed.wh)
        ret = _gen(run, "purchase_return", ("arrival", arr, arr_line), 2, seed.wh)
        ret_line = int(run.cell(arrival_line_sql(ret)) or 0)
        run.ok(_UPDATE, {"type": "purchase_return", "id": ret, "lines": [{"op": "update", "line_id": ret_line, "iquantity": 1}]}, "修改退货单")
        more_arr = _gen(run, "arrival", ("purchase_order", po, line), 2, seed.wh)
        more_line = int(run.cell(arrival_line_sql(more_arr)) or 0)
        run.ok(_UPDATE, {"type": "arrival", "id": more_arr, "lines": [{"op": "update", "line_id": more_line, "iquantity": 1}]}, "修改到货单")
        _near(run, line, ("5", str(5 * per), "6", str(6 * per), "1", str(per)), "件数除不尽时")
        run.settle(2)
        # 两张拒收各除不尽：固定换算的累计拒收件数由累计数量重算，不等于两行件数之和。
        _gen(run, "arrival_reject", ("arrival", arr, arr_line), 0.5, seed.wh)
        _gen(run, "arrival_reject", ("arrival", arr, arr_line), 0.5, seed.wh)
        run.settle(2)
        rej = _gen(run, "arrival_reject", ("arrival", arr, arr_line), 1.4, seed.wh)
        rej_line = int(run.cell(arrival_line_sql(rej)) or 0)
        run.ok(_UPDATE, {"type": "arrival_reject", "id": rej, "lines": [{"op": "update", "line_id": rej_line, "iquantity": 1}]}, "修改拒收单")
        run.settle(4)
        _near(run, line, _ZERO, "全部删除后")
    return "PASS", "固定、浮动换算的件数除不尽时，到货、退货、拒收的新增、修改、删除都能保存，累计件数相符"


def _qty_edits(run: _Run, kind: str, doc: int, numbers: list[Decimal], check: Callable[[Decimal, str], None]) -> None:
    """依次把唯一一行改成 numbers 里的数量，每次改后核对累计数。"""
    line = int(run.cell(arrival_line_sql(doc)) or 0)
    for number in numbers:
        run.ok(_UPDATE, {"type": kind, "id": doc, "lines": [{"op": "update", "line_id": line, "iquantity": float(number)}]}, f"{kind} 数量改为 {number}")
        check(number, f"{kind} 改为 {number} 后")


# 数量舍入用例的订单数量、到货数量、入库数量：各种数量小数位下的试验数（舍入后最大 4）都不超过剩余可退、可拒收数量。
QTY_ORDER, QTY_ARRIVED, QTY_STOCKED = 20, 10, 5


def qty_plan(digits: int) -> dict[str, list[Decimal]]:
    """账套数量小数位为 digits 时各类单据依次使用的数量，第一个用于生单。"""
    unit = _dec("1").scaleb(-digits)
    first = _dec("1.111111")
    # low → half：差额不到半个末位，新数舍入后进一位；wide 分得出四舍五入和取偶。U8 删除时按 6 位减回：
    # 到货的最后一个数舍入后变大，删除后留下零头，下一张到货单从零头算起；退货的最后一个数不留零头，否则 U8 不许删除入库单。
    low, half, wide = (1 + unit * _dec(tail) for tail in ("0.4", "0.5", "2.5"))
    # 拒收单只能减量：从大到小排。
    return {"arrival": [first, low, half, _dec("1.222222"), wide], "purchase_return": [first, low, half, wide, _dec("1")],
            "arrival_reject": [wide, half, low, half - unit]}


def _qty_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    digits = int(run.cell(q.qty_digits_sql()) or 6)
    if digits > 5:
        return "N/A", f"账套数量小数位已是 {digits}，没有更长的数量可试"
    unit = _dec("1").scaleb(-digits)
    plan = qty_plan(digits)

    def rounded(number: Decimal) -> Decimal:
        return number.quantize(unit, ROUND_HALF_UP)

    po, line = _order(run, seed, QTY_ORDER)

    def arrived(number: Decimal, when: str) -> None:
        want = _text(str(rounded(number)))
        _want_po(run, line, (want, "0", want, "0", "0", "0"), when)

    first, *edits = plan["arrival"]
    odd = _gen(run, "arrival", ("purchase_order", po, line), float(first), seed.wh)
    arrived(first, "生成到货单后")
    _qty_edits(run, "arrival", odd, edits, arrived)
    run.settle(1)

    arr = _gen(run, "arrival", ("purchase_order", po, line), QTY_ARRIVED, seed.wh)
    run.ok("/v1/vouchers/verify", {"type": "arrival", "id": arr, "action": "verify"}, "审核到货单")
    run.unverify("arrival", arr)
    arr_line = int(run.cell(arrival_line_sql(arr)) or 0)
    _stock(run, arr, arr_line, QTY_STOCKED, seed.wh)
    start = _dec(_sums(run, q.po_sums_sql(line), q.PO_SUM_COLS)[0])
    for kind, at in (("purchase_return", 0), ("arrival_reject", 2)):

        def taken(number: Decimal, when: str, at: int = at, exact: bool = kind == "arrival_reject") -> None:
            back = number if exact else rounded(number)
            got = _sums(run, q.arr_sums_sql(arr_line), q.ARR_SUM_COLS)[at]
            left = _sums(run, q.po_sums_sql(line), q.PO_SUM_COLS)[0]
            _expect(_dec(got) == back and _dec(left) == start - back, f"{when}到货行累计应为 {back}、订单行累计到货应为 {start - back}，实际 {got}、{left}")

        first, *edits = plan[kind]
        doc = _gen(run, kind, ("arrival", arr, arr_line), float(first), seed.wh)
        taken(first, f"生成 {kind} 后")
        _qty_edits(run, kind, doc, edits, taken)
        run.settle(1)
        start = _dec(_sums(run, q.po_sums_sql(line), q.PO_SUM_COLS)[0])
    return "PASS", f"账套数量小数位 {digits}：到货、退货、拒收的数量小数位更多时，新增、修改、删除都能保存；到货、退货按舍入后的数回写，拒收按原数回写"


def _free_body(run: _Run) -> tuple[str, str]:
    seed, aux = _unit_item(run, _seed(run), 2, 5, True)
    kinds = ("purchase_return",) if seed.havepo else ("purchase_return", "arrival")
    for kind in kinds:
        head = {"cVenCode": seed.ven, "cDepCode": seed.dep, "cPTCode": seed.ptype, "dDate": run.env.today}
        line = {"cWhCode": seed.wh, "cInvCode": seed.inv, "iQuantity": 5, "iNum": 2, "cUnitID": aux, "cFree1": _FREE, "iOriCost": 1}
        doc = run.made(_CREATE, {"type": kind, "head": head, "lines": [line]}, "无来源新增" + kind)
        run.drop(kind, doc)
        sign = "-" if kind == "purchase_return" else ""
        _want_row(run, q.first_row_sql(doc), (sign + "5", sign + "2", "2.5", aux, _FREE), "无来源" + kind)
        run.settle(1)
    return "PASS", "、".join(kinds) + " 无来源新增：单位、件数、换算率、自由项相符，已删除"


def _red_multi(run: _Run, kind: str, source: str, wh: str, parts: list[tuple[int, int]]) -> int:
    rows = [{"id": doc, "lines": [{"source_line_id": line, "quantity": at + 1}]} for at, (doc, line) in enumerate(parts)]
    body = {"type": kind, "source_type": source, "head": {"cWhCode": wh}, "sources": rows}
    return _made(run, body, f"参照{len(parts)}张{source}生成{kind}")


def _want_each(run: _Run, arrs: list[tuple[int, int]], at: int, want: list[str], when: str) -> None:
    """各到货行的一项累计数（at：0 退货数量，2 拒收数量）。"""
    got = [_sums(run, q.arr_sums_sql(line), q.ARR_SUM_COLS)[at] for _, line in arrs]
    _expect(got == want, f"{when}到货行累计数应为 {want}，实际 {got}")


def _multi_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    orders = [_order(run, seed, 5) for _ in range(3)]
    arrs = []
    for po, line in orders:
        body = {"type": "arrival", "id": po, "head": {"cWhCode": seed.wh}, "lines": [{"source_line_id": line, "quantity": 5}]}
        arr = _made_verified(run, _GEN, body, "参照采购订单生成到货单")
        arrs.append((arr, int(run.cell(arrival_line_sql(arr)) or 0)))
        _stock(run, *arrs[-1], 2, seed.wh)
    ret = _red_multi(run, "purchase_return", "arrival", seed.wh, arrs[:2])
    _want_each(run, arrs, 0, ["1", "2", "0"], "参照两张到货单退货后")
    _want_po(run, orders[1][1], ("3", "0", "5", "0", "2", "0"), "参照两张到货单退货后第二张")
    add = {"op": "add", "source_line_id": arrs[2][1], "iquantity": 1}
    run.ok(_UPDATE, {"type": "purchase_return", "id": ret, "lines": [add]}, "退货单新增第三张到货单的行")
    _want_each(run, arrs, 0, ["1", "2", "1"], "新增行后")
    run.settle(1)
    _want_each(run, arrs, 0, ["0", "0", "0"], "删除退货单后")
    back = _red_multi(run, "purchase_return", "purchase_order", seed.wh, orders[:2])
    _want_po(run, orders[0][1], ("4", "0", "5", "0", "1", "0"), "参照两张订单退货后第一张")
    _want_po(run, orders[1][1], ("3", "0", "5", "0", "2", "0"), "参照两张订单退货后第二张")
    run.settle(1)
    _want_po(run, orders[1][1], ("5", "0", "5", "0", "0", "0"), "删除参照订单的退货单后")
    rej = _red_multi(run, "arrival_reject", "arrival", seed.wh, arrs[:2])
    _want_each(run, arrs, 2, ["1", "2", "0"], "参照两张到货单拒收后")
    _want_po(run, orders[1][1], ("3", "0", "5", "0", "0", "0"), "参照两张到货单拒收后第二张")
    run.settle(1)
    _want_each(run, arrs, 2, ["0", "0", "0"], "删除拒收单后")
    _want_po(run, orders[1][1], ("5", "0", "5", "0", "0", "0"), "删除拒收单后第二张")
    return "PASS", f"退货单 {ret}、{back}，拒收单 {rej} 各参照两张来源，累计数相符，删除后归零"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_case(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_case


PU_AUX_OPS = {"pu_aux_chain": _op(_chain_body), "pu_aux_free": _op(_free_body), "pu_aux_rounding": _op(_rounding_body), "pu_qty_rounding": _op(_qty_body),
              "pu_red_multi": _op(_multi_body)}


def _case(name: str, title: str, op: str, routes: tuple[str, ...]) -> CaseSpec:
    tags = ("new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival", "new:purchase_return", "arc:write")
    step = Step("custom", sql_name=op, id_from="none")
    return CaseSpec(name, title, (), (step,), True, optional=True, tags=frozenset(tags), routes=routes)


def pu_aux_cases() -> list[CaseSpec]:
    delete, verify = "/v1/vouchers/delete", "/v1/vouchers/verify"
    archives = (_ARC_CREATE, _ARC_DELETE)
    return [
        _case("purchase-aux-chain", "浮动换算率、自由项存货：到货、退货、拒收的件数与来源累计件数", "pu_aux_chain",
              (_CREATE, _GEN, _UPDATE, verify, delete, *archives)),
        _case("purchase-aux-free", "浮动换算率、自由项存货：无来源采购退货单、到货单", "pu_aux_free", (_CREATE, delete, *archives)),
        _case("purchase-aux-rounding", "件数除不尽的固定、浮动换算存货：到货、退货、拒收的新增、修改、删除", "pu_aux_rounding",
              (_CREATE, _GEN, _UPDATE, verify, delete, *archives)),
        _case("purchase-qty-rounding", "数量的小数位多于账套设置：到货、退货、拒收的新增、修改、删除", "pu_qty_rounding", (_CREATE, _GEN, _UPDATE, verify, delete)),
        _case("purchase-red-multi-source", "采购退货单参照多张到货单或订单、到货拒收单参照多张到货单", "pu_red_multi",
              (_CREATE, _GEN, _UPDATE, verify, delete)),
    ]
