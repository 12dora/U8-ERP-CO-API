"""替代 BOM（bom_type 2）、带自由项的清单、辅计量和分段损耗行的修改。母件（和要改标志的子件）都自建，用完删掉。

bom-alternate：没有标准 BOM 时新建替代 BOM 409 → 建标准 BOM 并审核 → 替代 BOM 预演不落库 → 新建（带替代料、定位符）→
  同标识再建 409、改版本说明 400 → 读取、列表（缺省只列标准 BOM，filter.bom_type 2 只列替代 BOM）→ 改用量、标识说明、
  加行、清空替代料 → 审核 → 修改、删除 409 → 生产订单按 bom_ident 展开（记下的清单是它）→ 弃审后被订单引用，删除 409 →
  删订单、删替代 BOM；全程标准 BOM 的状态和失效日期不变。
bom-free-items：母件、子件带自由项 1（夹具加物料）：同一存货两个自由项值各一行，替代料带自由项 → 改别的字段后物料不变 →
  删一行再按另一个值加回。
bom-edit-aux-scrap：行 10 辅计量子件改用量，辅用量按换算率重算；行 20 带分段损耗（夹具），改本行和别的行后分段不变；
  删掉这一行后记下有没有残留的分段。
步骤 kind 为 "custom"，sql_name 是操作名（BOM_ALT_OPS 并入 ops_run）。
"""

from __future__ import annotations

import datetime as dt

