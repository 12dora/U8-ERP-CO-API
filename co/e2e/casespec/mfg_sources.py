"""材料出库、产成品入库的多来源、红字、超量与替代料。每个用例都走生单 → 回读 → （修改）→ 审核 → 弃审 → 删除，来源累计数全部回退。

material-out-multi-order：两张生产订单各领 2 个生成一张材料出库 → 表头 iProOrderId 是第一行的订单、cMPoCode 为空 → 两行改成 3 个和 1 个。
material-out-multi-project：两张生产订单生成一张材料出库，只有第二行带项目 → 第一行没有项目、第二行写入；项目不存在时 400，field 指到来源和行。
material-out-return：先领 2 个，再参照同一子件红字退 2 个 → 红字行为负、已领数量回到领料前 → 列表 red 筛选只在 true 时列出 → 红字改成退 1 个。
material-out-return-nosrc：无来源红字退料 1 个（「领料必有订单」只拦蓝字），新增后删除。
material-out-substitute：给未领料的子件设一个替代料（比例 2）→ 出库替代料 2 个 → 行 bsupersede、isupersedeqty，U8 建的替代料子件行
  已领 2、原子件需用量减 1 → 审核、弃审、删除后替代料子件已领数量为 0（U8 不还原子件行，留给快照还原）。
product-in-multi-check：两张产品检验单各入 2 个生成一张产成品入库 → 两张检验单、两个订单行各自累计 → 两行改成 3 个和 1 个。
product-in-over-receipt：入库数量比检验单剩余多 1；ST.bOverMPIn 关闭时 409，打开时由 U8 按存货的入库超额上限判断。
  入库后 U8 关闭了订单行的，先打开再删除。
product-in-return：先入 2 个，再参照同一检验单红字退 1 个 → 检验单、订单行累计数减 1，列表 red 筛选只在 true 时列出。

挑不到数据记 N/A；清理按建的倒序（_guard），清理失败记 FAIL。步骤 kind 为 "custom"，sql_name 是操作名（MFG_SOURCE_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable, Sequence
from dataclasses import dataclass
from decimal import Decimal

from co.e2e.casespec import mfg_sources_sql as sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_chain import pick_or_make_checks
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_project import _projects, _refused, _want_project
from co.e2e.testdata import MATERIAL_OUT_RD, PRODUCT_IN_RD
from co.e2e.testdata import value as td

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_CLOSE = "/v1/vouchers/close"
_LIST = "/v1/vouchers/list"
_MEMO = "CO桥回归"
_RD = {"material_out": MATERIAL_OUT_RD, "product_in": PRODUCT_IN_RD}
_NO_ROOM = "测试账套挑不到"

Levels = tuple[Decimal, ...]
Source = tuple[str, str, float]


@dataclass(frozen=True)
class _Doc:
    """一张单据的走法：类型、来源类型、累计数回读、单据回读。"""

    kind: str
    source: str
    levels: str
    wh: str

    def body(self, run: _Run, sources: Sequence[Source], red: bool = False) -> dict:
        head = {"cwhcode": self.wh, "crdcode": td(_RD[self.kind]), "ddate": run.env.today, "cmemo": _MEMO}
        if red:
            head["red"] = True
        rows = [{"id": int(one), "lines": [{"source_line_id": int(line), "quantity": qty}]} for one, line, qty in sources]
        body = {"type": self.kind, "source_type": self.source, "head": head}
        return {**body, **rows[0]} if len(rows) == 1 else {**body, "sources": rows}

    def read(self, run: _Run) -> Levels:
        return tuple(_dec(part) for part in run.cell(self.levels).split("|"))

    def shape(self, run: _Run, doc: int) -> list[str]:
        query = sql.out_doc_sql(str(doc)) if self.kind == "material_out" else sql.in_doc_sql(str(doc))
        return run.cell(query).split("|")


def _need(run: _Run, query: str, count: int, what: str) -> list[str]:
    parts = run.pick(query, count)
    if parts is None:
        raise _NotApplicable(_NO_ROOM + what)
    return parts


def _need_checks(run: _Run, what: str) -> list[str]:
    """两张产品检验单；挑不到时现建（qm_chain）。"""
    parts = pick_or_make_checks(run, sql.two_checks_sql(), 5, False)
    if parts is None:
        raise _NotApplicable(_NO_ROOM + what)
    return parts


def _same(label: str, got: Levels, base: Levels, change: Sequence[float]) -> None:
    want = tuple(was + Decimal(str(add)) for was, add in zip(base, change, strict=True))
    if got != want:
        raise _Fail(f"{label}来源累计数应为 {[str(x) for x in want]}，实际 {[str(x) for x in got]}")


def _shape(label: str, got: list[str], want: list[str]) -> None:
    if got != want:
        raise _Fail(f"{label}应为 {'|'.join(want)}，实际 {'|'.join(got)}")


def _set_qty(run: _Run, doc: _Doc, made: int, *numbers: float) -> None:
    """各行数量依次改成 numbers（红字也按正数）。"""
    lines = run.cells(sql.line_ids_sql(doc.kind, str(made)))
    rows = [{"op": "update", "line_id": int(line), "iquantity": qty} for line, qty in zip(lines, numbers, strict=True)]
    body = {"type": doc.kind, "id": made, "lines": rows}
    run.ok(_UPDATE, body, "修改" + doc.kind)


def _audit_and_drop(run: _Run, doc: _Doc, made: int, base: Levels) -> None:
    run.ok(_VERIFY, {"type": doc.kind, "id": made, "action": "verify"}, "审核" + doc.kind)
    run.unverify(doc.kind, made)
    run.settle(2)
    _same("删除后", doc.read(run), base, [0] * len(base))


def _make(run: _Run, doc: _Doc, sources: Sequence[Source], red: bool = False) -> int:
    made = run.made(_GEN, doc.body(run, sources, red), "生成" + doc.kind)
    run.drop(doc.kind, made)
    return made


def _listed_red(run: _Run, doc: _Doc, made: int) -> None:
    """红字单据：列表 filter.red=true 列出且 red 为 true，false 时不列。"""
    for flag in (True, False):
        body = {"type": doc.kind, "filter": {"red": flag}, "after": made - 1, "limit": 20}
        rows = [row for row in run.ok(_LIST, body, "按红字筛选" + doc.kind)["items"] if row["id"] == made]
        if [row["red"] for row in rows] != ([True] if flag else []):
            raise _Fail(f"列表 filter.red={flag} 对红字 {doc.kind} {made} 的结果不对：{rows}"[:240])


# ---- 材料出库 ----


def _multi_order(run: _Run) -> tuple[str, str]:
    mo1, al1, mo2, al2, wh = _need(run, sql.two_orders_sql(), 5, "两张可在同一仓库领料的生产订单")
    doc = _Doc("material_out", "production_order", sql.issued_sql((al1, al2)), wh)
    base = doc.read(run)
    made = _make(run, doc, ((mo1, al1, 2), (mo2, al2, 2)))
    _same("生成后", doc.read(run), base, (2, 2))
    _shape("材料出库（行数|订单数|第一行订单|订单号|合计|红字）", doc.shape(run, made), ["2", "2", "1", "", "4.0000", "0"])
    _set_qty(run, doc, made, 3, 1)
    _same("修改后", doc.read(run), base, (3, 1))
    _audit_and_drop(run, doc, made, base)
    return "PASS", f"订单 {mo1}、{mo2} → 材料出库 {made}：各子件已领数量随生单、修改、删除变化"


def _multi_project(run: _Run) -> tuple[str, str]:
    mo1, al1, mo2, al2, wh = _need(run, sql.two_orders_sql(), 5, "两张可在同一仓库领料的生产订单")
    want = _projects(run).first
    doc = _Doc("material_out", "production_order", sql.issued_sql((al1, al2)), wh)
    base = doc.read(run)
    body = doc.body(run, ((mo1, al1, 1), (mo2, al2, 1)))
    line = body["sources"][1]["lines"][0]
    line.update({**want, "citemcode": "~none~"})
    _refused(run, _GEN, body, "sources.1.lines.0.citemcode", "项目不存在")
    line.update(want)
    made = run.made(_GEN, body, "多来源带项目生成材料出库")
    run.drop("material_out", made)
    _want_project(run, ("material_out", made), {"citem_class": "", "citemcode": ""}, "没有填项目的行")
    _want_project(run, ("material_out", made), want, "第二张来源的行", 1)
    run.settle(1)
    _same("删除后", doc.read(run), base, (0, 0))
    return "PASS", f"订单 {mo1}、{mo2} → 材料出库 {made}：项目只写在第二行，删除后回退"


def _out_return(run: _Run) -> tuple[str, str]:
    mo, alloc, wh, _inv, _dep = _need(run, sql.one_alloc_sql(), 5, "可领料的生产订单子件")
    doc = _Doc("material_out", "production_order", sql.issued_sql((alloc,)), wh)
    start = doc.read(run)
    blue = _make(run, doc, ((mo, alloc, 2),))
    base = doc.read(run)
    red = _make(run, doc, ((mo, alloc, 2),), True)
    _same("退料后", doc.read(run), base, (-2,))
    shape = doc.shape(run, red)
    _shape("红字材料出库（行数|订单数|第一行订单|合计）", shape[:3] + shape[4:5], ["1", "1", "1", "-2.0000"])
    _listed_red(run, doc, red)
    _set_qty(run, doc, red, 1)
    _same("修改退料后", doc.read(run), base, (-1,))
    _audit_and_drop(run, doc, red, base)
    run.settle(1)
    _same("删除领料后", doc.read(run), start, (0,))
    return "PASS", f"子件 {alloc} 领料 {blue}、退料 {red}：已领数量随退料减少，删除后回退"


def _return_nosrc(run: _Run) -> tuple[str, str]:
    _mo, _alloc, wh, inv, dep = _need(run, sql.one_alloc_sql(), 5, "可退料的存货")
    head = {"cwhcode": wh, "cdepcode": dep, "crdcode": td(MATERIAL_OUT_RD), "ddate": run.env.today, "red": True}
    body = {"type": "material_out", "head": head, "lines": [{"cinvcode": inv, "iquantity": 1}]}
    made = run.made(_CREATE, body, "新增无来源红字材料出库")
    run.drop("material_out", made)
    total = run.cell(sql.out_doc_sql(str(made))).split("|")[4]
    run.settle(1)
    if total != "-1.0000":
        raise _Fail(f"红字数量合计应为 -1.0000，实际 {total}")
    return "PASS", f"无来源红字材料出库 {made} 新增并删除"


def _give_substitute(run: _Run, line: str, seq: str, inv: str, sub: str) -> None:
    row = {"inv_code": sub, "sequence": 1, "factor": 2, "replace_flag": True, "eff_begin": "2000-01-01", "eff_end": "2099-12-31"}
    alloc = {"sort_seq": int(seq), "inv_code": inv, "substitutes": [row]}
    body = {"type": "production_order", "lines": [{"op": "update", "line_id": int(line), "allocations": [alloc]}]}
    status, payload = run.send(_UPDATE, {**body, "id": int(run.env.bag["mfg_sub_mo"])})
    if status != 200:
        raise _Fail(f"设置替代料：{status} {payload.get('message')}"[:240])


def _substitute(run: _Run) -> tuple[str, str]:
    mo, line, alloc, seq, inv, sub, wh = _need(run, sql.substitute_sql(), 7, "未领料的子件和有现存量的替代存货")
    run.env.bag["mfg_sub_mo"] = mo
    _give_substitute(run, line, seq, inv, sub)
    doc = _Doc("material_out", "production_order", "", wh)
    before = _dec(run.cell(sql.alloc_need_sql(alloc)))
    body = doc.body(run, ((mo, alloc, 2),))
    body["lines"][0]["cinvcode"] = sub
    made = run.made(_GEN, body, "生成替代料出库")
    run.drop("material_out", made)
    _shape("替代料行（存货|替代|被替代数量|子件存货|子件已领）", run.cell(sql.sub_line_sql(str(made))).upper().split("|"),
           [sub.upper(), "1", "1.0000", sub.upper(), "2.0000"])
    own = run.cell(sql.sub_alloc_sql(str(made)))
    if _dec(run.cell(sql.alloc_need_sql(alloc))) != before - 1:
        raise _Fail(f"原子件 {alloc} 需用量应减 1")
    run.ok(_VERIFY, {"type": "material_out", "id": made, "action": "verify"}, "审核替代料出库")
    run.unverify("material_out", made)
    run.settle(2)
    left = run.cell(sql.issued_sql((own,)))
    if left != "0.0000":
        raise _Fail(f"删除后替代料子件 {own} 已领数量应为 0，实际 {left}")
    return "PASS", f"子件 {alloc} 的替代料 {sub} → 材料出库 {made}：U8 建子件行 {own}，删除后已领数量为 0"


# ---- 产成品入库 ----


def _multi_check(run: _Run) -> tuple[str, str]:
    ck1, mo1, ck2, mo2, wh = _need_checks(run, "两张可入库到同一仓库的产品检验单")
    doc = _Doc("product_in", "qm_product_check", sql.received_sql((ck1, ck2), (mo1, mo2)), wh)
    base = doc.read(run)
    made = _make(run, doc, ((ck1, ck1, 2), (ck2, ck2, 2)))
    _same("生成后", doc.read(run), base, (2, 2, 2, 2))
    shape = doc.shape(run, made)
    _shape("产成品入库（行数|订单行数|检验单数|合计|红字）", shape[:3] + shape[4:], ["2", "2", "2", "4.0000", "0"])
    _set_qty(run, doc, made, 3, 1)
    _same("修改后", doc.read(run), base, (3, 1, 3, 1))
    _audit_and_drop(run, doc, made, base)
    return "PASS", f"检验单 {ck1}、{ck2} → 产成品入库 {made}：检验单和订单行累计数随生单、修改、删除变化"


def _over_receipt(run: _Run) -> tuple[str, str]:
    check, line, wh, rest, order = _need(run, sql.over_check_sql(), 5, "有剩余的产品检验单")
    doc = _Doc("product_in", "qm_product_check", sql.received_sql((check,), (line,)), wh)
    base = doc.read(run)
    qty = float(rest) + 1
    status, payload = run.send(_GEN, doc.body(run, ((check, check, qty),)))
    if status == 200:
        made = int(payload.get("id") or 0)
        run.drop("product_in", made)
        if run.cell(sql.line_status_sql(line)) == "4":
            # 后进先出：先打开订单行，再删除入库单。
            run.undo.append((_CLOSE, {"type": "production_order", "id": int(order), "action": "open", "line_ids": [int(line)]}, "打开生产订单行"))
            run.settle(1)
        _same("超量入库后", doc.read(run), base, (qty, qty))
        _audit_and_drop(run, doc, made, base)
        return "PASS", f"检验单 {check} 剩余 {rest}，入库 {qty:g} 已保存（选项允许），删除后回退"
    if status != 409:
        raise _Fail(f"超量入库应为 200 或 409，实际 {status} {payload.get('message')}"[:240])
    _same("拒绝后", doc.read(run), base, (0, 0))
    return "PASS", f"409 {payload.get('code')} {payload.get('message')}"[:240]


def _in_return(run: _Run) -> tuple[str, str]:
    check, line, _check2, _line2, wh = _need_checks(run, "剩余足够的产品检验单")
    doc = _Doc("product_in", "qm_product_check", sql.received_sql((check,), (line,)), wh)
    start = doc.read(run)
    blue = _make(run, doc, ((check, check, 2),))
    base = doc.read(run)
    red = _make(run, doc, ((check, check, 1),), True)
    _same("退回后", doc.read(run), base, (-1, -1))
    _listed_red(run, doc, red)
    _audit_and_drop(run, doc, red, base)
    run.settle(1)
    _same("删除入库后", doc.read(run), start, (0, 0))
    return "PASS", f"检验单 {check} 入库 {blue}、红字退回 {red}：累计数随退回减少，删除后回退"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    return lambda env, spec, _step: _guard(env, spec, body)


_ORDER_OUT = ("new:material_out", "w:material_out", "w:production_order", "stock")
_CHECK_IN = ("new:product_in", "w:product_in", "w:qm_product_check", "w:production_order", "stock")
# 用例名、标题、走法、标签、收发类别。
_CASES = (
    ("material-out-multi-order", "多张生产订单生成一张材料出库：修改、审核、弃审、删除，各子件已领数量同步", _multi_order, _ORDER_OUT),
    ("material-out-multi-project", "多张生产订单生成一张材料出库，项目按来源行写入，错误指到来源和行", _multi_project, _ORDER_OUT),
    ("material-out-return", "参照生产订单的红字材料出库（退料）：已领数量减少，修改、删除后回退", _out_return, _ORDER_OUT),
    ("material-out-return-nosrc", "无来源红字材料出库（退料）：新增后删除", _return_nosrc,
     ("new:material_out", "w:material_out", "stock", "opt:ballowAddnewVouch")),
    ("material-out-substitute", "领用子件的替代料：U8 建替代料子件行并记已领，删除后回到 0", _substitute, _ORDER_OUT),
    ("product-in-multi-check", "多张产品检验单生成一张产成品入库：修改、审核、弃审、删除，各累计数同步", _multi_check, _CHECK_IN),
    ("product-in-over-receipt", "入库数量超过检验单剩余：按 ST.bOverMPIn 与存货的入库超额上限判断", _over_receipt,
     (*_CHECK_IN, "opt:bOverMPIn")),
    ("product-in-return", "参照产品检验单的红字产成品入库（退回）：累计数减少，删除后回退", _in_return, _CHECK_IN),
)

MFG_SOURCE_OPS = {name.replace("-", "_"): _op(body) for name, _title, body, _tags in _CASES}


def mfg_source_cases() -> list[CaseSpec]:
    rows = []
    for name, title, _body, tags in _CASES:
        rd = MATERIAL_OUT_RD if name.startswith("material-out") else PRODUCT_IN_RD
        route = _CREATE if name.endswith("-nosrc") else _GEN
        step = Step("custom", route, sql_name=name.replace("-", "_"), id_from="none")
        rows.append(CaseSpec(name, title, (), (step,), True, optional=True, data=(rd,), tags=frozenset(tags),
                             routes=(route, _UPDATE, _VERIFY, _CLOSE, _DELETE)))
    return rows
