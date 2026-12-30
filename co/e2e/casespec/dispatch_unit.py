"""发货单生单、修改与变更指定销售单位 cunitid（vouchers/generate、update、change type=dispatch）。

dispatch-gen-unit：挑不管货位、可用量 >= 4 的固定换算（iGroupType=1）可销售存货，取主单位、同组另一单位及换算率、他组单位 →
  自建 2 行销售订单（各 2 个、主单位、含税单价 10）并审核 →
  拒绝：生单带他组单位 400（lines.0.cunitid / sources.0.lines.0.cunitid），不生成发货单 →
  生单：第 1 行带同组另一单位 → 核对发货单行单位、换算率、精确 6 位件数、数量与金额不变、vouchers/load 读回单位、
    订单行单位不变且 iFHQuantity / iFHNum 按发货行件数回写 →
  修改（未审核）：拒绝他组单位 400 与纯空白 cunitid 400；op=update 换回主单位 + op=add 第 2 行带另一单位并核对发货行与订单行 iFHNum；
    再换回另一单位并删第 2 行，核对订单行 iFHNum 同步更新与归零 →
  审核后变更（vouchers/change）：
    无下游时 op=update 换回主单位、再换回另一单位并 op=add 第 2 行、再删第 2 行，核对发货行、订单行 iFHNum、审核状态保持；
    生成未复核销售发票后变更单位被 U8 409 拒绝，删除发票；
    生成销售出库单并核对 cAssUnit / iinvexchrate / iNum 与发货单一致，审核出库单后变更单位被 U8 409 拒绝且发货行与订单行 iFHNum 不变 →
  倒序删除出库单与发货单，核对订单两行 iFHQuantity / iFHNum 均退回 0，再弃审删除订单；异常时先按订单行对账补登记残留发货单再清理。
挑不到多计量存货时记 N/A。
"""

from __future__ import annotations

from dataclasses import dataclass, field
from decimal import Decimal

from co.e2e.account_values import home_fields, tax_rate
from co.e2e.casespec.dispatch_line_bdefine_sql import disp_by_lines_sql, disp_count_sql
from co.e2e.casespec.dispatch_unit_sql import (
    disp_lines_sql,
    disp_stamp_sql,
    expected_pieces,
    inv_lines_sql,
    out_lines_sql,
    pick_sql,
    same_dec,
    so_lines_sql,
)
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _MEMO, _SALE_TAGS, _Fail, _NotApplicable, _Run

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_CHANGE = "/v1/vouchers/change"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_QTY = Decimal("2")
_ZERO = Decimal("0")
_PRICE = 10
_MONEY_TOL = Decimal("0.01")


@dataclass
class _Pick:
    cus: str
    st: str
    dep: str
    person: str
    inv: str
    wh: str
    main_unit: str
    alt_unit: str
    alt_rate: Decimal
    foreign_unit: str


@dataclass
class _SoLine:
    line_id: int
    unit: str
    money: Decimal
    tax: Decimal
    total: Decimal


@dataclass
class _State:
    so: int = 0
    so_lines: list[str] = field(default_factory=list)
    dl: int = 0


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _pick(run: _Run) -> _Pick:
    parts = run.pick(pick_sql(), 10)
    if parts is None:
        raise _NotApplicable("账套没有带多计量单位且可用量足够的可销售存货")
    return _Pick(
        parts[0], parts[1], parts[2], parts[3], parts[4], parts[5],
        parts[6], parts[7], Decimal(parts[8]), parts[9],
    )


def _create_so(run: _Run, pick: _Pick) -> tuple[int, list[_SoLine]]:
    rate = tax_rate(run.env.bag)
    head = {
        "ccuscode": pick.cus,
        "cstcode": pick.st,
        "cdepcode": pick.dep,
        "cpersoncode": pick.person,
        "ddate": run.env.today,
        "cmemo": _MEMO,
        **home_fields(run.env.bag),
    }
    line = {
        "cinvcode": pick.inv,
        "iquantity": int(_QTY),
        "cunitid": pick.main_unit,
        "itaxunitprice": _PRICE,
        "itaxrate": rate,
    }
    so = run.made(_CREATE, {"type": "sale_order", "head": head, "lines": [dict(line), dict(line)]}, "新建销售订单")
    run.drop("sale_order", so)
    run.ok(_VERIFY, {"type": "sale_order", "id": so, "action": "verify"}, "审核销售订单")
    run.unverify("sale_order", so)
    rows = run.cells(so_lines_sql(str(so)))
    if len(rows) != 2:
        raise _Fail(f"新建销售订单行数为 {len(rows)}，期望 2")
    parsed: list[_SoLine] = []
    for raw in rows:
        p = raw.strip().split("|")
        parsed.append(_SoLine(int(p[0]), p[1], Decimal(p[5]), Decimal(p[6]), Decimal(p[7])))
    return so, parsed