from co.e2e.casespec.bom_alt_sql import (
    alternates_sql,
    free_drop_sql,
    free_seed_sql,
    gone_sql,
    head_sql,
    order_bom_sql,
    parts_sql,
    scrap_orphans_sql,
    scrap_seed_sql,
    scrap_sql,
    standard_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import ARC_CREATE, ARC_DELETE, Made, made_guard, made_inventory
from co.e2e.casespec.made_inv_sql import bom_aux_sql, bom_line_sql, dec, mo_alloc_pick_sql
from co.e2e.casespec.mo_alloc import _CHILD_FLAGS, _PARENT_FLAGS, _RATE, _aux_child
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _Run

_BOM = "bom"
_MO = "production_order"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_LIST = "/v1/vouchers/list"
IDENT = "E2EALT"
MEMO = "u8co e2e 替代清单"
_FREE_FLAGS = {"bFree1": 1, "bConfigFree1": 1}


# ---- 共用 ----


def _refused(run: _Run, route: str, body: dict, want: tuple[int, str], what: str) -> str:
    status, payload = run.send(route, body)
    if (status, payload.get("code")) != want:
        raise _Fail(f"{what}应 {want[0]} {want[1]}，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    return str(payload.get("message") or "")


def _expect(got: object, want: object, what: str) -> None:
    if got != want:
        raise _Fail(f"{what}：{got}，期望 {want}"[:240])


def _new(run: _Run, head: dict, lines: list[dict], what: str) -> int:
    bom = run.made(_CREATE, {"type": _BOM, "head": head, "lines": lines}, "新建" + what)
    run.drop(_BOM, bom)
    return bom


def _edit(run: _Run, bom: int, lines: list[dict], head: dict | None = None) -> dict:
    body: dict = {"type": _BOM, "id": bom, "lines": lines}
    if head:
        body["head"] = head
    return run.ok(_UPDATE, body, f"修改物料清单 {bom}")


def _comp(inv: str, seq: int, qty: float = 1, **extra: object) -> dict:
    return {"inv_code": inv, "base_qty_n": qty, "base_qty_d": 1, "sort_seq": seq, **extra}


# ---- 替代 BOM ----


def _alt_body(parent: str, child: str, sub: str) -> dict:
    head = {"inv_code": parent, "bom_type": 2, "ident_code": IDENT, "ident_desc": MEMO}
    return {"type": _BOM, "head": head, "lines": [_comp(child, 10, substitutes=[{"inv_code": sub}], locators=[{"loc": "DEMO-001"}])]}


def _alt_create(run: _Run, parent: str, child: str, sub: str) -> int:
    body = _alt_body(parent, child, sub)
    run.ok(_CREATE, dict(body, dry_run=True), "预演新建替代 BOM")
    _expect(run.cell(alternates_sql(parent)), "0", "预演后的替代 BOM 张数")
    payload = run.ok(_CREATE, body, "新建替代 BOM")
    bom = int(payload.get("id") or 0)
    run.drop(_BOM, bom)
    _expect((payload.get("bom_type"), payload.get("ident_code"), "version" in payload), (2, IDENT, False), "新建替代 BOM 的响应")
    _expect(run.cell(head_sql(str(bom))), f"2|{IDENT}|{MEMO}|||1|1", "新建后的表头")
    _refused(run, _CREATE, body, (409, "state_mismatch"), "同标识再建")
    _refused(run, _UPDATE, {"type": _BOM, "id": bom, "head": {"version_desc": "x"}}, (400, "bad_request"), "替代 BOM 改版本说明")
    return bom


def _listed(run: _Run, parent: str, **extra: int) -> list[object]:
    payload = run.ok(_LIST, {"type": _BOM, "filter": {"code": parent, **extra}}, "列表")
    return [item.get("id") for item in payload.get("items") or []]


def _alt_read(run: _Run, parent: str, std: int, alt: int) -> None:
    loaded = run.ok(_LOAD, {"type": _BOM, "id": alt}, "读取替代 BOM")
    line = (loaded.get("lines") or [{}])[0]
    got = (loaded.get("ident_code"), len(line.get("substitutes") or []), len(line.get("locators") or []))
    _expect(got, (IDENT, 1, 1), "读取替代 BOM 的标识、替代料、定位符")
    _expect((_listed(run, parent), _listed(run, parent, bom_type=2)), ([std], [alt]), "列表的标准 BOM、替代 BOM")


def _alt_edit(run: _Run, alt: int, sub: str) -> None:
    lines = [{"op": "update", "sort_seq": 10, "base_qty_n": 2, "substitutes": []}, dict(_comp(sub, 20), op="add")]
    saved = _edit(run, alt, lines, {"ident_desc": MEMO + "改"})
    _expect([(row["sort_seq"], row["base_qty_n"]) for row in saved["components"]], [(10, 2), (20, 1)], "修改后的用量")
    _expect(run.cell(head_sql(str(alt))), f"2|{IDENT}|{MEMO}改|||1|2", "修改后的表头")
    _expect([row[0] for row in run.cells(parts_sql(str(alt)))], ["P", "C", "C"], "修改后的物料")


def _order(run: _Run, parent: str, dept: str, mo_type: str) -> int:
    due = (dt.date.fromisoformat(run.env.today) + dt.timedelta(days=2)).isoformat()
    line = {"inv_code": parent, "qty": 1, "start_date": run.env.today, "due_date": due, "mo_type": mo_type,
            "dept_code": dept, "bom_ident": IDENT}
    payload = run.ok(_CREATE, {"type": _MO, "head": {"remark": MEMO}, "lines": [line]}, "按替代 BOM 新建生产订单")
    mo = int(payload.get("id") or 0)
    run.drop(_MO, mo)
    _expect(payload.get("allocates"), 2, "生产订单展开的子件数")
    return mo


def _alternate(run: _Run, made: Made) -> tuple[str, str]:
    parts = run.pick(mo_alloc_pick_sql(), 5)
    if parts is None:
        return "N/A", "账套挑不到自制母件模板、两个免检的简单子件、生产部门和订单类别"
    template, child, sub, dept, mo_type = parts
    parent = made_inventory(run, made, template, "9196", _PARENT_FLAGS)
    early = _refused(run, _CREATE, _alt_body(parent, child, sub), (409, "state_mismatch"), "没有标准 BOM 时新建替代 BOM")
    std = _new(run, {"inv_code": parent, "version_desc": MEMO}, [_comp(child, 10)], "标准 BOM")
    run.ok(_VERIFY, {"type": _BOM, "id": std, "action": "verify"}, "审核标准 BOM")
    run.unverify(_BOM, std)
    before = run.cells(standard_sql(parent))
    alt = _alt_create(run, parent, child, sub)
    _alt_read(run, parent, std, alt)
    _alt_edit(run, alt, sub)
    ref = {"type": _BOM, "id": alt}
    run.ok(_VERIFY, dict(ref, action="verify"), "审核替代 BOM")
    run.unverify(_BOM, alt)
    _refused(run, _UPDATE, dict(ref, head={"ident_desc": "x"}), (409, "state_mismatch"), "已审核时修改")
    _refused(run, _DELETE, ref, (409, "state_mismatch"), "已审核时删除")
    mo = _order(run, parent, dept, mo_type)
    _expect(run.cell(order_bom_sql(str(mo))), f"2|{alt}", "生产订单的清单")
    # 清理栈顶依次是：删订单、弃审替代 BOM、删替代 BOM。先弃审，核对被订单引用时不能删，再删订单和清单。
    order = run.undo.pop()
    run.settle(1)
    used = _refused(run, _DELETE, ref, (409, "state_mismatch"), "被生产订单引用时删除")
    run.undo.append(order)
    run.settle(2)
    _expect(run.cell(gone_sql(str(alt))), "0", "删除替代 BOM 后的残留")
    _expect(run.cells(standard_sql(parent)), before, "标准 BOM 的状态和失效日期")
    return "PASS", f"替代 BOM {alt} 全程通过；无标准 BOM：{early}；被引用：{used}"


# ---- 自由项 ----


def _seed_free(run: _Run, inv: str, values: tuple[str, ...]) -> None:
    for value in values:
        if run.cell(free_seed_sql(inv, value)) != "1":
            raise _Fail(f"存货 {inv} 加自由项 {value} 的物料没加到 1 行")


def _free_cycle(run: _Run, parent: str, child: str, main: str) -> str:
    subs = [{"inv_code": child, "free1": "A"}, {"inv_code": child, "free1": "B"}]
    lines = [_comp(child, 10, free1="A"), _comp(child, 20, free1="B"), _comp(main, 30, substitutes=subs)]
    bom = _new(run, {"inv_code": parent, "free1": "A", "version_desc": MEMO}, lines, "带自由项的物料清单")
    want = [f"P|0|{parent}|A", f"C|10|{child}|A", f"C|20|{child}|B", f"C|30|{main}|", f"S|30|{child}|A", f"S|30|{child}|B"]
    _expect(run.cells(parts_sql(str(bom))), want, "新建后的物料")
    loaded = run.ok(_LOAD, {"type": _BOM, "id": bom}, "读取带自由项的物料清单")
    _expect([line.get("free1") for line in loaded.get("lines") or []], ["A", "B", None], "读取的子件自由项")
    _edit(run, bom, [{"op": "update", "sort_seq": 10, "remark": MEMO}, {"op": "update", "sort_seq": 30, "base_qty_n": 2}])
    _expect(run.cells(parts_sql(str(bom))), want, "改备注、用量后的物料")
    _edit(run, bom, [{"op": "delete", "sort_seq": 20}, dict(_comp(child, 40, free1="B"), op="add")])
    moved = [row for row in want if not row.startswith("C|20|")] + [f"C|40|{child}|B"]
    _expect(run.cells(parts_sql(str(bom))), moved, "删行、加行后的物料")
    run.settle(1)
    _expect(run.cell(gone_sql(str(bom))), "0", "删除后的残留")
    return f"物料清单 {bom}：母件、子件、替代料的自由项修改后不变"


def _free_items(run: _Run, made: Made) -> tuple[str, str]:
    parts = run.pick(mo_alloc_pick_sql(), 5)
    if parts is None:
        return "N/A", "账套挑不到自制母件模板和两个免检的简单子件"
    parent = made_inventory(run, made, parts[0], "9196", {**_PARENT_FLAGS, **_FREE_FLAGS})
    child = made_inventory(run, made, parts[1], "9195", {**_CHILD_FLAGS, **_FREE_FLAGS})
    try:
        _seed_free(run, parent, ("A",))
        _seed_free(run, child, ("A", "B"))
        return "PASS", _free_cycle(run, parent, child, parts[2])
    finally:
        # 先删清单，再删夹具加的物料，存货才删得掉。
        left = run.cleanup()
        if not left:
            for inv in (parent, child):
                run.cell(free_drop_sql(inv))


# ---- 辅计量、分段损耗 ----


def _aux_row(run: _Run, bom: int) -> tuple[str, str, str]:
    row = (run.cell(bom_line_sql(str(bom), 10)).split("|") + [""] * 5)[:5]
    return row[2], row[3], row[4]


def _aux_edit(run: _Run, bom: int, aux: str) -> str:
    before = _aux_row(run, bom)
    filled = before[0] != ""
    if not filled:
        _expect(run.cell(bom_aux_sql(str(bom), 10, aux, _RATE)), "1", "SQL 补辅计量的行数")
        before = _aux_row(run, bom)
    _edit(run, bom, [{"op": "update", "sort_seq": 10, "base_qty_n": float(dec(_RATE) * 2)}])
    after = _aux_row(run, bom)
    _expect((after[0], dec(after[1]), dec(after[2])), (before[0], dec(before[1]), dec(before[2]) * 2), "改用量后的辅计量")
    return f"辅计量{'由 U8 填写' if filled else '由 SQL 补'}，改用量前后 {'/'.join(before)} → {'/'.join(after)}"


def _scrap_edit(run: _Run, bom: int) -> str:
    _expect(run.cell(scrap_seed_sql(str(bom), 20)), "3", "SQL 加分段损耗的行数")
    before = run.cells(scrap_sql(str(bom)))
    loaded = run.ok(_LOAD, {"type": _BOM, "id": bom}, "读取带分段损耗的物料清单")
    _expect([line.get("client_only") for line in loaded.get("lines") or []], ["0", "1"], "client_only")
    _edit(run, bom, [{"op": "update", "sort_seq": 10, "remark": MEMO}])
    _expect(run.cells(scrap_sql(str(bom))), before, "改别的行后的分段损耗")
    _edit(run, bom, [{"op": "update", "sort_seq": 20, "remark": MEMO, "base_qty_n": 3}])
    _expect(run.cells(scrap_sql(str(bom))), before, "改本行后的分段损耗")
    _edit(run, bom, [{"op": "update", "sort_seq": 20, "comp_scrap": 5}])
    _expect(run.cells(scrap_sql(str(bom))), before, "改本行损耗率后的分段损耗")
    orphans = run.cell(scrap_orphans_sql())
    _edit(run, bom, [{"op": "delete", "sort_seq": 20}])
    return f"分段损耗 {len(before)} 段不变；删行前后残留 {orphans} → {run.cell(scrap_orphans_sql())}"


def _aux_scrap(run: _Run, made: Made) -> tuple[str, str]:
    parts = run.pick(mo_alloc_pick_sql(), 5)
    if parts is None:
        return "N/A", "账套挑不到自制母件模板和两个免检的简单子件"
    parent = made_inventory(run, made, parts[0], "9196", _PARENT_FLAGS)
    child, aux = _aux_child(run, made, parts[1])
    bom = _new(run, {"inv_code": parent, "version_desc": MEMO}, [_comp(child, 10, float(_RATE)), _comp(parts[2], 20)], "物料清单")
    notes = [_aux_edit(run, bom, aux), _scrap_edit(run, bom)]
    run.settle(1)
    _expect(run.cell(gone_sql(str(bom))), "0", "删除后的残留")
    return "PASS", "；".join(notes)


# ---- 登记 ----


def bom_alternate(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _alternate)


def bom_free_items(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _free_items)


def bom_edit_aux_scrap(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _aux_scrap)


BOM_ALT_OPS = {"bom_alternate": bom_alternate, "bom_free_items": bom_free_items, "bom_edit_aux_scrap": bom_edit_aux_scrap}


def _case(name: str, title: str, op: str, extra: tuple[str, ...] = ()) -> CaseSpec:
    tags = frozenset(("bom", "new:bom", "w:bom", "arc:inventory", *extra))
    routes = (ARC_CREATE, _CREATE, _LOAD, _UPDATE, _DELETE, ARC_DELETE)
    routes += (_VERIFY, _LIST) if op == "bom_alternate" else ()
    return CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=tags, routes=routes, observe=True)


def bom_alt_cases() -> list[CaseSpec]:
    return [
        _case("bom-alternate", "替代 BOM 新增、读取、列表、修改、审核、弃审、删除，生产订单按替代标识展开，标准 BOM 不变",
              "bom_alternate", ("new:production_order", "w:production_order")),
        _case("bom-free-items", "母件、子件、替代料带自由项的物料清单：新增、修改、加行后物料的自由项不变", "bom_free_items"),
        _case("bom-edit-aux-scrap", "带辅计量的行改用量后辅用量重算；带分段损耗的清单修改后分段不变",
              "bom_edit_aux_scrap", ("arc:unit", "arc:unit_group")),
    ]
