"""合并检验的检验单按合并明细生成不良品处理单；来料检验单合并检验。

qm-merged-reject-cycle：两条生产订单行各报检 1 个 → 合并检验，每条不良 1 → 审批通过。
qm03-merge-cycle：采购订单到货 2 个 → 同一到货行分两张来料报检单各报 1 个 → 来料合并检验，每条不良 1 → 审批通过。
两个用例之后相同（_rejects）：来源行给检验单 ID 400 → 参照第一条明细生成处理单，响应与 vouchers/load 的 merge_sources
  显示该明细已生成、另一条待处理 → 同一明细再生单 409 → 审核、弃审（受审批流控制时经审批流提交、同意、弃审、撤销，审批流没有发布时跳过）→ 参照第二条明细生成 → 删除两张处理单，明细标记回到 0 →
  检验单弃审、撤销提交后倒序删除，来源报检行累计检验回到 0。
账套没有发布检验单的审批流、挑不到数据或模板必输项填不了时 N/A。清理按建的倒序（_guard）。
"""

from __future__ import annotations

from dataclasses import replace

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_merge import _fill, _Pick, _refused
from co.e2e.casespec.qm_merge_reject_sql import arrival_line_sql, check_inv_sql, detail_flags_sql, reject_link_sql
from co.e2e.casespec.qm_merge_sql import line_sql, pick_sql, sources_sql
from co.e2e.casespec.qm_reject import INCOMING, PRODUCT, Flow, Pick, body, choices
from co.e2e.casespec.qm_reject import _Fail as _RejectFail
from co.e2e.casespec.qm_tpl import merge_head
from co.e2e.casespec.qm_wf_cycles import Target, _act, _agree, _not_ready
from co.e2e.casespec.qm_write_sql import NO_DEFINE, qmi_def_sql, qmi_src_sql, qmp_def_sql
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_LOAD = "/v1/vouchers/load"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_WF = "/v1/workflow/"


def _need(run: _Run, flow: Flow) -> Pick:
    why = _not_ready(run.env, run.spec, flow.check_biz)
    base, short = choices(run.env, run.spec, flow)
    if why or base is None:
        raise _NotApplicable(why or short)
    return base


def inspected(run: _Run, kind: str, source: tuple[str, str], fill: dict[str, str], qty: int = 1) -> tuple[int, str]:
    """参照到货行 / 生产订单行报检 qty 个（按选项自动审核）；返回报检单 ID、表体 AUTOID。"""
    request: dict = {"type": kind, "id": int(source[0]), "lines": [{"source_line_id": int(source[1]), "quantity": qty}]}
    if fill:
        request["head"] = merge_head({}, fill)
    payload = run.ok(_GEN, request, "生成报检单")
    doc = int(payload["id"])
    run.drop(kind, doc)
    if not (payload.get("state") or {}).get("verified"):
        raise _NotApplicable("报检单没有按选项自动审核，不能参照生成检验单")
    return doc, run.cell(line_sql(str(doc)))


def _inspect(run: _Run, kind: str, source: tuple[str, str], fill: dict[str, str]) -> str:
    return inspected(run, kind, source, fill)[1]


def _head(run: _Run, project: str, person: str, vt: int, defines: str) -> dict:
    head: dict = {"cCheckPersonCode": person, "project_code": project}
    for number, value in zip(("11", "12", "13"), run.cell(defines).split("|"), strict=False):
        if value and value != NO_DEFINE:
            head["chDefine" + number] = safe_lot(value)
    return merge_head(head, _fill(run, vt))


def _merged(run: _Run, flow: Flow, lines: list[str], head: dict) -> int:
    request = {"type": flow.source, "source_ids": [int(line) for line in lines], "head": head,
               "lines": [{"quantity": 1, "fDisQuantity": 1}, {"quantity": 1, "fDisQuantity": 1}]}
    check = run.made(_GEN, request, "合并检验")
    run.drop(flow.source, check)
    _approved(run, flow.source, flow.check_biz, check)
    return check


