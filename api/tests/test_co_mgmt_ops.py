"""经营管理 mgmt/ops（运营指标）：各段由桥报表的响应映射、合并相加并重算百分比、单段失败、sections 子集、字段权限置空。
桥用按账套应答的假桥，不访问任何网络。"""

from __future__ import annotations

from tests.test_co_mgmt_reports import ReportFake, _body, _client_for

_OPS = "/v1/co/mgmt/ops"
_STOCK = "/v1/reports/stock_age"
_PROD = "/v1/reports/production_daily"
_MO = "/v1/reports/mo_progress"
_QM = "/v1/reports/qm_pass_rate"
_ARRIVAL = "/v1/reports/arrival_otif"
_SALES_OTIF = "/v1/reports/sales_otif"
_OPEN = "/v1/reports/open_orders"
_SECTIONS = ("inventory", "production", "quality", "purchase_delivery", "sales_delivery", "backlog")


def _item(code: str, amount: float | None, idle: bool, age: int) -> dict:
    return {
        "inv_code": code,
        "inv_name": "文本A",
        "unit": "件",
        "qty": 10,
        "last_in": "2026-01-05",
        "last_out": None,
        "age_days": age,
        "idle": idle,
        "amount": amount,
    }


def _stock(items: list[dict], total: tuple[int, float | None], idle: tuple[int, float | None], buckets: list, **extra) -> dict:
    return {
        "as_of": "2026-09-30",
        "cost_month": "2026-09",
        "idle_days": 180,
        "items": items,
        "buckets": buckets,
        "idle_total": {"items": idle[0], "amount": idle[1]},
        "total": {"items": total[0], "amount": total[1]},
        "truncated": False,
        **extra,
    }


def _bucket(low: int, high: int | None, items: int, amount: float | None) -> dict:
    return {"from_days": low, "to_days": high, "items": items, "amount": amount}


def _qm(docs: int, passed: int, failed: int, undecided: int = 0) -> dict:
    totals = {
        "docs": docs,
        "pass_docs": passed,
        "fail_docs": failed,
        "undecided_docs": undecided,
        "concession_docs": 0,
        "qty": docs * 100,
        "reg_qty": passed * 100,
        "con_qty": 0,
        "dis_qty": failed * 100,
    }
    return {"kind": "incoming", "group_by": "month", "items": [], "totals": totals}


def _qm_by_kind(incoming: dict, product: dict):
    return lambda payload: incoming if payload["kind"] == "incoming" else product


def _otif(**totals: int) -> dict:
    return {"as_of": "2026-09-30", "groups": [], "overdue": [], "overdue_total": totals.pop("overdue_total"), "totals": totals}


def _customer(code: str, amount: float | None) -> dict:
    return {
        "customer_code": code,
        "customer_name": "文本A",
        "lines": 1,
        "open_qty": 5,
        "open_amount": amount,
        "overdue_lines": 0,
        "earliest_due": "2026-10-01",
    }


def _ops_801() -> dict:
    items = [_item("A0001", 500, False, 10), _item("A0002", 200, True, 200), _item("A0003", 100, True, 400)]
    return {
        _STOCK: _stock(
            items + [_item("A0004", 200, False, 60)],
            (4, 1000),
            (2, 300),
            [_bucket(0, 30, 1, 500), _bucket(31, 90, 1, 200), _bucket(91, None, 2, 300)],
        ),
        _PROD: {
            "items": [
                {"date": "2026-01", "inv_code": "A0001", "qty": 10, "docs": 2},
                {"date": "2026-01", "inv_code": "A0002", "qty": 5, "docs": 1},
                {"date": "2026-02", "inv_code": "A0001", "qty": 20, "docs": 3},
            ],
            "truncated": False,
        },
        _MO: {
            "items": [
                {"mo_code": "MO-1", "qty": 100, "qualified_in": 100},
                {"mo_code": "MO-2", "qty": 50, "qualified_in": 20},
                {"mo_code": "MO-3", "qty": 50, "qualified_in": 0},
            ]
        },
        _QM: _qm_by_kind(_qm(10, 8, 1, 1), _qm(4, 4, 0)),
        _ARRIVAL: _otif(lines=10, arrived_lines=8, on_time=6, late=2, open_overdue=1, not_due=1, overdue_total=1),
        _SALES_OTIF: _otif(
            lines=20, shipped_lines=16, on_time=12, late=4, in_full_on_time=8, open_overdue=2, not_due=2, overdue_total=2
        ),
        _OPEN: {
            "as_of": "2026-09-30",
            "items": [_customer("C900001", 500), _customer("C900002", 300), _customer("C900003", 100)],
            "totals": {"lines": 7, "open_amount": 900, "customers": 3},
            "truncated": False,
        },
    }


