"""经营管理资产负债表 mgmt/bs：按行定义归行（未结转损益、备抵科目、成本类科目）、合计与平衡、期末比率、
科目余额表翻页、遮蔽金额、合并时的内部往来抵销（ic_arap）。桥用按账套应答的假桥，不访问任何网络。"""

from __future__ import annotations

import copy
from collections.abc import Callable

import pytest
from tests.ic_fakes import map_data
from tests.support import base_claims, entry
from tests.test_co_gate import _SECRET, _client
from u8co_api import co_mgmt_cache
from u8co_api.co_ic_map import parse_ic_map
from u8co_api.co_mgmt_bs import NOTE_RETAINED
from u8co_api.co_mgmt_bs_lines import parse_bs_lines
from u8co_api.errors import ApiError

BS = "/v1/co/mgmt/bs"
B_META = "/v1/reports/mgmt/meta"
B_GL = "/v1/reports/gl_balance"
B_ARAP = "/v1/reports/mgmt/arap_terms"
B_PNL = "/v1/reports/mgmt/pnl"
ACCS = ("801", "802", "803")


def gl(code: str, opening: float, closing: float, **extra) -> dict:
    """科目余额表一行（借正贷负的净额拆成借、贷两列，同桥）。"""
    return {
        "code": code,
        "name": f"科目{code}",
        "grade": 1,
        "leaf": True,
        "open_debit": max(opening, 0),
        "open_credit": max(-opening, 0),
        "period_debit": 0,
        "period_credit": 0,
        "close_debit": max(closing, 0),
        "close_credit": max(-closing, 0),
        **extra,
    }


# 账套 801：未结转的 6xxx、备抵科目（坏账准备、累计折旧）、成本类（生产成本、研发支出）。期初、期末各自借贷平衡。
TB_801 = [
    gl("1001", 100, 150),
    gl("1002", 900, 1080),
    gl("1122", 500, 800),
    gl("1231", -50, -80),
    gl("1403", 300, 200),
    gl("5001", 0, 100),
    gl("1601", 2000, 2000),
    gl("1602", -400, -500),
    gl("5301", 0, 50),
    gl("2202", -600, -700),
    gl("2221", -100, -150),
    gl("4001", -2000, -2000),
    gl("4104", -650, -650),
    gl("6001", 0, -1000),
    gl("6401", 0, 600),
    gl("6602", 0, 100),
]
# 账套 802：应付甲公司（S900002）300 在 2202 里。
TB_802 = [gl("1002", 1000, 1300), gl("2202", -300, -300), gl("4001", -700, -700), gl("6001", 0, -300)]
PNL_801 = [
    {"period": 1, "code": "6001", "name": "主营业务收入", "debit": 0, "credit": 1000},
    {"period": 1, "code": "6401", "name": "主营业务成本", "debit": 600, "credit": 0},
    {"period": 2, "code": "6602", "name": "管理费用", "debit": 100, "credit": 0},
]


def meta(unposted: int = 0) -> dict:
    periods = [{"period": p, "closed": {"GL": False}, "unposted": unposted} for p in range(1, 13)]
    marks = {"gl_max_date": "2026-02-28", "gl_content_checksum": 7}
    return {"fiscal_year": 2026, "periods": periods, "watermarks": marks, "perm_fingerprint": "fp-demo"}


def terms(side: str, partners: list[tuple[str, float]], enabled: bool = True, overdue: float = 0) -> dict:
    rows = [
        {
            "code": code,
            "name": f"单位{code}",
            "balance": balance,
            "prepaid": 0,
            "overdue": overdue,
            "aging": [balance - overdue, overdue],
            "invoice_amount": 0,
        }
        for code, balance in partners
    ]
    total = sum(balance for _code, balance in partners)
    totals = {"balance": total, "prepaid": 0, "overdue": overdue * len(rows), "aging": [total - overdue * len(rows), overdue * len(rows)]}
    return {"side": side, "enabled": enabled, "partners": rows, "others": None, "totals": totals}


