"""经营管理 mgmt/pnl、mgmt/sales 的对比期间（compare）和 mgmt/sales 的集中度（concentration）。
桥用按账套、按会计年度应答的假桥，不访问任何网络。"""

from __future__ import annotations

from decimal import Decimal

import pytest
from tests.support import audit_line
from tests.test_co_mgmt import _B_PNL, MgmtFake, _lines, _map, _meta, _mgmt_client, _pnl, _row
from tests.test_co_mgmt_elim import _SALES_RULE
from tests.test_co_mgmt_reports import _B_SALES, ReportFake, _client_for, _periods, _sales, _srow
from u8co_api import co_mgmt_cache
from u8co_api.co_mgmt_cache import TTL_CLOSED, TTL_OPEN
from u8co_api.co_mgmt_compare import change
from u8co_api.co_mgmt_concentration import measure
from u8co_api.co_models_mgmt import MgmtPnlIn
from u8co_api.errors import ApiError, unavailable

_PNL = "/v1/co/mgmt/pnl"
_SALES = "/v1/co/mgmt/sales"
_PRIOR_ROWS = {"801": [_row(1, "6001", credit=600), _row(2, "6001", credit=400)], "802": [_row(1, "6001", credit=400)]}


@pytest.fixture(autouse=True)
def _fresh_cache():
    co_mgmt_cache.CACHE.clear()
    yield
    co_mgmt_cache.CACHE.clear()


class YearFake(MgmtFake):
    """mgmt/pnl 按请求的会计年度应答：本年用 MgmtFake 的数据，2025 年用 prior；prior_fail 里的账套读上年时失败。"""

    def __init__(self) -> None:
        super().__init__()
        self.prior = {acc: list(rows) for acc, rows in _PRIOR_ROWS.items()}
        self.prior_fail: set[str] = set()

    def call(self, path: str, payload: dict) -> dict:
        if path != _B_PNL or payload["fiscal_year"] == 2026:
            return super().call(path, payload)
        self.calls.append((path, dict(payload)))
        if payload["acc"] in self.prior_fail:
            raise ApiError(400, "login_failed", "没有该年度的账套库")
        return {"ok": True, "items": self.prior.get(payload["acc"], [])}

    def pnl_calls(self, year: int) -> list[dict]:
        return [payload for path, payload in self.calls if path == _B_PNL and payload["fiscal_year"] == year]


def test_prior_year_compares_each_line_and_rewrites_the_login() -> None:
    fake = YearFake()
    reply = _mgmt_client(fake).post(_PNL, json=_pnl(("801",), compare="prior_year"))
    assert reply.status_code == 200, reply.text
    data = reply.json()
    # 本期结果不变。
    assert _lines(data["by_account"]["801"])["revenue"]["total"] == 1500
    found = data["by_account"]["801"]["compare"]
    assert (found["basis"], found["fiscal_year"], found["period_from"], found["period_to"]) == ("prior_year", 2025, 1, 2)
    assert found["lines"]["revenue"] == {"current": 1500, "previous": 1000, "delta": 500, "delta_pct": 50.0}
    assert set(found["ratios"]) == {"gross_margin_pct", "net_margin_pct"}
    (sent,) = fake.pnl_calls(2025)
    assert (sent["year"], sent["date"], sent["period_from"], sent["period_to"]) == ("2025", "2025-02-28", 1, 2)
    assert sent["operator"] == "op001"


def test_prior_period_reads_the_window_just_before() -> None:
    fake = YearFake()
    body = _pnl(("801",), compare="prior_period", period_from=3, period_to=4)
    data = _mgmt_client(fake).post(_PNL, json=body).json()
    found = data["by_account"]["801"]["compare"]
    assert (found["fiscal_year"], found["period_from"], found["period_to"]) == (2026, 1, 2)
    sent = fake.pnl_calls(2026)
    assert [(item["period_from"], item["period_to"]) for item in sent] == [(3, 4), (1, 2)]
    assert (sent[1]["year"], sent[1]["date"]) == ("2026", "2026-02-28")


def test_prior_period_from_the_first_period_goes_to_the_year_end() -> None:
    fake = YearFake()
    data = _mgmt_client(fake).post(_PNL, json=_pnl(("801",), compare="prior_period")).json()
    found = data["by_account"]["801"]["compare"]
    assert (found["fiscal_year"], found["period_from"], found["period_to"]) == (2025, 11, 12)
    (sent,) = fake.pnl_calls(2025)
    assert sent["date"] == "2025-12-31"


