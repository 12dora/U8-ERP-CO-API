"""固定资产变动单新增路由（写）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_fa_change import FA_CHANGE_HELP, FA_CHANGE_SUMMARY, CoFaChangeIn, CoFaChangeOut
from u8co_api.co_table import CoRoute

TAG_FA = "固定资产"

FA_CHANGE_ROUTES = (
    CoRoute(
        "/v1/co/fa/changes/create",
        "/v1/fa/changes/create",
        CoFaChangeIn,
        CoFaChangeOut,
        FA_CHANGE_SUMMARY,
        FA_CHANGE_HELP,
        "coFaChangeCreate",
        "co:fa/changes/create",
        TAG_FA,
    ),
)
