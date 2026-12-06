"""mgmt/ops：部分失败、权限、遮蔽与缓存。"""

from __future__ import annotations

import pytest
from tests.support import audit_line
from tests.test_co_mgmt_ops import (
    _ARRIVAL,
    _MO,
    _OPEN,
    _OPS,
    _PROD,
    _QM,
    _SALES_OTIF,
    _STOCK,
    _bucket,
    _customer,
    _fake,
    _item,
    _post,
    _stock,
)
from tests.test_co_mgmt_perm import _no_permission
from tests.test_co_mgmt_reports import _body, _client_for
from u8co_api.errors import unavailable


def test_failed_section_is_null_with_a_warning_and_the_account_stays_ok() -> None:
    fake = _fake("801")
    fake.fail[("801", _STOCK)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801",)).json()
    acc = data["by_account"]["801"]
    assert acc["ok"] is True and acc["inventory"] is None and acc["backlog"]["lines"] == 7
    assert data["complete"] is True
    assert len(data["warnings"]) == 1 and data["warnings"][0].startswith("801 inventory: CO 桥不可达")


def test_one_failed_part_of_a_two_part_section_only_loses_that_part() -> None:
    fake = _fake("801")
    fake.fail[("801", _MO)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801",)).json()
    production = data["by_account"]["801"]["production"]
    assert production["mo"] is None and production["output"]["qty"] == 35
    assert [line.split(":")[0] for line in data["warnings"]] == ["801 production.mo"]


def test_all_parts_of_a_section_failing_makes_the_section_null() -> None:
    fake = _fake("801")
    fake.fail[("801", _QM)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801",)).json()
    assert data["by_account"]["801"]["quality"] is None
    assert sorted(line.split(":")[0] for line in data["warnings"]) == ["801 quality.incoming", "801 quality.product"]


def test_section_missing_in_one_account_is_left_out_of_the_consolidation() -> None:
    fake = _fake("801", "802")
    fake.fail[("802", _STOCK)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801", "802")).json()
    assert data["complete"] is True
    assert data["consolidated"]["inventory"] is None and data["consolidated"]["backlog"]["lines"] == 9
    assert any(line.startswith("合并：inventory") for line in data["warnings"])
    assert any(line.startswith("802 inventory:") for line in data["warnings"])


def test_account_with_every_read_failing_is_failed_and_withholds_the_consolidation() -> None:
    fake = _fake("801", "802")
    for path in (_STOCK, _PROD, _MO, _QM, _ARRIVAL, _SALES_OTIF, _OPEN):
        fake.fail[("802", path)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801", "802")).json()
    assert data["complete"] is False and data["consolidated"] is None
    assert data["by_account"]["802"]["ok"] is False and data["by_account"]["801"]["ok"] is True
    assert any("802" in line and "读取失败" in line for line in data["warnings"])
    # 失败账套只有账套级提醒，没有逐段提醒。
    assert not any(line.startswith("802 ") for line in data["warnings"])


def test_every_read_failing_is_503() -> None:
    fake = _fake("801")
    for path in (_STOCK, _PROD, _MO, _QM, _ARRIVAL, _SALES_OTIF, _OPEN):
        fake.fail[("801", path)] = unavailable("CO 桥不可达")
    assert _post(fake, ("801",)).status_code == 503


def test_every_read_without_permission_is_403_no_permission() -> None:
    fake = _fake("801")
    for path in (_STOCK, _PROD, _MO, _QM, _ARRIVAL, _SALES_OTIF, _OPEN):
        fake.fail[("801", path)] = _no_permission()
    reply = _post(fake, ("801",))
    assert reply.status_code == 403 and reply.json()["error"]["code"] == "no_permission"


def test_role_without_some_permissions_still_gets_the_rest() -> None:
    fake = _fake("801")
    fake.fail[("801", _STOCK)] = _no_permission("没有存货核算权限")
    fake.fail[("801", _OPEN)] = _no_permission("没有销售订单权限")
    data = _post(fake, ("801",)).json()
    acc = data["by_account"]["801"]
    assert acc["ok"] is True and acc["inventory"] is None and acc["backlog"] is None
    assert acc["production"]["mo"]["mo_lines"] == 3
    assert sum("no_permission" in line for line in data["warnings"]) == 2


def test_masked_amounts_stay_null_and_are_reported() -> None:
    fake = _fake("801", "802")
    masked = _stock(
        [_item("A0001", None, True, 300), _item("A0002", None, False, 20)],
        (2, None),
        (1, None),
        [_bucket(0, 30, 1, None), _bucket(91, None, 1, None)],
        masked_fields=["amount"],
    )
    fake.data[("801", _STOCK)] = masked
    fake.data[("801", _OPEN)] = {
        "items": [_customer("C900001", None)],
        "totals": {"lines": 7, "open_amount": None, "customers": 3},
    }
    data = _post(fake, ("801", "802")).json()
    first = data["by_account"]["801"]
    assert first["masked_fields"] == ["amount"]
    inventory = first["inventory"]
    assert (inventory["total_amount"], inventory["idle_amount"], inventory["idle_pct"]) == (None, None, None)
    assert inventory["buckets"][0]["amount"] is None and inventory["total_items"] == 2
    assert [row["inv_code"] for row in inventory["top_idle"]] == ["A0001"]
    assert first["backlog"]["open_amount"] is None
    assert "masked_fields" not in data["by_account"]["802"]

    merged = data["consolidated"]
    assert merged["masked_fields"] == ["amount"]
    assert (merged["inventory"]["total_amount"], merged["inventory"]["idle_pct"]) == (None, None)
    assert merged["inventory"]["total_items"] == 4
    assert merged["backlog"]["open_amount"] is None and merged["backlog"]["lines"] == 9


@pytest.mark.parametrize(
    "extra",
    [
        {"sections": ["inventory", "inventory"]},
        {"sections": ["unknown"]},
        {"sections": []},
        {"idle_days": 29},
        {"idle_days": 1096},
    ],
)
def test_invalid_requests_are_rejected(extra: dict) -> None:
    fake = _fake("801")
    assert _post(fake, ("801",), **extra).status_code == 400
    assert fake.calls == []


def test_ops_result_is_cached_briefly_without_reading_meta() -> None:
    fake = _fake("801")
    client = _client_for(fake)
    body = _body(("801",), period_from=1, period_to=2)
    first = client.post(_OPS, json=body).json()
    again = client.post(_OPS, json=body).json()
    assert first["cache"]["hit"] is False and again["cache"]["hit"] is True
    assert again["by_account"] == first["by_account"] and len(fake.sent(_STOCK)) == 1
    # 换口令换键：不命中。
    other = {**body, "logins": [{**body["logins"][0], "password": "other-secret"}]}
    assert client.post(_OPS, json=other).json()["cache"]["hit"] is False and len(fake.sent(_STOCK)) == 2
    assert not any(path.endswith("/mgmt/meta") for path, _ in fake.calls)


def test_incomplete_ops_result_is_not_cached() -> None:
    fake = _fake("801", "802")
    for path in (_STOCK, _PROD, _MO, _QM, _ARRIVAL, _SALES_OTIF, _OPEN):
        fake.fail[("802", path)] = unavailable("CO 桥不可达")
    client = _client_for(fake)
    body = _body(("801", "802"), period_from=1, period_to=2)
    assert client.post(_OPS, json=body).json()["complete"] is False
    assert client.post(_OPS, json=body).json()["cache"]["hit"] is False
    assert len(fake.sent(_STOCK, "801")) == 2


def test_stock_age_is_read_with_the_widest_limit() -> None:
    fake = _fake("801")
    _post(fake, ("801",))
    assert fake.sent(_STOCK)[0]["limit"] == 2000


def test_sales_no_due_date_counter_is_passed_through_and_added_up() -> None:
    fake = _fake("801", "802")
    for acc, count in (("801", 2), ("802", 3)):
        body = fake.data[(acc, _SALES_OTIF)]
        body["totals"]["no_due_date"] = count
    data = _post(fake, ("801", "802")).json()
    assert data["by_account"]["801"]["sales_delivery"]["no_due_date"] == 2
    assert data["consolidated"]["sales_delivery"]["no_due_date"] == 5
    assert "no_due_date" not in data["consolidated"]["purchase_delivery"]


def test_failed_part_in_one_account_is_none_in_the_consolidated_section() -> None:
    fake = _fake("801", "802")
    fake.fail[("802", _MO)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801", "802")).json()
    production = data["consolidated"]["production"]
    assert production["mo"] is None and production["output"]["qty"] == 40
    assert any(line.startswith("合并：production") for line in data["warnings"])
    assert any(line.startswith("802 production.mo:") for line in data["warnings"])


def test_account_failing_with_permission_and_other_errors_is_503() -> None:
    fake = _fake("801")
    for path in (_STOCK, _PROD, _MO, _QM, _ARRIVAL, _SALES_OTIF):
        fake.fail[("801", path)] = _no_permission()
    fake.fail[("801", _OPEN)] = unavailable("CO 桥不可达")
    assert _post(fake, ("801",)).status_code == 503


def test_all_failed_account_is_recorded_with_its_error_in_the_audit(capsys) -> None:
    fake = _fake("801", "802")
    for path in (_STOCK, _PROD, _MO, _QM, _ARRIVAL, _SALES_OTIF, _OPEN):
        fake.fail[("802", path)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801", "802")).json()
    assert data["by_account"]["802"]["error"]["code"] == "unavailable"
    row = audit_line(capsys.readouterr().out, _OPS)
    assert row["action"].endswith("801=ok,802=unavailable")


def test_masked_fields_of_a_section_left_out_of_the_consolidation_are_not_listed() -> None:
    fake = _fake("801", "802")
    fake.data[("801", _STOCK)] = _stock(
        [_item("A0001", None, True, 300)], (1, None), (1, None), [_bucket(0, 30, 1, None)], masked_fields=["amount"]
    )
    fake.fail[("802", _STOCK)] = unavailable("CO 桥不可达")
    data = _post(fake, ("801", "802")).json()
    assert data["by_account"]["801"]["masked_fields"] == ["amount"]
    assert data["consolidated"]["inventory"] is None and "masked_fields" not in data["consolidated"]


def test_merged_top_idle_without_amounts_puts_never_received_items_first() -> None:
    from u8co_api.co_mgmt_ops_sections import merge_inventory

    def block(rows: list[dict]) -> dict:
        return {"total_items": 1, "idle_items": 1, "total_amount": None, "idle_amount": None, "buckets": [], "top_idle": rows}

    never = {"inv_code": "A0001", "age_days": None, "amount": None}
    old = {"inv_code": "A0002", "age_days": 400, "amount": None}
    young = {"inv_code": "A0003", "age_days": 200, "amount": None}
    merged = merge_inventory({"801": block([old, young]), "802": block([never])})
    assert [row["inv_code"] for row in merged["top_idle"]] == ["A0001", "A0002", "A0003"]