def test_prior_period_across_years_is_400_on_compare() -> None:
    fake = YearFake()
    body = _pnl(("801",), compare="prior_period", period_from=2, period_to=4)
    reply = _mgmt_client(fake).post(_PNL, json=body)
    assert reply.status_code == 400
    assert reply.json()["error"]["field"] == "compare"
    assert fake.calls == []


def test_unknown_compare_basis_is_400() -> None:
    reply = _mgmt_client(YearFake()).post(_PNL, json=_pnl(("801",), compare="last_week"))
    assert reply.status_code == 400


def test_without_compare_there_is_no_block_and_no_second_read() -> None:
    fake = YearFake()
    data = _mgmt_client(fake).post(_PNL, json=_pnl(("801",))).json()
    assert "compare" not in data["by_account"]["801"]
    assert fake.pnl_calls(2025) == []


def test_unreadable_prior_year_gives_null_compare_and_is_not_cached() -> None:
    fake = YearFake()
    fake.prior_fail.add("802")
    client = _mgmt_client(fake)
    body = _pnl(("801", "802"), compare="prior_year", consolidate=False)
    data = client.post(_PNL, json=body).json()
    assert data["complete"] is True
    assert data["by_account"]["801"]["compare"]["lines"]["revenue"]["previous"] == 1000
    assert data["by_account"]["802"]["compare"] is None
    assert _lines(data["by_account"]["802"])["revenue"]["total"] == 600
    assert any("802" in line and "对比期间" in line and "没有该年度的账套库" in line for line in data["warnings"])
    again = client.post(_PNL, json=body).json()
    assert again["cache"]["hit"] is False and len(fake.pnl_calls(2025)) == 4


def test_whole_prior_window_failing_keeps_the_main_result() -> None:
    fake = YearFake()
    fake.prior_fail.update({"801", "802"})
    data = _mgmt_client(fake).post(_PNL, json=_pnl(("801", "802"), compare="prior_year")).json()
    assert data["complete"] is True and data["consolidated"]["compare"] is None
    assert _lines(data["consolidated"])["revenue"]["total"] == 2100
    assert data["by_account"]["801"]["compare"] is None
    assert any("合并数没有出具" in line for line in data["warnings"])


def test_consolidated_compare_uses_the_consolidated_prior_numbers() -> None:
    data = _mgmt_client(YearFake()).post(_PNL, json=_pnl(("801", "802"), compare="prior_year")).json()
    found = data["consolidated"]["compare"]
    assert found["lines"]["revenue"] == {"current": 2100, "previous": 1400, "delta": 700, "delta_pct": 50.0}


def test_compare_is_part_of_the_cache_key() -> None:
    fake = YearFake()
    client = _mgmt_client(fake)
    plain = client.post(_PNL, json=_pnl(("801",))).json()
    compared = client.post(_PNL, json=_pnl(("801",), compare="prior_year")).json()
    assert plain["cache"]["hit"] is False and compared["cache"]["hit"] is False
    assert "compare" in compared["by_account"]["801"]
    hit = client.post(_PNL, json=_pnl(("801",), compare="prior_year")).json()
    assert hit["cache"]["hit"] is True and hit["by_account"]["801"]["compare"]["basis"] == "prior_year"


@pytest.mark.parametrize(
    ("current", "previous", "expected"),
    [
        (150, 100, {"current": 150, "previous": 100, "delta": 50, "delta_pct": 50.0}),
        (-50, -100, {"current": -50, "previous": -100, "delta": 50, "delta_pct": 50.0}),
        (10, 0, {"current": 10, "previous": 0, "delta": 10, "delta_pct": None}),
        (None, 5, {"current": None, "previous": 5, "delta": None, "delta_pct": None}),
        (Decimal("1"), Decimal("3"), {"current": 1, "previous": 3, "delta": -2, "delta_pct": -66.67}),
    ],
)
def test_change_rounds_and_keeps_null(current, previous, expected) -> None:
    assert change(current, previous) == expected


# ---------- 销售 ----------

_SALES_801 = _sales([_srow("C900021", 1000, 600, 10), _srow("C900001", 300, 200, 3)])
_PRIOR_801 = _sales([_srow("C900021", 800, 500, 8), _srow("C900003", 200, 100, 2)])


