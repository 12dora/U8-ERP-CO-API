"""组装单、拆卸单（USERPCO.VoucherCO，单据类型 13 / 14）和到货拒收单（到货单 iBillType=2），全程自建自删。

assembly-cycle / disassembly-cycle：新建（一行套件、一行散件，配套件由桥按套件行补）→ 改表头和散件行的备注 →
  加一行散件（op add）→ 同一请求删掉这行散件、删套件行再加一行套件（op delete + add）→
  审核（生成其他出库、其他入库各一张，cSource=组装 / 拆卸）→ 已审核删除 409 → 弃审（生成的两张随之删除）→ 删除。
  组装：套件入库、散件出库；拆卸：套件出库、散件入库（挑出的两种存货在该仓库都有现存量）。
arrival-reject-cycle：新建无来源蓝字到货单 3 个并审核 → 参照它生成到货拒收单 2 个（原行累计拒收 +2，拒收单红字、挂原行）→
  超出可拒收数量 409 → 蓝字到货单弃审 409 → 拒收单改成 1 个（累计拒收 1）→ 审核、弃审 → 删除（累计拒收 0）→
  蓝字到货单弃审、删除。账套打开「普通业务必有订单」时挑不出主数据，记 N/A。

挑单与回读 SQL 在 assem_reject_sql。接线：AR_BUILDERS / AR_PACKS / has_ar / ar_sql / ar_samples 汇到 wiring 模块，
ar_cases() 进 catalog；AR_CLEANUP 是用例中途失败时的补偿。
"""

from __future__ import annotations

import re

from co.e2e.casespec.assem_reject_sql import MEMO_UPD
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import (
    CaseSpec,
    Step,
    apply_step,
    call_from,
    call_made,
    early_keep,
    keep_step,
    pred_step,
    stash_step,
)
from co.e2e.casespec.qm_write import _compensate

_CREATE = "/v1/vouchers/create"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_GEN = "/v1/vouchers/generate"
_LOAD = "/v1/vouchers/load"
_ROUTES = (_CREATE, _UPDATE, _VERIFY, _DELETE)
_ID = re.compile(r"^[1-9][0-9]{0,9}\Z")
_TOKEN = re.compile(r"^[0-9A-Za-z._-]{1,30}\Z")
_INT_MAX = 2147483647
MEMO = "CO桥回归"
_ARR = "bag:arj_arr"
_REJ = "bag:arj_rej"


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


def _kit_body(env: Env, kind: str) -> dict:
    # 组装：套件取 asm_b、散件取 asm_a（散件出库，asm_a 是现存量较多的那个）；拆卸反过来（套件出库）。
    kit, part = ("asm_b", "asm_a") if kind == "assembly" else ("asm_a", "asm_b")
    wh = _code(env, "asm_wh")
    head = {"dAVDate": env.today, "cDepCode": _code(env, "asm_dep"), "cAVMemo": MEMO}
    lines = [
        {"cInvCode": _code(env, kit), "cWhCode": wh, "bAVType": "套件", "iAVQuantity": 1},
        {"cInvCode": _code(env, part), "cWhCode": wh, "bAVType": "散件", "iAVQuantity": 1},
    ]
    return {"type": kind, "head": head, "lines": lines}


def _kit_upd(env: Env, kind: str) -> dict:
    line = {"op": "update", "line_id": _id(env.bag.get("asm_line", ""), "行 id 不合法"), "cbMemo": MEMO_UPD}
    return {"type": kind, "id": _id(env.focus, "单据 id 不合法"), "head": {"cAVMemo": MEMO_UPD}, "lines": [line]}


def _kit_add(env: Env, kind: str) -> dict:
    # op add：加一行散件（同散件存货），走克隆空行的新增路径。
    part = "asm_a" if kind == "assembly" else "asm_b"
    line = {"op": "add", "cInvCode": _code(env, part), "cWhCode": _code(env, "asm_wh"), "bAVType": "散件",
            "iAVQuantity": 1}
    return {"type": kind, "id": _id(env.focus, "单据 id 不合法"), "lines": [line]}


