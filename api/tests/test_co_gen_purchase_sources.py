"""采购入库单、到货单参照多张来源（sources）的请求校验。"""

from __future__ import annotations

import pytest
from pydantic import ValidationError

from u8co_api.co_models_edit import CoGenerateIn

_AUTH = {"operator": "op001", "password": "pw", "acc": "801", "year": "2026"}


def _body(kind: str, source: str | None, *rows: dict, head: dict | None = None, **more: object) -> dict:
    lines = [dict({"source_line_id": at + 11, "quantity": 1}, **row) for at, row in enumerate(rows)]
    body: dict = {**_AUTH, "type": kind, "sources": [{"id": at + 1, "lines": [row]} for at, row in enumerate(lines)], **more}
    if source:
        body["source_type"] = source
    if head is not None:
        body["head"] = head
    return body


_WH = {"cWhCode": "01"}


@pytest.mark.parametrize(
    "body",
    [
        _body("purchase_in", None, {"ioricost": 2}, {"cposition": "A1"}, head=_WH),
        _body("purchase_in", "arrival", {"cwhcode": "01"}, {}),
        _body("purchase_in", "qm_incoming_check", {}, {"cbatch": "B1"}, head=_WH),
        _body("arrival", None, {"ioritaxcost": 2}, {}),
        _body("arrival", "purchase_order", {}, {}, head={"cWhCode": "01", "dDate": "2026-12-01"}),
    ],
)
def test_accepted(body: dict) -> None:
    model = CoGenerateIn(**body)
    assert model.sources is not None and [one.id for one in model.sources] == [1, 2]


@pytest.mark.parametrize(
    "body, text",
    [
        (_body("purchase_in", "purchase_return", {}, {}, head=_WH), "采购订单或到货单或来料检验单生成采购入库单"),
        (_body("purchase_in", "arrival", {}, {}), "必须指定仓库"),
        (_body("purchase_in", "arrival", {"cwhcode": "01"}, {"cwhcode": "02"}), "只能有一个仓库"),
        (_body("purchase_in", "qm_incoming_check", {}, {}), "表头必须有 cWhCode"),
        (_body("purchase_in", None, {}, {}, head=_WH, id=1), "不能与 id、lines 同时给出"),
        (_body("arrival", None, {"cbatch": "B1"}, {}), "不能设置字段 cbatch"),
        (_body("arrival", None, {}, {}, head={"cMaker": "x"}), "不能设置字段 cMaker"),
        (_body("arrival", None, {}, {"source_line_id": 11}), "source_line_id 重复"),
        (_body("arrival", None, {}, {"quantity": -1}), "quantity"),
        (_body("purchase_return", None, {}, {}), "不支持多来源生单"),
    ],
)
def test_refused(body: dict, text: str) -> None:
    with pytest.raises(ValidationError, match=text):
        CoGenerateIn(**body)


def test_each_check_has_one_line() -> None:
    body = _body("purchase_in", "qm_incoming_check", {}, {}, head=_WH)
    body["sources"][1]["lines"].append({"source_line_id": 20, "quantity": 1})
    with pytest.raises(ValidationError, match="参照来料检验单只能有 1 行"):
        CoGenerateIn(**body)


@pytest.mark.parametrize(
    "body, field",
    [
        (_body("arrival", None, {}, {"source_line_id": 11}), "sources.1.lines.0.source_line_id"),
        (_body("arrival", None, {}, {"cbatch": "B1"}), "sources.1.lines.0.cbatch"),
        (_body("arrival", None, {}, {"Quantity": 2}), "sources.1.lines.0.quantity"),
        (_body("purchase_in", "arrival", {"cwhcode": "01"}, {"cwhcode": "02"}), "sources.1.lines.0.cwhcode"),
        (_body("purchase_in", None, {}, {"cwhcode": "02"}, head=_WH), "sources.1.lines.0.cwhcode"),
        (_body("purchase_invoice", None, {}, {"source_line_id": 11}, head={"cPBVCode": "X1"}), "sources.1.lines.0.source_line_id"),
        (_body("purchase_invoice", None, {}, {"cbatch": "B1"}, head={"cPBVCode": "X1"}), "sources.1.lines.0.cbatch"),
    ],
)
def test_row_errors_name_the_row(body: dict, field: str) -> None:
    with pytest.raises(ValidationError) as caught:
        CoGenerateIn(**body)
    assert caught.value.errors()[0]["ctx"]["error"].field == field


def _single(kind: str, source: str, row: dict, head: dict) -> dict:
    lines = [{"source_line_id": 11, "quantity": 1, **row}]
    return {**_AUTH, "type": kind, "source_type": source, "id": 1, "lines": lines, "head": head}


@pytest.mark.parametrize(
    "body, text",
    [
        (_single("purchase_in", "purchase_order", {"cwhcode": "02"}, _WH), "只能有一个仓库"),
        (_single("purchase_invoice", "purchase_order", {"Quantity": -2}, {"cPBVCode": "X1"}), "字段重复 Quantity"),
        (_single("purchase_invoice", "purchase_in", {"quantity": -2}, {"cPBVCode": "X1"}), "数量无效"),
    ],
)
def test_single_source_refused(body: dict, text: str) -> None:
    with pytest.raises(ValidationError, match=text):
        CoGenerateIn(**body)