class BsFake:
    """按（账套、桥路由）应答：meta、科目余额表（按 limit / after 翻页）、往来账期、利润表；fail 里的抛出给定错误。"""

    def __init__(self) -> None:
        self.calls: list[tuple[str, dict]] = []
        self.gl: dict[str, list[dict]] = {"801": copy.deepcopy(TB_801), "802": copy.deepcopy(TB_802), "803": []}
        self.pnl: dict[str, list[dict]] = {"801": list(PNL_801), "802": [], "803": []}
        self.arap: dict[str, Callable[[dict], dict]] = {
            "801": lambda p: terms(p["side"], [("C900001", 300)] if p["side"] == "ar" else []),
            "802": lambda p: terms(p["side"], [("S900002", 300)] if p["side"] == "ap" else []),
        }
        self.fail: dict[tuple[str, str], ApiError] = {}
        self.masked: dict[str, list[str]] = {}
        self.unposted = 0

    def call(self, path: str, payload: dict) -> dict:
        self.calls.append((path, dict(payload)))
        acc = payload["acc"]
        if (acc, path) in self.fail:
            raise self.fail[(acc, path)]
        if path == B_META:
            return {"ok": True, **meta(self.unposted)}
        if path == B_GL:
            rows = self.gl[acc]
            start = int(payload.get("after") or 0)
            limit = int(payload["limit"])
            out = {"ok": True, "items": rows[start : start + limit], "next": None}
            if acc in self.masked:
                out["masked_fields"] = self.masked[acc]
            if start + limit < len(rows):
                out["next"] = start + limit
            return out
        if path == B_ARAP:
            return {"ok": True, **self.arap[acc](payload)}
        if path == B_PNL:
            return {"ok": True, "items": self.pnl[acc]}
        raise AssertionError(path)

    def health(self) -> dict:
        return {"ok": True}

    def sent(self, path: str, acc: str | None = None) -> list[dict]:
        return [payload for called, payload in self.calls if called == path and acc in (None, payload["acc"])]


@pytest.fixture(autouse=True)
def _fresh_cache():
    co_mgmt_cache.CACHE.clear()
    yield
    co_mgmt_cache.CACHE.clear()


def client_for(fake, **flags):
    flags.setdefault("co_accounts", ACCS)
    flags.setdefault("trust", (entry(mgmt_claim="u8co_mgmt"),))
    flags.setdefault("ic_map", parse_ic_map(map_data()))
    return _client(fake, claims=base_claims(u8co_mgmt=True), **flags)


def body(accs: tuple[str, ...], **extra) -> dict:
    logins = [{"acc": acc, "operator": "op001", "password": _SECRET, "date": "2026-09-30"} for acc in accs]
    return {"logins": logins, "fiscal_year": 2026, "period_from": 1, "period_to": 2, **extra}


def lines_of(view: dict) -> dict[str, dict]:
    return {line["id"]: line for line in view["lines"]}


