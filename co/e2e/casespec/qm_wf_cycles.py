"""来料检验单、来料 / 产品不良品处理单的审批：同意到通过、弃审、不同意到不通过，再回到未提交并删除自建单据。

wf-qm03-cycle：照 qm01-create-delete 新建到货单 → 来料报检单 → 来料检验单，走一轮审批，倒序删除。
wf-qm05-cycle / wf-qm06-cycle：挑造数的已审核检验单（同 qm-incoming-reject-cycle、qm-product-reject-cycle）生成不良品处理单，
  走一轮审批，删除后检验单 BREJFLAG 回到 0。
一轮审批（_round）：提交 → 再提交 409 → 每个环节改派给操作员对应的人员并同意，直到通过，审核人是操作员 → 弃审，回到审批中 →
  改派、不同意，末节点不同意即不通过 → 历史动作依次为 0、1…、7、2 → 弃审、撤销 → 未提交（U8 不允许不通过的单据重新提交）。
  产品不良品处理单（QM06）的不同意由 U8 组件拒绝（「更新审核标志失败！」），与先后顺序无关：核对拒绝且没有留下历史，再撤销。
  同意和不同意每次都真正执行，不因审批流只有一个环节而跳过；不通过的单据先弃审回到审批中再撤销。
账套没有发布这类单据的审批流、或操作员没有关联人员时记 N/A，在新建单据之前判断；挑不到造数的检验单同样 N/A。
中途失败时先尽力撤销提交，再删除自建单据；删不掉的留给快照还原。
步骤 kind 为 "custom"（QM_WF_CYCLE_OPS 并入 ops_run），QM_WF_CYCLE_CLEANUP 进 runner._CLEANUP。
"""

from __future__ import annotations

from typing import NamedTuple

from co.e2e.casespec.assertutil import first_cell, history_actions
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_reject import DELETE, GEN, INCOMING, PRODUCT, Flow, Pick, _brief, _clean, _cleanup, _Fail, _send, _send_made, pick, state
from co.e2e.casespec.qm_update import _NEEDS_QMI, _Q3, _qm01_head_steps, _qm03_drop, _qm03_made, _tags, _withdraw_then
from co.e2e.casespec.sql_shape import _oper, reassign_sql
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import focus_id

_WF = "/v1/workflow/"
_ACTIONS = ("submit", "approve", "abandon", "disagree", "history", "withdraw")
_OPINION = "回归"
_MAX_NODES = 8
# U8 组件不接受「不同意」的业务对象，和它给出的原因。
_NO_DISAGREE = {"QM06": "更新审核标志失败"}


class Target(NamedTuple):
    env: Env
    spec: CaseSpec
    kind: str
    biz: str
    doc: int


# ---- 账套条件 ----


def flow_ready_sql(biz: str, operator: str) -> str:
    """一行：发布了该业务对象的提交审批流（1/0）|操作员关联了人员（1/0）；没有审批流表的账套没有行。口径同桥的审批流判断。"""
    if biz not in ("QM03", "QM05", "QM06"):
        raise ValueError("业务对象不对")
    return f"""SET NOCOUNT ON;
IF OBJECT_ID(N'dbo.Table_WorkFlowRelease') IS NOT NULL AND OBJECT_ID(N'dbo.AuditBizObjects') IS NOT NULL
  SELECT N'ROW:' + CASE WHEN EXISTS (
      SELECT 1 FROM dbo.Table_WorkFlowRelease AS r JOIN dbo.AuditBizObjects AS o ON o.cBizObjectId = r.cBizObjectId
      WHERE r.Status = 0 AND r.cBizObjectId = N'{biz}' AND r.cBizEventId = N'{biz}.Submit'
    ) THEN N'1' ELSE N'0' END + N'|' + CASE WHEN EXISTS (
      SELECT 1 FROM dbo.UserHrPersonContro AS p WHERE p.cUser_Id = N'{_oper(operator)}' AND ISNULL(p.cPsn_Num, N'') <> N''
    ) THEN N'1' ELSE N'0' END AS v;
"""


def _not_ready(env: Env, spec: CaseSpec, biz: str) -> str:
    cell = first_cell(run_guarded(env, flow_ready_sql(biz, env.operator.code), spec.name))
    flow, _, person = cell.partition("|")
    if flow != "1":
        return f"账套没有发布 {biz} 的审批流"
    return "" if person == "1" else "操作员没有关联人员，不能审批"


