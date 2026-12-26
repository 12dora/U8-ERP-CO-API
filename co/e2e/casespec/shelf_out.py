"""保质期存货的出库、红字、新增行、换存货与货位调整用例（自建存货、备料，用完删掉）。

shelf-out-made：材料出库（蓝字、退料）、其他出库、红字采购入库、无来源销售出库（账套启用销售管理时跳过）不给日期，
  按结存带；修改里换入保质期存货并新增行；同一批号两组日期时要求指明。
shelf-position-adjust-made：货位仓库备料后其他出库与货位调整单带货位结存的日期。
shelf-sale-gen-made：参照发货单生成销售出库时指定批号，行上日期取结存。
shelf-po-add-made：参照采购订单的采购入库修改里新增保质期存货行（日期必填，保质期取档案）；到货单、采购订单生成入库时给批号和日期；
  参照来料检验单、来料不良品处理单的入库行带到货行的日期。
步骤 kind 为 "custom"，sql_name 是操作名（SHELF_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec import shelf_docs, shelf_more, shelf_received
from co.e2e.casespec.env import Env
from co.e2e.casespec.made_inv import ARC_CREATE, ARC_DELETE, Made, made_guard
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Run

def _po_add(run: _Run, made: Made) -> tuple[str, str]:
    status, note = shelf_more.po_add(run, made)
    if status != "PASS":
        return status, note
    return status, note + "；" + shelf_received.received(run, made)


_BODIES: dict[str, Callable[[_Run, Made], tuple[str, str]]] = {
    "shelf-out-made": shelf_docs.out_docs,
    "shelf-position-adjust-made": shelf_docs.position_adjust,
    "shelf-sale-gen-made": shelf_docs.sale_generate,
    "shelf-po-add-made": _po_add,
    "shelf-opening-made": shelf_more.opening,
}


def _op(name: str) -> str:
    return name.replace("-", "_")


def _runner(name: str) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run_case(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return made_guard(env, spec, _BODIES[name])

    return run_case


SHELF_OPS = {_op(name): _runner(name) for name in _BODIES}

_TITLES = {
    "shelf-out-made": "保质期存货的材料出库、其他出库、红字采购入库与换存货、新增行按结存带日期",
    "shelf-position-adjust-made": "保质期存货的货位出库与货位调整按货位结存带日期",
    "shelf-sale-gen-made": "保质期存货参照发货单生成销售出库时指定批号，日期取结存",
    "shelf-po-add-made": "参照采购订单的采购入库修改新增保质期存货行；红字入库修改新增退货行换批号；生成入库时给批号日期",
    "shelf-opening-made": "保质期存货的期初结存单不给保质期和单位时取存货档案",
}
_WRITES = {
    "shelf-out-made": ("other_in", "material_out", "other_out", "purchase_in", "sale_out", "transfer"),
    "shelf-position-adjust-made": ("other_in", "other_out", "position_adjust"),
    "shelf-sale-gen-made": ("other_in", "sale_order", "dispatch", "sale_out"),
    "shelf-po-add-made": ("purchase_order", "purchase_in", "other_in", "arrival", "purchase_return",
                          "qm_incoming_inspect", "qm_incoming_check", "qm_incoming_reject"),
    "shelf-opening-made": ("stock_opening",),
}


def _case(name: str) -> CaseSpec:
    tags = [f"{verb}:{kind}" for kind in _WRITES[name] for verb in ("new", "w")]
    routes = (ARC_CREATE, "/v1/vouchers/create", "/v1/vouchers/delete", ARC_DELETE)
    step = Step("custom", sql_name=_op(name), id_from="none")
    if name == "shelf-po-add-made":
        tags.append("wf")  # 检验单、不良品处理单受审批流控制时由用例审批、弃审
    return CaseSpec(name, _TITLES[name], (), (step,), True, tags=frozenset((*tags, "stock", "arc:inventory")),
                    routes=routes, observe=True)


def shelf_cases() -> list[CaseSpec]:
    return [_case(name) for name in _BODIES]
