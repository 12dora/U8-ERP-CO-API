"""月底改码链路与已审核订单变更的补充用例（r130c）。全程自建自删，清理按建的倒序（stock_plus._guard）。

sale-order-change-shipped-fields：2 行订单（各 3 个）→ 发货单发第 1 行 2 个（审核）→ 先把第 1 行变更为 1 个 → 409 u8_rejected
  「发货」、订单不变 → 一次变更：第 1 行数量 2（= 已发货）、含税单价 +1（不写 cbdefine5：删除订单不清扩展表），表头换另一个业务员和部门
  （挑不到跳过），第 2 行换成同计量单位的存货 B → 200，仍已审核、有变更人，逐项回读，存货名称与项目随存货；发货单行（存货、数量、单价）不变。
sale-order-change-inv-shipped：订单 1 行 3 个、已全部发货（发货单已审核）→ 变更订单行存货 → 409 u8_rejected（U8 的
  「已经生成发货单，不可以修改存货及其属性」），订单、发货单不变；说明里记「u8 refused: 原文」。
recode-chain：订单 A 3 个 → 发货单（表头日期、发货地址、备注，行 cbdefine5）审核 → 出库单审核 → 删除已审核出库单 409
  state_mismatch → 弃审删出库单 → 弃审删发货单 → 订单变更存货 A→B（仍已审核）→ 照旧发货单的表头和行项目重新生成发货单并审核
  → 出库单审核。核对订单行、新发货单、新出库单都是 B、3 个，旧单据已没有，现存量 A 回到用例前、B 的变动等于当初 A 出库的变动。
dispatch-update-keeps-lines：订单 3 → 发货单 3（未审核）→ 修改加到 4 个 400 → 修改表头日期 +1 天（跨月时不改）、发货地址、备注，行仓库换另一个
  有货的仓库（挑不到则不改仓库、说明里写明）、数量 2 → iDLsID 不变、逐项回读 → 审核、弃审。
dispatch-change-qty-up-with-out：订单 5 → 发货单 2（审核）→ 出库单 2 → 修改发货单 409 → 变更为 3 带原因 → 200，仍已审核、
  变更原因落库，发货行累计出库仍 2。
步骤 kind 为 "custom"（RECODE_OPS 并入 ops_run）。挑不到数据记 N/A。回读 SQL 在 recode_sql。
"""

from __future__ import annotations

import os
from datetime import date, timedelta
from decimal import Decimal, InvalidOperation

from co.e2e.account_values import home_fields, tax_rate
from co.e2e.casespec import recode_sql as q
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.dispatch_line_bdefine_sql import kind_of
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dec, _dispatch, _Fail, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import out_qty_sql, safe_lot, so_line_sql
from co.e2e.casespec.voucher_change import _NO_DATA, _REASON, _brief, _changed, _op, _refused, _state, _unchanged

_CHANGE = "/v1/vouchers/change"
_UPDATE = "/v1/vouchers/update"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_GEN = "/v1/vouchers/generate"
_DELETE = "/v1/vouchers/delete"
_MEMO = "CO桥回归改码"
_DL_EXT = "DispatchLists_extradefine"
_PAIR_NA = "账套挑不到同一不管货位的仓库里可用量 >= 4、主计量单位相同的两种可销售简单存货"


# ---- 公用 ----


def _rows(run: _Run, query: str, cols: int, what: str) -> list[list[str]]:
    rows = [row.split("|") for row in run.cells(query)]
    if not rows or any(len(row) != cols for row in rows):
        raise _Fail(f"回读不到{what}")
    return rows


def _num(text: str) -> Decimal:
    return _dec(text)


def _verify(run: _Run, kind: str, doc: int) -> None:
    run.ok(_VERIFY, {"type": kind, "id": doc, "action": "verify"}, "审核" + kind)
    run.unverify(kind, doc)


def _gen_dl(run: _Run, so: int, line: dict, head: dict, verify: bool) -> int:
    """参照订单生成发货单（一行）；verify 时随即审核。"""
    dl = run.made(_GEN, {"type": "dispatch", "id": so, "head": head, "lines": [line]}, "参照订单生成发货单")
    run.drop("dispatch", dl)
    if verify:
        _verify(run, "dispatch", dl)
    return dl