def test_single_account_lines_totals_balance_and_ratios() -> None:
    fake = BsFake()
    reply = client_for(fake).post(BS, json=body(("801",)))
    assert reply.status_code == 200, reply.text
    data = reply.json()
    assert (data["report"], data["complete"], data["consolidated"]) == ("bs", True, None)
    view = data["by_account"]["801"]
    lines = lines_of(view)
    assert (lines["cash"]["opening"], lines["cash"]["closing"]) == (1000, 1230)
    # 坏账准备在应收账款里，生产成本在存货里，累计折旧在固定资产里，研发支出在开发支出里。
    assert (lines["accounts_receivable"]["opening"], lines["accounts_receivable"]["closing"]) == (450, 720)
    assert (lines["inventory"]["opening"], lines["inventory"]["closing"]) == (300, 300)
    assert lines["fixed_assets"]["closing"] == 1500 and lines["development"]["closing"] == 50
    assert lines["accounts_payable"]["closing"] == 700 and lines["accounts_payable"]["group"] == "current_liability"
    # 未结转的本年损益（收入 1000 − 成本 600 − 费用 100）进未分配利润。
    assert (lines["retained"]["opening"], lines["retained"]["closing"]) == (650, 950)
    totals = view["totals"]
    assert totals["total_assets"] == {"opening": 3350, "closing": 3800}
    assert totals["total_liabilities_equity"] == {"opening": 3350, "closing": 3800}
    assert totals["current_assets"]["closing"] == 2250 and totals["current_liabilities"]["closing"] == 850
    assert view["balanced"] is True and view["difference"] == {"opening": 0, "closing": 0}
    assert view["unmapped"] == [] and not any(key.startswith("unclassified") for key in lines)
    assert view["ratios"] == {
        "current_ratio": 2.65,
        "quick_ratio": 2.29,
        "cash_ratio": 1.45,
        "debt_to_asset": 0.2237,
        "debt_to_equity": 0.2881,
    }
    assert NOTE_RETAINED in data["notes"]
    (sent,) = fake.sent(B_GL)
    assert (sent["period_from"], sent["period_to"], sent["include_unposted"], sent["nonzero"]) == (1, 2, False, True)
    assert (sent["grade_from"], sent["grade_to"], sent["limit"]) == (1, 1, 1000) and "leaf_only" not in sent


def test_unmapped_subjects_go_to_unclassified_lines_by_first_digit() -> None:
    fake = BsFake()
    # 行定义之外：1485 → 其他资产，2207 → 其他负债，3101 期末借方 → 其他资产，3002 期末贷方 → 其他负债；试算仍平衡。
    fake.gl["801"] += [gl("1485", 20, 30), gl("2207", -20, -30), gl("3101", 10, 25), gl("3002", -10, -25), gl("3201", 0, 0)]
    data = client_for(fake).post(BS, json=body(("801",), include_unposted=True)).json()
    view = data["by_account"]["801"]
    lines = lines_of(view)
    assert (lines["unclassified_assets"]["opening"], lines["unclassified_assets"]["closing"]) == (30, 55)
    assert (lines["unclassified_liabilities"]["opening"], lines["unclassified_liabilities"]["closing"]) == (30, 55)
    assert lines["unclassified_assets"]["group"] == "noncurrent_asset"
    assert lines["unclassified_liabilities"]["group"] == "current_liability" and "unclassified_equity" not in lines
    order = [line["id"] for line in view["lines"]]
    assert order.index("unclassified_assets") == order.index("deferred_tax_assets") + 1
    assert order.index("unclassified_liabilities") == order.index("other_payables") + 1
    assert view["totals"]["noncurrent_assets"]["closing"] == 1605 and view["totals"]["current_liabilities"]["closing"] == 905
    assert view["balanced"] is True and view["difference"] == {"opening": 0, "closing": 0}
    assert [(row["code"], row["line"]) for row in view["unmapped"]] == [
        ("1485", "unclassified_assets"),
        ("2207", "unclassified_liabilities"),
        ("3002", "unclassified_liabilities"),
        ("3101", "unclassified_assets"),
    ]
    assert view["unmapped"][0] == {"code": "1485", "name": "科目1485", "opening": 20, "closing": 30, "line": "unclassified_assets"}
    assert any("1485" in line and "明确归类" in line for line in data["warnings"])
    assert fake.sent(B_GL)[0]["include_unposted"] is True


def test_equity_subjects_go_to_unclassified_equity() -> None:
    fake = BsFake()
    fake.gl["801"] += [gl("4301", -40, -40), gl("1012", 40, 40)]
    view = client_for(fake).post(BS, json=body(("801",))).json()["by_account"]["801"]
    lines = lines_of(view)
    assert lines["unclassified_equity"]["closing"] == 40 and lines["unclassified_equity"]["group"] == "equity"
    assert [line["id"] for line in view["lines"]][-1] == "unclassified_equity"
    assert view["balanced"] is True


