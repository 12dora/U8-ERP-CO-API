"""单据类型。顺序只影响命令行帮助。"""

from __future__ import annotations

_INT32_MAX = 2147483647
# 单据表体行数上限（与桥 LineCap.Default、API co_line_cap.DEFAULT_MAX_LINES 一致，同步测试锁死）。
VOUCHER_LINES_MAX = 500
# 采购手工结算表体行数的硬上限（桥 LineCap.Max，与 API co_pu_settle_man 一致）；账套选项 PU.iSettleLoadRowCount 由桥检查。
SETTLE_LINES_MAX = 2000

# 与桥契约的 type 字段一致。原有名字的相对顺序不变。
KIND_NAMES = (
    "sale_order", "dispatch", "sale_invoice",
    "purchase_order", "arrival", "purchase_invoice",
    "purchase_in", "other_in", "other_out", "transfer",
    "product_in", "material_out", "sale_out", "production_order",
    "qm_incoming_check", "qm_product_check", "qm_incoming_reject", "qm_product_reject",
    "ar_receipt", "ap_payment", "ar_bill", "ap_bill",
)
# 应收应付：收款单、付款单、应收单、应付单。
ARAP_KINDS = ("ar_receipt", "ap_payment", "ar_bill", "ap_bill")
# 应收 / 应付子系统标志（也是登录子系统）：应收 AR、应付 AP。
ARAP_FLAGS = ("AR", "AP")
# 请求里 side 的取值：ar 应收、ap 应付。
# 霰弹豁免：请求参数 side 的取值，与公司间对照的抵销对键名无关。
ARAP_SIDES = ("ar", "ap")
CREATABLE_KINDS = ("sale_order", "other_in", "other_out", "purchase_order", "transfer") + ARAP_KINDS
# 无来源采购入库单可新增、修改。
CREATABLE_KINDS = CREATABLE_KINDS + ("purchase_in",)
DELETABLE_KINDS = (
    "sale_order", "other_in", "other_out", "purchase_order", "transfer",
    "dispatch", "arrival", "sale_out", "purchase_in", "sale_invoice",
    "material_out", "product_in", "purchase_invoice",
) + ARAP_KINDS
UPDATABLE_KINDS = ("sale_order", "purchase_order", "other_in", "other_out", "transfer")
UPDATABLE_KINDS = UPDATABLE_KINDS + ("purchase_in",)
# 霰弹豁免：可关闭单据名单的起始两项（下面继续追加），不是订单执行表的类型。
CLOSABLE_KINDS = ("sale_order", "purchase_order")
GENERATABLE_KINDS = (
    "dispatch", "sale_out", "purchase_in", "sale_invoice", "material_out", "product_in", "purchase_invoice",
    "arrival",
)
# 生单可选 source_type：目标类型 → 允许的来源类型。不给时桥用默认来源。
GENERATE_SOURCES = {
    "purchase_in": ("purchase_order", "qm_incoming_check", "qm_incoming_reject"),
    # 霰弹豁免：单张生单的可选来源；多来源生单只收实现了多张合并的来源（co_gen_sources），两张表分别开放
    "purchase_invoice": ("purchase_in", "purchase_order"),
    "arrival": ("purchase_order",),
    # 产成品入库参照产品检验单（缺省）或产品不良品处理单。
    "product_in": ("qm_product_check", "qm_product_reject"),
}
SOURCE_TYPES = ("purchase_order", "qm_incoming_check", "qm_incoming_reject", "purchase_in")
SOURCE_TYPES += ("qm_product_check", "qm_product_reject")  # 产成品入库的两种来源
# 可直接审核的读取类型。采购发票的审核是采购复核。
VERIFIABLE_KINDS = (
    "sale_order", "dispatch", "sale_invoice",
    "purchase_order", "arrival",
    "purchase_invoice",
    "purchase_in", "other_in", "other_out", "transfer",
    "product_in", "material_out", "sale_out", "production_order",
) + ARAP_KINDS  # 质量单据只走 workflow/*（不良品处理单例外，见下）
WORKFLOW_KINDS = ("qm_incoming_check", "qm_product_check", "qm_incoming_reject", "qm_product_reject")
# 采购退货单（红字到货单）可读、审核、删除，参照原蓝字到货单（缺省）或采购订单生单。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("purchase_return",) + ARAP_KINDS  # 应收应付仍在最后
DELETABLE_KINDS += ("purchase_return",)
GENERATABLE_KINDS += ("purchase_return",)
VERIFIABLE_KINDS = VERIFIABLE_KINDS[: -len(ARAP_KINDS)] + ("purchase_return",) + ARAP_KINDS
# 霰弹豁免：单张生单的可选来源；多来源生单只收实现了多张合并的来源（co_gen_sources），两张表分别开放
GENERATE_SOURCES["purchase_return"] = ("arrival", "purchase_order")
SOURCE_TYPES += ("arrival",)
# 采购订单参照请购单。
GENERATABLE_KINDS += ("purchase_order",)
GENERATE_SOURCES["purchase_order"] = ("purchase_requisition",)
SOURCE_TYPES += ("purchase_requisition",)
# 退货单（红字发货单）可读、审核、删除，参照原蓝字发货单生单。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("sale_return",) + ARAP_KINDS  # 应收应付仍在最后
DELETABLE_KINDS += ("sale_return",)
GENERATABLE_KINDS += ("sale_return",)
VERIFIABLE_KINDS = VERIFIABLE_KINDS[: -len(ARAP_KINDS)] + ("sale_return",) + ARAP_KINDS
GENERATE_SOURCES["sale_return"] = ("dispatch",)
SOURCE_TYPES += ("dispatch",)
# 请购单可读、新增、修改、删除、审核、整单关闭或打开，不能生单。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("purchase_requisition",) + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += ("purchase_requisition",)
DELETABLE_KINDS += ("purchase_requisition",)
UPDATABLE_KINDS += ("purchase_requisition",)
CLOSABLE_KINDS += ("purchase_requisition",)
VERIFIABLE_KINDS = VERIFIABLE_KINDS[: -len(ARAP_KINDS)] + ("purchase_requisition",) + ARAP_KINDS
# 生单来的单据（到货单、采购退货单、采购发票、有来源采购入库单等按各自来源放宽增删改价；其余多为缩减）和应收应付可修改，都只改未审核的。
MORE_UPDATABLE_KINDS = (
    "dispatch", "sale_return", "sale_invoice", "sale_out", "product_in", "material_out",
    "arrival", "purchase_return", "purchase_invoice",
) + ARAP_KINDS
UPDATABLE_KINDS += MORE_UPDATABLE_KINDS
# 生产订单可按行关闭或打开（id 是 MoId，line_ids 是 MoDId）。
CLOSABLE_KINDS += ("production_order",)
# 到货单、发货单、退货单、报价单、采购退货单、领料申请单、调拨申请单可关闭、打开（VoucherClose）。
CLOSABLE_KINDS += (
    "arrival", "dispatch", "sale_return", "sale_quote",
    "purchase_return", "material_app", "transfer_request",
)
# 来料报检单（QM01）、产品报检单（QM02）：读取、列表；没有审批流（可生单、删除、审核，见下）。
INSPECT_KINDS = ("qm_incoming_inspect", "qm_product_inspect")
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + INSPECT_KINDS + ARAP_KINDS  # 应收应付仍在最后
# 生产订单可新增（U8API MOrderAdd，U8 按标准 BOM 展开子件）和删除（MOrderDelete）；修改见下文。
CREATABLE_KINDS += ("production_order",)
DELETABLE_KINDS += ("production_order",)
# 物料清单（bom，标准 BOM 和替代 BOM）可读、列表、新增、修改（按 sort_seq 定位行）、删除、审核（U8API BOM）。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("bom",) + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += ("bom",)
DELETABLE_KINDS += ("bom",)
UPDATABLE_KINDS += ("bom",)
VERIFIABLE_KINDS = VERIFIABLE_KINDS[: -len(ARAP_KINDS)] + ("bom",) + ARAP_KINDS
# 报检单参照到货单 / 生产订单生单、可删除（不开放单独审核：U8 只在保存时自动审核）；检验单参照报检单生单、可删除（审核仍走 workflow/*）。
QM_GEN_KINDS = INSPECT_KINDS + ("qm_incoming_check", "qm_product_check")
DELETABLE_KINDS += QM_GEN_KINDS
GENERATABLE_KINDS += QM_GEN_KINDS
GENERATE_SOURCES["qm_incoming_inspect"] = ("arrival",)
GENERATE_SOURCES["qm_product_inspect"] = ("production_order",)
GENERATE_SOURCES["qm_incoming_check"] = ("qm_incoming_inspect",)
GENERATE_SOURCES["qm_product_check"] = ("qm_product_inspect",)
SOURCE_TYPES += ("production_order",) + INSPECT_KINDS
# 红字采购入库参照采购退货单（红字到货单）；采购退货单作为来源类型。
GENERATE_SOURCES["purchase_in"] += ("purchase_return",)
SOURCE_TYPES += ("purchase_return",)
# 红字销售发票参照退货单（lines 可省略，整张退货单按剩余数量生成）。
GENERATE_SOURCES["sale_invoice"] = ("dispatch", "sale_return")
SOURCE_TYPES += ("sale_return",)
# 形态转换单、调拨申请单、盘点单可读、新增、修改、删除、审核；调拨申请单支持整单关闭 / 打开，其余不能关闭、生单。
STOCK_MISC_KINDS = ("shape_change", "transfer_request", "stock_check")
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + STOCK_MISC_KINDS + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += STOCK_MISC_KINDS
DELETABLE_KINDS += STOCK_MISC_KINDS
UPDATABLE_KINDS += ("shape_change", "transfer_request", "stock_check")
VERIFIABLE_KINDS = VERIFIABLE_KINDS[: -len(ARAP_KINDS)] + STOCK_MISC_KINDS + ARAP_KINDS
# 无来源新增——发货单、退货单（红字发货单，数量传正数）、先开票销售发票（U8 另生成发货单）、到货单、采购退货单（红字到货单，不受「普通业务必有订单」限制）、
# 采购发票（表头 red=True 为红字，红字不受同一选项限制）、材料出库单（账套打开「必有订单」一类选项时桥 409）；
# 产成品入库另可参照生产订单（id 是 MoId，source_line_id 是 MoDId）。
SRCLESS_CREATE_KINDS = ("dispatch", "sale_return", "sale_invoice", "arrival", "purchase_return", "material_out", "product_in",
                        "purchase_invoice")
