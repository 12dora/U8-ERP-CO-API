"""经营管理资产负债表 mgmt/bs 的合并：各行相加、内部往来抵销（ic_arap，期初期末各一次）、跨账套的未归类行、
遮蔽列、部分失败。假桥与用例数据同 test_co_mgmt_bs，不访问任何网络。"""

from __future__ import annotations

import pytest
from tests.test_co_mgmt_bs import B_ARAP, B_GL, B_META, BsFake, body, client_for, gl, lines_of, terms
from u8co_api import co_mgmt_cache
from u8co_api.co_mgmt_bs import NOTE_EQUITY
from u8co_api.co_mgmt_pnl import NOTE_UNREALIZED
from u8co_api.errors import unavailable

BS = "/v1/co/mgmt/bs"


@pytest.fixture(autouse=True)
def _fresh_cache():
    co_mgmt_cache.CACHE.clear()
    yield
    co_mgmt_cache.CACHE.clear()


def test_bridge_masked_fields_null_the_column_and_reach_the_consolidation() -> None:
    fake = BsFake()
    fake.masked["802"] = ["open_credit"]
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    assert data["by_account"]["802"]["masked_fields"] == ["open_credit"]
    assert data["by_account"]["802"]["totals"]["total_assets"]["opening"] is None
    merged = data["consolidated"]
    assert merged["masked_fields"] == ["open_credit"]
    assert merged["totals"]["total_assets"]["opening"] is None and merged["totals"]["total_assets"]["closing"] == 4800


def test_consolidation_sums_lines_and_eliminates_internal_balances() -> None:
    fake = BsFake()
    reply = client_for(fake).post(BS, json=body(("801", "802")))
    assert reply.status_code == 200, reply.text
    data = reply.json()
    merged = data["consolidated"]
    lines = lines_of(merged)
    # 801 应收乙公司（C900001）300、802 应付甲公司（S900002）300，期初、期末都抵销。
    assert (lines["accounts_receivable"]["opening"], lines["accounts_receivable"]["closing"]) == (150, 420)
    assert (lines["accounts_payable"]["opening"], lines["accounts_payable"]["closing"]) == (600, 700)
    assert merged["totals"]["total_assets"] == {"opening": 4050, "closing": 4800}
    assert merged["balanced"] is True and merged["ratios"]["debt_to_asset"] == round(850 / 4800, 4)
    found = {(item["column"], item["side"], item["acc"], item["partner"], item["line"]) for item in data["eliminations"]}
    assert found == {
        ("opening", "ar", "801", "C900001", "accounts_receivable"),
        ("closing", "ar", "801", "C900001", "accounts_receivable"),
        ("opening", "ap", "802", "S900002", "accounts_payable"),
        ("closing", "ap", "802", "S900002", "accounts_payable"),
    }
    assert all(item["rule"] == "ic_arap" for item in data["eliminations"])
    dates = sorted({payload["as_of"] for payload in fake.sent(B_ARAP)})
    assert dates == ["2025-12-31", "2026-02-28"]
    assert NOTE_EQUITY in data["notes"] and NOTE_UNREALIZED in data["notes"]
    assert data["by_account"]["801"]["totals"]["total_assets"]["closing"] == 3800


def test_unequal_internal_balances_are_reported_in_the_difference() -> None:
    fake = BsFake()
    fake.arap["802"] = lambda p: terms(p["side"], [("S900002", 250)] if p["side"] == "ap" else [])
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    merged = data["consolidated"]
    assert merged["balanced"] is False and merged["difference"] == {"opening": -50, "closing": -50}
    assert any("不相等" in line for line in data["warnings"])


def test_failed_internal_balance_read_withholds_the_consolidation() -> None:
    fake = BsFake()
    fake.fail[("802", B_ARAP)] = unavailable("CO 桥不可达")
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    assert data["consolidated"] is None and data["complete"] is False
    assert data["by_account"]["801"]["ok"] is True
    assert any("内部往来无法抵销" in line for line in data["warnings"])