def test_subjects_that_cannot_be_classified_stay_in_the_difference() -> None:
    fake = BsFake()
    fake.gl["801"] += [gl("9001", 3, 4), gl("2241", -3, -4)]
    data = client_for(fake).post(BS, json=body(("801",))).json()
    view = data["by_account"]["801"]
    assert view["unmapped"] == [{"code": "9001", "name": "科目9001", "opening": 3, "closing": 4, "line": None}]
    # 试算平衡时 difference = −Σ 未计入的科目。
    assert view["balanced"] is False and view["difference"] == {"opening": -3, "closing": -4}
    assert any("9001" in line and "无法按编码首位归类" in line for line in data["warnings"])


def test_unposted_vouchers_up_to_period_to_are_warned() -> None:
    fake = BsFake()
    fake.unposted = 2
    data = client_for(fake).post(BS, json=body(("801",))).json()
    assert any("4 张未记账凭证" in line for line in data["warnings"])
    data = client_for(fake).post(BS, json=body(("801",), include_unposted=True)).json()
    assert not any("未记账凭证" in line for line in data["warnings"])


def test_trial_balance_is_read_page_by_page() -> None:
    fake = BsFake()
    fake.gl["801"] = [gl("1001", 0, 0)] * 1000 + fake.gl["801"]
    view = client_for(fake).post(BS, json=body(("801",))).json()["by_account"]["801"]
    assert view["totals"]["total_assets"]["closing"] == 3800
    pages = fake.sent(B_GL, "801")
    assert len(pages) == 2 and pages[1]["after"] == 1000


def test_site_lines_with_detail_codes_read_leaf_subjects() -> None:
    data = site_lines()
    data["lines"][0]["codes"]["801"] = ["10029001"]
    fake = BsFake()
    fake.gl["801"] = [gl("10029001", 70, 70), gl("10029002", 30, 30), gl("4001", -100, -100)]
    reply = client_for(fake, mgmt_bs_lines=parse_bs_lines(data)).post(BS, json=body(("801", "802"), consolidate=False))
    sent = {payload["acc"]: payload for payload in fake.sent(B_GL)}
    assert sent["801"]["leaf_only"] is True and "grade_from" not in sent["801"]
    assert sent["802"]["grade_to"] == 1 and "leaf_only" not in sent["802"]
    view = reply.json()["by_account"]["801"]
    assert lines_of(view)["cash"]["closing"] == 70
    assert [row["code"] for row in view["unmapped"]] == ["10029002"]


def site_lines() -> dict:
    """最小的现场行定义：必须有的行，加实收资本。"""
    rows = [
        ("cash", "货币资金", "current_asset", ["1001", "1002"]),
        ("notes_receivable", "应收票据", "current_asset", ["1121"]),
        ("accounts_receivable", "应收账款", "current_asset", ["1122", "1231"]),
        ("prepayments", "预付款项", "current_asset", ["1123"]),
        ("other_receivables", "其他应收款", "current_asset", ["1221"]),
        ("inventory", "存货", "current_asset", ["1403", "1405"]),
        ("notes_payable", "应付票据", "current_liability", ["2201"]),
        ("accounts_payable", "应付账款", "current_liability", ["2202"]),
        ("advances_from_customers", "预收款项", "current_liability", ["2203"]),
        ("paid_in_capital", "实收资本", "equity", ["4001"]),
        ("retained", "未分配利润", "equity", ["4103", "4104", "6"]),
    ]
    sign = {"current_asset": "debit", "current_liability": "credit", "equity": "credit"}
    return {
        "version": 1,
        "lines": [
            {"id": line_id, "name": name, "group": group, "codes": {"*": codes}, "sign": sign[group]}
            for line_id, name, group, codes in rows
        ],
    }


