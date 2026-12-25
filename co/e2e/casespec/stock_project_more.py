"""出入库单项目并发与红字负单价行修改用例，全程自建自删。

stock-project-concurrent：两张单据按相反顺序引用两个项目，新增、修改同时发出，全部成功（不死锁）。
stock-red-cost-memo：红字其他入库、其他出库行的单价改成负数（接口不让新写入）后只改备注，U8 组件拒绝保存，
  接口透传原文，单价、金额不变。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec import stock_free_edit_sql as free
from co.e2e.casespec import stock_project_sql as q
from co.e2e.casespec.arap_gen_run import fire
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _dec, _doc_id, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot
from co.e2e.casespec.stock_project import _head, _lines, _projects

_CREATE = "/v1/vouchers/create"
_UPD = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_ROUNDS = 5


def _spot(run: _Run) -> tuple[str, str]:
    parts = run.pick(free.stock_free_pick_sql(), 8)
    if parts is None:
        raise _NotApplicable("账套挑不到有结存的普通存货")
    return safe_lot(parts[0]), safe_lot(parts[5])


def _both(run: _Run, jobs: list[tuple[str, dict]], what: str) -> list[dict]:
    """同时发出两个请求，都应 200；新建出来的单据先记清理。"""
    got = fire(run.env, jobs)
    for (route, extra), (status, payload) in zip(jobs, got):
        if route == _CREATE and status == 200:
            run.drop(extra["type"], _doc_id(payload))
    bad = [f"{status} {payload.get('code')} {payload.get('message')}" for status, payload in got if status != 200]
    if bad:
        raise _Fail(f"{what}：{'；'.join(bad)}"[:220])
    return [payload for _status, payload in got]


def _concurrent_body(run: _Run) -> tuple[str, str]:
    have = _projects(run)
    wh, inv = _spot(run)
    head = _head(run, "other_in", wh)
    pairs = ((have.first, have.second), (have.second, have.first))
    jobs = [(_CREATE, {"type": "other_in", "head": head,
                       "lines": [{"cinvcode": inv, "iquantity": 1, **pair} for pair in order]}) for order in pairs]
    docs: list[int] = []
    for turn in range(_ROUNDS):
        docs = [_doc_id(payload) for payload in _both(run, jobs, f"第 {turn + 1} 轮同时新增")]
    keys = [[line.key for line in _lines(run, "other_in", doc)] for doc in docs]
    for turn in range(_ROUNDS):
        flip = pairs if turn % 2 else pairs[::-1]
        edits = [(_UPD, {"type": "other_in", "id": doc,
                         "lines": [{"op": "update", "line_id": key, **pair} for key, pair in zip(lines, order)]})
                 for doc, lines, order in zip(docs, keys, flip)]
        _both(run, edits, f"第 {turn + 1} 轮同时修改")
    return "PASS", f"两个项目按相反顺序引用，同时新增、修改各 {_ROUNDS} 轮全部成功"


def _cost_row(run: _Run, kind: str, doc: int) -> list[str]:
    return run.cell(q.cost_sql(kind, doc)).split("|")


def _red_cost_doc(run: _Run, kind: str, wh: str, inv: str) -> None:
    line = {"cinvcode": inv, "iquantity": -1, "iunitcost": 3}
    doc = run.made(_CREATE, {"type": kind, "head": _head(run, kind, wh), "lines": [line]}, f"新建红字 {kind}")
    run.drop(kind, doc)
    if run.cell(q.negate_cost_sql(kind, doc)) != "1":
        raise _Fail(f"{kind} 自建单改单价应改 1 行")
    before = _cost_row(run, kind, doc)
    key = _lines(run, kind, doc)[0].key
    edit = {"type": kind, "id": doc, "lines": [{"op": "update", "line_id": key, "cbmemo": "ST-COST"}]}
    status, payload = run.send(_UPD, edit)
    message = str(payload.get("message") or "")
    if (status, payload.get("code")) != (409, "u8_rejected") or "单价不能小于零" not in message:
        raise _Fail(f"{kind} 负单价行改备注应由 U8 拒绝，实际 {status} {payload.get('code')} {message}"[:220])
    after = _cost_row(run, kind, doc)
    if [_dec(cell) for cell in after] != [_dec(cell) for cell in before]:
        raise _Fail(f"{kind} 被拒后单价、金额应不变：{before} → {after}")


def _red_cost_body(run: _Run) -> tuple[str, str]:
    wh, inv = _spot(run)
    for kind in ("other_in", "other_out"):
        _red_cost_doc(run, kind, wh, inv)
    return "PASS", "红字其他入库、其他出库负单价行改备注由 U8 组件拒绝（单价不能小于零），单价、金额不变"


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run_op


STOCK_PROJECT_MORE_OPS = {"stock_project_concurrent": _op(_concurrent_body), "stock_red_cost_memo": _op(_red_cost_body)}


def stock_project_more_cases() -> list[CaseSpec]:
    tags = frozenset(("new:other_in", "w:other_in", "new:other_out", "w:other_out", "stock"))
    rows = (
        ("stock-project-concurrent", "两张单据按相反顺序引用两个项目，同时新增、修改不死锁"),
        ("stock-red-cost-memo", "红字其他入库、其他出库负单价行改备注由 U8 组件拒绝"),
    )
    return [CaseSpec(name, title, (), (Step("custom", sql_name=name.replace("-", "_"), id_from="none"),), True,
                     optional=True, tags=tags, routes=(_CREATE, _UPD, _DELETE))
            for name, title in rows]
