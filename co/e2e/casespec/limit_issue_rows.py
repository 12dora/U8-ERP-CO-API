"""限额领料单的行匹配、来源认定和连带写入（自建自删）。

limit-issue-plan-num：新增时给了计划件数就按给的保存，不给按换算率计算。
limit-issue-twin-rows：两行没有行号、存货和仓库相同，同一轮换成同一批号 409（调用 U8 之前）；仓库不同的能认出重建的行。
limit-issue-own-outs：业务类型、业务单号相同而来源不是限额领料的材料出库单，不随撤回、删除清货位，也不列入 deleted_docs。
limit-issue-compose：组合写入里先改计划再按改后的限额生成、生成后撤回、审核出库单后领下一轮，后面的步骤都接着前面写入的内容。
limit-issue-implied：删除限额领料单要放行材料出库单的删除，生成要放行限额领料单的审核；连带删除的材料出库单跨月 409（临时换策略，独占）。

挑不到数据记 N/A。步骤 kind 为 "custom"，sql_name 是操作名（LIMIT_ISSUE_ROWS_OPS 并入 ops_run）。
"""

from __future__ import annotations

from datetime import date, timedelta

from co.e2e.casespec import limit_issue_gen_sql as sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import rowcount
from co.e2e.casespec.limit_issue_gen import (
    _CREATE, _DELETE, _GEN, _KIND, _OUT, _UPDATE, _VERIFY, Item, _delete, _expect, _Limit, _line, _made_op, _op, _stock, _stock_in,
)
from co.e2e.casespec.made_inv import Made
from co.e2e.casespec.mo_alloc import _aux_child
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_limit_sql import plan_sql
from co.e2e.casespec.stock_plus import _dec, _NotApplicable, _Run
from co.e2e.casespec.write_policy import acc_policy, brief, expect, guarded, send
from co.e2e.testdata import MATERIAL_OUT_RD
from co.e2e.testdata import value as td
from co.e2e.wpolicy import PolicySwap


def _plan_num(run: _Run, made: Made) -> tuple[str, str]:
    wh, template, _lot = _stock(run)[0]
    inv, unit = _aux_child(run, made, template)
    rows = [_line((wh, inv, ""), iplanquantity=23.45678, cassunit=unit, **more) for more in ({"iplannum": 4}, {})]
    doc = _Limit(run, rows)
    got = [_dec(cell) for cell in run.cells(sql.plan_num_sql(str(doc.id)))]
    _expect(got == [4, 10], f"计划件数应为给的 4 和按换算率的 10，实际 {[str(one) for one in got]}")
    return "PASS", "给了计划件数按给的保存，不给按换算率"


def _lots(run: _Run) -> tuple[Item, Item]:
    """两个仓库里同一批次存货的同一批号。"""
    one = next((item for item in _stock(run, "batch") if item[2]), None)
    wh = run.cell(sql.other_wh_sql(one[0])) if one else ""
    if one is None or not wh:
        raise _NotApplicable("账套挑不到有批号的库存或第二个仓库")
    _stock_in(run, wh, one[1], 10, cbatch=one[2])
    return one, (wh, one[1], one[2])


def _twin_rows(run: _Run) -> tuple[str, str]:
    one, two = _lots(run)
    twins = _Limit(run, [_line(one), _line(one)])
    _expect(rowcount(run.env, run.spec, sql.clear_rows_sql(str(twins.id))) == 2, "清空行号")
    status, payload = run.send(_GEN, twins.body((1, 1), lot=one[2]))
    text = str(payload.get("message") or "")
    _expect(status == 409 and "行号" in text and payload.get("code") == "state_mismatch", f"相同的两行应 409 要求补行号：{status} {text}")
    twins.level(0, 0)
    apart = _Limit(run, [_line(one), _line(two)])
    rowcount(run.env, run.spec, sql.clear_rows_sql(str(apart.id)))
    run.ok(_GEN, apart.body((1, 2), lot=one[2]), "没有行号、仓库不同的两行换批号")
    _expect(sorted(_dec(row[1]) for row in apart.rows()) == [1, 2], f"累计应为 1、2：{apart.rows()}")
    return "PASS", text


def _lookalike(run: _Run, item: Item, pos: str, doc: _Limit) -> int:
    head = {"ddate": run.env.today, "cwhcode": item[0], "crdcode": td(MATERIAL_OUT_RD)}
    lines = [{"cinvcode": item[1], "iquantity": 1, "cposition": pos}]
    status, payload = run.send(_CREATE, {"type": _OUT, "head": head, "lines": lines})
    if status != 200:
        raise _NotApplicable("账套不能新增无来源材料出库单：" + brief(status, payload))
    out = int(payload["id"])
    run.drop(_OUT, out)
    _expect(rowcount(run.env, run.spec, sql.lookalike_sql(str(out), str(doc.id))) == 1, "改业务单号")
    return out


def _own_outs(run: _Run) -> tuple[str, str]:
    wh, pos = run.pick(sql.position_sql(), 2) or ("", "")
    if not wh:
        raise _NotApplicable("账套没有货位仓库")
    item = (wh, _stock(run)[0][1], "")
    _stock_in(run, wh, item[1], 10, cposition=pos)
    doc = _Limit(run, [_line(item)])
    out = doc.issue(2)[0]
    other = _lookalike(run, item, pos, doc)
    try:
        run.ok(_DELETE, _delete(out), "撤回")
        _expect(run.cell(sql.bins_sql(str(other))) == "1", "撤回不应清掉其他单据的货位")
        out = doc.issue(1)[0]
        route, body, _what = run.undo.pop(-2)
        gone = run.ok(route, body, "删除限额领料单").get("deleted_docs") or []
        _expect([row.get("id") for row in gone] == [out], f"deleted_docs 应只有生成的一张：{gone}")
        _expect(run.cell(sql.bins_sql(str(other))) == "1", "删除不应清掉其他单据的货位")
    finally:
        rowcount(run.env, run.spec, sql.restore_look_sql(str(other)))
    return "PASS", "来源不是限额领料的单据不受撤回、删除影响"


