"""销售发票行税额拆分修正 voucher_tax_fix（vouchers/tax_fix，受控 SQL，不走单据修改）：按调用方给的无税金额改发票行的
无税金额，税额 = 价税合计 − 无税金额，数量、价税合计、单价不变。混入 U8CoClient（经 u8co_doc_ops）。

lines 1 到 200 行，每行 {id: 发票行 AutoID, imoney: 新无税金额, expect: {imoney: 当前无税金额}}，id 不重复，金额最多两位小数。
发票状态（蓝字、未应收审核、没有应收明细）和取值范围在桥检查。
"""

from __future__ import annotations

from dataclasses import dataclass
from decimal import Decimal
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

TAX_FIX_KINDS = ("sale_invoice",)
TAX_FIX_MAX_LINES = 200
_ID_MAX = 2147483647
AMOUNT_MAX = Decimal("1000000000000")  # 金额绝对值上限（与桥一致）


@dataclass(frozen=True)
class TaxFixLine:
    """一行：发票行主键、新无税金额、当前无税金额（expect）。"""

    id: int
    imoney: int | float | Decimal
    expect: int | float | Decimal


@dataclass(frozen=True)
class TaxFix:
    """修正一张销售发票（call.doc_id）的若干行。"""

    kind: str
    lines: tuple[TaxFixLine, ...]


class U8CoTaxFixMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def voucher_tax_fix(self, call: U8Call, fix: TaxFix, idempotency_key: str | None = None) -> dict[str, Any]:
        if type(call.doc_id) is not int or call.doc_id <= 0:
            raise ValueError("单据 id 必须是正整数")
        if fix.kind not in TAX_FIX_KINDS:
            raise ValueError(f"type 目前只能是 {'、'.join(TAX_FIX_KINDS)}")
        body = _common(call)
        body["type"] = fix.kind
        body["id"] = call.doc_id
        body["lines"] = tax_fix_lines(fix.lines)
        return self.call("/v1/vouchers/tax_fix", with_key(body, idempotency_key))


def tax_fix_lines(lines: object) -> list[dict[str, Any]]:
    """本地校验并转成请求的 lines。"""
    if not isinstance(lines, (list, tuple)) or not 0 < len(lines) <= TAX_FIX_MAX_LINES:
        raise ValueError(f"lines 必须是 1 到 {TAX_FIX_MAX_LINES} 行")
    seen: set[int] = set()
    rows = []
    for index, line in enumerate(lines):
        if not isinstance(line, TaxFixLine):
            raise ValueError(f"lines.{index} 必须是 TaxFixLine")
        if type(line.id) is not int or not 0 < line.id <= _ID_MAX:
            raise ValueError(f"lines.{index}.id 必须是 1 到 {_ID_MAX} 的整数")
        if line.id in seen:
            raise ValueError(f"lines.{index}.id 重复")
        seen.add(line.id)
        imoney = _amount(line.imoney, f"lines.{index}.imoney")
        expect = _amount(line.expect, f"lines.{index}.expect.imoney")
        rows.append({"id": line.id, "imoney": imoney, "expect": {"imoney": expect}})
    return rows


def _amount(value: object, where: str) -> int | float:
    if type(value) is bool or not isinstance(value, (int, float, Decimal)):
        raise ValueError(f"{where} 必须是数")
    number = Decimal(str(value))
    if not number.is_finite():
        raise ValueError(f"{where} 必须是有限数")
    if abs(number) > AMOUNT_MAX or number != number.quantize(Decimal("0.01")):
        raise ValueError(f"{where} 绝对值不超过 1000000000000，最多两位小数")
    return int(number) if number == number.to_integral_value() else float(number)
