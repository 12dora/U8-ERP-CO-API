"""库存单据的专用写路由：取消货位。注册见 co_routes.register_co_routes。"""

from __future__ import annotations

from u8co_api.co_models_stock_position import (
    POSITION_CLEAR_HELP,
    POSITION_CLEAR_SUMMARY,
    VoucherPositionClearIn,
    VoucherPositionClearOut,
)
from u8co_api.co_table import TAG_EDIT, CoRoute

STOCK_ROUTES = (
    CoRoute(
        "/v1/co/vouchers/position_clear",
        "/v1/vouchers/position_clear",
        VoucherPositionClearIn,
        VoucherPositionClearOut,
        POSITION_CLEAR_SUMMARY,
        POSITION_CLEAR_HELP,
        "coVoucherPositionClear",
        "co:vouchers/position_clear",
        TAG_EDIT,
    ),
)
