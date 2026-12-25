"""序列号查询用例（stock-serial-list）：带序列号新增其他入库 → stock/serials 按整串、前缀、状态查询和翻页 → 审核 →
新增其他出库 → stock/serial_history 列出两张单据 → 删除、弃审后两条路由都查不到。

账套准备同 stock-serials（启用序列号管理、有序列号管理的简单存货），没有准备时记 N/A。自建自删。
步骤 kind 为 "custom"，sql_name 是操作名（SERIAL_LIST_OPS 并入 ops_run）。
"""

from __future__ import annotations

import secrets

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_serials_sql import serial_pick_sql

_LIST = "/v1/stock/serials"
_HISTORY = "/v1/stock/serial_history"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_NAME = "stock-serial-list"
_OP = "stock_serial_list"
_MEMO = "CO桥回归"
_PREP = "账套未启用序列号管理或没有序列号管理的简单存货（准备方法见 stock-serials 用例说明）"
# ST_SNState.iSNState：待入库、在库、待出库。
_PENDING_IN, _IN_STOCK, _PENDING_OUT = "1", "2", "3"


class _Ctx:
    def __init__(self, run: _Run, parts: list[str]) -> None:
        self.run = run
        self.inv, self.wh, self.dep, self.rd_in, self.rd_out = parts
        self.prefix = "E2ESL-" + secrets.token_hex(4).upper()
        self.sns = [f"{self.prefix}-1", f"{self.prefix}-2"]

    def body(self, kind: str, serials: list[str]) -> dict:
        rd = self.rd_in if kind == "other_in" else self.rd_out
        head = {"cWhCode": self.wh, "cRdCode": rd, "cDepCode": self.dep, "dDate": self.run.env.today, "cMemo": _MEMO}
        line = {"cInvCode": self.inv, "iQuantity": len(serials), "serials": serials}
        return {"type": kind, "head": head, "lines": [line | ({"iUnitCost": 1} if kind == "other_in" else {})]}

    def rows(self, extra: dict) -> list[dict]:
        return self.run.ok(_LIST, extra, "查询序列号").get("items") or []

    def expect(self, extra: dict, want: list[tuple[str, str]], what: str) -> None:
        rows = self.rows(extra)
        got = [(str(row.get("sn")), str(row.get("state"))) for row in rows]
        if got != want:
            raise _Fail(f"{what}：应为 {want}，实为 {got}"[:240])
        bad = [row for row in rows if row.get("inv_code") != self.inv or not row.get("state_name")]
        if bad:
            raise _Fail(what + "：存货编码或状态名称不对")

    def history(self, sn: str) -> list[dict]:
        return self.run.ok(_HISTORY, {"sn": sn, "inv": self.inv}, "查询序列号历史").get("items") or []


def _texts(rows: list[dict], keys: tuple[str, ...], what: str) -> list[tuple[str, ...]]:
    """每行取这几个键；缺键或不是字符串按用例失败处理（排序前校验，保证清理照常执行）。"""
    got = [tuple(row.get(key) for key in keys) for row in rows]
    if not all(isinstance(value, str) for row in got for value in row):
        raise _Fail(f"{what}：{'、'.join(keys)} 应为字符串，实为 {got}"[:240])
    return got


def _paging(ctx: _Ctx) -> None:
    first = ctx.run.ok(_LIST, {"sn_prefix": ctx.prefix, "limit": 1}, "序列号第一页")
    after = first.get("next")
    if type(after) is not int or len(first.get("items") or []) != 1:
        raise _Fail(f"第一页应有 1 行和整数 next，实为 {after}")
    second = ctx.run.ok(_LIST, {"sn_prefix": ctx.prefix, "limit": 1, "after": after}, "序列号第二页")
    got = [sn for (sn,) in _texts(first["items"] + (second.get("items") or []), ("sn",), "序列号翻页")]
    if sorted(got) != ctx.sns or second.get("next") is not None:
        raise _Fail(f"两页应正好是两个序列号，实为 {got}"[:240])


