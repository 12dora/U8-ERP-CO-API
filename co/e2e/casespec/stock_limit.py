"""限额领料单（limit_issue）自身的回归用例，全程自建自删；参照它生成材料出库单的用例在 limit_issue_gen。

limit-issue-create-delete：新增预演不落库 → 新增两行 → 读取、列表 → 删除后读取 404；缺产品、缺仓库、负的计划数量 400。
limit-issue-update：改表头、改行、加行、换存货、删行；领料后只能改计划数量，改到已领数量以下由 U8 按「允许超限额领料」选项判断。
limit-issue-close：关闭后不能再关闭、修改、领料、审核、删除，打开后可以继续领料。
limit-issue-round-end：本轮材料出库单未审核时审核 409；审核后本次数量清空、累计保留；没有弃审。
limit-issue-refuse：存货不存在、日期格式不对被拒；有已审核的材料出库单时删除 409，都未审核时连同材料出库单删除并在响应里列出。

挑不到数据记 N/A。步骤 kind 为 "custom"，sql_name 是操作名（STOCK_LIMIT_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.limit_issue_gen import _KIND, _OUT, _audit, _conflict, _expect, _Limit, _line, _op, _pair, _stock
from co.e2e.casespec.limit_issue_gen_sql import option_sql, product_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_limit_sql import out_count_sql, plan_sql
from co.e2e.casespec.stock_plus import _dec, _NotApplicable, _Run
from co.e2e.testdata import MATERIAL_OUT_RD
from co.e2e.testdata import value as td

_CREATE, _LOAD, _LIST = "/v1/vouchers/create", "/v1/vouchers/load", "/v1/vouchers/list"
_UPDATE, _VERIFY = "/v1/vouchers/update", "/v1/vouchers/verify"
_DELETE, _CLOSE = "/v1/vouchers/delete", "/v1/vouchers/close"
_MEMO = "CO桥限额领料回归"


def _refused(run: _Run, route: str, body: dict, want: tuple[int, str], what: str) -> None:
    status, payload = run.send(route, body)
    message = str(payload.get("message") or "")
    _expect(status == want[0] and want[1] in message, f"{what} 应 {want[0]}「{want[1]}」，实际 {status} {payload.get('code')} {message}")


def _plan(run: _Run, doc: _Limit) -> list[list[str]]:
    return [cell.split("|") for cell in run.cells(plan_sql(str(doc.id)))]


def _ref(doc: _Limit, **more: object) -> dict:
    return {"type": _KIND, "id": doc.id, **more}


def _state(run: _Run, doc: _Limit) -> dict:
    return run.ok(_LOAD, _ref(doc), "读取").get("state") or {}


def _gone(run: _Run, doc: _Limit) -> None:
    status, _payload = run.send(_LOAD, _ref(doc))
    _expect(status == 404, f"删除后读取应 404，实际 {status}")


def _create_delete(run: _Run) -> tuple[str, str]:
    one, two = _pair(_stock(run), True)
    parts = run.pick(product_sql(), 2)
    if parts is None:
        raise _NotApplicable("账套挑不到产品")
    head = {"plandate": run.env.today, "cpspcode": parts[0], "quantity": 1, "crdcode": td(MATERIAL_OUT_RD), "cmemory": _MEMO}
    line = _line(one, iplanquantity=5)
    body = {"type": _KIND, "head": head, "lines": [line]}
    dry = run.ok(_CREATE, {**body, "dry_run": True}, "预演新增")
    _expect(dry.get("mode") == "rollback", f"新增预演应为 rollback：{dry.get('mode')}")
    no_product = {key: value for key, value in head.items() if key != "cpspcode"}
    _refused(run, _CREATE, {**body, "head": no_product}, (400, "cpspcode"), "缺产品")
    _refused(run, _CREATE, {**body, "lines": [{"cinvcode": one[1], "iplanquantity": 5}]}, (400, "cwhcode"), "缺仓库")
    _refused(run, _CREATE, {**body, "lines": [_line(one, iplanquantity=-1)]}, (400, ""), "负的计划数量")
    doc = _Limit(run, [_line(one), _line(two, iplanquantity=0)], {"cmemory": _MEMO})
    read = run.ok(_LOAD, _ref(doc), "读取")
    state = read.get("state") or {}
    _expect(len(read.get("lines") or []) == 2 and read["head"].get("cmemory") == _MEMO, "读取的表头或行数不符")
    _expect((state.get("closed"), state.get("round_open")) == (False, False), f"新单据的状态不符：{state}")
    _expect([_dec(row[3]) for row in _plan(run, doc)] == [Decimal(5), Decimal(0)], "计划数量不符")
    page = run.ok(_LIST, {"type": _KIND, "after": doc.id - 1, "limit": 200}, "列表")
    _expect(doc.id in [item.get("id") for item in page.get("items") or []], "列表里没有新单据")
    run.settle(1)
    _gone(run, doc)
    return "PASS", f"限额领料单({doc.id}) 新增、读取、列表、删除"


def _below_issued(run: _Run, body: dict) -> str:
    """计划改到已领数量以下：库存选项「允许超限额领料」关闭时 U8 拒绝，打开时按存货的超额上限，两种结果都可能。"""
    status, payload = run.send(_UPDATE, body)
    message = str(payload.get("message") or "")
    allowed = run.cell(option_sql()) == "True"
    _expect(status == 409 or (status == 200 and allowed), f"计划改到已领数量以下 应 409，实际 {status} {payload.get('code')} {message}")
    return "计划改到已领数量以下：" + (message if status == 409 else "账套允许超限额领料，已接受")


def _update(run: _Run) -> tuple[str, str]:
    one, two = _pair(_stock(run), True)
    doc = _Limit(run, [_line(one), _line(two)])
    lines = [{"op": "update", "line_id": doc.lines[0], "iplanquantity": 6, "cbmemo": _MEMO}, {"op": "delete", "line_id": doc.lines[1]},
             {"op": "add", **_line(one, iplanquantity=2)}]
    body = _ref(doc, head={"cmemory": _MEMO, "quantity": 2}, lines=lines)
    run.ok(_UPDATE, {**body, "dry_run": True}, "预演修改")
    run.ok(_UPDATE, body, "修改")
    rows = _plan(run, doc)
    _expect([(row[2], _dec(row[3]), row[5]) for row in rows] == [(one[1], 6, _MEMO), (one[1], 2, "")], f"修改后的行不符：{rows}")
    swap = [{"op": "update", "line_id": int(rows[1][0]), "cinvcode": two[1]}]
    run.ok(_UPDATE, _ref(doc, lines=swap), "换存货")
    _expect(_plan(run, doc)[1][2] == two[1], "换存货后的行不符")
    doc.lines = [int(row[0]) for row in rows]
    doc.issue(4)
    _conflict(run, _UPDATE, _ref(doc, head={"cmemory": "改"}), "领料后改表头")
    plan = {"op": "update", "line_id": doc.lines[0]}
    text = _below_issued(run, _ref(doc, lines=[{**plan, "iplanquantity": 3}]))
    run.ok(_UPDATE, _ref(doc, lines=[{**plan, "iplanquantity": 9}]), "领料后增加计划")
    _expect(_dec(_plan(run, doc)[0][3]) == 9, "领料后增加计划没有写入")
    doc.level(4, 0)
    return "PASS", "改表头、改行、加行、删行、换存货；领料后只改计划数量；" + text


def _close(run: _Run) -> tuple[str, str]:
    doc = _Limit(run, [_line(_stock(run)[0])])
    run.ok(_CLOSE, _ref(doc, action="close"), "关闭")
    run.undo.append((_CLOSE, _ref(doc, action="open"), "打开限额领料单"))
    _expect(_state(run, doc).get("closed") is True, "关闭后 state.closed 应为 true")
    _conflict(run, _CLOSE, _ref(doc, action="close"), "再次关闭")
    _conflict(run, _UPDATE, _ref(doc, head={"cmemory": "改"}), "关闭后修改")
    _conflict(run, _VERIFY, _ref(doc, action="verify"), "关闭后审核")
    _conflict(run, _DELETE, _ref(doc), "关闭后删除")
    text = doc.refused("关闭后领料", 1)
    run.settle(1)
    _expect(_state(run, doc).get("closed") is False, "打开后 state.closed 应为 false")
    doc.issue(1)
    doc.level(1)
    return "PASS", "关闭后的操作都被拒，打开后可以领料；" + text


def _round_end(run: _Run) -> tuple[str, str]:
    doc = _Limit(run, [_line(_stock(run)[0])])
    out = doc.issue(2)[0]
    _expect(_state(run, doc).get("round_open") is True, "领料后 state.round_open 应为 true")
    text = _conflict(run, _VERIFY, _ref(doc, action="verify"), "材料出库单未审核时结束本轮")
    _audit(run, out)
    done = run.ok(_VERIFY, _ref(doc, action="verify"), "结束本轮")
    _expect((done.get("state") or {}).get("round_open") is False, "审核后 state.round_open 应为 false")
    _expect(_dec(_plan(run, doc)[0][4]) == 0, "审核后本次数量应清空")
    doc.level(2)
    _refused(run, _VERIFY, _ref(doc, action="unverify"), (400, "没有弃审"), "弃审")
    return "PASS", "结束本轮后本次数量清空、累计保留；" + text


def _refuse(run: _Run) -> tuple[str, str]:
    item = _stock(run)[0]
    doc = _Limit(run, [_line(item)])
    head = {"plandate": run.env.today, "cpspcode": item[1], "quantity": 1}
    unknown = {"type": _KIND, "head": head, "lines": [{"cwhcode": item[0], "cinvcode": "E2E-NO-SUCH", "iplanquantity": 1}]}
    status, payload = run.send(_CREATE, unknown)
    _expect(status in (400, 409), f"存货不存在应被拒绝，实际 {status} {payload.get('message')}")
    _refused(run, _UPDATE, _ref(doc, head={"plandate": "2026/1/1"}), (400, "plandate"), "日期格式")
    out = doc.issue(1)[0]
    _audit(run, out)
    text = _conflict(run, _DELETE, _ref(doc), "有已审核的材料出库单时删除")
    run.settle(1)
    route, body, _what = run.undo.pop()
    gone = run.ok(route, body, "删除")
    _expect([(row.get("type"), row.get("id")) for row in gone.get("deleted_docs") or []] == [(_OUT, out)], f"deleted_docs 不符：{gone.get('deleted_docs')}")
    _expect(run.cell(out_count_sql(str(out))) == "0", "材料出库单应一起删除")
    _gone(run, doc)
    return "PASS", text


_CASES = (
    ("limit-issue-create-delete", "限额领料单新增、读取、列表、删除；缺产品、缺仓库、负数量被拒", _create_delete),
    ("limit-issue-update", "限额领料单改表头、改行、加行、删行、换存货；领料后只能改计划数量", _update),
    ("limit-issue-close", "限额领料单关闭后不能操作，打开后可以领料", _close),
    ("limit-issue-round-end", "限额领料单审核：结束本轮，本次数量清空、累计保留", _round_end),
    ("limit-issue-refuse", "限额领料单的拒绝条件；删除连同未审核的材料出库单", _refuse),
)
STOCK_LIMIT_OPS = {name.replace("-", "_"): _op(body) for name, _title, body in _CASES}


def stock_limit_cases() -> list[CaseSpec]:
    tags = frozenset(("new:" + _KIND, "w:" + _KIND, "new:" + _OUT, "w:" + _OUT, "stock"))
    routes = (_CREATE, _UPDATE, _VERIFY, _DELETE, _LOAD, _LIST, _CLOSE, "/v1/vouchers/generate")
    return [CaseSpec(name, title, (), (Step("custom", sql_name=name.replace("-", "_"), id_from="none"),), True, optional=True,
                     data=(MATERIAL_OUT_RD,), tags=tags, routes=routes) for name, title, _body in _CASES]
