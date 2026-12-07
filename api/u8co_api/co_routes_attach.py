"""凭证附件、单据附件列表路由（只读）。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_attach import GlAttachOut, VoucherAttachIn, VoucherAttachOut
from u8co_api.co_models_gl import GlKeyIn
from u8co_api.co_table import TAG_READ, CoRoute

ATTACH_ROUTES = (
    CoRoute(
        "/v1/co/gl/vouchers/attachments/list",
        "/v1/gl/vouchers/attachments/list",
        GlKeyIn,
        GlAttachOut,
        "总账凭证附件列表",
        "列出凭证上挂的电子附件清单，不提供文件下载；凭证不存在 404。",
        "coGlVoucherAttachmentsList",
        "co:gl/vouchers/attachments/list",
        "总账凭证",
    ),
    CoRoute(
        "/v1/co/vouchers/attachments/list",
        "/v1/vouchers/attachments/list",
        VoucherAttachIn,
        VoucherAttachOut,
        "单据附件列表",
        "按类型和主键列出单据卡片上的附件清单，不提供文件下载；权限同读取该单据。",
        "coVoucherAttachmentsList",
        "co:vouchers/attachments/list",
        TAG_READ,
    ),
)
