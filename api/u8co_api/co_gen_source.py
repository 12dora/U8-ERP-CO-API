"""参照生单的来源类型，以及采购入库、产成品入库生单的专用校验。与桥一致。到货单、采购发票见 co_gen_purchase。"""

from __future__ import annotations

from typing import Literal

from u8co_api.co_models_gen_row import RowValueError, check_at
from u8co_api.co_gen_purchase import PRICE_KEYS
from u8co_api.co_gen_qm import QM_SOURCES
from u8co_api.co_line_cap import VOUCHER_LINES_MAX
from u8co_api.errors import FieldValueError

SourceType = Literal[
    "sale_order",
    "dispatch",
    "purchase_order",
    # 采购订单参照请购单。
    "purchase_requisition",
    "qm_incoming_check",
    # 采购入库参照来料不良品处理单（QM05，处理流程为入库的行）。
    "qm_incoming_reject",
    "purchase_in",
    "production_order",
    "qm_product_check",
    # 产成品入库参照产品不良品处理单（QM06）。
    "qm_product_reject",
    # 采购退货单参照原蓝字到货单。
    "arrival",
    # 检验单参照报检单（QM03 ← QM01，QM04 ← QM02）。
    "qm_incoming_inspect",
    "qm_product_inspect",
    # 红字采购入库参照采购退货单（红字到货单）。
    "purchase_return",
    # 红字销售发票、红字销售出库参照退货单（红字发货单）。
    "sale_return",
    # 调拨单参照调拨申请单。
    "transfer_request",
    # 其他检验单参照其他报检单。
    "qm_other_inspect",
    # 采购结算单参照采购发票（整张发票自动结算）。
    "purchase_invoice",
    # 红字销售发票参照已复核的蓝字销售发票（红冲）。
    "sale_invoice",
    # 退货单参照退货申请单。
    "sale_return_apply",
    # 材料出库单参照领料申请单。
    "material_app",
    # 材料出库单参照限额领料单（一次领料并分单）。
    "limit_issue",
    # 销售订单参照销售报价单。
    "sale_quote",
]
# 目标类型 → 允许的来源类型。第一个是 source_type 省略时的缺省值。
SOURCES = {
    "dispatch": ("sale_order",),
    # 销售出库参照发货单；红字销售出库参照退货单（sale_return，lines 可省）。
    "sale_out": ("dispatch", "sale_return"),
    # 采购订单参照请购单（id 是 PU_AppVouch.ID，co_gen_order）。
    "purchase_order": ("purchase_requisition",),
    "arrival": ("purchase_order",),
    # 红字采购入库参照采购退货单（purchase_return）；蓝字采购入库参照到货单（arrival，lines 可省）。
    # 霰弹豁免：单张生单的可选来源；多来源生单只收实现了多张合并的来源（co_gen_sources），两张表分别开放
    "purchase_in": ("purchase_order", "qm_incoming_check", "qm_incoming_reject", "purchase_return", "arrival"),
    # 红字销售发票参照退货单（sale_return）；红冲蓝字销售发票（sale_invoice）。
    "sale_invoice": ("dispatch", "sale_return", "sale_invoice"),
    # 材料出库另可参照领料申请单、限额领料单（id 是来源单据 ID，source_line_id 是行 AutoID）。
    "material_out": ("production_order", "material_app", "limit_issue"),
    # 产成品入库另可参照生产订单（id 是 MoId，source_line_id 是 MoDId）。
    # 霰弹豁免：单张生单的可选来源；多来源生单只收实现了多张合并的来源（co_gen_sources），两张表分别开放
    "product_in": ("qm_product_check", "qm_product_reject", "production_order"),
    # 采购发票另可直接参照采购订单（没有入库单的行，表头 red=true 为红字）。
    # 霰弹豁免：单张生单的可选来源；多来源生单只收实现了多张合并的来源（co_gen_sources），两张表分别开放
    "purchase_invoice": ("purchase_in", "purchase_order"),
    # 采购退货单参照原蓝字到货单（缺省）或采购订单。
    # 霰弹豁免：单张生单的可选来源；多来源生单只收实现了多张合并的来源（co_gen_sources），两张表分别开放
    "purchase_return": ("arrival", "purchase_order"),
    # 到货拒收单只参照已审核的蓝字到货单（数量为正的拒收数量）。
    "arrival_reject": ("arrival",),
    # 退货单（红字发货单）参照原蓝字发货单；另可参照已审核的退货申请单，或只挂订单行参照销售订单（SO_SOMain.ID）。
    "sale_return": ("dispatch", "sale_return_apply", "sale_order"),
    # 调拨单参照调拨申请单。
    "transfer": ("transfer_request",),
    # 采购结算单参照采购发票（co_gen_pu_settle）。
    "purchase_settle": ("purchase_invoice",),
    # 生产订单参照销售订单（ATO 模型存货，id 是 SO_SOMain.ID）。
    "production_order": ("sale_order",),
    # 领料申请单参照生产订单（id 是 MoId，source_line_id 是子件 AllocateId）。
    "material_app": ("production_order",),
    # 销售订单参照已审核的销售报价单（id 是 SA_QuoMain.ID，lines 可省，co_sale_quote）。
    "sale_order": ("sale_quote",),
}
# 来料报检单参照到货单、产品报检单参照生产订单、检验单参照报检单。
SOURCES.update(QM_SOURCES)
# 出入库单表体的项目：大类和编码须同时填写（成对、存在、未关闭与权限由桥 StockProject 核对）。
STOCK_PROJECT_KEYS = frozenset({"citem_class", "citemcode"})
_QM_LINE = frozenset({"source_line_id", "quantity", "cbatch", "cbmemo", "cposition", "positions", "serials"}) | STOCK_PROJECT_KEYS
# 采购入库参照质量单据：另可带收货时录入的生产、失效日期和保质期（与桥 StockLotDates.ReceivedKey 一致）。
_QM_IN_LINE = _QM_LINE | {"dmadedate", "dvdate", "imassdate", "cmassunit"}
# 采购入库参照到货单：行上再可带 cWhCode（表头没给时各行须一致，与桥 StockGen.OneWarehouse 一致）、单价/税率覆盖。
_ARR_IN_LINE = _QM_IN_LINE | {"cwhcode", "iunitcost"} | PRICE_KEYS
# 采购入库参照的质量单据：来源类型 → （中文名，最多行数）。与桥 StockGen.CheckQm / CheckRej 一致；
# 来料检验单只有合并检验可多行（一个合并来源一行，由桥查库核对）。
QM_IN_LINES = {"qm_incoming_check": ("来料检验单", 20), "qm_incoming_reject": ("来料不良品处理单", VOUCHER_LINES_MAX)}


