"""不合格品记录单（scrap_record）、不合格品处理单（scrap_disposal）回归用例，全程自建自删。

scrap-record-create-delete / scrap-disposal-create-delete：新增预演不落库 → 新增两行 → 读取，按另一种类型读取 404 →
  列表按主键能查到 → 删除后读取 404；缺仓库 400、负数量 400。
scrap-record-update / scrap-disposal-update：改表头、改行、加行、删行，回读数量与金额。
scrap-record-verify：审核预演 rollback → 审核加不合格品数量、生成未审核的其他出库单 → 已审核修改、删除 409 → 生成单不能删除 →
  审核生成单（减现存量）→ 记录单弃审 409 → 弃审生成单 → 弃审记录单，三个数量回到原值。
scrap-disposal-verify：处理数量超过不合格品数量 409；审核减不合格品数量，处理后记录单弃审 409（U8 拒绝），弃审回到原值。
scrap-record-verify-batch：批次、保质期存货，生成单带批号和生产、失效日期；缺批号 409。
scrap-record-verify-aux：辅计量存货（自建换算组和存货），件数按换算率补，生成单带件数。
scrap-record-verify-bin：货位仓库，生成单没有货位时审核 409，指定货位后可以审核。
scrap-record-verify-check-on：临时打开选项「不合格记录审核时改现存」（ST / bScrapCheck），审核、弃审后选项原样恢复，独占。
"""

from __future__ import annotations

from datetime import date, timedelta
from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import with_restore
from co.e2e.casespec.made_inv import Made, made_guard, made_inventory
from co.e2e.casespec.mo_alloc import _aux_child
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_check_verify import pick_sql, rd_style_sql
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_scrap_sql import bin_pick_sql, check_option_set_sql, check_option_sql, lines_sql, made_sql, option_value, stock_sql

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_LIST = "/v1/vouchers/list"
RECORD = "scrap_record"
DISPOSAL = "scrap_disposal"
_OUT = "other_out"
_MEMO = "CO桥不合格品回归"
_SHELF = {"bInvBatch": 1, "bInvQuality": 1, "iMassDate": 30, "cMassUnit": 3, "bSerial": 0, "bPropertyCheck": 0}
_BATCH = "E2ESCRAP1"
_AUX_QTY = "4.691356"  # 辅计量换算率 2.345678 的两件


# ---- 共用步骤 ----


def _picked(run: _Run) -> tuple[str, str, str, str]:
    """仓库、两种存货、出库收发类别。"""
    parts, style = run.pick(pick_sql(), 3), run.pick(rd_style_sql(), 2)
    if parts is None or style is None:
        raise _NotApplicable("挑不到有合适存货的仓库或末级收发类别")
    return parts[0], parts[1], parts[2], style[1]


def _head(wh: str, style: str) -> dict:
    return {"coutwhcode": wh, "cordcode": style, "cmemo": _MEMO}


def _new(run: _Run, kind: str, head: dict, lines: list[dict]) -> int:
    doc = run.made(_CREATE, {"type": kind, "head": head, "lines": lines}, "新增" + kind)
    run.drop(kind, doc)
    return doc


def _refused(run: _Run, route: str, body: dict, want: tuple[int, str, str], what: str) -> None:
    status, payload = run.send(route, body)
    message = str(payload.get("message") or "")
    if status != want[0] or payload.get("code") != want[1] or want[2] not in message:
        raise _Fail(f"{what}应 {want[0]} {want[1]}「{want[2]}」，实际 {status} {payload.get('code')} {message}"[:240])


def _act(run: _Run, kind: str, doc: int, action: str) -> dict:
    return run.ok(_VERIFY, {"type": kind, "id": doc, "action": action}, f"{kind} {action}")


def _audit(run: _Run, kind: str, doc: int) -> dict:
    payload = _act(run, kind, doc, "verify")
    run.unverify(kind, doc)
    return payload


def _stock(run: _Run, wh: str, inv: str, batch: str = "") -> tuple[Decimal, ...]:
    return tuple(_dec(part) for part in run.cell(stock_sql(wh, inv, batch)).split("|"))