def _kit_swap(env: Env, kind: str) -> dict:
    # 同一请求：删掉刚加的散件行，删套件行再新增一行套件（文档里换套件的做法，存货不变）。
    kit = "asm_b" if kind == "assembly" else "asm_a"
    lines = [
        {"op": "delete", "line_id": _id(env.bag.get("asm_added", ""), "行 id 不合法")},
        {"op": "delete", "line_id": _id(env.bag.get("asm_kitline", ""), "行 id 不合法")},
        {"op": "add", "cInvCode": _code(env, kit), "cWhCode": _code(env, "asm_wh"), "bAVType": "套件", "iAVQuantity": 1},
    ]
    return {"type": kind, "id": _id(env.focus, "单据 id 不合法"), "lines": lines}


def arj_arr_new(env: Env) -> dict:
    head = {"cvencode": _code(env, "arj_ven"), "cdepcode": _code(env, "arj_dep"), "cptcode": _code(env, "arj_pt"),
            "ddate": env.today, "cmemo": MEMO}
    line = {"cinvcode": _code(env, "arj_inv"), "cwhcode": _code(env, "arj_wh"), "iquantity": 3, "ioritaxcost": 1}
    return {"type": "arrival", "head": head, "lines": [line]}


def _arj_gen(env: Env, qty: int) -> dict:
    line = {"source_line_id": _id(env.bag.get("arj_line", ""), "到货行 id 不合法"), "quantity": qty}
    return {"type": "arrival_reject", "source_type": "arrival", "id": _id(env.focus, "到货单 id 不合法"),
            "head": {"cmemo": MEMO}, "lines": [line]}


def arj_upd(env: Env) -> dict:
    line = {"op": "update", "line_id": _id(env.bag.get("arj_rline", ""), "行 id 不合法"), "iquantity": 1}
    return {"type": "arrival_reject", "id": _id(env.focus, "单据 id 不合法"), "lines": [line]}


AR_BUILDERS = {
    "asm_new": lambda env: _kit_body(env, "assembly"),
    "asm_upd": lambda env: _kit_upd(env, "assembly"),
    "dis_new": lambda env: _kit_body(env, "disassembly"),
    "dis_upd": lambda env: _kit_upd(env, "disassembly"),
    "asm_add": lambda env: _kit_add(env, "assembly"),
    "asm_swap": lambda env: _kit_swap(env, "assembly"),
    "dis_add": lambda env: _kit_add(env, "disassembly"),
    "dis_swap": lambda env: _kit_swap(env, "disassembly"),
    "arj_arr_new": arj_arr_new,
    "arj_gen": lambda env: _arj_gen(env, 2),
    "arj_gen_over": lambda env: _arj_gen(env, 2),
    "arj_upd": arj_upd,
}


# ---- 用例 ----


def _ref(kind: str, *extra: tuple[str, str]) -> tuple:
    return (("type", kind), ("id", "$id")) + extra


def _made(kind: str) -> tuple:
    return (("type", kind), ("code", "$nonempty"), ("state.verified", "false"))


_OK = (("ok", "true"),)
_GONE = (("deleted", "true"),)
_CONFLICT = (409, "state_mismatch")


def _kit_case(kind: str, lead: str, kids: str, name: str, title: str) -> CaseSpec:
    steps = (
        Step("create", sql_name=lead + "_new", checks=_made(kind)),
        keep_step("asm_id"),
        pred_step("asm_rows", "eq:2"),
        pred_step("asm_kit", "eq:1"),
        stash_step("asm_line", "asm_line"),
        apply_step(_UPDATE, lead + "_upd", "made", _OK),
        pred_step("asm_memo", "eq:1"),
        apply_step(_UPDATE, lead + "_add", "made", _OK),
        pred_step("asm_rows", "eq:3"),
        stash_step("asm_added", "asm_added"),
        stash_step("asm_kitline", "asm_kitline"),
        apply_step(_UPDATE, lead + "_swap", "made", _OK),
        pred_step("asm_rows", "eq:2"),
        pred_step("asm_kit", "eq:1"),
        call_made(_VERIFY, _ref(kind, ("action", "verify")), (("generated#types", "other_out,other_in"),)),
        pred_step(kids, "eq:2"),
        call_made(_DELETE, _ref(kind), (), *_CONFLICT),
        call_made(_VERIFY, _ref(kind, ("action", "unverify")), _OK),
        pred_step(kids, "eq:0"),
        call_made(_DELETE, _ref(kind), _GONE),
        pred_step("asm_gone", "eq:0"),
    )
    # 审核生成并动现存量（stock），占其他出入库的单据号；组装、拆卸与形态转换同表，单号各自编。
    tags = frozenset(("new:" + kind, "w:" + kind, "new:other_in", "new:other_out", "stock"))
    needs = ("asm_wh", "asm_a", "asm_b", "asm_dep")
    return CaseSpec(name, title, needs, steps, True, optional=True, tags=tags, routes=_ROUTES)


