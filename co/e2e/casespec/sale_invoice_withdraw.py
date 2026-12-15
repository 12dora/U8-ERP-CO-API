"""撤回销售发票（调用方的「撤回发票」：弃复 → 删除；应收已审核的发票拒绝）。

sale-invoice-withdraw：沿用 ar-invoice-audit 的挑单 arv_inv（同一个 src 标签，几条用例不同时跑）生成 1 个数量的销售发票
  → 复核 → 删除 409（已复核）→ 应收审核 → 删除 409（应收已审核，撤回被拒）→ 应收弃审 → 弃复 → 删除
  （复核后又弃复、已复核开票数量没有退回时删除 409，发票留给快照还原，同 ar-invoice-audit）。
  发票 id 记在 bag 的 aud_inv，中途失败时沿用 ar-invoice-audit 的补偿（尽力应收弃审、弃复）。
sale-invoice-delete-ar-reject：挑一张应收已审核的发票（sale_invoice_ar，同 sale-invoice-unverify-reject）直接删除：
  409 state_mismatch（桥在调用 U8 之前拒绝，不动单据）；启用审批流的发票是 409 workflow_enabled。

只读例外 delete + sale_invoice 的放行与拒绝在桥自检（ReadOnlyVoucherOpsSelfTest）和 API 测试里核对；回归通道的账套可写。
"""

from __future__ import annotations

from co.e2e.casespec.arap_verify import ar_audit_compensate
from co.e2e.casespec.assertutil import EITHER
from co.e2e.casespec.model import CaseSpec, Step, apply_step, call, call_from, keep_step

_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_KIND = (("type", "sale_invoice"), ("id", "$id"))
_SRC = "bag:aud_inv"
_REFUSED = (409, "state_mismatch")


def _verify(action: str, checks: tuple = ()) -> Step:
    return call_from(_VERIFY, _KIND + (("action", action),), _SRC, checks)


def _withdraw_case() -> CaseSpec:
    steps = (
        apply_step("/v1/vouchers/generate", "arv_inv_gen", "need", (("type", "sale_invoice"), ("code", "$nonempty"))),
        keep_step("aud_inv"),
        _verify("verify"),
        call_from(_DELETE, _KIND, _SRC, (), _REFUSED),
        _verify("arap_verify", (("state.arap_verified", "true"),)),
        call_from(_DELETE, _KIND, _SRC, (), _REFUSED),
        _verify("arap_unverify", (("state.arap_verified", "false"),)),
        _verify("unverify"),
        call_from(_DELETE, _KIND, _SRC, (("deleted", "true"),), (EITHER, "200|409:state_mismatch")),
    )
    title = "撤回销售发票：已复核、应收已审核时删除 409；应收弃审、弃复后删除（有残留时删除 409）"
    needs = ("arv_inv", "arv_inv_line")
    tags = frozenset(("src:dispatch:arv_inv",))
    return CaseSpec("sale-invoice-withdraw", title, needs, steps, True, routes=(_VERIFY, _DELETE), tags=tags)


def _ar_reject_case() -> CaseSpec:
    step = call(_DELETE, _KIND, (), EITHER, "409:state_mismatch|409:workflow_enabled")
    title = "应收已审核的销售发票不能删除：409"
    return CaseSpec("sale-invoice-delete-ar-reject", title, ("sale_invoice_ar",), (step,), True)


SIW_CLEANUP = {"sale-invoice-withdraw": ar_audit_compensate}


def siw_cases() -> list[CaseSpec]:
    return [_withdraw_case(), _ar_reject_case()]