def test_masked_money_nulls_the_whole_column() -> None:
    fake = BsFake()
    fake.gl["801"][0] = dict(gl("1001", 100, 150), close_debit=None)
    view = client_for(fake).post(BS, json=body(("801",))).json()["by_account"]["801"]
    lines = lines_of(view)
    assert lines["cash"]["opening"] == 1000 and lines["cash"]["closing"] is None
    # 期末整列为 null：不让「为 0」的行和差额反推被遮的数。
    assert all(line["closing"] is None for line in view["lines"])
    assert view["totals"]["total_assets"] == {"opening": 3350, "closing": None}
    assert view["balanced"] is None and view["difference"] == {"opening": 0, "closing": None}
    assert all(value is None for value in view["ratios"].values())
    assert view["masked_fields"] == ["close_debit"]


def test_masked_unmapped_subject_nulls_the_difference() -> None:
    fake = BsFake()
    fake.gl["801"] += [dict(gl("9001", 3, 4), open_debit=None), gl("2241", -3, -4)]
    view = client_for(fake).post(BS, json=body(("801",))).json()["by_account"]["801"]
    assert view["difference"]["opening"] is None and view["balanced"] is None
    assert view["unmapped"][0]["opening"] is None and view["difference"]["closing"] == -4


def test_bs_needs_the_mgmt_claim() -> None:
    fake = BsFake()
    denied = _client(fake, claims=base_claims(u8co_write=True), co_accounts=ACCS, trust=(entry(mgmt_claim="u8co_mgmt"),))
    reply = denied.post(BS, json=body(("801",)))
    assert reply.status_code == 403 and fake.calls == []


@pytest.mark.parametrize(
    "change",
    [{"period_from": 3, "period_to": 2}, {"include_unposted": "yes"}, {"dims": ["dept"]}, {"period_to": 13}],
)
def test_bad_requests_are_400(change: dict) -> None:
    fake = BsFake()
    reply = client_for(fake).post(BS, json=body(("801",), **change))
    assert reply.status_code == 400 and fake.calls == []


def test_bs_is_cached_and_the_key_includes_include_unposted() -> None:
    fake = BsFake()
    client = client_for(fake)
    first = client.post(BS, json=body(("801",))).json()
    second = client.post(BS, json=body(("801",))).json()
    assert first["cache"]["hit"] is False and second["cache"]["hit"] is True
    assert second["by_account"] == first["by_account"]
    third = client.post(BS, json=body(("801",), include_unposted=True)).json()
    assert third["cache"]["hit"] is False and len(fake.sent(B_GL)) == 2


def test_masked_fields_from_any_page_null_the_column() -> None:
    fake = BsFake()
    fake.gl["801"] = [gl("1001", 0, 0)] * 1000 + fake.gl["801"]
    plain = fake.call

    def call(path: str, payload: dict) -> dict:
        reply = plain(path, payload)
        if path == B_GL and payload.get("after"):
            reply["masked_fields"] = ["close_credit"]
        return reply

    fake.call = call  # type: ignore[method-assign]
    view = client_for(fake).post(BS, json=body(("801",))).json()["by_account"]["801"]
    assert view["masked_fields"] == ["close_credit"]
    assert view["totals"]["total_assets"] == {"opening": 3350, "closing": None}


def test_too_many_pages_fail_the_account() -> None:
    fake = BsFake()
    fake.gl["801"] = [gl("1001", 0, 0)] * 20001
    data = client_for(fake).post(BS, json=body(("801", "802"), consolidate=False)).json()
    failed = data["by_account"]["801"]
    assert failed["ok"] is False and failed["error"]["code"] == "ic_too_many_rows"
    assert len(fake.sent(B_GL, "801")) == 20 and data["by_account"]["802"]["ok"] is True
