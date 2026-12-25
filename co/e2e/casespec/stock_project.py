"""出入库单表体项目与其他入出库红字用例，全程自建自删。

stock-project-cycle：其他入库、其他出库行带项目新增 → 预演、换项目、清空、改别的字段时项目不变 → 审核弃审 → 删除；
  大类或编码缺一、大类不存在、项目不存在、项目已关闭 400。
stock-red-other-cycle：其他入库、其他出库负数量行：新增、改数量、加行、审核、弃审、删除，现存量与货位结存回到原值；
  数量 0、件数或金额与数量符号相反 400。有货位结存时另走一遍货位仓库。
stock-project-sourced：采购入库（参照采购订单、到货单，无来源红字）、材料出库（无来源，参照生产订单）、产成品入库
  （参照产品检验单）、销售出库（参照发货单）的项目新增、修改、清空。挑不到数据的部分略过，全部挑不到记 N/A。
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass
from decimal import Decimal

from co.e2e.account_values import tax_rate
from co.e2e.casespec import purchase_sourced_edit as pse
from co.e2e.casespec import stock_free_edit_sql as free
from co.e2e.casespec import stock_project_sql as q
from co.e2e.casespec.arap_gen_sql import mo_alloc_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.pu_settle_manual import _line_id
from co.e2e.casespec.pu_settle_manual_sql import arrival_line_sql
from co.e2e.casespec.stock_plus import _dec, _dispatch, _Fail, _guard, _NotApplicable, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import bin_split_sql, safe_lot

_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_UPD = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_CLEAR = "/v1/vouchers/position_clear"
_VT = {"purchase_in": "01", "other_in": "08", "other_out": "09", "product_in": "10", "material_out": "11", "sale_out": "32"}
_NONE = {"citem_class": "", "citemcode": ""}


@dataclass(frozen=True)
class Line:
    """回读的一行；project 是「大类|编码」，names 见 lines_sql。"""

    key: int
    inv: str
    qty: Decimal
    num: Decimal
    price: Decimal
    pos: str
    project: str
    names: str


@dataclass(frozen=True)
class Projects:
    first: dict
    second: dict
    closed: dict | None


@dataclass(frozen=True)
class Where:
    """一张其他入出库单的类型、表头、存货和货位（非货位仓库为空）。"""

    kind: str
    head: dict
    inv: str
    pos: str = ""


def _expect(ok: bool, msg: str) -> None:
    if not ok:
        raise _Fail(msg)


def _pair(cls: str, code: str) -> dict:
    return {"citem_class": cls, "citemcode": code}


def _projects(run: _Run) -> Projects:
    """两个未关闭的项目（不同大类优先：第二个用借用存货档案的大类），和一个已关闭的。"""
    found: list[dict] = []
    closed: dict | None = None
    borrowed = ""
    for cell in run.cells(q.project_classes_sql()):
        cls, table = cell.split("|")
        if table == "inventory":
            borrowed = borrowed or cls
            continue
        for item in run.cells(q.projects_sql(table)):
            flag, code = item.split("|")
            if flag == "O":
                found.append(_pair(cls, code))
            elif closed is None:
                closed = _pair(cls, code)
    if borrowed:
        inv = run.pick(free.binned_pick_sql(), 5) or run.pick(free.stock_free_pick_sql(), 8)
        if inv is not None:
            found.insert(1 if found else 0, _pair(borrowed, inv[3] if len(inv) == 5 else inv[5]))
    if len(found) < 2:
        raise _NotApplicable("账套没有两个可用的未关闭项目")
    return Projects(found[0], found[1], closed)


def _lines(run: _Run, kind: str, doc: int) -> list[Line]:
    rows = []
    for cell in run.cells(q.lines_sql(_VT[kind], doc)):
        key, inv, qty, num, price, pos, cls, code, names = cell.split("|")
        rows.append(Line(int(key), inv, _dec(qty), _dec(num), _dec(price), pos, f"{cls}|{code}", names))
    _expect(bool(rows), f"回读不到 {kind} {doc} 的明细")
    return rows


def _want_project(run: _Run, ref: tuple[str, int], want: dict, what: str, at: int = 0) -> None:
    kind, doc = ref
    row = _lines(run, kind, doc)[at]
    text = f"{want['citem_class']}|{want['citemcode']}"
    names = "1" if want["citemcode"] else "N"
    _expect(row.project.lower() == text.lower() and row.names == names, f"{kind} {what}：应为 {text}（{names}），实际 {row.project}（{row.names}）")


def _change(run: _Run, ref: tuple[str, int], line: int, fields: dict, what: str) -> None:
    kind, doc = ref
    run.ok(_UPD, {"type": kind, "id": doc, "lines": [{"op": "update", "line_id": line, **fields}]}, f"{kind} {what}")


def _refused(run: _Run, route: str, body: dict, field: str, what: str) -> None:
    status, payload = run.send(route, body)
    got = str(payload.get("field") or "")
    ok = status == 400 and (not field or got.endswith(field))
    _expect(ok, f"{what} 应 400 {field}，实际 {status} {payload.get('code')} {got} {payload.get('message')}")


def _verify_cycle(run: _Run, kind: str, doc: int) -> None:
    run.ok(_VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + kind)
    run.ok(_VERIFY, {"type": kind, "id": doc, "action": "unverify"}, "弃审" + kind)


def _trip(run: _Run, kind: str, doc: int, have: Projects) -> None:
    """已有单据的第一行：换项目、改备注时不变、空串清空、再写回。"""
    line = _lines(run, kind, doc)[0].key
    _change(run, (kind, doc), line, have.second, "换项目")
    _want_project(run, (kind, doc), have.second, "换项目")
    _change(run, (kind, doc), line, {"cbmemo": "ST-PRJ"}, "只改备注")
    _want_project(run, (kind, doc), have.second, "只改备注后")
    _change(run, (kind, doc), line, _NONE, "空串清空项目")
    _want_project(run, (kind, doc), _NONE, "空串清空")
    _change(run, (kind, doc), line, have.first, "写回项目")
    _want_project(run, (kind, doc), have.first, "写回")


# ---- 其他入库、其他出库 ----


def _styles(run: _Run) -> tuple[str, str, str]:
    parts = run.pick(q.styles_sql(), 3)
    if parts is None:
        raise _NotApplicable("账套没有末级收发类别或部门")
    return parts[0], parts[1], parts[2]


def _head(run: _Run, kind: str, wh: str) -> dict:
    rd_in, rd_out, dep = _styles(run)
    return {"cwhcode": wh, "crdcode": rd_in if kind == "other_in" else rd_out, "cdepcode": dep,
            "ddate": run.env.today, "cmemo": "ST-PRJ"}


def _project_refusals(run: _Run, at: Where, have: Projects) -> str:
    bad = [
        ({"citem_class": have.first["citem_class"]}, "citemcode", "只有大类"),
        ({"citemcode": have.first["citemcode"]}, "citem_class", "只有编码"),
        (_pair("~~", "1"), "citem_class", "大类不存在"),
        (_pair(have.first["citem_class"], "~none~"), "citemcode", "项目不存在"),
    ]
    if have.closed is not None:
        bad.append((have.closed, "citemcode", "项目已关闭"))
    for fields, field, what in bad:
        body = {"type": at.kind, "head": at.head, "lines": [{"cinvcode": at.inv, "iquantity": 1, **fields}]}
        _refused(run, _CREATE, body, field, f"{at.kind} {what}")
    return "" if have.closed is not None else "（没有已关闭的项目）"


def _project_doc(run: _Run, at: Where, have: Projects) -> None:
    level = q.level_sql(at.head["cwhcode"], at.inv, "")
    base = run.cell(level)
    line = {"cinvcode": at.inv, "iquantity": 2, "iunitcost": 3, **have.first}
    doc = run.made(_CREATE, {"type": at.kind, "head": at.head, "lines": [line, {"cinvcode": at.inv, "iquantity": 1}]}, "新建带项目的" + at.kind)
    run.drop(at.kind, doc)
    _want_project(run, (at.kind, doc), have.first, "新增")
    _want_project(run, (at.kind, doc), _NONE, "新增时没给项目的行", 1)
    key = _lines(run, at.kind, doc)[0].key
    run.ok(_UPD, {"type": at.kind, "id": doc, "dry_run": True, "lines": [{"op": "update", "line_id": key, **have.second}]}, "预演换项目")
    _want_project(run, (at.kind, doc), have.first, "预演后")
    _trip(run, at.kind, doc, have)
    rows = [{"op": "update", "line_id": key, "cbmemo": "ST-PRJ"}, {"op": "add", "cinvcode": at.inv, "iquantity": 1, **_pair(have.first["citem_class"], "~none~")}]
    _refused(run, _UPD, {"type": at.kind, "id": doc, "lines": rows}, "lines.1.citemcode", f"{at.kind} 第二行项目不存在")
    spaced = _pair(have.first["citem_class"], " " + have.first["citemcode"])
    _change(run, (at.kind, doc), key, spaced, "同一项目带空格")
    _want_project(run, (at.kind, doc), have.first, "同一项目带空格后")
    add = {"op": "add", "cinvcode": at.inv, "iquantity": 1, **have.second}
    run.ok(_UPD, {"type": at.kind, "id": doc, "lines": [add]}, "新增带项目的行")
    _want_project(run, (at.kind, doc), have.second, "新增行", 2)
    _verify_cycle(run, at.kind, doc)
    run.settle(1)
    _expect(run.cell(level) == base, f"{at.kind} 删除后现存量应为 {base}，实际 {run.cell(level)}")


def _project_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(free.stock_free_pick_sql(), 8)
    if parts is None:
        raise _NotApplicable("账套挑不到非货位仓库内可用量 >= 5 的普通存货")
    have = _projects(run)
    wh, inv = safe_lot(parts[0]), safe_lot(parts[5])
    note = ""
    for kind in ("other_in", "other_out"):
        at = Where(kind, _head(run, kind, wh), inv)
        _project_doc(run, at, have)
        note = _project_refusals(run, at, have)
    return "PASS", "其他入库、其他出库：项目新增、换、清空、加行、审核弃审、删除，拒绝项 400" + note


def _red_refusals(run: _Run, at: Where, doc: int, key: int) -> None:
    lines = [{"op": "update", "line_id": key, "iquantity": 0}]
    _refused(run, _UPD, {"type": at.kind, "id": doc, "lines": lines}, "", f"{at.kind} 改成数量 0")
    for name, value in (("iprice", 5), ("inum", 5), ("iunitcost", -0.001)):
        body = {"type": at.kind, "head": at.head, "lines": [{"cinvcode": at.inv, "iquantity": -1, name: value}]}
        _refused(run, _CREATE, body, name, f"{at.kind} 红字行 {name} 为 {value}")


def _red_doc(run: _Run, at: Where) -> None:
    """红字：其他入库减存量，其他出库加存量；审核后的现存量与货位结存都核对。"""
    sign = 1 if at.kind == "other_in" else -1
    level = q.level_sql(at.head["cwhcode"], at.inv, at.pos)
    base = run.cell(level)
    line = {"cinvcode": at.inv, "iquantity": -1, "iunitcost": 3, **({"cposition": at.pos} if at.pos else {})}
    doc = run.made(_CREATE, {"type": at.kind, "head": at.head, "lines": [line]}, f"新建红字 {at.kind}")
    run.drop(at.kind, doc)
    row = _lines(run, at.kind, doc)[0]
    _expect((row.qty, row.price) == (Decimal(-1), Decimal(-3)), f"红字 {at.kind} 新增后数量、金额应为 -1、-3，实际 {row.qty}、{row.price}")
    if at.pos:
        run.ok(_CLEAR, {"type": at.kind, "id": doc}, "红字单取消货位")
    _change(run, (at.kind, doc), row.key, {"iquantity": -2}, "红字改数量")
    _red_refusals(run, at, doc, row.key)
    if at.pos:
        _change(run, (at.kind, doc), row.key, {"cposition": at.pos}, "红字重新指定货位")
        _expect(run.cell(q.ledger_sql(_VT[at.kind], doc)) == "1|-2.00", "红字单的货位台账应为 1 行、数量 -2")
    row = _lines(run, at.kind, doc)[0]
    _expect((row.qty, row.price, row.pos) == (Decimal(-2), Decimal(-6), at.pos), f"红字 {at.kind} 改数量后应为 -2、-6，实际 {row.qty}、{row.price}")
    run.ok(_VERIFY, {"type": at.kind, "id": doc, "action": "verify"}, "审核红字" + at.kind)
    run.unverify(at.kind, doc)
    was, now = base.split("|"), run.cell(level).split("|")
    want = _dec(was[0]) - 2 * sign
    _expect(_dec(now[0]) == want, f"红字 {at.kind} 审核后现存量应为 {want}，实际 {now[0]}")
    if at.pos:
        _expect(_dec(now[4]) == _dec(was[4]) - 2 * sign, f"红字 {at.kind} 审核后货位结存 {was[4]} → {now[4]}")
    run.settle(2)
    _expect(run.cell(level) == base, f"红字 {at.kind} 删除后结存应为 {base}，实际 {run.cell(level)}")


def _red_body(run: _Run) -> tuple[str, str]:
    spots: list[tuple[str, str, str]] = []
    plain = run.pick(free.stock_free_pick_sql(), 8)
    if plain is not None:
        spots.append((plain[0], plain[5], ""))
    binned = run.pick(free.pos_stock_pick_sql(), 5)
    if binned is not None:
        spots.append((binned[0], binned[3], binned[1]))
    if not spots:
        raise _NotApplicable("账套挑不到有结存的普通存货")
    for wh, inv, pos in spots:
        for kind in ("other_out", "other_in"):
            _red_doc(run, Where(kind, _head(run, kind, safe_lot(wh)), safe_lot(inv), safe_lot(pos) if pos else ""))
    return "PASS", f"其他出库、其他入库红字：{'非货位仓库、' if plain else ''}{'货位仓库' if binned else '没有货位结存'}，改数量、审核弃审、删除后回到原值"


# ---- 其他类型 ----


def _pur_order(run: _Run, have: Projects) -> str:
    seed = pse._seed(run)
    po, l1, l2 = pse._po_two(run, seed, 5)
    doc = run.made(_GEN, {"type": "purchase_in", "id": po, "source_type": "purchase_order",
                          "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                          "lines": [{"source_line_id": l1, "quantity": 2, **have.first}]}, "订单入库带项目")
    run.drop("purchase_in", doc)
    _want_project(run, ("purchase_in", doc), have.first, "参照订单生成")
    _trip(run, "purchase_in", doc, have)
    add = {"op": "add", "source_line_id": l2, "iquantity": 1, **have.second}
    run.ok(_UPD, {"type": "purchase_in", "id": doc, "lines": [add]}, "订单入库新增来源行带项目")
    _want_project(run, ("purchase_in", doc), have.second, "新增来源行", 1)
    _verify_cycle(run, "purchase_in", doc)
    run.settle(1)
    arr = pse._made_verified(run, _GEN, {"type": "arrival", "id": po, "head": {"cWhCode": seed.wh, "dDate": run.env.today},
                                         "lines": [{"source_line_id": l1, "quantity": 2}]}, "生成到货单")
    line = {"source_line_id": _line_id(run.cell(arrival_line_sql(arr)), "到货行"), "quantity": 1, **have.first}
    doc = run.made(_GEN, {"type": "purchase_in", "id": arr, "source_type": "arrival",
                          "head": {"cWhCode": seed.wh, "dDate": run.env.today}, "lines": [line]}, "到货入库带项目")
    run.drop("purchase_in", doc)
    _want_project(run, ("purchase_in", doc), have.first, "参照到货单生成")
    _trip(run, "purchase_in", doc, have)
    run.settle(5)
    return "采购入库（订单、到货单）"


def _pur_red(run: _Run, have: Projects) -> str:
    parts = run.pick(free.stock_free_pick_sql(), 8)
    if parts is None:
        return ""
    wh, ven, dep, ptype, _rd, inv = (safe_lot(p) for p in parts[:6])
    head = {"red": True, "cwhcode": wh, "cvencode": ven, "cdepcode": dep, "cptcode": ptype, "ddate": run.env.today}
    line = {"cinvcode": inv, "iquantity": 1, "ioricost": 3, "itaxrate": tax_rate(run.env.bag), **have.first}
    doc = run.made(_CREATE, {"type": "purchase_in", "head": head, "lines": [line]}, "无来源红字入库带项目")
    run.drop("purchase_in", doc)
    _want_project(run, ("purchase_in", doc), have.first, "无来源红字新增")
    _trip(run, "purchase_in", doc, have)
    run.settle(1)
    return "采购入库（无来源红字）"


def _material_free(run: _Run, have: Projects) -> str:
    parts = run.pick(free.stock_free_pick_sql(), 8)
    if parts is None or parts[7].strip().lower() in ("1", "true"):
        return ""
    wh, _ven, dep, _pt, rd_out, inv = (safe_lot(p) for p in parts[:6])
    head = {"cwhcode": wh, "crdcode": rd_out, "cdepcode": dep, "ddate": run.env.today}
    line = {"cinvcode": inv, "iquantity": 1, **have.first}
    doc = run.made(_CREATE, {"type": "material_out", "head": head, "lines": [line]}, "无来源材料出库带项目")
    run.drop("material_out", doc)
    _want_project(run, ("material_out", doc), have.first, "无来源新增")
    _trip(run, "material_out", doc, have)
    _verify_cycle(run, "material_out", doc)
    run.settle(1)
    return "材料出库（无来源）"


def _material_mo(run: _Run, have: Projects) -> str:
    parts = run.pick(mo_alloc_sql(), 3)
    if parts is None:
        return ""
    head = {"cWhCode": safe_lot(parts[2]), "cRdCode": _styles(run)[1], "dDate": run.env.today}
    line = {"source_line_id": int(parts[1]), "quantity": 1, **have.first}
    doc = run.made(_GEN, {"type": "material_out", "id": int(parts[0]), "source_type": "production_order", "head": head,
                          "lines": [line]}, "参照生产订单材料出库带项目")
    run.drop("material_out", doc)
    _want_project(run, ("material_out", doc), have.first, "参照生产订单生成")
    _trip(run, "material_out", doc, have)
    run.settle(1)
    return "材料出库（生产订单）"


def _product(run: _Run, have: Projects) -> str:
    parts = run.pick(free.qm04_plain_pick_sql(), 5)
    if parts is None:
        return ""
    head = {"cwhcode": safe_lot(parts[3]), "crdcode": safe_lot(parts[4]), "ddate": run.env.today}
    line = {"source_line_id": int(parts[0]), "quantity": 2, **have.first}
    doc = run.made(_GEN, {"type": "product_in", "id": int(parts[0]), "source_type": "qm_product_check", "head": head,
                          "lines": [line]}, "参照产品检验单入库带项目")
    run.drop("product_in", doc)
    _want_project(run, ("product_in", doc), have.first, "参照产品检验单生成")
    _trip(run, "product_in", doc, have)
    run.settle(1)
    return "产成品入库（产品检验单）"


def _sale(run: _Run, have: Projects) -> str:
    parts = run.pick(bin_split_sql(), 9)
    if parts is None:
        return ""
    order = _sale_order(run, parts, 1)
    disp, line = _dispatch(run, order, safe_lot(parts[5]), 1, "")
    doc = _sale_out(run, disp, line, [(1, "", safe_lot(parts[6]))])
    _trip(run, "sale_out", doc, have)
    run.settle(5)
    return "销售出库（发货单）"


def _sourced_body(run: _Run) -> tuple[str, str]:
    have = _projects(run)
    steps: tuple[Callable[[_Run, Projects], str], ...] = (_pur_order, _pur_red, _material_free, _material_mo, _product, _sale)
    done = [note for note in (step(run, have) for step in steps) if note]
    return "PASS", "项目新增、换、清空：" + "、".join(done)


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    return lambda env, spec, _step: _guard(env, spec, body)


STOCK_PROJECT_OPS = {
    "stock_project_cycle": _op(_project_body),
    "stock_red_other_cycle": _op(_red_body),
    "stock_project_sourced": _op(_sourced_body),
}


def _case(name: str, title: str, tags: tuple[str, ...], routes: tuple[str, ...]) -> CaseSpec:
    step = Step("custom", sql_name=name.replace("-", "_"), id_from="none")
    return CaseSpec(name, title, (), (step,), True, optional=True, tags=frozenset(tags), routes=routes)


def stock_project_cases() -> list[CaseSpec]:
    other = ("new:other_in", "w:other_in", "new:other_out", "w:other_out", "stock")
    return [
        _case("stock-project-cycle", "其他入库、其他出库表体项目：新增、换、清空、加行、审核弃审、删除，不成对、不存在、已关闭 400",
              other, (_CREATE, _UPD, _VERIFY, _DELETE)),
        _case("stock-red-other-cycle", "其他入库、其他出库红字（负数量）：新增、改数量、货位、审核弃审、删除后结存复原，符号不符 400",
              other, (_CREATE, _UPD, _CLEAR, _VERIFY, _DELETE)),
        _case("stock-project-sourced", "采购入库、材料出库、产成品入库、销售出库表体项目：新增或生单带项目、换、清空",
              ("new:purchase_order", "w:purchase_order", "new:arrival", "w:arrival", "new:purchase_in", "w:purchase_in",
               "new:material_out", "w:material_out", "new:product_in", "w:product_in", "w:qm_product_check",
               "new:sale_order", "w:sale_order", "new:dispatch", "w:dispatch", "new:sale_out", "w:sale_out", "stock"),
              (_CREATE, _GEN, _UPD, _VERIFY, _DELETE)),
    ]
