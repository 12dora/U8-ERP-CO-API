"""退货申请单写入：新增 → 修改（改数量、加行、删行）→ 审核 → 关闭与打开 → 参照它生成退货单 → 改退货单 → 删除。

sale-return-apply-cycle：挑一条已审核蓝字发货单的行（可申请、未开票可退都 >= 2），参照它新增退货申请单 2 个 →
  改成 1 个并参照同一发货行加一行 1 个 → 删掉加的行 → 审核 → 整单关闭（关闭后生单 409）、打开，按行关闭、打开 →
  参照申请单生成退货单 1 个（irtnappid / crtnappcode 指回申请单、申请行 fretqty −1）→ 有退货单时弃审申请单 409 →
  退货行改成 0.5（fretqty −0.5）、改成 2（超过申请数量 409）、改回 1 → 加一条参照发货行的行后删掉挂申请单的行（fretqty 回 0）→
  删除退货单 → 弃审、删除申请单 → 发货行累计退货、未开票 / 已开票退货和订单行退货、累计发货数量都回到开始时的值。
sale-return-apply-shared：同样挑发货行，新增两行都挂它的申请单 → 审核 → 按行逐行关闭、打开（全部行关闭时表头关闭，否则打开）→
  两个申请行一起生成一张退货单（1 个、0.5 个）→ 整单关闭后，超过可申请数量 1 个的新申请 409 state_mismatch、恰好等于的 U8 接受 →
  打开、删除退货单、弃审、删除，累计列回到开始时的值。
清理按建的倒序（stock_plus._guard）：删退货单 → 弃审、删申请单；清理失败记 FAIL。挑不到数据记 N/A。
步骤 kind 为 "custom"，sql_name 是操作名（并入 return_apply.RETURN_APPLY_OPS）。
"""

from __future__ import annotations

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _Fail, _guard, _Run
from co.e2e.casespec.return_apply_cycle_sql import (
    apply_lines_sql,
    cum_sql,
    link_sql,
    pick_sql,
    ret_line_sql,
    room_sql,
)

KIND = "sale_return_apply"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_GEN = "/v1/vouchers/generate"
_DELETE = "/v1/vouchers/delete"
_CLOSE = "/v1/vouchers/close"
_MEMO = "CO桥回归"
_TAGS = frozenset(
    (
        "new:" + KIND, "w:" + KIND, "new:sale_return", "w:sale_return", "new:dispatch", "w:dispatch",
        "chain:sale",
    )
)


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _lines(run: _Run, app: int, want: int) -> list[list[str]]:
    rows = [row.split("|") for row in run.cells(apply_lines_sql(str(app)))]
    if len(rows) != want or any(len(row) != 4 for row in rows):
        raise _Fail(f"退货申请单 {app} 应有 {want} 行，实际 {len(rows)} 行")
    return rows


def _expect(run: _Run, app: int, qty: str, fret: str) -> str:
    row = _lines(run, app, 1)[0]
    if row[1] != qty or row[2] != fret:
        raise _Fail(f"退货申请单 {app} 行数量 / fretqty 应为 {qty} / {fret}，实际 {row[1]} / {row[2]}")
    return row[0]


def _create(run: _Run, dl_line: str) -> tuple[int, str]:
    line = {"source_line_id": int(dl_line), "quantity": 2, "cMemo": _MEMO}
    app = run.made(_CREATE, {"type": KIND, "head": {"cMemo": _MEMO}, "lines": [line]}, "参照发货单行新增退货申请单")
    run.drop(KIND, app)
    row = _lines(run, app, 1)[0]
    if row[1] != "-2.0000" or row[3] != dl_line:
        raise _Fail(f"新增的申请行应为 −2、挂发货行 {dl_line}，实际 {row[1]}、{row[3]}")
    return app, row[0]


def _edit_apply(run: _Run, app: int, auto: str, dl_line: str) -> None:
    lines = [
        {"op": "update", "line_id": int(auto), "iQuantity": 1},
        {"op": "add", "source_line_id": int(dl_line), "iQuantity": 1, "cMemo": _MEMO},
    ]
    run.ok(_UPDATE, {"type": KIND, "id": app, "lines": lines}, "修改退货申请单：改数量并加行")
    rows = _lines(run, app, 2)
    if [row[1] for row in rows] != ["-1.0000", "-1.0000"]:
        raise _Fail(f"改数量并加行后两行数量应各为 −1，实际 {[row[1] for row in rows]}")
    added = next(row[0] for row in rows if row[0] != auto)
    run.ok(_UPDATE, {"type": KIND, "id": app, "lines": [{"op": "delete", "line_id": int(added)}]}, "删除退货申请单行")
    _expect(run, app, "-1.0000", "0.0000")


