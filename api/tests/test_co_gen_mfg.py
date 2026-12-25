"""材料出库、产成品入库生单：多来源 sources、红字 red、替代料 cinvcode。"""

from __future__ import annotations

import pytest
from pydantic import ValidationError
from u8co_api.co_models_edit import CoGenerateIn, CoUpdateIn
from u8co_api.co_srcless import check_srcless_create
from u8co_api.http import field_error

_AUTH = {"acc": "801", "operator": "op001", "password": "x"}
_HEAD = {"cwhcode": "W01", "crdcode": "101"}


def _body(kind: str, **fields: object) -> CoGenerateIn:
    return CoGenerateIn.model_validate({**_AUTH, "type": kind, "head": _HEAD, **fields})


def _line(one: int, **more: object) -> dict:
    return {"source_line_id": one, "quantity": 1, **more}


@pytest.mark.parametrize(
    ("kind", "source"),
    [
        ("material_out", "production_order"),
        ("product_in", "qm_product_check"),
        ("product_in", "qm_product_reject"),
        ("product_in", "production_order"),
    ],
)
def test_sources_accepted(kind: str, source: str) -> None:
    # 行主键只在一张来源里要求不重复（检验单 ID 与合并来源 AUTOID 可能相同）。
    made = _body(kind, source_type=source, sources=[{"id": 1, "lines": [_line(5)]}, {"id": 2, "lines": [_line(5)]}])
    assert made.sources is not None and len(made.sources) == 2


def test_sources_refused() -> None:
    twice = [{"id": 1, "lines": [_line(5), _line(5)]}]
    for fields in (
        {"source_type": "material_app", "sources": [{"id": 1, "lines": [_line(5)]}]},
        {"sources": twice},
        {"id": 1, "sources": [{"id": 1, "lines": [_line(5)]}]},
    ):
        with pytest.raises(ValidationError):
            _body("material_out", **fields)
    with pytest.raises(ValidationError, match="1 到 20 行"):
        _body("product_in", sources=[{"id": 1, "lines": [_line(one) for one in range(1, 22)]}])


@pytest.mark.parametrize(
    ("kind", "source", "ok"),
    [
        ("material_out", "production_order", True),
        ("material_out", "material_app", False),
        ("product_in", "production_order", True),
        ("product_in", "qm_product_check", True),
        ("product_in", "qm_product_reject", False),
    ],
)
def test_red(kind: str, source: str, ok: bool) -> None:
    fields = {"source_type": source, "id": 1, "lines": [_line(1)], "head": {**_HEAD, "red": True}}
    if ok:
        assert _body(kind, **fields).head["red"] is True
        with pytest.raises(ValidationError, match="red 必须是布尔"):
            _body(kind, **{**fields, "head": {**_HEAD, "red": 1}})
        return
    with pytest.raises(ValidationError, match="不能设置字段 red"):
        _body(kind, **fields)


def test_head_key_given_twice_refused() -> None:
    fields = {"source_type": "production_order", "id": 1, "lines": [_line(1)]}
    for head in ({"red": False, "Red": True}, {"CWHCODE": "W02"}):
        with pytest.raises(ValidationError, match="字段重复"):
            _body("material_out", **fields, head={**_HEAD, **head})
    with pytest.raises(ValidationError, match="字段重复"):
        _body("material_out", sources=[{"id": 1, "lines": [_line(5)]}], head={**_HEAD, "red": True, "Red": True})


@pytest.mark.parametrize(
    ("line", "field"),
    [
        ({"source_line_id": 6, "quantity": 0}, "sources.1.lines.1.quantity"),
        ({"source_line_id": 5, "quantity": 1}, "sources.1.lines.1.source_line_id"),
        ({"source_line_id": 6, "quantity": 1, "cInvCode": "I0002"}, "sources.1.lines.1.cInvCode"),
    ],
)
def test_sources_error_field(line: dict, field: str) -> None:
    sources = [{"id": 1, "lines": [_line(5)]}, {"id": 2, "lines": [_line(5), line]}]
    with pytest.raises(ValidationError) as caught:
        _body("product_in", sources=sources)
    assert field_error(caught.value.errors()).field == field