def _by_year(current: dict, prior: dict):
    return lambda payload: prior if payload["fiscal_year"] == 2025 else current


def test_sales_compare_matches_rows_by_group_key() -> None:
    fake = ReportFake({("801", _B_SALES): _by_year(_SALES_801, _PRIOR_801)})
    data = _client_for(fake).post(_SALES, json=_periods(("801",), compare="prior_year")).json()
    found = data["by_account"]["801"]["compare"]
    assert found["totals"]["revenue"] == {"current": 1300, "previous": 1000, "delta": 300, "delta_pct": 30.0}
    assert set(found["totals"]) == {"qty", "revenue", "cogs", "gross"}
    rows = {row["customer_code"]: row for row in found["rows"]}
    assert [row["customer_code"] for row in found["rows"]] == ["C900021", "C900001", "C900003"]
    assert rows["C900021"]["revenue"]["delta_pct"] == 25.0 and rows["C900021"]["customer_name"] == "客户C900021"
    assert rows["C900001"]["revenue"] == {"current": 300, "previous": 0, "delta": 300, "delta_pct": None}
    assert rows["C900003"]["gross"] == {"current": 0, "previous": 100, "delta": -100, "delta_pct": -100.0}
    # 不按存货分组时行上不比数量。
    assert "qty" not in rows["C900021"]
    prior = [payload for payload in fake.sent(_B_SALES) if payload["fiscal_year"] == 2025]
    assert [(payload["year"], payload["date"]) for payload in prior] == [("2025", "2025-02-28")]
    # 对比期间不要 ic_totals，不送 ic_customers。
    assert "ic_customers" in fake.sent(_B_SALES)[0] and "ic_customers" not in prior[0]


def test_sales_compare_keeps_masked_measures_null() -> None:
    masked = _sales([_srow("C900021", 800, 500, 8)])
    masked["totals"]["cogs"] = None
    masked["rows"][0]["cogs"] = None
    fake = ReportFake({("801", _B_SALES): _by_year(_SALES_801, masked)})
    found = _client_for(fake).post(_SALES, json=_periods(("801",), compare="prior_year")).json()
    compared = found["by_account"]["801"]["compare"]
    assert compared["totals"]["cogs"]["delta"] is None and compared["totals"]["revenue"]["delta"] == 500
    assert compared["rows"][0]["cogs"] == {"current": 600, "previous": None, "delta": None, "delta_pct": None}


def test_consolidated_sales_compare() -> None:
    prior_802 = _sales([_srow("C900022", 250, 200, 2)])
    fake = ReportFake(
        {
            ("801", _B_SALES): _by_year(_SALES_801, _PRIOR_801),
            ("802", _B_SALES): _by_year(_sales([_srow("C900022", 500, 450, 5)]), prior_802),
        }
    )
    data = _client_for(fake).post(_SALES, json=_periods(("801", "802"), compare="prior_year")).json()
    found = data["consolidated"]["compare"]
    # 本期 1300 + 500 − 内部 300；上期 1000 + 250，没有内部客户。
    assert found["totals"]["revenue"] == {"current": 1500, "previous": 1250, "delta": 250, "delta_pct": 20.0}
    assert {(row["acc"], row["customer_code"]) for row in found["rows"]} == {
        ("801", "C900021"),
        ("802", "C900022"),
        ("801", "C900003"),
    }


# ---------- 集中度 ----------


def test_account_concentration_counts_every_group() -> None:
    fake = ReportFake({("801", _B_SALES): _SALES_801})
    found = _client_for(fake).post(_SALES, json=_periods(("801",))).json()["by_account"]["801"]["concentration"]
    assert found == {"top5_pct": 100.0, "top10_pct": 100.0, "hhi": 6449.7, "groups": 2, "exact": True}


def test_account_concentration_spreads_others_evenly() -> None:
    others = {"groups": 3, "qty": 3, "revenue": 300, "revenue_tax_incl": 339, "cost_qty": 3, "cogs": 200}
    body = _sales([_srow("C900021", 1000, 600, 10)], others)
    body["totals"]["groups"] = 4
    fake = ReportFake({("801", _B_SALES): body})
    found = _client_for(fake).post(_SALES, json=_periods(("801",), top=1)).json()["by_account"]["801"]["concentration"]
    assert found == {"top5_pct": 100.0, "top10_pct": 100.0, "hhi": 6094.67, "groups": 4, "exact": False}


