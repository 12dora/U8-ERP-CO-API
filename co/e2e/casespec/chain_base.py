"""整条业务链用例的公共骨架：同一批单据逐步向前，每一步之后核对被观察的列，再逐步退回到每一步之前的值。

Chain.stage：执行一步，核对该动的列正好动了给定的数、其余被观察的列不变，并记下这一步之前的值。
Chain.add：某一步产生了新单据，从此观察它的行（数量、审核标志、累计列），顺便核对刚落库的值。
Chain.unwind：按清理登记（stock_plus._Run.undo）倒序逐步撤回，每撤回一步就核对被观察的列回到这一步之前的值，
  最后核对本链的单据都已删除、凭证的外部业务号没有残留。
例外只有一种（README「加用例」规则 2）：蓝字销售发票复核又弃复后 U8 没有退回已复核开票数量，删除 409。这时发票和它上游的单据
留给快照还原，unwind 返回说明；它下游的各步已经逐步核对过。
"""

from __future__ import annotations

from collections.abc import Callable, Mapping
from decimal import Decimal
from typing import NamedTuple, TypeVar

from co.e2e.casespec.chain_sql import Watch, batch_sql
from co.e2e.casespec.compose_chains_proof import is_stale_refuse
from co.e2e.casespec.compose_chains_sql import doc_exists_sql
from co.e2e.casespec.refund_voucher_sql import left_sql
from co.e2e.casespec.stock_plus import _dec, _Fail, _Run

DELETE = "/v1/vouchers/delete"
# 列的变动写成下面两个值时不核对具体数：MORE 只要求变大（行数由 U8 决定），ANY 不核对（只核对撤回后复原）。
MORE = "more"
ANY = "any"
_SHOW = 3
_Made = TypeVar("_Made")
Moves = Mapping[str, object]


class _Mark(NamedTuple):
    title: str
    depth: int
    before: dict[str, Decimal]


class Chain:
    def __init__(self, run: _Run, watches: list[Watch]) -> None:
        self.run = run
        self.watches = list(watches)
        self.last = self._read(self.watches)
        self.marks: list[_Mark] = []
        self.gone: list[tuple[str, int]] = []
        self.vouchers: list[str] = []

    # ---- 读 ----

    def _read(self, watches: list[Watch]) -> dict[str, Decimal]:
        rows = {row.split("|", 1)[0]: row.split("|")[1:] for row in self.run.cells(batch_sql(watches))}
        found: dict[str, Decimal] = {}
        for item in watches:
            cells = rows.get(item.name, [])
            if len(cells) != len(item.columns):
                raise _Fail(f"回读不到 {item.name}（{'、'.join(item.columns)}）")
            found.update({f"{item.name}.{col}": _dec(cell.strip()) for col, cell in zip(item.columns, cells, strict=True)})
        return found

    def value(self, key: str) -> Decimal:
        return self.last[key]

    def add(self, item: Watch, **stored: object) -> None:
        """开始观察 item，并核对刚落库的值（stored：列名 → 值）。"""
        got = self._read([item])
        bad = [f"{item.name}.{col} 应为 {want}，实际 {got[f'{item.name}.{col}']}"
               for col, want in stored.items() if got[f"{item.name}.{col}"] != Decimal(str(want))]
        if bad:
            raise _Fail("落库的值不对：" + "；".join(bad[:_SHOW]))
        self.watches.append(item)
        self.last.update(got)

    # ---- 向前 ----

    def stage(self, title: str, act: Callable[[], _Made], moves: Moves | Callable[[_Made], Moves] | None = None) -> _Made:
        mark = _Mark(title, len(self.run.undo), dict(self.last))
        made = act()
        self.marks.append(mark)
        want = moves(made) if callable(moves) else moves or {}
        after = self._read(self.watches)
        unknown = sorted(set(want) - set(after))
        if unknown:
            raise ValueError(f"{title}：没有观察 {unknown}")
        self._same(title + "后", {key: _expected(mark.before[key], after[key], want.get(key, 0)) for key in after}, after)
        self.last = after
        return made

    def _same(self, when: str, want: Mapping[str, object], got: Mapping[str, Decimal]) -> None:
        bad = [f"{key} 应为 {value}，实际 {got.get(key)}" for key, value in want.items() if got.get(key) != value]
        if bad:
            raise _Fail(f"{when}：" + "；".join(bad[:_SHOW]))

    # ---- 退回 ----

    def _undo_to(self, depth: int) -> str:
        """执行登记到 depth 为止的清理动作；蓝字发票删不掉（已知残留）时清空登记并返回说明。"""
        while len(self.run.undo) > depth:
            route, extra, what = self.run.undo.pop()
            status, payload = self.run.send(route, extra)
            if status != 200:
                if route == DELETE and _stale_blue(extra, status, payload):
                    self.run.undo.clear()
                    return f"；发票 {extra['id']} 弃复后删除 409（U8 没有退回已复核开票数量），连同上游单据留给快照还原"
                raise _Fail(f"{what}：{status} {payload.get('code')} {payload.get('message')}")
            if route == DELETE:
                self.gone.append((str(extra["type"]), int(extra["id"])))
            if extra.get("pz_id"):
                self.vouchers.append(str(extra["pz_id"]))
        return ""

    def step_back(self) -> str:
        """只撤回最近一步并核对回到这一步之前的值；返回说明同 _undo_to。"""
        mark = self.marks.pop()
        note = self._undo_to(mark.depth)
        if not note:
            names = {key.split(".", 1)[0] for key in mark.before}
            self.watches = [item for item in self.watches if item.name in names]
            self.last = self._read(self.watches)
            self._same(f"撤回「{mark.title}」后", mark.before, self.last)
        return note

    def unwind(self) -> str:
        """逐步撤回并核对；返回附在结果后面的说明（全部撤回时为空串）。"""
        note = ""
        while self.marks and not note:
            note = self.step_back()
        for kind, doc in self.gone:
            if self.run.cell(doc_exists_sql(kind, doc)) != "0|0":
                raise _Fail(f"删除后 {kind} {doc} 仍有残留")
        for pz in self.vouchers:
            if self.run.cell(left_sql(pz)) != "0":
                raise _Fail(f"取消制单后仍有行引用外部业务号 {pz}")
        return note or "；逐步撤回后每一步都回到原值，单据和凭证没有残留"


def _stale_blue(extra: dict, status: int, payload: dict) -> bool:
    # 红字发票（退货单一侧）弃复后能删，同样的拒绝算失败。
    return extra.get("type") == "sale_invoice" and is_stale_refuse(status, payload) and "退货单" not in str(payload.get("message"))


def _expected(before: Decimal, after: Decimal, move: object) -> object:
    if move == ANY:
        return after
    if move == MORE:
        return after if after > before else f"大于 {before}"
    return before + Decimal(str(move))