def test_sources_line_count_field() -> None:
    sources = [{"id": 1, "lines": [_line(5)]}, {"id": 2, "lines": [_line(one) for one in range(1, 22)]}]
    with pytest.raises(ValidationError) as caught:
        _body("product_in", sources=sources)
    assert field_error(caught.value.errors()).field == "sources.1.lines"


@pytest.mark.parametrize("kind", ["material_out", "product_in"])
def test_update_quantity_limits(kind: str) -> None:
    def update(qty: object, of: str = kind) -> CoUpdateIn:
        line = {"op": "update", "line_id": 5, "iQuantity": qty}
        return CoUpdateIn.model_validate({**_AUTH, "type": of, "id": 1, "lines": [line]})

    for good in (1.000001, "2.5", 10**12, "NaN"):
        update(good)
    for bad in (1000000000001, 1.0000001, "0", -1):
        with pytest.raises(ValidationError) as caught:
            update(bad)
        assert field_error(caught.value.errors()).field == "lines.0.iQuantity"
    update(1.0000001, "sale_out")


def test_substitute_only_for_material_out_from_order() -> None:
    lines = [_line(1, cinvcode="I0002")]
    assert _body("material_out", id=1, lines=lines).lines == lines
    for kind, source in (("material_out", "material_app"), ("product_in", "production_order")):
        with pytest.raises(ValidationError, match="不能设置字段 cinvcode"):
            _body(kind, source_type=source, id=1, lines=lines)


def test_substitute_free_items() -> None:
    lines = [_line(1, cinvcode="I0002", Free1="A", free2="")]
    assert _body("material_out", id=1, lines=lines).lines == lines
    for more, field in (
        ({"free1": "A"}, "lines.0.cinvcode"),
        ({"cinvcode": "I0002", "free1": 1}, "lines.0.free1"),
        ({"cinvcode": "I0002", "Free10": "A" * 21}, "lines.0.Free10"),
    ):
        with pytest.raises(ValidationError) as caught:
            _body("material_out", id=1, lines=[_line(1, **more)])
        assert field_error(caught.value.errors()).field == field
    with pytest.raises(ValidationError, match="不能设置字段 free1"):
        _body("material_out", source_type="material_app", id=1, lines=[_line(1, free1="A")])


def test_free_return_takes_red() -> None:
    line = [{"cinvcode": "I0001", "iquantity": 1}]
    check_srcless_create("material_out", {**_HEAD, "red": True}, line)
    with pytest.raises(ValueError, match="red 必须是布尔"):
        check_srcless_create("material_out", {**_HEAD, "red": "1"}, line)
    with pytest.raises(ValueError, match="不能设置字段 red"):
        check_srcless_create("arrival", {"cvencode": "S900001", "red": True}, line)


def test_supplement_only_for_material_out_from_order() -> None:
    lines = [_line(5)]
    assert _body("material_out", id=1, lines=lines, head={**_HEAD, "bIsComplement": True}).head["bIsComplement"] is True
    for kind, source, value in (
        ("material_out", "material_app", True),
        ("product_in", "production_order", True),
        ("material_out", "production_order", 1),
    ):
        with pytest.raises(ValidationError):
            _body(kind, source_type=source, id=1, lines=lines, head={**_HEAD, "bIsComplement": value})


def test_product_in_create_without_source() -> None:
    line = [{"cinvcode": "I0001", "iquantity": 1, "cposition": "P01"}]
    check_srcless_create("product_in", {**_HEAD, "red": True}, line)
    with pytest.raises(ValueError):
        check_srcless_create("product_in", _HEAD, [{**line[0], "impoids": 5}])
