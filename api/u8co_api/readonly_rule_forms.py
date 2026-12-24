"""只读例外的原有写法（type、op、voucher、archives）→ 写操作编号。写法一直有效，只收这里列出的组合；新开放的操作一律用 open 写编号。

一行一个 op：kinds 是 voucher（type=archives 时是 archives）可写的值 → 编号里的写法；templates 是该 op 的编号模板。
合并制单：sale_invoice 对应单一与混合两种编号，ar_bill 只对应混合的（应收单单独制单不放行），其余只对应单一的。
审核与弃审一起开放；generate 只认一种来源，generate_return 是参照退货单；发票的应收 / 应付审核与弃审各自开放。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import get_args

from u8co_api.co_models_arap import INVOICE_TYPES
from u8co_api.co_models_wf import WfType

ARCHIVES = "archives"
VOUCHERS = "vouchers"
WORKFLOW = "workflow"
ARAP = "arap"
_CUSTOMER_OPS = (
    "customer_person",
    "customer_fields",
    "customer_address",
    "customer_address_add",
    "customer_address_delete",
    "customer_invoice_company_add",
    "customer_invoice_company_delete",
    "customer_invoice_company",
)
_QM: tuple[str, ...] = get_args(WfType)
_INVOICES = tuple(sorted(INVOICE_TYPES, reverse=True))
# 应收单与销售发票合并制单（及取消）：发票单独也可以，应收单只能合并。
_WITH_BILL = {"sale_invoice": ("sale_invoice", "sale_invoice+mixed"), "ar_bill": ("ar_bill+mixed",)}


@dataclass(frozen=True)
class RuleForm:
    kinds: dict[str, tuple[str, ...]]
    templates: tuple[str, ...]
    # 单据类型固定，voucher 可省。
    fixed: bool = False

    def ids(self, kinds: tuple[str, ...]) -> tuple[str, ...]:
        return tuple(text.format(part) for text in self.templates for kind in kinds for part in self.kinds[kind])


def _form(kinds: tuple[str, ...], *templates: str, fixed: bool = False) -> RuleForm:
    return RuleForm({kind: (kind,) for kind in kinds}, templates, fixed)


_VOUCHER_FORMS = {
    "head_fix": _form(("dispatch",), "vouchers/head_fix:{}", fixed=True),
    "so_defines": _form(("sale_order",), "vouchers/so_defines:{}", fixed=True),
    "tax_fix": _form(("sale_invoice",), "vouchers/tax_fix:{}", fixed=True),
    "create": _form(("sale_order", "other_out", "purchase_order", "ar_bill"), "vouchers/create:{}"),
    "update": _form(("sale_order", "dispatch", "sale_out", "sale_invoice", "purchase_in"), "vouchers/update:{}"),
    "close": _form(("sale_order",), "vouchers/close#close:{}"),
    "verify": _form(
        (
            "sale_order", "dispatch", "sale_invoice", "sale_out", "other_out",
            "purchase_order", "purchase_in", "purchase_invoice", "ar_bill",
        ),
        "vouchers/verify#verify:{}",
        "vouchers/verify#unverify:{}",
    ),
    "arap_verify": _form(_INVOICES, "vouchers/verify#arap_verify:{}"),
    "arap_unverify": _form(_INVOICES, "vouchers/verify#arap_unverify:{}"),
    "generate": RuleForm(
        {
            "dispatch": ("dispatch<-sale_order",),
            "sale_invoice": ("sale_invoice<-dispatch",),
            "sale_out": ("sale_out<-dispatch",),
            "purchase_in": ("purchase_in<-purchase_order",),
            "purchase_invoice": ("purchase_invoice<-purchase_in",),
        },
        ("vouchers/generate:{}",),
    ),
    "generate_return": RuleForm({"sale_out": ("sale_out<-sale_return",)}, ("vouchers/generate:{}",)),
    "delete": _form(
        (
            "sale_order", "dispatch", "sale_out", "sale_invoice",
            "purchase_order", "purchase_in", "purchase_invoice", "ar_bill",
        ),
        "vouchers/delete:{}",
    ),
    "change": _form(("sale_order", "dispatch", "purchase_order"), "vouchers/change:{}"),
}
_ARAP_FORMS = {
    "writeoff": _form(("ar_receipt", "ap_payment"), "arap/writeoff:{}"),
    "voucher": RuleForm(
        {
            "sale_invoice": _WITH_BILL["sale_invoice"],
            "ar_receipt": ("ar_receipt",),
            "purchase_invoice": ("purchase_invoice",),
            "ap_payment": ("ap_payment",),
            "ar_bill": _WITH_BILL["ar_bill"],
        },
        ("arap/voucher:{}",),
    ),
    # 只有应收侧的取消核销。
    "writeoff_cancel": RuleForm({"ar_receipt": ("AR",)}, ("arap/writeoff/cancel:{}",)),
    "voucher_redo": _form(("sale_invoice",), "arap/voucher/redo:{}"),
    "voucher_delete": RuleForm(
        {
            "sale_invoice": _WITH_BILL["sale_invoice"],
            "purchase_invoice": ("purchase_invoice",),
            "ar_bill": _WITH_BILL["ar_bill"],
        },
        ("arap/voucher/delete:{}",),
    ),
}
# type → op → 写法。没有 kinds 的是客户主数据专用写入：不带 archives，编号就是路由。
FORMS: dict[str, dict[str, RuleForm]] = {
    ARCHIVES: {
        **{op: RuleForm({}, (f"archives/{op}",)) for op in _CUSTOMER_OPS},
        "create": _form(("customer", "district_class", "inventory"), "archives/create:{}"),
        "delete": _form(("district_class",), "archives/delete:{}"),
    },
    VOUCHERS: _VOUCHER_FORMS,
    WORKFLOW: {op: _form(_QM, f"workflow/{op}:{{}}") for op in ("approve", "disagree")},
    ARAP: _ARAP_FORMS,
}


def ids_of(type_: str, op: str, kinds: tuple[str, ...]) -> tuple[str, ...]:
    """kinds 为空时：客户主数据专用写入是路由本身，单据类型固定的取那一种。"""
    form = FORMS[type_][op]
    if not form.kinds:
        return form.templates
    return form.ids(kinds or tuple(form.kinds))
