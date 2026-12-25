"""来料检验单、来料 / 产品不良品处理单的审批：同意到通过、弃审、不同意到不通过，再回到未提交并删除自建单据。

wf-qm03-cycle：照 qm01-create-delete 新建到货单 → 来料报检单 → 来料检验单，走一轮审批，倒序删除。
wf-qm05-cycle：同样建到来料检验单，改为不良 1、不合格（同 qm03-update-split），检验单提交审批并同意到通过 →
  生成来料不良品处理单，走一轮审批后删除 → 检验单弃审、撤销 → 倒序删除。
wf-qm06-cycle：挑造数的已审核产品检验单（同 qm-product-reject-cycle）生成不良品处理单，走一轮审批，删除后检验单 BREJFLAG 回到 0。
一轮审批（_round）：提交 → 再提交 409 → 退回、重新提交 → 每个环节改派给操作员对应的人员并同意，直到通过，审核人是操作员 → 弃审，回到审批中 →
  改派、不同意，末节点不同意即不通过 → 历史动作依次为 0、6、8、1…、7、2 → 弃审、撤销 → 未提交（U8 不允许不通过的单据重新提交）。
  同意和不同意每次都真正执行，不因审批流只有一个环节而跳过；不通过的单据先弃审回到审批中再撤销。
  环节带终审插件时 U8 执行不了不同意（docs/u8-notes.md「审批流」）：每次不同意前读当前待办的 InfoContainer，PluginId 非空时
  核对 409 u8_rejected「更新审核标志失败！」且历史没有增加，直接撤销。
账套没有发布所需的审批流、操作员没有关联人员、缺挑单数据时记 N/A，在新建单据之前判断。
中途失败时先尽力弃审、撤销提交，再删除自建单据；删不掉的留给快照还原。
步骤 kind 为 "custom"（QM_WF_CYCLE_OPS 并入 ops_run），QM_WF_CYCLE_CLEANUP 进 runner._CLEANUP。
"""

from __future__ import annotations

import re
from collections.abc import Callable
from dataclasses import replace
from typing import NamedTuple

from co.client.u8co_client import U8CoError
from co.e2e.casespec.assertutil import first_cell, history_actions
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step, apply_step, pred_step
from co.e2e.casespec.qm_reject import (
    DELETE,
    GEN,
    INCOMING,
    PRODUCT,
    Flow,
    Pick,
    _brief,
    _clean,
    _cleanup,
    _Fail,
    _send,
    _send_made,
    choices,
    state,
    with_pick,
)
from co.e2e.casespec.qm_update import (
    _NEEDS_QMI,
    _Q3,
    _REASON,
    _UPD,
    _VERIFY,
    _qm01_head_steps,
    _qm03_drop,
    _qm03_made,
    _tags,
    _withdraw_then,
)
from co.e2e.casespec.sql_shape import _doc, _oper, reassign_sql
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import focus_id

_WF = "/v1/workflow/"
_ACTIONS = ("submit", "return", "resubmit", "approve", "abandon", "disagree", "history", "withdraw")
_OPINION = "回归"
_MAX_NODES = 8
_BIZ = ("QM03", "QM04", "QM05", "QM06")
# 带终审插件的环节，U8 拒绝不同意时给出的原因。
_PLUGIN_REFUSAL = "更新审核标志失败"
# InfoContainer 从 PluginId 起的片段里取值：属性、name / value 对、元素三种写法。
_PLUGIN_ID = re.compile(
    r"PluginId(?:\s*=\s*(?P<quote>[\"'])(?P<attr>.*?)(?P=quote)"
    r"|[\"']\s+value\s*=\s*(?P<mark>[\"'])(?P<pair>.*?)(?P=mark)"
    r"|\s*/>"
    r"|[\"']?(?:\s[^<>/]*)?>\s*(?:<!\[CDATA\[)?(?P<text>[^<\]]*))"
)


class Target(NamedTuple):
    env: Env
    spec: CaseSpec
    kind: str
    biz: str
    doc: int


# ---- 账套条件 ----


