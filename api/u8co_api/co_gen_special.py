"""参照生单按（目标, 来源）的专用表头表体校验（co_models_edit.CoGenerateIn 在通用校验之后调用）。从 co_models_edit 移来（文件行数上限）。"""

from __future__ import annotations

from u8co_api.co_gen_sale_return import check_sale_return
from u8co_api.co_gen_source import (
    QM_IN_LINES,
    check_arrival,
    check_arrival_in,
    check_invoice,
    check_product_in,
    check_qm_in,
)
from u8co_api.co_sale_quote import check_quote_gen


def check_special(kind: str, source: str, head: dict | None, lines: list[dict]) -> None:
    if kind == "purchase_invoice":
        check_invoice(head, lines)
    if kind == "arrival":
        check_arrival(head, lines, allow_price=True)
    if kind in ("purchase_return", "arrival_reject"):
        check_arrival(head, lines, allow_price=False)
    if source in QM_IN_LINES:
        check_qm_in(head, lines, source)
    if kind == "purchase_in" and source == "arrival":
        check_arrival_in(head, lines)
    if source == "sale_quote":
        check_quote_gen(head, lines)  # 销售订单参照报价单（co_sale_quote）
    if kind == "sale_return":
        check_sale_return(head, lines)
    if kind == "product_in":
        check_product_in(source, lines)