def _check_refuse_unit(run: _Run, route: str, body: dict, field_path: str) -> None:
    status, payload = run.send(route, body)
    if status != 400 or payload.get("field") != field_path:
        raise _Fail(f"他组单位未按 400/{field_path} 拒绝：{_brief(status, payload)} field={payload.get('field')}")


def _check_change_refused(run: _Run, dl: int, dl_line: int, unit: str, why: str) -> None:
    status, payload = run.send(
        _CHANGE,
        {
            "type": "dispatch",
            "id": dl,
            "reason": "测试下游拒绝换单位",
            "lines": [{"op": "update", "line_id": dl_line, "cunitid": unit}],
        },
    )
    if status != 409 or payload.get("code") != "u8_rejected":
        raise _Fail(f"{why}变更单位未按 409 u8_rejected 拒绝：{_brief(status, payload)}")


def _one_disp_row(run: _Run, dl: int, why: str) -> str:
    rows = run.cells(disp_lines_sql(str(dl)))
    if len(rows) != 1:
        raise _Fail(f"{why}发货单行数为 {len(rows)}，期望 1")
    return rows[0]


def _parse_disp(raw: str) -> tuple[int, int, str, str, str, str, str, str, str]:
    p = raw.strip().split("|")
    if len(p) != 9:
        raise _Fail("发货单回读列数不对：" + raw)
    return int(p[0]), int(p[1]), p[2], p[3], p[4], p[5], p[6], p[7], p[8]


def _assert_disp_row(raw: str, so_line: _SoLine, unit: str, rate: Decimal) -> int:
    dl_line, src, got_u, got_r, got_q, got_n, got_m, got_t, got_s = _parse_disp(raw)
    want_n = expected_pieces(_QTY, rate)
    if src != so_line.line_id or got_u.lower() != unit.lower():
        raise _Fail(f"发货单行来源/单位不符：src={src}/{so_line.line_id} unit={got_u}/{unit}")
    if not same_dec(got_r, rate) or not same_dec(got_q, _QTY) or not same_dec(got_n, want_n):
        raise _Fail(f"发货单行换算/数量/件数不符：rate={got_r}/{rate} qty={got_q}/{_QTY} num={got_n}/{want_n}")
    if not (same_dec(got_m, so_line.money, _MONEY_TOL) and same_dec(got_t, so_line.tax, _MONEY_TOL)
            and same_dec(got_s, so_line.total, _MONEY_TOL)):
        raise _Fail(f"发货单行金额变化：got=({got_m},{got_t},{got_s}) want=({so_line.money},{so_line.tax},{so_line.total})")
    return dl_line


def _assert_so_balances(run: _Run, so: int, so_lines: list[_SoLine], expected: list[tuple[Decimal, Decimal]]) -> None:
    """核对订单行单位不变，且 iFHQuantity / iFHNum 与 U8 按发货行件数回写的口径精确一致。"""
    rows = {int(r.strip().split("|")[0]): r.strip().split("|") for r in run.cells(so_lines_sql(str(so)))}
    for line, (want_q, want_n) in zip(so_lines, expected):
        p = rows.get(line.line_id)
        if p is None or len(p) != 10:
            raise _Fail(f"未找到原销售订单行或列数不对：{line.line_id}")
        if p[1].lower() != line.unit.lower():
            raise _Fail(f"订单行单位被改动：{p[1]} != {line.unit}")
        if not same_dec(p[8], want_q) or not same_dec(p[9], want_n):
            raise _Fail(f"订单行 {line.line_id} 累计发货不符：iFHQuantity={p[8]}/{want_q} iFHNum={p[9]}/{want_n}")


