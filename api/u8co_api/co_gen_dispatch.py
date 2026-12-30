"""发货单参照多张销售订单（vouchers/generate 的 sources）的行与表头校验。与桥 SaleGen.PlanOrders 一致。

每张来源的行形状同单张的 id + lines；客户、币种、税率、部门、现款结算标志、收货地址等是否与第一张相同要查库，由桥核对（409 state_mismatch）。
"""

from __future__ import annotations

from collections.abc import Callable
from typing import TYPE_CHECKING

from u8co_api.co_gen_purchase import check_rows
from u8co_api.co_sale_pins import check_dispatch_gen_pins, check_dispatch_line_pins

if TYPE_CHECKING:
    from u8co_api.co_gen_sources import CoGenSource


def check_dispatch_sources(
    _source: str, head: dict | None, sources: list[CoGenSource], row_check: Callable[[dict, set[int]], None]
) -> None:
    seen: set[int] = set()
    check_rows(sources, lambda row: row_check(row, seen))
    check_dispatch_gen_pins(head)
    for at, one in enumerate(sources):
        for line, row in enumerate(one.lines):
            check_dispatch_line_pins(row, f"sources.{at}.lines.{line}")
