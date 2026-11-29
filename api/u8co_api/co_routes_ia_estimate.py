"""存货核算暂估成本录入路由（写，测试账套）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_ia_estimate import ESTIMATE_HELP, ESTIMATE_SUMMARY, CoIaEstimateIn, CoIaEstimateOut
from u8co_api.co_routes_periods import TAG_IA
from u8co_api.co_table import CoRoute

IA_ESTIMATE_ROUTES = (
    CoRoute(
        "/v1/co/ia/estimate_cost",
        "/v1/ia/estimate_cost",
        CoIaEstimateIn,
        CoIaEstimateOut,
        ESTIMATE_SUMMARY,
        ESTIMATE_HELP,
        "coIaEstimateCost",
        "co:ia/estimate_cost",
        TAG_IA,
        keep_null=True,
    ),
)
