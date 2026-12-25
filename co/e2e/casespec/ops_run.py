"""自定义步骤（Step.kind == "custom"，sql_name 是操作名）：只读检查、幂等键、带错误消息断言的拒绝调用、
生单前核对可退数量、比较 bag 里记下的回读值，以及不良品处理单入库的删除。"""

from __future__ import annotations

import importlib
import pkgutil
from collections.abc import Callable
from decimal import Decimal, InvalidOperation
from functools import lru_cache

from co.e2e import casespec
from co.e2e.casespec.assertutil import first_cell, status_problem
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.preds import judge_pred
from co.e2e.casespec.returns_misc_readback_sql import custom_sql
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import _make, auth_fields, focus_id, invoke


def _send(env: Env, route: str, extra: dict) -> tuple[int, dict]:
    fields = auth_fields(env)
    fields.update(extra)
    return invoke(env.client, route, fields)


def _made_id(payload: dict) -> int:
    raw = payload.get("id")
    if isinstance(raw, int) and not isinstance(raw, bool) and raw > 0:
        return raw
    return 0


def refuse(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    # 按构造器生成正文调用 step.route，要求状态码、错误码一致，且 message 含 fields 里的 text。
    args = dict(step.fields)
    if step.id_from != "none":
        focus_id(env, spec, step)
    body = _make(args["builder"])(env)
    status, payload = _send(env, step.route, body)
    bad = status_problem(status, payload, step.status, step.code)
    if bad:
        if status == 200 and _made_id(payload):
            # 本该被拒绝却建出了单据：先删掉再报失败。
            _send(env, "/v1/vouchers/delete", {"type": body["type"], "id": _made_id(payload)})
        return "FAIL", bad[:240]
    message = str(payload.get("message") or "")
    if args["text"] not in message:
        return "FAIL", "消息不含「" + args["text"] + "」：" + message[:160]
    return "PASS", f"{status} {payload.get('code')}"


def _cell(env: Env, spec: CaseSpec, name: str, doc: str) -> str:
    return first_cell(run_guarded(env, custom_sql(name, doc, env.bag), spec.name)).strip()


def room(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    # 生单前再核可退数量；挑单之后被别的用例占掉时记 SKIP（缺可用单据），不当成桥的失败。
    args = dict(step.fields)
    cell = _cell(env, spec, args["read"], focus_id(env, spec, step))
    try:
        left = Decimal(cell)
    except InvalidOperation:
        return "FAIL", "回读 " + (cell or "空")
    if left < Decimal(args["min"]):
        return "SKIP", "可退数量只剩 " + cell + "（挑单后被别的用例占用）"
    return "PASS", cell


def bag_compare(env: Env, _spec: CaseSpec, step: Step) -> tuple[str, str]:
    # 比较 bag 里先记下的回读值（例如生单后、删除前记的数），让删除先跑、断言后判。
    args = dict(step.fields)
    return judge_pred(env.bag.get(args["got"], ""), args["pred"], env.bag, env.operator_name)


def reject_drop(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    # 删除不良品处理单生成的产成品入库：200 时再核读取 404、处理单行已入库行数和标记回到 0；
    # 409 是文档写明的情形（U8 已自动关闭生产订单行），留给快照还原。
    made = env.made.get(spec.name, "")
    if not made.isdigit():
        return "FAIL", "没有新建的入库单"
    status, payload = _send(env, "/v1/vouchers/delete", {"type": "product_in", "id": int(made)})
    if status == 409:
        return "PASS", "409 " + str(payload.get("message") or "")[:120]
    if status != 200 or payload.get("deleted") is not True:
        return "FAIL", f"{status} {payload.get('code')} {payload.get('message')}"[:240]
    status, payload = _send(env, "/v1/vouchers/load", {"type": "product_in", "id": int(made)})
    if status != 404:
        return "FAIL", "删除后仍能读取"
    used = _cell(env, spec, "qmrej_used", made)
    flag = _cell(env, spec, "qmrej_flag", env.bag.get(spec.needs[0], ""))
    if used != "0" or flag != "0":
        return "FAIL", f"删除后入库行 {used or '空'}、已入库标记 {flag or '空'}，期望 0"
    return "PASS", "已删除并回退"


_OWN = {"refuse": refuse, "room": room, "bag_compare": bag_compare, "reject_drop": reject_drop}


@lru_cache(maxsize=1)
def _ops() -> dict[str, Callable[[Env, CaseSpec, Step], tuple[str, str]]]:
    """全部操作：本模块的，加上 casespec 各模块里名字以 _OPS 结尾的操作表。新用例在自己的模块里登记即可。"""
    ops = dict(_OWN)
    for info in pkgutil.iter_modules(casespec.__path__):
        module = importlib.import_module(f"{casespec.__name__}.{info.name}")
        for name, table in vars(module).items():
            if not name.endswith("_OPS") or not isinstance(table, dict):
                continue
            for key, op in table.items():
                if ops.setdefault(key, op) is not op:
                    raise RuntimeError(f"操作名重复：{key}（{info.name}）")
    return ops


def step_custom(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    op = _ops().get(step.sql_name)
    if op is None:
        return "FAIL", "未知步骤"
    try:
        return op(env, spec, step)
    except (KeyError, RuntimeError, ValueError) as exc:
        return "FAIL", str(exc)[:200]


def has_op(name: str) -> bool:
    return name in _ops()
