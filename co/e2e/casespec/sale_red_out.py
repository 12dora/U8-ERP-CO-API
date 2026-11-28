"""红字销售出库参照退货单（sale_out ← sale_return）。

sale-red-out：蓝字发货行 → 未开票退货单（退 1 个）→ 未审核时生红字出库 409 → 审核退货单 → 记下退货行累计出库数量 →
  整张生成红字销售出库（来源发货单、cDLCode 为退货单 DLID、1 行 −1）→ 退货行累计出库数量（带符号）减 1 →
  vouchers/load 读得到 → 删除出库单 → 累计出库数量回到原值 → 弃审并删除退货单。
  生成类步骤一返回 200 就先把单据 id 存进 bag（Step.early），再核对断言，所以断言失败时 RO_CLEANUP 也找得到：
  尽力删出库单、弃审并删退货单，删不掉的留给快照还原。

挑单与回读 SQL 在 sale_red_out_sql。接线：RO_BUILDERS / RO_PACKS / has_ro / ro_sql / ro_samples 汇到 wiring，
ro_cases() 进 catalog，RO_CLEANUP 进 runner._CLEANUP。
"""

from __future__ import annotations

import re

from co.client.u8co_client import U8CoError
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, apply_step, call_from, early_keep, keep_step, pred_step, stash_step

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_ID = re.compile(r"^[1-9][0-9]{0,9}\Z")
_INT_MAX = 2147483647
_RET, _OUT = "bag:ro_ret", "bag:ro_out"
_ON = (("verified_by", "$opname"),)
_OFF = (("verified_by", ""),)
_OK_GONE = (("deleted", "true"),)
_CONFLICT = (409, "state_mismatch")


# ---- 正文 ----


def _id(raw: str, label: str) -> int:
    if _ID.fullmatch(raw or "") is None or int(raw) > _INT_MAX:
        raise ValueError(label)
    return int(raw)


def ro_return(env: Env) -> dict:
    # 参照蓝字发货行退 1 个（未开票退货）。
    line = {"source_line_id": _id(env.bag.get("ro_line", ""), "发货行 id 不合法"), "quantity": 1}
    return {"type": "sale_return", "id": _id(env.focus, "单据 id 不合法"), "lines": [line]}


def ro_out(env: Env) -> dict:
    # 整张退货单生成红字销售出库（不带 lines，按退货行剩余）。
    return {"type": "sale_out", "id": _id(env.focus, "单据 id 不合法"), "source_type": "sale_return"}


RO_BUILDERS = {"ro_return": ro_return, "ro_out": ro_out}


# ---- 用例 ----


def _ref(kind: str, *extra: tuple[str, str]) -> tuple:
    return (("type", kind), ("id", "$id")) + extra


def _made(kind: str, *extra: tuple[str, str]) -> tuple:
    return (("type", kind), ("code", "$nonempty")) + extra


def _return_steps() -> tuple:
    return (
        early_keep(apply_step(_GEN, "ro_return", "need", _made("sale_return")), "ro_ret"),
        keep_step("ro_ret"),
        # 未审核的退货单必须 409；若意外 200，生成的出库单也要进补偿。
        early_keep(apply_step(_GEN, "ro_out", _RET, (), _CONFLICT), "ro_out"),
        call_from(_VERIFY, _ref("sale_return", ("action", "verify")), _RET, _ON),
        stash_step("ro_outq", "ro_outq", _RET),
    )


def _out_steps() -> tuple:
    # ids 为空：只生成一张出库单（多张时响应带 ids，断言失败，补偿逐张清理）。
    made = _made("sale_out", ("source_type", "sale_return"), ("lines", "1"), ("ids", ""))
    return (
        early_keep(apply_step(_GEN, "ro_out", _RET, made), "ro_out"),
        keep_step("ro_out"),
        # 来源 发货单|cDLCode 是退货单 DLID|数量合计。
        pred_step("ro_shape", "eq:1|1|-1.0000", _OUT),
        # 退货行累计出库数量是带符号的（负数）：生成后少 1，删除后回到原值。
        pred_step("ro_outq", "shift:-1:ro_outq", _RET),
        # lines#len 是响应断言，不是请求字段（vouchers/load 的请求白名单不收它）。
        call_from(_LOAD, _ref("sale_out"), _OUT, (("lines#len", "1"),)),
        call_from(_DELETE, _ref("sale_out"), _OUT, _OK_GONE),
        pred_step("ro_gone", "eq:0", _OUT),
        pred_step("ro_outq", "same:ro_outq", _RET),
        call_from(_VERIFY, _ref("sale_return", ("action", "unverify")), _RET, _OFF),
        call_from(_DELETE, _ref("sale_return"), _RET, _OK_GONE),
    )


def _case() -> CaseSpec:
    title = "退货单生成红字销售出库：负数量、退货行累计出库（负）回写，读取，删除后回写退回，删退货单"
    tags = frozenset(
        ("new:sale_return", "new:dispatch", "new:sale_out", "src:dispatch:ro_src", "w:sale_return", "w:sale_out", "stock")
    )
    steps = _return_steps() + _out_steps()
    return CaseSpec(
        "sale-red-out", title, ("ro_src", "ro_line"), steps, True, optional=True, tags=tags,
        routes=(_GEN, _VERIFY, _LOAD, _DELETE),
    )


# ---- 补偿 ----


def _send(env: Env, route: str, extra: dict) -> int:
    # steps 经 wiring 引用本模块的构造器，放到调用时再引入，避免循环引用。
    from co.e2e.casespec.steps import auth_fields, invoke

    fields = auth_fields(env)
    fields.update(extra)
    return invoke(env.client, route, fields)[0]


def _drop(env: Env, raw: str, kind: str, unverify: bool) -> str:
    if _ID.fullmatch(raw or "") is None:
        return ""
    ref = {"type": kind, "id": int(raw)}
    try:
        if unverify:
            _send(env, _VERIFY, dict(ref, action="unverify"))
        status = _send(env, _DELETE, ref)
    except (U8CoError, OSError, RuntimeError, ValueError) as exc:
        return f"{kind} {raw} 补偿出错：{str(exc)[:60]}"
    if status in (200, 404):
        return f"{kind} {raw} 已清理"
    return f"{kind} {raw} 返回 {status}，留给快照还原"


def _ids(env: Env, key: str) -> list[str]:
    # bag[key] 与 bag[key_all]（Step.early 登记的全部）去重，保持顺序。
    raws = [env.bag.get(key, "")] + env.bag.get(key + "_all", "").split(",")
    return list(dict.fromkeys(raw for raw in raws if raw))


def ro_compensate(env: Env, _case_name: str) -> str:
    # 尽力而为：先逐张删红字出库单（未审核），再弃审并删除退货单。出库单删不掉时退货单也删不掉，留给快照还原。
    plan = [(raw, "sale_out", False) for raw in _ids(env, "ro_out")]
    plan += [(raw, "sale_return", True) for raw in _ids(env, "ro_ret")]
    notes = [_drop(env, raw, kind, unverify) for raw, kind, unverify in plan]
    text = "；".join(note for note in notes if note)
    return text or "没有新建的单据"


RO_CLEANUP = {"sale-red-out": ro_compensate}


def ro_cases() -> list[CaseSpec]:
    return [_case()]
