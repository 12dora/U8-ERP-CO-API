"""现金流量录入路由（写）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_gl_cash_flow import GL_CASH_FLOW_HELP, GlCashFlowSetIn, GlCashFlowSetOut
from u8co_api.co_routes_gl_arc import TAG_GL
from u8co_api.co_table import CoRoute

GL_CASH_FLOW_ROUTES = (
    CoRoute(
        "/v1/co/gl/vouchers/cash_flow",
        "/v1/gl/vouchers/cash_flow",
        GlCashFlowSetIn,
        GlCashFlowSetOut,
        "录入总账凭证的现金流量",
        GL_CASH_FLOW_HELP,
        "coGlVoucherCashFlow",
        "co:gl/vouchers/cash_flow",
        TAG_GL,
    ),
)