def _reject_head() -> tuple:
    return (
        Step("create", sql_name="arj_arr_new", checks=_made("arrival")),
        keep_step("arj_arr"),
        call_from(_VERIFY, _ref("arrival", ("action", "verify")), _ARR, _OK),
        stash_step("arj_line", "arj_line", _ARR),
        early_keep(apply_step(_GEN, "arj_gen", _ARR, _made("arrival_reject")), "arj_rej"),
        keep_step("arj_rej"),
        pred_step("arj_refuse", "eq:2.0000", _ARR),
        pred_step("arj_red", "eq:2|1|-2.0000|1", _REJ),
        apply_step(_GEN, "arj_gen_over", _ARR, (), _CONFLICT),
        call_from(_VERIFY, _ref("arrival", ("action", "unverify")), _ARR, (), _CONFLICT),
        call_from(_LOAD, _ref("arrival"), _REJ, (), (400, "bad_request")),
    )


def _reject_tail() -> tuple:
    return (
        stash_step("arj_line", "arj_rline", _REJ),
        apply_step(_UPDATE, "arj_upd", _REJ, _OK),
        pred_step("arj_refuse", "eq:1.0000", _ARR),
        call_from(_VERIFY, _ref("arrival_reject", ("action", "verify")), _REJ, (("verified_by", "$opname"),)),
        call_from(_VERIFY, _ref("arrival_reject", ("action", "unverify")), _REJ, (("verified_by", ""),)),
        call_from(_DELETE, _ref("arrival_reject"), _REJ, _GONE),
        pred_step("arj_refuse", "eq:0.0000", _ARR),
        call_from(_VERIFY, _ref("arrival", ("action", "unverify")), _ARR, _OK),
        call_from(_DELETE, _ref("arrival"), _ARR, _GONE),
    )


def _reject_case() -> CaseSpec:
    title = "到货拒收单参照蓝字到货单生成、超量 409、修改、审核弃审、删除，原行累计拒收数量随之回写"
    tags = frozenset(("new:arrival", "new:purchase_return", "new:arrival_reject", "w:arrival", "w:arrival_reject"))
    routes = (_CREATE, _GEN, _UPDATE, _VERIFY, _DELETE, _LOAD)
    needs = ("arj_ven", "arj_inv", "arj_wh", "arj_dep", "arj_pt")
    steps = _reject_head() + _reject_tail()
    return CaseSpec("arrival-reject-cycle", title, needs, steps, True, optional=True, tags=tags, routes=routes)


# ---- 补偿 ----


def asm_compensate(env: Env, _case: str) -> str:
    return _compensate(env, (("asm_id", "assembly", True),))


def dis_compensate(env: Env, _case: str) -> str:
    return _compensate(env, (("asm_id", "disassembly", True),))


def arj_compensate(env: Env, _case: str) -> str:
    return _compensate(env, (("arj_rej", "arrival_reject", True), ("arj_arr", "arrival", True)))


AR_CLEANUP = {
    "assembly-cycle": asm_compensate,
    "disassembly-cycle": dis_compensate,
    "arrival-reject-cycle": arj_compensate,
}


def ar_cases() -> list[CaseSpec]:
    return [
        _kit_case("assembly", "asm", "asm_kids", "assembly-cycle",
                  "组装单新建、修改、审核生成其他出入库、已审核删除 409、弃审后删除"),
        _kit_case("disassembly", "dis", "dis_kids", "disassembly-cycle",
                  "拆卸单新建、修改、审核生成其他出入库、已审核删除 409、弃审后删除"),
        _reject_case(),
    ]
