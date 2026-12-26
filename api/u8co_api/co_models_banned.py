"""修改、参照生单的表头表体禁用字段名单（与桥 Json.Blocked 一致）。"""

from __future__ import annotations

# 与桥 Json.Blocked 一致：公共保留名，再加该单据的主键、单号、审核人和审核日期。
_LISTED = frozenset(
    {
        "id", "autoid", "poid", "dlid", "isosid", "idlsid", "iposid", "cbsysbarcode", "code", "editprop", "ufts",
        "maker", "cmaker", "verifier", "cverifier", "chandler", "cscloser", "ifhquantity", "ikpquantity",
        "foutquantity"
    }
)


def _ban(*extra: str) -> frozenset[str]:
    return _LISTED | {item.lower() for item in extra}


BANNED = {
    "sale_order": _ban("ID", "cSOCode", "cVerifier", "dverifydate"),
    "sale_quote": _ban("ID", "cCode", "cVerifier", "dverifydate"),
    "purchase_order": _ban("POID", "cPOID", "cVerifier", "cAuditDate"),
    "other_in": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    "other_out": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    "transfer": _ban("ID", "cTVCode", "cVerifyPerson", "dVerifyDate"),
    # 形态转换单、调拨申请单、盘点单、期初结存单。
    "shape_change": _ban("ID", "cAVCode", "cVerifyPerson", "dVerifyDate"),
    "transfer_request": _ban("ID", "cTVCode", "cVerifyPerson", "dVerifyDate"),
    "stock_check": _ban("ID", "cCVCode", "cAccounter", "dveridate"),
    "stock_opening": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    # 领料申请单（主键、单号、审核人、审核日期）。
    "material_app": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    # 货位调整单（主键、单号、审核人、审核日期）。
    "position_adjust": _ban("Id", "cVouchCode", "chandler", "dVeriDate"),
    # 不合格品记录单（主键、单号、审核人、审核日期）；处理单同表，见文件末尾。
    "scrap_record": _ban("Id", "cSpCode", "cVerifyPerson", "dVerifyDate"),
    # 限额领料单（主键、单号；关闭人走 vouchers/close，表头没有审核人）。
    "limit_issue": _ban("ID", "cVouchCode", "cCloser", "intMaxCode"),
    "dispatch": _ban("DLID", "cDLCode", "cVerifier", "dverifydate"),
    "sale_out": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    "purchase_in": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    "sale_invoice": _ban("SBVID", "cSBVCode", "cChecker", "dverifydate"),
    "material_out": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    "product_in": _ban("ID", "cCode", "cHandler", "dVeriDate"),
    # 采购发票的表头走 co_gen_purchase 的白名单，这里只管明细；cPBVCode 不能进禁用名单。
    "purchase_invoice": _ban("PBVID", "cVerifier", "cAuditDate"),
    "arrival": _ban("ID", "cCode", "cverifier", "cAuditDate"),
    # 采购退货单，表头另走到货单白名单（co_gen_purchase.check_return）。
    "purchase_return": _ban("ID", "cCode", "cverifier", "cAuditDate"),
    # 退货单，表头表体另走 check_sale_return 白名单。
    "sale_return": _ban("DLID", "cDLCode", "cVerifier", "dverifydate"),
    # 供应商存货调价单。
    "vendor_price_adjust": _ban("id", "ccode", "cverifier", "dverifydate"),
    # 请购单。
    "purchase_requisition": _ban("ID", "cCode", "cVerifier", "cAuditDate"),
    # 应收应付修改。与桥 Json.Blocked 一致（Kinds 的主键、单号、审核人、审核日期）。
    "ar_receipt": _ban("iID", "cVouchID", "cCheckMan", "dverifydate"),
    "ap_payment": _ban("iID", "cVouchID", "cCheckMan", "dverifydate"),
    "ar_bill": _ban("Auto_ID", "cVouchID", "cCheckMan", "dverifydate"),
    "ap_bill": _ban("Auto_ID", "cVouchID", "cCheckMan", "dverifydate"),
    # 供应商退款、客户退款（Ap_CloseBill，同收付款单）。
    "ap_refund": _ban("iID", "cVouchID", "cCheckMan", "dverifydate"),
    "ar_refund": _ban("iID", "cVouchID", "cCheckMan", "dverifydate"),
}
# 组装单、拆卸单同形态转换单（同表 AssemVouch）；到货拒收单同采购退货单（同表 PU_ArrivalVouch）。
BANNED.update(assembly=BANNED["shape_change"], disassembly=BANNED["shape_change"], arrival_reject=BANNED["arrival"])
BANNED["scrap_disposal"] = BANNED["scrap_record"]
