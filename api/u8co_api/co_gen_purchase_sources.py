"""采购入库单、到货单参照多张来源单据（vouchers/generate 的 sources）的行与表头校验。与桥 StockGenInReq、PuArr 一致。

每张来源的行形状同单张的 id + lines；供应商、币种、汇率、业务类型是否相同要查库，由桥核对（409 state_mismatch）。
"""

from __future__ import annotations

from collections.abc import Callable
from typing import TYPE_CHECKING

from u8co_api.co_gen_purchase import check_arrival_head, check_arrival_line, check_rows
from u8co_api.co_gen_source import OneWarehouse, check_arrival_in_line, check_qm_in

if TYPE_CHECKING:
    from u8co_api.co_gen_sources import CoGenSource

RowCheck = Callable[[dict, set[int]], None]


def check_arrival_sources(_source: str, head: dict | None, sources: list[CoGenSource], row_check: RowCheck) -> None:
    seen: set[int] = set()
    check_rows(sources, lambda row: row_check(row, seen))
    check_arrival_head(head)
    check_rows(sources, check_arrival_line)


def check_purchase_in_sources(source: str, head: dict | None, sources: list[CoGenSource], row_check: RowCheck) -> None:
    seen: set[int] = set()
    check_rows(sources, lambda row: row_check(row, seen))
    if source == "qm_incoming_check":
        for one in sources:  # 每张检验单 1 行
            check_qm_in(head, one.lines, source)
        return
    warehouse = OneWarehouse(head)  # 仓库在全部来源的行之间也只能有一个
    if source == "arrival":
        check_rows(sources, check_arrival_in_line)
    check_rows(sources, warehouse.take)
    if source == "arrival":
        warehouse.require()
