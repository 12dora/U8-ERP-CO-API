"""蓝字销售发票参照发货单时指定价税合计 isum，并写表体 cbdefine1–3、表头 chdefine1（vouchers/generate type=sale_invoice）。

sale-invoice-sum：挑一个不管货位的仓库里可用量 >= 4 的可销售简单存货，自建 1 行销售订单 2 个（含税单价 1）并审核 →
  参照它生成发货单 2 个并审核 → 读发货行含税单价 p，isum = round(2 × p × 1.003, 2)（与发货金额不同）→
  拒绝：isum 3 位小数 400，累计开票、指向该行的发票行数不变 →
  预演：同一正文 dry_run → 200、dry_run=true，累计开票、发票行数不变 →
  正式：一行 2 个、isum，账套有的列另带表体 cbdefine1 1.5、cbdefine2 2、cbdefine3 3（数值或文本列，整数列只带整数），表头 chdefine1 文本
  （列目录里没有或不合用的不带，说明里注明）→ 发票一行：iQuantity = 2、iSum = isum、iTaxUnitPrice = isum / 2
  （按 6 位或 U8 单价位数，容差 0.000001）、iMoney + iTax = iSum，带了的扩展自定义项库里读回同值 →
  累计开票 +2 → 删除发票、回读已删 → 累计开票回到原值 → 弃审删除发货单、订单。
发票不复核（同 sale-invoice-multi-dispatch）。挑不到数据记 N/A。
步骤 kind 为 "custom"，sql_name 是操作名（INVOICE_SUM_OPS 并入 ops_run）。
按 isum 调 BodyCheck 的 U8 行为第一次跑时以审计里的「价税合计」记录为准。
"""

from __future__ import annotations

import os
from decimal import ROUND_HALF_UP, Decimal

from co.e2e.casespec.dispatch_add_sql import pick_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.invoice_multi_sql import settle_sql
from co.e2e.casespec.invoice_sum_sql import BODY_COLS, HEAD_COL, cols_sql, defines_sql, line_count_sql, money_sql, price_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_blue_red_sql import inv_gone_sql
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dec, _dispatch, _Fail, _guard, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_QTY = 2
_BUMP = Decimal("1.003")
_CENT = Decimal("0.01")
_EPS = Decimal("0.000001")
_BODY_VALUES = (Decimal("1.5"), Decimal("2"), Decimal("3"))
# 带上的扩展自定义项：[(列名, 值)]，表头 chdefine1 在最后一项（列名以 chdefine 开头）。
Defines = list[tuple[str, str]]


def _brief(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:200]


def _defines(run: _Run) -> Defines:
    """列目录里合用的列和要写的值：表体数值或文本列写数（整数列只写整数），表头只写文本列。"""
    kinds = (run.cell(cols_sql()).split("|") + ["", "", "", ""])[:4]
    picked: Defines = [
        (col, str(val))
        for col, val, kind in zip(BODY_COLS, _BODY_VALUES, kinds[:3], strict=True)
        if kind in ("n", "t") or (kind == "i" and val == val.to_integral_value())
    ]
    if kinds[3] == "t":
        picked.append((HEAD_COL, "E2ES" + os.urandom(2).hex().upper()))
    return picked


def _body(dl: int, line: str, isum: object, defines: Defines) -> dict:
    row: dict = {"source_line_id": int(line), "quantity": _QTY, "isum": isum}
    head: dict = {}
    for col, val in defines:
        if col == HEAD_COL:
            head[col] = val
        else:
            row[col] = float(val) if "." in val else int(val)
    body: dict = {"type": "sale_invoice", "id": dl, "lines": [row]}
    if head:
        body["head"] = head
    return body


def _state(run: _Run, line: str) -> tuple[Decimal, str]:
    return _dec(run.cell(settle_sql(line))), run.cell(line_count_sql(line))


def _refuse_and_dry(run: _Run, dl: int, line: str, body: dict) -> None:
    base = _state(run, line)
    status, payload = run.send(_GEN, _body(dl, line, 1.005, []))
    if status != 400:
        raise _Fail(f"isum 3 位小数应 400，实际 {_brief(status, payload)}")
    if _state(run, line) != base:
        raise _Fail(f"被拒后累计开票、发票行数应不变 {base}")
    payload = run.ok(_GEN, {**body, "dry_run": True}, "预演指定价税合计开票")
    if payload.get("dry_run") is not True:
        raise _Fail("预演响应应带 dry_run=true")
    if _state(run, line) != base:
        raise _Fail(f"预演后累计开票、发票行数应不变 {base}")