def _toggle(run: _Run, app: int, action: str, line_ids: list[int] | None) -> None:
    body = {"type": KIND, "id": app, "action": action}
    if line_ids:
        body["line_ids"] = line_ids
    got = run.ok(_CLOSE, body, f"退货申请单 {action}" + ("（按行）" if line_ids else "（整单）"))
    shut = action == "close"
    states = [row.get("closed") for row in got.get("lines") or []]
    if states != [shut] or (not line_ids and got.get("closed") is not shut):
        raise _Fail(f"退货申请单 {app} {action} 后状态不对：closed={got.get('closed')}，行 {states}")


def _generate_body(app: int, auto: str) -> dict:
    return {"type": "sale_return", "id": app, "source_type": KIND, "lines": [{"source_line_id": int(auto), "quantity": 1}]}


def _close_apply(run: _Run, app: int, auto: str) -> None:
    _toggle(run, app, "close", None)
    status, payload = run.send(_GEN, _generate_body(app, auto))
    if status != 409:
        raise _Fail(f"参照已关闭的退货申请单生单应 409，实际 {_brief(status, payload)}")
    _toggle(run, app, "open", None)
    _toggle(run, app, "close", [int(auto)])
    _toggle(run, app, "open", [int(auto)])


def _return(run: _Run, app: int, auto: str) -> int:
    ret = run.made(_GEN, _generate_body(app, auto), "参照退货申请单生成退货单")
    run.drop("sale_return", ret)
    if run.cell(link_sql(str(ret), str(app))) != "1":
        raise _Fail(f"退货单 {ret} 没有一行指回退货申请单 {app}（irtnappid / crtnappcode）")
    _expect(run, app, "-1.0000", "-1.0000")
    status, payload = run.send(_VERIFY, {"type": KIND, "id": app, "action": "unverify"})
    if status != 409:
        raise _Fail(f"有退货单时弃审退货申请单应 409，实际 {_brief(status, payload)}")
    return ret


def _edit_return(run: _Run, ret: int, app: int, dl_line: str) -> None:
    """挂着申请单行的退货行：改数量、删行后申请行 fretqty 跟着变；增加超过申请数量 409。"""
    line = run.cell(ret_line_sql(str(ret), str(app)))
    if not line.isdigit():
        raise _Fail(f"退货单 {ret} 读不到指回申请单 {app} 的行")

    def update(qty: float) -> dict:
        return {"type": "sale_return", "id": ret, "lines": [{"op": "update", "line_id": int(line), "iQuantity": qty}]}

    run.ok(_UPDATE, update(0.5), "退货单减少数量")
    _expect(run, app, "-1.0000", "-0.5000")
    status, payload = run.send(_UPDATE, update(2))
    if status != 409 or "退货申请单" not in str(payload.get("message")):
        raise _Fail(f"退货数量超过申请数量应 409，实际 {_brief(status, payload)}")
    run.ok(_UPDATE, update(1), "退货单改回数量")
    _expect(run, app, "-1.0000", "-1.0000")
    # 一次请求不能删掉全部原有行，先加一条参照发货行的行，再删挂申请单的行。
    add = [{"op": "add", "source_line_id": int(dl_line), "iQuantity": 0.5}]
    run.ok(_UPDATE, {"type": "sale_return", "id": ret, "lines": add}, "退货单加一条参照发货行的行")
    _expect(run, app, "-1.0000", "-1.0000")
    drop = [{"op": "delete", "line_id": int(line)}]
    run.ok(_UPDATE, {"type": "sale_return", "id": ret, "lines": drop}, "退货单删除挂申请单的行")
    _expect(run, app, "-1.0000", "0.0000")


def _cycle_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 3)
    if parts is None:
        return "N/A", "账套挑不到已审核、可申请和未开票可退数量都 >= 2 的蓝字发货单行"
    dl_line = parts[1]
    base = run.cell(cum_sql(dl_line))
    app, auto = _create(run, dl_line)
    _edit_apply(run, app, auto, dl_line)
    run.ok(_VERIFY, {"type": KIND, "id": app, "action": "verify"}, "审核退货申请单")
    run.unverify(KIND, app)
    _close_apply(run, app, auto)
    ret = _return(run, app, auto)
    _edit_return(run, ret, app, dl_line)
    run.settle(1)
    _expect(run, app, "-1.0000", "0.0000")
    run.settle(2)
    after = run.cell(cum_sql(dl_line))
    if after != base:
        raise _Fail(f"发货行 {dl_line} 与订单行的累计列应回到 {base}，实际 {after}")
    return "PASS", (
        f"发货行 {dl_line} → 退货申请单 {app}（改数量、加行、删行、关闭打开）→ 退货单 {ret} 改数量、删行，"
        f"fretqty 随之回写；删除、弃审、删除后累计列回到 {base}"
    )


def return_apply_cycle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _cycle_body)