def _check_update(run: _Run, pick: _Pick, state: _State, so_lines: list[_SoLine], line1_id: int) -> None:
    alt_n = expected_pieces(_QTY, pick.alt_rate)
    _check_refuse_unit(
        run,
        _UPDATE,
        {"type": "dispatch", "id": state.dl, "lines": [{"op": "update", "line_id": line1_id, "cunitid": pick.foreign_unit}]},
        "lines.0.cunitid",
    )
    blank_st, blank_pl = run.send(
        _UPDATE,
        {"type": "dispatch", "id": state.dl, "lines": [{"op": "update", "line_id": line1_id, "cunitid": "  "}]},
    )
    if blank_st != 400:
        raise _Fail("纯空白 cunitid 修改行未按 400 拒绝：" + _brief(blank_st, blank_pl))
    stamp_before = run.cell(disp_stamp_sql(str(state.dl)))
    run.ok(
        _UPDATE,
        {"type": "dispatch", "id": state.dl, "lines": [{"op": "update", "line_id": line1_id, "cunitid": pick.alt_unit}]},
        "同单位更新不触发保存",
    )
    if run.cell(disp_stamp_sql(str(state.dl))) != stamp_before:
        raise _Fail("同单位更新修改了发货单戳记或版本")
    run.ok(
        _UPDATE,
        {
            "type": "dispatch",
            "id": state.dl,
            "lines": [
                {"op": "update", "line_id": line1_id, "cunitid": pick.main_unit},
                {"op": "add", "source_line_id": so_lines[1].line_id, "iquantity": int(_QTY), "cwhcode": pick.wh, "cunitid": pick.alt_unit},
            ],
        },
        "修改发货单单位并加行",
    )
    rows = run.cells(disp_lines_sql(str(state.dl)))
    if len(rows) != 2:
        raise _Fail(f"修改加行后发货单行数为 {len(rows)}，期望 2")
    _assert_disp_row(rows[0], so_lines[0], pick.main_unit, Decimal("1"))
    line2_id = _assert_disp_row(rows[1], so_lines[1], pick.alt_unit, pick.alt_rate)
    _assert_so_balances(run, state.so, so_lines, [(_QTY, _QTY), (_QTY, alt_n)])
    run.ok(
        _UPDATE,
        {
            "type": "dispatch",
            "id": state.dl,
            "lines": [
                {"op": "update", "line_id": line1_id, "cunitid": pick.alt_unit},
                {"op": "delete", "line_id": line2_id},
            ],
        },
        "换回发货单单位并删行",
    )
    _assert_disp_row(_one_disp_row(run, state.dl, "换回单位并删行后"), so_lines[0], pick.alt_unit, pick.alt_rate)
    _assert_so_balances(run, state.so, so_lines, [(_QTY, alt_n), (_ZERO, _ZERO)])


def _check_change_no_down(run: _Run, pick: _Pick, state: _State, so_lines: list[_SoLine], line1_id: int) -> None:
    alt_n = expected_pieces(_QTY, pick.alt_rate)
    res1 = run.ok(
        _CHANGE,
        {
            "type": "dispatch",
            "id": state.dl,
            "reason": "无下游变更单位",
            "lines": [{"op": "update", "line_id": line1_id, "cunitid": pick.main_unit}],
        },
        "无下游变更发货单单位",
    )
    if not (res1.get("state") or {}).get("verified"):
        raise _Fail("无下游变更单位后发货单未保持已审核")
    _assert_disp_row(_one_disp_row(run, state.dl, "无下游变更单位后"), so_lines[0], pick.main_unit, Decimal("1"))
    _assert_so_balances(run, state.so, so_lines, [(_QTY, _QTY), (_ZERO, _ZERO)])
    run.ok(
        _CHANGE,
        {
            "type": "dispatch",
            "id": state.dl,
            "reason": "无下游变更换回并加行",
            "lines": [
                {"op": "update", "line_id": line1_id, "cunitid": pick.alt_unit},
                {"op": "add", "source_line_id": so_lines[1].line_id, "iquantity": int(_QTY), "cwhcode": pick.wh, "cunitid": pick.alt_unit},
            ],
        },
        "无下游变更换回单位并加行",
    )
    rows = run.cells(disp_lines_sql(str(state.dl)))
    if len(rows) != 2:
        raise _Fail(f"变更后发货单行数为 {len(rows)}，期望 2")
    _assert_disp_row(rows[0], so_lines[0], pick.alt_unit, pick.alt_rate)
    line2_id = _assert_disp_row(rows[1], so_lines[1], pick.alt_unit, pick.alt_rate)
    _assert_so_balances(run, state.so, so_lines, [(_QTY, alt_n), (_QTY, alt_n)])
    run.ok(
        _CHANGE,
        {"type": "dispatch", "id": state.dl, "reason": "删变更追加行", "lines": [{"op": "delete", "line_id": line2_id}]},
        "变更删除追加行",
    )
    _assert_so_balances(run, state.so, so_lines, [(_QTY, alt_n), (_ZERO, _ZERO)])


