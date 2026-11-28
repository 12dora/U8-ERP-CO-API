"""出纳账只读用例：银行日记账 bank_diary、现金日记账 cash_diary、资金日报 funds_daily。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_CASHIER_OPS 并入 ops_run 的 _OPS）。
资金日报按登录日期取全部科目，核对各行余额公式、上级汇总、合计和缺省显示范围。日记账从资金日报里挑末级资金科目，
查当年 1 月 1 日到登录日期（含未记账）：期末应等于资金日报同日该科目的余额，期初、合计、首页分录与科目明细账一致，
翻页读第二页核对滚动余额连续；有上级资金科目时再按上级查一次，期末应等于资金日报的上级行。
账套没有对应科目时记 N/A；测试操作员应没有科目数据权限限制。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask
from co.e2e.casespec.report_detail import _continuity, _dec, _differs, _items, _signed

LIMIT = 5
# 挑日记账科目时最多试这么多个末级科目。
TRIES = 10
_FUNDS = "/v1/reports/funds_daily"
_GL = "/v1/reports/gl_detail"
_SUMS = ("opening", "debit", "credit", "closing", "debit_count", "credit_count")
_FLOWS = ("debit", "credit", "debit_fc", "credit_fc", "debit_count", "credit_count")
_HEAD = ("open_dir", "open_debit", "open_credit", "total_debit", "total_credit", "close_dir", "close_debit", "close_credit")
_LINE = ("period", "date", "sign", "no", "entry", "debit", "credit", "dir", "balance")


def _funds(env: Env, **extra: object) -> list[dict]:
    body = {"date": env.today, "include_unposted": True, **extra}
    payload = _ask(env, _FUNDS, body)
    if payload.get("ok") is not True or payload.get("date") != env.today:
        raise ValueError("资金日报 ok 或 date 不对")
    return _items(payload)


def _sum_of(rows: list[dict], key: str) -> Decimal:
    return sum((_dec(row.get(key)) for row in rows), Decimal(0))


def _below(row: dict, leaves: list[dict]) -> list[dict]:
    return [leaf for leaf in leaves if str(leaf.get("code")).startswith(str(row.get("code")))]


def _has_moved(row: dict, leaves: list[dict]) -> bool:
    """当日有发生：本币、外币发生额或笔数任一不为 0。上级科目按末级合计判断（未设币种的上级不给外币字段）。"""
    parts = [row] if row.get("leaf") else _below(row, leaves)
    return any(_sum_of(parts, key) != 0 for key in _FLOWS)


def _funds_row_problem(row: dict, leaves: list[dict]) -> str:
    if _differs(_dec(row.get("opening")) + _dec(row.get("debit")) - _dec(row.get("credit")), row.get("closing")):
        return f"{row.get('code')} 期末不等于期初 + 借 − 贷"
    if row.get("leaf"):
        return ""
    below = _below(row, leaves)
    wrong = [key for key in _SUMS if _differs(row.get(key), _sum_of(below, key))]
    return f"{row.get('code')} 与下级末级科目合计不一致：{wrong[0]}" if wrong else ""


def _funds_problem(payload: dict) -> str:
    rows = _items(payload)
    if payload.get("count") != len(rows):
        return "count 与行数不符"
    leaves = [row for row in rows if row.get("leaf")]
    totals = payload.get("totals") or {}
    wrong = [key for key in _SUMS if _differs(totals.get(key), _sum_of(leaves, key))]
    if wrong:
        return f"totals 与末级行合计不一致：{wrong[0]}"
    problems = (_funds_row_problem(row, leaves) for row in rows)
    return next((text for text in problems if text), "")


def funds_daily(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    payload = _ask(env, _FUNDS, {"date": env.today, "include_unposted": True, "activity": "all"})
    rows = _items(payload)
    if not rows:
        return "N/A", "本账套没有现金、银行科目"
    problem = _funds_problem(payload)
    if problem:
        return "FAIL", problem
    leaves = [row for row in rows if row.get("leaf")]
    moved = [row["code"] for row in rows if _has_moved(row, leaves)]
    if [row.get("code") for row in _funds(env)] != moved:
        return "FAIL", "缺省显示范围不是当日有发生的科目"
    return "PASS", f"{len(rows)} 个科目，当日有发生 {len(moved)} 个"


def _range_body(env: Env, code: object) -> dict:
    return {
        "code": code,
        "date_from": env.today[:4] + "-01-01",
        "date_to": env.today,
        "include_unposted": True,
        "limit": LIMIT,
    }


def _pick(env: Env, route: str, leaves: list[dict]) -> tuple[dict, dict]:
    """末级科目里挑分录最多的一个（超过一页就用它）：返回（资金日报行, 日记账首页）。"""
    best: tuple[dict, dict] = ({}, {})
    for row in leaves[:TRIES]:
        payload = _ask(env, route, _range_body(env, row.get("code")))
        if not best[0] or _dec(payload.get("line_count")) > _dec(best[1].get("line_count")):
            best = (row, payload)
        if _dec(payload.get("line_count")) > LIMIT:
            break
    return best


def _closing_problem(payload: dict, funds: dict) -> str:
    moved = _dec(payload.get("total_debit")) - _dec(payload.get("total_credit"))
    if _differs(_signed(payload, "open") + moved, _signed(payload, "close")):
        return "期初 + 借 − 贷 不等于期末"
    if _differs(_signed(payload, "close"), funds.get("closing")):
        return "期末与资金日报同日余额不一致"
    accounts = payload.get("accounts") or []
    opened = sum((_signed(one, "open") for one in accounts), Decimal(0))
    if _differs(opened, _signed(payload, "open")) or _sum_of(accounts, "line_count") != _dec(payload.get("line_count")):
        return "accounts 合计与表头不一致"
    return ""


def _cell(value: object) -> str:
    # 数字按数值比（5000 与 5000.0 相同），其余按文本。
    if isinstance(value, (int, float)) and not isinstance(value, bool):
        return str(Decimal(str(value)).normalize())
    return str(value)


def _ledger_problem(payload: dict, ledger: dict) -> str:
    wrong = [key for key in _HEAD if _cell(payload.get(key)) != _cell(ledger.get(key))]
    if wrong:
        return f"与科目明细账的 {wrong[0]} 不一致"
    mine = [[_cell(row.get(key)) for key in _LINE] for row in _items(payload)]
    theirs = [[_cell(row.get(key)) for key in _LINE] for row in _items(ledger)]
    return "" if mine == theirs else "首页分录与科目明细账不一致"


def _turn_problem(payload: dict, more: dict) -> str:
    """翻页：同一科目余额接着滚动；换了科目从该科目期初起算。表头每页相同。"""
    first, second = _items(payload), _items(more)
    if any(payload.get(key) != more.get(key) for key in _HEAD):
        return "翻页后表头合计变了"
    if not first or not second:
        return "有下一页却没有分录"
    head = second[0]
    if first[-1].get("account") == head.get("account"):
        return _continuity(first, second, True)
    opened = [one for one in payload.get("accounts") or [] if one.get("code") == head.get("account")]
    before = _signed(head) - _dec(head.get("debit")) + _dec(head.get("credit"))
    return "" if opened and not _differs(before, _signed(opened[0], "open")) else "换科目后余额没有从期初起算"


def _paged(env: Env, route: str, body: dict, payload: dict) -> str:
    token = payload.get("next")
    if len(_items(payload)) > LIMIT:
        return "行数超过 limit"
    return _turn_problem(payload, _ask(env, route, dict(body, after=token))) if token else ""


def _parent_problem(env: Env, route: str, rows: list[dict]) -> str:
    parents = [row for row in rows if not row.get("leaf")]
    if not parents:
        return ""
    body = _range_body(env, parents[0].get("code"))
    payload = _ask(env, route, body)
    return _closing_problem(payload, parents[0]) or _paged(env, route, body, payload)


def _diary(env: Env, kind: str) -> tuple[str, str]:
    route = f"/v1/reports/{kind}_diary"
    rows = _funds(env, kind=kind, activity="all")
    leaves = sorted((row for row in rows if row.get("leaf")), key=lambda row: _dec(row.get("closing")) == 0)
    if not leaves:
        return "N/A", "本账套没有对应的末级资金科目"
    funds, payload = _pick(env, route, leaves)
    body = _range_body(env, funds.get("code"))
    problem = (
        _closing_problem(payload, funds)
        or _ledger_problem(payload, _ask(env, _GL, body))
        or _paged(env, route, body, payload)
        or _parent_problem(env, route, rows)
    )
    if problem:
        return "FAIL", problem
    return "PASS", f"{funds.get('code')} {payload.get('line_count')} 行"


def bank_diary(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _diary(env, "bank")


def cash_diary(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _diary(env, "cash")


RPT_CASHIER_OPS = {
    "report_bank_diary": bank_diary,
    "report_cash_diary": cash_diary,
    "report_funds_daily": funds_daily,
}

_TITLES = (
    ("report_bank_diary", "报表：银行日记账（与资金日报、科目明细账一致，翻页连续）"),
    ("report_cash_diary", "报表：现金日记账（与资金日报、科目明细账一致，翻页连续）"),
    ("report_funds_daily", "报表：资金日报（余额公式、上级汇总、合计、显示范围）"),
)


def _routes(op: str) -> tuple[str, ...]:
    own = "/v1/reports/" + op[len("report_") :]
    return (own,) if own == _FUNDS else (own, _FUNDS, _GL)


def rpt_cashier_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            op.replace("_", "-"),
            title,
            (),
            (Step("custom", sql_name=op, id_from="none"),),
            True,
            tags=frozenset(("wave:2", "rpt:gl")),
            routes=_routes(op),
        )
        for op, title in _TITLES
    ]
