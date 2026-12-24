"""公司间路由的两账套场景（README「公司间路由」）：卖方出库 → 买方经 API 参照采购订单入库 → 对账 → 倒序退回。

单据的新建、审核、删除用整链用例的写法（chain_base、chain_purchase、stock_plus），直接调各自的桥；
只有 intercompany/generate_buyer 和 reports/intercompany_match 经 API。
"""

from __future__ import annotations

import secrets
from collections.abc import Callable
from contextlib import suppress
from decimal import Decimal
from typing import NamedTuple, TypeVar

from co.e2e.cases import scrub_text
from co.e2e.casespec import pu_settle_manual_sql as sm_sql
from co.e2e.casespec.chain_base import ANY, DELETE, Chain
from co.e2e.casespec.chain_purchase import Source, _order
from co.e2e.casespec.chain_sale import QTY, verified
from co.e2e.casespec.chain_sql import (
    READY_COLS,
    dispatch_watch,
    has_arrival_sql,
    out_watch,
    purchase_in_watch,
    ready_sql,
    so_watch,
    stock_watch,
)
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.pu_settle_manual import _line_id, _Seed
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus import _dispatch, _doc_id, _Fail, _NotApplicable, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import havepo_sql, safe_lot, so_line_sql
from co.e2e.ic_pair_api import LocalApi
from co.e2e.ic_pair_lane import LaneRun

GENERATE = "/v1/co/intercompany/generate_buyer"
MATCH = "/v1/co/reports/intercompany_match"
FAILURES = (_Fail, _NotApplicable, RuntimeError, OSError, ValueError, KeyError)
_LINES = {"purchase_in": "dbo.rdrecords01", "arrival": "dbo.PU_ArrivalVouchs"}
_DETAIL = 400
_Out = TypeVar("_Out")


class StepFailed(Exception):
    """某一步失败，原因已记进 StepLog。"""


def say(text: str) -> None:
    """打印一行。标准输出断开时忽略：输出失败不能打断撤回。"""
    with suppress(OSError, ValueError):
        print(text, flush=True)


class StepLog:
    def __init__(self, needles: list[str]) -> None:
        self.needles = needles
        self.rows: list[dict] = []

    def add(self, name: str, status: str, detail: str = "") -> None:
        text = scrub_text(detail, self.needles)[:_DETAIL]
        self.rows.append({"name": name, "status": status, "detail": text})
        say(f"{status} {name}" + (f"：{text}" if text else ""))

    def step(self, name: str, act: Callable[[], _Out], detail: Callable[[_Out], str] = lambda _made: "") -> _Out:
        try:
            made = act()
        except FAILURES as exc:
            self.add(name, "FAIL", str(exc) or type(exc).__name__)
            raise StepFailed(name) from exc
        self.add(name, "PASS", detail(made))
        return made

    @property
    def failed(self) -> bool:
        return any(row["status"] == "FAIL" for row in self.rows)


class PairPlan(NamedTuple):
    """parts：客户、销售类型、部门、业务员、存货、仓库（卖方）；seed：仓库、供应商、部门、存货、采购类型（买方）。"""

    parts: list[str]
    seed: _Seed
    arrives: bool

    def ic_map(self, seller: str, buyer: str) -> dict:
        """本次运行编造的公司间对照：两边挑到的存货当作同一个存货，编码可以不同。"""
        return {"groups": [{
            "id": "ic-pair",
            "accounts": [seller, buyer],
            "as_customer": {seller: {buyer: self.parts[0]}},
            "as_vendor": {buyer: {seller: self.seed.ven}},
            "inventory": [{"id": "ic-pair-1", "codes": {seller: self.parts[4], buyer: self.seed.inv}}],
        }]}


def made_docs_sql(kind: str, po_line: int) -> str:
    """买方参照这一采购订单行的入库单或到货单：每张一行 id。"""
    line = safe_id(str(po_line))
    return (
        "SET NOCOUNT ON;\nSELECT DISTINCT N'ROW:' + CONVERT(varchar(20), b.ID) AS v\n"
        f"FROM {_LINES[kind]} AS b WHERE b.iPOsID = {line};\n"
    )


