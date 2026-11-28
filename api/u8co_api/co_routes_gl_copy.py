"""复制凭证路由（写）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_gl_copy import GL_COPY_HELP, GlCopyIn, GlCopyOut
from u8co_api.co_routes_gl_arc import TAG_GL
from u8co_api.co_table import CoRoute

GL_COPY_ROUTES = (
    CoRoute(
        "/v1/co/gl/vouchers/copy",
        "/v1/gl/vouchers/copy",
        GlCopyIn,
        GlCopyOut,
        "复制总账凭证",
        GL_COPY_HELP,
        "coGlVoucherCopy",
        "co:gl/vouchers/copy",
        TAG_GL,
    ),
)
