"""写路由上的权限核对：受限操作员（account.perm_operator_file，非账套主管）经桥写接口被拒绝或看不到内容。

单据和来源由账套操作员自建自删；权限行和开关只改本通道账套库，结束时恢复。受限操作员的写请求一律 dry_run。
桥权限缓存没关、没配受限操作员、该操作员是账套主管或本人已有相关权限行时记 N/A，不写任何权限数据。
桥的 writePermission 为 enforce 时，缺功能权限的写请求到不了数据、字段权限核对，前三个用例也记 N/A。

perm-write-positions：打开仓库、货位数据权限（开关和库存选项），带 positions 的新增、修改在缺仓库权限或缺货位权限时
  403；两项都授予后越过权限核对；货位选项关着时不核对货位。
perm-write-project-field：项目字段权限不可见时，采购入库单换项目、清空项目 403；不改项目的修改不受影响。
perm-write-mixed-preview：对蓝红混开发票没有来源读取权限时，预演映像里每张单据只有 type / id / state=no_permission。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.cases import Operator
from co.e2e.account_values import tax_rate
from co.e2e.casespec.arc_contrast_sql import arc_contrast_pick_sql
from co.e2e.casespec.arc_project_more import _batch_pick
from co.e2e.casespec import stock_free_edit_sql as free
from co.e2e.casespec.col_auth import NO_PERM_OP, perm_operator, restore_row
from co.e2e.casespec.col_auth_sql import delete_sql, existing_sql, insert_sql, switch_on_sql, switch_restore_sql, switch_sql
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import row, with_restore
from co.e2e.casespec.invoice_red_out_link import _mixed_body, _require_mixed_enabled, _setup
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.perm_cache import NOT_OFF, is_off
from co.e2e.casespec.perm_check_io import call_as
from co.e2e.casespec.perm_write_gate import enforced
from co.e2e.casespec.perm_write_sql import (
    OPTIONS,
    STOCK_OBJECTS,
    bus_set_sql,
    grant_sql,
    option_set_sql,
    revoke_sql,
    state_sql,
)
from co.e2e.casespec.stock_plus import _SALE_TAGS, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot
from co.e2e.casespec.stock_project import _NONE, _head, _lines, _projects, _styles, _want_project

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_GEN = "/v1/vouchers/generate"
_SNAP = "/v1/perm/snapshot"
_ARC_CREATE = "/v1/archives/create"
_ARC_UPDATE = "/v1/archives/update"
_DENIED_ROW = "没有该档案的数据权限"
_DENIED_FIELD = "没有项目字段的字段权限"
_FIELD_KEY = "24"
_FIELDS = ("citemcode",)


def _expect(ok: bool, message: str) -> None:
    if not ok:
        raise _Fail(message)


def _restricted(run: _Run) -> tuple[Operator, dict]:
    """配置的非主管受限操作员和他的权限快照。"""
    op = perm_operator(run.env)
    if op is None:
        raise _NotApplicable(NO_PERM_OP)
    status, snap = call_as(run.env, op, _SNAP, {})
    _expect(status == 200, f"受限操作员 perm/snapshot 得 {status} {snap.get('code')}")
    if snap.get("supervisor") is True:
        raise _NotApplicable("受限操作员是账套主管，权限控制不生效")
    return op, snap


def _actor(run: _Run) -> Operator:
    if not is_off(run.env):
        raise _NotApplicable(NOT_OFF)
    return _restricted(run)[0]


def _reaching(run: _Run) -> Operator:
    """能走到数据、字段权限核对的受限操作员。"""
    op = _actor(run)
    if enforced(run.env, op):
        raise _NotApplicable("桥的 writePermission 是 enforce，受限操作员缺功能权限，到不了这项核对")
    return op


def _send(run: _Run, op: Operator, route: str, body: dict) -> tuple[int, str, str, dict]:
    status, payload = call_as(run.env, op, route, {**body, "dry_run": True})
    return status, str(payload.get("code") or ""), str(payload.get("message") or ""), payload


def _denied(run: _Run, op: Operator, ask: tuple[str, dict], message: str, what: str) -> None:
    status, code, text, _ = _send(run, op, *ask)
    _expect((status, code, text) == (403, "no_permission", message),
            f"{what} 应 403「{message}」，实际 {status} {code} {text}"[:240])


def _passed(run: _Run, op: Operator, ask: tuple[str, dict], message: str, what: str) -> str:
    """越过了桥的这项权限核对：之后是 U8 按功能权限拒绝，或预演成功。返回实际结果。"""
    status, code, text, _ = _send(run, op, *ask)
    _expect(status in (200, 409) and text != message, f"{what} 应越过权限核对，实际 {status} {code} {text}"[:240])
    return f"{status} {code}".strip()


def _sql_ok(run: _Run, query: str, what: str) -> None:
    got = row(run.env, run.spec, query)
    _expect(got == ["1"], f"{what}应改 1 行，实际 {got}")


def _restore(run: _Run, query: str, want: str, what: str) -> str:
    got = restore_row(run.env, run.spec, query, f"已进入快照还原，{what}留给还原")
    if isinstance(got, str):
        return got
    return "" if got == [want] else f"{what}应得 {want}，实际 {got}"


# ---- 记录级数据权限 ----


def _auth_state(run: _Run, op: Operator, names: tuple[str, ...]) -> list[str]:
    """names 各对象的开关、模块选项原值；本人在这些对象上已有权限行时记 N/A。"""
    count = len(names)
    state = row(run.env, run.spec, state_sql(op.code, names))
    if len(state) != 2 * count + 2 or "-" in state[:2 * count]:
        raise _NotApplicable(f"账套缺 {'、'.join(names)} 的数据权限对象行或模块选项行")
    if state[-2:] != ["0", "0"]:
        raise _NotApplicable(f"受限操作员已有 {'、'.join(names)} 的数据权限行或是数据权限管理员，不改动，请人工核对")
    if any(value not in ("True", "False") for value in state[count:2 * count]):
        raise _NotApplicable(f"模块选项值不是 True / False：{state[count:2 * count]}")
    return state


def _auth_restore(run: _Run, op: Operator, names: tuple[str, ...],
                  state: list[str]) -> tuple[tuple[str, Callable[[], str]], ...]:
    undos: list[tuple[str, Callable[[], str]]] = []
    for index, name in enumerate(names):
        undos.append(("删除数据权限行", lambda n=name: _restore(run, revoke_sql(op.code, n), "0", "删除数据权限行")))
        undos.append(("恢复对象开关", lambda n=name, v=state[index]: _restore(run, bus_set_sql(n, int(v)), "1", "恢复对象开关")))
        undos.append(("恢复模块选项",
                      lambda n=name, v=state[index + len(names)]: _restore(run, option_set_sql(n, v), "1", "恢复模块选项")))
    return tuple(undos)


def _position_bodies(run: _Run) -> tuple[str, str, dict, dict]:
    """账套操作员在货位仓建一张其他入库单，返回（仓库, 货位, 受限操作员的新增请求, 修改请求）。"""
    parts = run.pick(free.pos_stock_pick_sql(), 5)
    if parts is None:
        raise _NotApplicable("账套挑不到有货位结存的普通存货")
    wh, pos, inv = safe_lot(parts[0]), safe_lot(parts[1]), safe_lot(parts[3])
    positions = [{"cposcode": pos, "iquantity": 1}]
    body = {"type": "other_in", "head": _head(run, "other_in", wh),
            "lines": [{"cinvcode": inv, "iquantity": 1, "positions": positions}]}
    doc = run.made(_CREATE, body, "账套操作员建带货位的其他入库")
    run.drop("other_in", doc)
    line = _lines(run, "other_in", doc)[0].key
    change = {"type": "other_in", "id": doc, "lines": [{"op": "update", "line_id": line, "positions": positions}]}
    return wh, pos, body, change


def _other_position(run: _Run, op: Operator, other: str, calls: tuple) -> None:
    """已有仓库权限、只授了另一个货位时仍拒绝。"""
    _sql_ok(run, grant_sql(op.code, "position", other), "授予另一个货位的权限")
    for route, body, what in calls:
        _denied(run, op, (route, body), _DENIED_ROW, f"只有另一个货位权限的{what}")
    _expect(row(run.env, run.spec, revoke_sql(op.code, "position")) == ["0"], "撤销货位权限后仍有行")


def _position_steps(run: _Run, op: Operator, at: tuple[str, str], calls: tuple, other: str = "") -> str:
    """other 给了同仓另一个货位时，加查只授它仍 403。"""
    wh, pos = at
    for name in STOCK_OBJECTS:
        _sql_ok(run, bus_set_sql(name, 1), f"打开 {name} 对象开关")
        _sql_ok(run, option_set_sql(name, "True"), f"打开库存选项 {OPTIONS[name][1]}")
    for route, body, what in calls:
        _denied(run, op, (route, body), _DENIED_ROW, f"没有仓库、货位权限的{what}")
    _sql_ok(run, grant_sql(op.code, "warehouse", wh), "授予仓库权限")
    for route, body, what in calls:
        _denied(run, op, (route, body), _DENIED_ROW, f"只有仓库权限的{what}")
    if other:
        _other_position(run, op, other, calls)
    _sql_ok(run, option_set_sql("position", "False"), "关闭库存选项 bPostionCheck")
    _passed(run, op, calls[0][:2], _DENIED_ROW, "货位选项关闭时的新增")
    _sql_ok(run, option_set_sql("position", "True"), "打开库存选项 bPostionCheck")
    _sql_ok(run, grant_sql(op.code, "position", pos), "授予货位权限")
    got = [f"{what} {_passed(run, op, (route, body), _DENIED_ROW, '两项权限齐全的' + what)}" for route, body, what in calls]
    _expect(row(run.env, run.spec, revoke_sql(op.code, "warehouse")) == ["0"], "撤销仓库权限后仍有行")
    for route, body, what in calls:
        _denied(run, op, (route, body), _DENIED_ROW, f"只有货位权限的{what}")
    return "；".join(got)


def _positions_body(run: _Run) -> tuple[str, str]:
    op = _reaching(run)
    state = _auth_state(run, op, STOCK_OBJECTS)
    wh, pos, create, change = _position_bodies(run)
    calls = ((_CREATE, create, "新增"), (_UPDATE, change, "修改"))

    def body() -> tuple[str, str]:
        got = _position_steps(run, op, (wh, pos), calls)
        return "PASS", "缺仓库或货位权限时新增、修改 403，货位选项关闭时不核对货位，授权后越过核对：" + got

    return with_restore(body, _auth_restore(run, op, STOCK_OBJECTS, state))


# ---- 项目字段权限 ----


def _field_switch(run: _Run, op: Operator) -> str:
    got = row(run.env, run.spec, switch_sql(_FIELD_KEY))
    if len(got) != 2 or got[0] in ("", "0"):
        raise _NotApplicable(f"账套对象 {_FIELD_KEY} 没有字段权限对象行")
    if row(run.env, run.spec, existing_sql(op.code, _FIELD_KEY, _FIELDS)) != ["0"]:
        raise _NotApplicable("受限操作员已有项目字段的字段权限行，不改动，请人工核对")
    return "0" if got[1] in ("", "0") else "1"


def _field_restore(run: _Run, op: Operator, was: str) -> tuple[tuple[str, Callable[[], str]], ...]:
    def delete() -> str:
        got = restore_row(run.env, run.spec, delete_sql(op.code, _FIELD_KEY, _FIELDS))
        if isinstance(got, str):
            return got
        return "" if len(got) == 2 and got[1] == "0" else f"删除字段权限行后应剩 0 行，实际 {got}"

    undos = [("删除字段权限行", delete)]
    if was == "0":
        undos.append(("恢复字段权限开关",
                      lambda: _restore(run, switch_restore_sql(_FIELD_KEY, 0), "1", "恢复字段权限开关")))
    return tuple(undos)


def _field_bodies(run: _Run) -> tuple[int, dict, dict]:
    """账套操作员建一张带项目的无来源红字采购入库；返回（单据 id, 受限操作员的各请求, 原项目）。"""
    parts = run.pick(free.stock_free_pick_sql(), 8)
    if parts is None:
        raise _NotApplicable("账套挑不到非货位仓库内有结存的普通外购存货")
    have = _projects(run)
    wh, ven, dep, ptype, _rd, inv = (safe_lot(p) for p in parts[:6])
    head = {"red": True, "cwhcode": wh, "cvencode": ven, "cdepcode": dep, "cptcode": ptype, "ddate": run.env.today}
    line = {"cinvcode": inv, "iquantity": 1, "ioricost": 3, "itaxrate": tax_rate(run.env.bag), **have.first}
    body = {"type": "purchase_in", "head": head, "lines": [line]}
    doc = run.made(_CREATE, body, "账套操作员建带项目的采购入库")
    run.drop("purchase_in", doc)
    key = _lines(run, "purchase_in", doc)[0].key

    def change(fields: dict) -> dict:
        return {"type": "purchase_in", "id": doc, "lines": [{"op": "update", "line_id": key, **fields}]}

    calls = {"换项目": (_UPDATE, change(have.second)), "清空项目": (_UPDATE, change(_NONE)),
             "只改备注": (_UPDATE, change({"cbmemo": "PERM"}))}
    return doc, calls, have.first


def _project_body(run: _Run) -> tuple[str, str]:
    op = _reaching(run)
    was = _field_switch(run, op)
    doc, calls, first = _field_bodies(run)
    refused = ("换项目", "清空项目")

    def body() -> tuple[str, str]:
        _passed(run, op, calls["换项目"], _DENIED_FIELD, "字段权限放开时换项目")
        if was == "0":
            on = row(run.env, run.spec, switch_on_sql(_FIELD_KEY))
            _expect(len(on) == 2 and on[0] not in ("", "0"), f"打开字段权限开关未改到行：{on}")
        got = row(run.env, run.spec, insert_sql(op.code, _FIELD_KEY, _FIELDS))
        _expect(got == ["OK", str(len(_FIELDS))], f"插入字段权限行失败：{got}")
        for what in refused:
            _denied(run, op, calls[what], _DENIED_FIELD, what)
        memo = _passed(run, op, calls["只改备注"], _DENIED_FIELD, "项目字段不可见时只改备注")
        _want_project(run, ("purchase_in", doc), first, "各项预演之后")
        return "PASS", f"项目字段不可见时换项目、清空项目 403，只改备注越过核对（{memo}）"

    return with_restore(body, _field_restore(run, op, was))


# ---- 混开发票预演 ----


def _hidden_problem(docs: list, want: dict[str, int], made: str) -> str:
    """want 是来源单据；made 是本次生成的单据类型，须恰好一张、主键为正。"""
    seen = {doc.get("type"): doc.get("id") for doc in docs}
    for kind, ident in want.items():
        if seen.get(kind) != ident:
            return f"预演 docs 缺 {kind} {ident}：{seen}"
    new = [doc.get("id") for doc in docs if doc.get("type") == made]
    if len(new) != 1 or type(new[0]) is not int or new[0] <= 0:
        return f"预演 docs 应恰好有一张主键为正的 {made}，实际主键 {new}"
    for doc in docs:
        if doc.get("state") != "no_permission" or set(doc) - {"type", "id", "state"}:
            return f"{doc.get('type')} 映像应只有 type / id / no_permission，实际键 {sorted(doc)}"
    return ""


def _preview_body(run: _Run) -> tuple[str, str]:
    op = _reaching(run)
    _require_mixed_enabled(run.env)
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货")
    fx, _red = _setup(run, parts)
    status, code, text, payload = _send(run, op, _GEN, _mixed_body(fx))
    if status == 409 and code == "u8_rejected":
        raise _NotApplicable(f"受限操作员的混开预演被 U8 拒绝：{text}"[:240])
    _expect(status == 200, f"受限操作员预演混开发票应 200，实际 {status} {code} {text}"[:240])
    docs = payload.get("docs") or []
    problem = _hidden_problem(docs, {"dispatch": fx.dl_blue, "sale_return": fx.ret_dl}, "sale_invoice")
    _expect(not problem, problem)
    return "PASS", f"没有发货单、退货单读取权限时，预演 {len(docs)} 张映像都只有 type / id / no_permission"


def _function(run: _Run, op: Operator, need: tuple[str, str], ask: tuple[str, dict]) -> str:
    """need 是（功能号, 权限名称）：没有功能号应 403「没有…权限」，有则越过这项核对。"""
    code, title = need
    status, snap = call_as(run.env, op, _SNAP, {})
    _expect(status == 200, f"受限操作员 perm/snapshot 得 {status} {snap.get('code')}")
    text = f"没有{title}权限"
    if code in (snap.get("functions") or []):
        return f"持有 {code}：{_passed(run, op, ask, text, title)}"
    _denied(run, op, ask, text, title)
    return f"缺 {code}：403「{text}」"


def _archive_asks(run: _Run) -> tuple[dict, dict] | None:
    """（新增发运方式, 改批次档案）两个请求正文；账套没有可用数据时返回 None。"""
    code, column = _batch_pick(run.env, run.spec)
    free = run.cell(arc_contrast_pick_sql("shipping_choice"))
    if not code or not free:
        return None
    shipping = {"archive": "shipping_choice", "code": free, "fields": {"name": "U8CO 权限核对"}}
    batch = {"archive": "batch_property", "code": code, "fields": {column: "U8CO"}}
    return shipping, batch


def _function_body(run: _Run) -> tuple[str, str]:
    op = _actor(run)
    asks = _archive_asks(run)
    if asks is None:
        return "N/A", "账套没有可改的批次档案或空闲的发运方式编码"
    shipping, batch = asks
    notes = [_function(run, op, ("AS006", "发运方式新增"), (_ARC_CREATE, shipping)),
             _function(run, op, ("AS703E", "批次档案修改"), (_ARC_UPDATE, batch))]
    return "PASS", "；".join(notes)


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    return lambda env, spec, _step: _guard(env, spec, body)


PERM_WRITE_OPS = {
    "perm_write_positions": _op(_positions_body),
    "perm_write_project_field": _op(_project_body),
    "perm_write_mixed_preview": _op(_preview_body),
    "perm_write_functions": _op(_function_body),
}


def perm_write_cases() -> list[CaseSpec]:
    def case(name: str, title: str, tags: frozenset[str], routes: tuple[str, ...]) -> CaseSpec:
        step = Step("custom", sql_name=name.replace("-", "_"), id_from="none")
        return CaseSpec(name, title, (), (step,), True, optional=True, tags=tags | {"perm"}, routes=routes, exclusive=True)

    stock = frozenset(("stock", "new:other_in", "w:other_in"))
    receipt = frozenset(("stock", "new:purchase_in", "w:purchase_in"))
    sale = _SALE_TAGS | frozenset(("new:sale_return", "new:sale_out", "new:sale_invoice", "w:sale_return",
                                   "w:sale_out", "w:sale_invoice", "stock"))
    return [
        case("perm-write-positions", "受限操作员缺仓库或货位数据权限时，带 positions 的新增、修改 403",
             stock, (_CREATE, _UPDATE, _SNAP)),
        case("perm-write-project-field", "受限操作员项目字段不可见时，采购入库单换项目、清空项目 403",
             receipt, (_CREATE, _UPDATE, _SNAP)),
        case("perm-write-mixed-preview", "受限操作员没有来源读取权限时，蓝红混开发票预演只给 type / id / no_permission",
             sale, (_CREATE, _GEN, _SNAP)),
        case("perm-write-functions", "受限操作员写发运方式、批次档案按功能号 AS006、AS703E 核对",
             frozenset(("arc:shipping_choice", "arc-read:batch_property")), (_ARC_CREATE, _ARC_UPDATE, _SNAP)),
    ]