def _ops_802() -> dict:
    return {
        _STOCK: _stock(
            [_item("A0001", 250, True, 300), _item("A0002", 250, False, 20)],
            (2, 500),
            (1, 250),
            [_bucket(0, 30, 1, 250), _bucket(31, 90, 0, 0), _bucket(91, None, 1, 250)],
        ),
        _PROD: {"items": [{"date": "2026-02", "inv_code": "A0001", "qty": 5, "docs": 2}]},
        _MO: {"items": [{"mo_code": "MO-9", "qty": 100, "qualified_in": 40}]},
        _QM: _qm_by_kind(_qm(5, 3, 2), _qm(2, 1, 1)),
        _ARRIVAL: _otif(lines=10, arrived_lines=2, on_time=2, late=0, open_overdue=3, not_due=5, overdue_total=3),
        _SALES_OTIF: _otif(
            lines=10, shipped_lines=4, on_time=4, late=0, in_full_on_time=4, open_overdue=3, not_due=3, overdue_total=3
        ),
        _OPEN: {
            "as_of": "2026-09-30",
            "items": [_customer("C900001", 100)],
            "totals": {"lines": 2, "open_amount": 100, "customers": 1},
        },
    }


def _fake(*accs: str) -> ReportFake:
    data = {"801": _ops_801, "802": _ops_802}
    return ReportFake({(acc, path): body for acc in accs for path, body in data[acc]().items()})


def _post(fake: ReportFake, accs: tuple[str, ...], **extra):
    return _client_for(fake).post(_OPS, json=_body(accs, **{"period_from": 1, "period_to": 2, **extra}))


def test_single_account_maps_every_section() -> None:
    fake = _fake("801")
    reply = _post(fake, ("801",))
    assert reply.status_code == 200, reply.text
    data = reply.json()
    assert (data["report"], data["complete"], data["consolidated"], data["warnings"]) == ("ops", True, None, [])
    acc = data["by_account"]["801"]
    assert acc["ok"] is True and acc["window"] == {"date_from": "2026-01-01", "date_to": "2026-02-28"}

    inventory = acc["inventory"]
    assert (inventory["total_amount"], inventory["idle_amount"], inventory["idle_pct"]) == (1000, 300, 30.0)
    assert (inventory["total_items"], inventory["idle_items"], inventory["cost_month"]) == (4, 2, "2026-09")
    assert [(row["from_days"], row["to_days"], row["amount"]) for row in inventory["buckets"]] == [
        (0, 30, 500),
        (31, 90, 200),
        (91, None, 300),
    ]
    assert [row["inv_code"] for row in inventory["top_idle"]] == ["A0002", "A0003"]

    assert acc["production"]["output"]["months"] == [
        {"month": "2026-01", "qty": 15, "docs": 3},
        {"month": "2026-02", "qty": 20, "docs": 3},
    ]
    assert (acc["production"]["output"]["qty"], acc["production"]["output"]["docs"]) == (35, 6)
    mo = acc["production"]["mo"]
    assert (mo["mo_lines"], mo["completed_lines"], mo["qty"], mo["qualified_in"], mo["completion_pct"]) == (
        3,
        1,
        200,
        120,
        60.0,
    )

    incoming, product = acc["quality"]["incoming"], acc["quality"]["product"]
    assert (incoming["docs"], incoming["pass_docs"], incoming["undecided_docs"], incoming["qty"]) == (10, 8, 1, 1000)
    assert incoming["pass_pct"] == 88.89 and product["pass_pct"] == 100.0

    purchase = acc["purchase_delivery"]
    assert (purchase["lines"], purchase["arrived_lines"], purchase["overdue_total"], purchase["on_time_pct"]) == (
        10,
        8,
        1,
        75.0,
    )
    sales = acc["sales_delivery"]
    assert (sales["shipped_lines"], sales["on_time_pct"], sales["otif_pct"]) == (16, 75.0, 50.0)
    assert "no_due_date" not in sales

    backlog = acc["backlog"]
    assert (backlog["lines"], backlog["customers"], backlog["open_amount"]) == (7, 3, 900)
    assert [row["customer_code"] for row in backlog["top_customers"]] == ["C900001", "C900002", "C900003"]
    assert any("登录日期" in note for note in data["notes"])


def test_inner_reports_get_the_window_and_fixed_parameters() -> None:
    fake = _fake("801")
    _post(fake, ("801",), period_from=2, period_to=3, idle_days=90)
    window = {"date_from": "2026-02-01", "date_to": "2026-03-31"}
    (stock,) = fake.sent(_STOCK)
    assert (stock["idle_days"], stock["by_wh"], stock["sort"], stock["year"]) == (90, False, "amount", "2026")
    (prod,) = fake.sent(_PROD)
    assert {key: prod[key] for key in ("date_from", "date_to", "group_by", "by")} == {**window, "group_by": "month", "by": "product"}
    (mo,) = fake.sent(_MO)
    assert (mo["date_from"], mo["date_to"], mo["open_only"]) == ("2026-02-01", "2026-03-31", True)
    assert sorted(payload["kind"] for payload in fake.sent(_QM)) == ["incoming", "product"]
    (arrival,) = fake.sent(_ARRIVAL)
    assert (arrival["group_by"], arrival["date_to"]) == ("none", "2026-03-31")
    (sales,) = fake.sent(_SALES_OTIF)
    assert (sales["group_by"], sales["basis"], sales["date_from"]) == ("none", "ship", "2026-02-01")
    (opened,) = fake.sent(_OPEN)
    assert (opened["basis"], opened["group_by"], opened["limit"]) == ("ship", "customer", 10)
    assert "date_from" not in opened


