"""/v1/co 单据类型的枚举与说明（读取、审核、新增、删除各一套）。co_models 原样再导出。"""

from __future__ import annotations

from typing import Literal

VOUCHER_TYPE_HELP = "单据类型，取值见枚举；各类型能做的操作见该类型的接口页"
VERIFY_TYPE_HELP = "可审核、弃审的单据类型；检验单走 workflow/*，来料和产品报检单只能弃审"
CREATE_TYPE_HELP = "可新增的单据类型；发货单、退货单等无来源新增受账套选项限制"
DELETE_TYPE_HELP = "可删除的单据类型；一般只删未审核单据，且不能有下游单据"

Cell = str | int | float | bool
VoucherType = Literal[
    "sale_order",
    "dispatch",
    "sale_invoice",
    "purchase_order",
    "arrival",
    "purchase_invoice",
    "purchase_in",
    "other_in",
    "other_out",
    "product_in",
    "material_out",
    "sale_out",
    "transfer",
    "production_order",
    "qm_incoming_check", "qm_product_check",
    "qm_incoming_reject", "qm_product_reject",
    "ar_receipt",
    "ap_payment",
    "ar_bill",
    "ap_bill",
    # 供应商退款（AP48）、客户退款（AR49），同收付款单
    "ap_refund", "ar_refund",
    # 采购退货单（红字到货单）
    "purchase_return",
    # 退货单（红字发货单）
    "sale_return",
    # 请购单
    "purchase_requisition",
    # 到货拒收单（到货单 iBillType=2）
    "arrival_reject",
    # 来料报检单（QM01）、产品报检单（QM02），只读
    "qm_incoming_inspect", "qm_product_inspect",
    # 物料清单（标准 BOM 和替代 BOM，U8API BOM）
    "bom",
    # 形态转换单、调拨申请单、盘点单（USERPCO.VoucherCO）
    "shape_change", "transfer_request", "stock_check",
    # 组装单、拆卸单（同形态转换单的表，U8 单据类型 13 / 14）
    "assembly", "disassembly",
    # 不合格品记录单、不合格品处理单（同表 ScrapVouch，U8 单据类型 45 / 46）
    "scrap_record", "scrap_disposal",
    # 限额领料单（库存卡片 0310，U8 单据类型 39）
    "limit_issue",
    # 期初结存单（库存期初，U8 单据类型 34）
    "stock_opening",
    # 其他报检单（QM11）、其他检验单（QM15），无来源、没有审批流，只读
    "qm_other_inspect", "qm_other_check",
    # 采购结算单（卡片 99），没有审核；参照采购发票生单、删除见 GenerateType、DeleteType
    "purchase_settle",
    # 货位调整单（U8 单据类型 19）
    "position_adjust",
    # 出入库调整单（存货核算，U8 单据类型 20 / 21 等）、存货调价单（销售管理，卡片 SA18），只读
    "ia_adjust", "inventory_price_adjust",
    # 退货申请单（销售管理，卡片 SA31）；可新增、修改、删除、审核
    "sale_return_apply",
    # 领料申请单（库存卡片 0413，USERPCO.VoucherCO 单据类型 64）
    "material_app",
    # 销售报价单（销售管理卡片 16）
    "sale_quote",
    # 供应商存货调价单
    "vendor_price_adjust",
]
VerifyType = Literal[
    "sale_order",
    "dispatch",
    "sale_invoice",
    "purchase_order",
    "arrival",
    # 采购发票复核
    "purchase_invoice",
    "purchase_in",
    "other_in",
    "other_out",
    "product_in",
    "material_out",
    "sale_out",
    "transfer",
    "production_order",
    "ar_receipt",
    "ap_payment",
    "ar_bill",
    "ap_bill",
    # 供应商退款（AP48）、客户退款（AR49），同收付款单
    "ap_refund", "ar_refund",
    # 采购退货单审核 / 弃审；到货拒收单同到货单的审核
    "purchase_return", "arrival_reject",
    # 退货单审核 / 弃审
    "sale_return",
    # 请购单审核 / 弃审
    "purchase_requisition",
    # 物料清单审核 / 弃审（U8API BomAuditing / BomUnauditing）
    "bom",
    # 形态转换单、调拨申请单、盘点单（审核生成盘盈、盘亏其他出入库单）
    "shape_change", "transfer_request", "stock_check",
    # 组装单、拆卸单（审核生成其他出入库单）
    "assembly", "disassembly",
    # 不合格品记录单、不合格品处理单（同表 ScrapVouch，U8 单据类型 45 / 46）
    "scrap_record", "scrap_disposal",
    # 限额领料单（库存卡片 0310，U8 单据类型 39）
    "limit_issue",
    # 期初结存单只有审核、弃审，没有记账
    "stock_opening",
    # 不良品处理单（未受审批流控制时）
    "qm_incoming_reject", "qm_product_reject",
    # 货位调整单（所有账套可写）
    "position_adjust",
    # 其他报检单、其他检验单（不受审批流控制）
    "qm_other_inspect", "qm_other_check",
    # 来料、产品报检单只收 unverify（co_edit_qm.check_qm_verify）
    "qm_product_inspect", "qm_incoming_inspect",
    # 退货申请单（销售 CO，VT 34）
    "sale_return_apply",
    # 领料申请单（审核不生单）
    "material_app",
    # 销售报价单（销售管理卡片 16）
    "sale_quote",
    # 供应商存货调价单
    "vendor_price_adjust",
]
CreateType = Literal[
    "sale_order",
    "other_in",
    "other_out",
    "purchase_order",
    "transfer",
    "ar_receipt",
    "ap_payment",
    "ar_bill",
    "ap_bill",
    # 供应商退款（AP48）、客户退款（AR49），同收付款单
    "ap_refund", "ar_refund",
    # 无来源采购入库单。
    "purchase_in",
    # 请购单
    "purchase_requisition",
    # 生产订单（U8API MOrderAdd）
    "production_order",
    # 物料清单（U8API BomAdd）
    "bom",
    # 形态转换单、调拨申请单、盘点单（USERPCO.VoucherCO）
    "shape_change",
    "transfer_request",
    "stock_check",
    # 组装单、拆卸单
    "assembly", "disassembly",
    # 不合格品记录单、不合格品处理单（同表 ScrapVouch，U8 单据类型 45 / 46）
    "scrap_record", "scrap_disposal",
    # 限额领料单（库存卡片 0310，U8 单据类型 39）
    "limit_issue",
    # 无来源发货单、无来源退货单、先开票销售发票、无来源到货单、无来源采购退货单、无来源材料出库单、产成品入库单（co_srcless）
    "dispatch",
    "sale_return",
    "sale_invoice",
    "arrival",
    "purchase_return",
    "purchase_invoice",
    "material_out",
    "product_in",
    # 期初结存单（日期由桥固定为库存启用日前一天）
    "stock_opening",
    # 货位调整单（所有账套可写）
    "position_adjust",
    # 其他报检单（无来源，U8 按选项自动审核）；无来源销售出库单（来源库存，见 co_srcless）
    "qm_other_inspect", "sale_out",
    # 退货申请单（每行参照已审核的蓝字发货单行）
    "sale_return_apply",
    # 采购手工结算（第一级写入，co_pu_settle_man）
    "purchase_settle",
    # 领料申请单（无来源；参照生产订单见 GenerateType）
    "material_app",
    # 销售报价单（销售管理卡片 16）
    "sale_quote",
    # 供应商存货调价单
    "vendor_price_adjust",
]
DeleteType = Literal[
    "sale_order",
    "other_in",
    "other_out",
    "purchase_order",
    "transfer",
    "dispatch",
    "arrival",
    "sale_out",
    "purchase_in",
    "sale_invoice",
    "ar_receipt",
    "ap_payment",
    "ar_bill",
    "ap_bill",
    # 供应商退款（AP48）、客户退款（AR49），同收付款单
    "ap_refund", "ar_refund",
    "material_out",
    "product_in",
    "purchase_invoice",
    # 采购退货单、到货拒收单
    "purchase_return", "arrival_reject",
    # 退货单（红字发货单）
    "sale_return",
    # 请购单
    "purchase_requisition",
    # 生产订单（U8API MOrderDelete）
    "production_order",
    # 物料清单（U8API BomDelete）
    "bom",
    # 报检单、检验单（VoucherOperate delete）
    "qm_incoming_inspect",
    "qm_product_inspect",
    "qm_incoming_check", "qm_product_check",
    # 形态转换单、调拨申请单、盘点单（USERPCO.VoucherCO）
    "shape_change",
    "transfer_request",
    "stock_check",
    # 组装单、拆卸单（未审核）
    "assembly", "disassembly",
    # 不合格品记录单、不合格品处理单（同表 ScrapVouch，U8 单据类型 45 / 46）
    "scrap_record", "scrap_disposal",
    # 限额领料单（库存卡片 0310，U8 单据类型 39）
    "limit_issue",
    # 期初结存单（未审核，存货核算尚未期初记账）
    "stock_opening",
    # 不良品处理单（未审核、无下游）
    "qm_incoming_reject", "qm_product_reject",
    # 货位调整单（未审核；所有账套可写）
    "position_adjust",
    # 其他报检单、其他检验单（VO 接口，U8 自行提交）
    "qm_other_inspect", "qm_other_check",
    # 采购结算单（VoucherCO_PU.Delete，在桥的事务里）
    "purchase_settle",
    # 退货申请单（未审核、没有退货单参照）
    "sale_return_apply",
    # 领料申请单（未审核、未关闭、没有材料出库）
    "material_app",
    # 销售报价单（销售管理卡片 16）
    "sale_quote",
    # 供应商存货调价单
    "vendor_price_adjust",
]

