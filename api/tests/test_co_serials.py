"""库存单据明细行的序列号 serials（新增、生单、修改）：形状、个数、重复在 API 层先查，合格的原样转给桥。"""

from __future__ import annotations

import pytest
from tests.test_co_core_routes import _auth
from tests.test_co_gate import FakeBridge, _client
from u8co_api.co_models_serials import without_serials

_CREATE = "/v1/co/vouchers/create"
_UPDATE = "/v1/co/vouchers/update"
_HEAD = {"cWhCode": "W01", "cRdCode": "11", "cDepCode": "D901"}


def _line(serials: object, qty: object = 2, inv: str = "I0001") -> dict:
    return {"cInvCode": inv, "iQuantity": qty, "serials": serials}


def _create(kind: str, lines: list[dict]) -> dict:
    return _auth(type=kind, head=dict(_HEAD), lines=lines)


@pytest.mark.parametrize("kind", ["other_in", "other_out", "purchase_in", "product_in", "sale_out", "material_out"])
def test_create_forwards_serials(kind: str) -> None:
    fake = FakeBridge()
    lines = [_line(["SN1", "SN2"]), {"cInvCode": "I0002", "iQuantity": 1}]
    done = _client(fake).post(_CREATE, json=_create(kind, lines))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"] == lines


def test_transfer_counts_against_tv_quantity() -> None:
    fake = FakeBridge()
    lines = [{"cInvCode": "I0001", "iTVQuantity": "1", "serials": ["SN1"]}]
    done = _client(fake).post(_CREATE, json=_create("transfer", lines))
    assert done.status_code == 200, done.text


@pytest.mark.parametrize(
    ("kind", "line"),
    [
        ("other_in", _line(["SN1"])),  # 个数与数量不符
        ("other_in", _line(["SN1"], qty=1.5)),  # 数量不是整数
        ("other_in", _line([])),  # 空数组
        ("other_in", _line(["SN1", " "])),  # 空串
        ("other_in", _line(["SN1", "x" * 61])),  # 过长
        ("other_in", _line(["SN1", "sn1"])),  # 重复（不分大小写）
        ("other_in", _line(["SN1", "S\x00N"])),  # 控制字符
        ("other_in", _line(["SN1", "S\x07N"])),  # 控制字符
        ("other_in", _line(["SN1"], qty="NaN")),  # 非有限数
        ("other_in", _line(["SN1"], qty="sNaN")),
        ("other_in", _line(["SN1"], qty="Infinity")),
        ("other_in", _line(["SN1"], qty="1e100000000")),  # 超大数量不展开
        ("other_in", _line(["SN1"], qty=1000000)),  # 超过上限
        ("sale_order", _line(["SN1", "SN2"])),  # 非库存单据
    ],
)
def test_create_refuses_bad_serials(kind: str, line: dict) -> None:
    fake = FakeBridge()
    done = _client(fake).post(_CREATE, json=_create(kind, [line]))
    assert done.status_code in (400, 422), done.text
    assert not fake.calls or fake.calls[-1][0] != "vouchers/create"


def test_duplicate_across_lines_of_same_inventory() -> None:
    with pytest.raises(ValueError, match="重复"):
        without_serials("other_in", [_line(["A", "B"]), _line(["B", "C"])])
    rest = without_serials("other_in", [_line(["A", "B"]), _line(["A", "B"], inv="I0002")])
    assert all("serials" not in row for row in rest)


@pytest.mark.parametrize("kind", ["purchase_in", "material_out"])
def test_red_create_forwards_serials(kind: str) -> None:
    fake = FakeBridge()
    body = _auth(type=kind, head={**_HEAD, "red": True}, lines=[_line(["SN1", "SN2"])])
    done = _client(fake).post(_CREATE, json=body)
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"][0]["serials"] == ["SN1", "SN2"]


_GENERATE = "/v1/co/vouchers/generate"
_GEN_SOURCES = [
    ("purchase_in", "purchase_order"), ("purchase_in", "arrival"), ("purchase_in", "qm_incoming_check"),
    ("purchase_in", "purchase_return"), ("product_in", "production_order"), ("product_in", "qm_product_check"),
    ("material_out", "production_order"), ("sale_out", "dispatch"), ("sale_out", "sale_return"), ("transfer", "transfer_request"),
]