def _moved(run: _Run, at: tuple[str, ...], old: tuple[Decimal, ...], diff: tuple[int, int, int], what: str) -> None:
    """现存量、待发数量、不合格品数量相对 old 的变化。"""
    got = _stock(run, *at)
    want = tuple(a + b for a, b in zip(old, diff, strict=True))
    if got != want:
        raise _Fail(f"{what}后现存量 / 待发 / 不合格品数量应为 {[str(n) for n in want]}，实际 {[str(n) for n in got]}")


def _made(run: _Run, doc: int, payload: dict, want: list[tuple[str, str, int | str]]) -> list[list[str]]:
    """生成的其他出库单恰好一张，行（存货、批号、数量）与响应 generated 都相符。"""
    rows = [cell.split("|") for cell in run.cells(made_sql(doc))]
    got = [(r[6], r[7], _dec(r[8])) for r in rows]
    if got != [(inv, batch, Decimal(qty)) for inv, batch, qty in want] or len({r[0] for r in rows}) != 1:
        raise _Fail(f"生成的其他出库单不符：{rows}"[:240])
    if any(r[2:4] != ["不合格品", "不合格品"] for r in rows):
        raise _Fail(f"生成单来源、业务类型不符：{rows}"[:240])
    if [(g.get("type"), str(g.get("id"))) for g in payload.get("generated") or []] != [(_OUT, rows[0][0])]:
        raise _Fail(f"响应 generated 不符：{payload.get('generated')}"[:240])
    return rows


# ---- 新增、读取、删除、修改 ----


def _create_delete(run: _Run, kind: str) -> tuple[str, str]:
    wh, first, second, style = _picked(run)
    lines = [{"cinvcode": first, "iquantity": 2, "iunitcost": 3}, {"cinvcode": second, "iquantity": 1}]
    body = {"type": kind, "head": _head(wh, style), "lines": lines}
    dry = run.ok(_CREATE, {**body, "dry_run": True}, "预演新增")
    if dry.get("mode") != "rollback":
        raise _Fail(f"新增预演应为 rollback：{dry.get('mode')}")
    _refused(run, _CREATE, {**body, "head": {}}, (400, "bad_request", "coutwhcode"), "缺仓库")
    minus = [{"cinvcode": first, "iquantity": -1}]
    _refused(run, _CREATE, {**body, "lines": minus}, (400, "bad_request", "数量必须大于 0"), "负数量")
    doc = _new(run, kind, _head(wh, style), lines)
    read = run.ok(_LOAD, {"type": kind, "id": doc}, "读取")
    if len(read.get("lines") or []) != 2 or read["head"].get("coutwhcode") != wh:
        raise _Fail("读取的仓库或行数不符")
    other = DISPOSAL if kind == RECORD else RECORD
    _refused(run, _LOAD, {"type": other, "id": doc}, (404, "not_found", ""), "按另一种类型读取")
    page = run.ok(_LIST, {"type": kind, "filter": {"wh_code": wh, "verified": False}, "after": doc - 1, "limit": 200}, "列表")
    if doc not in [item.get("id") for item in page.get("items") or []]:
        raise _Fail("列表里没有新单据")
    run.settle(1)
    _refused(run, _LOAD, {"type": kind, "id": doc}, (404, "not_found", ""), "删除后读取")
    return "PASS", f"{kind}({doc}) 新增、读取、列表、删除，缺仓库与负数量被拒"


def _update(run: _Run, kind: str) -> tuple[str, str]:
    wh, first, second, style = _picked(run)
    doc = _new(run, kind, _head(wh, style), [{"cinvcode": first, "iquantity": 1, "iunitcost": 3}, {"cinvcode": second, "iquantity": 1}])
    ids = [int(cell.split("|")[0]) for cell in run.cells(lines_sql(doc))]
    change = {"op": "update", "line_id": ids[0], "iquantity": 2}
    if kind == DISPOSAL:
        change.update(cdealmode="返修", cdealplace="车间", ddealdate=run.env.today)
    lines = [change, {"op": "delete", "line_id": ids[1]}, {"op": "add", "cinvcode": second, "iquantity": 4}]
    body = {"type": kind, "id": doc, "head": {"cmemo": _MEMO + "改"}, "lines": lines}
    run.ok(_UPDATE, {**body, "dry_run": True}, "预演修改")
    run.ok(_UPDATE, body, "修改")
    rows = [cell.split("|") for cell in run.cells(lines_sql(doc))]
    got = [(r[1], _dec(r[2]), _dec(r[4])) for r in rows]
    if got != [(first, Decimal(2), Decimal(6)), (second, Decimal(4), Decimal(0))]:
        raise _Fail(f"修改后的行不符：{rows}"[:240])
    if kind == DISPOSAL and rows[0][5:7] != ["返修", "车间"]:
        raise _Fail(f"处理方式、处理地点不符：{rows[0]}")
    read = run.ok(_LOAD, {"type": kind, "id": doc}, "读取")
    if read["head"].get("cmemo") != _MEMO + "改":
        raise _Fail("表头备注没有改")
    run.settle(1)
    return "PASS", f"{kind}({doc}) 改表头、改行、加行、删行"