def _ext(run: _Run, table: str) -> tuple[str, str] | None:
    """账套有 cbdefine5 时：(类型, 要写的值)；没有这一列或类型不认识时 None。"""
    parts = run.pick(q.ext_col_sql(table), 2)
    kind = kind_of(parts[0]) if parts else ""
    if not kind:
        return None
    if kind == "number":
        return kind, "7"
    if kind == "date":
        return kind, run.env.today
    width = int(parts[1]) if parts[1].lstrip("-").isdigit() else 0
    if width == 0:
        return None
    text = "E2E" + os.urandom(2).hex().upper()
    return kind, text[:width] if width > 0 else text


def _ext_same(run: _Run, table: str, line: str, ext: tuple[str, str]) -> str:
    """扩展表回读不等于期望值时返回说明，相等返回空串。"""
    got = run.cell(q.ext_val_sql(table, line, ext[0] == "date"))
    if ext[0] == "number":
        try:
            same = Decimal(got) == Decimal(ext[1])
        except InvalidOperation:
            same = False
    else:
        same = got.lower() == ext[1].lower()
    return "" if same else f"{table} {line} {q.EXT_COL} 应为 {ext[1]}，实际 {got or '空'}"


def _stock(run: _Run, wh: str, inv: str) -> Decimal:
    return _num(run.cell(q.stock_sql(wh, inv)))


def _names_follow(run: _Run, so: int, had: str, dl: int | None = None) -> None:
    """换存货后行上的存货名称与项目（存货核算大类）随存货：带项目的行数不变，编码、名称都是新存货的；从订单生成的发货单同样。"""
    now = run.cell(q.project_lines_sql(str(so)))
    if now != had:
        raise _Fail(f"订单带项目的行数应仍为 {had}，实际 {now}")
    for kind, doc in (("sale_order", so), ("dispatch", dl)):
        if doc is not None and (bad := run.cell(q.stale_names_sql(kind, str(doc)))) != "0":
            raise _Fail(f"{kind} {doc} 有 {bad} 行的存货名称或项目不是行上存货的")


def _two_line_so(run: _Run, parts: list[str]) -> int:
    cus, st, dep, person, inv = (safe_lot(part) for part in parts[:5])
    head = {
        "cCusCode": cus, "cSTCode": st, "cDepCode": dep, "cPersonCode": person, "cBusType": "普通销售",
        **home_fields(run.env.bag), "dDate": run.env.today, "cMemo": _MEMO,
    }
    pre = (date.fromisoformat(run.env.today) + timedelta(days=3)).isoformat()
    line = {"cInvCode": inv, "iQuantity": 3, "iTaxUnitPrice": 1, "iTaxRate": tax_rate(run.env.bag), "dPreDate": pre}
    so = run.made(_CREATE, {"type": "sale_order", "head": head, "lines": [dict(line), dict(line)]}, "新建 2 行销售订单")
    run.drop("sale_order", so)
    _verify(run, "sale_order", so)
    return so


# ---- 已审核订单变更：已发货行的数量、单价、自定义项，未发货行换存货，表头业务员 ----


def _fields_change(run: _Run, so: int, rows: list[list[str]], parts: list[str]) -> tuple[dict, list[str] | None]:
    alt = run.pick(q.person_sql(parts[3], parts[2]), 2)
    # 不写订单行 cbdefine5：删除销售订单目前不清 SO_SODetails_extradefine，写了会留下孤儿行。
    first = {"op": "update", "line_id": int(rows[0][0]), "iQuantity": 2, "iTaxUnitPrice": float(_num(rows[0][3]) + 1)}
    body = {"type": "sale_order", "id": so, "lines": [first, {"op": "update", "line_id": int(rows[1][0]), "cInvCode": parts[6]}]}
    if alt:
        body["head"] = {"cPersonCode": alt[0], "cDepCode": alt[1]}
    return body, alt