def _gen_body(kind: str, source: str, line: dict) -> dict:
    head = {} if kind in ("sale_out", "transfer") else {"cWhCode": "W01", "cRdCode": "R1"}
    return _auth(type=kind, id=8, source_type=source, head=head, lines=[line])


@pytest.mark.parametrize(("kind", "source"), _GEN_SOURCES)
def test_generate_forwards_serials(kind: str, source: str) -> None:
    fake = FakeBridge()
    line = {"source_line_id": 5, "quantity": 2, "serials": ["SN1", "SN2"]}
    done = _client(fake).post(_GENERATE, json=_gen_body(kind, source, line))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"][0]["serials"] == ["SN1", "SN2"]


def test_generate_counts_and_sources_field() -> None:
    line = {"source_line_id": 5, "quantity": 3, "serials": ["SN1", "SN2"]}
    done = _client(FakeBridge()).post(_GENERATE, json=_gen_body("material_out", "production_order", line))
    assert done.status_code == 400, done.text
    assert done.json()["error"]["field"] == "lines.0.serials"
    body = _auth(type="material_out", source_type="production_order", head={"cWhCode": "W01", "cRdCode": "R1"},
                 sources=[{"id": 8, "lines": [line]}])
    done = _client(FakeBridge()).post(_GENERATE, json=body)
    assert done.status_code == 400, done.text
    assert done.json()["error"]["field"] == "sources.0.lines.0.serials"


def test_float_quantity_message_is_integer() -> None:
    with pytest.raises(ValueError, match="与数量 2 不一致"):
        without_serials("other_in", [_line(["A"], qty=2.0)])


_UPDATE_KINDS = ["purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out", "transfer"]


@pytest.mark.parametrize("kind", _UPDATE_KINDS)
def test_update_forwards_serials(kind: str) -> None:
    fake = FakeBridge()
    lines = [
        {"op": "update", "line_id": 1, "serials": ["SN1", "SN2"]},
        {"op": "update", "line_id": 2, "serials": []},
        {"op": "update", "line_id": 3, "iTVQuantity" if kind == "transfer" else "iQuantity": 1, "serials": ["SN3"]},
    ]
    done = _client(fake).post(_UPDATE, json=_auth(type=kind, id=8, lines=lines))
    assert done.status_code == 200, done.text
    assert fake.calls[-1][1]["lines"] == lines


def test_update_serials_with_one_position() -> None:
    fake = FakeBridge()
    line = {"op": "update", "line_id": 1, "iQuantity": 1, "serials": ["SN1"], "positions": [{"cposcode": "P1", "iquantity": 1}]}
    done = _client(fake).post(_UPDATE, json=_auth(type="other_in", id=8, lines=[line]))
    assert done.status_code == 200, done.text
    line |= {"iQuantity": 2, "serials": ["SN1", "SN2"], "positions": [{"cposcode": p, "iquantity": 1} for p in ("P1", "P2")]}
    done = _client(fake).post(_UPDATE, json=_auth(type="other_in", id=8, lines=[line]))
    assert done.json()["error"]["field"] == "lines.0.positions"


@pytest.mark.parametrize(
    ("kind", "line"),
    [
        ("other_in", {"op": "update", "line_id": 1, "iQuantity": 2, "serials": ["SN1"]}),  # 个数与数量不符
        ("other_in", {"op": "update", "line_id": 1, "serials": ["SN1", "sn1"]}),  # 重复
        ("other_in", {"op": "update", "line_id": 1, "serials": "SN1"}),
        ("other_in", {"op": "add", "cInvCode": "I0001", "serials": ["SN1"]}),  # 新增行没有数量
        ("other_in", {"op": "delete", "line_id": 1, "serials": []}),
        ("sale_order", {"op": "update", "line_id": 1, "serials": ["SN1"]}),
    ],
)
def test_update_refuses_bad_serials(kind: str, line: dict) -> None:
    fake = FakeBridge()
    done = _client(fake).post(_UPDATE, json=_auth(type=kind, id=8, lines=[line]))
    assert done.status_code == 400, done.text
    assert done.json()["error"]["field"] == "lines.0.serials"
    assert not fake.calls


def test_error_names_the_field() -> None:
    done = _client(FakeBridge()).post(_CREATE, json=_create("other_in", [{"cInvCode": "I0001"}, _line(["SN1"])]))
    assert done.status_code == 400, done.text
    assert done.json()["error"]["field"] == "lines.1.serials"