def _need_open(run: _Run, flag: str) -> None:
    found = run.pick(ready_sql(flag, run.env.today), READY_COLS)
    if found is None or found[0] != "0":
        raise _Fail("账套本月" + ("销售、库存、应收或总账" if flag == "AR" else "采购、库存、应付或总账") + "已结账")


def _pick_seller(run: _Run) -> list[str]:
    _need_open(run, "AR")
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        raise _Fail("卖方账套缺少数据：需要一张已审核的本位币销售订单（取客户、部门、业务员），以及不管货位的仓库里可用量 >= 4 的可销售简单存货")
    return parts


def _pick_buyer(run: _Run) -> _Seed:
    _need_open(run, "AP")
    parts = run.pick(sm_sql.pick_sql(), 5)
    if parts is None:
        raise _Fail("买方账套缺少数据：需要一张普通采购入库单（取供应商、部门），以及有结存、不批次、不检验的外购存货")
    return _Seed(parts, run.cell(havepo_sql()) == "1")


def _refused(status: int, error: dict) -> str:
    return f"{status} {error.get('code')} {error.get('message')}"


class PairFlow:
    def __init__(self, seller: LaneRun, buyer: LaneRun, log: StepLog) -> None:
        self.seller, self.buyer, self.log = seller, buyer, log
        self.plan: PairPlan | None = None
        self.api: LocalApi | None = None
        self.out = 0

    def _ready(self) -> tuple[PairPlan, LocalApi]:
        if self.plan is None or self.api is None:
            raise RuntimeError("还没有挑单或启动 API")
        return self.plan, self.api

    # ---- 挑单 ----

    def pick(self) -> PairPlan:
        def act() -> PairPlan:
            with self.seller.active():
                parts = _pick_seller(self.seller.run)
            with self.buyer.active():
                seed = _pick_buyer(self.buyer.run)
                arrives = self.buyer.run.cell(has_arrival_sql()) == "1"
            return PairPlan(parts, seed, arrives)

        self.plan = self.log.step("挑单", act, lambda found: f"卖方客户 {found.parts[0]}、存货 {found.parts[4]}；买方供应商 {found.seed.ven}、存货 {found.seed.inv}")
        return self.plan

    # ---- 场景 ----

    def scenario(self) -> None:
        plan, _api = self._ready()
        self.log.step("对账：开始前没有这组往来", self._no_rows)
        with self.seller.active():
            sold = self.log.step("卖方：销售订单、发货单、销售出库单", self._ship, lambda _chain: f"销售出库单 {self.out}")
        with self.buyer.active():
            self._buyer_steps()
        with self.seller.active():
            self.log.step("卖方：倒序退回", sold.unwind)
        self.log.step("对账：退回后这一对消失", self._no_rows)
        for lane in (self.seller, self.buyer):
            bad = lane.run.parity_bad
            if bad:
                self.log.add(lane.title + "：单据核对", "FAIL", bad[0])

    def _ship(self) -> Chain:
        plan, _api = self._ready()
        run, parts = self.seller.run, plan.parts
        chain = Chain(run, [stock_watch(parts[5], parts[4])])
        so = chain.stage("销售订单", lambda: _sale_order(run, parts, QTY))
        chain.add(so_watch(run.cell(so_line_sql(str(so)))), qty=QTY, audited=1, shipped=0)
        dl, line = chain.stage("发货单", lambda: _dispatch(run, so, safe_lot(parts[5]), QTY, ""), {"so.shipped": QTY})
        chain.add(dispatch_watch("dl", line), qty=QTY, audited=1, out=0)
        self.out = chain.stage(
            "销售出库单", lambda: verified(run, "sale_out", _sale_out(run, dl, line, [(QTY, "", "")]), "销售出库单"),
            {"dl.out": QTY, "stock.qty": -QTY},
        )
        chain.add(out_watch("out", self.out), qty=QTY, audited=1)
        return chain

    def _buyer_steps(self) -> None:
        plan, _api = self._ready()
        run, seed, log = self.buyer.run, plan.seed, self.log
        chain = Chain(run, [stock_watch(seed.wh, seed.inv)])
        stock = chain.value("stock.qty")
        order = log.step("买方：采购订单", lambda: _order(chain, seed), lambda made: f"采购订单 {made.doc}")
        log.step("预演（缺省 dry_run）：计划指向该订单，没有新单据",
                 lambda: chain.stage("预演", lambda: self._preview(order), {}))
        key = "ic-pair-" + secrets.token_hex(8)
        moves = {"po.received": QTY, "stock.qty": ANY}
        pin = log.step("正式生成采购入库单，订单累计入库为 2",
                       lambda: chain.stage("正式生成", lambda: self._generate("purchase_in", order, key), moves), lambda doc: f"采购入库单 {doc}")
        log.step("同一个键重发：返回同一张单据", lambda: chain.stage("重发", lambda: self._replay(order, key, pin), {}))
        log.step("换新键重发：409 ic_no_open_po", lambda: chain.stage("换键", lambda: self._no_open_po(order, pin), {}))
        log.step("买方：审核采购入库单", lambda: self._verify_in(chain, pin, stock))
        log.step("对账：这一对已配上，不在未配上的明细里", lambda: self._matched(pin))
        self._arrival()
        log.step("买方：倒序退回", chain.unwind)

    def _verify_in(self, chain: Chain, pin: int, stock: Decimal) -> None:
        run, seed = chain.run, self._ready()[0].seed
        line = _line_id(run.cell(sm_sql.rd_line_sql(pin)), "入库行")
        chain.add(purchase_in_watch("rd", line), qty=QTY, audited=0)
        chain.stage("审核采购入库单", lambda: verified(run, "purchase_in", pin, "采购入库单"), {"rd.audited": 1, "stock.qty": ANY})
        if chain.value("stock.qty") != stock + QTY:
            raise _Fail(f"存货 {seed.inv} 入库审核后现存量应为 {stock + QTY}，实际 {chain.value('stock.qty')}")

    def _arrival(self) -> None:
        plan, _api = self._ready()
        if not plan.arrives:
            self.log.add("到货单（type=arrival）", "N/A", "买方账套没有已审核的普通采购到货单，不用到货单")
            return

        def act() -> int:
            chain = Chain(self.buyer.run, [stock_watch(plan.seed.wh, plan.seed.inv)])
            order = _order(chain, plan.seed)
            key = "ic-pair-" + secrets.token_hex(8)
            doc = chain.stage("到货单", lambda: self._generate("arrival", order, key), {"po.arrived": QTY})
            chain.unwind()
            return doc

        self.log.step("到货单（type=arrival）：另一张订单生成到货单，累计到货为 2，再退回", act, lambda doc: f"到货单 {doc}")

    # ---- generate_buyer ----

    def _ask(self, kind: str, order: Source) -> dict:
        plan, _api = self._ready()
        return {
            "login": self.buyer.login(), "seller_acc": self.seller.acc, "type": kind, "po_id": order.doc,
            "lines": [{"inv_code": plan.parts[4], "quantity": QTY, "seller_id": self.out}],
            "date": self.buyer.run.env.today, "head": {"cWhCode": plan.seed.wh},
        }

    def _docs(self, kind: str, order: Source) -> list[int]:
        return [int(cell) for cell in self.buyer.run.cells(made_docs_sql(kind, order.line))]

    def _extra(self, order: Source, pin: int, kind: str = "purchase_in") -> list[int]:
        """按订单行查买方单据，pin 之外的登记清理并返回（pin 为 0：查到的全部）。"""
        extra = [doc for doc in self._docs(kind, order) if doc != pin]
        for doc in extra:
            self.buyer.run.drop(kind, doc)
        return extra

    def _preview(self, order: Source) -> None:
        plan, api = self._ready()
        status, body = api.call(GENERATE, self._ask("purchase_in", order))
        if status != 200:
            raise _Fail(_refused(status, body))
        extra = self._extra(order, 0)
        if extra:
            raise _Fail(f"预演后买方多出单据 {extra}")
        shown = body.get("plan") or {}
        lines = [(row.get("buyer_inv_code"), row.get("source_line_id"), row.get("quantity")) for row in shown.get("lines") or []]
        if shown.get("po_id") != order.doc or lines != [(plan.seed.inv, order.line, str(QTY))]:
            raise _Fail(f"预演的计划不对：订单 {shown.get('po_id')}（应为 {order.doc}），明细 {lines}")

    def _generate(self, kind: str, order: Source, key: str) -> int:
        """正式生成。只登记按订单行查到的单据（响应里的 id 可能指向别的单据），再核对响应。"""
        api = self._ready()[1]
        try:
            status, body = api.call(GENERATE, {**self._ask(kind, order), "dry_run": False}, key)
            made = self._extra(order, 0, kind)
        except BaseException:
            # 调用或查询中途失败时单据可能已落库，再查一次登记。
            with suppress(*FAILURES):
                self._extra(order, 0, kind)
            raise
        if status != 200:
            raise _Fail(_refused(status, body))
        doc = _doc_id(body)
        if doc == 0:
            raise _Fail("响应没有新单据 id")
        if made != [doc]:
            raise _Fail(f"参照采购订单 {order.doc} 的单据应只有 {doc}，实际 {made}")
        return doc

    def _replay(self, order: Source, key: str, pin: int) -> None:
        status, body = self._ready()[1].call(GENERATE, {**self._ask("purchase_in", order), "dry_run": False}, key)
        if status != 200:
            raise _Fail(_refused(status, body))
        extra = self._extra(order, pin)
        if body.get("id") != pin or extra:
            raise _Fail(f"重发返回的单据是 {body.get('id')}，应为 {pin}" + (f"；多出单据 {extra}" if extra else ""))

    def _no_open_po(self, order: Source, pin: int) -> None:
        key = "ic-pair-" + secrets.token_hex(8)
        status, body = self._ready()[1].call(GENERATE, {**self._ask("purchase_in", order), "dry_run": False}, key)
        extra = self._extra(order, pin)
        if status != 409 or body.get("code") != "ic_no_open_po" or extra:
            raise _Fail(f"应为 409 ic_no_open_po，实际 {_refused(status, body)}" + (f"，多出单据 {extra}" if extra else ""))

    # ---- intercompany_match ----

    def _match(self) -> dict:
        today = self.seller.run.env.today
        body = {
            "logins": [self.seller.login(), self.buyer.login()], "date_from": today, "date_to": today,
            "seller": {"acc": self.seller.acc, "type": "sale_out"}, "buyer": {"acc": self.buyer.acc, "type": "purchase_in"},
        }
        status, found = self._ready()[1].call(MATCH, body)
        if status != 200:
            raise _Fail(_refused(status, found))
        return found

    def _no_rows(self) -> None:
        found = self._match()
        count = {key: len(found.get(key) or []) for key in ("matched", "unmatched_seller", "unmatched_buyer")}
        if any(count.values()):
            raise _Fail(f"当天这组客户、供应商和存货已有出入库 {count}；会话里有以前留下的单据时先 session reset")

    def _matched(self, pin: int) -> None:
        found = self._match()
        pairs = [(row["seller"].get("id"), row["buyer"].get("id")) for row in found.get("matched") or []]
        left = [row.get("id") for key in ("unmatched_seller", "unmatched_buyer") for row in found.get(key) or []]
        if pairs != [(self.out, pin)] or left:
            raise _Fail(f"matched 应只有 {(self.out, pin)}，实际 {pairs}；未配上的单据 {left}")


def cleanup(lane: LaneRun) -> str:
    """撤回还登记着的单据（后进先出）；返回没能撤回的说明，全部撤回时为空串。"""
    run = lane.run
    if not run.undo:
        return ""
    docs = "、".join(f"{extra['type']} {extra['id']}" for route, extra, _what in run.undo if route == DELETE)
    try:
        with lane.active():
            left = run.cleanup()
    except Exception as exc:
        left = f"清理中断（{str(exc) or type(exc).__name__}），待核对的单据：{docs}"
    return f"{lane.title}：{left}" if left else ""
