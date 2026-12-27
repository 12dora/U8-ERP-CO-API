"""经营管理利润表的合并抵销：内部销售、超过 500 个客户时按内部客户单独读取。"""

from __future__ import annotations

from tests.test_co_mgmt import _B_SALES, _PNL, MgmtFake, _fresh_cache, _lines, _map, _mgmt_client, _pnl  # noqa: F401
from u8co_api.errors import unavailable

_SALES_RULE = {
    "rule": "rev_cogs",
    "seller": "802",
    "buyer": "801",
    "revenue_source": "sales_to_customer",
    "cost_source": "ia_to_customer",
}


def test_consolidation_eliminates_internal_sales_and_recomputes_ratios() -> None:
    fake = MgmtFake()
    fake.sales["802"] = [
        {"period": 1, "customer_code": "C900001", "revenue": 300, "cogs": 200},
        {"period": 2, "customer_code": "C900001", "revenue": 100, "cogs": 50},
        {"period": 1, "customer_code": "C900011", "revenue": 100, "cogs": 50},
    ]
    client = _mgmt_client(fake, ic_map=_map(_SALES_RULE))
    data = client.post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["complete"] is True
    merged = _lines(data["consolidated"])
    # 收入 1500 + 600 − 400，成本 900 + 250 − 250。
    assert merged["revenue"]["total"] == 1700 and merged["revenue"]["periods"] == {"1": 1100, "2": 600}
    assert merged["cogs"]["total"] == 900 and merged["gross_profit"]["total"] == 800
    assert data["consolidated"]["ratios"]["gross_margin_pct"] == 47.06
    (elim,) = data["eliminations"]
    assert (elim["seller"], elim["buyer"], elim["customer"]) == ("802", "801", "C900001")
    assert (elim["revenue"], elim["cogs"]) == (400, 250)
    assert elim["periods"]["1"] == {"revenue": 300, "cogs": 200}
    assert "未抵销存货中未实现的内部利润" in data["notes"]
    sent = [payload for path, payload in fake.calls if path == _B_SALES]
    assert [(item["acc"], item["period_from"], item["period_to"]) for item in sent] == [("802", 1, 1), ("802", 2, 2)]
    assert all(item["group_by"] == ["customer"] and item["top"] == 500 for item in sent)


def test_whole_line_sources_need_no_sales_call() -> None:
    fake = MgmtFake()
    rule = dict(_SALES_RULE, revenue_source="gl_revenue_all", cost_source="gl_cogs_all")
    data = _mgmt_client(fake, ic_map=_map(rule)).post(_PNL, json=_pnl(("801", "802"))).json()
    merged = _lines(data["consolidated"])
    assert merged["revenue"]["total"] == 1500 and merged["cogs"]["total"] == 900
    assert fake.count(_B_SALES) == 0


def test_failed_period_stops_further_sales_reads() -> None:
    fake = MgmtFake()
    fake.fail[("802", _B_SALES)] = unavailable("CO 桥不可达")
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["consolidated"] is None
    # 首期失败后不再读后面的期间。
    assert fake.count(_B_SALES) == 1


def test_failed_sales_read_withholds_the_consolidation() -> None:
    fake = MgmtFake()
    fake.fail[("802", _B_SALES)] = unavailable("CO 桥不可达")
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["consolidated"] is None and data["complete"] is False
    assert any("销售统计读取失败" in item for item in data["warnings"])


_OTHERS = {"groups": 3, "qty": 2, "revenue": 50, "cogs": 40}


def _beyond_top(hidden: bool = True) -> MgmtFake:
    """账套 802 首期超过 500 个客户；hidden 为 True 时内部客户 C900001 并在 others 里。"""
    fake = MgmtFake()
    fake.sales["802"] = [{"period": 1, "customer_code": "C900001", "revenue": 300, "cogs": 200, "hidden": hidden}]
    fake.sales_others["802"] = dict(_OTHERS)
    return fake


def _ic_reads(fake: MgmtFake) -> list[tuple]:
    return [
        (payload["period_from"], payload["group_by"], payload["ic_customers"])
        for path, payload in fake.calls
        if path == _B_SALES and "ic_customers" in payload
    ]


def test_internal_customer_beyond_top_is_read_by_itself() -> None:
    fake = _beyond_top()
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["complete"] is True
    (elim,) = data["eliminations"]
    assert (elim["revenue"], elim["cogs"]) == (300, 200)
    assert _ic_reads(fake) == [(1, [], ["C900001"])]


def test_listed_internal_customer_needs_no_extra_read() -> None:
    fake = _beyond_top(hidden=False)
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["complete"] is True and data["eliminations"][0]["revenue"] == 300
    assert _ic_reads(fake) == [] and fake.count(_B_SALES) == 2


def test_old_bridge_beyond_top_withholds_the_consolidation() -> None:
    fake = _beyond_top()
    fake.ic_supported = False
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["consolidated"] is None and data["complete"] is False
    assert any("并入「其他」" in item and "升级桥" in item for item in data["warnings"])


def test_indexed_ic_customer_rejection_beyond_top_names_entry_not_old_bridge() -> None:
    from u8co_api.errors import bad_request

    fake = _beyond_top()
    orig = fake.call

    def fail_indexed(path: str, payload: dict) -> dict:
        if path == _B_SALES and "ic_customers" in payload:
            raise bad_request("ic_customers.0 不能为空", "bad_request", field="ic_customers.0")
        return orig(path, payload)

    fake.call = fail_indexed  # type: ignore[method-assign]
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["consolidated"] is None and data["complete"] is False
    assert any("并入「其他」" in item and "ic_customers.0" in item for item in data["warnings"])
    assert not any("升级桥" in item for item in data["warnings"])


def test_zero_others_keep_the_consolidation() -> None:
    fake = MgmtFake()
    fake.sales["802"] = [{"period": 1, "customer_code": "C900001", "revenue": 300, "cogs": 200}]
    fake.sales_others["802"] = {"groups": 2, "qty": 0, "revenue": 0, "cogs": 0}
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["complete"] is True and data["consolidated"] is not None


def test_offsetting_others_still_read_the_internal_customer() -> None:
    # others 里各组金额正负相抵为零，仍是截断：没列出的内部客户照样单独读。
    fake = _beyond_top()
    fake.sales_others["802"] = {"groups": 2, "qty": 0, "revenue": 0, "cogs": 0}
    data = _mgmt_client(fake, ic_map=_map(_SALES_RULE)).post(_PNL, json=_pnl(("801", "802"))).json()
    assert data["complete"] is True
    (elim,) = data["eliminations"]
    assert (elim["revenue"], elim["cogs"]) == (300, 200)
    assert _ic_reads(fake) == [(1, [], ["C900001"])]


def test_group_without_rev_cogs_says_so() -> None:
    data = _mgmt_client(MgmtFake()).post(_PNL, json=_pnl(("801", "802"))).json()
    assert _lines(data["consolidated"])["revenue"]["total"] == 2100
    assert any("rev_cogs" in item for item in data["notes"]) and data["eliminations"] == []
