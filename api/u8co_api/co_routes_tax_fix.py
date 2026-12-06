"""销售发票行税额拆分修正路由（写）。注册见 co_routes.POST_ROUTES。"""

from u8co_api.co_models_tax_fix import TAX_FIX_HELP, VoucherTaxFixIn, VoucherTaxFixOut
from u8co_api.co_table import TAG_EDIT, CoRoute

TAX_FIX_ROUTES = (
    CoRoute(
        "/v1/co/vouchers/tax_fix",
        "/v1/vouchers/tax_fix",
        VoucherTaxFixIn,
        VoucherTaxFixOut,
        "修正销售发票行税额拆分",
        TAX_FIX_HELP,
        "coVoucherTaxFix",
        "co:vouchers/tax_fix",
        TAG_EDIT,
        keep_null=True,
    ),
)
