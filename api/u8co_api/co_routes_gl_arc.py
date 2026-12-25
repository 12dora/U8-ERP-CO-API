"""/v1/co 路由：总账凭证、基础档案、单据列表和现存量。注册见 co_routes.register_co_routes。"""

from u8co_api.co_models_arc import (
    ArcCreateIn,
    ArcGetIn,
    ArcGetOut,
    ArcKeyIn,
    ArcListIn,
    ArcListOut,
    ArcUpdateIn,
    ArcWriteOut,
)
from u8co_api.co_models_arc_cusaddr import CUSTOMER_ADDRESS_HELP, ArcCustomerAddressIn, ArcCustomerAddressOut
from u8co_api.co_models_arc_cusaddr_rows import (
    CUSTOMER_ADDRESS_ADD_HELP,
    CUSTOMER_ADDRESS_DELETE_HELP,
    ArcCustomerAddressAddIn,
    ArcCustomerAddressDeleteIn,
    ArcCustomerAddressRowsOut,
)
from u8co_api.co_models_arc_cusfields import CUSTOMER_FIELDS_HELP, ArcCustomerFieldsIn, ArcCustomerFieldsOut
from u8co_api.co_models_arc_cusinvoice import (
    CUSTOMER_INVOICE_COMPANY_ADD_HELP,
    CUSTOMER_INVOICE_COMPANY_DELETE_HELP,
    CUSTOMER_INVOICE_COMPANY_HELP,
    ArcCustomerInvoiceCompanyAddIn,
    ArcCustomerInvoiceCompanyDeleteIn,
    ArcCustomerInvoiceCompanyIn,
    ArcCustomerInvoiceCompanyOut,
)
from u8co_api.co_models_arc_pperson import CUSTOMER_PERSON_HELP, ArcCustomerPersonIn, ArcCustomerPersonOut
from u8co_api.co_models_gl import (
    GlCreateIn,
    GlKeyActIn,
    GlKeyIn,
    GlKeyOut,
    GlListIn,
    GlListOut,
    GlLoadOut,
    GlUpdateIn,
)
from u8co_api.co_models_gl_digest import GL_DIGEST_HELP, GlDigestIn, GlDigestOut  # 凭证摘要（事件源）
from u8co_api.co_models_gl_post import GL_POST_HELP, GlPostIn, GlPostOut
from u8co_api.co_models_gl_reverse import GL_REVERSE_HELP, GlReverseIn, GlReverseOut  # 红字冲销
from u8co_api.co_models_gl_unpost import GL_UNPOST_HELP, GlUnpostIn, GlUnpostOut  # 取消记账
from u8co_api.co_models_list import (
    CoStockIn,
    CoStockMovesIn,
    CoStockMovesOut,
    CoStockOut,
    CoVoucherListIn,
    CoVoucherListOut,
)
from u8co_api.co_models_sn_list import (  # 序列号状态、单据历史
    CoStockSerialHistoryIn,
    CoStockSerialHistoryOut,
    CoStockSerialsIn,
    CoStockSerialsOut,
)
from u8co_api.co_table import TAG_READ, CoRoute

TAG_GL = "总账凭证"
TAG_ARC = "基础档案"
TAG_STOCK = "现存量"



def _gl(op: str, out: type, summary: str, text: str, body: type = GlKeyActIn) -> CoRoute:
    words = op.title().replace("_", "")
    return CoRoute(
        f"/v1/co/gl/vouchers/{op}",
        f"/v1/gl/vouchers/{op}",
        body,
        out,
        summary,
        text,
        f"coGlVoucher{words}",
        f"co:gl/vouchers/{op}",
        TAG_GL,
    )


def _arc(op: str, pair: tuple[type, type], summary: str, text: str) -> CoRoute:
    return CoRoute(
        f"/v1/co/archives/{op}",
        f"/v1/archives/{op}",
        pair[0],
        pair[1],
        summary,
        text,
        f"coArchive{op.title()}",
        f"co:archives/{op}",
        TAG_ARC,
    )


