"""整条业务链用例的假桥与假账套：每个写入动作按登记的变动改被观察的列，撤回动作原样减回去。不连接服务器。

EFFECTS 是按 U8 行为写下的变动：键是「动作 类型#第几张」，值是「观察名.列」→ 变动。
"""

from __future__ import annotations

import re
from collections import Counter
from decimal import Decimal
from types import SimpleNamespace
from unittest import mock

from co.client.u8co_client import U8CoError
from co.e2e.casespec import chain_sql as cq
from co.e2e.casespec import stock_plus as sp
from co.e2e.casespec.chain_sql import DocNo, Watch
from co.e2e.casespec.model import CaseSpec, Step

_NAME = re.compile(r"N'ROW:([a-z_]+)\|'")
_OPEN = cq.open_watch("x", "AR", DocNo("26", "1")).columns
_WATCHES: tuple[Watch, ...] = (
    cq.so_watch("1"), cq.dispatch_watch("dl", "1"), cq.dispatch_watch("ret", "1"), cq.out_watch("out", 1), cq.out_watch("red_out", 1),
    cq.sale_invoice_watch("inv", 1), cq.stock_watch("W", "I"), cq.po_watch(1), cq.arrival_watch("arr", 1),
    cq.purchase_in_watch("rd", 1), cq.purchase_in_watch("red_rd", 1), cq.purchase_invoice_watch("bill", 1),
    cq.ledger_watch("AR", "C"), cq.close_watch("fund", 1),
)
SALE_COLS = {item.name: item.columns for item in _WATCHES}
SALE_COLS.update({"red": cq.sale_invoice_watch("red", 1).columns})
SALE_COLS.update({name: _OPEN for name in ("inv_open", "red_open", "bill_open")})
PU_COLS = {**SALE_COLS, "red": cq.purchase_invoice_watch("red", 1).columns, "ret": cq.arrival_watch("ret", 1).columns}
_FORWARD = {"/v1/vouchers/create": "create", "/v1/vouchers/generate": "create", "/v1/arap/voucher": "voucher",
            "/v1/arap/writeoff": "writeoff", "/v1/arap/red_offset": "offset"}
_BACK = {"/v1/vouchers/delete": "create", "/v1/arap/voucher/delete": "voucher", "/v1/arap/writeoff/cancel": "writeoff",
         "/v1/arap/process/cancel": "offset"}
STALE = "发票复核后又弃复，U8 未回退发货单的已复核开票数量，删除后累计开票数无法回退，请在 U8 客户端处理"
STALE_RED = STALE.replace("发货单", "退货单")
Effects = dict[str, dict[str, object]]


class FakeU8:
    def __init__(self, effects: Effects, answers: list[tuple[str, object]], cols: dict[str, tuple[str, ...]] | None = None) -> None:
        self.effects, self.answers, self.cols = effects, answers, cols or SALE_COLS
        self.cells: Counter = Counter()
        self.serial: Counter = Counter()
        self.done: dict[tuple[str, str], str] = {}
        self.calls: list[str] = []
        self.bodies: list[tuple[str, dict]] = []
        self.refuse: dict[str, str] = {}
        self.next_id = 1000

    # ---- 桥 ----

    def call(self, route: str, fields: dict) -> dict:
        self.bodies.append((route, dict(fields)))
        if route == "/v1/vouchers/verify":
            return self._verify(fields)
        if route in _BACK:
            return self._back(_BACK[route], str(fields.get("type") or ""), self._ref(fields))
        return self._forward(_FORWARD[route], str(fields.get("type") or ""), fields)

    @staticmethod
    def _ref(fields: dict) -> str:
        return str(fields.get("id") or fields.get("pz_id") or fields.get("cancel_no"))

    def _apply(self, key: str, sign: int) -> None:
        for cell, move in self.effects.get(key, {}).items():
            self.cells[cell] += sign * Decimal(str(move))

    def _verify(self, fields: dict) -> dict:
        action, kind, doc = fields["action"], fields["type"], str(fields["id"])
        forward = action.replace("unverify", "verify")
        if action != forward:
            return self._back(forward, kind, doc)
        number = self.done[("create " + kind, doc)].rsplit("#", 1)[1]
        return self._record(f"{forward} {kind}", doc, number)

    def _forward(self, op: str, kind: str, fields: dict) -> dict:
        self.next_id += 1
        side = str(fields.get("flag") or ("AR" if fields.get("receipt", {}).get("type") == "ar_receipt" else "AP"))
        refs = {"create": self.next_id, "voucher": f"{side}{self.next_id}", "writeoff": f"HX{side}{self.next_id}",
                "offset": f"H{'R' if side == 'AR' else 'P'}{side}{self.next_id}"}
        name = f"{op} {kind}".strip()
        self.serial[name] += 1
        done = self._record(name, str(refs[op]), str(self.serial[name]))
        return {**done, "id": self.next_id, "code": str(self.next_id), "pz_id": refs["voucher"],
                "cancel_no": refs["writeoff"] if op == "writeoff" else refs["offset"], "lines": 1}

    def _record(self, name: str, ref: str, number: str) -> dict:
        self._apply(f"{name}#{number}", 1)
        self.done[(name, ref)] = f"{name}#{number}"
        self.calls.append(f"{name}#{number}")
        return {"ok": True}

    def _back(self, op: str, kind: str, ref: str) -> dict:
        name = next(key for key in self.done if key[1] == ref and key[0].split(" ")[0] == op and kind in ("", *key[0].split(" ")[1:], key[0]))
        what = self.done[name]
        if op == "create" and what in self.refuse:
            raise U8CoError(409, "state_mismatch", self.refuse[what])
        del self.done[name]
        self._apply(what, -1)
        self.calls.append("undo " + what)
        return {"ok": True}

    # ---- 账套 ----

    def sql(self, _env: object, query: str, _label: str) -> str:
        names = _NAME.findall(query)
        if names:
            return "".join(f"ROW:{name}|" + "|".join(str(self.cells[f"{name}.{col}"]) for col in self.cols[name]) + "\n" for name in names)
        for part, answer in self.answers:
            if part in query:
                text = answer.pop(0) if isinstance(answer, list) else answer
                return f"ROW:{text}\n" if text != "" else ""
        raise AssertionError("没有准备回答：" + query[:200])


def run_case(op, fake: FakeU8, bag: dict | None = None) -> tuple[str, str]:
    operator = SimpleNamespace(acc="801", year="2026", code="op001", password="x")
    env = SimpleNamespace(client=fake, operator=operator, year="2026", today="2026-12-24", operator_name="张三", ctx=SimpleNamespace(),
                          bag={"home_currency": "人民币", "tax_rate": "13", **(bag or {})})
    spec = CaseSpec("t", "t", (), (Step("custom"),), True)
    with mock.patch.object(sp, "run_guarded", fake.sql):
        return op(env, spec, spec.steps[0])


def undone_in_reverse(calls: list[str]) -> bool:
    """每个写入动作都撤回了，顺序正好相反。"""
    forward = [name for name in calls if not name.startswith("undo ")]
    return calls[len(forward):] == ["undo " + name for name in reversed(forward)]
