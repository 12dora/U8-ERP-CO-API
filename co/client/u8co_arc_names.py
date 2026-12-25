"""档案名单：能读、能写、能改、能删的档案，以及各档案编码的最大长度。"""

from __future__ import annotations

import re

from co.client.u8co_fa_write import (  # 固定资产卡片、设备台账
    EQ_ARCHIVE,
    EQ_CODE_LIMIT,
    FA_DELETE_ARCHIVES,
    FA_UPDATE_ARCHIVES,
    FA_WRITE_ARCHIVES,
)
from co.client.u8co_partner import PARTNER_ARCHIVES, PARTNER_CODE_LIMIT, PARTNER_WRITE_ARCHIVES  # 客户、供应商子档案

ARCHIVES = (
    "customer", "vendor", "inventory", "department", "person", "warehouse",
    "customer_class", "vendor_class", "inventory_class",
)
# 读取列表（READ_ARCHIVES 的一部分）：只有 trade_class、customer_address、customer_invoice_company 只能 arc-get、arc-list；
# 其余（货位、收发类别、采购 / 销售类型、地区分类、费用项目、银行档案、自定义项、客户存货对照、收付款协议）也可写，见 WRITE_ARCHIVES。
# 两列主键的（PAIR_ARCHIVES）编码写成 <第一段>:<第二段>（供应商存货对照再加 :<供应类型>）；project 的编码写成 <项目大类>:<项目编码>。
RO6_ARCHIVES = (
    "position", "rd_style", "purchase_type", "sale_type", "district_class", "trade_class", "expense_item", "aa_bank",
    "customer_address", "user_define", "customer_inventory", "vendor_inventory", "pay_agreement", "customer_invoice_company",
)
# 发运方式、付款条件可新增、修改、删除；单据类型与收发类别对照、存货货位对照只能新增、删除；仓库存货对照只读。
# 对照表没有名称：单据类型与收发类别对照的编码是单据业务类型，另两类是 <仓库编码>:<存货编码>、<存货编码>:<货位编码>，
# 这两类段内的冒号写成 \:、反斜杠写成 \\。
_CONTRAST_EDIT = ("shipping_choice", "pay_condition")
_CONTRAST_ADD = ("voucher_rd_style", "inventory_position")
CONTRAST_ARCHIVES = (*_CONTRAST_EDIT, *_CONTRAST_ADD, "warehouse_inventory")
PAIR_ARCHIVES = (
    "customer_address", "user_define", "customer_inventory", "vendor_inventory", "customer_invoice_company", *PARTNER_ARCHIVES,
    "warehouse_inventory", "inventory_position",
)
# 供应商存货对照的编码是三段，最后一段是一位供应类型。
_SUPPLY_CODE = re.compile(r"[^:]+:.+:[123]", re.DOTALL)


def pair_form_error(archive: str, code: str) -> str:
    """多段编码的档案写法不对时返回应写成的样子，否则空串。各段长度在 API 和桥校验。"""
    if archive == "vendor_inventory":
        return "" if _SUPPLY_CODE.fullmatch(code) else "<供应商编码>:<存货编码>:<供应类型>（供应类型 1、2、3）"
    return "<第一段>:<第二段>" if archive in PAIR_ARCHIVES and ":" not in code else ""


