"""销售发票参照发货单（vouchers/generate，type=sale_invoice）的多来源形状与表体扩展自定义项。

与桥 SaleInvSources、SaleGenInvPlan、SalePinsInv 一致。

- sources：[{id: 发货单 DLID, lines: [...]}, ...]，1 到 200 张、DLID 不重复，各张 lines 合计 1 到 200 行，
  与 id + lines 互斥；单张的 id + lines 是 n = 1 的同一条路径。只给参照发货单（source_type 省略或 dispatch），
  红字发票、红冲不收。
- 同一客户、业务类型、币种、汇率、表头税率，每张都蓝字、非期初、已审核、未关闭，数量不超过各行剩余可开票数量：
  桥查库核对。
- 蓝字发票表体另收表体扩展自定义项 cbdefineN，写进 SaleBillVouchs_extradefine，保存后同一事务回读；
  列须在账套里存在，没有扩展表或该列时 400。表头另收表头扩展自定义项 chdefineN（SaleBillVouch_extradefine），同样处理。
- 蓝字发票表体另收价税合计 isum（原币含税，大于 0、最多 2 位小数）：数量仍是 quantity，
  U8 按价税合计反算单价、金额和税额；保存后回读 iSum 核对。红字发票、红冲不收（不能设置字段）。
"""

from __future__ import annotations

from collections.abc import Callable

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_models import Cell
from u8co_api.co_sale_pins import check_invoice_head_pins, check_invoice_line_pins

_ID_MAX = 2147483647
_MAX_LINES = 200

LINE_PINS_HELP = (
    "销售发票参照发货单（蓝字）的表体另可带表体扩展自定义项 cbdefineN"
    "（SaleBillVouchs_extradefine，列须在账套里存在；保存后回读核对）和价税合计 isum"
    "（原币含税，大于 0、最多 2 位小数；U8 按它反算单价、金额和税额，保存后回读核对）。发票数量仍是 quantity。"
    "表头另可带表头扩展自定义项 chdefineN（SaleBillVouch_extradefine）。"
)
SOURCES_HELP = (
    "销售发票参照多张发货单（只用于 type=sale_invoice、source_type 省略或 dispatch），与 id、lines 互斥。\n\n"
    "- 每项 {id: 发货单 DLID, lines: [...]}，行形状同 lines；1 到 200 张、id 不重复，各张合计 1 到 200 行。\n"
    "- 各张须同一客户、业务类型、币种、汇率、表头税率；表头照第一张抄，响应 source_id 是第一张，另有 source_ids。\n"
    "- 单张的 id + lines 与只有一项的 sources 走同一条路径。\n"
    "- " + LINE_PINS_HELP
)


class CoInvSource(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: int = Field(..., gt=0, le=_ID_MAX, description="来源发货单主键 DLID")
    lines: list[dict[str, Cell]] = Field(
        ..., min_length=1, max_length=_MAX_LINES, description="这张发货单要开票的行，形状同 vouchers/generate 的 lines"
    )


def check_invoice_sources(
    kind: str,
    source: str,
    plain: tuple[int | None, list | None] | tuple[int | None, list | None, dict | None],
    sources: list[CoInvSource],
    row_check: Callable[[dict, set[int]], None],
) -> None:
    """多来源只给参照发货单的销售发票；不与 id、lines 同时给；DLID 不重复；合计行数。plain 第 3 项是表头（可省）。"""
    if kind != "sale_invoice" or source != "dispatch":
        raise ValueError("sources 只用于参照发货单生成销售发票（type=sale_invoice，source_type 省略或 dispatch）")
    if plain[0] is not None or plain[1] is not None:
        raise ValueError("sources 不能与 id、lines 同时给出")
    ids = [one.id for one in sources]
    if len(ids) != len(set(ids)):
        raise ValueError("来源发货单重复")
    if sum(len(one.lines) for one in sources) > _MAX_LINES:
        raise ValueError("各来源合计的明细必须是 1 到 200 行")
    if len(plain) > 2:
        check_invoice_head_pins(plain[2])
    seen: set[int] = set()
    for s_idx, one in enumerate(sources):
        for l_idx, row in enumerate(one.lines):
            row_check(row, seen)
            check_invoice_line_pins(row, f"sources.{s_idx}.lines.{l_idx}")


def check_invoice_lines(
    kind: str, source: str, lines: list[dict[str, Cell]] | None, head: dict | None = None
) -> None:
    """单张形状：表头 chdefineN、表体 cbdefineN 与 isum 只给参照发货单的蓝字发票（红字、红冲不收）。"""
    if kind != "sale_invoice" or source != "dispatch":
        return
    check_invoice_head_pins(head)
    for index, row in enumerate(lines or []):
        check_invoice_line_pins(row, f"lines.{index}")
