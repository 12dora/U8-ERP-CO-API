"""蓝字销售发票参照发货单时指定表头汇率 iexchrate（vouchers/generate type=sale_invoice）。

sale-invoice-rate：取账套可用的外币和不管货位的仓库里可用量 >= 4 的可销售简单存货，自建 1 行外币销售订单 2 个
  （含税单价 100、汇率 A = 7.1）并审核 → 参照它生成发货单 2 个并审核，发货单汇率是 A →
  拒绝：汇率 0 → 400，累计开票、指向该行的发票行数不变 →
  不给汇率：发票汇率是 A，本币列 = 原币 × A；删除 →
  预演汇率 B = 7.1357 → 200、dry_run=true，累计开票、发票行数不变 →
  给汇率 B：表头是 B，原币各列与不给汇率时相同，本币单价、无税金额、税额、价税合计 = 原币 × B；删除 →
  给汇率 B 和价税合计 isum：两者都是请求值，本币列 = 原币 × B；删除 →
  累计开票回到原值 → 弃审删除发货单、订单。
每张发票生成后自动复查 vouchers/parity（_Run.send），汇率与发货单不同不算违规。发票不复核。
账套没有可用的外币或挑不到存货记 N/A。第一次失败先看审计「本币核对」。
步骤 kind 为 "custom"，sql_name 是操作名（INVOICE_RATE_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import Decimal
from typing import NamedTuple

from co.e2e.account_values import NO_FOREIGN, fx_currency
from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.invoice_multi_sql import settle_sql
from co.e2e.casespec.invoice_rate_sql import head_sql, lines_sql
from co.e2e.casespec.invoice_sum_sql import line_count_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_blue_red_sql import inv_gone_sql
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dec, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_QTY = 2
_PRICE = 100
RATE_A = Decimal("7.1")
RATE_B = Decimal("7.1357")
_SUM = Decimal("200.6")
_PRICE_TOL = Decimal("0.0051")


class Line(NamedTuple):
    qty: Decimal
    tax_price: Decimal
    price: Decimal
    money: Decimal
    tax: Decimal
    total: Decimal
    nat_price: Decimal
    nat_money: Decimal
    nat_tax: Decimal
    nat_total: Decimal

    def native(self) -> tuple[Decimal, ...]:
        return self[:6]


def _body(dl: int, line: str, rate: object = None, isum: object = None) -> dict:
    row: dict = {"source_line_id": int(line), "quantity": _QTY}
    if isum is not None:
        row["isum"] = isum
    body: dict = {"type": "sale_invoice", "id": dl, "lines": [row]}
    if rate is not None:
        body["head"] = {"iexchrate": rate}
    return body


def _state(run: _Run, line: str) -> tuple[Decimal, str]:
    return _dec(run.cell(settle_sql(line))), run.cell(line_count_sql(line))


def _head(run: _Run, query: str, currency: str, rate: Decimal, what: str) -> None:
    cur, _, got = run.cell(query).partition("|")
    if cur != currency or _dec(got) != rate:
        raise _Fail(f"{what}应为 {currency} 汇率 {rate}，实际 {cur} {got}")


def _check_local(row: Line, rate: Decimal, what: str) -> None:
    tol = Decimal("0.01") + Decimal("0.005") * rate
    pairs = (("无税金额", row.money, row.nat_money), ("税额", row.tax, row.nat_tax), ("价税合计", row.total, row.nat_total))
    for name, native, local in pairs:
        if abs(local - native * rate) > tol:
            raise _Fail(f"{what}：本币{name}应为 {native} × {rate}，实际 {local}")
    if row.nat_money + row.nat_tax != row.nat_total:
        raise _Fail(f"{what}：本币无税金额 {row.nat_money} + 税额 {row.nat_tax} 应等于 {row.nat_total}")
    if min(abs(row.nat_price - row.price * rate), abs(row.nat_price - row.nat_money / row.qty)) > _PRICE_TOL:
        raise _Fail(f"{what}：本币单价应为 {row.price} × {rate}，实际 {row.nat_price}")


def _invoice(run: _Run, body: dict, currency: str, what: str) -> Line:
    """生成一张发票，核对汇率和本币列，删除并确认已删；返回发票行。"""
    rate = Decimal(str(body["head"]["iexchrate"])) if "head" in body else RATE_A
    inv = run.ok(_GEN, body, what).get("id")
    if type(inv) is not int or inv <= 0:
        raise _Fail(what + "：响应没有新发票 id")
    run.drop("sale_invoice", inv)
    _head(run, head_sql("SaleBillVouch", "SBVID", str(inv)), currency, rate, what + "：发票")
    rows = [row.split("|") for row in run.cells(lines_sql(str(inv)))]
    if len(rows) != 1 or len(rows[0]) != len(Line._fields):
        raise _Fail(f"{what}：发票应有 1 行，实际 {rows}")
    row = Line(*(_dec(part) for part in rows[0]))
    _check_local(row, rate, what)
    run.settle(1)
    if run.cell(inv_gone_sql(str(inv))) != "0":
        raise _Fail(f"{what}：删除后发票 {inv} 仍在")
    return row


def _refuse(run: _Run, dl: int, line: str, base: tuple[Decimal, str]) -> None:
    status, payload = run.send(_GEN, _body(dl, line, 0))
    if status != 400:
        raise _Fail(f"汇率 0 应 400，实际 {status} {payload.get('code')} {payload.get('message')}"[:200])
    if _state(run, line) != base:
        raise _Fail(f"被拒后累计开票、发票行数应不变 {base}")


def _dry(run: _Run, body: dict, line: str, base: tuple[Decimal, str]) -> None:
    payload = run.ok(_GEN, {**body, "dry_run": True}, "预演指定汇率开票")
    if payload.get("dry_run") is not True:
        raise _Fail("预演响应应带 dry_run=true")
    if _state(run, line) != base:
        raise _Fail(f"预演后累计开票、发票行数应不变 {base}")


def _run_body(run: _Run) -> tuple[str, str]:
    currency = fx_currency(run.env.bag)
    if not currency:
        return "N/A", NO_FOREIGN
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"
    so = _sale_order(run, parts, _QTY, {"cexch_name": currency, "iExchRate": float(RATE_A)}, _PRICE)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), _QTY, "")
    _head(run, head_sql("DispatchList", "DLID", str(dl)), currency, RATE_A, "发货单")
    base = _state(run, line)
    _refuse(run, dl, line, base)
    plain = _invoice(run, _body(dl, line), currency, "不给汇率开票")
    rated = _body(dl, line, float(RATE_B))
    _dry(run, rated, line, base)
    fresh = _invoice(run, rated, currency, "指定汇率开票")
    if fresh.native() != plain.native():
        raise _Fail(f"改汇率后原币各列应不变 {plain.native()}，实际 {fresh.native()}")
    both = _invoice(run, _body(dl, line, float(RATE_B), float(_SUM)), currency, "指定汇率和价税合计开票")
    if both.qty != _QTY or both.total != _SUM:
        raise _Fail(f"发票行应为 数量 {_QTY}、价税合计 {_SUM}，实际 {both.qty}、{both.total}")
    if _state(run, line) != base:
        raise _Fail(f"删除发票后累计开票、发票行数应回到 {base}")
    return "PASS", (
        f"发货单 {dl} {currency} 汇率 {RATE_A}：不给汇率本币 {plain.nat_total}；汇率 {RATE_B} 本币 {fresh.nat_total}、"
        f"单价 {fresh.nat_price}；另给价税合计 {_SUM} 本币 {both.nat_total}；拒绝 0、预演不变，删除后回退"
    )


def sale_invoice_rate(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _run_body)


INVOICE_RATE_OPS = {"sale_invoice_rate": sale_invoice_rate}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _DELETE)


def invoice_rate_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_invoice_rate", id_from="none")
    title = (
        "蓝字销售发票参照外币发货单指定汇率 iexchrate（单独给、与价税合计 isum 同时给）：表头与各行本币列按新汇率，原币不变，"
        "不给时照发货单，拒绝汇率 0，预演不改累计开票，删除后回退；自建订单、发货单并清理"
    )
    return [CaseSpec("sale-invoice-rate", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
