"""领料申请单（material_app），全程自建自删。

material-app-cycle：日期格式不对 400 → 新建（一行）→ 读取 → 改数量并加一行 → 审核（不生单）→ 已审核删除 409 → 弃审 → 删除。
material-app-generate：参照生产订单子件生成领料申请单（子件已申请数量 +1、行带子件关联）→ 修改 409（参照生产订单的不能改）
  → 审核 → 参照申请单生成材料出库单（出库行带申请单行、申请单行累计出库 1、子件已领量 +1）→ 有下游时弃审 409
  → 删除材料出库单（累计出库回 0、已领量回原值）→ 弃审并删除申请单（子件已申请数量回到原值）。

挑单与回读 SQL 在 material_app_sql。接线：MA_BUILDERS / MA_PACKS / has_ma / ma_sql / ma_samples 汇到 wiring 模块，
ma_cases() 进 catalog；MA_CLEANUP 是用例中途失败时的补偿（先删材料出库单，再弃审并删除申请单）。
收发类别取测试数据 stock.material_out_rd（没配置记 SKIP）。
"""

from __future__ import annotations

import re

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step, apply_step, call_from, call_made, keep_step, pred_step, stash_step
from co.e2e.casespec.qm_write import _compensate
from co.e2e.testdata import MATERIAL_OUT_RD
from co.e2e.testdata import value as td

_KIND = "material_app"
_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_GEN = "/v1/vouchers/generate"
_LOAD = "/v1/vouchers/load"
_ID = re.compile(r"^[1-9][0-9]{0,9}\Z")
_TOKEN = re.compile(r"^[0-9A-Za-z._-]{1,30}\Z")
_INT_MAX = 2147483647
_APP, _OUT = "bag:ma_mo_app", "bag:ma_out"
MEMO = "CO桥回归"
MEMO_UPD = "CO桥回归改"


# ---- 正文 ----


def _code(env: Env, key: str) -> str:
    raw = (env.bag.get(key) or "").strip()
    if _TOKEN.fullmatch(raw) is None:
        raise ValueError("挑单编码不合法：" + key)
    return raw


def _id(raw: str, label: str) -> int:
    if _ID.fullmatch(raw or "") is None or int(raw) > _INT_MAX:
        raise ValueError(label)
    return int(raw)


def ma_new(env: Env) -> dict:
    head = {"dDate": env.today, "cDepCode": _code(env, "ma_dep"), "cRdCode": td(MATERIAL_OUT_RD), "cMemo": MEMO}
    line = {"cInvCode": _code(env, "ma_inv"), "iQuantity": 1, "cWhCode": _code(env, "ma_wh")}
    return {"type": _KIND, "head": head, "lines": [line]}


def ma_bad_date(env: Env) -> dict:
    body = ma_new(env)
    body["head"]["dDate"] = "bad-date"
    return body


def ma_upd_mo(env: Env) -> dict:
    return {"type": _KIND, "id": _id(env.focus, "单据 id 不合法"), "head": {"cMemo": MEMO_UPD}}


def ma_upd(env: Env) -> dict:
    changed = {"op": "update", "line_id": _id(env.bag.get("ma_line", ""), "行 id 不合法"), "iQuantity": 2}
    added = {"op": "add", "cInvCode": _code(env, "ma_inv2"), "iQuantity": 1, "cWhCode": _code(env, "ma_wh")}
    return {"type": _KIND, "id": _id(env.focus, "单据 id 不合法"), "head": {"cMemo": MEMO_UPD}, "lines": [changed, added]}


def ma_gen_mo(env: Env) -> dict:
    # 参照生产订单（id 是 MoId）的一个领料子件，申请 1 个主计量单位；仓库取挑单的仓库。
    line = {"source_line_id": _id(env.bag.get("mo_alloc_line", ""), "子件 id 不合法"), "quantity": 1}
    head = {"cWhCode": _code(env, "mo_alloc_wh"), "dDate": env.today, "cMemo": MEMO}
    return {"type": _KIND, "id": _id(env.focus, "单据 id 不合法"), "source_type": "production_order", "head": head,
            "lines": [line]}


def ma_gen_out(env: Env) -> dict:
    line = {"source_line_id": _id(env.bag.get("ma_mo_line", ""), "行 id 不合法"), "quantity": 1}
    head = {"cWhCode": _code(env, "mo_alloc_wh"), "cRdCode": td(MATERIAL_OUT_RD), "dDate": env.today, "cMemo": MEMO}
    return {"type": "material_out", "id": _id(env.focus, "单据 id 不合法"), "source_type": _KIND, "head": head,
            "lines": [line]}


MA_BUILDERS = {
    "ma_new": ma_new, "ma_bad_date": ma_bad_date, "ma_upd": ma_upd, "ma_upd_mo": ma_upd_mo, "ma_gen_mo": ma_gen_mo,
    "ma_gen_out": ma_gen_out,
}


