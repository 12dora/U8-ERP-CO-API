"""客户、供应商的子档案（桥 ArcPartner）：银行账户、联系人的编码格式、说明文字和 fields 校验。

编码是两段 <客户或供应商编码>:<银行账号或联系人编码>（桥 ArcPair），一次只写一行，不整批替换同一客户的其他行。
fields 用桥的固定标签表（ArcPartner），不是 RsXml；库里的状态（默认账户、编码占用、引用）由桥查。
"""

from __future__ import annotations

import datetime as dt
from typing import Any

CUSTOMER_BANK = "customer_bank"
VENDOR_BANK = "vendor_bank"
CUSTOMER_CONTACT = "customer_contact"
VENDOR_CONTACT = "vendor_contact"
PARTNER_ARCHIVES = (CUSTOMER_BANK, VENDOR_BANK, CUSTOMER_CONTACT, VENDOR_CONTACT)
# 两段的最大长度（CustomerBank.cAccountNum nvarchar(50)、Crm_Contact.cContactCode nvarchar(30)）和写法。
PARTNER_PAIR = {
    CUSTOMER_BANK: (20, 50, "<客户编码>:<银行账号>"),
    VENDOR_BANK: (20, 50, "<供应商编码>:<银行账号>"),
    CUSTOMER_CONTACT: (20, 30, "<客户编码>:<联系人编码>"),
    VENDOR_CONTACT: (20, 30, "<供应商编码>:<联系人编码>"),
}
PARTNER_CODE_MAX = {name: first + 1 + second for name, (first, second, _) in PARTNER_PAIR.items()}
# 银行账户表没有 rowversion，列表不支持 changed_since；联系人表有 ufts。
PARTNER_NO_UFTS = frozenset({CUSTOMER_BANK, VENDOR_BANK})
# 客户、供应商联系人新增时 U8 自己编号，编码写成 "<客户或供应商编码>:"（第二段留空，桥 ArcPair.OpenSecond）。
PARTNER_OPEN = frozenset({CUSTOMER_CONTACT, VENDOR_CONTACT})
_BANKS = frozenset({CUSTOMER_BANK, VENDOR_BANK})
# 银行账户的标签和最大长度（桥 ArcPartnerBank.Limits）；default 是布尔。
_BANK_TEXT = {
    "branch": 100,
    "bank_code": 5,
    "account_name": 60,
    "province": 20,
    "city": 20,
    "cbb_dep_id": 60,
    "branch_id": 60,
    "branch_id_sec": 5,
}
_BANK_TAGS = frozenset({*_BANK_TEXT, "default"})
# 客户联系人的文字标签和最大长度（Crm_Contact 的列宽，桥 ArcPartnerContactMap.Limits）。
_CONTACT_TEXT = {
    "name": 50,
    "title": 20,
    "native": 30,
    "position": 255,
    "direct_leader": 30,
    "mobile": 100,
    "office_phone": 100,
    "family_phone": 100,
    "bp": 20,
    "email": 255,
    "web": 50,
    "work_address": 150,
    "postcode": 20,
    "family_member": 100,
    "family_address": 150,
    "favorite": 255,
    "charge_person": 20,
    "memo": 240,
    **{f"self_define{i}": 20 for i in range(1, 4)},
    **{f"self_define{i}": 60 for i in range(4, 7)},
    **{f"self_define{i}": 120 for i in range(7, 11)},
}
_CONTACT_TAGS = frozenset({*_CONTACT_TEXT, "sex", "marriage", "birthday", "be_main_linker"})
# 供应商联系人不开放职务、个人爱好（表里是编号，桥 ArcPartnerContactMap.VendorPairs）。
_VENDOR_CONTACT_TAGS = _CONTACT_TAGS - {"position", "favorite"}
_SEX = ("男", "女", "不详")
_MARRIAGE = ("已婚", "未婚", "离异", "不详")
_FLAG = (True, False, 0, 1, "0", "1")


def is_partner(archive: str) -> bool:
    return archive in PARTNER_PAIR


def check_partner_write(archive: str, code: str, fields: dict[str, Any], creating: bool) -> None:
    """标签必须在该档案的固定标签表里；银行账户新增必须给 branch；联系人新增必须给 name。

    与桥 ArcPartnerBank / ArcPartnerContactMap 一致。
    """
    if archive not in PARTNER_PAIR:
        return
    if archive in PARTNER_OPEN:
        _check_open_code(code, creating)
    bank = archive in _BANKS
    allowed = _BANK_TAGS if bank else _VENDOR_CONTACT_TAGS if archive == VENDOR_CONTACT else _CONTACT_TAGS
    lowered = {tag.lower(): value for tag, value in fields.items()}
    unknown = sorted(tag for tag in lowered if tag not in allowed)
    if unknown:
        raise ValueError(f"档案 {archive} 不认识字段 " + ", ".join(unknown))
    if bank:
        _check_bank(lowered, creating)
    else:
        _check_contact(lowered, creating)


def _check_open_code(code: str, creating: bool) -> None:
    empty = code.endswith(":")
    if creating and not empty:
        raise ValueError("联系人编码由 U8 自动编号：新增时 code 写成 <客户或供应商编码>:（冒号后留空）")
    if not creating and empty:
        raise ValueError("code 必须写成 <客户或供应商编码>:<联系人编码>")


def _text(tag: str, value: Any, limit: int, required: bool) -> None:
    if not isinstance(value, str) or len(value) > limit or (required and not value.strip()):
        tail = "且不能全是空白" if required else ""
        raise ValueError(f"字段 {tag} 必须是不超过 {limit} 个字符的文字{tail}")


def _check_bank(fields: dict[str, Any], creating: bool) -> None:
    if creating and "branch" not in fields:
        raise ValueError("新增银行账户必须给 branch（开户银行）")
    for tag, value in fields.items():
        if tag == "default":
            if value not in _FLAG:
                raise ValueError("default 必须是布尔或 0 / 1")
            continue
        _text(tag, value, _BANK_TEXT[tag], tag == "branch")


def _check_contact(fields: dict[str, Any], creating: bool) -> None:
    if creating and "name" not in fields:
        raise ValueError("新增联系人必须给 name")
    for tag, value in fields.items():
        if tag == "sex" and value not in _SEX:
            raise ValueError("sex 只能是 " + "、".join(_SEX))
        if tag == "marriage" and value not in _MARRIAGE:
            raise ValueError("marriage 只能是 " + "、".join(_MARRIAGE))
        if tag == "be_main_linker" and value not in _FLAG:
            raise ValueError("be_main_linker 必须是布尔或 0 / 1")
        if tag == "birthday" and not _is_date(value):
            raise ValueError("birthday 必须是 yyyy-mm-dd")
        if tag in _CONTACT_TEXT:
            _text(tag, value, _CONTACT_TEXT[tag], tag == "name")
        if tag == "name" and isinstance(value, str) and value.strip() != value:
            raise ValueError("name 前后不能有空格")


def _is_date(value: Any) -> bool:
    if not isinstance(value, str) or len(value) != 10:
        return False
    try:
        dt.date.fromisoformat(value)
    except ValueError:
        return False
    return True