# ---- 审核、弃审 ----


def _record_verify(run: _Run) -> tuple[str, str]:
    wh, inv, _other, style = _picked(run)
    old = _stock(run, wh, inv)
    doc = _new(run, RECORD, _head(wh, style), [{"cinvcode": inv, "iquantity": 2}])
    _moved(run, (wh, inv), old, (0, 0, 0), "新增记录单")
    dry = run.ok(_VERIFY, {"type": RECORD, "id": doc, "action": "verify", "dry_run": True}, "预演审核")
    if dry.get("mode") != "rollback" or run.cells(made_sql(doc)):
        raise _Fail("审核预演应回滚且不留生成单")
    rows = _made(run, doc, _audit(run, RECORD, doc), [(inv, "", 2)])
    if rows[0][4:6] != [style, "0"]:
        raise _Fail(f"生成单应带收发类别 {style} 且未审核：{rows[0]}")
    _moved(run, (wh, inv), old, (0, 2, 2), "审核记录单")
    done = (409, "state_mismatch", "单据已审核")
    _refused(run, _UPDATE, {"type": RECORD, "id": doc, "head": {"cmemo": "改"}}, done, "已审核修改")
    _refused(run, _DELETE, {"type": RECORD, "id": doc}, done, "已审核删除")
    made = int(rows[0][0])
    _refused(run, _DELETE, {"type": _OUT, "id": made}, (409, "state_mismatch", "不合格品记录单"), "删除生成单")
    _audit(run, _OUT, made)
    _moved(run, (wh, inv), old, (-2, 0, 2), "审核生成单")
    undo = {"type": RECORD, "id": doc, "action": "unverify"}
    _refused(run, _VERIFY, undo, (409, "state_mismatch", "请先弃审"), "生成单已审核时弃审记录单")
    run.settle(2)
    if run.cells(made_sql(doc)):
        raise _Fail("弃审后仍有生成的其他出库单")
    _moved(run, (wh, inv), old, (0, 0, 0), "弃审记录单")
    run.settle(1)
    return "PASS", f"记录单({doc}) 审核生成其他出库单({made})，现存量、待发、不合格品数量变化与弃审回退均符合"


def _disposal_verify(run: _Run) -> tuple[str, str]:
    wh, inv, _other, style = _picked(run)
    old = _stock(run, wh, inv)
    record = _new(run, RECORD, _head(wh, style), [{"cinvcode": inv, "iquantity": 2}])
    _audit(run, RECORD, record)
    over = _new(run, DISPOSAL, _head(wh, style), [{"cinvcode": inv, "iquantity": int(old[2]) + 3}])
    shortage = "不能超不合格品现存量"
    _refused(run, _VERIFY, {"type": DISPOSAL, "id": over, "action": "verify"}, (409, "u8_rejected", shortage), "超量审核处理单")
    _moved(run, (wh, inv), old, (0, 2, 2), "超量审核被拒")
    run.settle(1)
    doc = _new(run, DISPOSAL, _head(wh, style), [{"cinvcode": inv, "iquantity": 1 + int(old[2])}])
    payload = _audit(run, DISPOSAL, doc)
    if payload.get("generated"):
        raise _Fail("处理单审核不应生成单据")
    _moved(run, (wh, inv), old, (0, 2, 1 - int(old[2])), "审核处理单")
    undo = {"type": RECORD, "id": record, "action": "unverify"}
    _refused(run, _VERIFY, undo, (409, "u8_rejected", shortage), "已处理的记录单弃审")
    run.settle(1)
    _moved(run, (wh, inv), old, (0, 2, 2), "弃审处理单")
    run.settle(3)
    _moved(run, (wh, inv), old, (0, 0, 0), "弃审记录单")
    return "PASS", f"处理单({doc}) 审核减不合格品数量，超量与已处理的记录单弃审被 U8 拒绝"


