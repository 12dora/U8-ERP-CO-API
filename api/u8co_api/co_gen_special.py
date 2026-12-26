"""参照生单按（目标, 来源）的专用表头表体校验（co_models_edit.CoGenerateIn 在通用校验之后调用）。从 co_models_edit 移来（文件行数上限）。"""

from __future__ import annotations

from u8co_api.co_gen_limit import check_limit_gen, is_limit_gen
from u8co_api.co_gen_mfg import MFG_KINDS, check_mfg_gen
from u8co_api.co_gen_order import ORDER_KIND, check_order_gen
from u8co_api.co_gen_purchase import check_arrival, check_invoice, check_return
from u8co_api.co_gen_sale_return import check_sale_return
from u8co_api.co_gen_source import (
    QM_IN_LINES,
    check_arrival_in,
    check_order_in,
    check_qm_in,
)
from u8co_api.co_sale_quote import check_quote_gen


def _check_purchase_in(source: str, head: dict | None, lines: list[dict]) -> None:
    if source == "arrival":
        check_arrival_in(head, lines)
    elif source in ("purchase_order", "purchase_return"):
        check_order_in(head, lines)


def _check_mfg(kind: str, source: str, head: dict | None, lines: list[dict]) -> None:
    if is_limit_gen(kind, source):
        check_limit_gen(head, lines)
    else:
        check_mfg_gen(kind, source, head, lines)


def check_special(kind: str, source: str, head: dict | None, lines: list[dict]) -> None:
    if kind == "purchase_invoice":
        check_invoice(source, head, lines)
    if kind == ORDER_KIND:
        check_order_gen(head, lines)
    if kind == "arrival":
        check_arrival(head, lines)
    if kind in ("purchase_return", "arrival_reject"):
        check_return(head, lines)
    if source in QM_IN_LINES:
        check_qm_in(head, lines, source)
    if kind == "purchase_in":
        _check_purchase_in(source, head, lines)
    if source == "sale_quote":
        check_quote_gen(head, lines)  # 销售订单参照报价单（co_sale_quote）
    if kind == "sale_return":
        check_sale_return(head, lines)
    if kind in MFG_KINDS:
        _check_mfg(kind, source, head, lines)