def test_window_of_a_leap_year_february() -> None:
    fake = _fake("801")
    data = _post(fake, ("801",), fiscal_year=2028, period_from=2, period_to=2).json()
    assert data["by_account"]["801"]["window"] == {"date_from": "2028-02-01", "date_to": "2028-02-29"}
    assert fake.sent(_STOCK)[0]["year"] == "2028"


def test_sections_subset_calls_only_what_is_needed() -> None:
    fake = _fake("801")
    data = _post(fake, ("801",), sections=["backlog", "quality"]).json()
    acc = data["by_account"]["801"]
    assert {key for key in acc if key not in ("ok", "window")} == {"quality", "backlog"}
    assert {path for path, _ in fake.calls} == {_QM, _OPEN}
    assert data["notes"] == ["在手订单截至登录日期，不限期间窗口"]


def test_consolidation_adds_up_and_recomputes_percentages() -> None:
    reply = _post(_fake("801", "802"), ("801", "802"))
    assert reply.status_code == 200, reply.text
    data = reply.json()
    merged = data["consolidated"]
    assert data["complete"] is True and data["eliminations"] == [] and data["warnings"] == []
    assert any("不抵销" in note for note in data["notes"])

    inventory = merged["inventory"]
    assert (inventory["total_items"], inventory["idle_items"]) == (6, 3)
    assert (inventory["total_amount"], inventory["idle_amount"], inventory["idle_pct"]) == (1500, 550, 36.67)
    assert [(row["from_days"], row["items"], row["amount"]) for row in inventory["buckets"]] == [
        (0, 2, 750),
        (31, 1, 200),
        (91, 3, 550),
    ]
    assert [(row["acc"], row["inv_code"], row["amount"]) for row in inventory["top_idle"]] == [
        ("802", "A0001", 250),
        ("801", "A0002", 200),
        ("801", "A0003", 100),
    ]

    output, mo = merged["production"]["output"], merged["production"]["mo"]
    assert output["months"] == [{"month": "2026-01", "qty": 15, "docs": 3}, {"month": "2026-02", "qty": 25, "docs": 5}]
    assert (mo["mo_lines"], mo["completed_lines"], mo["qty"], mo["qualified_in"], mo["completion_pct"]) == (
        4,
        1,
        300,
        160,
        53.33,
    )

    incoming, product = merged["quality"]["incoming"], merged["quality"]["product"]
    assert (incoming["docs"], incoming["pass_docs"], incoming["fail_docs"], incoming["pass_pct"]) == (15, 11, 3, 78.57)
    assert (product["docs"], product["pass_pct"]) == (6, 83.33)

    purchase = merged["purchase_delivery"]
    assert (purchase["arrived_lines"], purchase["on_time"], purchase["overdue_total"], purchase["on_time_pct"]) == (
        10,
        8,
        4,
        80.0,
    )
    sales = merged["sales_delivery"]
    assert (sales["shipped_lines"], sales["on_time_pct"], sales["otif_pct"]) == (20, 80.0, 60.0)

    backlog = merged["backlog"]
    assert (backlog["lines"], backlog["open_amount"]) == (9, 1000)
    assert [(row["acc"], row["open_amount"]) for row in backlog["top_customers"]] == [
        ("801", 500),
        ("801", 300),
        ("801", 100),
        ("802", 100),
    ]
    assert "customers" not in backlog


def test_consolidate_false_gives_no_consolidated_block() -> None:
    data = _post(_fake("801", "802"), ("801", "802"), consolidate=False).json()
    assert data["consolidated"] is None and set(data["by_account"]) == {"801", "802"}
    assert not any("不抵销" in note for note in data["notes"])


def test_zero_denominators_give_null_percentages() -> None:
    fake = _fake("801")
    fake.data[("801", _QM)] = _qm_by_kind(_qm(0, 0, 0), _qm(1, 0, 0, 1))
    fake.data[("801", _MO)] = {"items": []}
    fake.data[("801", _ARRIVAL)] = _otif(
        lines=1, arrived_lines=0, on_time=0, late=0, open_overdue=0, not_due=1, overdue_total=0
    )
    acc = _post(fake, ("801",)).json()["by_account"]["801"]
    assert acc["quality"]["incoming"]["pass_pct"] is None and acc["quality"]["product"]["pass_pct"] is None
    assert acc["production"]["mo"]["completion_pct"] is None and acc["production"]["mo"]["mo_lines"] == 0
    assert acc["purchase_delivery"]["on_time_pct"] is None
