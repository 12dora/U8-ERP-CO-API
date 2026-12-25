"""收款单凭证重做的拒绝 `arap-voucher-redo-receipt`：现金、银行结算的收付款单不支持原号重做。

挑单的空闲客户（ar_master，同收款单往返用例）新建一张收款单（银行科目结算）→ 审核 → 制单（借银行、贷应收）→
预演和正式重做都是 409「现金或银行结算…不支持原号重做」，凭证不变 → 取消制单、弃审、删除清理。第一步 arap_ctl：账套没有应收受控
科目时 N/A；挑不到客户、银行科目、结算方式，或现金流量项目推不出时 N/A。

步骤 kind 为 "custom"，sql_name 是操作名（VOUCHER_REDO_RECEIPT_OPS 并入 ops_run）；SQL 在 arap_voucher_redo_sql。
"""

from __future__ import annotations

from co.e2e.casespec.arap_ctl import ctl_step_for
from co.e2e.casespec.arap_gen_bodies import ar_receipt_body
from co.e2e.casespec.arap_voucher_income_sql import left_sql
from co.e2e.casespec.arap_voucher_redo import _CREATE, _DELETE, _DIGEST, _DROP, _REDO, _VERIFY, _VOUCHER, _redo_body
from co.e2e.casespec.arap_voucher_redo_sql import key_sql, totals_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run

_KIND = "ar_receipt"
_NEED = "ar_master"
_REFUSED = "不支持原号重做"
_FLOW_TEXT = "现金流量项目无法按数据来源唯一确定"


def _receipt(run: _Run) -> int:
    doc = run.made(_CREATE, ar_receipt_body(run.env), "新建收款单")
    run.drop(_KIND, doc)
    run.unverify(_KIND, doc)  # 先登记：审核报错但 U8 已提交时，清理照样弃审
    run.ok(_VERIFY, {"type": _KIND, "id": doc, "action": "verify"}, "审核收款单")
    return doc


def _make(run: _Run, doc: int) -> str:
    status, made = run.send(_VOUCHER, {"flag": "AR", "type": _KIND, "id": doc})
    if status == 409 and _FLOW_TEXT in str(made.get("message") or ""):
        raise _NotApplicable("账套的现金流量数据来源推不出收款单往来分录的项目")
    pz = str(made.get("pz_id") or "")
    if status != 200 or not pz.startswith("AR"):
        raise _Fail(f"收款单制单：{status} {made.get('code')} {made.get('message')}"[:240])
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz}, "取消制单"))
    return pz


def _body(run: _Run) -> tuple[str, str]:
    doc = _receipt(run)
    pz = _make(run, doc)
    held = (run.cell(key_sql(pz)), run.cell(totals_sql(pz)))
    for extra in ({"dry_run": True}, {"digest": _DIGEST}):
        status, body = run.send(_REDO, _redo_body(pz, type=_KIND, **extra))
        if status != 409 or body.get("code") != "state_mismatch" or _REFUSED not in str(body.get("message") or ""):
            raise _Fail(f"银行结算的收款单重做应 409「{_REFUSED}」，实际 {status} {body.get('code')} {body.get('message')}"[:240])
    now = (run.cell(key_sql(pz)), run.cell(totals_sql(pz)))
    if now != held:
        raise _Fail(f"拒绝后凭证变了：{held} → {now}")
    run.settle(1)
    if run.cell(left_sql(pz)) != "0":
        raise _Fail(f"取消制单后仍有行引用外部业务号 {pz}")
    run.settle(2)
    return "PASS", f"收款单 {doc} 制单 {pz}（{held[0]}）：预演和正式重做都在写入前 409，凭证不变；取消制单后清理完"


def voucher_redo_receipt(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


VOUCHER_REDO_RECEIPT_OPS = {"arap_voucher_redo_receipt": voucher_redo_receipt}


def voucher_redo_receipt_cases() -> list[CaseSpec]:
    title = "收款单（银行结算）凭证重做：预演和正式提交都在写入前拒绝，凭证不变；之后取消制单并清理"
    steps = (ctl_step_for(_NEED), Step("custom", sql_name="arap_voucher_redo_receipt", id_from="none"))
    tags = frozenset(("new:ar_receipt", "w:ar_receipt", "gl", "new:gl:收"))
    routes = (_CREATE, _VERIFY, _VOUCHER, _REDO, _DROP, _DELETE)
    return [CaseSpec("arap-voucher-redo-receipt", title, (_NEED,), steps, True, tags=tags, routes=routes)]
