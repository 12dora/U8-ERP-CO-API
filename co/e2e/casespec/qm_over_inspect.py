"""产品报检单超生产订单数量：由 U8 按「产品报检控制方式」（QM iProInspectControlType）判断。

qm02-over-inspect：挑一条还有剩余的生产订单行，报检数量取「订单数量加存货允许超额，再多 1」→ 控制方式 2（严格控制）
  409 u8_rejected，累计报检不变 → 1（提示不控制）预演 200 → 0（不检查）预演 200、正式 200，累计报检超过订单数量 →
  删除报检单，累计报检回到原值 → 还原选项（flip_util.with_restore）。
qm02-hand-number：QM02 允许手工改号（VoucherNumber.bAllowHandWork=1）时由桥取号：严格控制下超量报检 409，编号流水不变 →
  不检查时预演、正式生成 200，流水只增加、单号不是占位号 → 删除 → 还原两个选项。
账套不按生产订单控制、挑不到数据或模板必输项填不了时 N/A。
"""

from __future__ import annotations

from co.e2e.casespec import flip_util as fu
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.qm_over_inspect_sql import (
    code_sql,
    declared_sql,
    hand_set_sql,
    hand_sql,
    over_option_set_sql,
    over_option_sql,
    over_pick_sql,
    serial_sql,
)
from co.e2e.casespec.qm_tpl import merge_head, required_defines, stuck_text

_GEN = "/v1/vouchers/generate"
_DELETE = "/v1/vouchers/delete"
_KIND = "qm_product_inspect"


def _set(env: Env, spec: CaseSpec, value: str) -> None:
    if fu.rowcount(env, spec, over_option_set_sql(value)) != 1:
        raise fu.Fail("没有改到产品报检控制方式选项")


def _restore(env: Env, spec: CaseSpec, value: str) -> str:
    return "" if fu.rowcount(env, spec, over_option_set_sql(value)) == 1 else "没有还原产品报检控制方式"


def _drop(env: Env, made: list[int]) -> str:
    if not made:
        return ""
    status, payload = fu.send(env, _DELETE, {"type": _KIND, "id": made[0]})
    return "" if status == 200 else "删除产品报检单失败：" + fu.brief(status, payload)


def _steps(env: Env, spec: CaseSpec, body: dict, made: list[int]) -> tuple[str, str]:
    line = str(body["lines"][0]["source_line_id"])
    base = fu.row(env, spec, declared_sql(line))
    _set(env, spec, "2")
    fu.refused(env, _GEN, body, (409, "u8_rejected", ""), "严格控制时超量报检")
    _set(env, spec, "1")
    fu.ok(env, _GEN, dict(body, dry_run=True), "提示不控制时超量报检预演")
    _set(env, spec, "0")
    fu.ok(env, _GEN, dict(body, dry_run=True), "不检查时超量报检预演")
    if fu.row(env, spec, declared_sql(line)) != base:
        raise fu.Fail("拒绝和预演之后累计报检数量变了")
    doc = fu.ok(env, _GEN, body, "不检查时超量报检").get("id")
    if type(doc) is not int or doc <= 0:
        raise fu.Fail("响应没有新单据 id")
    made.append(doc)
    after = fu.row(env, spec, declared_sql(line))
    if len(after) != 2 or after[1] != "1":
        raise fu.Fail(f"报检后累计报检应超过订单数量，实际 {after}")
    fu.ok(env, _DELETE, {"type": _KIND, "id": doc}, "删除产品报检单")
    made.clear()
    if fu.row(env, spec, declared_sql(line)) != base:
        raise fu.Fail("删除后累计报检数量没有回到原值")
    return "PASS", f"生产订单行 {line}：严格控制 409，提示不控制和不检查可超量报检 {body['lines'][0]['quantity']}，删除后回退"