def _record_batch(run: _Run, made: Made) -> tuple[str, str]:
    wh, template, _other, style = _picked(run)
    inv = made_inventory(run, made, template, "9196", _SHELF)
    into = run.pick(rd_style_sql(), 2)
    day = run.env.today
    due = (date.fromisoformat(day) + timedelta(days=30)).isoformat()
    line = {"cinvcode": inv, "iquantity": 5, "cbatch": _BATCH, "dmadedate": day, "dvdate": due}
    head = {"ddate": day, "cwhcode": wh, "crdcode": into[0], "cmemo": _MEMO}
    _audit(run, "other_in", _new(run, "other_in", head, [line]))
    bare = {"type": RECORD, "head": _head(wh, style), "lines": [{"cinvcode": inv, "iquantity": 2}]}
    _refused(run, _CREATE, bare, (409, "u8_rejected", "批号"), "批次存货缺批号")
    old = _stock(run, wh, inv, _BATCH)
    doc = _new(run, RECORD, _head(wh, style), [{**line, "iquantity": 2}])
    rows = _made(run, doc, _audit(run, RECORD, doc), [(inv, _BATCH, 2)])
    if rows[0][10:12] != [day, due]:
        raise _Fail(f"生成单的生产、失效日期应为 {day}、{due}：{rows[0]}")
    _moved(run, (wh, inv, _BATCH), old, (0, 2, 2), "审核记录单")
    run.settle(2)
    _moved(run, (wh, inv, _BATCH), old, (0, 0, 0), "弃审记录单")
    return "PASS", "批次、保质期存货：生成单带批号和生产、失效日期，弃审回退"


def _record_aux(run: _Run, made: Made) -> tuple[str, str]:
    wh, template, _other, style = _picked(run)
    inv, unit = _aux_child(run, made, template)
    into = run.pick(rd_style_sql(), 2)
    line = {"cinvcode": inv, "iquantity": float(_AUX_QTY), "cassunit": unit}
    head = {"ddate": run.env.today, "cwhcode": wh, "crdcode": into[0], "cmemo": _MEMO}
    _audit(run, "other_in", _new(run, "other_in", head, [line]))
    doc = _new(run, RECORD, _head(wh, style), [line])
    rows = _made(run, doc, _audit(run, RECORD, doc), [(inv, "", _AUX_QTY)])
    if _dec(rows[0][9]) != 2:
        raise _Fail(f"生成单件数应为 2：{rows[0]}")
    _audit(run, _OUT, int(rows[0][0]))
    run.settle(3)
    return "PASS", f"辅计量存货：{_AUX_QTY} 折 2 件，生成单带件数"


def _record_bin(run: _Run) -> tuple[str, str]:
    parts, style = run.pick(bin_pick_sql(), 3), run.pick(rd_style_sql(), 2)
    if parts is None or style is None:
        raise _NotApplicable("挑不到货位仓库里有货位存量的普通存货")
    wh, inv, position = parts
    old = _stock(run, wh, inv)
    doc = _new(run, RECORD, _head(wh, style[1]), [{"cinvcode": inv, "iquantity": 1}])
    rows = _made(run, doc, _audit(run, RECORD, doc), [(inv, "", 1)])
    made, line = int(rows[0][0]), int(rows[0][1])
    _refused(run, _VERIFY, {"type": _OUT, "id": made, "action": "verify"}, (409, "u8_rejected", "没有指定货位"), "生成单缺货位审核")
    run.ok(_UPDATE, {"type": _OUT, "id": made, "lines": [{"op": "update", "line_id": line, "cposition": position}]}, "生成单指定货位")
    _audit(run, _OUT, made)
    _moved(run, (wh, inv), old, (-1, 0, 1), "审核生成单")
    run.settle(3)
    _moved(run, (wh, inv), old, (0, 0, 0), "弃审记录单")
    return "PASS", f"货位仓库 {wh}：生成单指定货位后审核，弃审回退"


