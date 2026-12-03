"""按显示模板读取单据、显示模板结构路由（只读）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_view import (
    META_VIEW_HELP,
    META_VIEW_SUMMARY,
    VIEW_HELP,
    VIEW_SUMMARY,
    MetaViewIn,
    MetaViewOut,
    VoucherViewIn,
    VoucherViewOut,
)
from u8co_api.co_table import TAG_READ, CoRoute

VIEW_ROUTES = (
    CoRoute(
        "/v1/co/vouchers/view",
        "/v1/vouchers/view",
        VoucherViewIn,
        VoucherViewOut,
        VIEW_SUMMARY,
        VIEW_HELP,
        "coVoucherView",
        "co:vouchers/view",
        TAG_READ,
    ),
    CoRoute(
        "/v1/co/meta/view",
        "/v1/meta/view",
        MetaViewIn,
        MetaViewOut,
        META_VIEW_SUMMARY,
        META_VIEW_HELP,
        "coMetaView",
        "co:meta/view",
        TAG_READ,
    ),
)
