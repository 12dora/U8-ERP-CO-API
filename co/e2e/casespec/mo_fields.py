"""生产订单的计划字段、自定义项、子件附加字段和增删订单行（可选）。都新建生产订单，用完删除。

- mo-create-plan-fields：一张四行的订单，计划数量 3（数量 1）、提前期 2，行供应类型 1、2、3、5 各一行，回读照写；
  另建一张带子件的非标准订单，子件批号照写。
- mo-update-head-defines：未审核、已审核各一轮：表头文本、日期、整数、数四种自定义项和行上数、整数、日期自定义项
  写入并回读，再送空串清空；只改表头自定义项时子件不变。
- mo-components-extras：自建启用自由项 1、固定换算率的存货作子件：新增时给批号、自由项、辅计量 → 改件数、批号、自由项 →
  清空；其余子件不变；存货改为结构自由项后，没有物料的组合 409。
- mo-update-lines：预演新增行不改单据 → 新增一行（行号接最大行号、按物料清单展开子件）→ 一次请求里删旧行、加新行、改另一行 →
  删光全部行 400、审核后增删行 409；没动的行 MoDId、子件 AllocateId 不变，删掉的行没有残留。
步骤 kind 为 "custom"，sql_name 是操作名（MO_FIELDS_OPS 并入 ops_run）；中途失败由 _guard / made_guard 清理，快照还原兜底。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import ARC_CREATE, ARC_DELETE, Made, made_guard, made_inventory
from co.e2e.casespec.made_inv_sql import inv_flags_sql, inv_units_sql, mo_alloc_pick_sql
from co.e2e.casespec.mo_alloc import made_unit_group
from co.e2e.casespec.mo_create import moc_new
from co.e2e.casespec.mo_fields_sql import COMP_COLS, HEAD_COLS, LINE_COLS, comp_sql, head_sql, line_left_sql, line_sql, part_sql, subs_left_sql
from co.e2e.casespec.mo_subs_replace_sql import subs_pick_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _Run

_MO = "production_order"
CREATE = "/v1/vouchers/create"
UPDATE = "/v1/vouchers/update"
VERIFY = "/v1/vouchers/verify"
DELETE = "/v1/vouchers/delete"
NAMES = ("mo-create-plan-fields", "mo-update-head-defines", "mo-components-extras", "mo-update-lines")
_RATE = 2.5
_CHILD = {"bBomSub": 1, "bBomMain": 0, "bPropertyCheck": 0, "bInvBatch": 0, "bInvQuality": 0, "bSerial": 0, "bFree1": 1}
_HEAD = {"define1": "e2e文本", "define4": "2026-01-15", "define5": 3, "define7": 1.5}
_HEAD_READ = {"Define1": "e2e文本", "Define4": "2026-01-15 00:00:00", "Define5": "3", "Define7": "1.5"}
_LINE = {"define26": 2.25, "define34": 4, "define36": "2026-01-16 08:30:00"}
_LINE_READ = {"Define26": "2.25", "Define34": "4", "Define36": "2026-01-16 08:30:00"}

Row = dict[str, str]


# ---- 回读 ----


def _read(run: _Run, query: str, cols: tuple[str, ...]) -> list[Row]:
    rows = []
    for cell in run.cells(query):
        parts = cell.split("|")
        if len(parts) != len(cols):
            raise _Fail("回读格式不对：" + cell[:80])
        rows.append({col.split(":")[1]: _plain(col, part) for col, part in zip(cols, parts, strict=True)})
    return rows


def _plain(col: str, text: str) -> str:
    return format(Decimal(text).normalize(), "f") if col.startswith("n:") and text else text.strip()


def _head(run: _Run, mo: int) -> Row:
    return _read(run, head_sql(mo), HEAD_COLS)[0]


def _lines(run: _Run, mo: int) -> list[Row]:
    return _read(run, line_sql(mo), LINE_COLS)


def _comps(run: _Run, mo: int) -> dict[str, Row]:
    return {row["AllocateId"]: row for row in _read(run, comp_sql(mo), COMP_COLS)}


def _want(row: Row, want: Row, what: str) -> None:
    bad = [f"{key} 应为 {value or '空'}，实际 {row.get(key) or '空'}" for key, value in want.items() if row.get(key) != value]
    if bad:
        raise _Fail(what + "：" + "；".join(bad))


def _same(now: object, old: object, what: str) -> None:
    if now != old:
        raise _Fail(f"{what} 有变化：{old} → {now}"[:220])


# ---- 请求 ----


def _create(run: _Run, lines: list[dict]) -> int:
    body = moc_new(run.env)
    body["lines"] = [dict(body["lines"][0], **line) for line in lines]
    mo = run.made(CREATE, body, "新建生产订单")
    run.drop(_MO, mo)
    return mo


def _update(run: _Run, mo: int, what: str, changed: int = 1, **body: object) -> dict:
    payload = run.ok(UPDATE, {"type": _MO, "id": mo, **body}, what)
    if payload.get("changed") != changed:
        raise _Fail(f"{what}：changed 应为 {changed}，实际 {payload.get('changed')}")
    return payload


def _refused(run: _Run, mo: int, lines: list[dict], want: tuple[int, str], what: str) -> None:
    status, payload = run.send(UPDATE, {"type": _MO, "id": mo, "lines": lines})
    if (status, payload.get("code")) != want:
        raise _Fail(f"{what} 应 {want[0]} {want[1]}，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])


def _verify(run: _Run, mo: int) -> None:
    run.ok(VERIFY, {"type": _MO, "id": mo, "action": "verify"}, "审核生产订单")
    run.unverify(_MO, mo)


# ---- 用例 ----


def _plan_fields(run: _Run) -> tuple[str, str]:
    kinds = ("1", "2", "3", "5")
    mo = _create(run, [{"mrp_qty": 3, "lead_time": 2, "wip_type": int(kind)} for kind in kinds])
    for row, kind in zip(_lines(run, mo), kinds, strict=True):
        _want(row, {"Qty": "1", "MrpQty": "3", "LeadTime": "2", "WIPType": kind}, f"供应类型 {kind} 的行")
    seen = sorted({(row["MoDId"], row["WIPType"]) for row in _comps(run, mo).values()})
    sub = run.cell(subs_pick_sql(run.env.bag["moc_inv"])).split("|")[0].strip()
    note = "没有可做子件的存货，子件批号未测"
    if sub:
        lot = _create(run, [{"mo_class": 2, "components": [{"inv_code": sub, "qty": 2, "lot_no": "E2E-LOT"}]}])
        _want(next(iter(_comps(run, lot).values())), {"LotNo": "E2E-LOT", "Qty": "2"}, "子件")
        run.settle(1)
        note = "子件批号照写"
    run.settle(1)
    return "PASS", f"计划数量、提前期、供应类型 1/2/3/5 照写；子件供应类型 {'，'.join(kind for _line, kind in seen)}；{note}"


def _defines_round(run: _Run, mo: int, state: str) -> None:
    line = int(_lines(run, mo)[0]["MoDId"])
    comps = _comps(run, mo)
    _update(run, mo, state + "写表头自定义项", head=_HEAD)
    _want(_head(run, mo), _HEAD_READ, state + "表头")
    _update(run, mo, state + "写行自定义项", lines=[{"op": "update", "line_id": line, **_LINE}])
    _want(_lines(run, mo)[0], _LINE_READ, state + "行")
    _want(_head(run, mo), _HEAD_READ, state + "改行后的表头")
    blank = {"op": "update", "line_id": line, **dict.fromkeys(_LINE, "")}
    _update(run, mo, state + "清空自定义项", head=dict.fromkeys(_HEAD, ""), lines=[blank])
    _want(_head(run, mo), dict.fromkeys(_HEAD_READ, ""), state + "清空后的表头")
    _want(_lines(run, mo)[0], dict.fromkeys(_LINE_READ, ""), state + "清空后的行")
    _same(_comps(run, mo), comps, state + "子件")


def _head_defines(run: _Run) -> tuple[str, str]:
    mo = _create(run, [{}])
    _defines_round(run, mo, "未审核")
    _verify(run, mo)
    _defines_round(run, mo, "已审核")
    _want(_lines(run, mo)[0], {"Status": "3"}, "已审核订单改后")
    run.settle(2)
    return "PASS", "未审核、已审核订单的表头和行自定义项都能写入、清空，子件不变"


def _comp_edit(run: _Run, at: tuple[int, int], item: dict, want: Row, what: str) -> Row:
    """改一次子件并回读：目标子件等于 want，其余子件不变。at 是（订单, 行）。返回目标子件。"""
    mo, line = at
    before = _comps(run, mo)
    payload = _update(run, mo, what, lines=[{"op": "update", "line_id": line, "components": [item]}])
    done = [comp for row in payload["details"] for comp in row.get("components") or []]
    key = str(done[0]["allocate_id"])
    after = _comps(run, mo)
    _want(after[key], want, what)
    _same({k: v for k, v in after.items() if k != key}, {k: v for k, v in before.items() if k != key}, what + "：其余子件")
    return after[key]


def _extras(run: _Run, made: Made) -> tuple[str, str]:
    parts = run.pick(mo_alloc_pick_sql(), 5)
    if parts is None:
        return "N/A", "账套挑不到可作模板的简单子件"
    group, main, aux = made_unit_group(run, made, str(_RATE))
    inv = made_inventory(run, made, parts[1], "9194", _CHILD)
    if run.cell(inv_units_sql(inv, group, main, aux)) != "1":
        raise _Fail(f"新子件 {inv} 挂计量单位组没改到 1 行")
    mo = _create(run, [{"qty": 2}])
    line = int(_lines(run, mo)[0]["MoDId"])
    add = {"op": "add", "inv_code": inv, "qty": 5, "lot_no": "E2E-A", "free1": "e2eA", "aux_unit_code": aux}
    comp = _comp_edit(run, (mo, line), add, {"LotNo": "E2E-A", "Free1": "e2eA", "AuxUnitCode": aux, "ChangeRate": "2.5", "AuxQty": "2", "Qty": "5"}, "新增子件")
    part = run.cell(part_sql(int(comp["ComponentId"])))
    if part != f"{inv}|":
        raise _Fail(f"自由项不是结构自由项，子件物料应为 {inv}|，实际 {part}")
    base = {"op": "update", "allocate_id": int(comp["AllocateId"])}
    _comp_edit(run, (mo, line), {**base, "aux_qty": 4}, {"AuxQty": "4", "Qty": "10", "LotNo": "E2E-A", "ComponentId": comp["ComponentId"]}, "改件数")
    _comp_edit(run, (mo, line), {**base, "free1": "e2eB", "lot_no": "E2E-B"}, {"Free1": "e2eB", "LotNo": "E2E-B", "AuxQty": "4", "Qty": "10", "ComponentId": comp["ComponentId"]}, "改自由项")
    # 改行数量后子件的数量、件数同比例变。
    _update(run, mo, "改行数量", lines=[{"op": "update", "line_id": line, "qty": 4}])
    _want(_comps(run, mo)[comp["AllocateId"]], {"Qty": "20", "AuxQty": "8", "Free1": "e2eB", "LotNo": "E2E-B"}, "改行数量后的子件")
    blank = {**base, "lot_no": "", "aux_unit_code": "", "free1": ""}
    _comp_edit(run, (mo, line), blank, {"LotNo": "", "AuxUnitCode": "", "ChangeRate": "", "AuxQty": "", "Free1": "", "Qty": "20"}, "清空")
    # 改成结构自由项后，U8 要求这个组合已有物料。
    if run.cell(inv_flags_sql(inv, {"bConfigFree1": 1})) != "1":
        raise _Fail(f"新子件 {inv} 改结构自由项标志没改到 1 行")
    _refused(run, mo, [{"op": "update", "line_id": line, "components": [{**base, "free1": "e2eC"}]}], (409, "u8_rejected"), "没有物料的结构自由项")
    run.settle(1)
    return "PASS", f"子件 {inv}：批号、自由项、辅计量新增、修改、清空，其余子件不变；没有物料的结构自由项组合 409"


def _pair(run: _Run, mo: int) -> tuple[list[Row], dict[str, Row]]:
    return _lines(run, mo), _comps(run, mo)


def _of(comps: dict[str, Row], line: str) -> dict[str, Row]:
    return {key: row for key, row in comps.items() if row["MoDId"] == line}


def _shape(comps: dict[str, Row]) -> list[tuple[str, str]]:
    return sorted((row["InvCode"], row["Qty"]) for row in comps.values())


def _swap(run: _Run, mo: int, fresh: dict) -> str:
    """一次请求：删第 1 行、改第 2 行备注类字段、再加一行。"""
    lines, comps = _pair(run, mo)
    gone, kept = lines[0], lines[1]
    body = [{"op": "delete", "line_id": int(gone["MoDId"])}, {"op": "update", "line_id": int(kept["MoDId"]), "define22": "改"},
            {"op": "add", **fresh}]
    _update(run, mo, "删行、改行、加行", 3, lines=body)
    now, after = _pair(run, mo)
    if [row["SortSeq"] for row in now] != ["2", "3"]:
        raise _Fail(f"行号应为 2、3，实际 {[row['SortSeq'] for row in now]}")
    _same(now[0], dict(kept, Define22="改"), "只改自定义项的行")
    _same(_of(after, kept["MoDId"]), _of(comps, kept["MoDId"]), "没动的子件")
    left = run.cell(line_left_sql(int(gone["MoDId"])))
    subs = run.cell(subs_left_sql([int(key) for key in _of(comps, gone["MoDId"])]))
    if (left, subs) != ("0", "0"):
        raise _Fail(f"删掉的行还有残留：行、日程、子件 {left}，替代料 {subs}")
    return gone["MoDId"]


def _update_lines(run: _Run) -> tuple[str, str]:
    mo = _create(run, [{}])
    before = _pair(run, mo)
    fresh = {**moc_new(run.env)["lines"][0], "qty": 2, "mrp_qty": 3, "lead_time": 1, "define26": 1.5}
    dry = run.ok(UPDATE, {"type": _MO, "id": mo, "lines": [{"op": "add", **fresh}], "dry_run": True}, "预演新增行")
    if dry.get("dry_run") is not True:
        raise _Fail("预演响应应带 dry_run=true")
    _same(_pair(run, mo), before, "预演后")
    _update(run, mo, "新增行", lines=[{"op": "add", **fresh}])
    lines, comps = _pair(run, mo)
    _same(lines[0], before[0][0], "原有行")
    _want(lines[1], {"SortSeq": "2", "Qty": "2", "Status": before[0][0]["Status"], "MrpQty": "3", "LeadTime": "1", "Define26": "1.5"}, "新增的行")
    old = _of(comps, lines[0]["MoDId"])
    _same(old, before[1], "原有子件")
    twice = sorted((inv, format((Decimal(qty) * 2).normalize(), "f")) for inv, qty in _shape(old))
    made = _shape(_of(comps, lines[1]["MoDId"]))
    if len(made) != len(twice) or [inv for inv, _qty in made] != [inv for inv, _qty in twice]:
        raise _Fail(f"新增行的子件应与物料清单一致：{twice}，实际 {made}"[:220])
    gone = _swap(run, mo, fresh)
    ids = [int(row["MoDId"]) for row in _lines(run, mo)]
    _refused(run, mo, [{"op": "delete", "line_id": n} for n in ids], (400, "bad_request"), "删除全部行")
    _verify(run, mo)
    _refused(run, mo, [{"op": "delete", "line_id": ids[0]}], (409, "state_mismatch"), "审核后删除行")
    _refused(run, mo, [{"op": "add", **fresh}], (409, "state_mismatch"), "审核后新增行")
    run.settle(2)
    return "PASS", f"新增行展开 {len(made)} 个子件（原行 {len(old)} 个）；删行 {gone} 无残留，没动的行和子件不变；删光 400、审核后 409"


# ---- 登记 ----


def mo_plan_fields(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _plan_fields)


def mo_head_defines(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _head_defines)


def mo_comp_extras(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return made_guard(env, spec, _extras)


def mo_update_lines(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _update_lines)


MO_FIELDS_OPS = {
    "mo_plan_fields": mo_plan_fields,
    "mo_head_defines": mo_head_defines,
    "mo_comp_extras": mo_comp_extras,
    "mo_update_lines": mo_update_lines,
}

_TITLES = (
    "生产订单新增带计划数量、提前期、行供应类型和子件批号，回读照写",
    "生产订单表头、行自定义项写入和清空（未审核、已审核），子件不变",
    "生产订单子件的批号、自由项、辅计量：新增、修改、清空，没有物料的结构自由项组合 409",
    "未审核生产订单新增、删除订单行：预演、展开子件、没动的行不变，删光 400、审核后 409",
)


def mo_fields_cases() -> list[CaseSpec]:
    cases = []
    for name, title, op in zip(NAMES, _TITLES, MO_FIELDS_OPS, strict=True):
        made = name == NAMES[2]
        tags = ("bom", "new:production_order", "w:production_order") + (("arc:inventory", "arc:unit", "arc:unit_group") if made else ())
        routes = (CREATE, UPDATE, VERIFY, DELETE) + ((ARC_CREATE, ARC_DELETE) if made else ())
        cases.append(CaseSpec(name, title, ("moc_inv", "moc_dept", "moc_type"), (Step("custom", sql_name=op, id_from="none"),), True,
                              optional=True, tags=frozenset(tags), routes=routes))
    return cases