@pytest.mark.parametrize("group_by", [["period"], ["period", "customer"], []])
def test_concentration_needs_one_non_period_dimension(group_by) -> None:
    fake = ReportFake({("801", _B_SALES): _SALES_801})
    data = _client_for(fake).post(_SALES, json=_periods(("801",), group_by=group_by)).json()
    assert data["by_account"]["801"]["concentration"] is None


def test_consolidated_concentration_leaves_out_internal_customers() -> None:
    fake = ReportFake({("801", _B_SALES): _SALES_801, ("802", _B_SALES): _sales([_srow("C900022", 250, 225, 5)])})
    data = _client_for(fake).post(_SALES, json=_periods(("801", "802"), top=1)).json()
    merged = data["consolidated"]
    # 合并行按 top 截断，集中度仍按全部组（去掉内部客户 C900001 后 2 组）。
    assert len(merged["rows"]) == 1
    assert merged["concentration"] == {"top5_pct": 100.0, "top10_pct": 100.0, "hhi": 6800.0, "groups": 2, "exact": True}


def test_consolidated_concentration_is_null_for_other_dimensions() -> None:
    rows = [_srow("C900021", 100, 60, person_code="P900001")]
    fake = ReportFake({("801", _B_SALES): _sales(rows), ("802", _B_SALES): _sales([])})
    fake.data[("801", _B_SALES)] = lambda payload: _sales(rows) if payload["group_by"] == ["person"] else _SALES_801
    data = _client_for(fake).post(_SALES, json=_periods(("801", "802"), group_by=["person"])).json()
    assert data["by_account"]["801"]["concentration"]["groups"] == 1
    assert data["consolidated"]["concentration"] is None


def test_measure_fills_the_top_with_even_shares_of_the_rest() -> None:
    known = [Decimal(value) for value in (50, 20)]
    found = measure(known, Decimal(100), 12)
    assert found == {"top5_pct": 79.0, "top10_pct": 94.0, "hhi": 2990.0, "groups": 12, "exact": False}
    many = [Decimal(value) for value in (40, 20, 10, 10, 10, 5, 5)]
    assert measure(many, Decimal(100), 7)["top5_pct"] == 90.0


@pytest.mark.parametrize(("known", "total"), [([Decimal(5), None], Decimal(10)), ([Decimal(5)], None), ([], Decimal(0))])
def test_measure_is_null_without_a_positive_unmasked_total(known, total) -> None:
    found = measure(known, total, 2)
    assert (found["top5_pct"], found["top10_pct"], found["hhi"], found["groups"]) == (None, None, None, 2)


# ---------- 期间、缓存、审计 ----------


def _window(fiscal_year: int, low: int, high: int, basis: str = "prior_period"):
    login = {"acc": "801", "operator": "op001", "password": "demo"}
    body = MgmtPnlIn(logins=[login], fiscal_year=fiscal_year, period_from=low, period_to=high, compare=basis)
    return body.compare_window()


@pytest.mark.parametrize(
    ("low", "high", "expected"), [(1, 12, (2025, 1, 12)), (2, 2, (2026, 1, 1)), (7, 12, (2026, 1, 6))]
)
def test_prior_period_windows(low, high, expected) -> None:
    assert _window(2026, low, high) == expected


@pytest.mark.parametrize(("low", "high"), [(2, 3), (6, 12)])
def test_prior_period_windows_across_years_are_rejected(low, high) -> None:
    reply = _mgmt_client(YearFake()).post(_PNL, json=_pnl(("801",), compare="prior_period", period_from=low, period_to=high))
    assert reply.status_code == 400 and reply.json()["error"]["field"] == "compare"


@pytest.mark.parametrize(("basis", "low"), [("prior_year", 3), ("prior_period", 1)])
def test_comparison_before_2000_is_400(basis, low) -> None:
    fake = YearFake()
    body = {**_pnl(("801",), compare=basis, period_from=low, period_to=3), "fiscal_year": 2000}
    reply = _mgmt_client(fake).post(_PNL, json=body)
    assert reply.status_code == 400 and reply.json()["error"]["field"] == "compare"
    assert fake.calls == []
    assert _window(2000, 7, 12) == (2000, 1, 6)


