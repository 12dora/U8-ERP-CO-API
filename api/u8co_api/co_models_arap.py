"""vouchers/verify 的应付审核 / 应收审核（arap_verify / arap_unverify），只给采购发票和销售发票。"""

from __future__ import annotations

from typing import Literal

VoucherVerifyAction = Literal["verify", "unverify", "arap_verify", "arap_unverify"]

ARAP_ACTIONS = frozenset({"arap_verify", "arap_unverify"})
# 应收 AR、应付 AP（也是登录子系统）。API 镜像不含 co/client，这里是 u8co_kinds.ARAP_FLAGS 的 API 一侧镜像，
# 两边的测试读同一份夹具 co/client/tests/fixtures/arap_sets.json。
ArapFlag = Literal["AR", "AP"]
# 采购发票、销售发票：应收应付审核只收这两类，公司间对账的发票模式、制单的 with_arap_verify 也按它判。
# 同上，是 u8co_kinds.ARAP_AUDIT_KINDS 的 API 一侧镜像。
INVOICE_TYPES = frozenset({"purchase_invoice", "sale_invoice"})
ARAP_REFUSED = "只有采购发票、销售发票支持应收应付审核"

VERIFY_ACTION_HELP = (
    "verify 审核，unverify 弃审；采购、销售发票另可用 arap_verify "
    "/ arap_unverify（应付、应收款管理的审核、弃审），其余类型 400。"
)


def check_verify_action(voucher_type: str, action: str) -> None:
    """arap_* 只收采购发票、销售发票；不合规抛 ValueError（API 层 400）。"""
    if action in ARAP_ACTIONS and voucher_type not in INVOICE_TYPES:
        raise ValueError(ARAP_REFUSED)
    if voucher_type == "limit_issue" and action != "verify":
        raise ValueError("限额领料单没有弃审")
