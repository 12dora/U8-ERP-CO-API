"""生产订单：新增的计划字段，修改时的表头 / 行自定义项，子件的批号、自由项、辅计量（请求校验）。"""

from __future__ import annotations

import pytest

from u8co_api.co_models_mo_create import check_mo_create
from u8co_api.co_models_mo_update import check_mo_update

_LINE = {"inv_code": "P1", "qty": 1, "start_date": "2026-01-15", "due_date": "2026-01-16", "dept_code": "D901"}


def _create(comp: dict | None = None, **line: object) -> None:
    row = {**_LINE, **line}
    if comp is not None:
        row["components"] = [{"inv_code": "C1", "qty": 1, **comp}]
    check_mo_create({}, [row])


def _update(head: dict | None = None, **line: object) -> None:
    check_mo_update("production_order", head, [{"op": "update", "line_id": 7, **line}] if line else None)


def _comp(op: str = "update", **item: object) -> None:
    base = {"inv_code": "C1", "qty": 1} if op == "add" else {"allocate_id": 1}
    _update(components=[{"op": op, **base, **item}])


def test_create_accepts_plan_fields() -> None:
    _create({"lot_no": "L1", "factory_code": "F1"}, mrp_qty=2.5, lead_time=0, wip_type=5, factory_code="F1")


@pytest.mark.parametrize("line", [{"wip_type": 4}, {"wip_type": 6}, {"lead_time": -1}, {"mrp_qty": 0}, {"lot_no": "L1"}])
def test_create_rejects_bad_plan_fields(line: dict) -> None:
    with pytest.raises(ValueError):
        _create(**line)


def test_update_accepts_typed_and_cleared_defines() -> None:
    _update({"define1": "文本A", "define4": "2026-01-15", "define5": 3, "define7": 1.5})
    _update({"define4": "", "define5": ""})
    _update(define26=1.5, define34=2, define36="2026-01-15 08:00:00", define27="")


@pytest.mark.parametrize("head", [{"define5": "x"}, {"define4": "15/01/2026"}, {"define17": "a"}, {"define8": "12345"}])
def test_update_rejects_bad_head_defines(head: dict) -> None:
    with pytest.raises(ValueError):
        _update(head)


def test_components_accept_lot_free_and_aux() -> None:
    _comp(lot_no="", free1="A", aux_unit_code="02", change_rate=2, aux_qty=3)
    _comp(aux_qty=3)
    _comp("add", lot_no="L1", free10="B", aux_unit_code="02", aux_qty=1)


@pytest.mark.parametrize(
    ("op", "item"),
    [
        ("add", {"aux_qty": 1}),
        ("update", {"aux_unit_code": "", "change_rate": 2}),
        ("update", {"change_rate": ""}),
        ("update", {"free11": "A"}),
        ("delete", {"lot_no": "L1"}),
    ],
)
def test_components_reject_bad_extras(op: str, item: dict) -> None:
    with pytest.raises(ValueError):
        _comp(op, **item)


def test_update_accepts_added_and_deleted_lines() -> None:
    added = {"op": "add", **_LINE, "wip_type": 5, "define26": 1.5}
    assert check_mo_update("production_order", None, [added, {"op": "delete", "line_id": 7}])


@pytest.mark.parametrize(
    "line",
    [
        {"op": "add", "inv_code": "P1"},
        {"op": "add", **_LINE, "line_id": 7},
        {"op": "add", **_LINE, "components": [{"inv_code": "C1", "qty": 1}]},
        {"op": "delete"},
        {"op": "delete", "line_id": 7, "qty": 1},
    ],
)
def test_update_rejects_bad_added_and_deleted_lines(line: dict) -> None:
    with pytest.raises(ValueError):
        check_mo_update("production_order", None, [line])


def test_components_do_not_mix_with_head_defines() -> None:
    line = {"op": "update", "line_id": 7, "components": [{"op": "update", "allocate_id": 1, "qty": 1}]}
    with pytest.raises(ValueError):
        check_mo_update("production_order", {"define1": "a"}, [line])