def test_leap_year_month_end_in_the_login_date() -> None:
    fake = MgmtFake()
    body = {**_pnl(("801",), compare="prior_year"), "fiscal_year": 2025}
    assert _mgmt_client(fake).post(_PNL, json=body).status_code == 200
    (sent,) = [payload for path, payload in fake.calls if path == _B_PNL and payload["fiscal_year"] == 2024]
    assert (sent["year"], sent["date"]) == ("2024", "2024-02-29")


def _stored_ttls(client) -> list[float]:
    return [ttl for _stored, ttl, _value in client.app.state.mgmt_cache._items.values()]


@pytest.mark.parametrize(
    ("extra", "ttl"),
    [({"compare": "prior_year"}, TTL_OPEN), ({"compare": "prior_period", "period_from": 3, "period_to": 4}, TTL_CLOSED)],
)
def test_comparison_in_the_previous_year_is_cached_briefly(extra, ttl) -> None:
    fake = YearFake()
    fake.meta = {acc: _meta(closed=True) for acc in fake.meta}
    client = _mgmt_client(fake)
    data = client.post(_PNL, json=_pnl(("801",), **extra)).json()
    assert data["by_account"]["801"]["compare"] is not None
    assert _stored_ttls(client) == [ttl]
    assert "max_ttl" not in data and "no_cache" not in data


def test_hints_never_reach_the_response() -> None:
    fake = YearFake()
    fake.prior_fail.add("801")
    data = _mgmt_client(fake).post(_PNL, json=_pnl(("801",), compare="prior_year")).json()
    assert data["by_account"]["801"]["compare"] is None
    assert not {"no_cache", "max_ttl"} & set(data)


def test_comparison_failure_does_not_change_the_audit_outcome(capsys) -> None:
    fake = YearFake()
    fake.prior_fail.add("801")
    _mgmt_client(fake).post(_PNL, json=_pnl(("801",), compare="prior_year"))
    line = audit_line(capsys.readouterr().out, _PNL)
    assert line["action"].endswith("801=ok") and "login_failed" not in line["action"]


def test_only_accounts_that_succeeded_are_compared_without_consolidation() -> None:
    fake = YearFake()
    fake.fail[("802", _B_PNL)] = unavailable("桥暂时不可用")
    data = _mgmt_client(fake).post(_PNL, json=_pnl(("801", "802"), compare="prior_year")).json()
    assert data["complete"] is False and data["consolidated"] is None
    assert data["by_account"]["801"]["compare"]["lines"]["revenue"]["previous"] == 1000
    assert "compare" not in data["by_account"]["802"]
    assert [payload["acc"] for payload in fake.pnl_calls(2025)] == ["801"]


def test_failed_main_window_makes_no_comparison_calls() -> None:
    fake = YearFake()
    fake.fail[("801", _B_PNL)] = unavailable("桥暂时不可用")
    fake.fail[("802", _B_PNL)] = ApiError(403, "no_permission", "没有权限")
    reply = _mgmt_client(fake).post(_PNL, json=_pnl(("801", "802"), compare="prior_year"))
    assert reply.status_code == 503 and fake.pnl_calls(2025) == []


def test_consolidated_compare_applies_rev_cogs_in_both_windows() -> None:
    fake = YearFake()
    fake.sales["802"] = [{"period": 1, "customer_code": "C900001", "revenue": 400, "cogs": 250}]
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"), compare="prior_year")).json()
    found = data["consolidated"]["compare"]["lines"]["revenue"]
    # 本期 1500 + 600 − 400；上期 1000 + 400 − 400。
    assert found == {"current": 1700, "previous": 1000, "delta": 700, "delta_pct": 70.0}
    prior_sales = [payload for path, payload in fake.calls if path == _B_SALES and payload["fiscal_year"] == 2025]
    assert prior_sales and all(payload["year"] == "2025" for payload in prior_sales)


def test_comparison_consolidation_failure_names_the_reason() -> None:
    fake = YearFake()
    fake.sales["802"] = [{"period": 1, "customer_code": "C900001", "revenue": 400, "cogs": 250}]
    original = fake.call

    def prior_sales_down(path: str, payload: dict) -> dict:
        if path == _B_SALES and payload["fiscal_year"] == 2025:
            raise unavailable("桥暂时不可用")
        return original(path, payload)

    fake.call = prior_sales_down  # type: ignore[method-assign]
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"), compare="prior_year")).json()
    assert data["consolidated"]["compare"] is None and data["by_account"]["801"]["compare"] is not None
    assert any("合并数没有出具" in line and "销售统计读取失败" in line for line in data["warnings"])