def _check_on_body(run: _Run) -> tuple[str, str]:
    """选项打开时与关闭时相同：现存量仍在生成的其他出库单审核后才减。"""
    wh, inv, _other, style = _picked(run)
    old = _stock(run, wh, inv)
    doc = _new(run, RECORD, _head(wh, style), [{"cinvcode": inv, "iquantity": 2}])
    _moved(run, (wh, inv), old, (0, 0, 0), "新增记录单")
    rows = _made(run, doc, _audit(run, RECORD, doc), [(inv, "", 2)])
    if rows[0][5] != "0":
        raise _Fail(f"生成的其他出库单应未审核：{rows[0]}")
    _moved(run, (wh, inv), old, (0, 2, 2), "审核记录单")
    _audit(run, _OUT, int(rows[0][0]))
    _moved(run, (wh, inv), old, (-2, 0, 2), "审核生成单")
    run.settle(3)
    _moved(run, (wh, inv), old, (0, 0, 0), "弃审记录单")
    return "PASS", f"bScrapCheck 打开：记录单({doc}) 审核、弃审与关闭时相同"


def _restore(run: _Run, before: str) -> str:
    """before 是改动前 check_option_sql 的整行；恢复后必须一字不差。"""
    run.cell(check_option_set_sql(option_value(before.split("|")[1]), "True"))
    got = run.cell(check_option_sql())
    return "" if got == before else f"选项 bScrapCheck 应改回 {before}，实际 {got}"


def _check_on(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = _Run(env, spec)
    before = run.cell(check_option_sql())
    if not before.startswith("1|"):
        return "N/A", "库存选项 bScrapCheck 不是恰好一行，不动选项"
    old = option_value(before[2:])

    def body() -> tuple[str, str]:
        if (old or "").strip() != "True" and run.cell(check_option_set_sql("True", old)) != "1":
            return "FAIL", "临时打开 bScrapCheck 应改 1 行"
        return _guard(env, spec, _check_on_body)

    return with_restore(body, (("恢复 bScrapCheck", lambda: _restore(run, before)),))


# ---- 登记 ----


def _op(fn, *args):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, lambda run: fn(run, *args))

    return run_op


def _made_op(fn):
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return made_guard(env, spec, fn)

    return run_op


STOCK_SCRAP_OPS = {
    "scrap_record_create_delete": _op(_create_delete, RECORD),
    "scrap_record_update": _op(_update, RECORD),
    "scrap_record_verify": _op(_record_verify),
    "scrap_record_verify_batch": _made_op(_record_batch),
    "scrap_record_verify_aux": _made_op(_record_aux),
    "scrap_record_verify_bin": _op(_record_bin),
    "scrap_record_verify_check_on": _check_on,
    "scrap_disposal_create_delete": _op(_create_delete, DISPOSAL),
    "scrap_disposal_update": _op(_update, DISPOSAL),
    "scrap_disposal_verify": _op(_disposal_verify),
}

_TITLES = {
    "scrap-record-create-delete": "不合格品记录单新增、读取、列表、删除；缺仓库、负数量被拒",
    "scrap-record-update": "不合格品记录单改表头、改行、加行、删行",
    "scrap-record-verify": "不合格品记录单审核生成其他出库单，核对现存量、待发、不合格品数量，弃审删除生成单",
    "scrap-record-verify-batch": "批次、保质期存货的不合格品记录单审核、弃审",
    "scrap-record-verify-aux": "辅计量存货的不合格品记录单：件数按换算率补，生成单带件数",
    "scrap-record-verify-bin": "货位仓库的不合格品记录单：生成单指定货位后审核",
    "scrap-record-verify-check-on": "临时打开「不合格记录审核时改现存」，审核、弃审不合格品记录单",
    "scrap-disposal-create-delete": "不合格品处理单新增、读取、列表、删除；缺仓库、负数量被拒",
    "scrap-disposal-update": "不合格品处理单改表头、改行、加行、删行，处理方式等文本照写",
    "scrap-disposal-verify": "不合格品处理单审核减不合格品数量，超量被拒，弃审回退",
}


def stock_scrap_cases() -> list[CaseSpec]:
    tags = frozenset(("new:" + RECORD, "w:" + RECORD, "new:" + DISPOSAL, "w:" + DISPOSAL, "new:other_out", "stock", "arc:inventory"))
    routes = (_CREATE, _UPDATE, _VERIFY, _DELETE, _LOAD, _LIST)
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=name.replace("-", "_"), id_from="none"),), True,
                 tags=tags, routes=routes, exclusive=name == "scrap-record-verify-check-on")
        for name, title in _TITLES.items()
    ]
