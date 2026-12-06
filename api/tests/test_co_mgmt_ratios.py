"""经营管理财务比率 mgmt/ratios：由资产负债表和利润表算各组比率、年化与平均、取不到时的原因码、
合并、缓存键与利润表分开。桥用按账套应答的假桥，不访问任何网络。"""

from __future__ import annotations

import pytest
from tests.test_co_mgmt_bs import B_ARAP, B_GL, B_META, B_PNL, BsFake, body, client_for
from u8co_api.co_mgmt_bs import NOTE_EQUITY
from u8co_api.co_mgmt_ratios import NOTE_FORMULAS, period_days, ratios_view
from u8co_api.errors import forbidden, unavailable

RATIOS = "/v1/co/mgmt/ratios"
PNL = "/v1/co/mgmt/pnl"


def test_period_days_are_calendar_days() -> None:
    assert period_days(2026, 1, 2) == 59
    assert period_days(2024, 1, 2) == 60
    assert period_days(2026, 1, 12) == 365


def test_single_account_ratios_are_annualised_and_audited() -> None:
    fake = BsFake()
    reply = client_for(fake).post(RATIOS, json=body(("801",)))
    assert reply.status_code == 200, reply.text
    data = reply.json()
    assert data["report"] == "ratios" and data["complete"] is True
    view = data["by_account"]["801"]
    assert view["days"] == 59
    ratios = view["ratios"]
    assert ratios["liquidity"] == {"current_ratio": 2.65, "quick_ratio": 2.29, "cash_ratio": 1.45}
    assert ratios["leverage"] == {"debt_to_asset": 0.2237, "debt_to_equity": 0.2881, "equity_ratio": 0.7763}
    # 净利润 300 × 365 ÷ 59，平均总资产 (3350 + 3800) ÷ 2，平均权益 (2650 + 2950) ÷ 2。
    assert ratios["profitability"] == {"gross_margin_pct": 40.0, "net_margin_pct": 30.0, "roa_pct": 51.91, "roe_pct": 66.28}
    assert ratios["efficiency"] == {
        "inventory_days": 29.5,
        "receivable_days": 34.5,
        "payable_days": 63.9,
        "cash_cycle_days": 0.1,
        "asset_turnover": 1.73,
    }
    inputs = view["inputs"]
    assert (inputs["revenue"], inputs["cogs"], inputs["gross_profit"], inputs["net_profit"]) == (1000, 600, 400, 300)
    assert (inputs["avg_total_assets"], inputs["avg_receivables"], inputs["avg_payables"]) == (3575, 585, 650)
    assert view["missing"] == {}
    assert NOTE_FORMULAS in data["notes"]
    sent = {path: payload for path, payload in fake.calls if path in (B_GL, B_PNL)}
    assert sent[B_PNL]["include_unposted"] is False and sent[B_GL]["include_unposted"] is False


def test_ratios_have_their_own_cache_entry() -> None:
    fake = BsFake()
    client = client_for(fake)
    assert client.post(PNL, json=body(("801",))).json()["cache"]["hit"] is False
    first = client.post(RATIOS, json=body(("801",))).json()
    assert first["cache"]["hit"] is False and "ratios" in first["by_account"]["801"]
    second = client.post(RATIOS, json=body(("801",))).json()
    assert second["cache"]["hit"] is True and second["by_account"] == first["by_account"]
    assert len([1 for path, _payload in fake.calls if path == B_GL]) == 1


def test_failed_pnl_leaves_balance_ratios_with_reasons() -> None:
    fake = BsFake()
    fake.fail[("801", B_PNL)] = forbidden("没有权限", "no_permission")
    data = client_for(fake).post(RATIOS, json=body(("801",))).json()
    view = data["by_account"]["801"]
    assert view["ratios"]["liquidity"]["current_ratio"] == 2.65
    assert view["ratios"]["profitability"]["roa_pct"] is None
    assert view["missing"]["roa_pct"] == "pnl_unavailable" and view["missing"]["cash_cycle_days"] == "pnl_unavailable"
    assert "current_ratio" not in view["missing"]
    assert any(line.startswith("利润表") for line in data["warnings"])


def test_both_parts_failing_is_an_error() -> None:
    fake = BsFake()
    fake.fail[("801", B_PNL)] = unavailable("CO 桥不可达")
    fake.fail[("801", B_GL)] = unavailable("CO 桥不可达")
    reply = client_for(fake).post(RATIOS, json=body(("801",)))
    assert reply.status_code == 503


def test_consolidated_ratios_use_the_consolidated_statements() -> None:
    data = client_for(BsFake()).post(RATIOS, json=body(("801", "802"))).json()
    merged = data["consolidated"]
    # 合并期末：负债 850，资产 4800；收入 1000 + 0。
    assert merged["ratios"]["leverage"]["debt_to_asset"] == round(850 / 4800, 4)
    assert merged["inputs"]["revenue"] == 1000
    assert {item["report"] for item in data["eliminations"]} == {"bs"}