CREATABLE_KINDS += SRCLESS_CREATE_KINDS
GENERATE_SOURCES["product_in"] = GENERATE_SOURCES["product_in"] + ("production_order",)
# 调拨单参照已审核的调拨申请单生单（申请单行要有核准数量 iTvChkQuantity）。
GENERATABLE_KINDS += ("transfer",)
GENERATE_SOURCES["transfer"] = ("transfer_request",)
SOURCE_TYPES += ("transfer_request",)
# 生产订单可修改（同 U8 生产订单卡片；id 是 MoId，行按 line_id 定位，改未关闭的订单，已审核、已领料、已入库的也可改）。
UPDATABLE_KINDS += ("production_order",)
# 生产订单参照销售订单生单（ATO 模型存货，id 是 SO_SOMain.ID，source_line_id 是 iSOsID）。
GENERATABLE_KINDS += ("production_order",)
GENERATE_SOURCES["production_order"] = ("sale_order",)
SOURCE_TYPES += ("sale_order",)
# 期初结存单（库存期初，U8 单据类型 34）可读、新增、修改、删除、审核、弃审；没有记账。
# 新增走 U8 官方 EAI 导入，每行建成一张单据（响应 docs）；日期由桥固定为库存启用日前一天。
# 新增、修改、删除、审核、弃审只对测试账套开放；存货核算期初记账后只能审核。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("stock_opening",) + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += ("stock_opening",)
UPDATABLE_KINDS += ("stock_opening",)
DELETABLE_KINDS += ("stock_opening",)
VERIFIABLE_KINDS = VERIFIABLE_KINDS[: -len(ARAP_KINDS)] + ("stock_opening",) + ARAP_KINDS
# 来料 / 产品不良品处理单（QM05 / QM06）参照已审核的来料 / 产品检验单生单（每行一种处理方式，source_line_id
# 等于检验单 ID；合并检验的检验单不能参照），可删除（未审核、无下游）；
# 未受审批流控制时可直接审核、弃审，受控时仍走 workflow/*。
REJECT_KINDS = ("qm_incoming_reject", "qm_product_reject")
DELETABLE_KINDS += REJECT_KINDS
GENERATABLE_KINDS += REJECT_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + REJECT_KINDS)  # 按 KIND_NAMES 次序
GENERATE_SOURCES["qm_incoming_reject"] = ("qm_incoming_check",)
GENERATE_SOURCES["qm_product_reject"] = ("qm_product_check",)
# 其他报检单（QM11）、其他检验单（QM15）：无来源、没有审批流（不进 WORKFLOW_KINDS）；读取、列表、查找。
OTHER_QM_KINDS = ("qm_other_inspect", "qm_other_check")
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + OTHER_QM_KINDS + ARAP_KINDS  # 应收应付仍在最后
# 其他报检单无来源新增、审核 / 弃审（新增后桥按选项补审核）、删除；其他检验单参照其他报检单生单
# （source_line_id 是报检单表体 AUTOID）、直接审核 / 弃审、删除。
CREATABLE_KINDS += ("qm_other_inspect",)
DELETABLE_KINDS += OTHER_QM_KINDS
GENERATABLE_KINDS += ("qm_other_check",)
GENERATE_SOURCES["qm_other_check"] = ("qm_other_inspect",)
SOURCE_TYPES += ("qm_other_inspect",)
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + OTHER_QM_KINDS)
# 来料 / 产品检验单、其他检验单、其他报检单可修改（只收 head，检验单的检验项目在 head.items；不收 lines）。
QM_UPDATE_KINDS = ("qm_incoming_check", "qm_product_check") + OTHER_QM_KINDS
UPDATABLE_KINDS += QM_UPDATE_KINDS
# 不良品处理单可修改：表头 dDate、cDefine1–16、chDefine11–16，lines 按 op 增删改处理行（line_id 是表体 AUTOID）。
UPDATABLE_KINDS += REJECT_KINDS
# 来料、产品报检单 vouchers/verify 只收 unverify（不能修改、不能审核）。
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + INSPECT_KINDS)
# 采购结算单（卡片 99）：没有审核；读取、列表、查找，事件服务按 psufts / psdufts 轮询新增、修改、删除。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("purchase_settle",) + ARAP_KINDS  # 应收应付仍在最后
# 采购结算单参照采购发票整张自动结算（不带 lines，表头只收 settle_date）、删除。
DELETABLE_KINDS += ("purchase_settle",)
GENERATABLE_KINDS += ("purchase_settle",)
GENERATE_SOURCES["purchase_settle"] = ("purchase_invoice",)
# 采购手工结算（vouchers/create，第一级）：lines 1 到 400 行，每行 in_line_id、invoice_line_id、quantity、amount（可省）。
CREATABLE_KINDS += ("purchase_settle",)
SOURCE_TYPES += ("purchase_invoice",)
# 不带 lines 时整单生成的（目标类型, 来源类型）；来源为空串表示任一来源。
WHOLE_GENERATE = (("sale_out", ""), ("sale_invoice", "sale_return"), ("purchase_settle", ""))
# 红冲蓝字销售发票（source_type=sale_invoice，id 是已复核的蓝字发票 SBVID），lines 可省略（整张按剩余红冲）。
GENERATE_SOURCES["sale_invoice"] += ("sale_invoice",)
SOURCE_TYPES += ("sale_invoice",)
WHOLE_GENERATE += (("sale_invoice", "sale_invoice"),)
# 蓝字采购入库参照到货单（source_type=arrival，id 是到货单 ID），lines 可省略（按各行剩余可入库数量整单生成）。
GENERATE_SOURCES["purchase_in"] += ("arrival",)
WHOLE_GENERATE += (("purchase_in", "arrival"),)
# 货位调整单（U8 单据类型 19，AdjustPVouch）可读、列表；新增、修改（未审核）、审核、弃审、删除在所有账套开放。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("position_adjust",) + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += ("position_adjust",)
UPDATABLE_KINDS += ("position_adjust",)
DELETABLE_KINDS += ("position_adjust",)
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + ("position_adjust",))
# 出入库调整单（存货核算，JustInVouch，入库 20 / 出库 21 等）、存货调价单（销售管理，卡片 SA18）只读（读取、列表、查找）；
# 事件服务按表头 ufts 轮询。出入库调整单的 verified 表示已记账，记账和期末处理走 ia/post、ia/period_end。
ADJUST_READ_KINDS = ("ia_adjust", "inventory_price_adjust")
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ADJUST_READ_KINDS + ARAP_KINDS  # 应收应付仍在最后
# 供应商退款（ap_refund，AP48，应付的收款单）、客户退款（ar_refund，AR49，应收的付款单）：同收付款单可读、新增、修改、
# 删除、审核；金额为正，往来明细的负数由 U8 审核时写。可进核销与制单；不用于票据与坏账。并入 ARAP_KINDS，仍排在最后。
REFUND_KINDS = ("ap_refund", "ar_refund")
ARAP_KINDS += REFUND_KINDS
KIND_NAMES += REFUND_KINDS
CREATABLE_KINDS += REFUND_KINDS
DELETABLE_KINDS += REFUND_KINDS
UPDATABLE_KINDS += REFUND_KINDS
VERIFIABLE_KINDS += REFUND_KINDS
# 无来源销售出库单（cSource=库存，表头必填 cwhcode、ccuscode、cdepcode）。只给没启用销售管理的账套用：
# 已启用销售管理或库存选项「销售出库单由销售系统生成」打开时桥 409，须参照发货单生成。删除另放行来源库存的单据。
CREATABLE_KINDS += ("sale_out",)
# 退货申请单（销售管理，卡片 SA31，SA_ReturnsApplyMain）读取、列表、查找、单据追溯；事件服务按表头 ufts 轮询（写入见下）。
RETURN_APPLY_KINDS = ("sale_return_apply",)
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + RETURN_APPLY_KINDS + ARAP_KINDS  # 应收应付仍在最后
# 退货申请单可新增（每行参照已审核的蓝字发货单行）、修改（改、加、删行）、删除、审核 / 弃审、关闭 / 打开（销售 CO，VT 34）；
# 退货单另可参照已审核的退货申请单生单（source_line_id 是申请单行 AutoID）。
CREATABLE_KINDS += RETURN_APPLY_KINDS
DELETABLE_KINDS += RETURN_APPLY_KINDS
UPDATABLE_KINDS += RETURN_APPLY_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + RETURN_APPLY_KINDS)
CLOSABLE_KINDS += RETURN_APPLY_KINDS
GENERATE_SOURCES["sale_return"] += ("sale_return_apply",)
SOURCE_TYPES += ("sale_return_apply",)
# 退货单另可只挂订单行参照销售订单（id 是 SO_SOMain.ID，source_line_id 是 iSOsID）。
GENERATE_SOURCES["sale_return"] += ("sale_order",)
# 销售出库参照发货单（缺省）或退货单（sale_return，生成红字，lines 可省）。
GENERATE_SOURCES["sale_out"] = ("dispatch", "sale_return")
# 组装单、拆卸单（U8 单据类型 13 / 14，同形态转换单的表）：可读、新增、修改、删除、审核（生成其他出入库单）、弃审。
ASSEM_KINDS = ("assembly", "disassembly")
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ASSEM_KINDS + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += ASSEM_KINDS
DELETABLE_KINDS += ASSEM_KINDS
UPDATABLE_KINDS += ASSEM_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + ASSEM_KINDS)
# 到货拒收单（到货单 iBillType=2）：参照已审核的蓝字到货单生单（source_line_id 是到货单行 Autoid，数量为正的拒收数量）；
# 可读、修改（只减数量）、删除、审核、弃审。不能无来源新增、不能关闭。
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + ("arrival_reject",) + ARAP_KINDS  # 应收应付仍在最后
DELETABLE_KINDS += ("arrival_reject",)
UPDATABLE_KINDS += ("arrival_reject",)
GENERATABLE_KINDS += ("arrival_reject",)
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + ("arrival_reject",))
GENERATE_SOURCES["arrival_reject"] = ("arrival",)
# 领料申请单（库存卡片 0413，MaterialAppVouch）可读、列表、新增、修改、删除、审核 / 弃审（审核不生单）、整单 / 按行关闭与打开。
# 可参照已审核的生产订单生单（id 是 MoId，source_line_id 是子件 AllocateId）；材料出库单另可参照已审核的领料申请单
# （id 是申请单 ID，source_line_id 是申请单行 AutoID）或限额领料单（id 是限额领料单 ID，source_line_id 是行 AutoID，数量为负是退料）。
MATERIAL_APP_KINDS = ("material_app",)
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + MATERIAL_APP_KINDS + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += MATERIAL_APP_KINDS
DELETABLE_KINDS += MATERIAL_APP_KINDS
UPDATABLE_KINDS += MATERIAL_APP_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + MATERIAL_APP_KINDS)
GENERATABLE_KINDS += MATERIAL_APP_KINDS
GENERATE_SOURCES["material_app"] = ("production_order",)
GENERATE_SOURCES["material_out"] = ("production_order", "material_app", "limit_issue")
SOURCE_TYPES += MATERIAL_APP_KINDS + ("limit_issue",)
# 不合格品记录单、处理单（库存卡片 0314 / 0315，同表 ScrapVouch）：可读、列表、新增、修改、删除、审核、弃审；
# 记录单审核生成其他出库单，处理单审核不生单。不能关闭、不能参照生单（U8 两种单据之间没有关联列）。
SCRAP_KINDS = ("scrap_record", "scrap_disposal")
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + SCRAP_KINDS + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += SCRAP_KINDS
DELETABLE_KINDS += SCRAP_KINDS
UPDATABLE_KINDS += SCRAP_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + SCRAP_KINDS)
# 限额领料单（库存卡片 0310，MatchVouch）：可读、列表、新增、修改、删除、整单关闭与打开；审核是结束本轮领料，没有弃审。
LIMIT_KINDS = ("limit_issue",)
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + LIMIT_KINDS + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += LIMIT_KINDS
DELETABLE_KINDS += LIMIT_KINDS
UPDATABLE_KINDS += LIMIT_KINDS
CLOSABLE_KINDS += LIMIT_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + LIMIT_KINDS)
# 销售报价单（销售管理卡片 16，SA_QuoMain）：读取、列表、查找、新增、修改（行可增删改）、删除、审核 / 弃审、整单关闭与打开。
# 销售订单可参照已审核的报价单生单（source_line_id 是报价单行 AutoID），不带 lines 按各行可订货数量整单生成。
QUOTE_KINDS = ("sale_quote",)
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + QUOTE_KINDS + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += QUOTE_KINDS
DELETABLE_KINDS += QUOTE_KINDS
UPDATABLE_KINDS += QUOTE_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + QUOTE_KINDS)
GENERATABLE_KINDS += ("sale_order",)
GENERATE_SOURCES["sale_order"] = ("sale_quote",)
SOURCE_TYPES += ("sale_quote",)
WHOLE_GENERATE += (("sale_order", "sale_quote"),)
# 供应商存货调价单（采购管理卡片 pu03）：审核时写供应商存货价格表；新增、修改、审核可带 overwrite。
PRICE_ADJUST_KINDS = ("vendor_price_adjust",)
KIND_NAMES = KIND_NAMES[: -len(ARAP_KINDS)] + PRICE_ADJUST_KINDS + ARAP_KINDS  # 应收应付仍在最后
CREATABLE_KINDS += PRICE_ADJUST_KINDS
DELETABLE_KINDS += PRICE_ADJUST_KINDS
UPDATABLE_KINDS += PRICE_ADJUST_KINDS
VERIFIABLE_KINDS = tuple(name for name in KIND_NAMES if name in VERIFIABLE_KINDS + PRICE_ADJUST_KINDS)