def _open(rows: object) -> list[tuple[int, float]]:
    if not isinstance(rows, list) or len(rows) != 2:
        raise _Fail(f"merge_sources 应为 2 项，实际 {rows!r}"[:200])
    return [(int(row["source_line_id"]), float(row["reject_remaining"])) for row in rows]


def _approved(run: _Run, kind: str, biz: str, doc: int) -> None:
    """提交并同意到通过；清理栈依次记下撤销提交、弃审。"""
    at = Target(run.env, run.spec, kind, biz, doc)
    run.undo.append((_WF + "withdraw", {"type": kind, "id": doc}, "撤销提交"))
    try:
        _act(at, "submit", "in_approval")
        _agree(at)
    except _RejectFail as exc:  # _guard 只认 stock_plus 的 _Fail
        raise _Fail(str(exc)) from exc
    run.undo.append((_WF + "abandon", {"type": kind, "id": doc}, "弃审"))


def _audit(run: _Run, flow: Flow, doc: int, controlled: bool) -> None:
    if controlled:
        if not _not_ready(run.env, run.spec, flow.biz):  # 审批流没有发布时提交不了，跳过
            _approved(run, flow.kind, flow.biz, doc)
            run.settle(2)
        return
    for action in ("verify", "unverify"):
        run.ok(_VERIFY, {"type": flow.kind, "id": doc, "action": action}, f"处理单 {action}")


def _reject(run: _Run, flow: Flow, picked: Pick, detail: int, want: list[float]) -> None:
    request = body(flow, picked)
    request["lines"][0]["source_line_id"] = detail
    dry = run.ok(_GEN, {**request, "dry_run": True}, f"预演参照合并明细 {detail} 生成不良品处理单")
    given = (dry.get("detail") or {}).get("input") or {}
    if not given.get("head") or len(given.get("lines") or []) != 1:
        raise _Fail("能读取检验单的操作员预演应返回 input 的表头和 1 行表体")
    payload = run.ok(_GEN, request, f"参照合并明细 {detail} 生成不良品处理单")
    doc = int(payload["id"])
    run.drop(flow.kind, doc)
    left = [qty for _, qty in _open(payload.get("merge_sources"))]
    if left != want:
        raise _Fail(f"生成后各明细待处理数量应为 {want}，实际 {left}")
    link = run.cell(reject_link_sql(str(doc)))
    if link != f"1|{detail}|1.0000|1|1":
        raise _Fail(f"处理单回读应为 1|{detail}|1.0000|1|1，实际 {link or '空'}")
    _refused(run, request, 409, "同一合并明细再生成处理单")
    _audit(run, flow, doc, bool((payload.get("wf") or {}).get("controlled")))


def _rejects(run: _Run, flow: Flow, base: Pick, check: int, lines: list[str]) -> tuple[str, str]:
    ref = str(check)
    picked = replace(base, check=check, qty=1, inv=safe_lot(run.cell(check_inv_sql(ref))))
    _refused(run, body(flow, picked), 400, "来源行给检验单 ID")
    loaded = run.ok(_LOAD, {"type": flow.source, "id": check}, "读取合并检验单")
    details = _open(loaded.get("merge_sources"))
    if [qty for _, qty in details] != [1.0, 1.0]:
        raise _Fail(f"两条明细待处理数量应都是 1，实际 {details}")
    _reject(run, flow, picked, details[0][0], [0.0, 1.0])
    _reject(run, flow, picked, details[1][0], [0.0, 0.0])
    run.settle(1)
    flags = run.cell(detail_flags_sql(ref))
    if flags != "10":
        raise _Fail(f"删除第二张处理单后明细标记应为 10，实际 {flags}")
    run.settle(1)
    flags = run.cell(detail_flags_sql(ref))
    if flags != "00":
        raise _Fail(f"删除两张处理单后明细标记应为 00，实际 {flags}")
    run.settle(3)
    after = run.cell(sources_sql(lines[0], lines[1]))
    if after != "0.0000|0|0.0000|0":
        raise _Fail(f"删除检验单后两条报检行应回到 0.0000|0|0.0000|0，实际 {after}")
    return "PASS", f"检验单 {check}：两条合并明细各生成一张处理单，标记与来源在删除后全部回退"