def test_consolidation_without_an_ic_map_is_404() -> None:
    reply = client_for(BsFake(), ic_map=None).post(BS, json=body(("801", "802")))
    assert reply.status_code == 404 and reply.json()["error"]["code"] == "ic_not_configured"


def test_failed_account_marks_the_result_incomplete() -> None:
    fake = BsFake()
    fake.fail[("802", B_GL)] = unavailable("CO 桥不可达")
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    assert data["complete"] is False and data["consolidated"] is None
    assert data["by_account"]["802"]["ok"] is False and data["by_account"]["801"]["ok"] is True
    assert fake.sent(B_ARAP) == []


def test_failed_meta_skips_the_consolidation() -> None:
    fake = BsFake()
    fake.fail[("802", B_META)] = unavailable("CO 桥不可达")
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    assert data["complete"] is False and data["consolidated"] is None
    assert data["by_account"]["801"]["ok"] is True and data["by_account"]["802"]["ok"] is False
    assert fake.sent(B_ARAP) == [] and data["eliminations"] == []
    assert NOTE_EQUITY not in data["notes"]


def test_later_window_reads_opening_at_the_start_of_period_from() -> None:
    fake = BsFake()
    client_for(fake).post(BS, json=body(("801", "802"), period_from=3, period_to=5))
    assert {(payload["period_from"], payload["period_to"]) for payload in fake.sent(B_GL)} == {(3, 5)}
    assert sorted({payload["as_of"] for payload in fake.sent(B_ARAP)}) == ["2026-02-28", "2026-05-31"]


def test_eliminations_carry_net_overdue_and_disabled_modules_warn() -> None:
    fake = BsFake()
    fake.arap["801"] = lambda p: terms(p["side"], [("C900001", 300)] if p["side"] == "ar" else [], overdue=100)
    fake.arap["802"] = lambda p: terms(p["side"], [("S900002", 300)] if p["side"] == "ap" else [], enabled=p["side"] == "ap")
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    ar = [item for item in data["eliminations"] if item["side"] == "ar"]
    assert ar and all(item["overdue"] == 100 and item["overdue_net"] == 100 for item in ar)
    assert any("期初" in line and "802" in line and "没有启用应收款管理" in line for line in data["warnings"])
    assert any("期末" in line and "802" in line and "没有启用应收款管理" in line for line in data["warnings"])


def test_unclassified_lines_are_summed_across_accounts() -> None:
    fake = BsFake()
    fake.gl["801"] += [gl("1485", 20, 30), gl("2207", -20, -30)]
    fake.gl["802"] += [gl("1485", 5, 7), gl("4301", -5, -7)]
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    merged = data["consolidated"]
    lines = lines_of(merged)
    assert (lines["unclassified_assets"]["opening"], lines["unclassified_assets"]["closing"]) == (25, 37)
    assert lines["unclassified_liabilities"]["closing"] == 30 and lines["unclassified_equity"]["closing"] == 7
    assert merged["balanced"] is True
    assert [(row["acc"], row["code"], row["line"]) for row in merged["unmapped"]] == [
        ("801", "1485", "unclassified_assets"),
        ("801", "2207", "unclassified_liabilities"),
        ("802", "1485", "unclassified_assets"),
        ("802", "4301", "unclassified_equity"),
    ]


def test_masked_column_blanks_unclassified_lines_of_other_accounts() -> None:
    fake = BsFake()
    fake.gl["801"] += [gl("1485", 20, 30), gl("2207", -20, -30)]
    fake.masked["802"] = ["open_credit"]
    data = client_for(fake).post(BS, json=body(("801", "802"))).json()
    unmasked = lines_of(data["by_account"]["801"])
    assert unmasked["unclassified_assets"]["opening"] == 20
    merged = data["consolidated"]
    lines = lines_of(merged)
    assert all(line["opening"] is None for line in merged["lines"])
    assert lines["unclassified_assets"]["opening"] is None and lines["unclassified_liabilities"]["opening"] is None
    assert lines["unclassified_assets"]["closing"] == 30 and merged["balanced"] is None
    assert merged["masked_fields"] == ["open_credit"]