def _check_invoiced_refuse(run: _Run, pick: _Pick, state: _State, dl_line: int) -> None:
    """已有未复核销售发票时变更单位被 U8 409 拒绝，且发货行、订单累计与发票行均未变。"""
    inv = run.made(
        _GEN,
        {
            "type": "sale_invoice",
            "id": state.dl,
            "head": {"ddate": run.env.today, "cmemo": _MEMO},
            "lines": [{"source_line_id": dl_line, "quantity": int(_QTY)}],
        },
        "生成未复核销售发票",
    )
    run.drop("sale_invoice", inv)
    disp_before = _one_disp_row(run, state.dl, "已开票变更前")
    so_before = run.cells(so_lines_sql(str(state.so)))
    inv_before = run.cells(inv_lines_sql(str(inv)))
    if len(inv_before) != 1:
        raise _Fail(f"销售发票行数为 {len(inv_before)}，期望 1")
    _check_change_refused(run, state.dl, dl_line, pick.main_unit, "已开票")
    if _one_disp_row(run, state.dl, "已开票拒绝变更后") != disp_before:
        raise _Fail("已开票拒绝变更后发货单行发生变化")
    if run.cells(so_lines_sql(str(state.so))) != so_before:
        raise _Fail("已开票拒绝变更后销售订单累计发生变化")
    if run.cells(inv_lines_sql(str(inv))) != inv_before:
        raise _Fail("已开票拒绝变更后销售发票行发生变化")
    run.settle(1)


def _check_downstream_change(run: _Run, pick: _Pick, state: _State, so_lines: list[_SoLine], dl_line: int) -> None:
    alt_n = expected_pieces(_QTY, pick.alt_rate)
    run.ok(_VERIFY, {"type": "dispatch", "id": state.dl, "action": "verify"}, "审核发货单")
    run.unverify("dispatch", state.dl)
    _check_change_no_down(run, pick, state, so_lines, dl_line)
    _check_invoiced_refuse(run, pick, state, dl_line)
    out = run.made(_GEN, {"type": "sale_out", "id": state.dl}, "生成销售出库单")
    run.drop("sale_out", out)
    rows = run.cells(out_lines_sql(str(out)))
    if len(rows) != 1:
        raise _Fail(f"销售出库单行数为 {len(rows)}，期望 1")
    p = rows[0].strip().split("|")
    if int(p[0]) != dl_line or p[1].lower() != pick.alt_unit.lower():
        raise _Fail(f"销售出库单未沿用发货单单位：src={p[0]}/{dl_line} unit={p[1]}/{pick.alt_unit}")
    if not same_dec(p[2], pick.alt_rate) or not same_dec(p[3], _QTY) or not same_dec(p[4], alt_n):
        raise _Fail(f"销售出库单换算/数量/件数不符：rate={p[2]}/{pick.alt_rate} qty={p[3]}/{_QTY} num={p[4]}/{alt_n}")
    run.ok(_VERIFY, {"type": "sale_out", "id": out, "action": "verify"}, "审核销售出库单")
    run.unverify("sale_out", out)
    _check_change_refused(run, state.dl, dl_line, pick.main_unit, "已出库")
    _assert_disp_row(_one_disp_row(run, state.dl, "已出库拒绝变更后"), so_lines[0], pick.alt_unit, pick.alt_rate)
    _assert_so_balances(run, state.so, so_lines, [(_QTY, alt_n), (_ZERO, _ZERO)])
    # 立即倒序清理出库单与发货单，再核对订单两行累计发货数量与件数均回退至 0。
    run.settle(4)
    _assert_so_balances(run, state.so, so_lines, [(_ZERO, _ZERO), (_ZERO, _ZERO)])


def _pending_dispatches(run: _Run) -> set[int]:
    """当前清理栈里尚待删除的发货单 ID（settle 弹出后失败的不再在内，对账时会重新补登）。"""
    return {
        extra["id"]
        for route, extra, _what in run.undo
        if route == _DELETE and extra.get("type") == "dispatch" and isinstance(extra.get("id"), int)
    }