_ALL_KINDS = frozenset(KIND_NAMES)
# 应收 / 应付票据（AP_Note）只是列表类型：vouchers/list 收，vouchers/load 和写路由都不收（单张读取走 notes/get）。
# 故意不并入 KIND_NAMES——事件服务的缺省类型、写路由的类型校验都以 KIND_NAMES 为准。
NOTE_KINDS = ("ar_note", "ap_note")
_LIST_KINDS = _ALL_KINDS | frozenset(NOTE_KINDS)
_CREATABLE = frozenset(CREATABLE_KINDS)
_DELETABLE = frozenset(DELETABLE_KINDS)
_UPDATABLE = frozenset(UPDATABLE_KINDS)
_CLOSABLE = frozenset(CLOSABLE_KINDS)
_GENERATABLE = frozenset(GENERATABLE_KINDS)
_VERIFIABLE = frozenset(VERIFIABLE_KINDS)
# 采购发票、销售发票另有应付 / 应收审核。
ARAP_AUDIT_KINDS = ("purchase_invoice", "sale_invoice")
# 销售单据写后一致性校验与只读路由 vouchers/parity 支持的单据类型。
PARITY_KINDS = ("sale_order", "dispatch", "sale_return", "sale_invoice")
_WORKFLOW = frozenset(WORKFLOW_KINDS)


