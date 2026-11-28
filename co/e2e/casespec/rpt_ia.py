"""存货核算账表只读用例：存货流水账 ia_journal、存货明细账 ia_ledger、发出商品汇总表 ia_en_summary。不改库。

步骤 kind 为 "custom"，sql_name 是操作名（RPT_IA_OPS 并入 ops_run 的 _OPS）。
在登录年度和上一年度里找有已记账记录的最近期间：流水账翻页读完该期间，核对游标不重不漏、合计等于逐行相加、
超范围查询 400；明细账取其中一个存货查全年，核对期初 + 收 − 发 = 期末、逐行结存与翻页连续，并与流水账合计一致；
汇总表翻页读完，核对每行和合计的期末 = 期初 + 借 − 贷、下半年期初等于上半年期末。没有数据记 N/A。
测试操作员应没有存货、仓库、客户数据权限和字段权限限制。
"""

from __future__ import annotations

from decimal import Decimal

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.readonly import _ask
from co.e2e.casespec.steps import auth_fields, invoke

_JOURNAL = "/v1/reports/ia_journal"
_LEDGER = "/v1/reports/ia_ledger"
_EN = "/v1/reports/ia_en_summary"
# 第一遍用小页核对翻页，页数只走这么多；第二遍用大页读完。
SMALL_PAGE = 7
SMALL_PAGES = 3
PAGE = 1000
PAGE_CAP = 100
# 明细账全年按这个页大小翻页：页数够多，能核对续页结存，又不至于调用过多。
LEDGER_PAGE = 50
LEDGER_PAGES = 400
_QTY_EPS = Decimal("0.000001")
_CENT = Decimal("0.01")
_BOOK_KEYS = ("date", "period", "vou_type", "code", "wh_code", "in_qty", "out_qty", "in_amt", "out_amt", "line_id")
_EN_FLOWS = (("opening", "in_qty", "out_qty", "closing"), ("opening_amt", "in_amt", "out_amt", "closing_amt"))


def _dec(value: object) -> Decimal:
    return Decimal(str(value if value is not None else 0))


def _near(left: Decimal, right: Decimal, rows: int = 1) -> bool:
    """金额按行四舍五入到分后相加，容差随行数放宽。"""
    return abs(left - right) <= _CENT * max(1, rows)


def _walk(env: Env, route: str, body: dict, limit: int, pages: int) -> tuple[list[dict], list[dict]]:
    """翻页读取，返回（全部行，各页响应）。页大小与 next 不符时抛 ValueError。"""
    query = dict(body, limit=limit)
    rows: list[dict] = []
    payloads: list[dict] = []
    for _ in range(pages):
        payload = _ask(env, route, query)
        page = payload.get("items")
        if payload.get("ok") is not True or not isinstance(page, list):
            raise ValueError("ok 或 items 不对")
        if len(page) > limit or (payload.get("next") and len(page) != limit):
            raise ValueError("页大小与 limit、next 不符")
        rows.extend(page)
        payloads.append(payload)
        if not payload.get("next"):
            break
        query["after"] = payload["next"]
    return rows, payloads


def _latest(env: Env) -> dict | None:
    """登录年度、上一年度里最近一个有已记账记录的期间。"""
    this_year = int(env.today[:4])
    for year in (this_year, this_year - 1):
        top = int(env.today[5:7]) if year == this_year else 12
        for period in range(top, 0, -1):
            body = {"fiscal_year": year, "period_from": period, "period_to": period}
            if _ask(env, _JOURNAL, dict(body, limit=1)).get("items"):
                return body
    return None


def _journal_problem(rows: list[dict], totals: dict) -> str:
    if any(key not in row for row in rows for key in _BOOK_KEYS + ("inv_code",)):
        return "行缺字段"
    keys = [(row["period"], row["date"] or "", row["line_id"]) for row in rows]
    if keys != sorted(keys) or len({row["line_id"] for row in rows}) != len(rows):
        return "没有按期间、日期、记录号排序，或有重复行"
    if totals.get("count") != len(rows):
        return "totals.count 与行数不一致"
    for name in ("in_qty", "out_qty"):
        if abs(sum((_dec(row[name]) for row in rows), Decimal(0)) - _dec(totals.get(name))) > _QTY_EPS * len(rows):
            return f"totals.{name} 与逐行合计不一致"
    for name in ("in_amt", "out_amt"):
        if not _near(sum((_dec(row[name]) for row in rows), Decimal(0)), _dec(totals.get(name)), len(rows)):
            return f"totals.{name} 与逐行合计不一致"
    return ""