def _reconcile(run: _Run, state: _State) -> str:
    """清理前按订单行对账：补登记未入清理栈的残留发货单（disp_by_lines_sql 返回 DLID|iDLsID）。"""
    if not state.so_lines:
        return ""
    try:
        rows = [row.strip().split("|") for row in run.cells(disp_by_lines_sql(state.so_lines))]
    except (RuntimeError, ValueError) as exc:
        return "按订单行对账失败：" + str(exc)[:120]
    pending = _pending_dispatches(run)
    stray: list[str] = []
    for parts in rows:
        if len(parts) != 2 or not parts[0].isdigit():
            continue
        dl_id = int(parts[0])
        if dl_id not in pending:
            pending.add(dl_id)
            run.drop("dispatch", dl_id)
            stray.append(parts[0])
    return f"对账补登记未删发货单 {'、'.join(stray)}" if stray else ""


def _check_generate(run: _Run, pick: _Pick, state: _State, so_lines: list[_SoLine]) -> int:
    _check_refuse_unit(
        run,
        _GEN,
        {
            "type": "dispatch",
            "id": state.so,
            "lines": [{"source_line_id": so_lines[0].line_id, "quantity": int(_QTY), "cwhcode": pick.wh, "cunitid": pick.foreign_unit}],
        },
        "lines.0.cunitid",
    )
    _check_refuse_unit(
        run,
        _GEN,
        {
            "type": "dispatch",
            "sources": [{"id": state.so, "lines": [{"source_line_id": so_lines[0].line_id, "quantity": int(_QTY), "cwhcode": pick.wh, "cunitid": pick.foreign_unit}]}],
        },
        "sources.0.lines.0.cunitid",
    )
    if run.cell(disp_count_sql(state.so_lines)) != "0":
        raise _Fail("拒绝他组单位后仍有发货单行")
    state.dl = run.made(
        _GEN,
        {
            "type": "dispatch",
            "id": state.so,
            "head": {"ddate": run.env.today, "cmemo": _MEMO},
            "lines": [{"source_line_id": so_lines[0].line_id, "quantity": int(_QTY), "cwhcode": pick.wh, "cunitid": pick.alt_unit}],
        },
        "生单指定销售单位",
    )
    run.drop("dispatch", state.dl)
    dl_line = _assert_disp_row(_one_disp_row(run, state.dl, "生单"), so_lines[0], pick.alt_unit, pick.alt_rate)
    loaded = run.ok(_LOAD, {"type": "dispatch", "id": state.dl}, "读取发货单")
    got_loaded = str((loaded.get("lines") or [{}])[0].get("cunitid") or "").strip()
    if got_loaded.lower() != pick.alt_unit.lower():
        raise _Fail(f"vouchers/load 读回单位不符：{got_loaded}/{pick.alt_unit}")
    _assert_so_balances(run, state.so, so_lines, [(_QTY, expected_pieces(_QTY, pick.alt_rate)), (_ZERO, _ZERO)])
    return dl_line


def dispatch_unit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    run = _Run(env, spec)
    state = _State()
    fail = ""
    summary = ""
    try:
        pick = _pick(run)
        state.so, so_lines = _create_so(run, pick)
        state.so_lines = [str(x.line_id) for x in so_lines]
        dl_line = _check_generate(run, pick, state, so_lines)
        _check_update(run, pick, state, so_lines, dl_line)
        _check_downstream_change(run, pick, state, so_lines, dl_line)
        summary = f"生单/修改/变更/出库单位 {pick.main_unit}->{pick.alt_unit}（rate={pick.alt_rate}），拒绝他组 400 与下游变更 409"
    except _NotApplicable as exc:
        return "N/A", str(exc)
    except _Fail as exc:
        fail = str(exc)
    reconcile_err = _reconcile(run, state)
    clean_err = "; ".join(x for x in (reconcile_err, run.cleanup()) if x)
    if fail:
        return "FAIL", fail + (f"（清理：{clean_err}）" if clean_err else "")
    if clean_err:
        return "FAIL", "清理失败：" + clean_err
    if run.parity_bad:
        return "FAIL", "一致性复查失败：" + "；".join(run.parity_bad)[:200]
    return "PASS", summary


DISPATCH_UNIT_OPS = {"dispatch_unit": dispatch_unit}
_ROUTES = (_CREATE, _GEN, _UPDATE, _CHANGE, _VERIFY, _LOAD, _DELETE)


def dispatch_unit_cases() -> list[CaseSpec]:
    title = "发货单生单、修改与变更指定销售单位（同组换算、件数与订单累计核对、出库沿用、他组 400、下游变更 409）"
    step = Step("custom", sql_name="dispatch_unit", id_from="none")
    return [CaseSpec("dispatch-gen-unit", title, (), (step,), True, tags=_SALE_TAGS, routes=_ROUTES)]