def whole_generate(kind: str, source_type: str = "") -> bool:
    """不带 lines 时是否整单生成：销售出库、红字销售发票（参照退货单）、采购结算、销售订单（参照报价单）等。
    source_type 为空时按缺省来源（GENERATE_SOURCES 的第一个）判断，同 API 与桥。"""
    resolved = source_type or (GENERATE_SOURCES.get(kind) or ("",))[0]
    return (kind, "") in WHOLE_GENERATE or (kind, resolved) in WHOLE_GENERATE


def check_source(kind: str, source_type: str) -> str:
    if source_type not in GENERATE_SOURCES.get(kind, ()):
        raise ValueError("该单据类型不能从这种来源生单")
    return source_type


def require_verify(doc_id: int | None, action: str, kind: str = "") -> None:
    allowed = ("verify", "unverify") + (("arap_verify", "arap_unverify") if kind in ARAP_AUDIT_KINDS else ())
    if doc_id is None or action not in allowed:
        raise ValueError("审核调用需要单据 id，以及 action=verify 或 unverify（采购、销售发票另可 arap_verify、arap_unverify）")


def _one_line_id(item: object, seen: list[int]) -> int:
    if type(item) is not int or not 1 <= item <= _INT32_MAX:
        raise ValueError("line_ids 必须是正整数")
    if item in seen:
        raise ValueError("line_ids 不能重复")
    return item


def check_line_ids(values: object) -> list[int]:
    """vouchers/close 的 line_ids：非空、不重复的正整数数组（行数上限由桥按 maxLines 校验）。"""
    if isinstance(values, (str, bytes)) or not isinstance(values, (list, tuple)) or not values:
        raise ValueError("line_ids 必须是非空正整数数组")
    seen: list[int] = []
    for item in values:
        seen.append(_one_line_id(item, seen))
    return seen


def overwrite_fields(kind: str, overwrite: object) -> dict[str, bool]:
    """供应商存货调价单的 overwrite（价格已存在时确认覆盖）；None 不带，别的类型不收。"""
    if overwrite is None:
        return {}
    if kind not in PRICE_ADJUST_KINDS:
        raise ValueError("只有供应商存货调价单收 overwrite")
    if type(overwrite) is not bool:
        raise ValueError("overwrite 必须是布尔")
    return {"overwrite": overwrite}