def flow_ready_sql(biz: str, operator: str) -> str:
    """一行：发布了该业务对象的提交审批流（1/0）|操作员关联了人员（1/0）；没有审批流表的账套没有行。口径同桥的审批流判断。"""
    if biz not in _BIZ:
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


def plugin_sql(biz: str, doc_id: str) -> str:
    """一行：当前待办 InfoContainer 里从 PluginId 起的 200 个字符，没有 PluginId 时为 -；没有待办时没有行。"""
    if biz not in _BIZ:
        raise ValueError("业务对象不对")
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + ISNULL(REPLACE(REPLACE(
    SUBSTRING(x.info, NULLIF(CHARINDEX(N'PluginId', x.info), 0), 200), CHAR(13), N' '), CHAR(10), N' '), N'-') AS v
FROM dbo.Table_Task AS t
CROSS APPLY (SELECT CONVERT(nvarchar(max), t.InfoContainer) AS info) AS x
WHERE t.cVoucherID = {_doc(doc_id)} AND RTRIM(t.cVoucherType) = N'{biz}' AND t.cTK_State = 0 AND t.cTaskType IN (1, 4)
ORDER BY CASE WHEN CHARINDEX(N'PluginId', x.info) > 0 THEN 0 ELSE 1 END;
"""


def plugin_id(cell: str) -> str:
    """plugin_sql 的结果 -> 插件标识，没有插件时空串；认不出的写法判失败，不猜。"""
    if cell == "-":
        return ""
    found = _PLUGIN_ID.match(cell)
    if found is None:
        raise _Fail("读不懂待办 InfoContainer 里的 PluginId：" + cell[:80])
    return (found["attr"] or found["pair"] or found["text"] or "").strip()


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


def _plugged(at: Target) -> bool:
    cell = first_cell(run_guarded(at.env, plugin_sql(at.biz, str(at.doc)), at.spec.name))
    if not cell:
        raise _Fail(f"{at.biz} {at.doc} 读不到当前待办")
    return bool(plugin_id(cell))


def _until(at: Target, action: str, want: str) -> dict:
    """逐个环节改派并执行 action，直到审批状态为 want；返回最后的 wf，另记执行次数 rounds。
    不同意遇到带终审插件的环节时核对 U8 拒绝，返回 plugin=True。
    """
    for rounds in range(1, _MAX_NODES + 1):
        _assign(at)
        if action == "disagree" and _plugged(at):
            _refused(at)
            return {"plugin": True, "rounds": rounds - 1}
        wf = _act(at, action, "", _OPINION)
        if wf.get("status") == want:
            return {**wf, "rounds": rounds}
        if wf.get("status") != "in_approval":
            raise _Fail(f"{at.biz} {action} 后审批状态应为 {want} 或审批中，实际 {wf.get('status')}")
    raise _Fail(f"{at.biz} {action} {_MAX_NODES} 次后仍没有到 {want}")


def _refused(at: Target) -> None:
    """带终审插件的环节不同意：应 409 u8_rejected。"""
    status, payload = _send(at.env, _WF + "disagree", {"type": at.kind, "id": at.doc, "opinion": _OPINION})
    if status != 409 or payload.get("code") != "u8_rejected" or _PLUGIN_REFUSAL not in str(payload.get("message")):
        raise _Fail(f"{at.biz} disagree 应由 U8 拒绝（{_PLUGIN_REFUSAL}），实际 " + _brief(status, payload))


def _history_is(at: Target, *numbers: str) -> None:
    """审批历史的最后几步。单据删除后 U8 会重用主键，历史里可能还有同号旧单的记录，只比本单的步数。"""
    actions, want = history_actions(_act(at, "history")), ",".join(numbers)
    if ("," + actions)[-len(want) - 1:] != "," + want:
        raise _Fail(f"{at.biz} 审批历史应为 {want}，实际 {actions}")


def _agree(at: Target) -> int:
    """同意到通过并核对审核人，返回同意次数。"""
    agreed = _until(at, "approve", "approved")
    if agreed.get("verifier") != at.env.operator_name:
        raise _Fail(f"{at.biz} 通过后审核人应为 {at.env.operator_name}，实际 {agreed.get('verifier') or '空'}")
    return agreed["rounds"]


def _round(at: Target) -> str:
    _act(at, "submit", "in_approval")
    status, payload = _send(at.env, _WF + "submit", {"type": at.kind, "id": at.doc})
    if status != 409 or payload.get("code") != "already_submitted":
        raise _Fail(f"{at.biz} 重复提交应 409 already_submitted，实际 " + _brief(status, payload))
    _assign(at)
    _act(at, "return", "returned", _OPINION)
    _act(at, "resubmit", "in_approval")
    agreed = _agree(at)
    _act(at, "abandon", "in_approval")
    refused = _until(at, "disagree", "not_approved")
    _history_is(at, "0", "6", "8", *["1"] * agreed, "7", *["2"] * refused["rounds"])
    if refused.get("plugin"):
        ending = f"不同意 {refused['rounds']} 次后，带终审插件的环节由 U8 拒绝"
    else:
        _act(at, "abandon", "in_approval")
        ending = f"不同意 {refused['rounds']} 次不通过"
    _act(at, "withdraw", "not_submitted")
    return f"{at.biz} {at.doc} 退回后重新提交、同意 {agreed} 次通过、弃审、{ending}，回到未提交"


def _judged(run: Callable[[], str]) -> tuple[str, str]:
    try:
        return "PASS", run()
    except _Fail as exc:
        return "FAIL", str(exc)[:240]


# ---- 来料检验单 ----


def wf_ready(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    why = _not_ready(env, spec, dict(step.fields)["biz"])
    return ("N/A", why) if why else ("PASS", "审批流已发布")


def wf_round(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    fields = dict(step.fields)
    return _judged(lambda: _round(Target(env, spec, fields["type"], fields["biz"], int(focus_id(env, spec, step)))))


def _check_case() -> CaseSpec:
    ready = Step("custom", fields=(("biz", "QM03"),), sql_name="qm_wf_ready", id_from="none")
    cycle = Step("custom", fields=(("type", "qm_incoming_check"), ("biz", "QM03")), sql_name="qm_wf_round", id_from=_Q3)
    steps = (ready, *_qm01_head_steps(), *_qm03_made(), cycle, *_qm03_drop())
    title = "来料检验单审批：同意到通过、弃审、不同意到不通过、弃审并撤销，自建单据倒序删除"
    routes = (GEN, _VERIFY, DELETE, *(_WF + name for name in _ACTIONS))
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
        body = {"type": flow.kind, "id": doc}
        try:
            # 已通过的先弃审才能撤销；其他状态下弃审被拒，照样往下撤销。
            _send(env, _WF + "abandon", body)
            _send(env, _WF + "withdraw", body)
        except Exception as exc:  # 清理尽力而为，删除一步会再报结果
            return f"{flow.biz} {doc} 撤销提交出错：{str(exc)[:60]}，留给快照还原"
    return _cleanup(env, flow, made)


# ---- 来料不良品处理单：来源检验单由用例自建 ----


def _own_check(env: Env, spec: CaseSpec, step: Step) -> Target:
    return Target(env, spec, INCOMING.source, INCOMING.check_biz, int(focus_id(env, spec, step)))


def wf_own_ready(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    why = _not_ready(env, spec, INCOMING.biz) or _not_ready(env, spec, INCOMING.check_biz)
    if not why:
        _, why = choices(env, spec, INCOMING)
    return ("N/A", why) if why else ("PASS", "审批流、不良原因和处理方式齐全")


def wf_approve_check(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    def run() -> str:
        at = _own_check(env, spec, step)
        _act(at, "submit", "in_approval")
        return f"检验单 {at.doc} 同意 {_agree(at)} 次通过"

    return _judged(run)


def wf_own_reject(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    base, why = choices(env, spec, INCOMING)
    if base is None:
        return "FAIL", why
    # 自建检验单的不良数量是 1（qmu_qm03_reject）。
    picked = replace(base, check=int(focus_id(env, spec, step)), qty=1)
    return _judged(lambda: _reject_cycle(env, spec, INCOMING, picked))


def wf_release_check(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    def run() -> str:
        at = _own_check(env, spec, step)
        _act(at, "abandon", "in_approval")
        _act(at, "withdraw", "not_submitted")
        return f"检验单 {at.doc} 弃审、撤销"

    return _judged(run)


def _release_then(env: Env, case: str) -> str:
    # 检验单可能已审批通过：先尽力弃审，再按 _withdraw_then 撤销、倒序删除。
    raw = env.bag.get("qmi_qm03", "")
    if raw.isdigit():
        try:
            _send(env, _WF + "abandon", {"type": INCOMING.source, "id": int(raw)})
        except (U8CoError, OSError, RuntimeError, ValueError):
            pass  # 删不掉的话由后面的删除结果报出
    return _withdraw_then(env, case)


def _own_reject_case() -> CaseSpec:
    saved = (("type", INCOMING.source), ("state.verified", "false"), ("lines", "$gt0"))
    custom = ("qm_wf_approve_check", "qm_wf_own_reject", "qm_wf_release_check")
    steps = (
        Step("custom", sql_name="qm_wf_own_ready", id_from="none"),
        *_qm01_head_steps(),
        *_qm03_made(),
        apply_step(_UPD, "qmu_qm03_reject", _Q3, saved),
        pred_step("qmu_q3_res", "eq:不合格|0.0000|0.0000|1.0000", _Q3),
        *(Step("custom", sql_name=name, id_from=_Q3) for name in custom),
        *_qm03_drop(),
    )
    title = "来料不良品处理单审批：自建检验单改为不合格并审批通过，生单走一轮审批后删除，检验单弃审撤销、倒序删除"
    tags = _tags("wf", "new:" + INCOMING.kind, "w:" + INCOMING.kind)
    routes = (GEN, _UPD, _VERIFY, DELETE, *(_WF + name for name in _ACTIONS))
    needs = _NEEDS_QMI + (_REASON,)
    return CaseSpec("wf-qm05-cycle", title, needs, steps, True, optional=True, tags=tags, routes=routes)


# ---- 产品不良品处理单 ----


def wf_qm06_cycle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    why = _not_ready(env, spec, PRODUCT.biz)
    if why:
        return "N/A", why
    return with_pick(env, spec, PRODUCT, lambda picked: _judged(lambda: _reject_cycle(env, spec, PRODUCT, picked)))


def _product_case() -> CaseSpec:
    title = "产品不良品处理单审批：同意到通过、弃审、不同意、撤销，删除后检验单标记复原"
    tags = frozenset(("wf", "new:" + PRODUCT.kind, "w:" + PRODUCT.kind, "w:" + PRODUCT.source))
    routes = (GEN, DELETE, *(_WF + action for action in _ACTIONS))
    step = Step("custom", sql_name="wf_qm06_cycle", id_from="none")
    return CaseSpec("wf-qm06-cycle", title, (), (step,), True, optional=True, tags=tags, routes=routes)


QM_WF_CYCLE_OPS = {
    "qm_wf_ready": wf_ready,
    "qm_wf_round": wf_round,
    "qm_wf_own_ready": wf_own_ready,
    "qm_wf_approve_check": wf_approve_check,
    "qm_wf_own_reject": wf_own_reject,
    "qm_wf_release_check": wf_release_check,
    "wf_qm06_cycle": wf_qm06_cycle,
}
QM_WF_CYCLE_CLEANUP = {"wf-qm03-cycle": _withdraw_then, "wf-qm05-cycle": _release_then}


def qm_wf_cycle_cases() -> list[CaseSpec]:
    return [_check_case(), _own_reject_case(), _product_case()]


def qm_wf_cycle_samples() -> list[tuple[str, str]]:
    rows = [("wf-ready-" + biz.lower(), flow_ready_sql(biz, "OP-001")) for biz in _BIZ]
    rows += [("wf-reassign-" + biz.lower(), reassign_sql(biz, "6117", "OP-001")) for biz in _BIZ]
    return rows + [("wf-plugin-" + biz.lower(), plugin_sql(biz, "6117")) for biz in _BIZ]