def _so_fields_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(q.pair_sql(), 7)
    if parts is None:
        return "N/A", _PAIR_NA
    so = _two_line_so(run, parts)
    rows = _rows(run, q.so_lines_sql(str(so)), q.SO_LINE_COLS, "订单行")
    dl, _line = _dispatch(run, so, safe_lot(parts[5]), 2, "")
    dl_before = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "发货单行")
    status, payload = run.send(_CHANGE, {"type": "sale_order", "id": so, "lines": [
        {"op": "update", "line_id": int(rows[0][0]), "iQuantity": 1}]})
    _refused(status, payload, "u8_rejected", "发货", "低于已发货数量的变更")
    _unchanged(run, "sale_order", so, 6)
    body, alt = _fields_change(run, so, rows, parts)
    had = run.cell(q.project_lines_sql(str(so)))
    status, payload = run.send(_CHANGE, body)
    if status != 200:
        raise _Fail(f"变更已发货订单应 200，实际 {_brief(status, payload)}")
    head = run.pick(q.so_head_sql(str(so)), 4)
    want_head = ["1", "1"] + (alt if alt else [parts[3], parts[2]])
    if head != want_head:
        raise _Fail(f"订单表头 已审核|有变更人|业务员|部门 应为 {want_head}，实际 {head}")
    got = _rows(run, q.so_lines_sql(str(so)), q.SO_LINE_COLS, "订单行")
    want = [(parts[4], Decimal(2), _num(rows[0][3]) + 1), (parts[6], Decimal(3), _num(rows[1][3]))]
    seen = [(row[1], _num(row[2]), _num(row[3])) for row in got]
    if seen != want:
        raise _Fail(f"订单行 存货|数量|含税单价 应为 {want}，实际 {seen}")
    _names_follow(run, so, had)
    dl_after = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "发货单行")
    if dl_after != dl_before:
        raise _Fail(f"订单变更后发货单行变了：{dl_before} → {dl_after}")
    note = "换业务员" if alt else "挑不到另一业务员，表头未改"
    return "PASS", f"订单 {so} 已发货行 3→2、单价 +1，第 2 行换 {parts[6]}；{note}；发货行单价仍 {dl_after[0][3]}"


def _so_inv_probe_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(q.pair_sql(), 7)
    if parts is None:
        return "N/A", _PAIR_NA
    inv_a, inv_b = parts[4], parts[6]
    so = _sale_order(run, parts, 3)
    dl, _line = _dispatch(run, so, safe_lot(parts[5]), 3, "")
    so_line = run.cell(so_line_sql(str(so)))
    status, payload = run.send(_CHANGE, {"type": "sale_order", "id": so, "lines": [
        {"op": "update", "line_id": int(so_line), "cInvCode": inv_b}]})
    # 实测：U8 拒绝「已经生成发货单，不可以修改存货及其属性」。
    _refused(status, payload, "u8_rejected", "不可以修改存货", "已发货订单行变更存货")
    so_inv = _rows(run, q.so_lines_sql(str(so)), q.SO_LINE_COLS, "订单行")[0][1]
    dl_inv = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "发货单行")[0][1]
    head = run.pick(q.so_head_sql(str(so)), 4)
    if so_inv != inv_a or dl_inv != inv_a or head is None or head[:2] != ["1", "0"]:
        raise _Fail(f"U8 拒绝后订单、发货单应不变（存货 {inv_a}、已审核、无变更人），实际 {so_inv}、{dl_inv}、{head}")
    return "PASS", f"u8 refused: {_brief(status, payload)}"


# ---- 月底改码：删出库单、删发货单、订单换存货、重新生成 ----


