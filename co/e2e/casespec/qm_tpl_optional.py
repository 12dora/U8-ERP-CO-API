"""检验单的检验员、让步接收原因、让步接收核准人只在单据模板设为必输时要求；产品检验单始终要求核准人。

qm03-template-optional / qm04-template-optional：照 qm_update 建到报检单 → 生检验单不送检验员（模板设为必输时 400，再带上生单）
  → 回读库里的行 → 改为让步 1、不带原因和核准人（模板设为必输时 400；否则 200 且库里照记，或 U8 自己拒绝 409、单据不变）
  → 删检验单 → 带让步数量、不带核准人生单（同样三种结果，生成的单据当场删除）→ 删报检单，来源计数复原。
U8 自己的结果记在用例说明里（observe）。挑单、补偿沿用 qm_write。步骤 kind 为 "custom"（QM_OPT_OPS 并入 ops_run）。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.assertutil import first_cell, sql_cells
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step, apply_step, call_from, keep_step, pred_step, stash_step
from co.e2e.casespec.qm_update import _incoming_made, _qm03_drop, _tags
from co.e2e.casespec.qm_write import (
    _GEN,
    _GONE,
    _NEEDS_QMI,
    _NEEDS_QMP,
    _Q2,
    _Q4,
    TPL76,
    _id,
    _made,
    _ref,
    qmi_compensate,
    qmi_qm03,
    qmp_compensate,
    qmp_qm04,
)
from co.e2e.casespec.qm_write_sql import tpl_required_sql
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke

_UPD = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
# 组别 → (检验单类型, 模板 VT, 报检单 bag 键, 检验单 bag 键, 生单正文)。
_PRODUCT_VT = 354
_LEADS = {
    "qmi": ("qm_incoming_check", 353, "qmi_qm01", "qmi_qm03", qmi_qm03),
    "qmp": ("qm_product_check", _PRODUCT_VT, "qmp_qm02", "qmp_qm04", qmp_qm04),
}
_CHECKER = ("CCHECKPERSONCODE", "CCHECKPERSONNAME")
_REASON = ("CREASONCODE", "CREASONNAME")
_APPROVER = ("CYIELDERCODE", "CYIELDERNAME")


def _marked(env: Env, spec: CaseSpec, vt: int) -> set[str]:
    """桥要求的表头栏目（大写）：单据模板设为必输的，产品检验单另加让步接收核准人（U8 自身要求）。"""
    rows = (cell.split("|") for cell in sql_cells(run_guarded(env, tpl_required_sql(vt), spec.name)))
    marked = {row[0].strip().upper() for row in rows if len(row) == 3 and row[1].strip().upper() != "B"}
    return marked | set(_APPROVER) if vt == _PRODUCT_VT else marked


def _send(env: Env, route: str, body: dict) -> tuple[int, dict]:
    fields = auth_fields(env)
    fields.update(body)
    return invoke(env.client, route, fields)


def _said(status: int, payload: dict) -> str:
    return f"{status} {payload.get('code')} {payload.get('message')}"[:160]


def _need_field(status: int, payload: dict, field: str) -> None:
    if status != 400 or str(payload.get("field") or "") != field:
        raise RuntimeError(f"模板必输应 400 {field}，实际 {_said(status, payload)}")


def _row(env: Env, spec: CaseSpec, doc: int) -> tuple[str, Decimal, str, str]:
    """(检验员, 让步数量, 原因, 核准人)；没有行抛错。"""
    cell = first_cell(run_guarded(env, (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(CCHECKPERSONCODE, N'') + N'|'"
        " + CONVERT(varchar(40), CONVERT(decimal(19, 4), ISNULL(FCONQUANTIY, 0))) + N'|' + ISNULL(CREASONCODE, N'')"
        f" + N'|' + ISNULL(CYIELDERCODE, N'') AS v FROM dbo.QMCHECKVOUCHER WHERE ID = {doc};\n"
    ), spec.name))
    parts = cell.split("|")
    if len(parts) != 4:
        raise RuntimeError(f"库里没有检验单 {doc}")
    return parts[0].strip(), Decimal(parts[1]), parts[2].strip(), parts[3].strip()


def _generate(env: Env, spec: CaseSpec, lead: str, marked: set[str]) -> tuple[int, str]:
    """不带检验员生单；返回 (检验单标识, 说明)。"""
    _kind, _vt, source, slot, build = _LEADS[lead]
    env.focus = env.bag.get(source, "")
    body = build(env)
    checker = body["head"].pop("cCheckPersonCode")
    note = "不带检验员生单成功"
    status, payload = _send(env, _GEN, body)
    if marked & set(_CHECKER):
        _need_field(status, payload, "head.ccheckpersoncode")
        note = "模板要求检验员：400"
        body["head"]["cCheckPersonCode"] = checker
        status, payload = _send(env, _GEN, body)
    if status != 200:
        raise RuntimeError("生单 " + _said(status, payload))
    env.bag[slot] = str(payload.get("id"))
    doc = _id(env.bag[slot], "检验单 id 不合法")
    stored = _row(env, spec, doc)[0]
    if stored != ("" if not marked & set(_CHECKER) else checker):
        raise RuntimeError("库里检验员 " + (stored or "空"))
    return doc, note


def _concession_edit(env: Env, spec: CaseSpec, lead: str, marked: set[str], doc: int) -> str:
    """改为让步 1、合格 0，不带原因和核准人。"""
    before = _row(env, spec, doc)
    body = {"type": _LEADS[lead][0], "id": doc, "head": {"fRegQuantity": 0, "fConQuantiy": 1}}
    status, payload = _send(env, _UPD, body)
    field = "head.creasoncode" if marked & set(_REASON) else "head.cyieldercode" if marked & set(_APPROVER) else ""
    if field:
        _need_field(status, payload, field)
        note = f"让步修改按模板 400 {field}"
    elif status == 200:
        if _row(env, spec, doc)[1:] != (Decimal(1), "", ""):
            raise RuntimeError(f"让步修改后库里 {_row(env, spec, doc)}")
        return "不带原因、核准人改让步：U8 接受"
    elif status == 409 and payload.get("code") == "u8_rejected":
        note = "不带原因、核准人改让步：U8 拒绝 " + str(payload.get("message"))[:80]
    else:
        raise RuntimeError("让步修改 " + _said(status, payload))
    if _row(env, spec, doc) != before:
        raise RuntimeError(f"被拒后单据有变化 {_row(env, spec, doc)}")
    return note


def qm_opt_check(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    lead = dict(step.fields)["lead"]
    marked = _marked(env, spec, _LEADS[lead][1])
    doc, first = _generate(env, spec, lead, marked)
    return "PASS", (first + "；" + _concession_edit(env, spec, lead, marked, doc))[:240]


def _concession_body(env: Env, lead: str) -> dict:
    env.focus = env.bag.get(_LEADS[lead][2], "")
    body = _LEADS[lead][4](env)
    body["lines"][0].update(fRegQuantity=0, fConQuantiy=1)
    return body


def qm_opt_concession(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    """带让步数量、不带核准人生单。"""
    lead = dict(step.fields)["lead"]
    kind, vt, _source, slot, _build = _LEADS[lead]
    status, payload = _send(env, _GEN, _concession_body(env, lead))
    if _marked(env, spec, vt) & set(_APPROVER):
        _need_field(status, payload, "head.cyieldercode")
        return "PASS", "模板要求核准人：让步生单 400"
    if status == 409 and payload.get("code") == "u8_rejected":
        return "PASS", ("不带核准人让步生单：U8 拒绝 " + str(payload.get("message")))[:200]
    if status != 200:
        return "FAIL", "让步生单 " + _said(status, payload)
    env.bag[slot] = str(payload.get("id"))
    doc = _id(env.bag[slot], "检验单 id 不合法")
    stored = _row(env, spec, doc)
    if stored[1] != Decimal(1) or stored[3]:
        return "FAIL", f"让步生单后库里 {stored}"[:200]
    status, payload = _send(env, _DELETE, {"type": kind, "id": doc})
    if status != 200:
        return "FAIL", "删除 " + _said(status, payload)
    return "PASS", "不带核准人让步生单：U8 接受，已删除"


QM_OPT_OPS = {"qm_opt_check": qm_opt_check, "qm_opt_concession": qm_opt_concession}


def _custom(op: str, lead: str) -> Step:
    return Step("custom", fields=(("lead", lead),), sql_name=op, id_from="none")


def _incoming_case() -> CaseSpec:
    # _qm03_drop：删检验单 → 报检单行归零 → 删报检单 → 弃审并删除到货单。
    drop = _qm03_drop()
    steps = _incoming_made() + (stash_step("qmi_q1l", "qmi_q1l", "bag:qmi_qm01"), _custom("qm_opt_check", "qmi"))
    steps += drop[:2] + (_custom("qm_opt_concession", "qmi"),) + drop[1:]
    title = "来料检验单：检验员、让步接收原因、核准人按单据模板要求"
    return CaseSpec("qm03-template-optional", title, _NEEDS_QMI, steps, True, optional=True, tags=_tags("w:qm_incoming_inspect"),
                    routes=(_GEN, _UPD, _DELETE), observe=True)


def _product_case() -> CaseSpec:
    inspect = _made("qm_product_inspect", ("lines", "1"), ("source_type", "production_order"), ("state.verified", "true"))
    steps = TPL76 + (
        stash_step("qmp_decl", "qmp_decl", "need"),
        apply_step(_GEN, "qmp_qm02", "need", inspect),
        keep_step("qmp_qm02"),
        stash_step("qmp_q2l", "qmp_q2l", _Q2),
        _custom("qm_opt_check", "qmp"),
        call_from(_DELETE, _ref("qm_product_check"), _Q4, _GONE),
        _custom("qm_opt_concession", "qmp"),
        call_from(_DELETE, _ref("qm_product_inspect"), _Q2, _GONE),
        pred_step("qmp_q2_gone", "eq:0", _Q2),
        pred_step("qmp_decl", "same:qmp_decl", "need"),
    )
    title = "产品检验单：检验员、让步接收原因、核准人按单据模板要求"
    tags = frozenset(("new:qm_product_inspect", "new:qm_product_check", "src:production_order:qmp_mo", "stock",
                      "w:qm_product_check"))
    return CaseSpec("qm04-template-optional", title, _NEEDS_QMP, steps, True, optional=True, tags=tags,
                    routes=(_GEN, _UPD, _DELETE), observe=True)


QM_OPT_CLEANUP = {"qm03-template-optional": qmi_compensate, "qm04-template-optional": qmp_compensate}


def qm_opt_cases() -> list[CaseSpec]:
    return [_incoming_case(), _product_case()]