def test_failed_bs_leaves_pnl_ratios_with_reasons() -> None:
    fake = BsFake()
    fake.fail[("801", B_GL)] = unavailable("CO 桥不可达")
    data = client_for(fake).post(RATIOS, json=body(("801",))).json()
    view = data["by_account"]["801"]
    assert view["ratios"]["profitability"]["gross_margin_pct"] == 40.0
    assert view["ratios"]["liquidity"]["current_ratio"] is None
    assert view["missing"]["current_ratio"] == "bs_unavailable" and view["missing"]["inventory_days"] == "bs_unavailable"
    assert data["complete"] is False


def test_account_failing_both_parts_is_listed_as_failed() -> None:
    fake = BsFake()
    fake.fail[("802", B_GL)] = unavailable("CO 桥不可达")
    fake.fail[("802", B_PNL)] = unavailable("CO 桥不可达")
    data = client_for(fake).post(RATIOS, json=body(("801", "802"))).json()
    assert data["by_account"]["802"]["ok"] is False and data["by_account"]["801"]["ok"] is True
    assert data["complete"] is False and data["consolidated"] is None


def test_failed_meta_skips_the_consolidated_ratios() -> None:
    fake = BsFake()
    fake.fail[("802", B_META)] = unavailable("CO 桥不可达")
    data = client_for(fake).post(RATIOS, json=body(("801", "802"))).json()
    assert data["complete"] is False and data["consolidated"] is None
    assert data["eliminations"] == [] and fake.sent(B_ARAP) == []
    assert NOTE_EQUITY not in data["notes"]


def bs_view(**closing) -> dict:
    lines = {"cash": 100, "inventory": 50, "notes_receivable": 0, "accounts_receivable": 80}
    lines.update({"notes_payable": 0, "accounts_payable": 40})
    totals = {
        "current_assets": 230,
        "current_liabilities": 40,
        "total_assets": 500,
        "total_liabilities": 100,
        "total_equity": 400,
    }
    rows = [{"id": key, "opening": value, "closing": closing.get(key, value)} for key, value in lines.items()]
    return {
        "lines": rows,
        "totals": {key: {"opening": value, "closing": closing.get(key, value)} for key, value in totals.items()},
    }


def pnl_view(revenue: float, cogs: float, net: float) -> dict:
    rows = [("revenue", revenue), ("cogs", cogs), ("net_profit", net)]
    return {"lines": [{"id": key, "total": value} for key, value in rows]}


def test_full_year_needs_no_annualisation() -> None:
    found = ratios_view(bs_view(), pnl_view(1000, 500, 50), 365)
    assert found["ratios"]["profitability"]["roa_pct"] == 10.0 and found["ratios"]["profitability"]["roe_pct"] == 12.5
    assert found["ratios"]["efficiency"]["asset_turnover"] == 2.0
    # 平均存货 50 ÷ 成本 500 × 365；平均应收 80 ÷ 收入 1000 × 365。
    assert found["ratios"]["efficiency"]["inventory_days"] == 36.5
    assert found["ratios"]["efficiency"]["receivable_days"] == 29.2


@pytest.mark.parametrize(
    ("bs", "pnl", "ratio", "reason"),
    [
        (bs_view(), pnl_view(0, 0, 0), "gross_margin_pct", "denominator_not_positive"),
        (bs_view(), pnl_view(-10, 5, 1), "receivable_days", "denominator_not_positive"),
        (bs_view(), pnl_view(1000, 0, 1), "inventory_days", "denominator_not_positive"),
        (bs_view(current_liabilities=0), pnl_view(1, 1, 1), "current_ratio", "denominator_not_positive"),
        (bs_view(total_equity=-5), pnl_view(1, 1, 1), "debt_to_equity", "denominator_not_positive"),
        (bs_view(inventory=None), pnl_view(1, 1, 1), "quick_ratio", "masked"),
        (bs_view(inventory=None), pnl_view(1, 1, 1), "cash_cycle_days", "masked"),
        (None, pnl_view(1, 1, 1), "roe_pct", "bs_unavailable"),
        (bs_view(), None, "net_margin_pct", "pnl_unavailable"),
        (bs_view(), {"lines": [{"id": "revenue", "total": 1}, {"id": "cogs", "total": 1}]}, "net_margin_pct", "not_found"),
    ],
)
def test_missing_inputs_give_null_and_a_reason(bs, pnl, ratio: str, reason: str) -> None:
    found = ratios_view(bs, pnl, 59)
    values = {key: value for group in found["ratios"].values() for key, value in group.items()}
    assert values[ratio] is None and found["missing"][ratio] == reason


def test_masked_inputs_are_listed() -> None:
    view = dict(bs_view(cash=None), masked_fields=["close_debit"])
    found = ratios_view(view, pnl_view(1, 1, 1), 59)
    assert found["masked_fields"] == ["close_debit"] and found["inputs"]["cash"] is None
