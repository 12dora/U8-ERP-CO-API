"""采购入库单、到货单、采购退货单、到货拒收单参照多张来源单据（vouchers/generate 的 sources）的行与表头校验。与桥 StockGenInReq、PuArr 一致。

每张来源的行形状同单张的 id + lines；供应商、币种、汇率、业务类型是否相同要查库，由桥核对（409 state_mismatch）。
"""

from __future__ import annotations

from collections.abc import Callable
from typing import TYPE_CHECKING

from u8co_api.co_gen_purchase import check_arrival_head, check_arrival_line, check_return_head, check_return_line, check_rows
from u8co_api.co_gen_source import QM_IN_LINES, OneWarehouse, check_arrival_in_line, check_qm_in
from u8co_api.co_models_gen_row import check_at

if TYPE_CHECKING:
    from u8co_api.co_gen_sources import CoGenSource

RowCheck = Callable[[dict, set[int]], None]


def check_arrival_sources(_source: str, head: dict | None, sources: list[CoGenSource], row_check: RowCheck) -> None:
    seen: set[int] = set()
    check_rows(sources, lambda row: row_check(row, seen))
    check_arrival_head(head)
    check_rows(sources, check_arrival_line)


def check_return_sources(_source: str, head: dict | None, sources: list[CoGenSource], row_check: RowCheck) -> None:
    """采购退货单、到货拒收单：来源行在整张单里不重复。"""
    seen: set[int] = set()
    check_rows(sources, lambda row: row_check(row, seen))
    check_return_head(head)
    check_rows(sources, check_return_line)


def _check_qm_sources(source: str, head: dict | None, sources: list[CoGenSource], row_check: RowCheck) -> None:
    # 合并检验的 source_line_id 是各检验单的合并明细主键，与别的检验单 ID 可以同号，只要求一张来源里不重复（与桥一致）。
    for at, one in enumerate(sources):
        seen: set[int] = set()
        for line, row in enumerate(one.lines):
            check_at(f"sources.{at}.lines.{line}", lambda item, used=seen: row_check(item, used), row)
        check_qm_in(head, one.lines, source, f"sources.{at}.lines")


def check_purchase_in_sources(source: str, head: dict | None, sources: list[CoGenSource], row_check: RowCheck) -> None:
    if source in QM_IN_LINES:
        _check_qm_sources(source, head, sources, row_check)
        return
    seen: set[int] = set()
    check_rows(sources, lambda row: row_check(row, seen))
    warehouse = OneWarehouse(head)  # 仓库在全部来源的行之间也只能有一个
    if source == "arrival":
        check_rows(sources, check_arrival_in_line)
    check_rows(sources, warehouse.take)
    if source == "arrival":
        warehouse.require()