# ---- 一轮审批 ----


def _act(at: Target, action: str, want: str = "", opinion: str = "") -> dict:
    body: dict = {"type": at.kind, "id": at.doc}
    if opinion:
        body["opinion"] = opinion
    status, payload = _send(at.env, _WF + action, body)
    if status != 200:
        raise _Fail(f"{at.biz} {action}：" + _brief(status, payload))
    wf = payload.get("wf") if isinstance(payload.get("wf"), dict) else {}
    if want and wf.get("status") != want:
        raise _Fail(f"{at.biz} {action} 后审批状态应为 {want}，实际 {wf.get('status')}")
    return payload if action == "history" else wf


def _assign(at: Target) -> None:
    done = first_cell(run_guarded(at.env, reassign_sql(at.biz, str(at.doc), at.env.operator.code), at.spec.name))
    if done != "1":
        raise _Fail(f"{at.biz} {at.doc} 改派待办应为 1 条，实际 {done or '空'}")


def _until(at: Target, action: str, want: str) -> dict:
    """逐个环节改派并执行 action，直到审批状态为 want；返回最后的 wf，另记执行次数 rounds。"""
    for rounds in range(1, _MAX_NODES + 1):
        _assign(at)
        wf = _act(at, action, "", _OPINION)
        if wf.get("status") == want:
            return {**wf, "rounds": rounds}
        if wf.get("status") != "in_approval":
            raise _Fail(f"{at.biz} {action} 后审批状态应为 {want} 或审批中，实际 {wf.get('status')}")
    raise _Fail(f"{at.biz} {action} {_MAX_NODES} 次后仍没有到 {want}")


def _refused(at: Target) -> None:
    """U8 不接受这类单据的不同意：应 409 u8_rejected。"""
    _assign(at)
    status, payload = _send(at.env, _WF + "disagree", {"type": at.kind, "id": at.doc, "opinion": _OPINION})
    if status != 409 or payload.get("code") != "u8_rejected" or _NO_DISAGREE[at.biz] not in str(payload.get("message")):
        raise _Fail(f"{at.biz} disagree 应由 U8 拒绝（{_NO_DISAGREE[at.biz]}），实际 " + _brief(status, payload))


def _history_is(at: Target, *numbers: str) -> None:
    actions, want = history_actions(_act(at, "history")), ",".join(numbers)
    if actions != want:
        raise _Fail(f"{at.biz} 审批历史应为 {want}，实际 {actions}")


def _round(at: Target) -> str:
    _act(at, "submit", "in_approval")
    status, payload = _send(at.env, _WF + "submit", {"type": at.kind, "id": at.doc})
    if status != 409 or payload.get("code") != "already_submitted":
        raise _Fail(f"{at.biz} 重复提交应 409 already_submitted，实际 " + _brief(status, payload))
    agreed = _until(at, "approve", "approved")
    if agreed.get("verifier") != at.env.operator_name:
        raise _Fail(f"{at.biz} 通过后审核人应为 {at.env.operator_name}，实际 {agreed.get('verifier') or '空'}")
    _act(at, "abandon", "in_approval")
    past = ("0", *["1"] * agreed["rounds"], "7")
    if at.biz in _NO_DISAGREE:
        _refused(at)
        _history_is(at, *past)
        _act(at, "withdraw", "not_submitted")
        return f"{at.biz} {at.doc} 同意 {agreed['rounds']} 次通过、弃审、不同意被 U8 拒绝且单据未变，回到未提交"
    refused = _until(at, "disagree", "not_approved")
    _history_is(at, *past, *["2"] * refused["rounds"])
    _act(at, "abandon", "in_approval")
    _act(at, "withdraw", "not_submitted")
    return f"{at.biz} {at.doc} 同意 {agreed['rounds']} 次通过、弃审、不同意 {refused['rounds']} 次不通过，回到未提交"


# ---- 来料检验单 ----