def _customer(op: str, pair: tuple[type, type], summary: str, text: str) -> CoRoute:
    # 客户主数据的受控 SQL 写入：响应里值为 null 的键照样保留（before 为 null 表示改前为空）。
    return CoRoute(
        f"/v1/co/archives/{op}",
        f"/v1/archives/{op}",
        pair[0],
        pair[1],
        summary,
        text,
        "coArchive" + op.title().replace("_", ""),
        f"co:archives/{op}",
        TAG_ARC,
        keep_null=True,
    )


def _gl_key(first: str, rule: str) -> str:
    # 按凭证号（period、sign、no）定位的单张操作：一句话说明加状态前提。
    return f"{first}{rule}。"


_GL_ROUTES = (
    _gl("load", GlLoadOut, "读取总账凭证", "读取一张凭证的表头、状态和全部分录（含辅助核算和现金流量）。", GlKeyIn),
    _gl(
        "list",
        GlListOut,
        "总账凭证列表",
        "按期间范围列出凭证，可按类别、日期、制单人和状态过滤。",
        GlListIn,
    ),
    # 凭证摘要（桥 GlDigest，事件源）。
    _gl("digest", GlDigestOut, "总账凭证摘要", GL_DIGEST_HELP, GlDigestIn),
    _gl(
        "create",
        GlKeyOut,
        "新增总账凭证",
        "新增一张未审核的总账手工凭证，期间取 head.date 的月份。head.date 的年份必须等于登录日期的年份。",
        GlCreateIn,
    ),
    _gl(
        "update",
        GlKeyOut,
        "修改总账凭证",
        _gl_key("整张替换凭证的表头和分录，凭证号不变；", "只改未审核、未出纳签字、未作废、未记账的手工凭证"),
        GlUpdateIn,
    ),
    _gl("void", GlKeyOut, "作废总账凭证", _gl_key("作废一张凭证；", "只作废未审核、未签字、未记账的手工凭证")),
    _gl("unvoid", GlKeyOut, "取消作废", _gl_key("取消凭证的作废标志；", "只处理已作废的手工凭证")),
    _gl(
        "verify",
        GlKeyOut,
        "审核总账凭证",
        _gl_key("审核一张凭证；", "不能审核已作废或已审核的凭证，账套不允许制单人审核时本人制单 409"),
    ),
    _gl("unverify", GlKeyOut, "取消审核", _gl_key("取消凭证的审核；", "只处理已审核、未记账的凭证")),
    _gl("sign", GlKeyOut, "出纳签字", _gl_key("对凭证做出纳签字；", "只处理含现金或银行科目的凭证")),
    _gl("unsign", GlKeyOut, "取消出纳签字", _gl_key("取消凭证的出纳签字；", "只处理已签字、未记账的凭证")),
    _gl(
        "delete",
        GlKeyOut,
        "删除总账凭证",
        _gl_key("删除一张凭证，不重排凭证号；", "只删除已作废、未记账的手工凭证"),
    ),
    # 记账（桥 GlPost）。
    _gl("post", GlPostOut, "记账", GL_POST_HELP, GlPostIn),
    # 取消记账（桥 GlUnpost，测试账套）。
    _gl("unpost", GlUnpostOut, "取消记账", GL_UNPOST_HELP, GlUnpostIn),
    # 红字冲销（桥 GlReverse）。
    _gl("reverse", GlReverseOut, "红字冲销总账凭证", GL_REVERSE_HELP, GlReverseIn),
)