def _prepare(env: Env, spec: CaseSpec) -> tuple[str, dict]:
    """返回原控制方式和超量报检的请求；不能跑时返回原因和空请求。"""
    option = fu.row(env, spec, over_option_sql())
    if len(option) != 2 or option[0] not in ("0", "1", "2") or option[1] != "1":
        return f"账套不按生产订单控制产品报检，或读不到选项：{option}", {}
    parts = fu.row(env, spec, over_pick_sql())
    if len(parts) != 3:
        return "挑不到已审核、要检验、还有剩余可报检的生产订单行", {}
    fill, stuck = required_defines(env, spec, 352)
    if stuck:
        return stuck_text(352, stuck), {}
    body: dict = {"type": _KIND, "id": int(parts[0]), "lines": [{"source_line_id": int(parts[1]), "quantity": int(parts[2])}]}
    if fill:
        body["head"] = merge_head({}, fill)
    return option[0], body


def qm02_over_inspect(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    option, body = _prepare(env, spec)
    if not body:
        return "N/A", option
    made: list[int] = []
    undos = (("删除产品报检单", lambda: _drop(env, made)), ("还原产品报检控制方式", lambda: _restore(env, spec, option)))
    return fu.with_restore(lambda: _steps(env, spec, body, made), undos)


def _set_hand(env: Env, spec: CaseSpec, value: str) -> str:
    return "" if fu.rowcount(env, spec, hand_set_sql(value)) == 1 else "没有改到产品报检单的手工改号选项"


def _hand_steps(env: Env, spec: CaseSpec, body: dict, made: list[int]) -> tuple[str, str]:
    problem = _set_hand(env, spec, "1")
    if problem:
        raise fu.Fail(problem)
    _set(env, spec, "2")
    serial = fu.row(env, spec, serial_sql())
    fu.refused(env, _GEN, body, (409, "u8_rejected", ""), "严格控制时超量报检")
    if fu.row(env, spec, serial_sql()) != serial:
        raise fu.Fail("数量被拒绝时占用了编号流水")
    _set(env, spec, "0")
    payload = fu.ok(env, _GEN, body, "允许手工改号时报检")
    doc = payload.get("id")
    if type(doc) is not int or doc <= 0:
        raise fu.Fail("响应没有新单据 id")
    made.append(doc)
    if fu.row(env, spec, serial_sql()) == serial:
        raise fu.Fail("生成报检单后编号流水没有增加")
    code = str(payload.get("code") or "")
    if not code or fu.row(env, spec, code_sql(str(doc))) != [code, "0"]:
        raise fu.Fail(f"单号 {code or '空'} 与表里不符，或仍是占位号")
    fu.ok(env, _DELETE, {"type": _KIND, "id": doc}, "删除产品报检单")
    made.clear()
    return "PASS", "允许手工改号：数量被拒绝时编号流水不变，生成时取号并写入单据，已删除"


def qm02_hand_number(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    option, body = _prepare(env, spec)
    if not body:
        return "N/A", option
    hand = fu.row(env, spec, hand_sql())
    if hand not in (["0"], ["1"]):
        return "N/A", f"读不到产品报检单的编号规则：{hand}"
    made: list[int] = []
    undos = (
        ("删除产品报检单", lambda: _drop(env, made)),
        ("还原产品报检控制方式", lambda: _restore(env, spec, option)),
        ("还原手工改号选项", lambda: _set_hand(env, spec, hand[0])),
    )
    return fu.with_restore(lambda: _hand_steps(env, spec, body, made), undos)


QM_OVER_OPS = {"qm02_over_inspect": qm02_over_inspect, "qm02_hand_number": qm02_hand_number}


def qm_over_cases() -> list[CaseSpec]:
    titles = {
        "qm02-over-inspect": "产品报检单超生产订单数量：U8 严格控制时拒绝，提示不控制和不检查时可报检，删除后回退",
        "qm02-hand-number": "产品报检单允许手工改号：数量被拒绝时不占用编号流水，生成时按编号规则取号",
    }
    tags = frozenset(("new:qm_product_inspect", "w:production_order", "stock"))
    steps = {name: Step("custom", sql_name=name.replace("-", "_"), id_from="none") for name in titles}
    return [CaseSpec(name, titles[name], (), (steps[name],), True, tags=tags, routes=(_GEN, _DELETE)) for name in titles]