def _chain_first(run: _Run, parts: list[str]) -> dict:
    """订单 → 发货单（表头日期、发货地址、备注，行 cbdefine5）审核 → 出库单审核；记下旧单据的字段和出库前后 A 的现存量差。"""
    wh, inv_a = safe_lot(parts[5]), parts[4]
    seen: dict = {"stock": (_stock(run, wh, inv_a), _stock(run, wh, parts[6]))}
    so = _sale_order(run, parts, 3)
    so_line = run.cell(so_line_sql(str(so)))
    ext = _ext(run, _DL_EXT)
    head = {"cWhCode": wh, "dDate": run.env.today, "cShipAddress": "E2E改码地址" + os.urandom(2).hex().upper(), "cMemo": _MEMO}
    line = {"source_line_id": int(so_line), "quantity": 3, "cWhCode": wh}
    if ext:
        line[q.EXT_COL] = ext[1]
    dl = _gen_dl(run, so, line, head, True)
    seen["head"] = run.pick(q.dl_head_sql(str(dl)), q.DL_HEAD_COLS)
    if seen["head"] is None:
        raise _Fail(f"回读不到发货单 {dl} 的表头")
    old = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "发货单行")[0]
    seen["ext"] = (ext[0], run.cell(q.ext_val_sql(_DL_EXT, old[0], ext[0] == "date"))) if ext else None
    out = _sale_out(run, dl, old[0], [(3, "", "")])
    _verify(run, "sale_out", out)
    seen["projects"] = run.cell(q.project_lines_sql(str(so)))
    seen["delta"] = _stock(run, wh, inv_a) - seen["stock"][0]
    status, payload = run.send(_DELETE, {"type": "sale_out", "id": out})
    _refused(status, payload, "state_mismatch", "已审核", "删除已审核的销售出库单")
    run.settle(2)  # 弃审、删除出库单
    run.settle(2)  # 弃审、删除发货单
    seen.update(so=so, so_line=so_line, dl=dl, out=out, wh=old[4])
    return seen


def _chain_second(run: _Run, parts: list[str], seen: dict) -> tuple[int, int]:
    so, inv_b = seen["so"], parts[6]
    run.ok(_CHANGE, {"type": "sale_order", "id": so, "lines": [
        {"op": "update", "line_id": int(seen["so_line"]), "cInvCode": inv_b}]}, "订单变更存货")
    head = run.pick(q.so_head_sql(str(so)), 4)
    if head is None or head[:2] != ["1", "1"]:
        raise _Fail(f"订单变更后应仍已审核、有变更人，实际 {head}")
    old = seen["head"]
    line = {"source_line_id": int(seen["so_line"]), "quantity": 3, "cWhCode": seen["wh"]}
    if seen["ext"]:
        line[q.EXT_COL] = seen["ext"][1]
    head = {"cWhCode": seen["wh"], "dDate": old[0], "cShipAddress": old[1], "cMemo": old[2]}
    dl = _gen_dl(run, so, line, head, True)
    new_line = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "新发货单行")[0]
    out = _sale_out(run, dl, new_line[0], [(3, "", "")])
    _verify(run, "sale_out", out)
    return dl, out


def _chain_check(run: _Run, parts: list[str], seen: dict, dl: int, out: int) -> None:
    inv_b = parts[6]
    so_row = _rows(run, q.so_lines_sql(str(seen["so"])), q.SO_LINE_COLS, "订单行")[0]
    if (so_row[1], _num(so_row[4]), _num(so_row[5])) != (inv_b, Decimal(3), Decimal(3)):
        raise _Fail(f"订单行 存货|累计发货|累计出库 应为 {inv_b}|3|3，实际 {so_row}")
    head = run.pick(q.dl_head_sql(str(dl)), q.DL_HEAD_COLS)
    lines = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "新发货单行")
    if head is None or head[:3] != seen["head"][:3] or head[3] != "1":
        raise _Fail(f"新发货单表头应与旧单相同且已审核：旧 {seen['head']}，新 {head}")
    if len(lines) != 1 or (lines[0][1], _num(lines[0][2])) != (inv_b, Decimal(3)):
        raise _Fail(f"新发货单行应为 {inv_b} 3 个，实际 {lines}")
    problem = _ext_same(run, _DL_EXT, lines[0][0], seen["ext"]) if seen["ext"] else ""
    if problem:
        raise _Fail(problem)
    outs = _rows(run, q.out_lines_sql(str(out)), 3, "新出库单行")
    if [(row[0], _num(row[1]), row[2]) for row in outs] != [(inv_b, Decimal(3), "1")]:
        raise _Fail(f"新出库单行应为 {inv_b} 3 个、已审核，实际 {outs}")