_ARC_ROUTES = (
    _arc(
        "get",
        (ArcGetIn, ArcGetOut),
        "读取档案",
        "按编码读取一条档案；可写档案按 EAI 标签名返回，只读档案按表列名返回。",
    ),
    _arc(
        "list",
        (ArcListIn, ArcListOut),
        "档案列表",
        "按编码排序分页列出档案，可按编码前缀、名称和 changed_since 过滤；operator、role、aa_bank 只有账套主管能读。",
    ),
    _arc(
        "create",
        (ArcCreateIn, ArcWriteOut),
        "新增档案",
        "新增一条档案：多数经 U8 EAI，项目和收付款协议走受控 SQL；各档案的必填项见档案页。",
    ),
    _arc(
        "update",
        (ArcUpdateIn, ArcWriteOut),
        "修改档案",
        "修改档案，只改 fields 里列出的标签，不能改编码；固定资产卡片只能改名称、规格、存放地点、保管人。",
    ),
    _arc(
        "delete",
        (ArcKeyIn, ArcWriteOut),
        "删除档案",
        "删除一条档案；已被单据或其他档案引用的不能删除，固定资产卡片只撤销本期新增的卡片。",
    ),
    _customer(
        "customer_person",
        (ArcCustomerPersonIn, ArcCustomerPersonOut),
        "修改客户专管业务员",
        CUSTOMER_PERSON_HELP,
    ),
    _customer(
        "customer_fields",
        (ArcCustomerFieldsIn, ArcCustomerFieldsOut),
        "修改客户档案白名单列",
        CUSTOMER_FIELDS_HELP,
    ),
    _customer(
        "customer_address",
        (ArcCustomerAddressIn, ArcCustomerAddressOut),
        "修改客户收货地址",
        CUSTOMER_ADDRESS_HELP,
    ),
    _customer(
        "customer_address_add",
        (ArcCustomerAddressAddIn, ArcCustomerAddressRowsOut),
        "新增客户收货地址",
        CUSTOMER_ADDRESS_ADD_HELP,
    ),
    _customer(
        "customer_address_delete",
        (ArcCustomerAddressDeleteIn, ArcCustomerAddressRowsOut),
        "删除客户收货地址",
        CUSTOMER_ADDRESS_DELETE_HELP,
    ),
    _customer(
        "customer_invoice_company_add",
        (ArcCustomerInvoiceCompanyAddIn, ArcCustomerInvoiceCompanyOut),
        "新增客户开票单位",
        CUSTOMER_INVOICE_COMPANY_ADD_HELP,
    ),
    _customer(
        "customer_invoice_company_delete",
        (ArcCustomerInvoiceCompanyDeleteIn, ArcCustomerInvoiceCompanyOut),
        "删除客户开票单位",
        CUSTOMER_INVOICE_COMPANY_DELETE_HELP,
    ),
    _customer(
        "customer_invoice_company",
        (ArcCustomerInvoiceCompanyIn, ArcCustomerInvoiceCompanyOut),
        "设置客户默认开票单位",
        CUSTOMER_INVOICE_COMPANY_HELP,
    ),
)

_LIST_ROUTES = (
    CoRoute(
        "/v1/co/vouchers/list",
        "/v1/vouchers/list",
        CoVoucherListIn,
        CoVoucherListOut,
        "单据列表",
        "按主键列出某类单据的表头，可过滤、增量（changed_since）并续读（after）；keys_only 只返回 id、code、ufts。",
        "coVoucherList",
        "co:vouchers/list",
        TAG_READ,
    ),
    CoRoute(
        "/v1/co/stock/current",
        "/v1/stock/current",
        CoStockIn,
        CoStockOut,
        "现存量",
        "列出现存量，可按仓库、存货、批号过滤，可按 changed_since 增量读取。",
        "coStockCurrent",
        "co:stock/current",
        TAG_STOCK,
    ),
    CoRoute(
        "/v1/co/stock/position_moves",
        "/v1/stock/position_moves",
        CoStockMovesIn,
        CoStockMovesOut,
        "货位流水",
        "列出货位收发记录，可按仓库、货位、存货、批号、来源单据、日期过滤，可按 changed_since 增量读取。",
        "coStockPositionMoves",
        "co:stock/position_moves",
        TAG_STOCK,
    ),
    CoRoute(
        "/v1/co/stock/serials",
        "/v1/stock/serials",
        CoStockSerialsIn,
        CoStockSerialsOut,
        "序列号状态",
        "列出序列号的当前状态，可按序列号（整串或前缀）、存货、仓库、货位、批号、状态过滤。",
        "coStockSerials",
        "co:stock/serials",
        TAG_STOCK,
    ),
    CoRoute(
        "/v1/co/stock/serial_history",
        "/v1/stock/serial_history",
        CoStockSerialHistoryIn,
        CoStockSerialHistoryOut,
        "序列号单据历史",
        "列出一个序列号经过的单据。",
        "coStockSerialHistory",
        "co:stock/serial_history",
        TAG_STOCK,
    ),
)

GL_ARC_ROUTES = _GL_ROUTES + _ARC_ROUTES + _LIST_ROUTES