# 汇率：编码 <币种>:<年度>:<期间>[:<日>]，arc-get 也收 <币种>:<yyyy-mm-dd>；arc-list 可按 currency、fiscal_year 过滤。
# 可写：fields 收 rate（记账汇率或浮动汇率）、adjust_rate（调整汇率），细的校验在 API 和桥。
EXCH_ARCHIVE = "exchange_rate"
# 固定资产卡片：编码是卡片编号（最长 20）；arc-list 可按 type_code（含下级类别）、dept_code、include_disposed 过滤。
FA_ARCHIVE = "fa_card"
# U8 操作员、角色：编码最长 20，只列本账套有授权的，只有账套主管能读。
UA_ARCHIVES = ("operator", "role")
# 原因码：走 EAI，可新增、修改、删除，get、list 按 EAI 标签返回；fields 收 name、Reasontype（新增必填）、ReasonMemo。
REASON_ARCHIVE = "reason"
READ_ARCHIVES = (
    *ARCHIVES,
    REASON_ARCHIVE,
    "account", "unit", "unit_group", "settle_style", "voucher_sign", "currency", "bank", "project", "project_category",
    EXCH_ARCHIVE,
    FA_ARCHIVE,
    *UA_ARCHIVES,
    *RO6_ARCHIVES, *PARTNER_ARCHIVES, *CONTRAST_ARCHIVES,
    EQ_ARCHIVE,
    "batch_property",  # 批次档案，只能修改批次属性，编码 <存货编码>:<批号>[:<自由项>…]
)
# 编码（含 after、code_prefix）的最大长度，其余 60。细的校验（每类长度、两段各自长度）在 API 和桥。
_CODE_LIMIT = {
    "project": 63, "project_category": 25, "customer_address": 51, "user_define": 411, "customer_inventory": 81, "vendor_inventory": 83, EXCH_ARCHIVE: 27,
    FA_ARCHIVE: 20, "customer_invoice_company": 41, "pay_agreement": 10,
    "shipping_choice": 2, "pay_condition": 3, "voucher_rd_style": 4, "warehouse_inventory": 141, "inventory_position": 161,
    "operator": 20, "role": 20, **PARTNER_CODE_LIMIT, EQ_ARCHIVE: EQ_CODE_LIMIT, "batch_property": 771,
}
# 开户银行可新增、修改、删除；项目走受控 SQL，可新增、修改，没有被引用的项目可以删除。
# 货位、计量单位、自定义项档案、客户和供应商存货对照走 EAI 新增、删除（两列主键的不收 template）；
# 前两类 EAI 修改，其余 U8 的 EAI 不提供修改，由桥用受控 SQL 改非主键列（自定义项只改 alias、barcode，存货对照不改编码各段）。
# 供应商存货对照的删除也由桥用受控 SQL 只删编码指定的一条（U8 的 EAI 会连同别的供应类型一起删）。
EAI_ITEM_ARCHIVES = ("position", "unit", "user_define", "customer_inventory", "vendor_inventory")
# 收付款协议：受控 SQL 新增、修改、删除，fields 的标签是表列名（cName 必填）。
SA_WRITE_ARCHIVES = ("pay_agreement",)
# 之后又走 EAI、可新增、修改、删除的七类。
EAI_CLASS_ARCHIVES = ("unit_group", "settle_style", "rd_style", "purchase_type", "sale_type", "district_class", "aa_bank", "expense_item")
# 币种（fields 的 code 是币种符号）、凭证类别（新增要 type_name，修改只收 type_name）。会计科目仍只读。
GL_ARCHIVES = ("currency", "voucher_sign")
# 新增走 EAI、修改删除由桥直接改表的几类：币种、凭证类别，子档案，汇率。
_SQL_ARCHIVES = (*GL_ARCHIVES, *PARTNER_WRITE_ARCHIVES, EXCH_ARCHIVE, *SA_WRITE_ARCHIVES)
_WRITABLE = (
    *ARCHIVES, "bank", "project", "project_category", *EAI_ITEM_ARCHIVES, *EAI_CLASS_ARCHIVES, *_CONTRAST_EDIT, *_SQL_ARCHIVES, REASON_ARCHIVE,
)
WRITE_ARCHIVES = (*_WRITABLE, *_CONTRAST_ADD, *FA_WRITE_ARCHIVES)
UPDATE_ARCHIVES = (*_WRITABLE, "batch_property", *FA_UPDATE_ARCHIVES)
DELETE_ARCHIVES = (*_WRITABLE, *_CONTRAST_ADD, *FA_DELETE_ARCHIVES)