def source_of(kind: str, source: str | None) -> str:
    allowed = SOURCES[kind]
    if source is None:
        return allowed[0]
    if source not in allowed:
        raise ValueError("source_type 不能是 " + source)
    return source


def _only(row: dict, allowed: frozenset[str]) -> None:
    for key in row:
        if key.lower() not in allowed:
            raise RowValueError(key, "不能设置字段 " + key)


def check_qm_in(head: dict | None, lines: list[dict], source: str = "qm_incoming_check", path: str = "lines") -> None:
    """采购入库参照来料检验单或来料不良品处理单（行数上限见 QM_IN_LINES）：表头要有 cWhCode。

    path 是这张来源的表体在请求里的字段路径。"""
    title, most = QM_IN_LINES[source]
    if not any(key.lower() == "cwhcode" for key in head or {}):
        raise ValueError(f"参照{title}时表头必须有 cWhCode")
    if not 1 <= len(lines) <= most:
        raise FieldValueError(path, f"参照{title}的表体须为 1 到 {most} 行")
    for at, row in enumerate(lines):
        check_at(f"{path}.{at}", lambda one: _only(one, _QM_IN_LINE), row)


def lines_optional(kind: str, source: str) -> bool:
    """不带 lines 时由桥整单生成的组合（这里只管采购入库参照到货单、销售订单参照报价单）。"""
    return (kind, source) in (("purchase_in", "arrival"), ("sale_order", "sale_quote"))


def _wh(row: dict | None) -> str:
    for key, value in (row or {}).items():
        if key.lower() == "cwhcode" and value is not None and type(value) is not bool:
            return str(value).strip().lower()
    return ""


class OneWarehouse:
    """一张采购入库单只有一个仓库：表头 cWhCode 优先，否则取各行的；行上给的必须与之相同（与桥 StockGen.OneWarehouse 一致）。"""

    def __init__(self, head: dict | None) -> None:
        self.code = _wh(head)

    def take(self, row: dict) -> None:
        own = _wh(row)
        if own and self.code and own != self.code:
            raise RowValueError("cwhcode", "一张采购入库单只能有一个仓库")
        self.code = self.code or own

    def require(self) -> None:
        if not self.code:
            raise ValueError("参照到货单时必须指定仓库 cWhCode（表头或表体）")


def check_arrival_in_line(row: dict) -> None:
    _only(row, _ARR_IN_LINE)


def check_arrival_in(head: dict | None, lines: list[dict]) -> None:
    """采购入库参照到货单：lines 可省（整单按剩余）；仓库取表头 cWhCode，表头没给时取各行一致的 cWhCode。"""
    warehouse = OneWarehouse(head)
    for row in lines:
        check_arrival_in_line(row)
        warehouse.take(row)
    warehouse.require()


def check_order_in(head: dict | None, lines: list[dict]) -> None:
    """采购入库参照采购订单、采购退货单：行上给的仓库须与表头相同；表头仓库必填由桥核对。"""
    warehouse = OneWarehouse(head)
    for row in lines:
        warehouse.take(row)
