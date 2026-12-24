"""销售报价单写入：新增 → 读取 → 修改 → 审核 → 参照它生成销售订单 → 删除订单 → 弃审 → 删除报价单。

sale-quote-cycle：用 sale_master 的客户、销售类型、部门、业务员和存货新增报价单 2 行（数量 4、4）→ 读取（2 行、单号非空）→
  修改：第 1 行改成 3、删第 2 行、新增 1 行 2 个 → 回读 2 行、数量 3 / 2 → 审核 → 已审核时删除 409、修改 409 →
  参照报价单第 1 行生成销售订单 2 个 → 订单行 iQuoID / cQuoCode 指回报价单行、报价单行累计订货数量 2 →
  超过可订货数量（再要 2 个，只剩 1）409 → 有订单时弃审报价单 409 → 删除订单 → 累计订货数量回到 0 →
  弃审、删除报价单 → 读取 404。
清理按建的倒序（stock_plus._guard）：删订单 → 弃审、删报价单；清理失败记 FAIL。
步骤 kind 为 "custom"，sql_name 是操作名（SALE_QUOTE_OPS）。
"""

from __future__ import annotations

from co.e2e.account_values import tax_rate, taxed
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_quote_cycle_sql import order_link_sql, quote_lines_sql
from co.e2e.casespec.stock_plus import _Fail, _guard, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

KIND = "sale_quote"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_GEN = "/v1/vouchers/generate"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_MEMO = "CO桥回归"
_TAGS = frozenset(("new:" + KIND, "w:" + KIND, "new:sale_order", "w:sale_order", "chain:sale"))


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _refused(run: _Run, route: str, body: dict, status: int, what: str) -> None:
    got, payload = run.send(route, body)
    if got != status:
        raise _Fail(f"{what}应 {status}，实际 {_brief(got, payload)}")


def _lines(run: _Run, quote: int) -> list[list[str]]:
    return [row.split("|") for row in run.cells(quote_lines_sql(str(quote)))]


def _create(run: _Run) -> int:
    parts = (run.env.bag.get("sale_master") or "").split("|")
    if len(parts) != 9 or not all(parts[:5]):
        raise _Fail("sale_master 主数据不完整")
    cus, st, dep, person, inv = (safe_lot(part.strip()) for part in parts[:5])
    head = {"cCusCode": cus, "cSTCode": st, "cDepCode": dep, "cPersonCode": person, "dDate": run.env.today, "cMemo": _MEMO}
    price = float(taxed(run.env.bag, 100))
    line = {"cInvCode": inv, "iQuantity": 4, "iTaxUnitPrice": price, "iTaxRate": tax_rate(run.env.bag)}
    quote = run.made(_CREATE, {"type": KIND, "head": head, "lines": [line, dict(line)]}, "新增销售报价单")
    run.drop(KIND, quote)
    loaded = run.ok(_LOAD, {"type": KIND, "id": quote}, "读取销售报价单")
    if not loaded.get("code") or len(loaded.get("lines") or []) != 2:
        raise _Fail(f"读取的报价单 {quote} 应有单号和 2 行")
    return quote


def _update(run: _Run, quote: int) -> str:
    rows = _lines(run, quote)
    inv = (run.env.bag.get("sale_master") or "").split("|")[4].strip()
    edits = [
        {"op": "update", "line_id": int(rows[0][0]), "iQuantity": 3},
        {"op": "delete", "line_id": int(rows[1][0])},
        {"op": "add", "cInvCode": inv, "iQuantity": 2, "iTaxUnitPrice": float(taxed(run.env.bag, 100)),
         "iTaxRate": tax_rate(run.env.bag)},
    ]
    run.ok(_UPDATE, {"type": KIND, "id": quote, "head": {"cMemo": _MEMO + "改"}, "lines": edits}, "修改销售报价单")
    after = _lines(run, quote)
    if [row[1] for row in after] != ["3.0000", "2.0000"] or after[0][0] != rows[0][0]:
        raise _Fail(f"修改后报价单行应为原第 1 行 3 个、新行 2 个，实际 {after}")
    return after[0][0]


def _order(run: _Run, quote: int, line: str) -> int:
    body = {"type": "sale_order", "id": quote, "source_type": KIND, "lines": [{"source_line_id": int(line), "quantity": 2}]}
    order = run.made(_GEN, body, "参照报价单生成销售订单")
    run.drop("sale_order", order)
    link = run.cell(order_link_sql(str(order), str(quote)))
    if link != line + "|2.0000":
        raise _Fail(f"订单 {order} 应有一行指回报价单行 {line}、数量 2，实际 {link!r}")
    if _lines(run, quote)[0][2] != "2.0000":
        raise _Fail(f"报价单行 {line} 累计订货数量应为 2，实际 {_lines(run, quote)[0][2]}")
    over = dict(body, lines=[{"source_line_id": int(line), "quantity": 2}])
    _refused(run, _GEN, over, 409, "超过可订货数量生单")
    _refused(run, _VERIFY, {"type": KIND, "id": quote, "action": "unverify"}, 409, "有销售订单时弃审报价单")
    return order


def _cycle_body(run: _Run) -> tuple[str, str]:
    quote = _create(run)
    line = _update(run, quote)
    run.ok(_VERIFY, {"type": KIND, "id": quote, "action": "verify"}, "审核销售报价单")
    run.unverify(KIND, quote)
    _refused(run, _DELETE, {"type": KIND, "id": quote}, 409, "已审核时删除报价单")
    _refused(run, _UPDATE, {"type": KIND, "id": quote, "head": {"cMemo": _MEMO}}, 409, "已审核时修改报价单")
    order = _order(run, quote, line)
    run.settle(1)
    if _lines(run, quote)[0][2] != "0.0000":
        raise _Fail(f"删除订单后报价单行 {line} 累计订货数量应回到 0")
    run.settle(2)
    _refused(run, _LOAD, {"type": KIND, "id": quote}, 404, "删除后读取报价单")
    return "PASS", (
        f"报价单 {quote} 新增 2 行 → 改 3、删 1、加 2 → 审核（删除、修改 409）→ 订单 {order} 指回报价单行 {line}、"
        "累计订货 2，超量 409、弃审 409 → 删订单后累计回 0 → 弃审、删除、读取 404"
    )


def sale_quote_cycle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _cycle_body)


SALE_QUOTE_OPS = {"sale_quote_cycle": sale_quote_cycle}


def sale_quote_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_quote_cycle", id_from="none")
    routes = (_CREATE, _LOAD, _UPDATE, _VERIFY, _GEN, _DELETE)
    title = "销售报价单新增、修改、审核，参照它生成销售订单，删除后累计订货数量还原"
    return [CaseSpec("sale-quote-cycle", title, ("sale_master",), (step,), True, tags=_TAGS, routes=routes)]