def _steps(run: _Run, *steps: tuple[str, dict]) -> tuple[int, dict]:
    parts = [{"path": route, "as": f"s{at}", "body": body} for at, (route, body) in enumerate(steps)]
    return run.send("/v1/transactions", {"steps": parts})


def _compose(run: _Run) -> tuple[str, str]:
    """限额 5：同一组合先改成 8 再领 7，领料要看到改后的限额，也不能把限额写回 5；生成后可以在同一组合里撤回。"""
    doc = _Limit(run, [_line(_stock(run)[0])])
    more = ("vouchers/update", {"type": _KIND, "id": doc.id, "lines": [{"op": "update", "line_id": doc.lines[0], "iplanquantity": 8}]})
    issue = ("vouchers/generate", doc.body((7,)))
    status, payload = _steps(run, more, issue, ("vouchers/delete", {"type": _OUT, "id": {"$ref": "s1.id"}}))
    _expect(status == 200, "改计划、生成、撤回：" + brief(status, payload))
    doc.level(0)
    status, payload = _steps(run, ("vouchers/update", more[1]), issue)
    _expect(status == 200, "改计划、生成：" + brief(status, payload))
    doc.level(7)
    plan = run.cells(plan_sql(str(doc.id)))[0].split("|")
    _expect(_dec(plan[3]) == 8, f"计划数量应为 8：{plan}")
    out = int(payload["steps"][1]["result"]["id"])
    audit = ("vouchers/verify", {"type": _OUT, "id": out, "action": "verify"})
    status, payload = _steps(run, audit, ("vouchers/generate", doc.body((1,))))
    run.unverify(_OUT, out)
    _expect(status == 200, "审核后领下一轮：" + brief(status, payload))
    doc.level(8)
    return "PASS", "组合写入里改计划、生成、撤回、审核后再领都按前面步骤写入的内容继续"


def _refuse(run: _Run, route: str, body: dict, want: tuple[int, str], pair: tuple[str, str]) -> None:
    status, payload = send(run.env, route, {**body, "dry_run": True})
    detail = payload.get("detail") or {}
    problem = expect(status, payload, want, "连带写入")
    _expect(not problem and (detail.get("type"), detail.get("op")) == pair, f"{problem} detail 应为 {pair}：{detail}")


def _policies(run: _Run, doc: _Limit, swap: PolicySwap) -> tuple[str, str]:
    env, whole = run.env, {"type": _KIND, "id": doc.id}
    allow = [{"type": _KIND, "ops": ["*"]}, {"type": _OUT, "ops": ["generate"]}]
    swap.apply(acc_policy(env, {"allow": allow}))
    _refuse(run, _DELETE, whole, (403, "write_not_allowed"), (_OUT, "delete"))
    swap.apply(acc_policy(env, {"allow": [{"type": _KIND, "ops": ["update"]}, {"type": _OUT, "ops": ["*"]}]}))
    _refuse(run, _GEN, doc.body((1,)), (403, "write_not_allowed"), (_KIND, "verify"))
    rule = {"acc": "*", "type": _OUT, "op": "delete", "mode": "block"}
    swap.apply(acc_policy(env, sameMonth={"rules": [rule]}))
    first = date.fromisoformat(env.today).replace(day=1)
    if first.month == 1:
        return "PASS", "连带写入按策略拒绝；1 月不测跨月"
    _refuse(run, _DELETE, {**whole, "date": (first - timedelta(days=1)).isoformat()}, (409, "cross_month"), (_OUT, "delete"))
    return "PASS", "连带写入按策略拒绝，材料出库单跨月 409"


def _implied(run: _Run) -> tuple[str, str]:
    doc = _Limit(run, [_line(_stock(run)[0])])
    doc.issue(1)

    def body(_env: Env, swap: PolicySwap) -> tuple[str, str]:
        return _policies(run, doc, swap)

    return guarded(run.env, body)


_CASES = (
    ("limit-issue-twin-rows", "限额领料没有行号的明细换批号：相同的两行拒绝，仓库不同的能认出", _twin_rows),
    ("limit-issue-own-outs", "撤回、删除限额领料单只处理来源是它的材料出库单", _own_outs),
    ("limit-issue-compose", "组合写入里的限额领料：改计划、生成、撤回、审核后再领", _compose),
    ("limit-issue-implied", "限额领料单连带写入按写入策略和跨月检查判定", _implied),
)
LIMIT_ISSUE_ROWS_OPS = {name.replace("-", "_"): _op(body) for name, _title, body in _CASES}
LIMIT_ISSUE_ROWS_OPS["limit_issue_plan_num"] = _made_op(_plan_num)


def limit_issue_rows_cases() -> list[CaseSpec]:
    tags = frozenset(("new:limit_issue", "w:limit_issue", "new:material_out", "w:material_out", "stock"))
    routes = (_CREATE, _GEN, _UPDATE, _VERIFY, _DELETE, "/v1/transactions")
    rows = [("limit-issue-plan-num", "限额领料单新增时的计划件数", _plan_num), *_CASES]
    return [CaseSpec(name, title, (), (Step("custom", _GEN, sql_name=name.replace("-", "_"), id_from="none"),), True, optional=True,
                     data=(MATERIAL_OUT_RD,), tags=tags | ({"arc:inventory"} if name.endswith("-num") else set()), routes=routes,
                     exclusive=name.endswith("-implied")) for name, title, _body in rows]