def _documents(ctx: _Ctx, doc_in: int, doc_out: int) -> None:
    keys = ("source", "doc_type", "doc_id")
    got = _texts(ctx.history(ctx.sns[0]), keys, "序列号历史")
    want = [("ST_SNDetail_OtherIN", "other_in", str(doc_in)), ("ST_SNDetail_OtherOut", "other_out", str(doc_out))]
    if sorted(got) != sorted(want):
        raise _Fail(f"序列号历史应为 {want}，实为 {got}"[:240])
    _history_paging(ctx, got)
    if ctx.history(ctx.prefix + "-9"):
        raise _Fail("没有用过的序列号不应有历史")


def _history_paging(ctx: _Ctx, want: list[tuple[str, ...]]) -> None:
    query = {"sn": ctx.sns[0], "inv": ctx.inv, "limit": 1}
    first = ctx.run.ok(_HISTORY, query, "序列号历史第一页")
    after = first.get("next")
    if not isinstance(after, str) or len(first.get("items") or []) != 1:
        raise _Fail(f"历史第一页应有 1 行和游标 next，实为 {after}")
    second = ctx.run.ok(_HISTORY, query | {"after": after}, "序列号历史第二页")
    rows = first["items"] + (second.get("items") or [])
    got = _texts(rows, ("source", "doc_type", "doc_id"), "历史翻页")
    if got != want or second.get("next") is not None:
        raise _Fail(f"历史两页应与整页一致 {want}，实为 {got}"[:240])


def _body(run: _Run) -> tuple[str, str]:
    parts = run.pick(serial_pick_sql(), 5)
    if parts is None:
        run.ok(_LIST, {"limit": 1}, "查询序列号")
        run.ok(_HISTORY, {"sn": "E2ESL-NONE"}, "查询序列号历史")
        raise _NotApplicable(_PREP)
    ctx = _Ctx(run, parts)
    one, two = ctx.sns
    doc_in = run.made(_CREATE, ctx.body("other_in", ctx.sns), "带序列号新建其他入库")
    run.drop("other_in", doc_in)
    pending = [(one, _PENDING_IN), (two, _PENDING_IN)]
    ctx.expect({"sn_prefix": ctx.prefix, "wh": ctx.wh, "state": 1}, pending, "入库保存后按前缀、仓库、状态")
    _paging(ctx)
    run.ok(_VERIFY, {"type": "other_in", "id": doc_in, "action": "verify"}, "审核其他入库")
    run.unverify("other_in", doc_in)
    ctx.expect({"sn": one}, [(one, _IN_STOCK)], "审核后按整串")
    doc_out = run.made(_CREATE, ctx.body("other_out", [one]), "带序列号新建其他出库")
    run.drop("other_out", doc_out)
    ctx.expect({"sn_prefix": ctx.prefix, "inv": ctx.inv, "state": 3}, [(one, _PENDING_OUT)], "出库保存后按状态")
    _documents(ctx, doc_in, doc_out)
    run.settle(3)  # 删除出库、弃审、删除入库
    ctx.expect({"sn_prefix": ctx.prefix}, [], "删除后")
    if ctx.history(one):
        raise _Fail("删除单据后序列号历史应为空")
    return "PASS", f"存货 {ctx.inv} 仓库 {ctx.wh}：入库 {doc_in}、出库 {doc_out} 的序列号状态和历史查询正确"


def stock_serial_list(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


SERIAL_LIST_OPS = {_OP: stock_serial_list}


def serial_list_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name=_OP, id_from="none")
    title = "序列号查询：stock/serials 过滤与翻页、stock/serial_history 单据历史（账套没准备时 N/A）"
    tags = frozenset(("new:other_in", "new:other_out", "w:other_in", "w:other_out", "stock"))
    routes = (_LIST, _HISTORY, _CREATE, _VERIFY, _DELETE)
    return [CaseSpec(_NAME, title, (), (step,), True, tags=tags, routes=routes, observe=True)]