def _chain_stock(run: _Run, parts: list[str], seen: dict) -> None:
    """旧发货单、旧出库单已没有；A 复原到用例前，B 的变动等于当初 A 的出库单审核后的变动（-3 或 0，看账套的现存量口径）。"""
    for kind, doc in (("dispatch", seen["dl"]), ("sale_out", seen["out"])):
        if run.cell(q.exists_sql(kind, str(doc))) != "0":
            raise _Fail(f"旧 {kind} {doc} 仍在")
    inv_b = parts[6]
    delta = seen["delta"]
    wh = safe_lot(parts[5])
    now = (_stock(run, wh, parts[4]), _stock(run, wh, inv_b))
    if delta not in (Decimal(-3), Decimal(0)):
        raise _Fail(f"出库单审核后存货 A 现存量变动应为 -3 或 0，实际 {delta}")
    if now[0] != seen["stock"][0] or now[1] - seen["stock"][1] != delta:
        raise _Fail(f"现存量 A {seen['stock'][0]}→{now[0]} 应复原，B {seen['stock'][1]}→{now[1]} 应变动 {delta}")


def _chain_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(q.pair_sql(), 7)
    if parts is None:
        return "N/A", _PAIR_NA
    seen = _chain_first(run, parts)
    dl, out = _chain_second(run, parts, seen)
    _chain_check(run, parts, seen, dl, out)
    _names_follow(run, seen["so"], seen["projects"], dl)
    _chain_stock(run, parts, seen)
    ext = "cbdefine5 照抄" if seen["ext"] else "账套没有 cbdefine5"
    return "PASS", (f"订单 {seen['so']} {parts[4]}→{parts[6]}：发货单 {seen['dl']}→{dl}、出库单 {seen['out']}→{out}，"
                    f"表头照旧、{ext}；出库现存量变动 {seen['delta']}，A 复原、B 同量变动")


# ---- 发货单修改（未审核）、已出库发货单变更 ----


def _dl_update_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", _NO_DATA
    wh = safe_lot(parts[5])
    # 挑不到另一个有货的仓库时行仓库不改，其余照测（说明里写明）。
    other = (run.pick(q.other_wh_sql(wh, parts[4]), 1) or [wh])[0]
    so = _sale_order(run, parts, 3)
    line = {"source_line_id": int(run.cell(so_line_sql(str(so)))), "quantity": 3, "cWhCode": wh}
    dl = _gen_dl(run, so, line, {"cWhCode": wh, "dDate": run.env.today}, False)
    dl_line = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "发货单行")[0][0]
    grow = {"type": "dispatch", "id": dl, "lines": [{"op": "update", "line_id": int(dl_line), "iQuantity": 4}]}
    # 未审核发货单可增数量；超过订单数量时按 U8 超订单发货控制：开启 → U8 拒绝（409，发货单不变），关闭 → 接受。
    status, payload = run.send(_UPDATE, grow)
    qty = _state(run, "dispatch", dl)[0]
    if not ((status == 409 and qty == Decimal(3)) or (status == 200 and qty == Decimal(4))):
        raise _Fail(f"超订单增数量应 409 且发货单不变或 200 且为 4，实际 {_brief(status, payload)}，数量 {qty}")
    # 加一天跨月时日期不改（期间可能不同），只改地址、备注。
    today = date.fromisoformat(run.env.today)
    day = (today + timedelta(days=1) if (today + timedelta(days=1)).month == today.month else today).isoformat()
    addr = "E2E改址" + os.urandom(2).hex().upper()
    head = {"cShipAddress": addr, "cMemo": _MEMO}
    if day != run.env.today:
        head["dDate"] = day
    lines = [{"op": "update", "line_id": int(dl_line), "cWhCode": other, "iQuantity": 2}]
    run.ok(_UPDATE, {"type": "dispatch", "id": dl, "head": head, "lines": lines}, "修改未审核发货单")
    got = _rows(run, q.dl_lines_sql(str(dl)), q.DL_LINE_COLS, "发货单行")
    if [(row[0], _num(row[2]), row[4]) for row in got] != [(dl_line, Decimal(2), other)]:
        raise _Fail(f"发货单行应仍是 {dl_line}、2 个、仓库 {other}，实际 {got}")
    dl_head = run.pick(q.dl_head_sql(str(dl)), q.DL_HEAD_COLS)
    if dl_head is None or dl_head[:4] != [day, addr, _MEMO, "0"]:
        raise _Fail(f"发货单表头 日期|地址|备注|已审核 应为 {[day, addr, _MEMO, '0']}，实际 {dl_head}")
    _verify(run, "dispatch", dl)
    run.settle(1)  # 弃审
    if (run.pick(q.dl_head_sql(str(dl)), q.DL_HEAD_COLS) or ["", "", "", ""])[3] != "0":
        raise _Fail("修改后的发货单审核、弃审后应为未审核")
    moved = f"改仓库 {wh}→{other}" if other != wh else "仓库未改（挑不到另一个有货的仓库）"
    dated = f"表头日期 {day}" if day != run.env.today else "表头日期未改（加一天会跨月）"
    return "PASS", f"发货单 {dl} 行 {dl_line} {moved}、3→2，{dated}；行 id 不变，审核弃审往返正常"