def _price_ok(price: Decimal, isum: Decimal) -> bool:
    exact = isum / Decimal(_QTY)
    return any(abs(price - exact.quantize(Decimal(1).scaleb(-dp), rounding=ROUND_HALF_UP)) <= _EPS for dp in range(6, 1, -1))


def _money(run: _Run, inv: int, isum: Decimal) -> None:
    rows = [row.split("|") for row in run.cells(money_sql(str(inv)))]
    if len(rows) != 1 or len(rows[0]) != 5:
        raise _Fail(f"发票应有 1 行，实际 {rows}")
    qty, got, price, money, tax = (_dec(part) for part in rows[0])
    if qty != Decimal(_QTY) or got != isum:
        raise _Fail(f"发票行应为 数量 {_QTY}、价税合计 {isum}，实际 {qty}、{got}")
    if not _price_ok(price, isum):
        raise _Fail(f"含税单价应为 {isum} / {_QTY}，实际 {price}")
    if money + tax != got:
        raise _Fail(f"无税金额 {money} + 税额 {tax} 应等于价税合计 {got}")


def _readback(run: _Run, inv: int, defines: Defines) -> None:
    body = tuple(col for col, _val in defines if col != HEAD_COL)
    head = any(col == HEAD_COL for col, _val in defines)
    parts = run.cell(defines_sql(str(inv), body, head)).split("|")
    if len(parts) != len(defines):
        raise _Fail(f"扩展自定义项回读应有 {len(defines)} 项，实际 {parts}")
    for (col, want), got in zip(defines, parts, strict=True):
        same = got.strip() == want if col == HEAD_COL else got.strip() != "" and _dec(got.strip()) == Decimal(want)
        if not same:
            raise _Fail(f"{col} 应为 {want}，实际 {got or '空'}")


def _real(run: _Run, body: dict, isum: Decimal, defines: Defines) -> int:
    payload = run.ok(_GEN, body, "指定价税合计开票")
    inv = payload.get("id")
    if type(inv) is not int or inv <= 0:
        raise _Fail("响应没有新发票 id")
    run.drop("sale_invoice", inv)
    _money(run, inv, isum)
    if defines:
        _readback(run, inv, defines)
    return inv


def _run_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位的仓库里可用量 >= 4 的可销售简单存货"
    so = _sale_order(run, parts, _QTY)
    dl, line = _dispatch(run, so, safe_lot(parts[5]), _QTY, "")
    price = _dec(run.cell(price_sql(line)))
    isum = (Decimal(_QTY) * price * _BUMP).quantize(_CENT, rounding=ROUND_HALF_UP)
    if isum == (Decimal(_QTY) * price).quantize(_CENT, rounding=ROUND_HALF_UP):
        return "N/A", f"发货行含税单价 {price} 太小，改写后的价税合计与原值相同"
    defines = _defines(run)
    body = _body(dl, line, float(isum), defines)
    base = _dec(run.cell(settle_sql(line)))
    _refuse_and_dry(run, dl, line, body)
    inv = _real(run, body, isum, defines)
    if _dec(run.cell(settle_sql(line))) != base + _QTY:
        raise _Fail(f"开票后累计开票应为 {base + _QTY}")
    run.settle(1)
    if run.cell(inv_gone_sql(str(inv))) != "0":
        raise _Fail(f"删除后发票 {inv} 仍在")
    if _dec(run.cell(settle_sql(line))) != base:
        raise _Fail(f"删除发票后累计开票应回到 {base}")
    note = "、".join(col for col, _val in defines) + " 写入并读回" if defines else "账套没有合用的扩展自定义项列，未带"
    return "PASS", (
        f"发货单 {dl} 开发票 {inv}：数量 {_QTY}、价税合计 {isum}（发货单价 {price}），单价、金额、税额由 U8 反算；"
        f"拒绝 3 位小数、预演不变，{note}；累计开票 +{_QTY}，删除后回到 {base}"
    )


def sale_invoice_sum(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _run_body)


INVOICE_SUM_OPS = {"sale_invoice_sum": sale_invoice_sum}
_TAGS = _SALE_TAGS | frozenset(("new:sale_invoice", "w:sale_invoice"))
_ROUTES = (_CREATE, _VERIFY, _GEN, _DELETE)


def invoice_sum_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_invoice_sum", id_from="none")
    title = (
        "蓝字销售发票参照发货单指定价税合计 isum：U8 反算单价、金额、税额，表体 cbdefine1–3、表头 chdefine1 读回，"
        "拒绝 3 位小数，预演不改累计开票，删除后回退；自建订单、发货单并清理"
    )
    return [CaseSpec("sale-invoice-sum", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
