"""采购入库单、到货单参照多张来源单据（vouchers/generate 的 sources）的用例，全程自建自删。

purchase-in-multi-order：3 张采购订单（甲、乙、丙）→ 参照甲 1、乙 2 预演采购入库（累计数不变）→ 生成 → 表头订单号是甲、每行各指自己的
  订单、累计入库 1 / 2 → 修改新增参照丙的行 → 审核、弃审、删除，累计数归零；同样走到货单（表头 cpocode 是甲、累计到货）。另一家供应商的
  订单不能合单（409，field 为 sources.1）；没有另一家供应商时不查这一项。
purchase-in-multi-arrival：2 张订单各生成一张到货单 → 参照两张到货单生成采购入库（表头到货单号、主键、订单号留空，每行各指自己的
  到货行）→ 审核、弃审、删除，累计数归零 → 参照一张生成、修改新增另一张的行（表头改为留空）→ 删除
  → 一张到货单含两张订单的行，先入第一张订单的行、再修改新增第二张订单的行，表头订单号改为留空 → 删除。
purchase-in-multi-check：账套里两张可入库的来料检验单 → 各入 1 个，每行指向自己的检验单、检验单累计入库加 1 → 删除后还原；
  挑不到记 N/A。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec import pu_multi_source_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_arrival_in import _seed
from co.e2e.casespec.pu_settle_manual import _gen_body, _made_verified, _order, _Seed
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run

_GEN = "/v1/vouchers/generate"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
# 一张来源：（单据 id，行 id，数量）。
_Part = tuple[int, int, int]


def _expect(ok: bool, message: str) -> None:
    if not ok:
        raise _Fail(message)


def _multi_body(kind: str, source: str, wh: str, parts: list[_Part]) -> dict:
    rows = [{"id": doc, "lines": [{"source_line_id": line, "quantity": qty}]} for doc, line, qty in parts]
    return {"type": kind, "source_type": source, "head": {"cWhCode": wh}, "sources": rows}


def _made(run: _Run, body: dict, what: str) -> int:
    payload = run.ok(_GEN, body, what)
    doc = payload.get("id")
    if type(doc) is not int or doc <= 0:
        raise _Fail(what + "：响应没有新单据 id")
    run.drop(body["type"], doc)
    want = [one["id"] for one in body["sources"]]
    _expect(payload.get("source_ids") == want and payload.get("source_id") == want[0],
            f"{what}：source_ids 是 {payload.get('source_ids')}，应为 {want}")
    return doc


def _sums(run: _Run, line: int, kind: str) -> str:
    parts = run.pick(q.po_sums_sql(line), 2)
    _expect(parts is not None, f"回读不到订单行 {line}")
    return str(_dec((parts or ["", ""])[0 if kind == "arrival" else 1]).normalize())


def _want_sums(run: _Run, kind: str, lines: list[int], want: list[str], when: str) -> None:
    got = [_sums(run, line, kind) for line in lines]
    _expect(got == want, f"{when}订单行累计数应为 {want}，实际 {got}")


def _row(run: _Run, kind: str, doc: int, line: int, qty: int) -> int:
    """指向该订单行的恰好一行、数量对、订单号是自己的订单；返回到货行 id（没有为 0）。"""
    query = q.arr_row_sql if kind == "arrival" else q.rd_row_sql
    parts = run.pick(query(doc, line), q.LINE_COLS)
    _expect(parts is not None, f"回读不到单据 {doc}")
    count, total, order, arr = parts or ["", "", "", "0"]
    got = (count, str(_dec(total).normalize()), order)
    _expect(got == ("1", str(qty), "same"), f"{kind} {doc} 订单行 {line}：行数|数量|订单号 = {'|'.join(got)}")
    return int(arr)


def _rd_head(run: _Run, doc: int, order: int, want: tuple[str, str, str, str]) -> None:
    got = tuple(run.pick(q.rd_head_sql(doc, order), q.HEAD_COLS) or ())
    _expect(got == want, f"入库单 {doc} 表头 订单号|到货单号|到货单主键|检验单号 = {'|'.join(got)}，应为 {'|'.join(want)}")


def _add(run: _Run, kind: str, doc: int, line: int) -> None:
    body = {"type": kind, "id": doc, "lines": [{"op": "add", "source_line_id": line, "iquantity": 1}]}
    run.ok(_UPDATE, body, f"{kind} 修改新增另一张来源的行")


def _by_orders(run: _Run, kind: str, seed: _Seed, orders: list[tuple[int, int]]) -> int:
    lines = [line for _, line in orders]
    body = _multi_body(kind, "purchase_order", seed.wh, [(*orders[0], 1), (*orders[1], 2)])
    run.ok(_GEN, dict(body, dry_run=True), f"预演参照两张订单生成 {kind}")
    _want_sums(run, kind, lines, ["0", "0", "0"], "预演后")
    doc = _made(run, body, f"参照两张订单生成 {kind}")
    if kind == "arrival":
        state = run.cell(q.arr_head_sql(doc, orders[0][0]))
        _expect(state == "same", f"到货单 {doc} 表头订单号应是第一张来源，实际 {state}")
    else:
        _rd_head(run, doc, orders[0][0], ("same", "-", "-", "-"))
    _row(run, kind, doc, lines[0], 1)
    _row(run, kind, doc, lines[1], 2)
    _want_sums(run, kind, lines, ["1", "2", "0"], "生成后")
    _add(run, kind, doc, lines[2])
    _row(run, kind, doc, lines[2], 1)
    _want_sums(run, kind, lines, ["1", "2", "1"], "新增行后")
    run.ok(_VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + kind)
    run.unverify(kind, doc)
    run.settle(2)  # 弃审、删除
    _want_sums(run, kind, lines, ["0", "0", "0"], "删除后")
    return doc


def _refuse_vendor(run: _Run, seed: _Seed, order: tuple[int, int]) -> str:
    other = run.cell(q.other_vendor_sql(seed.ven))
    if not other:
        return "没有另一家供应商，未查合单条件"
    parts = [seed.wh, other, seed.dep, seed.inv, seed.ptype]
    foreign = _order(run, _Seed(parts, seed.havepo), 1)
    for kind in ("purchase_in", "arrival"):
        body = _multi_body(kind, "purchase_order", seed.wh, [(*order, 1), (*foreign, 1)])
        status, payload = run.send(_GEN, body)
        got = (status, payload.get("code"), payload.get("field"))
        _expect(got == (409, "state_mismatch", "sources.1") and "供应商" in str(payload.get("message")),
                f"{kind} 供应商不同应 409，实际 {got} {payload.get('message')}")
    return "供应商不同 409"


def _order_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    orders = [_order(run, seed, 3) for _ in range(3)]
    pin = _by_orders(run, "purchase_in", seed, orders)
    arr = _by_orders(run, "arrival", seed, orders)
    refused = _refuse_vendor(run, seed, orders[0])
    return "PASS", f"入库单 {pin}、到货单 {arr} 参照两张订单并新增第三张的行，累计数回写与归零；{refused}"


def _arrivals(run: _Run, seed: _Seed) -> tuple[list[tuple[int, int]], list[_Part]]:
    orders = [_order(run, seed, 2) for _ in range(2)]
    parts: list[_Part] = []
    for order, line in orders:
        arr = _made_verified(run, _GEN, _gen_body("arrival", order, line, 2, {"cWhCode": seed.wh}), "参照采购订单生成到货单")
        parts.append((arr, _row(run, "arrival", arr, line, 2), 1))
    return orders, parts


def _check_arrival_rows(run: _Run, doc: int, orders: list[tuple[int, int]], parts: list[_Part]) -> None:
    _rd_head(run, doc, orders[0][0], ("none", "-", "-", "-"))
    for (_, line), (_, arr_line, qty) in zip(orders, parts, strict=True):
        got = _row(run, "purchase_in", doc, line, qty)
        _expect(got == arr_line, f"入库单 {doc} 的到货行是 {got}，应为 {arr_line}")


def _arrival_body(run: _Run) -> tuple[str, str]:
    seed = _seed(run)
    orders, parts = _arrivals(run, seed)
    pin = _made(run, _multi_body("purchase_in", "arrival", seed.wh, parts), "参照两张到货单生成采购入库")
    _check_arrival_rows(run, pin, orders, parts)
    run.ok(_VERIFY, {"type": "purchase_in", "id": pin, "action": "verify"}, "审核采购入库单")
    run.unverify("purchase_in", pin)
    run.settle(2)  # 弃审、删除
    first, second = parts
    body = dict(_gen_body("purchase_in", first[0], first[1], 1, {"cWhCode": seed.wh}), source_type="arrival")
    added = run.made(_GEN, body, "参照一张到货单生成采购入库")
    run.drop("purchase_in", added)
    _add(run, "purchase_in", added, second[1])
    _check_arrival_rows(run, added, orders, parts)
    run.settle(1)
    mixed = _mixed_arrival(run, seed)
    return "PASS", f"入库单 {mixed} 跨订单时表头订单号留空；{pin} 参照到货单 {first[0]}、{second[0]}（审核、弃审、删除），{added} 修改新增第二张到货单的行"


def _mixed_arrival(run: _Run, seed: _Seed) -> int:
    """一张到货单含两张订单的行：到货单不变、订单不同，表头到货单号保留、订单号留空。"""
    orders = [_order(run, seed, 2) for _ in range(2)]
    arr = _made(run, _multi_body("arrival", "purchase_order", seed.wh, [(*one, 1) for one in orders]), "参照两张订单生成到货单")
    run.ok(_VERIFY, {"type": "arrival", "id": arr, "action": "verify"}, "审核到货单")
    run.unverify("arrival", arr)
    lines = [_row(run, "arrival", arr, line, 1) for _, line in orders]
    doc = run.made(_GEN, dict(_gen_body("purchase_in", arr, lines[0], 1, {"cWhCode": seed.wh}), source_type="arrival"), "参照到货单第一行生成采购入库")
    run.drop("purchase_in", doc)
    head = run.pick(q.rd_head_sql(doc, orders[0][0]), q.HEAD_COLS) or ["", ""]
    _expect(head[0] == "same" and head[1] != "-", f"入库单 {doc} 表头应带订单号、到货单号，实际 {head}")
    _add(run, "purchase_in", doc, lines[1])
    after = run.pick(q.rd_head_sql(doc, orders[0][0]), q.HEAD_COLS) or ["", ""]
    _expect(after == ["none", *head[1:]], f"入库单 {doc} 跨订单后表头应只清订单号，实际 {after}")
    run.settle(1)
    return doc


def _check_state(run: _Run, doc: int, check: int) -> tuple[str, str]:
    parts = run.pick(q.check_row_sql(doc, check), 2)
    _expect(parts is not None, f"回读不到检验单 {check}")
    rows, total = parts or ["", ""]
    return rows, str(_dec(total).normalize())


def _check_body(run: _Run) -> tuple[str, str]:
    pick = run.pick(q.check_pair_sql(), q.CHECK_COLS)
    if pick is None:
        raise _NotApplicable("账套里没有两张同供应商、可入库的来料检验单")
    checks, lines = [int(pick[0]), int(pick[1])], [int(pick[2]), int(pick[3])]
    before = [_check_state(run, 1, check)[1] for check in checks]
    body = _multi_body("purchase_in", "qm_incoming_check", pick[4], [(check, check, 1) for check in checks])
    pin = _made(run, body, "参照两张来料检验单生成采购入库")
    for at, check in enumerate(checks):
        _row(run, "purchase_in", pin, lines[at], 1)
        want = ("1", str((_dec(before[at]) + 1).normalize()))
        got = _check_state(run, pin, check)
        _expect(got == want, f"检验单 {check}：行数|累计入库 = {'|'.join(got)}，应为 {'|'.join(want)}")
    run.ok(_VERIFY, {"type": "purchase_in", "id": pin, "action": "verify"}, "审核采购入库单")
    run.unverify("purchase_in", pin)
    run.settle(2)  # 弃审、删除
    after = [_check_state(run, 1, check)[1] for check in checks]
    _expect(after == before, f"删除后检验单累计入库应为 {before}，实际 {after}")
    return "PASS", f"入库单 {pin} 参照检验单 {checks[0]}、{checks[1]}，各 1 个，删除后累计入库还原"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_case(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_case


PU_MULTI_OPS = {
    "pu_multi_order": _op(_order_body),
    "pu_multi_arrival": _op(_arrival_body),
    "pu_multi_check": _op(_check_body),
}


def _case(name: str, title: str, op: str, tags: tuple[str, ...]) -> CaseSpec:
    step = Step("custom", sql_name=op, id_from="none")
    routes = (_GEN, _VERIFY, _DELETE) if op == "pu_multi_check" else (_GEN, _UPDATE, _VERIFY, _DELETE)
    return CaseSpec(name, title, (), (step,), True, optional=True, tags=frozenset(tags), routes=routes)


def pu_multi_cases() -> list[CaseSpec]:
    own = ("new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival", "new:purchase_return",
           "new:purchase_in", "w:purchase_in", "stock")
    return [
        _case("purchase-in-multi-order", "采购入库、到货单参照两张采购订单，修改新增第三张订单的行，供应商不同 409",
              "pu_multi_order", own),
        _case("purchase-in-multi-arrival", "采购入库参照两张到货单，修改新增另一张到货单的行", "pu_multi_arrival", own),
        _case("purchase-in-multi-check", "采购入库参照两张来料检验单，累计入库回写与还原", "pu_multi_check",
              ("new:purchase_in", "w:purchase_in", "stock", "w:qm_incoming_check")),
    ]
