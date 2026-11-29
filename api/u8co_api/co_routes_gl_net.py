"""凭证整理、总账选项修改路由（写，测试账套）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_gl_net import (
    GL_COMPACT_HELP,
    GL_OPTIONS_HELP,
    GlCompactIn,
    GlCompactOut,
    GlOptionsIn,
    GlOptionsOut,
)
from u8co_api.co_routes_gl_arc import TAG_GL
from u8co_api.co_table import CoRoute

GL_NET_ROUTES = (
    CoRoute(
        "/v1/co/gl/vouchers/compact",
        "/v1/gl/vouchers/compact",
        GlCompactIn,
        GlCompactOut,
        "凭证整理",
        GL_COMPACT_HELP,
        "coGlVoucherCompact",
        "co:gl/vouchers/compact",
        TAG_GL,
    ),
    CoRoute(
        "/v1/co/gl/options",
        "/v1/gl/options",
        GlOptionsIn,
        GlOptionsOut,
        "修改总账选项",
        GL_OPTIONS_HELP,
        "coGlOptions",
        "co:gl/options",
        TAG_GL,
    ),
)