def wf_ready(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    why = _not_ready(env, spec, dict(step.fields)["biz"])
    return ("N/A", why) if why else ("PASS", "审批流已发布")


def wf_round(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    fields = dict(step.fields)
    try:
        return "PASS", _round(Target(env, spec, fields["type"], fields["biz"], int(focus_id(env, spec, step))))
    except _Fail as exc:
        return "FAIL", str(exc)[:240]


def _check_case() -> CaseSpec:
    ready = Step("custom", fields=(("biz", "QM03"),), sql_name="qm_wf_ready", id_from="none")
    cycle = Step("custom", fields=(("type", "qm_incoming_check"), ("biz", "QM03")), sql_name="qm_wf_round", id_from=_Q3)
    steps = (ready, *_qm01_head_steps(), *_qm03_made(), cycle, *_qm03_drop())
    title = "来料检验单审批：同意到通过、弃审、不同意到不通过、弃审并撤销，自建单据倒序删除"
    routes = (GEN, "/v1/vouchers/verify", DELETE, *(_WF + name for name in _ACTIONS))
    return CaseSpec("wf-qm03-cycle", title, _NEEDS_QMI, steps, True, optional=True, tags=_tags("wf"), routes=routes)


# ---- 不良品处理单 ----


def _reject_cycle(env: Env, spec: CaseSpec, flow: Flow, picked: Pick) -> str:
    made: list[int] = []
    try:
        _clean(state(env, spec, picked.check), "生单前")
        doc = _send_made(env, spec, flow, picked, made)
        note = _round(Target(env, spec, flow.kind, flow.biz, doc))
        status, payload = _send(env, DELETE, {"type": flow.kind, "id": doc})
        if status != 200 or payload.get("deleted") is not True:
            raise _Fail("删除应 200 deleted=true，实际 " + _brief(status, payload))
        made.remove(doc)
        _clean(state(env, spec, picked.check), "删除后")
        return note + "，删除后 BREJFLAG 回到 0"
    except Exception as exc:
        # 断言失败、回读失败、网络超时等任何异常，都先尽力撤销提交并清掉新单。
        raise _Fail(str(exc) + "；" + _tidy(env, flow, made)) from exc


def _tidy(env: Env, flow: Flow, made: list[int]) -> str:
    for doc in made:
        try:
            _send(env, _WF + "withdraw", {"type": flow.kind, "id": doc})
        except Exception as exc:  # 清理尽力而为，删除一步会再报结果
            return f"{flow.biz} {doc} 撤销提交出错：{str(exc)[:60]}，留给快照还原"
    return _cleanup(env, flow, made)


def _reject_op(flow: Flow):
    def op(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        why = _not_ready(env, spec, flow.biz)
        picked, missing = (None, why) if why else pick(env, spec, flow)
        if picked is None:
            return "N/A", missing
        try:
            return "PASS", _reject_cycle(env, spec, flow, picked)
        except _Fail as exc:
            return "FAIL", str(exc)[:240]

    return op


def _reject_case(name: str, flow: Flow, op: str) -> CaseSpec:
    label = "来料" if flow is INCOMING else "产品"
    ending = "不同意被 U8 拒绝、撤销" if flow.biz in _NO_DISAGREE else "不同意到不通过、弃审并撤销"
    title = f"{label}不良品处理单审批：同意到通过、弃审、{ending}，删除后检验单标记复原"
    tags = frozenset(("wf", "new:" + flow.kind, "w:" + flow.kind, "w:" + flow.source))
    routes = (GEN, DELETE, *(_WF + action for action in _ACTIONS))
    return CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, optional=True, tags=tags, routes=routes)


QM_WF_CYCLE_OPS = {
    "qm_wf_ready": wf_ready,
    "qm_wf_round": wf_round,
    "wf_qm05_cycle": _reject_op(INCOMING),
    "wf_qm06_cycle": _reject_op(PRODUCT),
}
QM_WF_CYCLE_CLEANUP = {"wf-qm03-cycle": _withdraw_then}


def qm_wf_cycle_cases() -> list[CaseSpec]:
    return [
        _check_case(),
        _reject_case("wf-qm05-cycle", INCOMING, "wf_qm05_cycle"),
        _reject_case("wf-qm06-cycle", PRODUCT, "wf_qm06_cycle"),
    ]


def qm_wf_cycle_samples() -> list[tuple[str, str]]:
    rows = [("wf-ready-" + biz.lower(), flow_ready_sql(biz, "OP-001")) for biz in ("QM03", "QM05", "QM06")]
    return rows + [("wf-reassign-" + biz.lower(), reassign_sql(biz, "6117", "OP-001")) for biz in ("QM03", "QM05", "QM06")]
