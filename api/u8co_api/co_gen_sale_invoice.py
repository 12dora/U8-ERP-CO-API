"""销售发票参照发货单或退货单（vouchers/generate，type=sale_invoice）的多来源形状、混开净额校验与扩展自定义项。

与桥 SaleInvSources、SaleGenInvPlan、SaleGenInvRed、SaleGenRed、SalePinsInv 一致。

- sources：[{id: 发货单 / 退货单 DLID, lines: [...]}, ...]，1 到 200 张、DLID 不重复，各张 lines 合计 1 到 VOUCHER_LINES_MAX 行，
  与 id + lines 互斥；单张的 id + lines 是 n = 1 的同一条路径。用于参照发货单（source_type 省略或 dispatch，
  可并入已开票退货单 bReturnFlag=1 且 bneedbill=1）或参照多张退货单单独开红票（source_type=sale_return）；红冲不收。
- 蓝字发票（source_type 省略或 dispatch）：同一客户、业务类型、币种、汇率、表头税率，每张非期初、已审核、未关闭；
  蓝字行 quantity 为正、红字退货行 quantity 为负（未开票退货 bneedbill=0 返回 400 return_not_billable），
  绝对值不超过各行带符号可开票余量；并入退货行时须开启桥的 allowMixedReturnInvoices 开关（缺省关闭），
  表头与立账只取蓝字来源（与 sources 顺序无关），整张发票至少一行蓝字行且净数量 > 0、净价税合计 > 0，表头仍为蓝字（bReturnFlag=0）。
- 红字发票（source_type=sale_return）：每张须为已审核、已开票退货（bneedbill=1；bneedbill=0 返回 400 return_not_billable）的退货单，
  quantity 传正数由桥取负；多来源 sources 同样受 allowMixedReturnInvoices 控制。
- 蓝字发票与参照退货单红字发票的表头另收扩展自定义项 chdefineN（SaleBillVouch_extradefine），表体另收
  cbdefineN（SaleBillVouchs_extradefine），保存后同一事务回读；列须在账套里存在，没有扩展表或该列时 400。
- 蓝字发票表头另收汇率 iexchrate：不给时照来源发货单，给了时 U8 按它算各行本币列，保存后回读核对；本位币只能是 1（桥判断）。
- 蓝字发票表体另收价税合计 isum（原币含税，最多 2 位小数，蓝字行为正、红字退货行为负）：数量仍是 quantity，
  U8 按价税合计反算单价、金额和税额；保存后回读 iSum 核对。红字发票（sale_return）、红冲（sale_invoice）不收 isum、iexchrate。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_gen_red_sale import check_red_sale_sources
from u8co_api.co_line_cap import SOURCES_MAX, VOUCHER_LINES_MAX
from u8co_api.co_models import Cell
from u8co_api.co_sale_pins import check_invoice_head_pins, check_invoice_line_pins, check_invoice_rate
from u8co_api.config import allow_mixed_return_invoices
from u8co_api.errors import ApiError

_ID_MAX = 2147483647
_MAX_LINES = VOUCHER_LINES_MAX

LINE_PINS_HELP = (
    "销售发票参照发货单（蓝字，可并入已开票退货行）的表体另可带表体扩展自定义项 cbdefineN"
    "（SaleBillVouchs_extradefine，列须在账套里存在；保存后回读核对）和价税合计 isum"
    "（原币含税，蓝字为正、红字退货行为负、最多 2 位小数；U8 按它反算单价、金额和税额，保存后回读核对）。发票数量仍是 quantity。"
    "表头另可带表头扩展自定义项 chdefineN（SaleBillVouch_extradefine）和汇率 iexchrate（外币，缺省照来源发货单；U8 按它算本币金额，保存后回读核对）。"
    "参照退货单（source_type=sale_return）同样收 chdefineN / cbdefineN，不收 isum、iexchrate。"
)
SOURCES_HELP = (
    "销售发票参照多张发货单或退货单（用于 type=sale_invoice，source_type 省略、dispatch 或 sale_return），与 id、lines 互斥。\n\n"
    f"- 每项 {{id: 发货单 / 退货单 DLID, lines: [...]}}，行形状同 lines；1 到 {SOURCES_MAX} 张、id 不重复，各张合计 1 到 {_MAX_LINES} 行。\n"
    "- 各张须同一客户、业务类型、币种、汇率、表头税率；表头与立账取蓝字来源（纯红字取第一张），响应 source_id 是第一张，另有 source_ids。\n"
    "- source_type 省略或 dispatch 时可并入已开票退货单（bReturnFlag=1 且 bneedbill=1，行 quantity 为负，须开启桥 allowMixedReturnInvoices），须至少一行蓝字且净数量 > 0、净价税合计 > 0。\n"
    "- source_type=sale_return 时全部来源须为已开票退货单（须开启桥 allowMixedReturnInvoices），行 quantity 传正数由桥取负。\n"
    "- " + LINE_PINS_HELP
)


class CoInvSource(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: int = Field(..., gt=0, le=_ID_MAX, description="来源发货单或退货单主键 DLID")
    lines: list[dict[str, Cell]] = Field(
        ..., min_length=1, max_length=_MAX_LINES, description="这张来源单要开票的行，形状同 vouchers/generate 的 lines"
    )


def _row_isum(row: dict) -> Decimal | None:
    for key, value in row.items():
        if key.lower() == "isum" and value is not None:
            return Decimal(str(value))
    return None


def _check_net_isum(rows: list[dict]) -> None:
    total = Decimal(0)
    for row in rows:
        val = _row_isum(row)
        if val is None:
            return
        total += val
    if total <= 0:
        raise ApiError(400, "net_not_positive", "销售发票净价税合计必须大于 0")


def check_invoice_net(rows: list[dict]) -> None:
    """蓝字发票混入红字退货行时的整单检查（仅当存在负数量行时运行，纯蓝字含零金额行行为不变）：
    至少一行正数蓝字行、净数量 > 0；全部行给了 isum 时净价税合计须 > 0。"""
    if not rows:
        return
    has_blue = False
    has_red = False
    net_qty = Decimal(0)
    for row in rows:
        raw = row.get("quantity")
        if type(raw) not in (int, float):
            return
        qty = Decimal(str(raw))
        if qty > 0:
            has_blue = True
        elif qty < 0:
            has_red = True
        net_qty += qty
    if not has_red:
        return
    if not has_blue:
        raise ApiError(400, "red_only_not_allowed", "蓝字销售发票至少须包含一行正数（蓝字）明细；纯红字请改用 source_type=sale_return")
    if net_qty <= 0:
        raise ApiError(400, "net_not_positive", "销售发票净数量必须大于 0")
    _check_net_isum(rows)


def _check_dispatch_sources(
    head: dict | None,
    sources: list[CoInvSource],
    row_check: Callable[[dict, set[int]], None],
) -> None:
    check_invoice_head_pins(head)
    check_invoice_rate(head)
    seen: set[int] = set()
    all_rows: list[dict] = []
    for s_idx, one in enumerate(sources):
        for l_idx, row in enumerate(one.lines):
            row_check(row, seen)
            check_invoice_line_pins(row, f"sources.{s_idx}.lines.{l_idx}")
            all_rows.append(row)
    check_invoice_net(all_rows)


def check_invoice_sources(
    kind: str,
    source: str,
    plain: tuple[int | None, list | None] | tuple[int | None, list | None, dict | None],
    sources: list[CoInvSource],
    row_check: Callable[[dict, set[int]], None],
) -> None:
    """多来源给参照发货单（开关开启后可混入已开票退货单，或参照多张退货单）的销售发票；不与 id、lines 同时给；DLID 不重复；合计行数。"""
    allow_mixed = allow_mixed_return_invoices()
    if kind != "sale_invoice" or (source != "dispatch" and not (allow_mixed and source == "sale_return")):
        msg = (
            "sources 只用于参照发货单或退货单生成销售发票（type=sale_invoice，source_type 省略、dispatch 或 sale_return）"
            if allow_mixed
            else "sources 只用于参照发货单生成销售发票（type=sale_invoice，source_type 省略或 dispatch）"
        )
        raise ValueError(msg)
    if plain[0] is not None or plain[1] is not None:
        raise ValueError("sources 不能与 id、lines 同时给出")
    ids = {one.id for one in sources}
    if len(ids) != len(sources):
        raise ValueError("来源发货单重复")
    if sum(len(one.lines) for one in sources) > _MAX_LINES:
        raise ValueError(f"各来源合计的明细必须是 1 到 {_MAX_LINES} 行")
    head = plain[2] if len(plain) > 2 else None
    if source == "sale_return":
        check_red_sale_sources(head, sources)
        return
    _check_dispatch_sources(head, sources, row_check)


def check_invoice_lines(
    kind: str, source: str, lines: list[dict[str, Cell]] | None, head: dict | None = None
) -> None:
    """单张形状：表头 chdefineN、iexchrate，表体 cbdefineN 与 isum，以及混开整单净额检查（红字、红冲由 co_gen_red_sale 校验）。"""
    if kind != "sale_invoice" or source != "dispatch":
        return
    check_invoice_head_pins(head)
    check_invoice_rate(head)
    for index, row in enumerate(lines or []):
        check_invoice_line_pins(row, f"lines.{index}")
    if lines:
        check_invoice_net(lines)
