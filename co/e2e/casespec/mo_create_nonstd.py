"""非标准生产订单和带子件（components）的生产订单新增。

mo-create-nonstd：非标准、不带订单类别、不带子件。新增（子件 0 行）→ 改备注 → 审核 → 参照生成产品报检单（累计报检 1）→
  删报检单（累计归零）→ 弃审 → 删除，库里不留行。
mo-create-components：非标准、带两个子件（一个给 qty，一个给用量和损耗率），逐项回读，其余同上。
mo-create-components-std：标准订单给一个子件时 U8 不展开物料清单；改备注（这种订单没有条码，U8 保存时补上）；同一订单另有不带子件的标准行 400。

部门、有标准 BOM 的自制件沿用 mo_create 的挑单，其余见 mo_create_nonstd_sql；都从测试账套挑，不写死。
接线：MON_BUILDERS / MON_PACKS / has_mon / mon_sql / mon_samples 进 wiring，mon_cases() 进 catalog，MON_CLEANUP 进 runner。
"""

from __future__ import annotations

import datetime as dt

from co.e2e.casespec.env import Env
from co.e2e.casespec.mo_create import MEMO, moc_new
from co.e2e.casespec.mo_create_sql import MOC_STASH
from co.e2e.casespec.model import CaseSpec, Step, apply_step, call_from, early_keep, pred_step, stash_step
from co.e2e.casespec.qm_tpl import tpl_step, with_tpl
from co.e2e.casespec.qm_write import _compensate

_KIND = "production_order"
_QM = "qm_product_inspect"
_CREATE = "/v1/vouchers/create"
_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_LOAD = "/v1/vouchers/load"
_UPDATE = "/v1/vouchers/update"
_MO, _QMI = "bag:mon_mo", "bag:mon_qm"
_TPL = "mon_t2"
_NEEDS = ("moc_dept", "mon_inv")
_LOT, _TEXT = "E2E-LOT", "E2E"


# ---- 正文 ----


def _nonstd(env: Env, **extra: object) -> dict:
    due = (dt.date.fromisoformat(env.today) + dt.timedelta(days=2)).isoformat()
    line = {
        "mo_class": 2, "inv_code": env.bag["mon_inv"], "qty": 10, "start_date": env.today, "due_date": due,
        "dept_code": env.bag["moc_dept"], "mo_lot": _LOT, "define22": _TEXT, **extra,
    }
    return {"type": _KIND, "head": {"remark": MEMO}, "lines": [line]}


def mon_new(env: Env) -> dict:
    return _nonstd(env)


def mon_comps(env: Env) -> dict:
    first = {"inv_code": env.bag["mon_c1"], "qty": 5, "wh_code": env.bag["mon_wh"], "define22": _TEXT,
             "wip_type": 3, "comp_scrap": 0}
    second = {"inv_code": env.bag["mon_c2"], "sort_seq": 15, "base_qty_n": 2, "base_qty_d": 5,
              "comp_scrap": 10, "wip_type": 1, "wh_code": env.bag["mon_wh"]}
    return _nonstd(env, components=[first, second])


def mon_std(env: Env) -> dict:
    body = moc_new(env)
    body["lines"][0]["components"] = [{"inv_code": env.bag["mon_c1"], "qty": 3}]
    return body


def mon_mix(env: Env) -> dict:
    body = mon_std(env)
    body["lines"] += moc_new(env)["lines"]
    return body


def mon_memo(env: Env) -> dict:
    return {"type": _KIND, "id": int(env.bag["mon_mo"]), "head": {"remark": MEMO + " 改"}}


def mon_qm(env: Env) -> dict:
    line = {"source_line_id": int(env.bag["mon_mod"]), "quantity": 1}
    body = {"type": _QM, "source_type": _KIND, "id": int(env.bag["mon_mo"]), "head": {}, "lines": [line]}
    return with_tpl(env, body, _TPL)


MON_BUILDERS = {"mon_new": mon_new, "mon_comps": mon_comps, "mon_std": mon_std, "mon_mix": mon_mix, "mon_memo": mon_memo,
                "mon_qm": mon_qm}


# ---- 用例 ----


def _ref(kind: str = _KIND, *extra: tuple[str, str]) -> tuple:
    return (("type", kind), ("id", "$id")) + extra