def _refused_wide(env: Env, year: int) -> str:
    fields = auth_fields(env)
    fields.update({"fiscal_year": year, "period_from": 1, "period_to": 12})
    status, payload = invoke(env.client, _JOURNAL, fields)
    return "" if status == 400 else f"不带 inv 查全年应 400，实际 {status} {payload.get('code')}"


def journal(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    month = _latest(env)
    if month is None:
        return "N/A", "本账套近两年没有存货核算记账记录"
    rows, pages = _walk(env, _JOURNAL, month, PAGE, PAGE_CAP)
    if pages[-1].get("next"):
        return "FAIL", "翻页超过上限"
    head, _ = _walk(env, _JOURNAL, month, SMALL_PAGE, SMALL_PAGES)
    if head != rows[: len(head)]:
        return "FAIL", "小页翻页结果与大页不一致"
    text = _journal_problem(rows, pages[0].get("totals") or {}) or _refused_wide(env, month["fiscal_year"])
    if text:
        return "FAIL", text
    return "PASS", f"{month['fiscal_year']} 年第 {month['period_from']} 期 {len(rows)} 行"


def _running_problem(pages: list[dict]) -> str:
    qty = _dec(pages[0]["opening"]["qty"])
    amt = _dec(pages[0]["opening"]["amt"])
    for page in pages:
        carry = page.get("carry") or {}
        if abs(_dec(carry.get("qty")) - qty) > _QTY_EPS or not _near(_dec(carry.get("amt")), amt):
            return "carry 与上一页末行结存不一致"
        for row in page["items"]:
            qty += _dec(row["in_qty"]) - _dec(row["out_qty"])
            amt += _dec(row["in_amt"]) - _dec(row["out_amt"])
            if abs(qty - _dec(row["balance"])) > _QTY_EPS or not _near(amt, _dec(row["balance_amt"])):
                return "逐行结存不连续"
            amt = _dec(row["balance_amt"])
    return ""


def _closing_problem(last: dict) -> str:
    opening, closing = last.get("opening") or {}, last.get("closing") or {}
    qty = _dec(opening.get("qty")) + _dec(last.get("period_in_qty")) - _dec(last.get("period_out_qty"))
    if abs(qty - _dec(closing.get("qty"))) > _QTY_EPS:
        return "期初 + 收 − 发 ≠ 期末（数量）"
    amt = _dec(opening.get("amt")) + _dec(last.get("period_in_amt")) - _dec(last.get("period_out_amt"))
    return "" if _near(amt, _dec(closing.get("amt")), 2) else "期初 + 收 − 发 ≠ 期末（金额）"


def _against_journal(env: Env, body: dict, last: dict, count: int) -> str:
    totals = _ask(env, _JOURNAL, dict(body, limit=1)).get("totals") or {}
    if totals.get("count") != count:
        return "流水账行数与明细账不一致"
    pairs = (("in_qty", "period_in_qty"), ("out_qty", "period_out_qty"),
             ("in_amt", "period_in_amt"), ("out_amt", "period_out_amt"))
    same = all(_near(_dec(totals.get(a)), _dec(last.get(b))) for a, b in pairs)
    return "" if same else "流水账合计与明细账本期合计不一致"


def ledger(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    month = _latest(env)
    if month is None:
        return "N/A", "本账套近两年没有存货核算记账记录"
    inv = _ask(env, _JOURNAL, dict(month, limit=1))["items"][0]["inv_code"]
    body = {"fiscal_year": month["fiscal_year"], "period_from": 1, "period_to": 12, "inv": inv}
    rows, pages = _walk(env, _LEDGER, body, LEDGER_PAGE, LEDGER_PAGES)
    if pages[-1].get("next"):
        return "FAIL", "翻页超过上限"
    if any(page.get("closing") is not None for page in pages[:-1]):
        return "FAIL", "还有下一页时 closing 应为 null"
    text = _running_problem(pages) or _closing_problem(pages[-1]) or _against_journal(env, body, pages[-1], len(rows))
    if text:
        return "FAIL", text
    return "PASS", f"全年 {len(rows)} 行，{len(pages)} 页"


def _flow_problem(row: dict, rows: int = 1) -> str:
    for opening, debit, credit, closing in _EN_FLOWS:
        if not _near(_dec(row[opening]) + _dec(row[debit]) - _dec(row[credit]), _dec(row[closing]), rows):
            return f"{closing} ≠ {opening} + {debit} − {credit}"
    return ""


def _en_problem(rows: list[dict], totals: dict) -> str:
    keys = [(row["inv_code"] or "", row["wh_code"] or "", row["cus_code"] or "") for row in rows]
    if len(set(keys)) != len(keys) or totals.get("count") != len(rows):
        return "分组行重复，或 totals.count 与行数不一致"
    for row in rows:
        if _flow_problem(row):
            return _flow_problem(row)
    for names in _EN_FLOWS:
        for name in names:
            if not _near(sum((_dec(row[name]) for row in rows), Decimal(0)), _dec(totals.get(name)), len(rows)):
                return f"totals.{name} 与逐行合计不一致"
    return _flow_problem(totals, len(rows))


def _halves_problem(env: Env, year: int) -> str:
    base = {"fiscal_year": year, "by_wh": False, "by_customer": False, "nonzero": False, "limit": 1}
    first = _ask(env, _EN, dict(base, period_from=1, period_to=6)).get("totals") or {}
    second = _ask(env, _EN, dict(base, period_from=7, period_to=12)).get("totals") or {}
    same = _near(_dec(first.get("closing")), _dec(second.get("opening"))) and _near(
        _dec(first.get("closing_amt")), _dec(second.get("opening_amt"))
    )
    return "" if same else "下半年期初与上半年期末不一致"


def _en_year(env: Env) -> tuple[dict, list[dict], list[dict]]:
    """发出商品账有数据的年度（登录年度优先）及其全部分组行和各页响应。"""
    this_year = int(env.today[:4])
    for year in (this_year, this_year - 1):
        body = {"fiscal_year": year, "period_from": 1, "period_to": 12}
        rows, pages = _walk(env, _EN, body, PAGE, PAGE_CAP)
        if rows:
            break
    return body, rows, pages


def en_summary(env: Env, _spec: CaseSpec, _step: Step) -> tuple[str, str]:
    body, rows, pages = _en_year(env)
    if not pages[0].get("sale_costing"):
        return "FAIL", "缺 sale_costing"
    if not rows:
        return "N/A", f"发出商品账没有数据（销售成本核算方式：{pages[0]['sale_costing']}）"
    if pages[-1].get("next"):
        return "FAIL", "翻页超过上限"
    head, _ = _walk(env, _EN, body, SMALL_PAGE, SMALL_PAGES)
    if head != rows[: len(head)]:
        return "FAIL", "小页翻页结果与大页不一致"
    text = _en_problem(rows, pages[0].get("totals") or {}) or _halves_problem(env, body["fiscal_year"])
    if text:
        return "FAIL", text
    return "PASS", f"{body['fiscal_year']} 年 {len(rows)} 行"


RPT_IA_OPS = {
    "report_ia_journal": journal,
    "report_ia_ledger": ledger,
    "report_ia_en_summary": en_summary,
}

_CASES = (
    ("report_ia_journal", "报表：存货流水账（翻页、合计、超范围拒绝）", ("/v1/reports/ia_journal",)),
    (
        "report_ia_ledger",
        "报表：存货明细账（逐行结存与翻页连续，与流水账合计一致）",
        ("/v1/reports/ia_ledger", "/v1/reports/ia_journal"),
    ),
    ("report_ia_en_summary", "报表：发出商品汇总表（期末 = 期初 + 借 − 贷，期间衔接）", ("/v1/reports/ia_en_summary",)),
)


def rpt_ia_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            op.replace("_", "-"),
            title,
            (),
            (Step("custom", sql_name=op, id_from="none"),),
            True,
            tags=frozenset(("wave:2", "rpt:stock")),
            routes=routes,
        )
        for op, title, routes in _CASES
    ]
