"""只读例外 type=workflow 的可开放 (op, 单据类型)，与桥 ReadOnlyWorkflowOps 同一份内容。

审批流只开放审批人自己的两步：approve（同意）与 disagree（不同意）；submit、withdraw、return、abandon、resubmit
不能开放（配置里写了让进程起不来）。单据类型只能是四张质量单据（WORKFLOW_VOUCHERS），配置必须写 voucher，
一项一对。放行要求路径恰为 workflow/<op>、请求体 type 等于规则的 voucher（区分大小写）、写入分类是
(voucher, workflow)。只有当前审批人能操作由 U8 自己保证，这里不另查。callers 行与 operators 行都可以用。
"""

from __future__ import annotations

from u8co_api.write_class import classify

WORKFLOW_OPS = ("approve", "disagree")
WORKFLOW_VOUCHERS = ("qm_incoming_check", "qm_product_check", "qm_incoming_reject", "qm_product_reject")
_PREFIX = "co:workflow/"
_CLASS_OP = "workflow"


def workflow_voucher(where: str, op: str, item: dict) -> str:
    """配置项 voucher：必须给出，且是四张质量单据之一。无效时让进程起不来。"""
    if "voucher" not in item:
        raise SystemExit(f"{where}.voucher 在 type=workflow 时必须给出")
    voucher = item["voucher"]
    if not isinstance(voucher, str) or voucher not in WORKFLOW_VOUCHERS:
        raise SystemExit(f"{where}.voucher 在 type=workflow 的 op={op} 时只能是 {'、'.join(WORKFLOW_VOUCHERS)}")
    return voucher


def workflow_covers(op: str, voucher: str | None, action: str, payload: dict) -> bool:
    """路径恰为 workflow/<op>、op 与单据类型都可开放、请求体 type 等于规则的单据类型才放行。"""
    if op not in WORKFLOW_OPS or voucher not in WORKFLOW_VOUCHERS or action != _PREFIX + op:
        return False
    info = classify(action, payload)
    return info is not None and info.type == voucher and info.op == _CLASS_OP
