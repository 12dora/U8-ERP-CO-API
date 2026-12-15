"""单据变更、取消货位、销售发票税额拆分修正、凭证复制、现金流量录入、凭证整理与总账选项修改的客户端方法。

合成一个 mixin，供 U8CoClient 继承。
"""

from __future__ import annotations

from co.client.u8co_change import U8CoChangeMixin
from co.client.u8co_compose import U8CoComposeMixin
from co.client.u8co_gl_cash_flow import U8CoGlCashFlowMixin
from co.client.u8co_gl_copy import U8CoGlCopyMixin
from co.client.u8co_gl_net import U8CoGlNetMixin
from co.client.u8co_position_clear import U8CoPositionClearMixin
from co.client.u8co_tax_fix import U8CoTaxFixMixin


class U8CoDocOpsMixin(
    U8CoChangeMixin,
    U8CoComposeMixin,
    U8CoPositionClearMixin,
    U8CoTaxFixMixin,
    U8CoGlCopyMixin,
    U8CoGlCashFlowMixin,
    U8CoGlNetMixin,
):
    """单据变更、取消货位、销售发票税额拆分修正（vouchers/*），凭证复制、现金流量、凭证整理（gl/vouchers/*），
    总账选项（gl/options）。"""
