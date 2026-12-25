"""序列号用例（stock-serials）：其他入库带序列号新增 → 读取 → 审核（序列号在库）→ 其他出库带序列号新增（待出库）
→ 删除出库（退回在库）→ 拒绝路径 → 弃审、删除入库（序列号状态清掉）。

用例不改账套：账套没启用序列号管理（库存选项「启用序列号管理」，AccInformation ST.bEnableSNManage）、或没有序列号管理
（Inventory.bSerial=1）的简单存货时记 N/A。测试通道这样准备（在调试会话里做，会话结束随快照还原）：
  1. 打开库存选项「启用序列号管理」；
  2. 选一个没有现存量和单据的简单存货（无辅计量、自由项、批次、保质期），把它设为序列号管理；
  3. 打开一个不管货位的仓库的序列号管理（Warehouse.bControlSerial=1）：U8 只给这样的仓库记序列号状态。
ST_SNState.iSNState 实测：1 入库单已保存、2 在库、3 出库单已保存、4 已出库。
步骤 kind 为 "custom"，sql_name 是操作名（SERIALS_OPS 并入 ops_run）。
"""

from __future__ import annotations

import secrets

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_serials_sql import plain_inv_sql, serial_pick_sql, sn_detail_sql, sn_states_sql

_CREATE = "/v1/vouchers/create"
_LOAD = "/v1/vouchers/load"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_NAME = "stock-serials"
_OP = "stock_serials"
_MEMO = "CO桥回归"
_PREP = "账套未启用序列号管理或没有序列号管理的简单存货（准备方法见用例说明）"


class _Ctx:
    def __init__(self, run: _Run, parts: list[str]) -> None:
        self.run = run
        self.inv, self.wh, self.dep, self.rd_in, self.rd_out = parts
        self.prefix = "E2ESN-" + secrets.token_hex(4).upper()

    def sn(self, n: int) -> str:
        return f"{self.prefix}-{n}"

    def body(self, kind: str, lines: list[dict]) -> dict:
        rd = self.rd_in if kind == "other_in" else self.rd_out
        head = {"cWhCode": self.wh, "cRdCode": rd, "cDepCode": self.dep, "dDate": self.run.env.today, "cMemo": _MEMO}
        return {"type": kind, "head": head, "lines": lines}

    def line(self, serials: list[str], qty: int | None = None, inv: str = "") -> dict:
        row = {"cInvCode": inv or self.inv, "iQuantity": len(serials) if qty is None else qty, "serials": serials}
        return row | ({"iUnitCost": 1} if inv == "" else {})

    def states(self, want: str, what: str) -> None:
        got = self.run.cell(sn_states_sql(self.inv, self.prefix))
        if got != want:
            raise _Fail(f"{what}：序列号状态应为 [{want}]，实为 [{got}]")

    def refused(self, body: dict, status: int, code: str, what: str) -> None:
        got, payload = self.run.send(_CREATE, body)
        doc = payload.get("id")
        if got == 200 and type(doc) is int and doc > 0:
            self.run.drop(body["type"], doc)  # 不该建成的单据也要删掉
        if got != status or payload.get("code") != code:
            raise _Fail(f"{what}：应 {status} {code}，实为 {got} {payload.get('code')} {payload.get('message')}"[:240])


def _loaded(ctx: _Ctx, kind: str, doc: int, want: list[str]) -> None:
    payload = ctx.run.ok(_LOAD, {"type": kind, "id": doc}, "读取" + kind)
    lines = payload.get("lines") or []
    got = [item.get("sn") for item in (lines[0].get("serials") or [])] if lines else []
    if got != want:
        raise _Fail(f"读取{kind}：serials 应为 {want}，实为 {got}")


def _refusals(ctx: _Ctx) -> None:
    ctx.refused(ctx.body("other_out", [ctx.line([ctx.sn(9)])]), 409, "u8_rejected", "出库不在库的序列号")
    ctx.refused(ctx.body("other_in", [ctx.line([ctx.sn(8)], qty=2)]), 400, "bad_request", "序列号个数与数量不符")
    plain = ctx.run.cell(plain_inv_sql(ctx.wh))
    if plain:
        ctx.refused(ctx.body("other_in", [ctx.line([ctx.sn(7)], inv=plain)]), 400, "bad_request", "非序列号管理的存货")


def _body(run: _Run) -> tuple[str, str]:
    parts = run.pick(serial_pick_sql(), 5)
    if parts is None:
        raise _NotApplicable(_PREP)
    ctx = _Ctx(run, parts)
    doc_in = run.made(_CREATE, ctx.body("other_in", [ctx.line([ctx.sn(1), ctx.sn(2)])]), "带序列号新建其他入库")
    run.drop("other_in", doc_in)
    _loaded(ctx, "other_in", doc_in, [ctx.sn(1), ctx.sn(2)])
    ctx.states(f"{ctx.sn(1)}:1,{ctx.sn(2)}:1", "入库保存后")
    run.ok(_VERIFY, {"type": "other_in", "id": doc_in, "action": "verify"}, "审核其他入库")
    run.unverify("other_in", doc_in)
    ctx.states(f"{ctx.sn(1)}:2,{ctx.sn(2)}:2", "入库审核后")
    doc_out = run.made(_CREATE, ctx.body("other_out", [ctx.line([ctx.sn(1)])]), "带序列号新建其他出库")
    run.drop("other_out", doc_out)
    _loaded(ctx, "other_out", doc_out, [ctx.sn(1)])
    ctx.states(f"{ctx.sn(1)}:3,{ctx.sn(2)}:2", "出库保存后")
    run.settle(1)  # 删除出库
    ctx.states(f"{ctx.sn(1)}:2,{ctx.sn(2)}:2", "出库删除后")
    _refusals(ctx)
    run.settle(2)  # 弃审、删除入库
    ctx.states("", "入库删除后")
    for table, doc in (("ST_SNDetail_OtherIN", doc_in), ("ST_SNDetail_OtherOut", doc_out)):
        if run.cell(sn_detail_sql(table, str(doc))) != "0":
            raise _Fail(f"删除后 {table} 仍有单据 {doc} 的序列号明细")
    return "PASS", f"存货 {ctx.inv} 仓库 {ctx.wh}：入库 {doc_in}、出库 {doc_out} 序列号保存、读取、审核、删除的状态都对，拒绝路径 3 条"


def stock_serials(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


SERIALS_OPS = {_OP: stock_serials}


def serials_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name=_OP, id_from="none")
    title = "序列号：其他入库 / 出库带 serials 新增、读取、审核与删除时 U8 的序列号状态，拒绝路径（账套没准备时 N/A）"
    tags = frozenset(("new:other_in", "new:other_out", "w:other_in", "w:other_out", "stock"))
    return [CaseSpec(_NAME, title, (), (step,), True, tags=tags, routes=(_CREATE, _LOAD, _VERIFY, _DELETE), observe=True)]
