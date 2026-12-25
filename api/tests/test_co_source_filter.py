"""vouchers/list、vouchers/search 的存货、来源单据筛选和批次档案的请求模型。"""

from __future__ import annotations

from typing import Any

import pytest
from pydantic import ValidationError
from u8co_api.co_models_arc import ArcCreateIn, ArcGetIn, ArcKeyIn, ArcListIn, ArcUpdateIn
from u8co_api.co_models_list import CoVoucherListIn
from u8co_api.co_models_lookup import VoucherSearchIn
from u8co_api.co_models_reports_trace import ReportDocTraceIn

_AUTH = {"acc": "801", "operator": "op001", "password": "x"}


def _list(filters: dict[str, Any]) -> CoVoucherListIn:
    return CoVoucherListIn(**_AUTH, type="purchase_in", filter=filters, changed_since="5")


def test_source_and_inventory_pass_through() -> None:
    filters = {"inventory": "I0001", "source_type": "purchase_order", "source_code": "DEMO-001"}
    sent = _list(filters).model_dump(exclude_none=True)
    assert sent["filter"] == filters
    search = VoucherSearchIn(**_AUTH, type="purchase_in", source_type="arrival", source_id=7)
    assert (search.source_type, search.source_id) == ("arrival", 7)


@pytest.mark.parametrize(
    "filters",
    [
        {"source_type": "arrival"},
        {"source_id": 1},
        {"source_code": "DEMO-001"},
        {"source_type": "arrival", "source_id": 1, "source_code": "DEMO-001"},
        {"source_type": "arrival", "source_id": "1"},
        {"source_type": "arrival", "source_id": 0},
        {"source_type": "", "source_id": 1},
        {"source_type": "x" * 41, "source_id": 1},
    ],
)
def test_source_refused(filters: dict[str, Any]) -> None:
    with pytest.raises(ValidationError):
        _list(filters)
    with pytest.raises(ValidationError):
        VoucherSearchIn(**_AUTH, type="purchase_in", **filters)


def test_unknown_source_type_is_left_to_the_bridge() -> None:
    assert _list({"source_type": "nope", "source_id": 1}).model_dump()["filter"]["source_type"] == "nope"
    assert VoucherSearchIn(**_AUTH, type="purchase_in", source_type="nope", source_id=1).source_type == "nope"


def test_new_trace_kinds() -> None:
    for kind in ("arrival_reject", "purchase_settle", "transfer", "material_app", "other_in", "position_adjust"):
        assert ReportDocTraceIn(**_AUTH, type=kind, id=1).type == kind


def test_batch_property_reads_and_updates_only() -> None:
    assert ArcGetIn(**_AUTH, archive="batch_property", code="I0001:DEMO-001").code == "I0001:DEMO-001"
    asked = ArcListIn(**_AUTH, archive="batch_property", code_prefix="I0001:", changed_since="5")
    assert asked.changed_since == "5"
    fields = {"cBatchProperty6": "文本A", "cBatchProperty9": ""}
    assert ArcUpdateIn(**_AUTH, archive="batch_property", code="I0001:DEMO-001", fields=fields).fields == fields
    with pytest.raises(ValidationError):
        ArcUpdateIn(**_AUTH, archive="batch_property", code="I0001:DEMO-001", fields={"cBatch": "DEMO-002"})
    for readonly in ("cBatchProperty1", "cBatchProperty5", "cBatchProperty10"):
        with pytest.raises(ValidationError):
            ArcUpdateIn(**_AUTH, archive="batch_property", code="I0001:DEMO-001", fields={readonly: "1"})
    for model in (ArcCreateIn, ArcKeyIn):
        with pytest.raises(ValidationError):
            model(**_AUTH, archive="batch_property", code="I0001:DEMO-001", fields=fields)


def test_batch_property_code_takes_the_escaped_maximum() -> None:
    longest = "x" * 771
    assert ArcGetIn(**_AUTH, archive="batch_property", code=longest).code == longest
    assert ArcListIn(**_AUTH, archive="batch_property", after=longest).after == longest
    with pytest.raises(ValidationError):
        ArcGetIn(**_AUTH, archive="batch_property", code=longest + "x")