def _create(builder: str, allocates: str) -> Step:
    made = (("type", _KIND), ("code", "$nonempty"), ("lines", "1"), ("allocates", allocates), ("state.verified", "false"))
    return early_keep(apply_step(_CREATE, builder, "none", made), "mon_mo")


def _memo(allocates: str) -> Step:
    return apply_step(_UPDATE, "mon_memo", _MO, (("changed", "1"), ("allocates", allocates)))


def _drop() -> tuple:
    # 删除前记下明细和子件主键，删除后按它们查残留。
    return tuple(stash_step(name, name, _MO) for name in MOC_STASH) + (
        call_from(_DELETE, _ref(), _MO, (("deleted", "true"),)),
        call_from(_LOAD, _ref(), _MO, (), (404, "not_found")),
        pred_step("moc_gone", "eq:0", _MO),
    )


def _cycle() -> tuple:
    inspect = (("type", _QM), ("lines", "1"), ("source_type", _KIND))
    return (
        call_from(_LOAD, _ref(), _MO, (("state.verified", "false"),)),
        pred_step("moc_open", "eq:1", _MO),
        call_from(_VERIFY, _ref(_KIND, ("action", "verify")), _MO, (("state.verified", "true"),)),
        call_from(_DELETE, _ref(), _MO, (), (409, "state_mismatch")),
        stash_step("mon_mod", "mon_mod", _MO),
        early_keep(apply_step(_GEN, "mon_qm", _MO, inspect), "mon_qm"),
        pred_step("mon_decl", "eq:1.00", _MO),
        call_from(_DELETE, _ref(_QM), _QMI, (("deleted", "true"),)),
        pred_step("mon_decl", "eq:0.00", _MO),
        call_from(_VERIFY, _ref(_KIND, ("action", "unverify")), _MO, (("state.verified", "false"),)),
        pred_step("moc_open", "eq:1", _MO),
    ) + _drop()


def _case(name: str, title: str, needs: tuple, steps: tuple, routes: tuple) -> CaseSpec:
    tags = frozenset(("bom", "new:production_order", "new:qm_product_inspect", "w:production_order", "stock"))
    return CaseSpec(name, title, needs, steps, True, optional=True, tags=tags, routes=routes)


def mon_cases() -> list[CaseSpec]:
    line = pred_step("mon_line", f"eq:2|0|{_TEXT}|{_LOT}", _MO)
    bare = (tpl_step(352, _TPL), _create("mon_new", "0"), line, _memo("0")) + _cycle()
    comps = (
        tpl_step(352, _TPL),
        _create("mon_comps", "2"),
        line,
        # 给 qty：用量 5 / 10；给用量：10 × 2/5 × 1.1 = 4.4。需求日期缺省为开工日期。
        pred_step("mon_comp1", f"eq:5.00|5.00|10.00|0.00|3|{_TEXT}|1|1", _MO),
        pred_step("mon_comp2", "eq:4.40|2.00|5.00|10.00|1||1|1", _MO),
    ) + _cycle()
    std = (
        apply_step(_CREATE, "mon_mix", "none", (), (400, "bad_request")),
        _create("mon_std", "1"),
        pred_step("moc_alloc", "eq:1", _MO),
        _memo("1"),
    ) + _drop()
    full = (_CREATE, _UPDATE, _LOAD, _VERIFY, _GEN, _DELETE)
    return [
        _case("mo-create-nonstd", "非标准生产订单（没有子件和订单类别）：新增、审核、报检、删报检、弃审、删除", _NEEDS, bare, full),
        _case("mo-create-components", "非标准生产订单带子件：数量、用量、损耗、供应类型、仓库逐项回读，审核、报检、弃审、删除",
              _NEEDS, comps, full),
        _case("mo-create-components-std", "标准生产订单带子件时不展开物料清单；同单另有不带子件的标准行 400",
              ("moc_inv", "moc_type", *_NEEDS), std, (_CREATE, _UPDATE, _LOAD, _DELETE)),
    ]


# ---- 补偿 ----


def mon_compensate(env: Env, _case_name: str) -> str:
    return _compensate(env, (("mon_qm", _QM, False), ("mon_mo", _KIND, True)))


MON_CLEANUP = {
    "mo-create-nonstd": mon_compensate,
    "mo-create-components": mon_compensate,
    "mo-create-components-std": mon_compensate,
}