def _dl_change_out_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", _NO_DATA
    so = _sale_order(run, parts, 5)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), 2, "")
    _sale_out(run, dl, line, [(2, "", "")])
    shrink = {"type": "dispatch", "id": dl, "lines": [{"op": "update", "line_id": int(line), "iQuantity": 1}]}
    status, payload = run.send(_UPDATE, shrink)
    if status != 409:
        raise _Fail(f"修改已审核、已出库的发货单应 409，实际 {_brief(status, payload)}")
    _unchanged(run, "dispatch", dl, 2)
    up = {"type": "dispatch", "id": dl, "lines": [{"op": "update", "line_id": int(line), "iQuantity": 3}], "reason": _REASON}
    status, payload = run.send(_CHANGE, up)
    if status != 200:
        raise _Fail(f"有下游出库单的发货单变更增加数量应 200，实际 {_brief(status, payload)}")
    _changed(run, "dispatch", dl, 3, _REASON)
    fout = _num(run.cell(out_qty_sql(line)))
    if fout != Decimal(2):
        raise _Fail(f"发货行累计出库应仍为 2，实际 {fout}")
    return "PASS", f"发货单 {dl} 已出库 2，变更 2→3：仍已审核、有变更原因，累计出库仍 2"


# ---- 接线 ----


RECODE_OPS = {
    "rc_so_fields": _op(_so_fields_body),
    "rc_so_inv_probe": _op(_so_inv_probe_body),
    "rc_chain": _op(_chain_body),
    "rc_dl_update": _op(_dl_update_body),
    "rc_dl_change_out": _op(_dl_change_out_body),
}
_ROUTES = (_CREATE, _VERIFY, _GEN, _CHANGE, _UPDATE, _DELETE)


def _case(name: str, title: str, op: str) -> CaseSpec:
    step = Step("custom", sql_name=op, id_from="none")
    # 观察型：PASS 说明里记下实测（U8 拒绝原文、发货行单价、现存量变动、仓库是否改了）。
    return CaseSpec(name, title, (), (step,), True, tags=_SALE_TAGS, routes=_ROUTES, observe=True)


def recode_cases() -> list[CaseSpec]:
    return [
        _case("sale-order-change-shipped-fields",
              "已审核、已部分发货的订单变更：已发货行数量降到已发货数、单价，表头业务员，未发货行换存货；发货单不变",
              "rc_so_fields"),
        _case("sale-order-change-inv-shipped", "已全部发货的订单行变更存货：409 u8_rejected（U8 的文字），订单、发货单不变",
              "rc_so_inv_probe"),
        _case("recode-chain", "月底改码：删出库单、发货单，订单换存货，照旧重新生成发货单和出库单，现存量随之移动",
              "rc_chain"),
        _case("dispatch-update-keeps-lines", "未审核发货单修改表头日期、地址、备注和行数量（有另一个有货的仓库时连仓库）：行 id 不变，审核弃审往返正常",
              "rc_dl_update"),
        _case("dispatch-change-qty-up-with-out", "有下游出库单的已审核发货单变更增加数量：200，变更原因落库，累计出库不变",
              "rc_dl_change_out"),
    ]