def _new_apply(quantities: list[float], dl_line: str) -> dict:
    lines = [{"source_line_id": int(dl_line), "quantity": qty, "cMemo": _MEMO} for qty in quantities]
    return {"type": KIND, "head": {"cMemo": _MEMO}, "lines": lines}


def _rows_then_head(run: _Run, app: int, autos: list[int]) -> None:
    for action, line, head in (("close", 0, False), ("close", 1, True), ("open", 0, False), ("open", 1, False)):
        body = {"type": KIND, "id": app, "action": action, "line_ids": [autos[line]]}
        got = run.ok(_CLOSE, body, f"退货申请单按行 {action}")
        if got.get("closed") is not head:
            raise _Fail(f"退货申请单 {app} 第 {line + 1} 行 {action} 后表头 closed 应为 {head}，实际 {got.get('closed')}")


def _frets(run: _Run, app: int, want: list[str]) -> None:
    got = [row[2] for row in _lines(run, app, 2)]
    if got != want:
        raise _Fail(f"退货申请单 {app} 两行 fretqty 应为 {want}，实际 {got}")


def _shared_return(run: _Run, app: int, autos: list[int]) -> None:
    lines = [{"source_line_id": autos[0], "quantity": 1}, {"source_line_id": autos[1], "quantity": 0.5}]
    body = {"type": "sale_return", "id": app, "source_type": KIND, "lines": lines}
    ret = run.made(_GEN, body, "两个申请行挂同一发货行，生成一张退货单")
    run.drop("sale_return", ret)
    if run.cell(link_sql(str(ret), str(app))) != "2":
        raise _Fail(f"退货单 {ret} 应有两行指回退货申请单 {app}")
    _frets(run, app, ["-1.0000", "-0.5000"])


def _closed_room(run: _Run, app: int, dl_line: str) -> None:
    """已关闭申请行尚未退完的数量仍占可申请数量。"""
    run.ok(_CLOSE, {"type": KIND, "id": app, "action": "close"}, "整单关闭退货申请单")
    run.undo.append((_CLOSE, {"type": KIND, "id": app, "action": "open"}, "打开退货申请单"))
    room = float(_dec(run.cell(room_sql(dl_line))))
    status, payload = run.send(_CREATE, _new_apply([room + 1], dl_line))
    if status != 409 or payload.get("code") != "state_mismatch":
        raise _Fail(f"超过可申请数量应 409 state_mismatch，实际 {_brief(status, payload)}")
    if room > 0:
        run.drop(KIND, run.made(_CREATE, _new_apply([room], dl_line), "按可申请数量新增退货申请单"))
        run.settle(1)
    run.settle(1)


def _shared_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 3)
    if parts is None:
        return "N/A", "账套挑不到已审核、可申请和未开票可退数量都 >= 2 的蓝字发货单行"
    dl_line = parts[1]
    base = run.cell(cum_sql(dl_line))
    app = run.made(_CREATE, _new_apply([1], dl_line), "新增退货申请单")
    run.drop(KIND, app)
    add = {"op": "add", "source_line_id": int(dl_line), "iQuantity": 1, "cMemo": _MEMO}
    run.ok(_UPDATE, {"type": KIND, "id": app, "lines": [add]}, "退货申请单再加一行挂同一发货行")
    autos = [int(row[0]) for row in _lines(run, app, 2)]
    run.ok(_VERIFY, {"type": KIND, "id": app, "action": "verify"}, "审核退货申请单")
    run.unverify(KIND, app)
    _rows_then_head(run, app, autos)
    _shared_return(run, app, autos)
    _closed_room(run, app, dl_line)
    run.settle(1)
    _frets(run, app, ["0.0000", "0.0000"])
    run.settle(2)
    after = run.cell(cum_sql(dl_line))
    if after != base:
        raise _Fail(f"发货行 {dl_line} 与订单行的累计列应回到 {base}，实际 {after}")
    return "PASS", f"发货行 {dl_line} → 两行退货申请单 {app} → 一张退货单，表头随行关闭，已关闭行占可申请数量"


def return_apply_shared(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _shared_body)


CYCLE_OPS = {"return_apply_cycle": return_apply_cycle, "return_apply_shared": return_apply_shared}


def return_apply_cycle_cases() -> list[CaseSpec]:
    rows = (
        ("sale-return-apply-cycle", "return_apply_cycle", (_CREATE, _UPDATE, _VERIFY, _CLOSE, _GEN, _DELETE),
         "退货申请单新增、加删行、关闭打开，参照它生成并修改退货单，删除后发货行、订单行累计还原"),
        ("sale-return-apply-shared", "return_apply_shared", (_CREATE, _UPDATE, _VERIFY, _CLOSE, _GEN, _DELETE),
         "两个退货申请行挂同一发货行：表头随行关闭打开、一次生成退货单、已关闭行占可申请数量"),
    )
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=_TAGS, routes=routes)
        for name, op, routes, title in rows
    ]
