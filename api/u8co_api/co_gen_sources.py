"""多来源生单（vouchers/generate 的 sources）：来源模型与各目标类型的声明。

与桥 GenSources、GenSourceTargets 一致，两边的声明表由夹具 co/client/tests/fixtures/gen_sources.json 对齐。
sources = [{id, lines: [...]}, ...]，与 id + lines 互斥；1 到 SOURCES_MAX 张、id 不重复，各张 lines 合计 1 到
VOUCHER_LINES_MAX 行。各目标另外的行与表头校验在声明的 check 里。
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_gen_dispatch import check_dispatch_sources
from u8co_api.co_gen_mfg import mfg_sources
from u8co_api.co_gen_order import check_order_sources
from u8co_api.co_gen_purchase import check_invoice_sources
from u8co_api.co_gen_purchase_sources import check_arrival_sources, check_purchase_in_sources, check_return_sources
from u8co_api.co_gen_sale_invoice import check_sale_sources
from u8co_api.co_line_cap import VOUCHER_LINES_MAX
from u8co_api.co_models_nested import LineCell, nested_lines
from u8co_api.co_models_positions import without_positions
from u8co_api.co_models_serials import check_gen_serials
from u8co_api.config import allow_mixed_return_invoices
from u8co_api.errors import FieldValueError

_ID_MAX = 2147483647

RowCheck = Callable[[dict, set[int]], None]


class CoGenSource(BaseModel):
    model_config = ConfigDict(extra="forbid")
    id: int = Field(..., strict=True, gt=0, le=_ID_MAX, description="来源单据主键（同单张生单的 id）")
    lines: list[dict[str, LineCell]] = Field(
        ..., min_length=1, max_length=VOUCHER_LINES_MAX, description="这张来源单要参照的行，形状同 vouchers/generate 的 lines"
    )


@dataclass(frozen=True)
class GenTarget:
    """一个目标类型的多来源声明：gate 打开时另可用 gated 里的来源，signed 里的来源行数量可为负。"""

    title: str
    sources: tuple[str, ...]  # 总是可用的来源类型，第一个是缺省
    check: Callable[[str, dict | None, list[CoGenSource], RowCheck], None]
    gated: tuple[str, ...] = ()
    signed: tuple[str, ...] = ()
    signed_single: bool = True  # False：负数只用于 sources，单张的 id + lines 不收
    gate: Callable[[], bool] | None = None  # None 视为打开

    def is_open(self) -> bool:
        return self.gate is None or self.gate()

    def allowed(self) -> tuple[str, ...]:
        return self.sources + self.gated if self.is_open() else self.sources


SOURCE_TITLES = {
    "sale_order": "销售订单",
    "dispatch": "发货单",
    "sale_return": "退货单",
    "purchase_in": "采购入库单",
    "purchase_order": "采购订单",
    "arrival": "到货单",
    "purchase_requisition": "请购单",
    "qm_incoming_check": "来料检验单",
    "purchase_return": "采购退货单",
    "qm_incoming_reject": "来料不良品处理单",
    "production_order": "生产订单",
    "qm_product_check": "产品检验单",
    "qm_product_reject": "产品不良品处理单",
}

GEN_SOURCE_TARGETS: dict[str, GenTarget] = {
    "sale_invoice": GenTarget(
        title="销售发票",
        sources=("dispatch",),
        check=check_sale_sources,
        gated=("sale_return",),
        signed=("dispatch",),
        gate=allow_mixed_return_invoices,
    ),
    "dispatch": GenTarget(title="发货单", sources=("sale_order",), check=check_dispatch_sources),
    # 红字入库单以负数量并入蓝字发票；全部是红字入库单、数量为正时生成红字发票。
    "purchase_invoice": GenTarget(
        title="采购发票",
        sources=("purchase_in", "purchase_order"),
        check=check_invoice_sources,
        signed=("purchase_in",),
        signed_single=False,
    ),
    "purchase_in": GenTarget(
        title="采购入库单",
        sources=("purchase_order", "arrival", "qm_incoming_check", "purchase_return", "qm_incoming_reject"),
        check=check_purchase_in_sources,
    ),
    "arrival": GenTarget(title="到货单", sources=("purchase_order",), check=check_arrival_sources),
    # 采购退货单参照多张蓝字到货单或多张采购订单；到货拒收单只参照蓝字到货单。数量都是正数。
    # 霰弹豁免：单张生单的可选来源；多来源生单只收实现了多张合并的来源（co_gen_source），两张表分别开放
    "purchase_return": GenTarget(title="采购退货单", sources=("arrival", "purchase_order"), check=check_return_sources),
    "arrival_reject": GenTarget(title="到货拒收单", sources=("arrival",), check=check_return_sources),
    "purchase_order": GenTarget(title="采购订单", sources=("purchase_requisition",), check=check_order_sources),
    "material_out": GenTarget(
        title="材料出库单",
        sources=("production_order",),
        check=mfg_sources("material_out"),
        signed=("limit_issue",),  # 参照限额领料单只有单张，负数是退料（co_gen_limit）
    ),
    "product_in": GenTarget(
        title="产成品入库单",
        sources=("qm_product_check", "qm_product_reject", "production_order"),
        check=mfg_sources("product_in"),
    ),
}


def allows_negative(kind: str, source: str, multi: bool = False) -> bool:
    """这个目标参照这类来源时行数量能否为负；multi 是 sources 形状。"""
    target = GEN_SOURCE_TARGETS.get(kind)
    return target is not None and source in target.signed and (multi or target.signed_single) and target.is_open()


def _usage(kind: str, target: GenTarget) -> str:
    allowed = target.allowed()
    names = "或".join(SOURCE_TITLES[one] for one in allowed)
    options = ["省略", *allowed]
    last = options.pop()
    gap = " " if options[-1].isascii() else ""
    choices = "、".join(options) + gap + "或 " + last
    return f"sources 只用于参照{names}生成{target.title}（type={kind}，source_type {choices}）"


def check_gen_sources(
    kind: str,
    source: str,
    plain: tuple[int | None, list | None] | tuple[int | None, list | None, dict | None],
    sources: list[CoGenSource],
    row_check: RowCheck,
) -> None:
    """目标类型须声明过、来源类型可用；不与 id、lines 同时给；id 不重复；合计行数；再走目标自己的校验。"""
    target = GEN_SOURCE_TARGETS.get(kind)
    if target is None:
        raise ValueError(f"type={kind} 不支持多来源生单")
    if source not in target.allowed():
        raise ValueError(_usage(kind, target))
    if plain[0] is not None or plain[1] is not None:
        raise ValueError("sources 不能与 id、lines 同时给出")
    seen: set[int] = set()
    for at, one in enumerate(sources):
        if one.id in seen:
            raise FieldValueError(f"sources.{at}.id", "来源单据重复")
        seen.add(one.id)
        nested_lines(kind, one.lines)
        without_positions(kind, one.lines, f"sources.{at}.lines")
        check_gen_serials(kind, one.lines, f"sources.{at}.lines")
    if sum(len(one.lines) for one in sources) > VOUCHER_LINES_MAX:
        raise ValueError(f"各来源合计的明细必须是 1 到 {VOUCHER_LINES_MAX} 行")
    target.check(source, plain[2] if len(plain) > 2 else None, sources, row_check)
