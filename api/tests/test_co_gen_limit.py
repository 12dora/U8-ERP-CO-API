"""材料出库单参照限额领料单：请求模型的来源、表头表体、数量符号和 split_by。"""

from __future__ import annotations

import pytest
from pydantic import ValidationError
from u8co_api.co_models_edit import CoGenerateIn
from u8co_api.http import field_error

_AUTH = {"acc": "801", "operator": "op001", "password": "x"}


def _body(**more: object) -> CoGenerateIn:
    base = {**_AUTH, "type": "material_out", "source_type": "limit_issue", "id": 7, "lines": [_line(1)]}
    return CoGenerateIn.model_validate({**base, **more})


def _line(line_id: int, quantity: object = 2, **more: object) -> dict:
    return {"source_line_id": line_id, "quantity": quantity, **more}


def _refused(field: str, **more: object) -> None:
    with pytest.raises(ValidationError) as caught:
        _body(**more)
    assert field_error(caught.value.errors()).field == field


def test_round_and_return() -> None:
    assert _body(lines=[_line(1, 2.5, cBatch="B1"), _line(2)]).split_by is None
    assert _body(lines=[_line(1, -1), _line(2, -0.5)]).lines[1]["quantity"] == -0.5
    assert _body(lines=[_line(1), _line(2, -1)]).lines[1]["quantity"] == -1
    assert _body(split_by=["cDepCode", "cinvcode"]).split_by == ["cDepCode", "cinvcode"]


def test_refuses_head_and_other_keys() -> None:
    _refused("head.cwhcode", head={"cwhcode": "W1"})
    _refused("lines.0.quantity", lines=[_line(1, 0)])
    _refused("lines.0.quantity", lines=[_line(1, 1.1234567)])
    assert _body(lines=[_line(1, 0.000001), _line(2, 1e3)]).lines[0]["quantity"] == 0.000001
    _refused("lines.0.cposition", lines=[_line(1, cposition="P1")])
    _refused("lines.0.cbmemo", lines=[_line(1, cbmemo="x")])


def test_split_by_names_and_target() -> None:
    _refused("split_by", split_by=["cbatch"])
    _refused("split_by", split_by=None)
    _refused("split_by", split_by=["cdepcode", "CDEPCODE"])
    _refused("split_by", source_type="material_app", split_by=["cdepcode"], head={"cwhcode": "W1", "crdcode": "1"})
    with pytest.raises(ValidationError):
        _body(split_by=[])


def test_only_one_source_document() -> None:
    with pytest.raises(ValidationError):
        CoGenerateIn.model_validate(
            {**_AUTH, "type": "material_out", "source_type": "limit_issue", "sources": [{"id": 7, "lines": [_line(1)]}]}
        )


def test_other_sources_stay_positive() -> None:
    with pytest.raises(ValidationError):
        _body(source_type="material_app", head={"cwhcode": "W1", "crdcode": "1"}, lines=[_line(1, -1)])