# ---------- 销售：其他分组 ----------


def test_sales_compare_by_inventory_compares_quantity_and_mapped_ids() -> None:
    now_801 = _sales([_srow("C900021", 1000, 600, 10, inventory_code="A901")])
    before_801 = _sales([_srow("C900021", 800, 500, 8, inventory_code="A901")])
    now_802 = _sales([_srow("C900022", 500, 450, 5, inventory_code="A901")])
    before_802 = _sales([_srow("C900022", 250, 200, 2, inventory_code="A901")])
    fake = ReportFake({("801", _B_SALES): _by_year(now_801, before_801), ("802", _B_SALES): _by_year(now_802, before_802)})
    data = _client_for(fake).post(_SALES, json=_periods(("801", "802"), group_by=["inventory"], compare="prior_year")).json()
    (row,) = data["by_account"]["801"]["compare"]["rows"]
    assert row["inventory_code"] == "A901" and row["qty"] == {"current": 10, "previous": 8, "delta": 2, "delta_pct": 25.0}
    (merged,) = data["consolidated"]["compare"]["rows"]
    assert merged["inventory"] == "inv1"
    assert merged["revenue"] == {"current": 1500, "previous": 1050, "delta": 450, "delta_pct": 42.86}
    assert data["consolidated"]["concentration"] is None


def test_sales_compare_without_groups_compares_totals_only() -> None:
    now = {**_sales([]), "totals": {"qty": 1, "revenue": 100, "cogs": 60}}
    fake = ReportFake({("801", _B_SALES): _by_year(now, {**_sales([]), "totals": {"qty": 1, "revenue": 80, "cogs": 50}})})
    data = _client_for(fake).post(_SALES, json=_periods(("801",), group_by=[], compare="prior_year")).json()
    found = data["by_account"]["801"]["compare"]
    assert found["rows"] == [] and found["totals"]["gross"]["delta"] == 10


def test_sales_compare_honours_an_explicit_gross() -> None:
    masked = _sales([_srow("C900021", 800, 500, 8, gross=None)])
    masked["totals"]["gross"] = None
    fake = ReportFake({("801", _B_SALES): _by_year(_SALES_801, masked)})
    found = _client_for(fake).post(_SALES, json=_periods(("801",), compare="prior_year")).json()["by_account"]["801"]
    assert found["compare"]["totals"]["gross"]["previous"] is None
    assert found["compare"]["rows"][0]["gross"]["delta"] is None


# ---------- 集中度：others、负数 ----------


def test_consolidated_concentration_uses_the_wide_customer_read() -> None:
    full = [_srow("C900021", 1000, 600), _srow("C900001", 300, 200), _srow("C900023", 100, 60)]
    wide = _sales(full)
    others = {"groups": 2, "qty": 2, "revenue": 400, "revenue_tax_incl": 452, "cost_qty": 2, "cogs": 260}
    narrow = _sales(full[:1], others)
    for body in (wide, narrow):
        body["totals"]["groups"] = 3
    fake = ReportFake({("801", _B_SALES): lambda payload: wide if payload["top"] == 500 else narrow})
    fake.data[("802", _B_SALES)] = _sales([_srow("C900022", 500, 450, 5)])
    data = _client_for(fake).post(_SALES, json=_periods(("801", "802"), top=1)).json()
    assert data["by_account"]["801"]["concentration"]["exact"] is False
    found = data["consolidated"]["concentration"]
    # 去掉内部客户 C900001 后 3 组：1000、500、100，合计 1600。
    assert found == {"top5_pct": 100.0, "top10_pct": 100.0, "hhi": 4921.88, "groups": 3, "exact": True}


def test_measure_keeps_negative_others() -> None:
    found = measure([Decimal(1000), Decimal(200)], Decimal(1000), 4)
    assert found == {"top5_pct": 100.0, "top10_pct": 100.0, "hhi": 10600.0, "groups": 4, "exact": False}
    # 合成的负份额不会排到已知的负数行前面。
    assert measure([Decimal(100), Decimal(-10)], Decimal(70), 3)["top5_pct"] == 100.0
