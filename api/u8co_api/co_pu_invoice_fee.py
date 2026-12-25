"""运费发票（vouchers/create，type=purchase_invoice，cPBVBillType=03）与专用、普通发票不同的请求规则，与桥 PuInv.CheckTaxKind / CheckFeeHeadRate / CheckFeeLine 一致。

扣税类别 idiscounttaxtype：1 应税内含（缺省），0 应税外加；行上给单价，或只给价税合计 iorisum（此时数量可以不填）。
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal

from u8co_api.co_gen_defines import number

FREIGHT = "03"
TAX_KIND_KEY = "idiscounttaxtype"
_RATE_KEY = "ipbvtaxrate"
SUM_KEY = "iorisum"
_PRICES = ("ioricost", "ioritaxcost")
_CENT = Decimal("0.01")
_RATE_STEP = Decimal("0.0001")


def _text(row: dict, name: str) -> str:
    raw = next((value for key, value in row.items() if key.lower() == name), None)
    return "" if raw is None else str(raw).strip()


def is_freight(head: dict) -> bool:
    return _text(head, "cpbvbilltype") == FREIGHT


def check_tax_kind(head: dict) -> None:
    kind = _text(head, TAX_KIND_KEY)
    if kind and not is_freight(head):
        raise ValueError("只有运费发票可以指定扣税类别 " + TAX_KIND_KEY)
    if kind not in ("", "0", "1"):
        raise ValueError("扣税类别 idiscounttaxtype 只能是 0（应税外加）或 1（应税内含）")


def _check_rate(row: dict, name: str) -> None:
    """内含税额 = 价税合计 × 税率，税率到 100 时无税金额为 0 或为负。按写入的 4 位小数判断（桥 StockUnits.TaxRate）。"""
    rate = number(_text(row, name) or "0")
    if rate is not None and not (0 <= rate < 100 and rate.quantize(_RATE_STEP, ROUND_HALF_UP) < 100):
        raise ValueError(f"运费发票的税率 {name} 必须不小于 0 且小于 100")


def check_fee_head_rate(head: dict) -> None:
    if is_freight(head):
        _check_rate(head, _RATE_KEY)


def quantity_optional(head: dict, row: dict) -> bool:
    """运费发票的行只给价税合计时可以不填数量。"""
    return is_freight(head) and bool(_text(row, SUM_KEY)) and not _text(row, "ipbvquantity")


def _check_sum(row: dict) -> None:
    value = number(_text(row, SUM_KEY))
    if value is None or value <= 0 or value % _CENT != 0:
        raise ValueError("价税合计 iorisum 必须大于 0 且最多 2 位小数")
    if any(_text(row, name) for name in _PRICES):
        raise ValueError("价税合计 iorisum 不能和单价同时填写")


def check_fee_line(head: dict, row: dict) -> None:
    """iorisum 写了键就按给了算，空值同样拒绝。"""
    has_sum = any(key.lower() == SUM_KEY for key in row)
    if not is_freight(head):
        if has_sum:
            raise ValueError("只有运费发票可以按价税合计 iorisum 录入")
        return
    _check_rate(row, "itaxrate")
    if has_sum:
        _check_sum(row)