def _checked(run: _Run, flow: Flow, base: Pick, lines: list[str], head: dict) -> tuple[str, str]:
    try:
        return _rejects(run, flow, base, _merged(run, flow, lines, head), lines)
    except _RejectFail as exc:
        raise _Fail(str(exc)) from exc


def _product_body(run: _Run) -> tuple[str, str]:
    base = _need(run, PRODUCT)
    parts = run.pick(pick_sql(), 6)
    if parts is None:
        return "N/A", "挑不到两条同存货、同辅计量单位、要检验且有剩余的已审核生产订单行"
    pick = _Pick(parts)
    fill = _fill(run, 352)
    head = _head(run, pick.project, pick.person, 354, qmp_def_sql())
    lines = [_inspect(run, "qm_product_inspect", source, fill)
             for source in ((pick.mo_a, pick.line_a), (pick.mo_b, pick.line_b))]
    return _checked(run, PRODUCT, base, lines, head)


def arrive(run: _Run, parts: list[str], qty: int = 2) -> tuple[str, str]:
    """参照采购订单行（订单 ID、行 ID、仓库）到货 qty 个并审核；返回到货单 ID、到货行 Autoid。"""
    request = {"type": "arrival", "id": int(safe_id(parts[0])), "head": {"cWhCode": safe_lot(parts[2])},
               "lines": [{"source_line_id": int(safe_id(parts[1])), "quantity": qty}]}
    arrival = run.made(_GEN, request, "采购订单生成到货单")
    run.drop("arrival", arrival)
    run.ok(_VERIFY, {"type": "arrival", "id": arrival, "action": "verify"}, "审核到货单")
    run.unverify("arrival", arrival)
    return (str(arrival), run.cell(arrival_line_sql(str(arrival))).partition("|")[0])


def _incoming_body(run: _Run) -> tuple[str, str]:
    base = _need(run, INCOMING)
    parts = run.pick(qmi_src_sql(), 5)
    if parts is None:
        return "N/A", "挑不到要来料检验、剩余可到货不少于 2 的已审核采购订单行"
    fill = _fill(run, 351)
    head = _head(run, safe_lot(parts[3]), safe_lot(parts[4]), 353, qmi_def_sql())
    source = arrive(run, parts)
    lines = [_inspect(run, "qm_incoming_inspect", source, fill) for _ in range(2)]
    return _checked(run, INCOMING, base, lines, head)


def qm_merged_reject_cycle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _product_body)


def qm03_merge_cycle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _incoming_body)


QM_MERGE_REJECT_OPS = {"qm_merged_reject_cycle": qm_merged_reject_cycle, "qm03_merge_cycle": qm03_merge_cycle}


def _case(name: str, title: str, op: str, kinds: tuple[str, ...]) -> CaseSpec:
    routes = (_GEN, _LOAD, _VERIFY, _DELETE, *(_WF + act for act in ("submit", "approve", "abandon", "withdraw")))
    tags = frozenset(("stock", "wf", *("new:" + kind for kind in kinds)))
    return CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, tags=tags, routes=routes)


def qm_merge_reject_cases() -> list[CaseSpec]:
    return [
        _case("qm-merged-reject-cycle", "产品合并检验按合并明细各生成一张不良品处理单，重复 409，删除后标记与来源回退",
              "qm_merged_reject_cycle", ("qm_product_inspect", "qm_product_check", "qm_product_reject")),
        _case("qm03-merge-cycle", "来料检验单合并检验，按合并明细生成来料不良品处理单，删除后标记与来源回退",
              "qm03_merge_cycle", ("arrival", "qm_incoming_inspect", "qm_incoming_check", "qm_incoming_reject")),
    ]