# ---- 用例 ----


def _ref(kind: str, *extra: tuple[str, str]) -> tuple:
    return (("type", kind), ("id", "$id")) + extra


_OK = (("ok", "true"),)
_GONE = (("deleted", "true"),)
_CONFLICT = (409, "state_mismatch")
_ROUTES = (_CREATE, _UPDATE, _VERIFY, _DELETE, _GEN)


def _cycle_case() -> CaseSpec:
    steps = (
        apply_step(_CREATE, "ma_bad_date", "none", (), (400, "bad_request")),
        Step("create", sql_name="ma_new", checks=(("type", _KIND), ("code", "$nonempty"), ("state.verified", "false"))),
        keep_step("ma_id"),
        call_made(_LOAD, _ref(_KIND), (("type", _KIND), ("state.verified", "false"))),
        stash_step("ma_line", "ma_line"),
        apply_step(_UPDATE, "ma_upd", "made", _OK),
        pred_step("ma_rows", "eq:2"),
        pred_step("ma_qty", "eq:3.0000"),
        call_made(_VERIFY, _ref(_KIND, ("action", "verify")), _OK),
        call_made(_DELETE, _ref(_KIND), (), 409, "state_mismatch"),
        call_made(_VERIFY, _ref(_KIND, ("action", "unverify")), _OK),
        call_made(_DELETE, _ref(_KIND), _GONE),
        pred_step("ma_gone", "eq:0"),
    )
    title = "领料申请单新建、改数量加行、审核（不生单）、已审核删除 409、弃审后删除"
    tags = frozenset(("new:material_app", "w:material_app"))
    needs = ("ma_wh", "ma_inv", "ma_inv2", "ma_dep")
    opts = {"optional": True, "data": (MATERIAL_OUT_RD,), "tags": tags, "routes": _ROUTES[:4]}
    return CaseSpec("material-app-cycle", title, needs, steps, True, **opts)


def _generate_case() -> CaseSpec:
    app = (("type", _KIND), ("code", "$nonempty"), ("source_type", "production_order"), ("lines", "1"))
    out = (("type", "material_out"), ("code", "$nonempty"), ("source_type", _KIND), ("lines", "1"))
    steps = (
        stash_step("ma_req", "ma_req", "need"),
        apply_step(_GEN, "ma_gen_mo", "need", app),
        keep_step("ma_mo_app"),
        pred_step("ma_req", "plus1:ma_req", "need"),
        pred_step("ma_mo_link", "eq:1", _APP),
        stash_step("ma_line", "ma_mo_line", _APP),
        apply_step(_UPDATE, "ma_upd_mo", _APP, (), _CONFLICT),
        call_from(_VERIFY, _ref(_KIND, ("action", "verify")), _APP, _OK),
        stash_step("ma_iss", "ma_iss", "need"),
        apply_step(_GEN, "ma_gen_out", _APP, out),
        keep_step("ma_out"),
        pred_step("ma_out_link", "eq:1", _OUT),
        pred_step("ma_out_qty", "eq:1.0000", _APP),
        pred_step("ma_iss", "plus1:ma_iss", "need"),
        call_from(_VERIFY, _ref(_KIND, ("action", "unverify")), _APP, (), _CONFLICT),
        call_from(_DELETE, _ref("material_out"), _OUT, _GONE),
        pred_step("ma_out_qty", "eq:0.0000", _APP),
        pred_step("ma_iss", "same:ma_iss", "need"),
        call_from(_VERIFY, _ref(_KIND, ("action", "unverify")), _APP, _OK),
        call_from(_DELETE, _ref(_KIND), _APP, _GONE),
        pred_step("ma_req", "same:ma_req", "need"),
    )
    title = "领料申请单参照生产订单、材料出库参照领料申请单：回写已申请与累计出库、有下游不能弃审、删除后回退"
    tags = frozenset(("new:material_app", "w:material_app", "new:material_out", "w:material_out", "stock"))
    needs = ("mo_alloc", "mo_alloc_line", "mo_alloc_wh")
    opts = {"optional": True, "data": (MATERIAL_OUT_RD,), "tags": tags, "routes": (_UPDATE, _VERIFY, _DELETE, _GEN)}
    return CaseSpec("material-app-generate", title, needs, steps, True, **opts)


# ---- 补偿 ----


def ma_cycle_compensate(env: Env, _case: str) -> str:
    return _compensate(env, (("ma_id", _KIND, True),))


def ma_gen_compensate(env: Env, _case: str) -> str:
    return _compensate(env, (("ma_out", "material_out", False), ("ma_mo_app", _KIND, True)))


MA_CLEANUP = {"material-app-cycle": ma_cycle_compensate, "material-app-generate": ma_gen_compensate}


def ma_cases() -> list[CaseSpec]:
    return [_cycle_case(), _generate_case()]
