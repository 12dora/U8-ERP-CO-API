"""按改动挑用例的用例族（用例名前缀），规则表见 coverage。"""

from __future__ import annotations

ALWAYS = ("health", "login")
ALL = ("*",)
NONE: tuple[str, ...] = ()

# ---- 用例族（用例名前缀）。新增用例时确认它落在某一族里，否则 test_coverage 会报「不可达」。 ----
SALE = (
    "sale-",
    "dispatch-",
    "invoice-generate",
    "missing-404",
    "bad-action",
    "repeat-unverify",
    "downstream-unverify",
    "update-verified",
    "load-sale",
    "load-dispatch",
    "list-sale-", "chain-sale-", "chain-buy-sell",  # chain-：整条业务链
)
PU = ("po-", "chain-purchase-", "chain-buy-sell", "arrival-", "purchase-", "load-purchase", "load-arrival", "list-purchase-", "qm01-", "vendor-price-")  # qm01 参照到货单；chain- 整条业务链
STOCK = (
    "stock-",
    "other-",
    "close-other-in",
    "transfer-",
    "purchase-in-",
    "sale-out-",
    "product-in-",
    "material-out-",
    "shelf-",
    "binned-",
    "create-protected",
    "load-purchase_in",
    "load-other_",
    "load-product_in",
    "load-material_out",
    "load-sale_out",
    "load-transfer",
    "list-changed-since",
    "report-stock-",
    "report-position-stock",
    "report-batch-stock",
    "bridge-concurrency",  # 并发读单并新建、删除其他入库单
    "shape-change-",  # 形态转换单（调拨申请单 transfer-、盘点单 stock- 已在上面）
    "assembly-",  # 组装单
    "disassembly-",  # 拆卸单
    "scrap-", "material-app-", "limit-issue-", "chain-",  # 不合格品单据、领料申请单（同走 StockMisc）；整条业务链（都有出入库）
)
ARAP = ("ar-", "ap-", "arap-", "load-ar-", "load-ap-", "list-ar-", "list-ap-", "report-arap-", "chain-")  # 含 list-ap-refund；整条业务链都到应收应付
ARAP += ("refund-voucher-",)  # 供应商退款制单（客户退款 ar-refund-voucher- 已在 ar- 里）
GL = ("gl-", "idempotency-gl-", "report-gl-", "report-close-status")
ARC = ("archive-", "arc-", "customer-invoice-company-")
MO = ("mo-", "production-order-", "load-production-order", "qm02-")  # qm02 参照生产订单
MFG = ("material-out-", "product-in-", "load-material_out", "load-product_in", "material-app-", "limit-issue-")
BOM = ("bom-", "report-bom")
QM = ("qm0", "load-qm", "wf-qm", "purchase-in-from-qm", "purchase-in-qm-", "purchase-in-multi-check", "product-in-from-reject")
QM += ("qm-incoming-reject-", "qm-product-reject-", "qm-reject-", "qm-merged-")  # 不良品处理单生单、审核、删除
QM += ("qm-other-",)  # 其他报检单、其他检验单（读取 load-qm_other_* 已在 load-qm 里）
QM += ("qm11-", "qm15-", "qm-incoming-inspect-", "qm-product-check-")  # 其他报检单、其他检验单修改；审批中修改
WF = ("wf-", "opinion-too-long")
REPORT = ("report-",)
LIST = ("list-", "stock-current-")
META = ("meta-fields", "meta-accounts")
IDEM = ("idempotency-",)
AUDIT = ("account-foreign", "refused-login")
# U8 兼容性自检（compat/status、compat/check）：桥的自检引擎、签名自检。
COMPAT = ("compat",)
# 销售订单 / 采购订单锁定；锁定闸门挂在销售、采购的修改、删除、审核上。
LOCK = ("sale-order-lock", "po-lock", "sale-lock-bad-type")
EDIT = SALE + PU + STOCK + ARAP
# 写预演（含预演的拒绝）、名称解析、结构化错误。幂等结果查询 idempotency-get 在 IDEM 里。
DRY = ("dry-",)
RESOLVE = ("resolve-",)
ERRORS = ("errors-",)
# 单据搜索（复用列表的 SQL）、批量读取。字段标签 meta-fields-* 在 META 里，全部写路由的幂等键 idempotency-* 在 IDEM 里。
SEARCH = ("vouchers-search",)
BATCH = ("batch-load-", "archive-get-many")
# 期初记账（openings/post）。
OPENINGS = ("openings-",)
# 月末结账（periods/close）。
PERIODS = ("periods-",)
# 存货核算：正常单据记账 / 恢复记账（ia/post）、期末处理 / 取消（ia/period_end），回归只跑预演。
IA = ("ia-",)
# 应收票据：登记、结算、贴现、背书、分包结算（notes/*、arap/process 的票据分支）；另含退回、应付票据（ap-note-）。
NOTES = ("note-", "ap-note-")
# 应收坏账：发生、收回、计提（arap/bad_debt、arap/process 的坏账分支）。
BAD_DEBT = ("bad-debt-",)
# 写入策略（writePolicyFile）：临时换本通道桥的策略文件的一组用例；只读例外在写入策略之前判定，一并跑
# （只读闸门本身的文件 ReadOnly*.cs 改了全跑）。
WP = ("wp-", "read-only-exception-")
# 权限核对：perm/evaluate、perm/snapshot 与账套库独立算出的数据权限一致（Perm*.cs 已全跑；操作员档案是它的枚举来源）；
# 字段权限遮蔽 col-auth-（col_auth）。
PERM = ("perm-", "col-auth-")
# 固定资产卡片新增 / 撤销、变动单（读取 archive-read-fa-card、报表 report-fa-* 一并跑），设备台账读取、新增。
FA = ("fa-", "archive-read-fa-", "report-fa-")
EQ = ("equipment-", "archive-read-equipment")
# 历史发货单表头修正（vouchers/head_fix）：发货单、销售出库单、销售发票、往来明细的描述列。
HEAD_FIX = ("voucher-head-fix",)
# 销售订单表头自定义项写入（vouchers/so_defines）：订单表头 cdefineN，订单行与下游发货单、出库单、发票的整行快照。
SO_DEFINES = ("voucher-so-defines",)
# 销售发票行税额拆分修正（vouchers/tax_fix）：自建订单、发货单、发票，改末行无税金额与税额，应收审核后拒绝；销售管理已结账月份拒绝（voucher-tax-fix-closed）。
TAX_FIX = ("voucher-tax-fix",)
# 已审核单据变更（vouchers/change）：发货单、销售订单、采购订单（数量、审核状态、变更人、下游累计）；月底改码链路 recode-。
CHANGE = ("voucher-change", "dispatch-change-", "sale-order-change-", "purchase-order-change-", "recode-")
# 按显示模板读取单据（vouchers/view）、显示模板结构（meta/view）。
VIEW = ("voucher-view", "meta-view")
# 组合写入（/u8co/v1/transactions）：业务链路正负例。
COMPOSE = ("compose-",)
