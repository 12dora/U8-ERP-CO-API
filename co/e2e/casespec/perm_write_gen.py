"""生单上的数据权限与来源单据读取权限：受限操作员（非账套主管）只发预演。

单据由账套操作员自建自删；权限行和开关只改本通道账套库，结束时恢复。写路由每次现读权限，不要求桥关闭权限缓存。
桥的 writePermission 为 enforce 且受限操作员缺销售出库新增功能权限（ASM0202）时，请求到不了这些核对，记 N/A。

perm-write-cposition：货位仓库的已审核发货单按行生成销售出库、带 cposition：缺仓库或货位数据权限 403（含只授了同仓
  另一个货位），货位选项关闭时不核对货位，两项齐全越过权限核对。
perm-gen-source-read：退货单生成红字销售出库，按受限操作员现有的功能权限走一项：缺退货单查询功能权限时 403
  「没有退货单查询权限」；持有时打开客户数据权限、本人没有客户行，403「没有该单据的数据权限」。
"""

from __future__ import annotations

from co.e2e.cases import Operator
from co.e2e.casespec.env import Env
from co.e2e.casespec.flip_util import with_restore
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.perm_write import (
    _auth_restore,
    _auth_state,
    _denied,
    _passed,
    _position_steps,
    _restricted,
    _sql_ok,
)
from co.e2e.casespec.perm_write_gate import _NO_DOC, _ask, refusal
from co.e2e.casespec.perm_write_sql import (
    SALE_OBJECTS,
    STOCK_OBJECTS,
    bus_set_sql,
    option_set_sql,
    other_pos_sql,
)
from co.e2e.casespec.sale_red_out_sql import ro_src_sql
from co.e2e.casespec.stock_plus import _SALE_TAGS, _dispatch, _guard, _NotApplicable, _Run, _sale_order
from co.e2e.casespec.stock_plus_sql import bin_split_sql, safe_lot

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_SNAP = "/v1/perm/snapshot"
_RETURN_READ = ("SA03020204", "SA03020301")
_NO_RETURN_RIGHT = "没有退货单查询权限"
_DENIED_DOC = "没有该单据的数据权限"
_OUT_RIGHT = "ASM0202"


def _writer(run: _Run, source: dict) -> tuple[Operator, set[str]]:
    """能走到处理函数的受限操作员和他的功能号。source 是用例所发销售出库生单的来源字段。"""
    op, snap = _restricted(run)
    ask = {"type": "sale_out", "id": _NO_DOC, **source}
    if not refusal(*_ask(run.env, op, _GEN, ask), (_OUT_RIGHT,)):
        raise _NotApplicable(f"桥的 writePermission 是 enforce，受限操作员缺销售出库新增权限 {_OUT_RIGHT}，到不了这项核对")
    return op, set(snap.get("functions") or [])


# ---- 按行生单带货位 ----


def _cposition_ask(run: _Run) -> tuple[str, str, str, dict]:
    """账套操作员建货位仓库的已审核发货单；返回（仓库, 货位, 同仓另一货位或空, 按行生单请求）。"""
    parts = run.pick(bin_split_sql(), 9)
    if parts is None:
        raise _NotApplicable("账套挑不到货位仓库里有结存的可销售存货")
    wh, pos = safe_lot(parts[5]), safe_lot(parts[6])
    other = run.cell(other_pos_sql(wh, pos))
    dl, line = _dispatch(run, _sale_order(run, parts, 1), wh, 1, "")
    body = {"type": "sale_out", "id": dl, "lines": [{"source_line_id": int(line), "quantity": 1, "cposition": pos}]}
    return wh, pos, other, body


def _cposition_body(run: _Run) -> tuple[str, str]:
    op = _writer(run, {})[0]
    state = _auth_state(run, op, STOCK_OBJECTS)
    wh, pos, other, ask = _cposition_ask(run)

    def body() -> tuple[str, str]:
        got = _position_steps(run, op, (wh, pos), ((_GEN, ask, "按行生单带 cposition"),), other)
        extra = "只授另一个货位 403，" if other else "同仓没有第二个末级货位，"
        return "PASS", f"缺仓库或货位权限时按行生单带 cposition 403，{extra}货位选项关闭时不核对货位，授权后越过核对：{got}"

    return with_restore(body, _auth_restore(run, op, STOCK_OBJECTS, state))


# ---- 生单的来源单据读取权限 ----


def _returned(run: _Run) -> int:
    """账套操作员参照已出库的蓝字发货行退 1 个，审核；返回退货单 id。"""
    parts = run.pick(ro_src_sql(), 2)
    if parts is None:
        raise _NotApplicable("账套挑不到已出库、可退货的蓝字发货行")
    line = {"source_line_id": int(parts[1]), "quantity": 1}
    doc = run.made(_GEN, {"type": "sale_return", "id": int(parts[0]), "lines": [line]}, "新建退货单")
    run.drop("sale_return", doc)
    run.ok(_VERIFY, {"type": "sale_return", "id": doc, "action": "verify"}, "审核退货单")
    run.unverify("sale_return", doc)
    return doc


def _customer_denied(run: _Run, op: Operator, ask: tuple[str, dict]) -> tuple[str, str]:
    state = _auth_state(run, op, SALE_OBJECTS)

    def body() -> tuple[str, str]:
        _sql_ok(run, bus_set_sql("customer", 0), "关闭 customer 对象开关")
        _passed(run, op, ask, _DENIED_DOC, "客户数据权限关闭时的红字出库")
        _sql_ok(run, bus_set_sql("customer", 1), "打开 customer 对象开关")
        _sql_ok(run, option_set_sql("customer", "True"), "打开销售选项 bAuth_Cus")
        _denied(run, op, ask, _DENIED_DOC, "没有客户数据权限的红字出库")
        return "PASS", f"持有退货单查询权限：客户数据权限关闭时越过核对，打开后 403「{_DENIED_DOC}」"

    return with_restore(body, _auth_restore(run, op, SALE_OBJECTS, state))


def _source_body(run: _Run) -> tuple[str, str]:
    op, functions = _writer(run, {"source_type": "sale_return"})
    doc = _returned(run)
    ask = (_GEN, {"type": "sale_out", "id": doc, "source_type": "sale_return"})
    if functions & set(_RETURN_READ):
        return _customer_denied(run, op, ask)
    _denied(run, op, ask, _NO_RETURN_RIGHT, "没有退货单查询权限的红字出库")
    return "PASS", (f"缺 {' / '.join(_RETURN_READ)} 时 403「{_NO_RETURN_RIGHT}」；"
                    "受限操作员没有该功能权限，数据权限一项走不到")


# ---- 接线 ----


def _op(body):
    return lambda env, spec, _step: _guard(env, spec, body)


PERM_WRITE_GEN_OPS = {"perm_write_cposition": _op(_cposition_body), "perm_gen_source_read": _op(_source_body)}


def perm_write_gen_cases() -> list[CaseSpec]:
    def case(name: str, title: str, tags: frozenset[str]) -> CaseSpec:
        step = Step("custom", sql_name=name.replace("-", "_"), id_from="none")
        return CaseSpec(name, title, (), (step,), True, optional=True, tags=_SALE_TAGS | tags | {"perm"},
                        routes=(_GEN, _VERIFY, _SNAP), exclusive=True)

    return [
        case("perm-write-cposition", "受限操作员缺仓库或货位数据权限时，按行生单带 cposition 403", frozenset()),
        case("perm-gen-source-read", "受限操作员读不了来源退货单时，生成红字销售出库 403",
             frozenset(("new:sale_return", "w:sale_return", "src:dispatch:ro_src"))),
    ]
